using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Results;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Таблиця 2D-коефіцієнтів профілю cl(α), cd(α), cm(α), обчислена панельним методом з примежовим шаром,
/// з екстраполяцією Вітерни за межами таблиці (до ±180°). Використовується в методі вихрової решітки
/// (профільний опір смуг), теорії елемента лопаті та оптимізації профілю.
/// </summary>
public sealed class AirfoilTable
{
    private readonly double[] _a, _cl, _cd, _cm;
    private readonly int _iMax, _iMin;

    public string Name { get; }
    public double Reynolds { get; }
    public double ClMax => _cl[_iMax];
    public double AlphaClMax => _a[_iMax];
    public double ClMin => _cl[_iMin];
    public double AlphaFrom => _a[0];
    public double AlphaTo => _a[^1];
    /// <summary>Максимальний коефіцієнт опору плоскої пластини (Вітерна: 1.11 + 0.018·AR).</summary>
    public double CdMax { get; }
    public IReadOnlyList<double> Alpha => _a;
    public IReadOnlyList<double> Cl => _cl;
    public IReadOnlyList<double> Cd => _cd;

    private AirfoilTable(string name, double re, double[] a, double[] cl, double[] cd, double[] cm, double aspect)
    {
        Name = name; Reynolds = re; _a = a; _cl = cl; _cd = cd; _cm = cm;
        CdMax = 1.11 + 0.018 * Math.Clamp(aspect, 1, 50);
        _iMax = 0; _iMin = 0;
        for (int i = 1; i < a.Length; i++)
        {
            if (cl[i] > cl[_iMax]) _iMax = i;
            if (cl[i] < cl[_iMin]) _iMin = i;
        }
    }

    /// <summary>Таблиця для профілю (будь-якої хорди — нормується) при заданому Re і M.</summary>
    public static AirfoilTable Build(Body2D section, double reynolds, double mach = 0,
        TransitionMode transition = TransitionMode.Auto, double alphaFrom = -14, double alphaTo = 22, double step = 1,
        double aspectRatio = 10)
    {
        var body = section.NormalizedToChord();
        reynolds = Math.Max(reynolds, 1e4);
        const double rho = 1.225, mu = 1.81e-5;
        double v = reynolds * mu / rho;
        var fluid = new Fluid("table", rho, mu, mach > 1e-4 ? v / mach : v * 1e6);
        int n = (int)Math.Round((alphaTo - alphaFrom) / step) + 1;
        var a = new double[n];
        var cl = new double[n];
        var cd = new double[n];
        var cm = new double[n];
        var settings = new AnalysisSettings { FiniteSpan = false, Transition = transition, CompressibilityCorrection = mach > 0.05 };
        Parallel.For(0, n, k =>
        {
            a[k] = alphaFrom + k * step;
            var r = AeroAnalyzer.Analyze(body, new FlowConditions(v, a[k], fluid), settings);
            cl[k] = r.CL;
            cd[k] = r.CD;
            cm[k] = r.CM;
        });
        return new AirfoilTable(section.Name, reynolds, a, cl, cd, cm, aspectRatio);
    }

    /// <summary>Коефіцієнти при куті атаки (градуси, будь-який).</summary>
    public (double Cl, double Cd, double Cm) Lookup(double alphaDeg)
    {
        double a = alphaDeg;
        while (a > 180) a -= 360;
        while (a <= -180) a += 360;
        if (a >= _a[0] && a <= _a[^1])
        {
            int i = Math.Clamp((int)Math.Floor((a - _a[0]) / (_a[1] - _a[0])), 0, _a.Length - 2);
            double t = (a - _a[i]) / (_a[i + 1] - _a[i]);
            return (_cl[i] + t * (_cl[i + 1] - _cl[i]), _cd[i] + t * (_cd[i + 1] - _cd[i]), _cm[i] + t * (_cm[i + 1] - _cm[i]));
        }
        int e = a > _a[^1] ? _a.Length - 1 : 0;
        if (Math.Abs(a) > 90)
        {
            // за межами ±90° — плоска пластина
            double ar = a * Math.PI / 180;
            return (0.5 * CdMax * Math.Sin(2 * ar), CdMax * Math.Sin(ar) * Math.Sin(ar), -0.5 * Math.Sign(a) * 0.25);
        }
        var (cl, cd) = Viterna(a, _a[e], _cl[e], _cd[e]);
        return (cl, cd, _cm[e] * Math.Cos(a * Math.PI / 180));
    }

    /// <summary>Екстраполяція Вітерни–Коркорана від точки (αs, cls, cds) таблиці.</summary>
    private (double Cl, double Cd) Viterna(double alphaDeg, double aS, double clS, double cdS)
    {
        double a = alphaDeg * Math.PI / 180, s = aS * Math.PI / 180;
        double sa = Math.Sin(a), ca = Math.Cos(a), ss = Math.Sin(s), cs = Math.Cos(s);
        if (Math.Abs(sa) < 1e-9) sa = 1e-9;
        double a1 = CdMax / 2, b1 = CdMax;
        double a2 = (clS - CdMax * ss * cs) * ss / (cs * cs);
        double b2 = (cdS - CdMax * ss * ss) / cs;
        return (a1 * Math.Sin(2 * a) + a2 * ca * ca / sa, b1 * sa * sa + b2 * ca);
    }

    /// <summary>Кут атаки (у доотривній ділянці), за якого cl = заданому; NaN, якщо cl поза [ClMin; ClMax].</summary>
    public double AlphaAtCl(double cl)
    {
        if (cl > ClMax || cl < ClMin) return double.NaN;
        int lo = Math.Min(_iMin, _iMax), hi = Math.Max(_iMin, _iMax);
        for (int i = lo; i < hi; i++)
        {
            double c0 = _cl[i], c1 = _cl[i + 1];
            if ((cl - c0) * (cl - c1) <= 0 && Math.Abs(c1 - c0) > 1e-12)
                return _a[i] + (cl - c0) / (c1 - c0) * (_a[i + 1] - _a[i]);
        }
        return double.NaN;
    }

    /// <summary>Профільний опір при заданому cl; за межею cl_max — опір у точці зриву плюс штраф.</summary>
    public double CdAtCl(double cl)
    {
        double a = AlphaAtCl(cl);
        if (double.IsFinite(a)) return Lookup(a).Cd;
        int e = cl > ClMax ? _iMax : _iMin;
        double over = cl > ClMax ? cl - ClMax : ClMin - cl;
        return _cd[e] + 0.5 * over * over + 0.05 * over;
    }
}
