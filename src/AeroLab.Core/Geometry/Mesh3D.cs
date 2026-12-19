namespace AeroLab.Core.Geometry;

/// <summary>Трикутна сітка. Осі: X — потік, Y — вгору, Z — розмах.</summary>
public sealed class Mesh3D
{
    public List<Vec3> Vertices { get; } = new();
    public List<int> Indices { get; } = new();
    public string Name { get; init; } = "mesh";
    public int TriangleCount => Indices.Count / 3;

    /// <summary>
    /// Початкові трикутники окремих замкнених частин (кузов, колеса, антикрило), крім першої.
    /// Частини можуть перетинатися — вокселізатор обробляє кожну окремо й об'єднує результат.
    /// </summary>
    public List<int> PartStarts { get; } = new();

    /// <summary>Додає іншу сітку як окрему частину.</summary>
    public void Append(Mesh3D other)
    {
        if (TriangleCount > 0) PartStarts.Add(TriangleCount);
        int baseV = Vertices.Count;
        Vertices.AddRange(other.Vertices);
        foreach (int i in other.Indices) Indices.Add(baseV + i);
    }

    /// <summary>Частини сітки як окремі сітки.</summary>
    public IEnumerable<Mesh3D> Parts()
    {
        if (PartStarts.Count == 0) { yield return this; yield break; }
        var starts = new List<int> { 0 };
        starts.AddRange(PartStarts);
        starts.Add(TriangleCount);
        for (int p = 0; p + 1 < starts.Count; p++)
        {
            var m = new Mesh3D { Name = Name };
            var map = new Dictionary<int, int>();
            for (int t = starts[p]; t < starts[p + 1]; t++)
                for (int k = 0; k < 3; k++)
                {
                    int vi = Indices[3 * t + k];
                    if (!map.TryGetValue(vi, out int ni)) { ni = m.Vertices.Count; map[vi] = ni; m.Vertices.Add(Vertices[vi]); }
                    m.Indices.Add(ni);
                }
            yield return m;
        }
    }

    /// <summary>Копія топології (індекси й частини) з новими вершинами.</summary>
    public Mesh3D WithVertices(IEnumerable<Vec3> vertices)
    {
        var m = new Mesh3D { Name = Name };
        m.Vertices.AddRange(vertices);
        m.Indices.AddRange(Indices);
        m.PartStarts.AddRange(PartStarts);
        return m;
    }

    public void AddTriangle(Vec3 a, Vec3 b, Vec3 c)
    {
        int i = Vertices.Count;
        Vertices.Add(a); Vertices.Add(b); Vertices.Add(c);
        Indices.Add(i); Indices.Add(i + 1); Indices.Add(i + 2);
    }

    public (Vec3 Min, Vec3 Max) Bounds()
    {
        if (Vertices.Count == 0) return (default, default);
        var min = Vertices[0];
        var max = Vertices[0];
        foreach (var v in Vertices) { min = Vec3.Min(min, v); max = Vec3.Max(max, v); }
        return (min, max);
    }

    /// <summary>Масштаб і поворот навколо центру габаритів; результат зсунуто так, що min = (0,0,0).</summary>
    public Mesh3D Transformed(double scale, double rxDeg, double ryDeg, double rzDeg)
    {
        var (min, max) = Bounds();
        var center = (min + max) * 0.5;
        double k = Math.PI / 180;
        var result = WithVertices(Vertices.Select(v => ((v - center) * scale).RotateXYZ(rxDeg * k, ryDeg * k, rzDeg * k)));
        var (nmin, _) = result.Bounds();
        for (int i = 0; i < result.Vertices.Count; i++) result.Vertices[i] -= nmin;
        return result;
    }

    public double SurfaceArea()
    {
        double a = 0;
        for (int t = 0; t < Indices.Count; t += 3)
        {
            var p = Vertices[Indices[t]];
            var q = Vertices[Indices[t + 1]];
            var r = Vertices[Indices[t + 2]];
            a += 0.5 * Vec3.Cross(q - p, r - p).Length;
        }
        return a;
    }

    /// <summary>Об'єм (для замкнених сіток) через суму знакових тетраедрів.</summary>
    public double Volume()
    {
        double v = 0;
        for (int t = 0; t < Indices.Count; t += 3)
        {
            var p = Vertices[Indices[t]];
            var q = Vertices[Indices[t + 1]];
            var r = Vertices[Indices[t + 2]];
            v += Vec3.Dot(p, Vec3.Cross(q, r)) / 6.0;
        }
        return Math.Abs(v);
    }

    /// <summary>Прямокутний паралелепіпед (для тестів і демонстрації).</summary>
    public static Mesh3D Box(double lx, double ly, double lz)
    {
        var m = new Mesh3D { Name = "box" };
        Vec3 V(double x, double y, double z) => new(x * lx, y * ly, z * lz);
        void Quad(Vec3 a, Vec3 b, Vec3 c, Vec3 d) { m.AddTriangle(a, b, c); m.AddTriangle(a, c, d); }
        Quad(V(0, 0, 0), V(1, 0, 0), V(1, 1, 0), V(0, 1, 0));
        Quad(V(0, 0, 1), V(0, 1, 1), V(1, 1, 1), V(1, 0, 1));
        Quad(V(0, 0, 0), V(0, 0, 1), V(1, 0, 1), V(1, 0, 0));
        Quad(V(0, 1, 0), V(1, 1, 0), V(1, 1, 1), V(0, 1, 1));
        Quad(V(0, 0, 0), V(0, 1, 0), V(0, 1, 1), V(0, 0, 1));
        Quad(V(1, 0, 0), V(1, 0, 1), V(1, 1, 1), V(1, 1, 0));
        return m;
    }
}
