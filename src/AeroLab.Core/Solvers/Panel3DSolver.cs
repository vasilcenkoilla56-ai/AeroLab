using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

/// <summary>Налаштування 3D-панельного методу.</summary>
public sealed record Panel3DSettings
{
    /// <summary>Найбільша кількість панелей (густіші сітки спрощуються кластеризацією вершин).</summary>
    public int MaxPanels { get; init; } = 2400;
    /// <summary>Кут атаки в площині XY (потік уздовж +X, Y — вгору), °.</summary>
    public double AlphaDeg { get; init; }
    /// <summary>Площина землі y = GroundY (метод дзеркальних відображень); null — вільний потік.</summary>
    public double? GroundY { get; init; }
    /// <summary>Площа віднесення коефіцієнтів; 0 — площа міделя тіла.</summary>
    public double ReferenceArea { get; init; }
    public double Tolerance { get; init; } = 1e-6;
}

/// <summary>Розв'язок 3D-панельного методу: інтенсивності джерел, швидкість і Cp на панелях, сили тиску.</summary>
public sealed class Panel3DResult
{
    internal Panel3DResult(Mesh3D mesh, PanelSet p, double[] sigma, Vec3 vinf, double? ground)
    {
        Mesh = mesh;
        _p = p;
        Sigma = sigma;
        FreeStream = vinf;
        GroundY = ground;
    }

    private readonly PanelSet _p;
    /// <summary>Сітка панелей (спрощена й зорієнтована нормалями назовні).</summary>
    public Mesh3D Mesh { get; }
    public double[] Sigma { get; }
    public Vec3 FreeStream { get; }
    public double? GroundY { get; }
    public int Panels => Sigma.Length;
    public Vec3[] Centroids => _p.C;
    public Vec3[] Normals => _p.N;
    public double[] Areas => _p.A;
    public Vec3[] SurfaceVelocity { get; internal set; } = Array.Empty<Vec3>();
    public double[] Cp { get; internal set; } = Array.Empty<double>();
    public double ReferenceArea { get; internal set; }
    public double Cd { get; internal set; }
    public double Cl { get; internal set; }
    public double Cs { get; internal set; }
    /// <summary>Нев'язка нормальної швидкості (частка V∞) після розв'язання.</summary>
    public double Residual { get; internal set; }
    public int Iterations { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
    /// <summary>
    /// Скільки тонких частин (антикрило, стійки, листи без товщини) пропущено: при цьому розмірі панелей їх верх і низ
    /// майже збігаються, і метод джерел дає хибні піки швидкості.
    /// </summary>
    public int SkippedThinParts { get; internal set; }

    /// <summary>Швидкість потоку (у частках V∞) у довільній точці поза тілом.</summary>
    public Vec3 VelocityAt(Vec3 x)
    {
        var v = FreeStream;
        for (int j = 0; j < Sigma.Length; j++)
        {
            v += Sigma[j] * Panel3DSolver.Influence(x, _p, j);
            if (GroundY is { } g) v += Sigma[j] * Panel3DSolver.ImageInfluence(x, _p, j, g);
        }
        return v;
    }

    public double CpAt(Vec3 x)
    {
        var v = VelocityAt(x);
        return 1 - Vec3.Dot(v, v);
    }
}

/// <summary>Панелі: вершини, центр, нормаль, площа й розмір кожного трикутника.</summary>
internal sealed class PanelSet
{
    public Vec3[] V0 = Array.Empty<Vec3>(), V1 = Array.Empty<Vec3>(), V2 = Array.Empty<Vec3>();
    public Vec3[] C = Array.Empty<Vec3>(), N = Array.Empty<Vec3>();
    public double[] A = Array.Empty<double>(), Size = Array.Empty<double>();
    /// <summary>Самоіндукція в центрі панелі (дотична частина; нормальна — σ/2).</summary>
    public Vec3[] Self = Array.Empty<Vec3>();
    public int Count => A.Length;
}

/// <summary>
/// 3D-панельний метод Гесса–Сміта: поверхня тіла — плоскі трикутники зі сталою інтенсивністю джерел,
/// умова непротікання в центрах панелей, система розв'язується методом GMRES. Швидкість від панелі — аналітично
/// (тілесний кут ван Оостерома–Страккі й логарифми ребер), далеко — як від точкового джерела.
/// Земля — дзеркальне відображення панелей. Потенціальний потік: тиск на поверхні, без відриву й в'язкості.
/// </summary>
public static class Panel3DSolver
{
    private const double Inv4Pi = 1 / (4 * Math.PI);
    private const double FarFactor = 4.5;

    public static Panel3DResult Solve(Mesh3D mesh, Panel3DSettings s, Action<double>? progress = null, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var prepared = Prepare(mesh, s.MaxPanels, out int skipped);
        var p = BuildPanels(prepared);
        int n = p.Count;
        if (n < 4) throw new InvalidOperationException("Модель не містить трикутників.");
        double a = s.AlphaDeg * Math.PI / 180;
        var vinf = new Vec3(Math.Cos(a), Math.Sin(a), 0);
        double? ground = s.GroundY;

        // матриця впливу: A[i, j] = (швидкість від одиничного джерела j у центрі i) · n_i
        var m = new double[(long)n * n];
        int done = 0;
        Parallel.For(0, n, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var ci = p.C[i];
            var ni = p.N[i];
            long row = (long)i * n;
            for (int j = 0; j < n; j++)
            {
                double v = j == i ? 0.5 + Vec3.Dot(p.Self[i], ni) * Inv4Pi : Vec3.Dot(Influence(ci, p, j), ni);
                if (ground is { } g) v += Vec3.Dot(ImageInfluence(ci, p, j, g), ni);
                m[row + j] = v;
            }
            int d = Interlocked.Increment(ref done);
            if (progress != null && d % 64 == 0) progress(0.6 * d / n);
        });

        var rhs = new double[n];
        for (int i = 0; i < n; i++) rhs[i] = -Vec3.Dot(vinf, p.N[i]);
        var sigma = new double[n];
        var (iters, res) = Gmres(m, n, rhs, sigma, s.Tolerance, 60, 600, ct);
        progress?.Invoke(0.7);

        var r = new Panel3DResult(prepared, p, sigma, vinf, ground) { Iterations = iters, Residual = res, SkippedThinParts = skipped };

        // швидкість і тиск на поверхні
        var vs = new Vec3[n];
        var cp = new double[n];
        done = 0;
        Parallel.For(0, n, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var ci = p.C[i];
            var v = vinf + sigma[i] * (0.5 * p.N[i] + Inv4Pi * p.Self[i]);
            for (int j = 0; j < n; j++)
            {
                if (j != i) v += sigma[j] * Influence(ci, p, j);
                if (ground is { } g) v += sigma[j] * ImageInfluence(ci, p, j, g);
            }
            // залишок нормальної складової (похибка розв'язання) прибираємо — на поверхні лише дотична швидкість
            v -= Vec3.Dot(v, p.N[i]) * p.N[i];
            vs[i] = v;
            cp[i] = 1 - Vec3.Dot(v, v);
            int d = Interlocked.Increment(ref done);
            if (progress != null && d % 64 == 0) progress(0.7 + 0.3 * d / n);
        });
        r.SurfaceVelocity = vs;
        r.Cp = cp;

        // сили тиску (коефіцієнти): F = −Σ Cp·A·n
        double frontal = 0;
        var f = new Vec3(0, 0, 0);
        for (int i = 0; i < n; i++)
        {
            f -= cp[i] * p.A[i] * p.N[i];
            double nx = Vec3.Dot(p.N[i], vinf);
            if (nx < 0) frontal -= nx * p.A[i];
        }
        double sref = s.ReferenceArea > 0 ? s.ReferenceArea : Math.Max(frontal, 1e-12);
        var lift = new Vec3(-Math.Sin(a), Math.Cos(a), 0);
        r.ReferenceArea = sref;
        r.Cd = Vec3.Dot(f, vinf) / sref;
        r.Cl = Vec3.Dot(f, lift) / sref;
        r.Cs = f.Z / sref;
        r.Elapsed = sw.Elapsed;
        progress?.Invoke(1);
        return r;
    }

    // ---------------------------------------------------------------- підготовка сітки

    /// <summary>
    /// Зварює однакові вершини, спрощує сітку до ≤ maxPanels трикутників (кластеризація вершин на ґратці),
    /// прибирає вироджені й дубльовані трикутники та орієнтує кожну частину нормалями назовні.
    /// </summary>
    public static Mesh3D Prepare(Mesh3D mesh, int maxPanels) => Prepare(mesh, maxPanels, out _);

    /// <summary>
    /// Те саме, плюс пропуск тонких частин: якщо «товщина» частини 3V/A (для сфери — радіус, для пластини — 1.5 t)
    /// менша за половину розміру її панелей (або панелей менше 12), верх і низ частини майже збігаються — така частина
    /// дає сингулярні піки швидкості й хибні сили, тож її прибрано (skipped — скільки).
    /// </summary>
    public static Mesh3D Prepare(Mesh3D mesh, int maxPanels, out int skipped)
    {
        var all = PrepareAll(mesh, maxPanels);
        skipped = 0;
        if (all.PartStarts.Count == 0) return all; // одна частина — не прибираємо
        var kept = new Mesh3D { Name = all.Name };
        foreach (var part in all.Parts())
        {
            if (IsThin(part)) { skipped++; continue; }
            kept.Append(part);
        }
        return kept.TriangleCount > 0 ? kept : all;
    }

    private static bool IsThin(Mesh3D part)
    {
        int n = part.TriangleCount;
        if (n < 12) return true;
        var (lo, hi) = part.Bounds();
        var c = (lo + hi) / 2;
        double vol = 0, area = 0;
        var ind = part.Indices;
        for (int t = 0; t + 2 < ind.Count; t += 3)
        {
            Vec3 a = part.Vertices[ind[t]] - c, b = part.Vertices[ind[t + 1]] - c, d = part.Vertices[ind[t + 2]] - c;
            vol += Vec3.Dot(a, Vec3.Cross(b, d)) / 6;
            area += 0.5 * Vec3.Cross(b - a, d - a).Length;
        }
        if (!(area > 0)) return true;
        double panel = Math.Sqrt(area / n * 4 / Math.Sqrt(3)); // ребро рівностороннього трикутника тієї ж площі
        return 3 * Math.Abs(vol) / area < 0.5 * panel;
    }

    private static Mesh3D PrepareAll(Mesh3D mesh, int maxPanels)
    {
        var (min, max) = mesh.Bounds();
        double diag = (max - min).Length;
        if (!(diag > 0)) throw new InvalidOperationException("Модель має нульові габарити у площині XY.");
        maxPanels = Math.Max(50, maxPanels);

        // частини (колеса, крило, кузов) орієнтуються окремо
        var parts = mesh.PartStarts.Count > 0 ? mesh.Parts().ToList() : new List<Mesh3D> { mesh };
        double zc = 0.5 * (min.Z + max.Z);
        Mesh3D Cluster(double h)
        {
            var outMesh = new Mesh3D { Name = mesh.Name };
            // межа клітинок — у площині симетрії Z = zc: дзеркальні частини (ліве й праве колесо) спрощуються однаково
            var origin = new Vec3(min.X, min.Y, zc - h * Math.Ceiling((zc - min.Z) / h + 1e-9));
            foreach (var part in parts)
            {
                var pm = ClusterPart(part, h, origin);
                if (pm.TriangleCount == 0) continue;
                Orient(pm);
                outMesh.Append(pm);
            }
            return outMesh;
        }

        var result = Cluster(diag * 1e-7);
        if (result.TriangleCount <= maxPanels) return result;
        // бісекція розміру клітинки кластеризації
        double lo = diag * 1e-7, hi = diag * 0.2;
        Mesh3D best = Cluster(hi);
        for (int it = 0; it < 22; it++)
        {
            double mid = Math.Sqrt(lo * hi);
            var c = Cluster(mid);
            if (c.TriangleCount <= maxPanels) { hi = mid; best = c; }
            else lo = mid;
            if (hi / lo < 1.03) break;
        }
        return best;
    }

    private static Mesh3D ClusterPart(Mesh3D part, double h, Vec3 origin)
    {
        var map = new Dictionary<(long, long, long), int>();
        var sum = new List<Vec3>();
        var cnt = new List<int>();
        var remap = new int[part.Vertices.Count];
        for (int v = 0; v < part.Vertices.Count; v++)
        {
            var q = part.Vertices[v] - origin;
            var key = ((long)Math.Floor(q.X / h), (long)Math.Floor(q.Y / h), (long)Math.Floor(q.Z / h));
            if (!map.TryGetValue(key, out int id))
            {
                id = sum.Count;
                map[key] = id;
                sum.Add(new Vec3(0, 0, 0));
                cnt.Add(0);
            }
            sum[id] += part.Vertices[v];
            cnt[id]++;
            remap[v] = id;
        }
        var pts = new Vec3[sum.Count];
        for (int i = 0; i < pts.Length; i++) pts[i] = sum[i] / cnt[i];

        var seen = new Dictionary<(int, int, int), int>();
        var tris = new List<(int a, int b, int c)>();
        var removed = new List<bool>();
        var ind = part.Indices;
        for (int t = 0; t + 2 < ind.Count; t += 3)
        {
            int a = remap[ind[t]], b = remap[ind[t + 1]], c = remap[ind[t + 2]];
            if (a == b || b == c || a == c) continue;
            var area2 = Vec3.Cross(pts[b] - pts[a], pts[c] - pts[a]).Length;
            if (area2 < 1e-14 * h * h + 1e-300) continue;
            var key = Sorted(a, b, c);
            if (seen.TryGetValue(key, out int prev))
            {
                // той самий трикутник двічі (або протилежно орієнтований — тонка стінка злиплася): прибрати обидва
                removed[prev] = true;
                continue;
            }
            seen[key] = tris.Count;
            tris.Add((a, b, c));
            removed.Add(false);
        }
        var m = new Mesh3D { Name = part.Name };
        for (int i = 0; i < tris.Count; i++)
            if (!removed[i]) m.AddTriangle(pts[tris[i].a], pts[tris[i].b], pts[tris[i].c]);
        return m;
    }

    private static (int, int, int) Sorted(int a, int b, int c)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
        return (a, b, c);
    }

    /// <summary>Замкнена частина з від'ємним об'ємом вивернута — перевертаємо трикутники (нормалі назовні).</summary>
    private static void Orient(Mesh3D m)
    {
        var ind = m.Indices;
        var (lo, hi) = m.Bounds();
        var c = (lo + hi) / 2; // відносно центру — менше похибок округлення
        double vol = 0;
        for (int t = 0; t + 2 < ind.Count; t += 3)
            vol += Vec3.Dot(m.Vertices[ind[t]] - c, Vec3.Cross(m.Vertices[ind[t + 1]] - c, m.Vertices[ind[t + 2]] - c));
        if (vol >= 0) return;
        for (int t = 0; t + 2 < ind.Count; t += 3) (ind[t + 1], ind[t + 2]) = (ind[t + 2], ind[t + 1]);
    }

    internal static PanelSet BuildPanels(Mesh3D m)
    {
        int n = m.TriangleCount;
        var p = new PanelSet
        {
            V0 = new Vec3[n], V1 = new Vec3[n], V2 = new Vec3[n], C = new Vec3[n], N = new Vec3[n],
            A = new double[n], Size = new double[n], Self = new Vec3[n],
        };
        for (int t = 0; t < n; t++)
        {
            Vec3 a = m.Vertices[m.Indices[3 * t]], b = m.Vertices[m.Indices[3 * t + 1]], c = m.Vertices[m.Indices[3 * t + 2]];
            var cr = Vec3.Cross(b - a, c - a);
            double len = cr.Length;
            p.V0[t] = a; p.V1[t] = b; p.V2[t] = c;
            p.C[t] = (a + b + c) / 3;
            p.N[t] = len > 0 ? cr / len : new Vec3(0, 0, 1);
            p.A[t] = 0.5 * len;
            p.Size[t] = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
            p.Self[t] = EdgeSum(p.C[t], a, b, c, p.N[t]);
        }
        return p;
    }

    // ---------------------------------------------------------------- вплив панелі

    /// <summary>Швидкість у точці x від панелі j з одиничною інтенсивністю джерел.</summary>
    internal static Vec3 Influence(Vec3 x, PanelSet p, int j)
    {
        var d = x - p.C[j];
        double r2 = Vec3.Dot(d, d);
        double far = FarFactor * p.Size[j];
        if (r2 > far * far)
        {
            double r = Math.Sqrt(r2);
            return d * (p.A[j] * Inv4Pi / (r2 * r));
        }
        return NearInfluence(x, p.V0[j], p.V1[j], p.V2[j], p.N[j]);
    }

    /// <summary>Вплив дзеркального відображення панелі j відносно площини y = g.</summary>
    internal static Vec3 ImageInfluence(Vec3 x, PanelSet p, int j, double g)
    {
        // відображаємо точку замість панелі: v_image(x) = M·v(Mx), M — дзеркало по Y
        var xm = new Vec3(x.X, 2 * g - x.Y, x.Z);
        var v = Influence(xm, p, j);
        return new Vec3(v.X, -v.Y, v.Z);
    }

    /// <summary>Точна формула для плоского трикутника зі сталими джерелами: (1/4π)[Ω·n + Σ m_e·ln((r_a + r_b + d)/(r_a + r_b − d))].</summary>
    public static Vec3 NearInfluence(Vec3 x, Vec3 a, Vec3 b, Vec3 c, Vec3 n)
    {
        Vec3 r1 = a - x, r2 = b - x, r3 = c - x;
        double l1 = r1.Length, l2 = r2.Length, l3 = r3.Length;
        double triple = Vec3.Dot(r1, Vec3.Cross(r2, r3));
        double den = l1 * l2 * l3 + Vec3.Dot(r1, r2) * l3 + Vec3.Dot(r1, r3) * l2 + Vec3.Dot(r2, r3) * l1;
        double omega = -2 * Math.Atan2(triple, den); // > 0 з боку нормалі
        var v = omega * n + EdgeSum(x, a, b, c, n);
        return v * Inv4Pi;
    }

    private static Vec3 EdgeSum(Vec3 x, Vec3 a, Vec3 b, Vec3 c, Vec3 n) =>
        Edge(x, a, b, n) + Edge(x, b, c, n) + Edge(x, c, a, n);

    private static Vec3 Edge(Vec3 x, Vec3 a, Vec3 b, Vec3 n)
    {
        var e = b - a;
        double d = e.Length;
        if (d < 1e-300) return new Vec3(0, 0, 0);
        double ra = (x - a).Length, rb = (x - b).Length;
        double den = Math.Max(ra + rb - d, 1e-12 * d);
        double l = Math.Log((ra + rb + d) / den);
        var mEdge = Vec3.Cross(e, n) / d; // зовнішня нормаль ребра в площині панелі
        return mEdge * l;
    }

    // ---------------------------------------------------------------- GMRES

    /// <summary>GMRES(restart) для щільної матриці (рядки по n), розв'язок у x. Повертає ітерації й відносну нев'язку.</summary>
    internal static (int Iterations, double Residual) Gmres(double[] m, int n, double[] b, double[] x, double tol, int restart, int maxIter,
                                                         CancellationToken ct)
    {
        double bn = Norm(b);
        if (bn == 0) { Array.Clear(x); return (0, 0); }
        var r = new double[n];
        var w = new double[n];
        var v = new double[restart + 1][];
        for (int i = 0; i <= restart; i++) v[i] = new double[n];
        var h = new double[restart + 1, restart];
        var cs = new double[restart];
        var sn = new double[restart];
        var g = new double[restart + 1];
        int total = 0;
        double rel = 1;
        while (total < maxIter)
        {
            ct.ThrowIfCancellationRequested();
            MatVec(m, n, x, r);
            for (int i = 0; i < n; i++) r[i] = b[i] - r[i];
            double beta = Norm(r);
            rel = beta / bn;
            if (rel < tol) break;
            for (int i = 0; i < n; i++) v[0][i] = r[i] / beta;
            Array.Clear(g);
            g[0] = beta;
            int k = 0;
            for (; k < restart && total < maxIter; k++, total++)
            {
                MatVec(m, n, v[k], w);
                for (int j = 0; j <= k; j++)
                {
                    double hj = Dot(w, v[j]);
                    h[j, k] = hj;
                    for (int i = 0; i < n; i++) w[i] -= hj * v[j][i];
                }
                double hn = Norm(w);
                h[k + 1, k] = hn;
                if (hn > 1e-300) for (int i = 0; i < n; i++) v[k + 1][i] = w[i] / hn;
                for (int j = 0; j < k; j++)
                {
                    double t = cs[j] * h[j, k] + sn[j] * h[j + 1, k];
                    h[j + 1, k] = -sn[j] * h[j, k] + cs[j] * h[j + 1, k];
                    h[j, k] = t;
                }
                double den = Math.Sqrt(h[k, k] * h[k, k] + h[k + 1, k] * h[k + 1, k]);
                cs[k] = den > 0 ? h[k, k] / den : 1;
                sn[k] = den > 0 ? h[k + 1, k] / den : 0;
                h[k, k] = den;
                h[k + 1, k] = 0;
                g[k + 1] = -sn[k] * g[k];
                g[k] = cs[k] * g[k];
                rel = Math.Abs(g[k + 1]) / bn;
                if (rel < tol || hn <= 1e-300) { k++; total++; break; }
            }
            // зворотна підстановка
            var y = new double[k];
            for (int i = k - 1; i >= 0; i--)
            {
                double s = g[i];
                for (int j = i + 1; j < k; j++) s -= h[i, j] * y[j];
                y[i] = s / h[i, i];
            }
            for (int j = 0; j < k; j++)
            for (int i = 0; i < n; i++) x[i] += y[j] * v[j][i];
            if (rel < tol) break;
        }
        MatVec(m, n, x, r);
        for (int i = 0; i < n; i++) r[i] = b[i] - r[i];
        return (total, Norm(r) / bn);
    }

    private static void MatVec(double[] m, int n, double[] x, double[] y) =>
        Parallel.For(0, n, i =>
        {
            long row = (long)i * n;
            double s = 0;
            for (int j = 0; j < n; j++) s += m[row + j] * x[j];
            y[i] = s;
        });

    private static double Dot(double[] a, double[] b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    private static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
}
