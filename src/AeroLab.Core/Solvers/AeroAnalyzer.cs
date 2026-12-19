using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Results;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Оркестрація розрахунку: нормування і поворот тіла на кут атаки → панельний метод →
/// примежовий шар → модель відриву (базовий тиск, фактор Кірхгофа) → поправка стисливості →
/// розмірні сили та 3D-оцінки.
/// </summary>
public static class AeroAnalyzer
{
    /// <summary>Базовий тиск у зоні відриву (емпірика для поганообтічних тіл).</summary>
    public const double BasePressureLaminar = -1.3;
    public const double BasePressureTurbulent = -0.45;

    /// <summary>Точка приведення моменту — чверть хорди.</summary>
    public static readonly Vec2 MomentReference = new(0.25, 0);

    /// <summary>Тіло у віконній системі координат: нормоване на хорду, повернуте на −α навколо c/4.</summary>
    public static Body2D ToWindFrame(Body2D body, double alphaDeg) =>
        body.NormalizedToChord().RotatedAround(MomentReference, -alphaDeg * Math.PI / 180);

    public static AnalysisResult Analyze(Body2D body, FlowConditions flow, AnalysisSettings? settings = null)
    {
        settings ??= new AnalysisSettings();
        var warnings = new List<string>();
        var norm = body.NormalizedToChord();
        var wind = norm.RotatedAround(MomentReference, -flow.AlphaRad);
        var sol = PanelSolver.Solve(wind.Points, body.IsLifting);
        int n = sol.Count;

        var bodyX = new double[n];
        var bodyY = new double[n];
        for (int i = 0; i < n; i++)
        {
            var c = Vec2.Lerp(norm.Points[i], norm.Points[(i + 1) % n], 0.5);
            bodyX[i] = c.X;
            bodyY[i] = c.Y;
        }
        int iLe = norm.LeadingEdgeIndex;

        double re = flow.Reynolds(body.ReferenceLength);
        double mach = flow.Mach;
        if (re < 1e4) warnings.Add($"Мале число Рейнольдса (Re = {re:0}) — інтегральні методи примежового шару неточні.");
        var bl = BoundaryLayerSolver.Solve(sol, bodyX, Math.Max(re, 10), settings.Transition, body.IsLifting);
        double clPureInviscid = ForceY(sol);
        int viscousIters = 0;
        if (settings.ViscousCoupling && body.IsLifting && re >= 2e4 && !(settings.CompressibilityCorrection && mach >= 1))
        {
            var coupled = Couple(wind.Points, sol, bl, bodyX, re, settings);
            if (coupled is { } c)
            {
                (sol, bl, viscousIters) = c;
                warnings.Add($"В'язко-нев'язка взаємодія: {viscousIters} ітерацій, CL нев'язкий {clPureInviscid:0.0000} → {ForceY(sol):0.0000}.");
            }
            else warnings.Add("В'язко-нев'язка взаємодія не зійшлася — показано розрахунок без неї.");
        }

        // ---- стисливість (Прандтль–Глауерт; критичне число Маха за Карманом–Цянем)
        bool compress = settings.CompressibilityCorrection;
        double pg = 1;
        if (compress && mach > 0)
        {
            double m = Math.Min(mach, 0.7);
            pg = 1 / Math.Sqrt(1 - m * m);
        }
        double machCrit = GasDynamics.CriticalMach(sol.Cp.Min());
        if (!compress && mach >= 1) warnings.Add($"M = {mach:0.00}: надзвуковий потік — увімкніть поправку стисливості.");
        else if (compress && mach >= 0.7 && mach < 1)
            warnings.Add($"M = {mach:0.00}: навколозвуковий режим — Прандтль–Глауерт обмежено M = 0.7, хвильовий опір за законом Лока (Mкр = {machCrit:0.000}).");

        // ---- модель відриву: заміна Cp на базовий тиск за точкою відриву
        var cpMod = (double[])sol.Cp.Clone();
        var sep = new bool[n];
        MarkSeparated(bl.Upper, cpMod, sep);
        MarkSeparated(bl.Lower, cpMod, sep);

        double fy = 0, mz = 0, dfx = 0, dfy = 0;
        for (int i = 0; i < n; i++)
        {
            double len = sol.Lengths[i];
            var nn = sol.Normals[i];
            var c = sol.ControlPoints[i];
            double fxi = -sol.Cp[i] * nn.X * len, fyi = -sol.Cp[i] * nn.Y * len;
            fy += fyi;
            mz += (c.X - MomentReference.X) * fyi - (c.Y - MomentReference.Y) * fxi;
            double dcp = cpMod[i] - sol.Cp[i];
            dfx += -dcp * nn.X * len;
            dfy += -dcp * nn.Y * len;
        }

        double clInv = fy * pg;
        double clInvPure = clPureInviscid * pg;
        double cm = -mz * pg; // додатний — на кабрування
        double cl, cdp;
        if (body.IsLifting)
        {
            // Модель Кірхгофа (як у Beddoes–Leishman): нормальна сила × ((1+√f)/2)²,
            // підсмоктувальна сила передньої кромки × √f; f — положення точки відриву x/c.
            double f = Math.Min(SeparationFraction(bl.Upper), SeparationFraction(bl.Lower));
            double k = Math.Pow((1 + Math.Sqrt(f)) / 2, 2);
            double a = flow.AlphaRad;
            double cn = clInv * Math.Cos(a) * k;
            double cc = -clInv * Math.Sin(a) * Math.Sqrt(f);
            cl = -cc * Math.Sin(a) + cn * Math.Cos(a);
            cdp = Math.Max(0, cc * Math.Cos(a) + cn * Math.Sin(a));
            if (f < 0.98) warnings.Add($"Відрив потоку з x/c = {f:0.00}: підйомну силу зменшено (модель Кірхгофа, коеф. {k:0.00}).");
        }
        else
        {
            cl = clInv + dfy * pg;
            cdp = Math.Max(0, dfx) * pg;
            warnings.Add("Тіло без гострої задньої кромки: циркуляція = 0, підйомна сила — лише від асиметрії зони відриву.");
        }
        double cdf = bl.DragFriction;

        // ---- навколозвуковий / надзвуковий режим
        double cdWave = 0, w = 0;
        var cpOut = new double[n];
        for (int i = 0; i < n; i++) cpOut[i] = cpMod[i] * pg;
        string model = !compress ? "без поправки стисливості" : mach < 0.3 ? "нестисливий потік" : "Прандтль–Глауерт";
        if (compress && mach < 1 && mach > machCrit)
        {
            cdWave = GasDynamics.LockWaveDrag(mach, machCrit);
            model = "Прандтль–Глауерт + хвильовий опір за Локом";
        }
        else if (compress && mach >= 1)
        {
            double ms = Math.Max(mach, SupersonicFrom);
            var sup = Supersonic(sol, ms);
            double cdfSup = GasDynamics.FlatPlateFriction(re, ms, settings.Transition) * wind.Perimeter;
            w = Math.Clamp((mach - 1) / (SupersonicFrom - 1), 0, 1);
            cl = (1 - w) * cl + w * sup.Cl;
            cm = (1 - w) * cm + w * sup.Cm;
            cdf = (1 - w) * cdf + w * cdfSup;
            cdWave = (1 - w) * GasDynamics.LockWaveDrag(1.0, machCrit) + w * sup.Cd;
            cdp *= 1 - w;
            for (int i = 0; i < n; i++) cpOut[i] = (1 - w) * cpOut[i] + w * sup.Cp[i];
            if (w < 1)
            {
                model = "трансзвукова інтерполяція: закон Лока (M = 1) ↔ надзвуковий метод (M = 1.2)";
                warnings.Add($"M = {mach:0.00}: трансзвуковий режим — коефіцієнти інтерпольовано, точність низька.");
            }
            else
            {
                model = "надзвуковий: дотичний клин + Прандтль–Маєр + модиф. Ньютон, донний тиск −1/M²";
                warnings.Add($"M = {mach:0.00}: надзвуковий метод місцевого нахилу поверхні; для тупих тіл стрибок відходить — оцінка наближена.");
            }
        }
        double cd = cdf + cdp + cdWave;

        if (w < 1 && (bl.Upper.LaminarSeparation || bl.Lower.LaminarSeparation))
            warnings.Add("Ламінарний відрив без повторного приєднання — характерно для докритичного обтікання.");

        // ---- розмірні величини
        double q = flow.DynamicPressure, chord = body.ReferenceLength, span = body.Span;
        double cl3 = cl, cd3 = cd;
        if (settings.FiniteSpan && body.IsLifting && span > 0 && compress && mach >= 1)
        {
            // надзвукове крило: втрати в конусах Маха біля законцовок, CLα = 4/β·(1 − 1/(2Aβ))
            double ab = span / chord * Math.Sqrt(mach * mach - 1);
            double k = ab > 1 ? 1 - 1 / (2 * ab) : 0.5 * ab;
            cl3 = cl * k;
            cd3 = Math.Max(cdf, cd - (cl - cl3) * Math.Sin(flow.AlphaRad));
        }
        else if (settings.FiniteSpan && body.IsLifting && span > 0)
        {
            double ar = span / chord, e = settings.OswaldEfficiency;
            cl3 = cl * e * ar / (e * ar + 2);
            cd3 = cd + cl3 * cl3 / (Math.PI * e * ar);
        }
        else if (settings.FiniteSpan && !body.IsLifting && span > 0)
        {
            double height = wind.Height * chord;
            double lam = height > 0 ? span / height : 10;
            double g = lam / (lam + 1.5);
            cl3 = cl * g;
            cd3 = cdf + cdp * g + cdWave;
        }
        double lift3 = q * chord * span * cl3, drag3 = q * chord * span * cd3;
        double frontal = body.FrontalAreaOverride ?? wind.Height * chord * span;
        double cdFrontal = q > 0 && frontal > 0 ? drag3 / (q * frontal) : double.NaN;

        var cpPoints = new List<CpPoint>(n);
        for (int i = 0; i < n; i++) cpPoints.Add(new CpPoint(bodyX[i], bodyY[i], cpOut[i], i >= iLe, sep[i] && w < 1));

        return new AnalysisResult
        {
            BodyName = body.Name,
            Lifting = body.IsLifting,
            Chord = chord,
            Span = span,
            FrontalArea = frontal,
            FluidName = flow.Fluid.Name,
            Density = flow.Fluid.Density,
            Viscosity = flow.Fluid.DynamicViscosity,
            Velocity = flow.Velocity,
            AlphaDeg = flow.AlphaDeg,
            DynamicPressure = q,
            Reynolds = re,
            Mach = mach,
            Regime = FlowRegimes.Classify(re),
            Transition = settings.Transition,
            CL = cl,
            CLInviscid = viscousIters > 0 ? clInvPure : clInv,
            ViscousIterations = viscousIters,
            CD = cd,
            CDFriction = cdf,
            CDPressure = cdp,
            CDWave = cdWave,
            MachCritical = machCrit,
            CompressibilityModel = model,
            CM = cm,
            LiftPerSpan = q * chord * cl,
            DragPerSpan = q * chord * cd,
            MomentPerSpan = q * chord * chord * cm,
            CL3D = cl3,
            CD3D = cd3,
            Lift3D = lift3,
            Drag3D = drag3,
            CDFrontal = cdFrontal,
            XTransitionUpper = bl.Upper.XTransition,
            XTransitionLower = bl.Lower.XTransition,
            XSeparationUpper = bl.Upper.XSeparation,
            XSeparationLower = bl.Lower.XSeparation,
            Cp = cpPoints,
            Warnings = warnings,
            Solution = sol,
            BoundaryLayer = bl,
            WindBody = wind,
        };
    }

    private static double ForceY(PanelSolution s)
    {
        double fy = 0;
        for (int i = 0; i < s.Count; i++) fy -= s.Cp[i] * s.Normals[i].Y * s.Lengths[i];
        return fy;
    }

    /// <summary>
    /// В'язко-нев'язка взаємодія: δ* примежового шару → видув vn = d(Ue·δ*)/ds на панелях → новий розв'язок
    /// панельного методу → новий примежовий шар; нижня релаксація 0.5. null — розбіжність.
    /// </summary>
    private static (PanelSolution Sol, BoundaryLayerResult Bl, int Iterations)? Couple(IReadOnlyList<Vec2> nodes, PanelSolution sol,
        BoundaryLayerResult bl, double[] bodyX, double re, AnalysisSettings settings)
    {
        int n = sol.Count;
        var vn = new double[n];
        double clPrev = ForceY(sol), cl0 = clPrev;
        for (int it = 1; it <= 40; it++)
        {
            var target = Transpiration(sol, bl);
            double change = 0;
            for (int i = 0; i < n; i++)
            {
                double d = 0.5 * (target[i] - vn[i]);
                vn[i] += d;
                change = Math.Max(change, Math.Abs(d));
            }
            sol = PanelSolver.Solve(nodes, true, 0, vn);
            bl = BoundaryLayerSolver.Solve(sol, bodyX, re, settings.Transition, true);
            double cl = ForceY(sol);
            if (!double.IsFinite(cl) || Math.Abs(cl - cl0) > 0.4 * Math.Max(Math.Abs(cl0), 0.2)) return null;
            if (Math.Abs(cl - clPrev) < 1e-5 && change < 2e-5) return (sol, bl, it);
            clPrev = cl;
        }
        return (sol, bl, 40);
    }

    /// <summary>Видув на панелях vn = d(Ue·δ*)/ds уздовж кожної поверхні (за точкою відриву δ* заморожується).</summary>
    private static double[] Transpiration(PanelSolution sol, BoundaryLayerResult bl)
    {
        var vn = new double[sol.Count];
        foreach (var surf in new[] { bl.Upper, bl.Lower })
        {
            var st = surf.Stations;
            int m = st.Count;
            if (m < 3) continue;
            var flux = new double[m];
            double frozen = 0;
            bool sep = false;
            for (int k = 0; k < m; k++)
            {
                if (st[k].State == BlState.Separated || (surf.SeparationStation >= 0 && k >= surf.SeparationStation)) sep = true;
                double dstar = Math.Clamp(st[k].H * st[k].Theta, 0, 0.05);
                double f = Math.Abs(st[k].Ue) * dstar;
                if (!double.IsFinite(f)) f = frozen;
                if (sep) f = frozen; else frozen = f;
                flux[k] = f;
            }
            var sm = (double[])flux.Clone();
            for (int k = 1; k + 1 < m; k++) sm[k] = 0.25 * flux[k - 1] + 0.5 * flux[k] + 0.25 * flux[k + 1];
            for (int k = 0; k < m; k++)
            {
                int a = Math.Max(0, k - 1), b = Math.Min(m - 1, k + 1);
                double fa = k == 0 ? 0 : sm[a], sa = k == 0 ? 0 : st[a].S;
                double ds = st[b].S - sa;
                vn[st[k].Panel] = ds > 1e-9 ? (sm[b] - fa) / ds : 0;
            }
        }
        return vn;
    }

    private static void MarkSeparated(SurfaceBoundaryLayer s, double[] cpMod, bool[] sep)
    {
        if (s.SeparationStation < 0) return;
        double cpb = s.LaminarSeparation ? BasePressureLaminar : BasePressureTurbulent;
        for (int k = s.SeparationStation; k < s.Panels.Length; k++)
        {
            cpMod[s.Panels[k]] = cpb;
            sep[s.Panels[k]] = true;
        }
    }

    /// <summary>Від цього числа Маха — суто надзвуковий метод; між 1.0 і ним — інтерполяція.</summary>
    public const double SupersonicFrom = 1.2;

    /// <summary>Надзвукові коефіцієнти методом місцевого нахилу поверхні (у віконній системі, база — хорда).</summary>
    private static (double Cl, double Cd, double Cm, double[] Cp) Supersonic(PanelSolution sol, double mach)
    {
        int n = sol.Count;
        var cp = new double[n];
        double fx = 0, fy = 0, mz = 0;
        for (int i = 0; i < n; i++)
        {
            var nn = sol.Normals[i];
            double delta = Math.Asin(Math.Clamp(-nn.X, -1, 1));
            cp[i] = GasDynamics.SurfaceCp(mach, delta);
            double len = sol.Lengths[i];
            var c = sol.ControlPoints[i];
            double fxi = -cp[i] * nn.X * len, fyi = -cp[i] * nn.Y * len;
            fx += fxi;
            fy += fyi;
            mz += (c.X - MomentReference.X) * fyi - (c.Y - MomentReference.Y) * fxi;
        }
        return (fy, Math.Max(fx, 0), -mz, cp);
    }

    private static double SeparationFraction(SurfaceBoundaryLayer s) =>
        s.SeparationStation < 0 ? 1.0 : Math.Clamp(s.XSeparation, 0, 1);

    /// <summary>Поляра: серія розрахунків для діапазону кутів атаки.</summary>
    public static List<PolarPoint> Polar(Body2D body, Fluid fluid, double velocity, double alphaFrom, double alphaTo,
        double step, AnalysisSettings? settings = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var list = new List<PolarPoint>();
        step = Math.Max(Math.Abs(step), 0.05) * Math.Sign(alphaTo - alphaFrom == 0 ? 1 : alphaTo - alphaFrom);
        int count = (int)Math.Floor((alphaTo - alphaFrom) / step + 1e-9) + 1;
        for (int k = 0; k < count; k++)
        {
            ct.ThrowIfCancellationRequested();
            double a = alphaFrom + k * step;
            var r = Analyze(body, new FlowConditions(velocity, a, fluid), settings);
            list.Add(new PolarPoint(a, r.CL3D, r.CD3D, r.CM, r.XSeparationUpper, r.XSeparationLower));
            progress?.Report((k + 1.0) / count);
        }
        return list;
    }

    /// <summary>Серія розрахунків для діапазону швидкостей (зміна Re і режиму потоку).</summary>
    public static List<SpeedPoint> SpeedSweep(Body2D body, Fluid fluid, double alphaDeg, double vFrom, double vTo,
        double step, AnalysisSettings? settings = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var list = new List<SpeedPoint>();
        step = Math.Max(Math.Abs(step), 1e-3);
        int count = (int)Math.Floor((vTo - vFrom) / step + 1e-9) + 1;
        for (int k = 0; k < count; k++)
        {
            ct.ThrowIfCancellationRequested();
            double v = vFrom + k * step;
            if (v <= 0) continue;
            var r = Analyze(body, new FlowConditions(v, alphaDeg, fluid), settings);
            list.Add(new SpeedPoint(v, r.Reynolds, r.Mach, r.CL3D, r.CD3D, r.Lift3D, r.Drag3D, r.CDFrontal));
            progress?.Report((k + 1.0) / count);
        }
        return list;
    }

    /// <summary>Поле швидкості й тиску потенціального розв'язку на регулярній сітці навколо тіла.</summary>
    public static FlowFieldGrid SampleField(AnalysisResult result, int nx = 260)
    {
        var wind = result.WindBody ?? throw new InvalidOperationException("Немає геометрії розрахунку.");
        var sol = result.Solution ?? throw new InvalidOperationException("Немає розв'язку панельного методу.");
        var (x0, y0, x1, y1) = wind.Bounds;
        double w = x1 - x0, h = y1 - y0, size = Math.Max(w, h);
        double ax0 = x0 - 0.8 * size, ax1 = x1 + 1.4 * size;
        double yc = 0.5 * (y0 + y1), half = 0.5 * h + 0.75 * size;
        double dx = (ax1 - ax0) / (nx - 1);
        int ny = (int)(2 * half / dx) + 1;
        var grid = new FlowFieldGrid(nx, ny, ax0, yc - half, dx, dx) { Source = "Панельний метод (потенціальний потік)" };
        Parallel.For(0, ny, j =>
        {
            for (int i = 0; i < nx; i++)
            {
                int id = j * nx + i;
                var p = new Vec2(grid.X0 + i * dx, grid.Y0 + j * dx);
                if (wind.Contains(p)) { grid.Solid[id] = true; continue; }
                var v = sol.VelocityAt(p);
                grid.U[id] = (float)v.X;
                grid.V[id] = (float)v.Y;
                grid.Cp[id] = (float)Math.Max(1 - v.LengthSquared, -10);
            }
        });
        return grid;
    }
}
