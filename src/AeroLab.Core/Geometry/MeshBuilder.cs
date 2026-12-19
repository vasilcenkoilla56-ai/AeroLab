namespace AeroLab.Core.Geometry;

/// <summary>Побудова 3D-сіток з 2D-перерізів: видавлювання на розмах, тіло обертання, сфера.</summary>
public static class MeshBuilder
{
    /// <summary>
    /// Видавлювання контуру вздовж осі Z на розмах span (симетрично відносно z = 0).
    /// widthFactor(x, y) — необов'язковий множник півширини (звуження кузова в плані, завал боковин).
    /// </summary>
    public static Mesh3D Extrude(Body2D body, double span, Func<double, double, double>? widthFactor = null)
    {
        var pts = body.Points;
        int n = pts.Count;
        double h = span / 2;
        var mesh = new Mesh3D { Name = body.Name };
        Vec3 P(int i, double side)
        {
            var p = pts[i];
            double f = widthFactor?.Invoke(p.X, p.Y) ?? 1.0;
            return new Vec3(p.X, p.Y, side * h * f);
        }

        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            Vec3 a0 = P(i, -1), b0 = P(j, -1), a1 = P(i, 1), b1 = P(j, 1);
            mesh.AddTriangle(a0, b0, b1);
            mesh.AddTriangle(a0, b1, a1);
        }
        foreach (var (a, b, c) in Triangulate(pts))
        {
            mesh.AddTriangle(P(a, 1), P(b, 1), P(c, 1));
            mesh.AddTriangle(P(a, -1), P(c, -1), P(b, -1));
        }
        return mesh;
    }

    /// <summary>Множник ширини кузова авто: звуження спереду/ззаду в плані та завал боковин угорі.</summary>
    public static Func<double, double, double> CarWidthProfile(Body2D body)
    {
        var (minX, minY, maxX, maxY) = body.Bounds;
        double L = maxX - minX, H = maxY - minY;
        return (x, y) =>
        {
            double xn = Math.Clamp((x - minX) / L, 0, 1), yn = Math.Clamp((y - minY) / H, 0, 1);
            double plan = 0.84 + 0.16 * Math.Sqrt(Math.Sin(Math.PI * xn));
            double tumble = 1 - 0.25 * Math.Max(0, yn - 0.55) / 0.45;
            return plan * tumble;
        };
    }

    /// <summary>Тіло обертання навколо осі X: обертається верхня половина контуру (для конуса).</summary>
    public static Mesh3D Revolve(Body2D body, int segments = 48)
    {
        var pts = body.Points;
        int n = pts.Count, iLe = body.LeadingEdgeIndex;
        double axisY = 0.5 * (pts[iLe].Y + pts[0].Y);
        var prof = new List<Vec2>();
        for (int i = iLe; i < n; i++) prof.Add(pts[i]);
        prof.Add(pts[0]);

        var mesh = new Mesh3D { Name = body.Name };
        Vec3 V(Vec2 p, int j)
        {
            double r = Math.Abs(p.Y - axisY), phi = 2 * Math.PI * j / segments;
            return new Vec3(p.X, axisY + r * Math.Cos(phi), r * Math.Sin(phi));
        }
        for (int k = 0; k + 1 < prof.Count; k++)
        for (int j = 0; j < segments; j++)
        {
            Vec3 a = V(prof[k], j), b = V(prof[k], j + 1), c = V(prof[k + 1], j + 1), d = V(prof[k + 1], j);
            mesh.AddTriangle(a, b, c);
            mesh.AddTriangle(a, c, d);
        }
        // закриваємо торці, якщо профіль не сходиться до осі
        foreach (var end in new[] { prof[0], prof[^1] })
        {
            if (Math.Abs(end.Y - axisY) < 1e-9) continue;
            var center = new Vec3(end.X, axisY, 0);
            for (int j = 0; j < segments; j++) mesh.AddTriangle(center, V(end, j), V(end, j + 1));
        }
        return mesh;
    }

    /// <summary>Тіло обертання навколо осі X за профілем (x, r); торці з r &gt; 0 закриваються.</summary>
    public static Mesh3D RevolveProfile(IReadOnlyList<Vec2> xr, int segments = 32, string name = "revolve")
    {
        var mesh = new Mesh3D { Name = name };
        Vec3 V(Vec2 p, int j)
        {
            double phi = 2 * Math.PI * j / segments;
            return new Vec3(p.X, p.Y * Math.Cos(phi), p.Y * Math.Sin(phi));
        }
        for (int k = 0; k + 1 < xr.Count; k++)
        for (int j = 0; j < segments; j++)
        {
            Vec3 a = V(xr[k], j), b = V(xr[k], j + 1), c = V(xr[k + 1], j + 1), d = V(xr[k + 1], j);
            if (xr[k].Y > 1e-12) mesh.AddTriangle(a, c, b);
            if (xr[k + 1].Y > 1e-12) mesh.AddTriangle(a, d, c);
        }
        if (xr[0].Y > 1e-12)
            for (int j = 0; j < segments; j++) mesh.AddTriangle(new Vec3(xr[0].X, 0, 0), V(xr[0], j), V(xr[0], j + 1));
        if (xr[^1].Y > 1e-12)
            for (int j = 0; j < segments; j++) mesh.AddTriangle(new Vec3(xr[^1].X, 0, 0), V(xr[^1], j + 1), V(xr[^1], j));
        return mesh;
    }

    /// <summary>UV-сфера (для тестів і демонстрацій).</summary>
    public static Mesh3D Sphere(double radius, int segments = 32)
    {
        var mesh = new Mesh3D { Name = "sphere" };
        int rings = segments / 2;
        Vec3 V(int r, int s)
        {
            double th = Math.PI * r / rings, ph = 2 * Math.PI * s / segments;
            return new Vec3(radius * Math.Cos(th), radius * Math.Sin(th) * Math.Cos(ph), radius * Math.Sin(th) * Math.Sin(ph));
        }
        for (int r = 0; r < rings; r++)
        for (int s = 0; s < segments; s++)
        {
            Vec3 a = V(r, s), b = V(r, s + 1), c = V(r + 1, s + 1), d = V(r + 1, s);
            if (r > 0) mesh.AddTriangle(a, b, c);
            if (r < rings - 1) mesh.AddTriangle(a, c, d);
        }
        return mesh;
    }

    /// <summary>Тріангуляція простого багатокутника методом відсікання вух (з запасним віялом).</summary>
    public static List<(int a, int b, int c)> Triangulate(IReadOnlyList<Vec2> poly)
    {
        var tris = new List<(int, int, int)>();
        var idx = Enumerable.Range(0, poly.Count).ToList();
        bool ccw = Body2D.SignedArea(poly) > 0;
        var (minX, minY, maxX, maxY) = Body2D.ComputeBounds(poly);
        double eps = 1e-12 * Math.Max((maxX - minX) * (maxY - minY), 1e-30);

        while (idx.Count > 3)
        {
            bool clipped = false;
            int cnt = idx.Count;
            for (int k = 0; k < cnt && !clipped; k++)
            {
                int i0 = idx[(k - 1 + cnt) % cnt], i1 = idx[k], i2 = idx[(k + 1) % cnt];
                Vec2 a = poly[i0], b = poly[i1], c = poly[i2];
                double cross = Vec2.Cross(b - a, c - b);
                if (ccw ? cross < -eps : cross > eps) continue; // увігнута вершина
                bool inside = false;
                if (Math.Abs(cross) > eps)
                {
                    foreach (int m in idx)
                    {
                        if (m == i0 || m == i1 || m == i2) continue;
                        if (PointInTriangle(poly[m], a, b, c)) { inside = true; break; }
                    }
                }
                if (inside) continue;
                tris.Add((i0, i1, i2));
                idx.RemoveAt(k);
                clipped = true;
            }
            if (!clipped)
            {
                for (int k = 1; k + 1 < idx.Count; k++) tris.Add((idx[0], idx[k], idx[k + 1]));
                return tris;
            }
        }
        tris.Add((idx[0], idx[1], idx[2]));
        return tris;
    }

    private static bool PointInTriangle(Vec2 p, Vec2 a, Vec2 b, Vec2 c)
    {
        double d1 = Vec2.Cross(b - a, p - a), d2 = Vec2.Cross(c - b, p - b), d3 = Vec2.Cross(a - c, p - c);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }
}

/// <summary>Вокселізація замкненої сітки: розмітка оболонки + заливка зовнішнього простору.</summary>
public static class Voxelizer
{
    /// <summary>Сітка задана в координатах решітки (воксель (i,j,k) займає [i,i+1)×[j,j+1)×[k,k+1)).</summary>
    public static bool[] Voxelize(Mesh3D mesh, int nx, int ny, int nz)
    {
        if (mesh.PartStarts.Count == 0) return VoxelizeSingle(mesh, nx, ny, nz);
        // кілька частин (об'єкти з Blender, колеса, антикрило), що можуть перетинатися: об'єднання вокселізацій.
        // Кожна частина вокселізується лише у своїх габаритах (+1 комірка) — сцена з сотнями об'єктів лишається швидкою.
        var union = new bool[nx * ny * nz];
        foreach (var part in mesh.Parts()) VoxelizeInto(part, union, nx, ny, nz);
        // частини без «кришок» (кузов окремо від скла тощо) замикають порожнини — заповнюємо їх
        FillCavities(union, nx, ny, nz);
        return union;
    }

    private static void VoxelizeInto(Mesh3D part, bool[] union, int nx, int ny, int nz)
    {
        var (min, max) = part.Bounds();
        if (!double.IsFinite(min.X + min.Y + min.Z + max.X + max.Y + max.Z)) return;
        static int Lo(double v) => (int)Math.Max(-1, Math.Floor(Math.Max(v, -1e6))) - 1;
        static int Hi(double v) => (int)Math.Min(1e6, Math.Ceiling(Math.Min(v, 1e6))) + 1;
        int i0 = Math.Max(0, Lo(min.X)), i1 = Math.Min(nx - 1, Hi(max.X));
        int j0 = Math.Max(0, Lo(min.Y)), j1 = Math.Min(ny - 1, Hi(max.Y));
        int k0 = Math.Max(0, Lo(min.Z)), k1 = Math.Min(nz - 1, Hi(max.Z));
        if (i0 > i1 || j0 > j1 || k0 > k1) return; // частина поза доменом
        int sx = i1 - i0 + 1, sy = j1 - j0 + 1, sz = k1 - k0 + 1;
        var shift = new Vec3(i0, j0, k0);
        var local = VoxelizeSingle(part.WithVertices(part.Vertices.Select(v => v - shift)), sx, sy, sz);
        Parallel.For(0, sz, k =>
        {
            for (int j = 0; j < sy; j++)
            {
                int src = (k * sy + j) * sx, dst = ((k + k0) * ny + j + j0) * nx + i0;
                for (int i = 0; i < sx; i++) if (local[src + i]) union[dst + i] = true;
            }
        });
    }

    /// <summary>Рідинні комірки, недосяжні від меж домену (замкнені всередині тіла), стають твердими.</summary>
    public static void FillCavities(bool[] solid, int nx, int ny, int nz)
    {
        int n = nx * ny * nz, plane = nx * ny;
        var reached = new bool[n];
        var stack = new Stack<int>();
        void Push(int id)
        {
            if (solid[id] || reached[id]) return;
            reached[id] = true;
            stack.Push(id);
        }
        for (int k = 0; k < nz; k++)
        for (int j = 0; j < ny; j++) { Push((k * ny + j) * nx); Push((k * ny + j) * nx + nx - 1); }
        for (int k = 0; k < nz; k++)
        for (int i = 0; i < nx; i++) { Push(k * plane + i); Push(k * plane + (ny - 1) * nx + i); }
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++) { Push(j * nx + i); Push((nz - 1) * plane + j * nx + i); }
        while (stack.Count > 0)
        {
            int id = stack.Pop();
            int i = id % nx, j = id / nx % ny, k = id / plane;
            if (i > 0) Push(id - 1);
            if (i < nx - 1) Push(id + 1);
            if (j > 0) Push(id - nx);
            if (j < ny - 1) Push(id + nx);
            if (k > 0) Push(id - plane);
            if (k < nz - 1) Push(id + plane);
        }
        for (int id = 0; id < n; id++) if (!reached[id]) solid[id] = true;
    }

    private static bool[] VoxelizeSingle(Mesh3D mesh, int nx, int ny, int nz)
    {
        int n = nx * ny * nz;
        var shell = new bool[n];
        var v = mesh.Vertices;
        var ind = mesh.Indices;
        Parallel.For(0, ind.Count / 3, t =>
        {
            Vec3 a = v[ind[3 * t]], b = v[ind[3 * t + 1]], c = v[ind[3 * t + 2]];
            double maxEdge = Math.Max((b - a).Length, Math.Max((c - a).Length, (c - b).Length));
            int m = (int)Math.Ceiling(maxEdge / 0.4) + 1;
            for (int u = 0; u <= m; u++)
            for (int w = 0; w <= m - u; w++)
            {
                var p = a + (b - a) * ((double)u / m) + (c - a) * ((double)w / m);
                int i = (int)Math.Floor(p.X), j = (int)Math.Floor(p.Y), k = (int)Math.Floor(p.Z);
                if (i >= 0 && j >= 0 && k >= 0 && i < nx && j < ny && k < nz) shell[(k * ny + j) * nx + i] = true;
            }
        });

        // заливка зовнішньої області (6-зв'язність) від меж домену
        var outside = new bool[n];
        var stack = new Stack<int>();
        void Seed(int i, int j, int k)
        {
            int id = (k * ny + j) * nx + i;
            if (!shell[id] && !outside[id]) { outside[id] = true; stack.Push(id); }
        }
        for (int k = 0; k < nz; k++)
        for (int j = 0; j < ny; j++) { Seed(0, j, k); Seed(nx - 1, j, k); }
        for (int k = 0; k < nz; k++)
        for (int i = 0; i < nx; i++) { Seed(i, 0, k); Seed(i, ny - 1, k); }
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++) { Seed(i, j, 0); Seed(i, j, nz - 1); }

        int plane = nx * ny;
        while (stack.Count > 0)
        {
            int id = stack.Pop();
            int i = id % nx, j = id / nx % ny, k = id / plane;
            if (i > 0) Visit(id - 1);
            if (i < nx - 1) Visit(id + 1);
            if (j > 0) Visit(id - nx);
            if (j < ny - 1) Visit(id + nx);
            if (k > 0) Visit(id - plane);
            if (k < nz - 1) Visit(id + plane);
        }

        var solid = new bool[n];
        for (int id = 0; id < n; id++) solid[id] = !outside[id];
        RefineShellByParity(mesh, shell, solid, nx, ny, nz);
        return solid;

        void Visit(int id)
        {
            if (shell[id] || outside[id]) return;
            outside[id] = true;
            stack.Push(id);
        }
    }

    /// <summary>
    /// Воксель оболонки вважається твердим, лише якщо його центр усередині тіла (парність перетинів
    /// променя вздовж X). Для стовпців з непарною кількістю перетинів (незамкнена сітка) оболонку залишаємо.
    /// </summary>
    private static void RefineShellByParity(Mesh3D mesh, bool[] shell, bool[] solid, int nx, int ny, int nz)
    {
        var v = mesh.Vertices;
        var ind = mesh.Indices;
        var buckets = new List<int>?[ny * nz];
        for (int t = 0; t < ind.Count / 3; t++)
        {
            Vec3 a = v[ind[3 * t]], b = v[ind[3 * t + 1]], c = v[ind[3 * t + 2]];
            int j0 = Math.Max(0, (int)Math.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5));
            int j1 = Math.Min(ny - 1, (int)Math.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5));
            int k0 = Math.Max(0, (int)Math.Ceiling(Math.Min(a.Z, Math.Min(b.Z, c.Z)) - 0.5));
            int k1 = Math.Min(nz - 1, (int)Math.Floor(Math.Max(a.Z, Math.Max(b.Z, c.Z)) - 0.5));
            for (int k = k0; k <= k1; k++)
            for (int j = j0; j <= j1; j++)
                (buckets[k * ny + j] ??= new List<int>()).Add(t);
        }

        Parallel.For(0, ny * nz, col =>
        {
            int j = col % ny, k = col / ny;
            int baseId = col * nx;
            bool any = false;
            for (int i = 0; i < nx && !any; i++) any = shell[baseId + i];
            if (!any) return;
            double py = j + 0.5 + 1.1e-6, pz = k + 0.5 + 1.7e-6; // зсув, щоб не влучати в ребра
            var xs = new List<double>();
            if (buckets[col] is { } list)
            {
                foreach (int t in list)
                {
                    Vec3 a = v[ind[3 * t]], b = v[ind[3 * t + 1]], c = v[ind[3 * t + 2]];
                    double bay = b.Y - a.Y, baz = b.Z - a.Z, cay = c.Y - a.Y, caz = c.Z - a.Z;
                    double d = bay * caz - baz * cay;
                    if (Math.Abs(d) < 1e-15) continue;
                    double pay = py - a.Y, paz = pz - a.Z;
                    double l1 = (pay * caz - paz * cay) / d;
                    double l2 = (bay * paz - baz * pay) / d;
                    if (l1 < 0 || l2 < 0 || l1 + l2 > 1) continue;
                    xs.Add(a.X + l1 * (b.X - a.X) + l2 * (c.X - a.X));
                }
            }
            if (xs.Count == 0 || xs.Count % 2 == 1) return; // ненадійно — лишаємо оболонку твердою
            xs.Sort();
            int crossed = 0;
            for (int i = 0; i < nx; i++)
            {
                double x = i + 0.5;
                while (crossed < xs.Count && xs[crossed] < x) crossed++;
                int id = baseId + i;
                if (shell[id]) solid[id] = crossed % 2 == 1;
            }
        });
    }
}
