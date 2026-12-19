using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;

namespace AeroLab.Core.Solvers;

public enum BlState { Laminar, Turbulent, Separated }

/// <summary>Стан примежового шару в контрольній точці панелі (безрозмірні величини).</summary>
public sealed record BlStation(int Panel, double S, double X, double Ue, double Theta, double H, double Cf, BlState State);

public sealed class SurfaceBoundaryLayer
{
    public SurfaceBoundaryLayer(string name, int[] panels) { Name = name; Panels = panels; }

    public string Name { get; }
    /// <summary>Індекси панелей від критичної точки вниз за потоком.</summary>
    public int[] Panels { get; }
    public List<BlStation> Stations { get; } = new();
    public int TransitionStation { get; internal set; } = -1;
    public int SeparationStation { get; internal set; } = -1;
    public bool LaminarSeparation { get; internal set; }
    /// <summary>Внесок поверхні в опір тертя+форми (Сквайр–Янг), на хорду.</summary>
    public double DragSquireYoung { get; internal set; }

    public double XTransition => TransitionStation >= 0 && TransitionStation < Stations.Count ? Stations[TransitionStation].X : double.NaN;
    public double XSeparation => SeparationStation >= 0 && SeparationStation < Stations.Count ? Stations[SeparationStation].X : double.NaN;
}

public sealed class BoundaryLayerResult
{
    public required SurfaceBoundaryLayer Upper { get; init; }
    public required SurfaceBoundaryLayer Lower { get; init; }
    public required int StagnationPanel { get; init; }
    public double DragFriction => Upper.DragSquireYoung + Lower.DragSquireYoung;
}

/// <summary>
/// Інтегральний метод примежового шару:
/// ламінарна ділянка — метод Твейтса; перехід — критерій Мішеля;
/// ламінарний відрив (λ &lt; −0.09) — бульбашка з турбулентним приєднанням або повний відрив;
/// турбулентна ділянка — метод ентрейнменту Хеда + тертя Людвіга–Тілмана; відрив при H ≥ 2.4;
/// профільний опір — формула Сквайра–Янга.
/// </summary>
public static class BoundaryLayerSolver
{
    private const double TurbulentSeparationH = 2.4;
    /// <summary>Біля гострої задньої кромки потенціальний розв'язок сингулярний — марш завершується на x/c = 0.98.</summary>
    private const double TrailingEdgeStop = 0.98;

    public static BoundaryLayerResult Solve(PanelSolution sol, double[] bodyX, double reynolds,
                                            TransitionMode mode, bool lifting)
    {
        int n = sol.Count;
        var vt = sol.Vt;
        int k = -1;
        for (int i = 0; i < n - 1; i++)
            if (vt[i] < 0 && vt[i + 1] >= 0) { k = i; break; }
        if (k < 0)
        {
            k = 0;
            for (int i = 1; i < n - 1; i++) if (Math.Abs(vt[i]) < Math.Abs(vt[k])) k = i;
        }
        double t = Math.Abs(vt[k] - vt[k + 1]) > 1e-12 ? vt[k] / (vt[k] - vt[k + 1]) : 0.5;
        var stag = Vec2.Lerp(sol.ControlPoints[k], sol.ControlPoints[k + 1], Math.Clamp(t, 0, 1));

        var upperIdx = new List<int>();
        var lowerIdx = new List<int>();
        if (lifting)
        {
            for (int i = k + 1; i < n; i++) upperIdx.Add(i);
            for (int i = k; i >= 0; i--) lowerIdx.Add(i);
        }
        else
        {
            for (int c = 0, i = (k + 1) % n; c < n && vt[i] > 0; c++, i = (i + 1) % n) upperIdx.Add(i);
            for (int c = 0, i = k; c < n && vt[i] < 0; c++, i = (i - 1 + n) % n)
            {
                if (upperIdx.Contains(i)) break;
                lowerIdx.Add(i);
            }
        }

        var upper = March("верх", upperIdx.ToArray(), +1, sol, stag, bodyX, reynolds, mode, lifting);
        var lower = March("низ", lowerIdx.ToArray(), -1, sol, stag, bodyX, reynolds, mode, lifting);
        return new BoundaryLayerResult { Upper = upper, Lower = lower, StagnationPanel = k };
    }

    private static SurfaceBoundaryLayer March(string name, int[] idx, int sign, PanelSolution sol, Vec2 stag,
                                              double[] bodyX, double re, TransitionMode mode, bool lifting)
    {
        var res = new SurfaceBoundaryLayer(name, idx);
        int m = idx.Length;
        if (m == 0) return res;

        var s = new double[m];
        var ue = new double[m];
        var prev = stag;
        double acc = 0;
        for (int j = 0; j < m; j++)
        {
            var p = sol.ControlPoints[idx[j]];
            acc += (p - prev).Length;
            prev = p;
            s[j] = Math.Max(acc, 1e-6);
            ue[j] = sign * sol.Vt[idx[j]];
        }
        var due = new double[m];
        for (int j = 0; j < m; j++)
        {
            if (j == 0) due[j] = Math.Max(ue[0], 1e-6) / s[0];
            else if (j == m - 1) due[j] = (ue[j] - ue[j - 1]) / Math.Max(s[j] - s[j - 1], 1e-9);
            else due[j] = (ue[j + 1] - ue[j - 1]) / Math.Max(s[j + 1] - s[j - 1], 1e-9);
        }

        double integral = 0, sPrev = 0, uePrev = 0, theta = 0, H = 2.6;
        double fric = 0; // ∫ Cf·Ue² ds — тертя до точки відриву
        bool turbulent = false;
        int jj = 0;
        double Ds(int j) => j > 0 ? s[j] - s[j - 1] : s[0];
        // При відриві: підйомні тіла — Сквайр–Янг у точці відриву (неперервність поляри),
        // поганообтічні — лише інтеграл тертя (тиск у зоні відриву враховує модель базового тиску).
        SurfaceBoundaryLayer Separated(double th, double h, double u) =>
            lifting ? Finish(res, th, Math.Min(h, 2.5), u) : FinishFriction(res, fric);

        // ---------------- ламінарна ділянка (Твейтс)
        for (; jj < m; jj++)
        {
            if (lifting && jj > 0 && bodyX[idx[jj]] > TrailingEdgeStop) return Finish(res, theta, H, ue[jj - 1]);
            double u = ue[jj];
            if (u <= 1e-6) { Separate(res, jj, idx, s, bodyX, u, theta, H, laminar: true); return Separated(theta, H, uePrev); }
            integral += 0.5 * (Math.Pow(uePrev, 5) + Math.Pow(u, 5)) * (s[jj] - sPrev);
            sPrev = s[jj];
            uePrev = u;
            theta = Math.Sqrt(0.45 / re * integral / Math.Pow(u, 6));
            double lam = theta * theta * re * due[jj];
            var (h, l) = Thwaites(Math.Clamp(lam, -0.09, 0.1));
            H = h;
            double reTheta = u * theta * re;
            double cf = 2 * l / Math.Max(reTheta, 1e-9);
            fric += cf * u * u * Ds(jj);

            if (lam < -0.09)
            {
                double reattach = lifting ? 100 : 250; // критерій турбулентного приєднання бульбашки
                if (reTheta >= reattach)
                {
                    res.Stations.Add(new BlStation(idx[jj], s[jj], bodyX[idx[jj]], u, theta, H, cf, BlState.Turbulent));
                    res.TransitionStation = jj;
                    turbulent = true;
                    jj++;
                    break;
                }
                Separate(res, jj, idx, s, bodyX, u, theta, H, laminar: true);
                return Separated(theta, H, u);
            }

            bool michel = false;
            if (mode == TransitionMode.Auto)
            {
                double rex = u * s[jj] * re;
                michel = reTheta >= 1.174 * (1 + 22400 / Math.Max(rex, 1)) * Math.Pow(rex, 0.46);
            }
            if (mode == TransitionMode.Turbulent || michel)
            {
                res.Stations.Add(new BlStation(idx[jj], s[jj], bodyX[idx[jj]], u, theta, H, cf, BlState.Turbulent));
                res.TransitionStation = jj;
                turbulent = true;
                jj++;
                break;
            }
            res.Stations.Add(new BlStation(idx[jj], s[jj], bodyX[idx[jj]], u, theta, H, cf, BlState.Laminar));
        }

        if (!turbulent) return lifting ? Finish(res, theta, H, ue[m - 1]) : FinishFriction(res, fric);

        // ---------------- турбулентна ділянка (Хед)
        H = 1.4;
        int jp = jj - 1;
        double y = ue[jp] * theta * H1OfH(H);
        for (; jj < m; jj++)
        {
            if (lifting && bodyX[idx[jj]] > TrailingEdgeStop) return Finish(res, theta, Math.Min(H, 2.5), ue[jp]);
            double u1 = ue[jj];
            if (u1 <= 1e-6) { Separate(res, jj, idx, s, bodyX, u1, theta, H, laminar: false); return Separated(theta, H, ue[jp]); }
            double s0 = s[jp], ds = Math.Max(s[jj] - s0, 1e-9), u0 = ue[jp];
            double dudS = (u1 - u0) / ds;
            const int nsub = 8;
            double hs = ds / nsub;
            for (int sub = 0; sub < nsub; sub++)
            {
                double sa = s0 + sub * hs;
                var (k1t, k1y) = HeadRhs(sa, theta, y, s0, u0, dudS, re);
                var (k2t, k2y) = HeadRhs(sa + 0.5 * hs, theta + 0.5 * hs * k1t, y + 0.5 * hs * k1y, s0, u0, dudS, re);
                theta = Math.Max(theta + hs * k2t, 1e-9);
                y = Math.Max(y + hs * k2y, 1e-12);
            }
            double h1 = y / (u1 * theta);
            H = HOfH1(h1);
            double reTheta = u1 * theta * re;
            double cf = Cf(H, reTheta);
            if (H >= TurbulentSeparationH || double.IsNaN(H))
            {
                Separate(res, jj, idx, s, bodyX, u1, theta, Math.Min(H, 3.0), laminar: false);
                return Separated(theta, H, u1);
            }
            fric += cf * u1 * u1 * Ds(jj);
            res.Stations.Add(new BlStation(idx[jj], s[jj], bodyX[idx[jj]], u1, theta, H, cf, BlState.Turbulent));
            jp = jj;
        }
        return lifting ? Finish(res, theta, Math.Min(H, 2.5), ue[m - 1]) : FinishFriction(res, fric);
    }

    private static void Separate(SurfaceBoundaryLayer res, int j, int[] idx, double[] s, double[] bodyX,
                                 double ue, double theta, double h, bool laminar)
    {
        res.SeparationStation = j;
        res.LaminarSeparation = laminar;
        res.Stations.Add(new BlStation(idx[j], s[j], bodyX[idx[j]], ue, theta, h, 0, BlState.Separated));
    }

    private static SurfaceBoundaryLayer Finish(SurfaceBoundaryLayer res, double theta, double h, double ue)
    {
        ue = Math.Max(ue, 0);
        res.DragSquireYoung = 2 * theta * Math.Pow(ue, (h + 5) / 2);
        return res;
    }

    private static SurfaceBoundaryLayer FinishFriction(SurfaceBoundaryLayer res, double friction)
    {
        res.DragSquireYoung = Math.Max(friction, 0);
        return res;
    }

    private static (double dTheta, double dY) HeadRhs(double s, double theta, double y, double s0, double u0,
                                                       double dudS, double re)
    {
        double ue = Math.Max(u0 + dudS * (s - s0), 1e-6);
        double h1 = y / (ue * theta);
        double h = HOfH1(h1);
        double cf = Cf(h, ue * theta * re);
        double dTheta = cf / 2 - (h + 2) * theta / ue * dudS;
        double dY = ue * 0.0306 * Math.Pow(Math.Max(h1 - 3.0, 1e-4), -0.6169);
        return (dTheta, dY);
    }

    /// <summary>Кореляції Твейтса (Cebeci–Bradshaw): форм-параметр H і функція зсуву l.</summary>
    private static (double H, double l) Thwaites(double lam)
    {
        if (lam >= 0)
            return (2.61 - 3.75 * lam + 5.24 * lam * lam, 0.22 + 1.57 * lam - 1.8 * lam * lam);
        return (2.088 + 0.0731 / (lam + 0.14), 0.22 + 1.402 * lam + 0.018 * lam / (lam + 0.107));
    }

    private static double H1OfH(double h) =>
        h <= 1.6 ? 3.3 + 0.8234 * Math.Pow(h - 1.1, -1.287) : 3.3 + 1.5501 * Math.Pow(h - 0.6778, -3.064);

    private static double HOfH1(double h1)
    {
        h1 = Math.Max(h1, 3.3001);
        return h1 <= 5.3 ? 0.6778 + 1.1536 * Math.Pow(h1 - 3.3, -0.326) : 1.1 + 0.86 * Math.Pow(h1 - 3.3, -0.777);
    }

    /// <summary>Коефіцієнт тертя Людвіга–Тілмана.</summary>
    private static double Cf(double h, double reTheta) =>
        0.246 * Math.Pow(10, -0.678 * h) * Math.Pow(Math.Max(reTheta, 10), -0.268);
}
