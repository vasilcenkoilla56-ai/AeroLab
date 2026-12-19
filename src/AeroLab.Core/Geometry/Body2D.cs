namespace AeroLab.Core.Geometry;

/// <summary>
/// Замкнений 2D-контур тіла (переріз / силует). Інваріанти:
/// вузли впорядковані за годинниковою стрілкою, вузол 0 — найбільш задня точка
/// (задня кромка для профілю). Остання панель з'єднує вузол N-1 з вузлом 0.
/// </summary>
public sealed class Body2D
{
    private readonly Vec2[] _points;

    public string Name { get; }
    public IReadOnlyList<Vec2> Points => _points;
    public int Count => _points.Length;

    /// <summary>Тіло з гострою задньою кромкою: застосовується умова Кутти (є циркуляція).</summary>
    public bool IsLifting { get; }

    /// <summary>Характерна довжина (хорда), м.</summary>
    public double ReferenceLength { get; }

    /// <summary>Розмах / ширина для 3D-оцінок, м.</summary>
    public double Span { get; init; } = 1.0;

    /// <summary>Площа міделя, м² (для імпортованих 3D-моделей).</summary>
    public double? FrontalAreaOverride { get; init; }

    public string? SourceInfo { get; init; }

    public Body2D(string name, IEnumerable<Vec2> points, bool isLifting, double? referenceLength = null)
        : this(name, Canonicalize(points), isLifting, referenceLength, 0) { }

    private Body2D(string name, Vec2[] ordered, bool isLifting, double? referenceLength, int _)
    {
        if (ordered.Length < 3) throw new ArgumentException("Контур має містити щонайменше 3 точки.");
        Name = name;
        _points = ordered;
        IsLifting = isLifting;
        var b = ComputeBounds(ordered);
        ReferenceLength = referenceLength ?? (b.MaxX - b.MinX);
        if (ReferenceLength <= 0) throw new ArgumentException("Нульова характерна довжина контуру.");
    }

    private Body2D Derive(Vec2[] pts, double refLength, string? name = null) =>
        new(name ?? Name, pts, IsLifting, refLength, 0)
        {
            Span = Span,
            FrontalAreaOverride = FrontalAreaOverride,
            SourceInfo = SourceInfo,
        };

    public Body2D WithSpan(double span, double? frontalArea = null) =>
        new(Name, _points, IsLifting, ReferenceLength, 0)
        {
            Span = span,
            FrontalAreaOverride = frontalArea ?? FrontalAreaOverride,
            SourceInfo = SourceInfo,
        };

    // ---------------------------------------------------------------- властивості

    public (double MinX, double MinY, double MaxX, double MaxY) Bounds => ComputeBounds(_points);
    public double Height { get { var b = Bounds; return b.MaxY - b.MinY; } }
    public double Area => -SignedArea(_points);

    public double Perimeter
    {
        get
        {
            double p = 0;
            for (int i = 0; i < _points.Length; i++) p += (_points[(i + 1) % _points.Length] - _points[i]).Length;
            return p;
        }
    }

    public int LeadingEdgeIndex => FindExtreme(_points, rear: false);
    public Vec2 LeadingEdge => _points[LeadingEdgeIndex];
    public Vec2 TrailingEdge => _points[0];

    // ---------------------------------------------------------------- перетворення

    public Body2D Scaled(double s) =>
        new(Name, _points.Select(p => p * s).ToArray(), IsLifting, ReferenceLength * s, 0)
        {
            Span = Span * s,
            FrontalAreaOverride = FrontalAreaOverride * s * s,
            SourceInfo = SourceInfo,
        };

    /// <summary>Поворот навколо точки зі збереженням нумерації вузлів.</summary>
    public Body2D RotatedAround(Vec2 pivot, double angleRad) =>
        Derive(_points.Select(p => p.RotateAround(pivot, angleRad)).ToArray(), ReferenceLength);

    /// <summary>Нормування: передня кромка в (0,0), довжини в частках хорди.</summary>
    public Body2D NormalizedToChord()
    {
        var le = LeadingEdge;
        double c = ReferenceLength;
        return Derive(_points.Select(p => (p - le) / c).ToArray(), 1.0);
    }

    /// <summary>
    /// Перерозбиття на задану кількість панелей з косинусним згущенням
    /// біля передньої та задньої точок (окремо для нижньої та верхньої поверхонь).
    /// </summary>
    public Body2D Resampled(int panels)
    {
        panels = Math.Max(12, panels);
        int iLe = LeadingEdgeIndex;
        var lower = new List<Vec2>();
        for (int i = 0; i <= iLe; i++) lower.Add(_points[i]);
        var upper = new List<Vec2>();
        for (int i = iLe; i < _points.Length; i++) upper.Add(_points[i]);
        upper.Add(_points[0]);

        int nl = panels / 2, nu = panels - nl;
        var lp = ResampleCosine(lower, nl);
        var up = ResampleCosine(upper, nu);
        var result = new List<Vec2>(panels);
        result.AddRange(lp);
        for (int k = 1; k < up.Count - 1; k++) result.Add(up[k]);
        return Derive(result.ToArray(), ReferenceLength);
    }

    /// <summary>Перевірка належності точки внутрішності контуру (метод променя).</summary>
    public bool Contains(Vec2 p)
    {
        bool inside = false;
        int n = _points.Length;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = _points[i];
            var b = _points[j];
            if ((a.Y > p.Y) != (b.Y > p.Y))
            {
                double x = (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X;
                if (p.X < x) inside = !inside;
            }
        }
        return inside;
    }

    // ---------------------------------------------------------------- статичні утиліти

    public static double SignedArea(IReadOnlyList<Vec2> pts)
    {
        double a = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var q = pts[(i + 1) % pts.Count];
            a += p.X * q.Y - q.X * p.Y;
        }
        return 0.5 * a;
    }

    public static (double MinX, double MinY, double MaxX, double MaxY) ComputeBounds(IReadOnlyList<Vec2> pts)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in pts)
        {
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
        }
        return (minX, minY, maxX, maxY);
    }

    /// <summary>Найбільш задня (rear) або передня точка; при рівності — найближча до середини за висотою.</summary>
    private static int FindExtreme(IReadOnlyList<Vec2> pts, bool rear)
    {
        var b = ComputeBounds(pts);
        double target = rear ? b.MaxX : b.MinX;
        double tol = 1e-6 * Math.Max(b.MaxX - b.MinX, 1e-12);
        double yc = 0.5 * (b.MinY + b.MaxY);
        int best = -1;
        double bestDy = double.MaxValue;
        for (int i = 0; i < pts.Count; i++)
        {
            if (Math.Abs(pts[i].X - target) > tol) continue;
            double dy = Math.Abs(pts[i].Y - yc);
            if (dy < bestDy) { bestDy = dy; best = i; }
        }
        return Math.Max(best, 0);
    }

    private static Vec2[] Canonicalize(IEnumerable<Vec2> input)
    {
        var list = new List<Vec2>();
        foreach (var p in input)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
            if (list.Count == 0 || (p - list[^1]).Length > 1e-12) list.Add(p);
        }
        if (list.Count < 3) throw new ArgumentException("Контур має містити щонайменше 3 різні точки.");
        var b = ComputeBounds(list);
        double eps = 1e-9 * Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY);
        if ((list[0] - list[^1]).Length <= eps) list.RemoveAt(list.Count - 1);
        if (SignedArea(list) > 0) list.Reverse(); // за годинниковою стрілкою
        int rear = FindExtreme(list, rear: true);
        var result = new Vec2[list.Count];
        for (int i = 0; i < list.Count; i++) result[i] = list[(rear + i) % list.Count];
        return result;
    }

    private static List<Vec2> ResampleCosine(IReadOnlyList<Vec2> poly, int segments)
    {
        var cum = new double[poly.Count];
        for (int i = 1; i < poly.Count; i++) cum[i] = cum[i - 1] + (poly[i] - poly[i - 1]).Length;
        double total = cum[^1];
        var result = new List<Vec2>(segments + 1);
        int seg = 0;
        for (int k = 0; k <= segments; k++)
        {
            double s = total * 0.5 * (1 - Math.Cos(Math.PI * k / segments));
            while (seg < poly.Count - 2 && cum[seg + 1] < s) seg++;
            double len = cum[seg + 1] - cum[seg];
            double t = len > 0 ? Math.Clamp((s - cum[seg]) / len, 0, 1) : 0;
            result.Add(Vec2.Lerp(poly[seg], poly[seg + 1], t));
        }
        return result;
    }
}
