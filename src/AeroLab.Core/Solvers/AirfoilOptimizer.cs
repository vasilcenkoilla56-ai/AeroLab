using System.Globalization;
using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Results;

namespace AeroLab.Core.Solvers;

public enum AirfoilGoal
{
    /// <summary>Максимальна якість L/D при заданому CL (крейсерський режим).</summary>
    MaxLiftToDragAtCl,
    /// <summary>Максимальна середня якість у діапазоні CL ± 0.3 (стійкість до зміни режиму).</summary>
    MaxLiftToDragRange,
    /// <summary>Максимальний CLmax (зліт / посадка).</summary>
    MaxClMax,
}

public sealed record OptimizerSettings
{
    public AirfoilGoal Goal { get; init; } = AirfoilGoal.MaxLiftToDragAtCl;
    public double TargetCl { get; init; } = 0.5;
    public double Reynolds { get; init; } = 1e6;
    public double Mach { get; init; }
    public double MinThickness { get; init; } = 0.10;
    public double MaxThickness { get; init; } = 0.20;
    public double MaxCamber { get; init; } = 0.07;
    public TransitionMode Transition { get; init; } = TransitionMode.Auto;
    public int MaxEvaluations { get; init; } = 110;
    public int Panels { get; init; } = 120;
}

public sealed record AirfoilDesign(double M, double P, double T)
{
    public string Describe() => FormattableString.Invariant($"m = {M * 100:0.00}%, p = {P * 10:0.00}/10, t = {T * 100:0.00}%");
}

public sealed record OptimizerStep(int Evaluation, AirfoilDesign Design, double Objective, double Best);

public sealed class OptimizerResult
{
    public required AirfoilDesign Initial { get; init; }
    public required double InitialObjective { get; init; }
    public required AirfoilDesign Best { get; init; }
    public required double BestObjective { get; init; }
    public required string BestCode { get; init; }
    public required double CodeObjective { get; init; }
    public required double CodeAlpha { get; init; }
    public required double CodeCd { get; init; }
    public required List<OptimizerStep> History { get; init; }
    public required string ObjectiveName { get; init; }
}

/// <summary>Оптимізація профілю сімейства NACA 4 (m, p, t) методом Нелдера–Міда з обмеженнями на товщину.</summary>
public static class AirfoilOptimizer
{
    public static OptimizerResult Optimize(OptimizerSettings s, AirfoilDesign initial, IProgress<OptimizerStep>? progress = null,
                                           CancellationToken ct = default)
    {
        const double pMin = 0.15, pMax = 0.75;
        var history = new List<OptimizerStep>();
        double best = double.NegativeInfinity;
        int evals = 0;

        AirfoilDesign FromX(double[] x) => new(
            Math.Clamp(x[0], 0, 1) * s.MaxCamber,
            pMin + Math.Clamp(x[1], 0, 1) * (pMax - pMin),
            s.MinThickness + Math.Clamp(x[2], 0, 1) * (s.MaxThickness - s.MinThickness));
        double[] ToX(AirfoilDesign d) => new[]
        {
            s.MaxCamber > 0 ? d.M / s.MaxCamber : 0, (d.P - pMin) / (pMax - pMin),
            s.MaxThickness > s.MinThickness ? (d.T - s.MinThickness) / (s.MaxThickness - s.MinThickness) : 0,
        };
        double F(double[] x)
        {
            ct.ThrowIfCancellationRequested();
            var d = FromX(x);
            double penalty = 0;
            foreach (double v in x) penalty += Math.Pow(Math.Max(0, -v) + Math.Max(0, v - 1), 2) * 50;
            double obj = Evaluate(s, d).Objective - penalty;
            evals++;
            best = Math.Max(best, obj);
            var step = new OptimizerStep(evals, d, obj, best);
            history.Add(step);
            progress?.Report(step);
            return -obj;
        }

        var init = new AirfoilDesign(Math.Clamp(initial.M, 0, s.MaxCamber), Math.Clamp(initial.P, pMin, pMax),
                                     Math.Clamp(initial.T, s.MinThickness, s.MaxThickness));
        double initObj = Evaluate(s, init).Objective;
        var xBest = NelderMead(F, ToX(init), 0.25, s.MaxEvaluations);
        var bestDesign = FromX(xBest);
        double bestObj = Evaluate(s, bestDesign).Objective;

        // найближчий справжній код NACA 4 (перебір сусідів округленого оптимуму)
        string bestCode = "";
        double codeObj = double.NegativeInfinity, codeAlpha = double.NaN, codeCd = double.NaN;
        int m0 = (int)Math.Round(bestDesign.M * 100), p0 = (int)Math.Round(bestDesign.P * 10);
        int tMinPct = (int)Math.Ceiling(s.MinThickness * 100 - 1e-9);
        int t0 = Math.Max(tMinPct, (int)Math.Round(bestDesign.T * 100));
        var seen = new HashSet<string>();
        for (int dm = -1; dm <= 1; dm++)
        for (int dp = -1; dp <= 1; dp++)
        for (int dt = -1; dt <= 1; dt++)
        {
            int m = m0 + dm, p = p0 + dp, t = t0 + dt;
            if (m < 0 || m > 9 || t < tMinPct || t > 40) continue;
            if (m == 0) p = 0;
            else if (p < 1 || p > 9) continue;
            string code = string.Create(CultureInfo.InvariantCulture, $"{m}{p}{t:00}");
            if (!seen.Add(code)) continue;
            var e = Evaluate(s, new AirfoilDesign(m / 100.0, p / 10.0, t / 100.0));
            if (e.Objective > codeObj) { codeObj = e.Objective; bestCode = code; codeAlpha = e.Alpha; codeCd = e.Cd; }
        }

        return new OptimizerResult
        {
            Initial = init, InitialObjective = initObj, Best = bestDesign, BestObjective = bestObj, BestCode = bestCode,
            CodeObjective = codeObj, CodeAlpha = codeAlpha, CodeCd = codeCd, History = history,
            ObjectiveName = s.Goal switch
            {
                AirfoilGoal.MaxClMax => "CLmax",
                AirfoilGoal.MaxLiftToDragRange => $"середня L/D при CL = {s.TargetCl - 0.3:0.##}…{s.TargetCl + 0.3:0.##}",
                _ => $"L/D при CL = {s.TargetCl:0.###}",
            },
        };
    }

    /// <summary>Значення цільової функції для профілю (більше — краще); також кут атаки й CD у робочій точці.</summary>
    public static (double Objective, double Alpha, double Cd) Evaluate(OptimizerSettings s, AirfoilDesign d)
    {
        var body = ShapeFactory.Naca4Params(d.M, d.P, d.T, 1, s.Panels);
        const double rho = 1.225, mu = 1.81e-5;
        double v = s.Reynolds * mu / rho;
        var fluid = new Fluid("opt", rho, mu, s.Mach > 1e-4 ? v / s.Mach : v * 1e6);
        var set = new AnalysisSettings { FiniteSpan = false, Transition = s.Transition, CompressibilityCorrection = s.Mach > 0.05 };
        AnalysisResult Run(double a) => AeroAnalyzer.Analyze(body, new FlowConditions(v, a, fluid), set);

        if (s.Goal == AirfoilGoal.MaxClMax)
        {
            double clMax = double.NegativeInfinity, aMax = 0;
            for (double a = 6; a <= 22; a += 2)
            {
                var r = Run(a);
                if (r.CL > clMax) { clMax = r.CL; aMax = a; }
            }
            foreach (double a in new[] { aMax - 1, aMax + 1 })
            {
                var r = Run(a);
                if (r.CL > clMax) { clMax = r.CL; aMax = a; }
            }
            return (clMax, aMax, double.NaN);
        }

        (double ld, double alpha, double cd) AtCl(double cl)
        {
            // січні по α: CL(α) = заданому; якщо не досяжно (зрив) — штраф
            double a0 = cl / 0.105 - 100 * d.M, a1 = a0 + 1.5;
            var r0 = Run(a0);
            var r1 = Run(a1);
            for (int it = 0; it < 10; it++)
            {
                double slope = (r1.CL - r0.CL) / (a1 - a0);
                if (Math.Abs(r1.CL - cl) < 2e-3) break;
                if (slope < 0.01) return (Math.Max(r1.LiftToDrag, 0) * 0.5 - 20 * Math.Abs(r1.CL - cl), a1, r1.CD);
                double a2 = Math.Clamp(a1 + (cl - r1.CL) / slope, -10, 20);
                (a0, r0) = (a1, r1);
                a1 = a2;
                r1 = Run(a1);
            }
            double miss = Math.Abs(r1.CL - cl);
            return (cl / Math.Max(r1.CD, 1e-5) - (miss > 0.01 ? 50 * miss : 0), a1, r1.CD);
        }

        if (s.Goal == AirfoilGoal.MaxLiftToDragRange)
        {
            var pts = new[] { s.TargetCl - 0.3, s.TargetCl, s.TargetCl + 0.3 }.Select(AtCl).ToArray();
            return (pts.Average(p => p.ld), pts[1].alpha, pts[1].cd);
        }
        var res = AtCl(s.TargetCl);
        return (res.ld, res.alpha, res.cd);
    }

    /// <summary>Мінімізація функції методом Нелдера–Міда (симплекс).</summary>
    public static double[] NelderMead(Func<double[], double> f, double[] x0, double step, int maxEval)
    {
        int n = x0.Length, evals = 0;
        var pts = new double[n + 1][];
        var val = new double[n + 1];
        pts[0] = (double[])x0.Clone();
        for (int i = 0; i < n; i++)
        {
            var p = (double[])x0.Clone();
            p[i] += p[i] + step <= 1 ? step : -step;
            pts[i + 1] = p;
        }
        for (int i = 0; i <= n; i++) { val[i] = f(pts[i]); evals++; }
        while (evals < maxEval)
        {
            var order = Enumerable.Range(0, n + 1).OrderBy(i => val[i]).ToArray();
            pts = order.Select(i => pts[i]).ToArray();
            val = order.Select(i => val[i]).ToArray();
            if (Math.Abs(val[n] - val[0]) < 1e-6 * (1 + Math.Abs(val[0])) && evals > 4 * n) break;
            var c = new double[n];
            for (int i = 0; i < n; i++) for (int k = 0; k < n; k++) c[k] += pts[i][k] / n;
            double[] Along(double t) => c.Select((ck, k) => ck + t * (pts[n][k] - ck)).ToArray();
            var xr = Along(-1); double fr = f(xr); evals++;
            if (fr < val[0])
            {
                var xe = Along(-2); double fe = f(xe); evals++;
                if (fe < fr) { pts[n] = xe; val[n] = fe; } else { pts[n] = xr; val[n] = fr; }
            }
            else if (fr < val[n - 1]) { pts[n] = xr; val[n] = fr; }
            else
            {
                var xc = fr < val[n] ? Along(-0.5) : Along(0.5);
                double fc = f(xc); evals++;
                if (fc < Math.Min(fr, val[n])) { pts[n] = xc; val[n] = fc; }
                else
                {
                    for (int i = 1; i <= n; i++)
                    {
                        pts[i] = pts[i].Select((v, k) => pts[0][k] + 0.5 * (v - pts[0][k])).ToArray();
                        val[i] = f(pts[i]); evals++;
                    }
                }
            }
        }
        int bi = Array.IndexOf(val, val.Min());
        return pts[bi];
    }
}
