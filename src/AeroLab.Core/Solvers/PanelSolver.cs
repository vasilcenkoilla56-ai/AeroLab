using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Розв'язок панельного методу Хесса–Сміта: на кожній панелі — джерело сталої інтенсивності qⱼ,
/// на всіх панелях — вихор однакової інтенсивності γ (для підйомних тіл, з умовою Кутти).
/// Усі швидкості нормовано на V∞, довжини — на хорду.
/// </summary>
public sealed class PanelSolution
{
    public required Vec2[] Nodes { get; init; }
    public required Vec2[] ControlPoints { get; init; }
    public required Vec2[] Tangents { get; init; }
    public required Vec2[] Normals { get; init; }
    public required double[] Lengths { get; init; }
    public required double[] Sources { get; init; }
    public required double Gamma { get; init; }
    /// <summary>Дотична швидкість у контрольних точках (у напрямі обходу), Vt/V∞.</summary>
    public required double[] Vt { get; init; }
    /// <summary>Коефіцієнт тиску в контрольних точках (нестисливий).</summary>
    public required double[] Cp { get; init; }
    public required Vec2 Freestream { get; init; }
    public required bool Kutta { get; init; }

    public int Count => Lengths.Length;

    /// <summary>Сумарна циркуляція Γ/(V∞·c).</summary>
    public double Circulation => Gamma * Lengths.Sum();

    /// <summary>Швидкість (u, v)/V∞ у довільній точці поля.</summary>
    public Vec2 VelocityAt(Vec2 p)
    {
        const double inv2Pi = 1.0 / (2.0 * Math.PI);
        double u = Freestream.X, v = Freestream.Y;
        int n = Count;
        for (int j = 0; j < n; j++)
        {
            var a = Nodes[j];
            var b = Nodes[(j + 1) % n];
            double rax = p.X - a.X, ray = p.Y - a.Y, rbx = p.X - b.X, rby = p.Y - b.Y;
            double ra2 = Math.Max(rax * rax + ray * ray, 1e-14);
            double rb2 = Math.Max(rbx * rbx + rby * rby, 1e-14);
            double flog = 0.5 * Math.Log(rb2 / ra2);
            double beta = Math.Atan2(rax * rby - ray * rbx, rax * rbx + ray * rby);
            double q = Sources[j];
            double ut = (-q * flog + Gamma * beta) * inv2Pi;
            double un = (q * beta + Gamma * flog) * inv2Pi;
            u += ut * Tangents[j].X + un * Normals[j].X;
            v += ut * Tangents[j].Y + un * Normals[j].Y;
        }
        return new Vec2(u, v);
    }
}

public static class PanelSolver
{
    /// <summary>
    /// Розв'язує задачу обтікання. Вузли — за годинниковою стрілкою, вузол 0 — задня кромка
    /// (для умови Кутти). Потік набігає під кутом alphaRad до осі X.
    /// </summary>
    /// <param name="normalVelocity">Задана нормальна швидкість на панелях (видув назовні &gt; 0, частки V∞) — транспірація
    /// примежового шару; null — непротікання.</param>
    public static PanelSolution Solve(IReadOnlyList<Vec2> nodes, bool kutta, double alphaRad = 0, IReadOnlyList<double>? normalVelocity = null)
    {
        int n = nodes.Count;
        var len = new double[n];
        var sin = new double[n];
        var cos = new double[n];
        var mid = new Vec2[n];
        var tan = new Vec2[n];
        var nrm = new Vec2[n];
        for (int i = 0; i < n; i++)
        {
            var a = nodes[i];
            var b = nodes[(i + 1) % n];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            len[i] = Math.Sqrt(dx * dx + dy * dy);
            if (len[i] < 1e-14) throw new ArgumentException("Контур містить панель нульової довжини.");
            cos[i] = dx / len[i];
            sin[i] = dy / len[i];
            mid[i] = Vec2.Lerp(a, b, 0.5);
            tan[i] = new Vec2(cos[i], sin[i]);
            nrm[i] = new Vec2(-sin[i], cos[i]); // зовнішня нормаль для обходу за годинниковою
        }

        const double inv2Pi = 1.0 / (2.0 * Math.PI);
        double ca = Math.Cos(alphaRad), sa = Math.Sin(alphaRad);
        int m = kutta ? n + 1 : n;
        var A = new double[m, m];
        var rhs = new double[m];
        var srcT = new double[n, n];  // дотична швидкість від одиничного джерела
        var vortT = new double[n, n]; // дотична швидкість від одиничного вихору

        for (int i = 0; i < n; i++)
        {
            double xm = mid[i].X, ym = mid[i].Y;
            for (int j = 0; j < n; j++)
            {
                double flog = 0, ftan = Math.PI;
                if (i != j)
                {
                    var pj = nodes[j];
                    var pj1 = nodes[(j + 1) % n];
                    double dxj = xm - pj.X, dyj = ym - pj.Y, dxjp = xm - pj1.X, dyjp = ym - pj1.Y;
                    flog = 0.5 * Math.Log((dxjp * dxjp + dyjp * dyjp) / (dxj * dxj + dyj * dyj));
                    ftan = Math.Atan2(dyjp * dxj - dxjp * dyj, dxjp * dxj + dyjp * dyj);
                }
                double ctt = cos[i] * cos[j] + sin[i] * sin[j]; // cos(θi − θj)
                double stt = sin[i] * cos[j] - sin[j] * cos[i]; // sin(θi − θj)
                double aij = inv2Pi * (ftan * ctt + flog * stt);
                double bij = inv2Pi * (flog * ctt - ftan * stt);
                A[i, j] = aij;
                if (kutta) A[i, n] += bij;
                srcT[i, j] = -bij;
                vortT[i, j] = aij;
            }
            rhs[i] = sin[i] * ca - cos[i] * sa; // −Vn∞
            if (normalVelocity != null) rhs[i] += normalVelocity[i];
        }

        if (kutta)
        {
            // Умова Кутти: Vt(перша панель) + Vt(остання панель) = 0
            double s = 0;
            for (int j = 0; j < n; j++)
            {
                A[n, j] = srcT[0, j] + srcT[n - 1, j];
                s += vortT[0, j] + vortT[n - 1, j];
            }
            A[n, n] = s;
            rhs[n] = -((cos[0] + cos[n - 1]) * ca + (sin[0] + sin[n - 1]) * sa);
        }

        var x = LinearAlgebra.Solve(A, rhs);
        var q = new double[n];
        Array.Copy(x, q, n);
        double gamma = kutta ? x[n] : 0.0;

        var vt = new double[n];
        var cp = new double[n];
        for (int i = 0; i < n; i++)
        {
            double v = cos[i] * ca + sin[i] * sa;
            for (int j = 0; j < n; j++) v += srcT[i, j] * q[j] + vortT[i, j] * gamma;
            vt[i] = v;
            cp[i] = 1 - v * v;
        }

        return new PanelSolution
        {
            Nodes = nodes.ToArray(),
            ControlPoints = mid,
            Tangents = tan,
            Normals = nrm,
            Lengths = len,
            Sources = q,
            Gamma = gamma,
            Vt = vt,
            Cp = cp,
            Freestream = new Vec2(ca, sa),
            Kutta = kutta,
        };
    }
}

public static class LinearAlgebra
{
    /// <summary>Метод Гаусса з частковим вибором головного елемента. Матриця A змінюється.</summary>
    public static double[] Solve(double[,] A, double[] b)
    {
        int n = b.Length;
        var x = (double[])b.Clone();
        for (int k = 0; k < n; k++)
        {
            int piv = k;
            double max = Math.Abs(A[k, k]);
            for (int i = k + 1; i < n; i++)
            {
                double v = Math.Abs(A[i, k]);
                if (v > max) { max = v; piv = i; }
            }
            if (max < 1e-300) throw new InvalidOperationException("Вироджена система рівнянь панельного методу.");
            if (piv != k)
            {
                for (int j = 0; j < n; j++) (A[k, j], A[piv, j]) = (A[piv, j], A[k, j]);
                (x[k], x[piv]) = (x[piv], x[k]);
            }
            for (int i = k + 1; i < n; i++)
            {
                double f = A[i, k] / A[k, k];
                if (f == 0) continue;
                for (int j = k; j < n; j++) A[i, j] -= f * A[k, j];
                x[i] -= f * x[k];
            }
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = x[i];
            for (int j = i + 1; j < n; j++) s -= A[i, j] * x[j];
            x[i] = s / A[i, i];
        }
        return x;
    }
}
