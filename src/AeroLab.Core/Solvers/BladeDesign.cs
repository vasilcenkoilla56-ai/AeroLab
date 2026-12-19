using System.Collections.Concurrent;
using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Переріз лопаті для конструктора: відносний радіус r/R, хорда c/R, геометричний кут β (° до площини обертання),
/// профіль NACA 4-digit і стріловидність s/R — зсув чверті хорди по дузі назад (проти обертання; від'ємна — вперед).
/// Хорда й стріловидність віднесені до радіуса, тож зміна діаметра дає геометрично подібну лопать.
/// </summary>
public sealed record BladeSection(double RFrac, double ChordFrac, double BetaDeg, string Naca = "4412", double SweepFrac = 0);

/// <summary>Монотонна кубічна інтерполяція (PCHIP, Fritsch–Carlson): без викидів між вузлами таблиці.</summary>
public static class Pchip
{
    public static double Eval(IReadOnlyList<double> x, IReadOnlyList<double> y, double xq)
    {
        int n = x.Count;
        if (n == 0) return double.NaN;
        if (n == 1 || xq <= x[0]) return y[0];
        if (xq >= x[n - 1]) return y[n - 1];
        int i = 0;
        while (i < n - 2 && xq > x[i + 1]) i++;
        double h = x[i + 1] - x[i];
        if (h <= 0) return y[i];
        double d0 = Slope(x, y, i), d1 = Slope(x, y, i + 1);
        double t = (xq - x[i]) / h, t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * y[i] + (t3 - 2 * t2 + t) * h * d0 + (-2 * t3 + 3 * t2) * y[i + 1] + (t3 - t2) * h * d1;
    }

    private static double Delta(IReadOnlyList<double> x, IReadOnlyList<double> y, int k)
    {
        double h = x[k + 1] - x[k];
        return h > 0 ? (y[k + 1] - y[k]) / h : 0;
    }

    private static double Slope(IReadOnlyList<double> x, IReadOnlyList<double> y, int k)
    {
        int n = x.Count;
        if (n == 2) return Delta(x, y, 0);
        if (k == 0 || k == n - 1)
        {
            // кінцева похідна з трьох точок, обмежена так, щоб не з'являвся екстремум
            int a = k == 0 ? 0 : n - 2, b = k == 0 ? 1 : n - 3;
            double ha = x[a + 1] - x[a], hb = x[b + 1] - x[b], da = Delta(x, y, a), db = Delta(x, y, b);
            double d = ((2 * ha + hb) * da - ha * db) / (ha + hb);
            if (Math.Sign(d) != Math.Sign(da)) d = 0;
            else if (Math.Sign(da) != Math.Sign(db) && Math.Abs(d) > 3 * Math.Abs(da)) d = 3 * da;
            return d;
        }
        double d0 = Delta(x, y, k - 1), d1 = Delta(x, y, k);
        if (d0 * d1 <= 0) return 0;
        double h0 = x[k] - x[k - 1], h1 = x[k + 1] - x[k];
        double w1 = 2 * h1 + h0, w2 = h1 + 2 * h0;
        return (w1 + w2) / (w1 / d0 + w2 / d1);
    }
}

/// <summary>
/// Аеродинаміка лопаті по радіусу: таблиці cl(α), cd(α) профілів перерізів, кожна — при Re і M свого перерізу;
/// між перерізами коефіцієнти змішуються лінійно за радіусом. Проста лопать — одна таблиця на 0.75R.
/// </summary>
public sealed class BladeAirfoils
{
    private readonly double[] _r;
    private readonly AirfoilTable[] _t;

    public BladeAirfoils(AirfoilTable single)
    {
        _r = new[] { 0.0 };
        _t = new[] { single };
        Main = single;
    }

    /// <summary>radii — радіуси перерізів (м, за зростанням), tables — таблиця кожного перерізу, main — для 0.75R.</summary>
    public BladeAirfoils(double[] radii, AirfoilTable[] tables, AirfoilTable main)
    {
        if (radii.Length != tables.Length || radii.Length == 0) throw new ArgumentException("Кількість радіусів і таблиць не збігається.");
        _r = radii;
        _t = tables;
        Main = main;
    }

    /// <summary>Таблиця характерного перерізу (0.75R): розрахункова точка вітряка, оцінки.</summary>
    public AirfoilTable Main { get; }
    public IReadOnlyList<double> Radii => _r;
    public IReadOnlyList<AirfoilTable> Tables => _t;
    /// <summary>Кількість різних таблиць (однакові профілі при близьких Re спільні).</summary>
    public int DistinctCount => _t.Distinct().Count();

    public (double Cl, double Cd) Lookup(double r, double alphaDeg)
    {
        if (_t.Length == 1 || r <= _r[0]) { var (c0, d0, _) = _t[0].Lookup(alphaDeg); return (c0, d0); }
        if (r >= _r[^1]) { var (c1, d1, _) = _t[^1].Lookup(alphaDeg); return (c1, d1); }
        int i = 0;
        while (i < _r.Length - 2 && r > _r[i + 1]) i++;
        var a = _t[i].Lookup(alphaDeg);
        if (ReferenceEquals(_t[i], _t[i + 1])) return (a.Cl, a.Cd);
        var b = _t[i + 1].Lookup(alphaDeg);
        double t = (r - _r[i]) / Math.Max(_r[i + 1] - _r[i], 1e-12);
        return (a.Cl + t * (b.Cl - a.Cl), a.Cd + t * (b.Cd - a.Cd));
    }
}

/// <summary>Інтерполяція геометрії лопаті з таблиці перерізів.</summary>
public static class BladeShape
{
    /// <summary>Перерізи за зростанням r/R (без дублікатів радіуса).</summary>
    public static IReadOnlyList<BladeSection> Sorted(IReadOnlyList<BladeSection> s)
    {
        bool ok = true;
        for (int i = 1; i < s.Count && ok; i++) ok = s[i].RFrac > s[i - 1].RFrac;
        if (ok) return s;
        return s.GroupBy(x => Math.Round(x.RFrac, 6)).Select(g => g.First()).OrderBy(x => x.RFrac).ToList();
    }

    private static double Interp(IReadOnlyList<BladeSection> s, double rFrac, Func<BladeSection, double> f)
    {
        var x = new double[s.Count];
        var y = new double[s.Count];
        for (int i = 0; i < s.Count; i++) { x[i] = s[i].RFrac; y[i] = f(s[i]); }
        return Pchip.Eval(x, y, rFrac);
    }

    public static double ChordFrac(IReadOnlyList<BladeSection> s, double rFrac) => Math.Max(1e-5, Interp(Sorted(s), rFrac, x => x.ChordFrac));
    public static double BetaDeg(IReadOnlyList<BladeSection> s, double rFrac) => Interp(Sorted(s), rFrac, x => x.BetaDeg);
    public static double SweepFrac(IReadOnlyList<BladeSection> s, double rFrac) => Interp(Sorted(s), rFrac, x => x.SweepFrac);

    /// <summary>Профілі сусідніх перерізів і частка другого (лінійно за радіусом).</summary>
    public static (string A, string B, double T) Profile(IReadOnlyList<BladeSection> s0, double rFrac)
    {
        var s = Sorted(s0);
        if (rFrac <= s[0].RFrac) return (s[0].Naca, s[0].Naca, 0);
        if (rFrac >= s[^1].RFrac) return (s[^1].Naca, s[^1].Naca, 0);
        int i = 0;
        while (i < s.Count - 2 && rFrac > s[i + 1].RFrac) i++;
        double t = (rFrac - s[i].RFrac) / Math.Max(s[i + 1].RFrac - s[i].RFrac, 1e-12);
        return (s[i].Naca, s[i + 1].Naca, t);
    }

    /// <summary>Перерізи, що відтворюють просту лопать (лінійна хорда, сталий крок) — початок для конструктора.</summary>
    public static List<BladeSection> FromSimple(RotorGeometry g, IReadOnlyList<(double R, double Chord, double BetaDeg)>? stations = null)
    {
        double R = g.Radius, rh = Math.Clamp(g.HubDiameter / 2, 0.01 * R, 0.6 * R);
        var fr = new[] { rh / R, 0.3, 0.45, 0.6, 0.75, 0.9, 1.0 }.Where(f => f >= rh / R - 1e-9).Distinct().ToList();
        if (fr[1] - fr[0] < 0.05) fr.RemoveAt(1);
        var list = new List<BladeSection>();
        for (int i = 0; i < fr.Count; i++)
        {
            double r = fr[i] * R, c, b;
            if (stations != null)
            {
                var st = stations.MinBy(s => Math.Abs(s.R - r));
                c = st.Chord; b = st.BetaDeg - g.PitchOffsetDeg;
            }
            else
            {
                double t = Math.Clamp((r - rh) / Math.Max(R - rh, 1e-9), 0, 1);
                c = g.RootChord + (g.TipChord - g.RootChord) * t;
                b = Math.Atan(g.Pitch / (2 * Math.PI * r)) * 180 / Math.PI;
            }
            list.Add(new BladeSection(Math.Round(fr[i], 4), Math.Round(c / R, 5), Math.Round(b, 2), g.Naca, 0));
        }
        return list;
    }

    /// <summary>Перевірка таблиці перерізів; повертає текст помилки або null.</summary>
    public static string? Validate(IReadOnlyList<BladeSection> s)
    {
        if (s.Count < 2) return "Потрібно щонайменше два перерізи (корінь і кінець лопаті).";
        var sorted = s.OrderBy(x => x.RFrac).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            var x = sorted[i];
            if (!(x.RFrac >= 0 && x.RFrac <= 1)) return $"Переріз {i + 1}: r/R має бути від 0 до 1.";
            if (i > 0 && x.RFrac - sorted[i - 1].RFrac < 1e-4) return $"Два перерізи з однаковим r/R = {x.RFrac:0.###}.";
            if (!(x.ChordFrac > 0 && x.ChordFrac <= 1.5)) return $"Переріз r/R = {x.RFrac:0.###}: хорда c/R має бути від 0 до 1.5.";
            if (!(Math.Abs(x.BetaDeg) <= 89)) return $"Переріз r/R = {x.RFrac:0.###}: кут β має бути в межах ±89°.";
            if (!(Math.Abs(x.SweepFrac) <= 1)) return $"Переріз r/R = {x.RFrac:0.###}: стріловидність s/R — у межах ±1.";
            try { ShapeFactory.Naca4(x.Naca, 1, 20); }
            catch (FormatException e) { return $"Переріз r/R = {x.RFrac:0.###}: {e.Message}"; }
        }
        if (sorted[^1].RFrac < 0.95) return "Останній переріз має бути на кінці лопаті (r/R ≈ 1).";
        return null;
    }
}

/// <summary>Шаблон ротора: геометрія з перерізами, режим роботи й матеріал лопатей.</summary>
public sealed record RotorPreset(string Name, RotorGeometry Geometry, double Velocity, double Rpm, int Material, double FillPercent, string Note);

/// <summary>Готові шаблони гвинтів і вітряків (узагальнені, не копії конкретних виробів).</summary>
public static class RotorPresets
{
    public static IReadOnlyList<RotorPreset> All { get; } = Build();

    /// <summary>Перерізи зі сталим кроком H/D (β = atan(H/(πD·r/R)) + додаткова крутка).</summary>
    private static List<BladeSection> Pitched(double pitchRatio, double[] rf, double[] cf, string[] naca, double[]? sweep = null,
                                              double[]? extraTwist = null)
    {
        var list = new List<BladeSection>();
        for (int i = 0; i < rf.Length; i++)
        {
            double beta = Math.Atan(pitchRatio / (Math.PI * rf[i])) * 180 / Math.PI + (extraTwist?[i] ?? 0);
            list.Add(new BladeSection(rf[i], cf[i], Math.Round(beta, 2), naca[i], sweep?[i] ?? 0));
        }
        return list;
    }

    private static List<BladeSection> Table(double[] rf, double[] cf, double[] beta, string[] naca) =>
        rf.Select((r, i) => new BladeSection(r, cf[i], beta[i], naca[i])).ToList();

    private static List<RotorPreset> Build() => new()
    {
        new("Легкомоторний літак: 2 лоп., D 1.8 м, дерево",
            new RotorGeometry
            {
                Diameter = 1.8, HubDiameter = 0.25, Blades = 2, Naca = "4412", Pitch = 1.5,
                Sections = Pitched(0.833, new[] { 0.14, 0.25, 0.4, 0.55, 0.7, 0.85, 1.0 },
                                   new[] { 0.12, 0.14, 0.15, 0.145, 0.13, 0.11, 0.06 },
                                   new[] { "4440", "4430", "4420", "4415", "4412", "4410", "4409" }),
            }, 50, 2400, 0, 100, "Класичний дерев'яний гвинт: товстий корінь, еліптична хорда."),
        new("Транспортний турбогвинт: 4 лоп., D 4.1 м, алюміній",
            new RotorGeometry
            {
                Diameter = 4.1, HubDiameter = 0.8, Blades = 4, Naca = "2412", Pitch = 10,
                Sections = Pitched(2.45, new[] { 0.2, 0.3, 0.45, 0.6, 0.75, 0.9, 1.0 },
                                   new[] { 0.17, 0.19, 0.2, 0.19, 0.17, 0.14, 0.09 },
                                   new[] { "4418", "2415", "2412", "2410", "2408", "2407", "2406" }),
            }, 140, 1020, 1, 60, "Важкий гвинт крейсерського режиму ~500 км/год: широкі лопаті, тонкі кінці."),
        new("Шаблеподібний 6 лоп., D 3.9 м, вуглепластик",
            new RotorGeometry
            {
                Diameter = 3.9, HubDiameter = 0.75, Blades = 6, Naca = "2410", Pitch = 9.75,
                Sections = Pitched(2.5, new[] { 0.2, 0.3, 0.45, 0.6, 0.75, 0.9, 1.0 },
                                   new[] { 0.1, 0.14, 0.17, 0.17, 0.15, 0.11, 0.05 },
                                   new[] { "4421", "4416", "2412", "2410", "2408", "2406", "2405" },
                                   sweep: new[] { 0, -0.02, -0.03, -0.01, 0.04, 0.12, 0.2 }),
            }, 150, 1100, 2, 45, "Стріловидні назад кінці лопатей зменшують хвильові втрати й шум."),
        new("Дрон 10×4.5″: 2 лоп., пластик",
            new RotorGeometry
            {
                Diameter = 0.254, HubDiameter = 0.024, Blades = 2, Naca = "4410", Pitch = 0.1143,
                Sections = Pitched(0.45, new[] { 0.19, 0.3, 0.45, 0.6, 0.75, 0.9, 1.0 },
                                   new[] { 0.14, 0.17, 0.17, 0.155, 0.13, 0.1, 0.05 },
                                   new[] { "4412", "4412", "4410", "4410", "4408", "4407", "4406" }),
            }, 8, 7000, 5, 100, "Малий Re (~10⁵): профільний опір помітно більший, ніж у великих гвинтів."),
        new("Осьовий вентилятор: 9 лоп., D 0.8 м, велика втулка",
            new RotorGeometry
            {
                Diameter = 0.8, HubDiameter = 0.32, Blades = 9, Naca = "4412", Pitch = 0.5,
                Sections = Table(new[] { 0.4, 0.55, 0.7, 0.85, 1.0 }, new[] { 0.22, 0.21, 0.2, 0.19, 0.18 },
                                 new[] { 36, 29, 25, 22.5, 20.5 }, new[] { "4412", "4412", "4411", "4410", "4410" }),
            }, 10, 1450, 1, 100, "Багато лопатей і велика втулка: висока заповненість диска."),
        new("Вітряк: 3 лоп., D 10 м, склопластик",
            new RotorGeometry
            {
                Mode = RotorMode.WindTurbine, Diameter = 10, HubDiameter = 1, Blades = 3, Naca = "4412", DesignTsr = 7,
                Sections = Table(new[] { 0.1, 0.2, 0.3, 0.45, 0.6, 0.75, 0.9, 1.0 },
                                 new[] { 0.1, 0.128, 0.1, 0.072, 0.055, 0.045, 0.038, 0.028 },
                                 new[] { 25, 17.7, 11, 5.7, 2.9, 1.2, 0, -0.6 },
                                 new[] { "4421", "4418", "4415", "4413", "4412", "4412", "4412", "4412" }),
            }, 8, 107, 3, 25, "Лопать, близька до оптимальної Шмітца при λ = 7, з товстим коренем."),
        new("Великий вітряк: 3 лоп., D 80 м (важкі лопаті)",
            new RotorGeometry
            {
                Mode = RotorMode.WindTurbine, Diameter = 80, HubDiameter = 6, Blades = 3, Naca = "4415", DesignTsr = 8,
                Sections = Table(new[] { 0.075, 0.2, 0.35, 0.5, 0.7, 0.85, 1.0 },
                                 new[] { 0.085, 0.095, 0.07, 0.051, 0.037, 0.031, 0.016 },
                                 new[] { 28, 15.3, 7.1, 3.4, 0.75, -0.4, -1.25 },
                                 new[] { "4440", "4430", "4425", "4421", "4418", "4415", "4412" }),
            }, 11, 21, 3, 18, "Мегаватний ротор: маса лопаті — тонни, відцентрові й згинальні навантаження вирішальні."),
    };
}

/// <summary>Матеріал лопаті: густина і допустиме напруження (межа текучості або міцності для композитів).</summary>
public sealed record BladeMaterial(string Name, double Density, double StrengthMPa);

/// <summary>Напруження в перерізі лопаті на радіусі R (від відцентрової сили і згину від тяги та моменту).</summary>
public sealed record BladeStress(double R, double Centrifugal, double FlapMoment, double EdgeMoment, double StressMPa);

/// <summary>Маса й міцність лопатей ротора.</summary>
public sealed class BladeStructureResult
{
    public required BladeMaterial Material { get; init; }
    public required double FillPercent { get; init; }
    public required double BladeMass { get; init; }
    public required double RotorMass { get; init; }
    /// <summary>Момент інерції лопатей відносно осі, кг·м².</summary>
    public required double Inertia { get; init; }
    public required double RootCentrifugal { get; init; }
    public required double RootFlapMoment { get; init; }
    public required double RootEdgeMoment { get; init; }
    public required double MaxStressMPa { get; init; }
    public required double MaxStressR { get; init; }
    public required double SafetyFactor { get; init; }
    /// <summary>Кінетична енергія обертання, Дж.</summary>
    public required double SpinEnergy { get; init; }
    public required List<BladeStress> Stations { get; init; }
}

/// <summary>
/// Маса й міцність лопаті (балкова модель): переріз — профіль NACA (площа й моменти інерції з контуру),
/// заповнений на частку φ (порожниста лопать — подібний внутрішній контур: A·φ, I·(1 − (1 − φ)²)).
/// Відцентрова сила F(r₀) = ∫ρA·ω²r dr, згинальні моменти від тяги й колової сили лопаті
/// M(r₀) = ∫f(r)(r − r₀) dr, розкладені на осі перерізу (кут β): σ = F/A + M_flap·y/I_xx + M_edge·x/I_yy.
/// </summary>
public static class BladeStructure
{
    public static IReadOnlyList<BladeMaterial> Materials { get; } = new BladeMaterial[]
    {
        new("Деревина (шпон бука/берези)", 700, 70),
        new("Алюмінієвий сплав (Д16Т / 2024)", 2780, 300),
        new("Вуглепластик", 1550, 600),
        new("Склопластик", 1900, 250),
        new("Сталь легована", 7850, 650),
        new("Пластик (нейлон зі скловолокном)", 1350, 90),
        new("Титановий сплав", 4430, 830),
    };

    /// <summary>Площа, моменти інерції (відносно центру ваги, вісь x — уздовж хорди) і найдальші точки для хорди 1.</summary>
    public readonly record struct Props(double Area, double Ixx, double Iyy, double YMax, double XMax);

    private static readonly ConcurrentDictionary<string, Props> Cache = new();

    public static Props SectionProps(string naca) => Cache.GetOrAdd(naca.Trim(), code =>
    {
        var p = ShapeFactory.Naca4(code, 1, 160).Points;
        int n = p.Count;
        double a = 0, cx = 0, cy = 0, ixx = 0, iyy = 0;
        for (int i = 0; i < n; i++)
        {
            var u = p[i];
            var v = p[(i + 1) % n];
            double cr = u.X * v.Y - v.X * u.Y;
            a += cr;
            cx += (u.X + v.X) * cr;
            cy += (u.Y + v.Y) * cr;
            ixx += (u.Y * u.Y + u.Y * v.Y + v.Y * v.Y) * cr;
            iyy += (u.X * u.X + u.X * v.X + v.X * v.X) * cr;
        }
        a *= 0.5;
        cx /= 6 * a;
        cy /= 6 * a;
        ixx = ixx / 12 - a * cy * cy;
        iyy = iyy / 12 - a * cx * cx;
        double s = Math.Sign(a);
        double ym = p.Max(q => Math.Abs(q.Y - cy)), xm = p.Max(q => Math.Abs(q.X - cx));
        return new Props(Math.Abs(a), s * ixx, s * iyy, ym, xm);
    });

    /// <summary>Властивості перерізу (хорда 1) на радіусі r — з профілів сусідніх перерізів.</summary>
    public static Props PropsAt(RotorGeometry g, double r)
    {
        if (!g.HasSections) return SectionProps(g.Naca);
        var (na, nb, t) = BladeShape.Profile(g.Sections!, r / g.Radius);
        var a = SectionProps(na);
        if (na == nb || t <= 0) return a;
        var b = SectionProps(nb);
        return new Props(a.Area + t * (b.Area - a.Area), a.Ixx + t * (b.Ixx - a.Ixx), a.Iyy + t * (b.Iyy - a.Iyy),
                         a.YMax + t * (b.YMax - a.YMax), a.XMax + t * (b.XMax - a.XMax));
    }

    public static BladeStructureResult Analyze(RotorResult r, BladeMaterial m, double fillPercent)
    {
        var g = r.Rotor;
        var el = r.Elements;
        int n = el.Count, B = Math.Max(1, g.Blades);
        double phi = Math.Clamp(fillPercent / 100, 0.01, 1), phiI = 1 - (1 - phi) * (1 - phi);
        double rh = Math.Clamp(g.HubDiameter / 2, 0.01 * g.Radius, 0.6 * g.Radius);
        double dr = (g.Radius - rh) / n;
        double omega = r.Point.Rpm * 2 * Math.PI / 60;

        // погонна маса, сила тяги й колова сила однієї лопаті в елементах
        var mass = new double[n];
        var ft = new double[n];
        var fq = new double[n];
        for (int k = 0; k < n; k++)
        {
            var e = el[k];
            var pr = PropsAt(g, e.R);
            mass[k] = m.Density * phi * pr.Area * e.Chord * e.Chord;
            ft[k] = e.DTdr / B;
            fq[k] = e.R > 0 ? e.DQdr / (B * e.R) : 0;
        }
        double bladeMass = mass.Sum() * dr;
        double inertia = B * el.Select((e, k) => mass[k] * e.R * e.R).Sum() * dr;

        var stations = new List<BladeStress>(n);
        double maxS = 0, maxR = rh;
        for (int k = 0; k < n; k++)
        {
            double r0 = rh + k * dr;
            double fc = 0, mt = 0, mq = 0;
            for (int j = k; j < n; j++)
            {
                double rj = el[j].R;
                fc += mass[j] * omega * omega * rj * dr;
                mt += ft[j] * (rj - r0) * dr;
                mq += fq[j] * (rj - r0) * dr;
            }
            // геометрія перерізу на r0: хорда й кут — з найближчого елемента (на корені — перший)
            var e0 = el[k];
            double c = e0.Chord, b = e0.BetaDeg * Math.PI / 180;
            var pr = PropsAt(g, r0);
            double area = phi * pr.Area * c * c, ixx = phiI * pr.Ixx * Math.Pow(c, 4), iyy = phiI * pr.Iyy * Math.Pow(c, 4);
            double mFlap = Math.Abs(mt * Math.Cos(b) + mq * Math.Sin(b));
            double mEdge = Math.Abs(-mt * Math.Sin(b) + mq * Math.Cos(b));
            double sigma = fc / area + mFlap * pr.YMax * c / ixx + mEdge * pr.XMax * c / iyy;
            double mpa = sigma / 1e6;
            stations.Add(new BladeStress(r0, fc, mFlap, mEdge, mpa));
            if (mpa > maxS) { maxS = mpa; maxR = r0; }
        }
        var root = stations[0];
        return new BladeStructureResult
        {
            Material = m, FillPercent = phi * 100, BladeMass = bladeMass, RotorMass = B * bladeMass, Inertia = inertia,
            RootCentrifugal = root.Centrifugal, RootFlapMoment = root.FlapMoment, RootEdgeMoment = root.EdgeMoment,
            MaxStressMPa = maxS, MaxStressR = maxR, SafetyFactor = maxS > 0 ? m.StrengthMPa / maxS : double.PositiveInfinity,
            SpinEnergy = 0.5 * inertia * omega * omega, Stations = stations,
        };
    }
}
