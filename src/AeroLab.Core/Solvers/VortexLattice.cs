using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Results;

namespace AeroLab.Core.Solvers;

/// <summary>Трапецієподібне крило: стрілоподібність по лінії ¼ хорд, поперечне V, лінійна геометрична закрутка.</summary>
public sealed record WingGeometry
{
    public double Span { get; init; } = 10;
    public double RootChord { get; init; } = 1.6;
    public double TaperRatio { get; init; } = 0.6;
    public double SweepDeg { get; init; }
    public double DihedralDeg { get; init; } = 3;
    /// <summary>Кут закрутки на законцовці відносно кореня (від'ємний — «washout»).</summary>
    public double TwistTipDeg { get; init; } = -2;
    public string Naca { get; init; } = "2412";
    public int SpanPanels { get; init; } = 40;
    public int ChordPanels { get; init; } = 6;

    public double TipChord => RootChord * TaperRatio;
    public double Area => Span * (RootChord + TipChord) / 2;
    public double AspectRatio => Span * Span / Area;
    public double Mac => 2.0 / 3 * RootChord * (1 + TaperRatio + TaperRatio * TaperRatio) / (1 + TaperRatio);
    public double MacSpanPosition => Span / 6 * (1 + 2 * TaperRatio) / (1 + TaperRatio);
    public double ChordAt(double yAbs) => RootChord * (1 - (1 - TaperRatio) * Math.Min(yAbs / (Span / 2), 1));
    public double LeadingEdgeX(double yAbs) => 0.25 * RootChord + yAbs * Math.Tan(SweepDeg * Math.PI / 180) - 0.25 * ChordAt(yAbs);
    public double ZAt(double yAbs) => yAbs * Math.Tan(DihedralDeg * Math.PI / 180);
    public double TwistAt(double yAbs) => TwistTipDeg * Math.Min(yAbs / (Span / 2), 1);

    /// <summary>Нахил середньої лінії NACA 4 у точці x/c.</summary>
    public double CamberSlope(double xc)
    {
        string c = Naca.Trim();
        if (c.Length != 4 || !c.All(char.IsDigit)) return 0;
        double m = (c[0] - '0') / 100.0, p = (c[1] - '0') / 10.0;
        if (m <= 0 || p <= 0) return 0;
        return xc < p ? 2 * m / (p * p) * (p - xc) : 2 * m / ((1 - p) * (1 - p)) * (p - xc);
    }
}

/// <summary>Панель решітки (аеродинамічні осі: x — назад за потоком, y — праворуч, z — вгору).</summary>
public sealed record VlmPanel(Vec3 C00, Vec3 C10, Vec3 C11, Vec3 C01, Vec3 BoundA, Vec3 BoundB, Vec3 Control, Vec3 Normal,
                              int Strip, int Row, double ChordLength);

public sealed record VlmPolarPoint(double AlphaDeg, double CL, double CDi, double CDp, double CM)
{
    public double CD => CDi + CDp;
    public double LiftToDrag => CD > 0 ? CL / CD : double.NaN;
}

public sealed class VlmResult
{
    public required WingGeometry Wing { get; init; }
    public required VlmPanel[] Panels { get; init; }
    public required double AlphaDeg { get; init; }
    public required double Velocity { get; init; }
    public required double DynamicPressure { get; init; }
    public required double Reynolds { get; init; }
    public required double Mach { get; init; }
    public required double CL { get; init; }
    public required double CDi { get; init; }
    public required double CDp { get; init; }
    public double CD => CDi + CDp;
    public double LiftToDrag => CD > 0 ? CL / CD : double.NaN;
    public required double CM { get; init; }
    public required double Oswald { get; init; }
    public required double LiftSlope { get; init; }
    /// <summary>Аеродинамічний фокус (нейтральна точка) у частках САХ від її передньої кромки.</summary>
    public required double NeutralPointMac { get; init; }
    public required double ZeroLiftAlpha { get; init; }
    public required double AlphaStall { get; init; }
    public required double CLMax { get; init; }
    public required double StallStationEta { get; init; }
    public required double SectionClMax { get; init; }
    public required double[] StripEta { get; init; }
    public required double[] StripChord { get; init; }
    public required double[] StripCl { get; init; }
    public required double[] StripCd { get; init; }
    public required double[] PanelDeltaCp { get; init; }
    public required List<VlmPolarPoint> Polar { get; init; }
    public required List<string> Warnings { get; init; }
    public double Lift => CL * DynamicPressure * Wing.Area;
    public double Drag => CD * DynamicPressure * Wing.Area;
    public double InducedDrag => CDi * DynamicPressure * Wing.Area;
}

/// <summary>
/// Метод вихрової решітки (VLM): підковоподібні вихори на серединній поверхні, ¼–¾-правило,
/// граничні умови з урахуванням кривизни середньої лінії й закрутки, індуктивний опір у площині Трефтца,
/// профільний опір за теорією смуг (таблиця профілю), початок зриву — метод критичної секції.
/// </summary>
public static class VortexLattice
{
    public static VlmResult Analyze(WingGeometry w, FlowConditions flow, TransitionMode transition = TransitionMode.Auto,
        double alphaFrom = -4, double alphaTo = 16, double alphaStep = 1, AirfoilTable? table = null)
    {
        var warnings = new List<string>();
        int ns = Math.Max(4, w.SpanPanels / 2 * 2), nc = Math.Max(1, w.ChordPanels);
        double b = w.Span, half = b / 2;

        // ---- геометрія решітки
        var edgeY = new double[ns + 1];
        for (int e = 0; e <= ns; e++) edgeY[e] = -half * Math.Cos(Math.PI * e / ns);
        Vec3 Pt(double y, double xi)
        {
            double ya = Math.Abs(y);
            return new Vec3(w.LeadingEdgeX(ya) + xi * w.ChordAt(ya), y, w.ZAt(ya));
        }
        double sinD = Math.Sin(w.DihedralDeg * Math.PI / 180), cosD = Math.Cos(w.DihedralDeg * Math.PI / 180);
        var panels = new VlmPanel[ns * nc];
        for (int s = 0; s < ns; s++)
        for (int k = 0; k < nc; k++)
        {
            double xi0 = (double)k / nc, xi1 = (double)(k + 1) / nc, dxi = xi1 - xi0;
            // контрольна точка — посередині смуги за косинусною змінною (розбиття Мультгоппа)
            double y0 = edgeY[s], y1 = edgeY[s + 1], ym = -half * Math.Cos(Math.PI * (s + 0.5) / ns);
            var a = Pt(y0, xi0 + 0.25 * dxi);
            var bb = Pt(y1, xi0 + 0.25 * dxi);
            double xiCp = xi0 + 0.75 * dxi;
            var cp = Pt(ym, xiCp);
            double phi = Math.Atan(w.CamberSlope(xiCp)) - w.TwistAt(Math.Abs(ym)) * Math.PI / 180;
            double n0x = -Math.Sin(phi), n0z = Math.Cos(phi);
            double side = ym >= 0 ? 1 : -1;
            var normal = new Vec3(n0x, -side * n0z * sinD, n0z * cosD);
            panels[s * nc + k] = new VlmPanel(Pt(y0, xi0), Pt(y0, xi1), Pt(y1, xi1), Pt(y1, xi0), a, bb, cp, normal,
                                              s, k, dxi * w.ChordAt(Math.Abs(ym)));
        }

        // ---- матриця впливу і два базисні розв'язки (V = x̂ та V = ẑ)
        int n = panels.Length;
        double far = 200 * (b + w.RootChord);
        var aic = new double[n, n];
        Parallel.For(0, n, i =>
        {
            var pc = panels[i].Control;
            for (int j = 0; j < n; j++)
                aic[i, j] = Vec3.Dot(Horseshoe(pc, panels[j].BoundA, panels[j].BoundB, far), panels[i].Normal);
        });
        var rhs0 = new double[n];
        var rhs1 = new double[n];
        for (int i = 0; i < n; i++) { rhs0[i] = -panels[i].Normal.X; rhs1[i] = -panels[i].Normal.Z; }
        var g0 = LinearAlgebra.Solve((double[,])aic.Clone(), rhs0);
        var g1 = LinearAlgebra.Solve((double[,])aic.Clone(), rhs1);

        // ---- смуги
        var stripY = new double[ns];
        var stripW = new double[ns];
        var stripC = new double[ns];
        for (int s = 0; s < ns; s++)
        {
            stripY[s] = -half * Math.Cos(Math.PI * (s + 0.5) / ns);
            stripW[s] = edgeY[s + 1] - edgeY[s];
            stripC[s] = w.ChordAt(Math.Abs(stripY[s]));
        }
        double S = w.Area, mac = w.Mac;
        double yMac = w.MacSpanPosition;
        var momentRef = new Vec3(w.LeadingEdgeX(yMac) + 0.25 * mac, 0, 0);

        double mach = flow.Mach;
        double pg = mach < 0.7 ? 1 / Math.Sqrt(1 - mach * mach) : 1 / Math.Sqrt(1 - 0.49);
        if (mach >= 0.7) warnings.Add($"M = {mach:0.00}: поправка Прандтля–Глауерта обмежена M = 0.7; VLM — лінійна дозвукова теорія.");

        // розв'язок при куті α (Γ на одиничну швидкість)
        (double cl, double cdi, double cm, double[] stripCl, double[] gamma) Solve(double alphaDeg)
        {
            double ar = alphaDeg * Math.PI / 180, ca = Math.Cos(ar), sa = Math.Sin(ar);
            var gam = new double[n];
            for (int i = 0; i < n; i++) gam[i] = (ca * g0[i] + sa * g1[i]) * pg;
            var vInf = new Vec3(ca, 0, sa);
            var liftDir = new Vec3(-sa, 0, ca);
            double lift = 0, my = 0;
            var stripG = new double[ns];
            for (int j = 0; j < n; j++)
            {
                var p = panels[j];
                var f = Vec3.Cross(vInf, p.BoundB - p.BoundA) * (2 * gam[j]); // сила / q
                lift += Vec3.Dot(f, liftDir);
                var r = (p.BoundA + p.BoundB) * 0.5 - momentRef;
                my += r.Z * f.X - r.X * f.Z;
                stripG[p.Strip] += gam[j];
            }
            // площина Трефтца
            double di = 0;
            for (int s = 0; s < ns; s++)
            {
                double wv = 0;
                for (int e = 0; e <= ns; e++)
                {
                    double ge = (e > 0 ? stripG[e - 1] : 0) - (e < ns ? stripG[e] : 0);
                    wv += ge / (2 * Math.PI * (stripY[s] - edgeY[e]));
                }
                di -= stripG[s] * wv * stripW[s];
            }
            var scl = new double[ns];
            for (int s = 0; s < ns; s++) scl[s] = 2 * stripG[s] / stripC[s];
            return (lift / S, di / S, my / (S * mac), scl, gam);
        }

        // ---- таблиця профілю для смуг
        double reMac = flow.Reynolds(mac);
        table ??= AirfoilTable.Build(ShapeFactory.Naca4(w.Naca, 1, 120), reMac, Math.Min(mach, 0.6), transition);
        double CdpOf(double[] scl)
        {
            double sum = 0;
            for (int s = 0; s < ns; s++) sum += table.CdAtCl(scl[s]) * stripC[s] * stripW[s];
            return sum / S;
        }

        var main = Solve(flow.AlphaDeg);
        var s0 = Solve(0);
        var s1 = Solve(1);
        double slopeDeg = s1.cl - s0.cl;
        double a0 = slopeDeg != 0 ? -s0.cl / slopeDeg : 0;
        double dcmdcl = slopeDeg != 0 ? (s1.cm - s0.cm) / slopeDeg : 0;
        double npMac = 0.25 - dcmdcl;

        // ---- метод критичної секції: при якому α перша смуга досягає cl_max профілю
        double alphaStall = double.NaN, etaStall = double.NaN;
        for (int s = 0; s < ns; s++)
        {
            double d = s1.stripCl[s] - s0.stripCl[s];
            if (d <= 1e-9) continue;
            double aS = (table.ClMax - s0.stripCl[s]) / d;
            if (!double.IsFinite(alphaStall) || aS < alphaStall) { alphaStall = aS; etaStall = Math.Abs(stripY[s]) / half; }
        }
        double clMax = double.IsFinite(alphaStall) ? Solve(alphaStall).cl : double.NaN;
        if (double.IsFinite(alphaStall) && flow.AlphaDeg > alphaStall)
            warnings.Add($"α = {flow.AlphaDeg:0.#}° вище кута початку зриву ({alphaStall:0.#}°) — лінійна теорія завищує CL.");
        if (double.IsFinite(etaStall))
            warnings.Add(etaStall > 0.6
                ? $"Зрив почнеться біля законцовки (y/(b/2) = {etaStall:0.00}) — небезпечно для поперечної керованості; збільште закрутку (washout) або звуження."
                : $"Зрив почнеться ближче до кореня (y/(b/2) = {etaStall:0.00}) — сприятливо для елеронів.");

        double cdi = main.cdi, cl = main.cl;
        double oswald = cdi > 1e-9 ? cl * cl / (Math.PI * w.AspectRatio * cdi) : double.NaN;
        var stripCd = main.stripCl.Select(c => table.CdAtCl(c)).ToArray();
        var dcp = new double[n];
        for (int j = 0; j < n; j++) dcp[j] = 2 * main.gamma[j] / panels[j].ChordLength;

        var polar = new List<VlmPolarPoint>();
        if (alphaStep > 0)
            for (double a = alphaFrom; a <= alphaTo + 1e-9; a += alphaStep)
            {
                var r = Solve(a);
                polar.Add(new VlmPolarPoint(a, r.cl, r.cdi, CdpOf(r.stripCl), r.cm));
            }

        return new VlmResult
        {
            Wing = w, Panels = panels, AlphaDeg = flow.AlphaDeg, Velocity = flow.Velocity, DynamicPressure = flow.DynamicPressure,
            Reynolds = reMac, Mach = mach, CL = cl, CDi = cdi, CDp = CdpOf(main.stripCl), CM = main.cm, Oswald = oswald,
            LiftSlope = slopeDeg * 180 / Math.PI, NeutralPointMac = npMac, ZeroLiftAlpha = a0,
            AlphaStall = alphaStall, CLMax = clMax, StallStationEta = etaStall, SectionClMax = table.ClMax,
            StripEta = stripY.Select(y => y / half).ToArray(), StripChord = stripC, StripCl = main.stripCl, StripCd = stripCd,
            PanelDeltaCp = dcp, Polar = polar, Warnings = warnings,
        };
    }

    /// <summary>Швидкість від підковоподібного вихору одиничної інтенсивності: ∞ → A → B → ∞ (сліди вздовж +x).</summary>
    public static Vec3 Horseshoe(Vec3 p, Vec3 a, Vec3 b, double far)
    {
        var aFar = new Vec3(a.X + far, a.Y, a.Z);
        var bFar = new Vec3(b.X + far, b.Y, b.Z);
        return Segment(p, aFar, a) + Segment(p, a, b) + Segment(p, b, bFar);
    }

    /// <summary>Біо–Савар для відрізка вихору P1 → P2 (Katz & Plotkin).</summary>
    public static Vec3 Segment(Vec3 p, Vec3 p1, Vec3 p2)
    {
        var r1 = p - p1;
        var r2 = p - p2;
        var r0 = p2 - p1;
        var c = Vec3.Cross(r1, r2);
        double c2 = Vec3.Dot(c, c);
        double l1 = r1.Length, l2 = r2.Length;
        if (c2 < 1e-12 * Math.Max(Vec3.Dot(r0, r0), 1e-12) || l1 < 1e-12 || l2 < 1e-12) return default;
        double k = Vec3.Dot(r0, r1 / l1 - r2 / l2) / (4 * Math.PI * c2);
        return c * k;
    }
}
