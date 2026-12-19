using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;

namespace AeroLab.Core.Solvers;

public enum RotorMode { Propeller, WindTurbine }

/// <summary>
/// Геометрія ротора. Проста лопать: гвинт — лінійна хорда і сталий геометричний крок, вітряк — оптимальна лопать Шмітца.
/// Якщо задано таблицю перерізів <see cref="Sections"/>, хорда, крутка, профіль і стріловидність беруться з неї.
/// </summary>
public sealed record RotorGeometry
{
    /// <summary>Перерізи лопаті (конструктор); null або менше двох — проста лопать.</summary>
    public IReadOnlyList<BladeSection>? Sections { get; init; }
    public bool HasSections => Sections is { Count: >= 2 };
    /// <summary>Стріловидність (зсув чверті хорди назад по дузі), м.</summary>
    public double SweepAt(double r) => HasSections ? BladeShape.SweepFrac(Sections!, r / Radius) * Radius : 0;
    /// <summary>Профілі на радіусі r: два сусідні перерізи і частка другого.</summary>
    public (string A, string B, double T) ProfileAt(double r) => HasSections ? BladeShape.Profile(Sections!, r / Radius) : (Naca, Naca, 0);
    /// <summary>Підпис профілю(-ів) лопаті.</summary>
    public string ProfileLabel
    {
        get
        {
            if (!HasSections) return "NACA " + Naca;
            var s = BladeShape.Sorted(Sections!);
            return s[0].Naca == s[^1].Naca && s.All(x => x.Naca == s[0].Naca) ? "NACA " + s[0].Naca : $"NACA {s[0].Naca}→{s[^1].Naca}";
        }
    }

    public RotorMode Mode { get; init; } = RotorMode.Propeller;
    public double Diameter { get; init; } = 1.8;
    public double HubDiameter { get; init; } = 0.25;
    public int Blades { get; init; } = 2;
    public string Naca { get; init; } = "4412";
    public double RootChord { get; init; } = 0.16;
    public double TipChord { get; init; } = 0.08;
    /// <summary>Геометричний крок гвинта, м: кут лопаті β(r) = atan(H / 2πr).</summary>
    public double Pitch { get; init; } = 1.5;
    /// <summary>Розрахункова швидохідність вітряка λ = ΩR/V.</summary>
    public double DesignTsr { get; init; } = 7;
    /// <summary>Додатковий кут установки лопатей, ° (для вітряка — «pitch»).</summary>
    public double PitchOffsetDeg { get; init; }
    public int Elements { get; init; } = 30;
    public double Radius => Diameter / 2;
}

public sealed record BladeElement(double R, double Chord, double BetaDeg, double AlphaDeg, double Cl, double Cd,
                                  double DTdr, double DQdr, double AxialInduction);

public sealed record RotorPoint(double V, double Rpm, double Thrust, double Torque, double Power, double Efficiency,
                                double CT, double CP, double AdvanceOrTsr);

public sealed class RotorResult
{
    public required RotorGeometry Rotor { get; init; }
    public required RotorPoint Point { get; init; }
    public required List<BladeElement> Elements { get; init; }
    public required List<RotorPoint> Sweep { get; init; }
    public required double TipMach { get; init; }
    public required double Reynolds { get; init; }
    public required List<string> Notes { get; init; }
}

/// <summary>Теорія елемента лопаті з імпульсом (BEMT): втрати Прандтля на кінці й біля втулки, поправка Глауерта.</summary>
public static class Bemt
{
    /// <summary>Характерні Re і швидкість обтікання перерізу на 0.75R.</summary>
    private static (double Re, double W75, double C75) Section75(RotorGeometry g, Fluid fluid, double velocity, double omega)
    {
        double r75 = 0.75 * g.Radius, c75 = ChordAt(g, r75, null);
        double w75 = g.Mode == RotorMode.Propeller
            ? Math.Sqrt(velocity * velocity + Math.Pow(omega * r75, 2))
            : velocity * Math.Sqrt(1 + Math.Pow(0.75 * g.DesignTsr, 2));
        return (fluid.Density * w75 * c75 / fluid.DynamicViscosity, w75, c75);
    }

    /// <summary>Таблиця профілю лопаті при характерному Re (0.75R) — для простої лопаті.</summary>
    public static AirfoilTable BuildTable(RotorGeometry g, Fluid fluid, double velocity, double rpm)
    {
        var (re, w75, c75) = Section75(g, fluid, velocity, rpm * 2 * Math.PI / 60);
        return AirfoilTable.Build(ShapeFactory.Naca4(g.Naca, 1, 120), re, Math.Min(0.6, w75 / fluid.SpeedOfSound),
                                  alphaFrom: -20, alphaTo: 25, aspectRatio: g.Radius / Math.Max(c75, 1e-6));
    }

    /// <summary>
    /// Таблиці профілів лопаті — спільні для BEMT і 3D-труби. Проста лопать — одна таблиця на 0.75R;
    /// лопать з перерізами — таблиця для кожного перерізу при його Re і M (однакові профілі при близьких Re — одна таблиця).
    /// </summary>
    public static BladeAirfoils BuildAirfoils(RotorGeometry g, Fluid fluid, double velocity, double rpm)
    {
        if (!g.HasSections) return new BladeAirfoils(BuildTable(g, fluid, velocity, rpm));
        var secs = BladeShape.Sorted(g.Sections!);
        double R = g.Radius, omega = rpm * 2 * Math.PI / 60;
        double c75 = ChordAt(g, 0.75 * R, null), aspect = R / Math.Max(c75, 1e-6);
        double va = g.Mode == RotorMode.WindTurbine ? 2.0 / 3 * velocity : velocity;
        var keys = secs.Select(s =>
        {
            double r = Math.Max(s.RFrac, 0.05) * R, c = s.ChordFrac * R;
            double w = Math.Sqrt(va * va + Math.Pow(omega * r, 2));
            double re = Math.Max(fluid.Density * w * c / fluid.DynamicViscosity, 1e4);
            double mach = Math.Min(0.6, w / fluid.SpeedOfSound);
            // 2 значущі цифри Re і крок 0.05 за M: близькі перерізи з однаковим профілем ділять таблицю
            double reR = double.Parse(re.ToString("0.0E+0", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
            return (Naca: s.Naca.Trim(), Re: reR, M: Math.Round(mach * 20) / 20);
        }).ToArray();
        var unique = keys.Distinct().ToArray();
        var built = new AirfoilTable[unique.Length];
        Parallel.For(0, unique.Length, i =>
            built[i] = AirfoilTable.Build(ShapeFactory.Naca4(unique[i].Naca, 1, 120), unique[i].Re, unique[i].M,
                                          alphaFrom: -20, alphaTo: 25, aspectRatio: aspect));
        var map = unique.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => built[p.i]);
        var tables = keys.Select(k => map[k]).ToArray();
        var radii = secs.Select(s => s.RFrac * R).ToArray();
        int i75 = Enumerable.Range(0, secs.Count).MinBy(i => Math.Abs(secs[i].RFrac - 0.75));
        return new BladeAirfoils(radii, tables, tables[i75]);
    }

    /// <summary>Хорда й кут установки лопаті на заданих радіусах (для вітряка — оптимальна лопать за таблицею).</summary>
    public static (double R, double Chord, double BetaDeg)[] Stations(RotorGeometry g, BladeAirfoils aero, IReadOnlyList<double> radii)
    {
        var design = g.Mode == RotorMode.WindTurbine ? DesignPoint(aero.Main) : (0.0, 0.0);
        return radii.Select(r => (r, ChordAt(g, r, design), BetaAt(g, r, design))).ToArray();
    }

    public static RotorResult Analyze(RotorGeometry g, Fluid fluid, double velocity, double rpm, BladeAirfoils? aero = null)
    {
        var notes = new List<string>();
        double R = g.Radius, rh = Math.Clamp(g.HubDiameter / 2, 0.01 * R, 0.6 * R);
        double omega = rpm * 2 * Math.PI / 60;
        var (re, _, _) = Section75(g, fluid, velocity, omega);
        double tipMach = Math.Sqrt(velocity * velocity + Math.Pow(omega * R, 2)) / fluid.SpeedOfSound;
        aero ??= BuildAirfoils(g, fluid, velocity, rpm);
        if (tipMach > 0.85) notes.Add($"Мах кінця лопаті {tipMach:0.00} — хвильові втрати не враховано, ККД завищено.");

        var design = g.Mode == RotorMode.WindTurbine ? DesignPoint(aero.Main) : (0.0, 0.0);
        var elements = Elements(g, aero, design, fluid, velocity, omega, rh);
        var point = Integrate(g, elements, fluid, velocity, rpm, rh);

        var sweep = new List<RotorPoint>();
        if (g.Mode == RotorMode.Propeller && rpm > 0)
        {
            double n = rpm / 60, jMax = 1.6 * g.Pitch / g.Diameter + 0.3;
            for (int k = 0; k <= 40; k++)
            {
                double v = jMax * k / 40 * n * g.Diameter;
                var p = Integrate(g, Elements(g, aero, design, fluid, v, omega, rh), fluid, v, rpm, rh);
                sweep.Add(p);
                if (p.Thrust < -0.05 * Math.Abs(point.Thrust) && k > 4) break;
            }
        }
        else if (g.Mode == RotorMode.WindTurbine && velocity > 0)
        {
            for (int k = 1; k <= 40; k++)
            {
                double tsr = 0.5 + k * 0.3;
                double rp = tsr * velocity / R * 60 / (2 * Math.PI);
                sweep.Add(Integrate(g, Elements(g, aero, design, fluid, velocity, tsr * velocity / R, rh), fluid, velocity, rp, rh));
            }
        }
        if (g.Mode == RotorMode.WindTurbine && point.CP > 0)
            notes.Add($"Коефіцієнт потужності Cp = {point.CP:0.000} (межа Бетца 0.593).");
        return new RotorResult
        {
            Rotor = g, Point = point, Elements = elements, Sweep = sweep, TipMach = tipMach, Reynolds = re, Notes = notes,
        };
    }

    /// <summary>Кут атаки й cl з максимальною якістю (розрахункова точка оптимальної лопаті).</summary>
    private static (double Alpha, double Cl) DesignPoint(AirfoilTable t)
    {
        double best = double.NegativeInfinity, aBest = 5, clBest = 0.8;
        for (double a = 0; a <= t.AlphaClMax; a += 0.25)
        {
            var (cl, cd, _) = t.Lookup(a);
            if (cd > 0 && cl / cd > best) { best = cl / cd; aBest = a; clBest = cl; }
        }
        return (aBest, clBest);
    }

    private static double ChordAt(RotorGeometry g, double r, (double Alpha, double Cl)? design)
    {
        double R = g.Radius;
        if (g.HasSections) return BladeShape.ChordFrac(g.Sections!, r / R) * R;
        if (g.Mode == RotorMode.WindTurbine && design is { } d)
        {
            double lr = g.DesignTsr * r / R, phi = 2.0 / 3 * Math.Atan(1 / Math.Max(lr, 1e-6));
            return Math.Min(8 * Math.PI * r / (g.Blades * Math.Max(d.Cl, 0.2)) * (1 - Math.Cos(phi)), 0.25 * R);
        }
        double rh = g.HubDiameter / 2, t = Math.Clamp((r - rh) / Math.Max(R - rh, 1e-9), 0, 1);
        return g.RootChord + (g.TipChord - g.RootChord) * t;
    }

    private static double BetaAt(RotorGeometry g, double r, (double Alpha, double Cl) design)
    {
        if (g.HasSections) return BladeShape.BetaDeg(g.Sections!, r / g.Radius) + g.PitchOffsetDeg;
        if (g.Mode == RotorMode.WindTurbine)
        {
            double lr = g.DesignTsr * r / g.Radius;
            double phi = 2.0 / 3 * Math.Atan(1 / Math.Max(lr, 1e-6)) * 180 / Math.PI;
            return phi - design.Alpha + g.PitchOffsetDeg;
        }
        return Math.Atan(g.Pitch / (2 * Math.PI * r)) * 180 / Math.PI + g.PitchOffsetDeg;
    }

    private static double Prandtl(int b, double r, double R, double rh, double sinPhi)
    {
        double s = Math.Max(Math.Abs(sinPhi), 1e-4);
        double ft = 2 / Math.PI * Math.Acos(Math.Clamp(Math.Exp(-b * (R - r) / (2 * r * s)), 0, 1));
        double fh = 2 / Math.PI * Math.Acos(Math.Clamp(Math.Exp(-b * (r - rh) / (2 * rh * s)), 0, 1));
        return Math.Max(ft * fh, 1e-4);
    }

    private static List<BladeElement> Elements(RotorGeometry g, BladeAirfoils aero, (double Alpha, double Cl) design,
        Fluid fluid, double v, double omega, double rh)
    {
        int n = Math.Max(8, g.Elements);
        double R = g.Radius, rho = fluid.Density, dr = (R - rh) / n;
        var list = new List<BladeElement>(n);
        for (int k = 0; k < n; k++)
        {
            double r = rh + (k + 0.5) * dr;
            double c = ChordAt(g, r, design), beta = BetaAt(g, r, design);
            double sigma = g.Blades * c / (2 * Math.PI * r);
            double alpha = 0, cl = 0, cd = 0, dT = 0, dQ = 0, ind = 0;
            if (g.Mode == RotorMode.Propeller)
            {
                double vi = 0.1 * Math.Max(v, 1) + 1, vt = 0;
                for (int it = 0; it < 300; it++)
                {
                    double va = v + vi, vtt = omega * r - vt;
                    double phi = Math.Atan2(va, vtt), w2 = va * va + vtt * vtt;
                    alpha = beta - phi * 180 / Math.PI;
                    (cl, cd) = aero.Lookup(r, alpha);
                    double cn = cl * Math.Cos(phi) - cd * Math.Sin(phi), ct = cl * Math.Sin(phi) + cd * Math.Cos(phi);
                    dT = 0.5 * rho * w2 * g.Blades * c * cn;
                    dQ = 0.5 * rho * w2 * g.Blades * c * ct * r;
                    double f = Prandtl(g.Blades, r, R, rh, Math.Sin(phi));
                    double viN = 0.5 * (-v + Math.Sqrt(Math.Max(v * v + dT / (Math.PI * r * rho * f), 0)));
                    double vtN = va > 1e-6 ? dQ / (4 * Math.PI * r * r * rho * f * va) : 0;
                    vtN = Math.Clamp(vtN, -0.5 * omega * r, 0.5 * omega * r);
                    double dv = Math.Abs(viN - vi) + Math.Abs(vtN - vt);
                    vi = 0.6 * vi + 0.4 * viN;
                    vt = 0.6 * vt + 0.4 * vtN;
                    if (dv < 1e-7 * (1 + omega * r)) break;
                }
                ind = v > 1e-6 ? vi / v : double.NaN;
            }
            else
            {
                double a = 0.3, ap = 0;
                for (int it = 0; it < 500; it++)
                {
                    double phi = Math.Atan2((1 - a) * v, (1 + ap) * omega * r);
                    alpha = phi * 180 / Math.PI - beta;
                    (cl, cd) = aero.Lookup(r, alpha);
                    double cn = cl * Math.Cos(phi) + cd * Math.Sin(phi), ct = cl * Math.Sin(phi) - cd * Math.Cos(phi);
                    double f = Prandtl(g.Blades, r, R, rh, Math.Sin(phi));
                    double sp = Math.Sin(phi), cp = Math.Cos(phi);
                    double kk = 4 * f * sp * sp / (sigma * Math.Max(cn, 1e-6));
                    double aN = 1 / (kk + 1);
                    const double ac = 0.2;
                    if (aN > ac) aN = 0.5 * (2 + kk * (1 - 2 * ac) - Math.Sqrt(Math.Pow(kk * (1 - 2 * ac) + 2, 2) + 4 * (kk * ac * ac - 1)));
                    double den = 4 * f * sp * cp / (sigma * (Math.Abs(ct) < 1e-9 ? 1e-9 : ct)) - 1;
                    double apN = Math.Abs(den) < 1e-9 ? 0 : 1 / den;
                    apN = Math.Clamp(apN, -0.5, 1);
                    double d = Math.Abs(aN - a) + Math.Abs(apN - ap);
                    a = 0.7 * a + 0.3 * aN;
                    ap = 0.7 * ap + 0.3 * apN;
                    if (d < 1e-8) break;
                }
                double phiF = Math.Atan2((1 - a) * v, (1 + ap) * omega * r);
                double w2 = Math.Pow((1 - a) * v, 2) + Math.Pow((1 + ap) * omega * r, 2);
                double cnF = cl * Math.Cos(phiF) + cd * Math.Sin(phiF), ctF = cl * Math.Sin(phiF) - cd * Math.Cos(phiF);
                dT = 0.5 * rho * w2 * g.Blades * c * cnF;
                dQ = 0.5 * rho * w2 * g.Blades * c * ctF * r;
                ind = a;
            }
            list.Add(new BladeElement(r, c, beta, alpha, cl, cd, dT, dQ, ind));
        }
        return list;
    }

    private static RotorPoint Integrate(RotorGeometry g, List<BladeElement> el, Fluid fluid, double v, double rpm, double rh)
    {
        double dr = (g.Radius - rh) / el.Count;
        double T = el.Sum(e => e.DTdr) * dr, Q = el.Sum(e => e.DQdr) * dr;
        double omega = rpm * 2 * Math.PI / 60, P = Q * omega, rho = fluid.Density, D = g.Diameter, n = rpm / 60;
        if (g.Mode == RotorMode.Propeller)
        {
            double eta = P > 1e-9 && v > 0 ? T * v / P : 0;
            double ct = n > 0 ? T / (rho * n * n * Math.Pow(D, 4)) : 0, cp = n > 0 ? P / (rho * n * n * n * Math.Pow(D, 5)) : 0;
            return new RotorPoint(v, rpm, T, Q, P, eta, ct, cp, n > 0 ? v / (n * D) : 0);
        }
        double area = Math.PI * g.Radius * g.Radius, qv = 0.5 * rho * Math.Max(v, 1e-9) * Math.Max(v, 1e-9);
        double cpT = P / (qv * Math.Max(v, 1e-9) * area), ctT = T / (qv * area);
        return new RotorPoint(v, rpm, T, Q, P, cpT, ctT, cpT, omega * g.Radius / Math.Max(v, 1e-9));
    }
}
