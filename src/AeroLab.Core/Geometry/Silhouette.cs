namespace AeroLab.Core.Geometry;

/// <summary>
/// Перетворення 3D-сітки у 2D-тіло: растеризація бічної проєкції (площина XY),
/// заповнення порожнин, трасування зовнішнього контуру (Moore-neighbor),
/// згладжування і спрощення (Дуглас–Пекер). Площа міделя — з проєкції на площину ZY.
/// </summary>
public static class Silhouette
{
    public sealed record Result(Body2D Body, double FrontalArea, double Length, double Height, double Width,
                                double SurfaceArea, double Volume, int Triangles);

    public static Result FromMesh(Mesh3D mesh, int panels, int resolution = 360)
    {
        var (min, max) = mesh.Bounds();
        double length = max.X - min.X, height = max.Y - min.Y, width = max.Z - min.Z;
        if (length <= 0 || height <= 0) throw new InvalidDataException("Модель має нульові габарити у площині XY.");

        // ---- бічний силует
        var side = Rasterize(mesh, v => (v.X, v.Y), min.X, min.Y, length, height, resolution, out double cell);
        FillHolesKeepLargest(side.mask, side.nx, side.ny);
        var contourCells = TraceContour(side.mask, side.nx, side.ny);
        if (contourCells.Count < 8) throw new InvalidDataException("Не вдалося побудувати силует моделі.");
        const int pad = 2;
        var pts = contourCells
            .Select(c => new Vec2(min.X + (c.i - pad + 0.5) * cell, min.Y + (c.j - pad + 0.5) * cell))
            .ToList();
        pts = Smooth(pts, 2);
        pts = DouglasPeucker(pts, 0.6 * cell);

        // ---- площа міделя
        double frontal = 0;
        if (width > 0)
        {
            var front = Rasterize(mesh, v => (v.Z, v.Y), min.Z, min.Y, width, height, resolution, out double fc);
            FillHolesKeepLargest(front.mask, front.nx, front.ny);
            frontal = front.mask.Count(b => b) * fc * fc;
        }

        var body = new Body2D(mesh.Name, pts, isLifting: false, length)
        {
            Span = width > 0 ? width : 1.0,
            FrontalAreaOverride = frontal > 0 ? frontal : null,
            SourceInfo = $"3D-модель: {mesh.TriangleCount} трикутників",
        }.Resampled(panels);

        return new Result(body, frontal, length, height, width, mesh.SurfaceArea(), mesh.Volume(), mesh.TriangleCount);
    }

    private static (bool[] mask, int nx, int ny) Rasterize(Mesh3D mesh, Func<Vec3, (double u, double v)> proj,
        double u0, double v0, double du, double dv, int resolution, out double cell)
    {
        const int pad = 2;
        double size = Math.Max(du, dv);
        cell = size / resolution;
        int nx = (int)Math.Ceiling(du / cell) + 2 * pad;
        int ny = (int)Math.Ceiling(dv / cell) + 2 * pad;
        var mask = new bool[nx * ny];
        double c = cell;
        double ox = u0 - pad * c, oy = v0 - pad * c;

        for (int t = 0; t < mesh.Indices.Count; t += 3)
        {
            var (ax, ay) = proj(mesh.Vertices[mesh.Indices[t]]);
            var (bx, by) = proj(mesh.Vertices[mesh.Indices[t + 1]]);
            var (cx, cy) = proj(mesh.Vertices[mesh.Indices[t + 2]]);
            // у координати клітинок
            ax = (ax - ox) / c; ay = (ay - oy) / c;
            bx = (bx - ox) / c; by = (by - oy) / c;
            cx = (cx - ox) / c; cy = (cy - oy) / c;

            int i0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            int i1 = Math.Min(nx - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int j0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
            int j1 = Math.Min(ny - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);

            if (Math.Abs(area) > 1e-12)
            {
                for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    double px = i + 0.5, py = j + 0.5;
                    double w0 = (bx - px) * (cy - py) - (by - py) * (cx - px);
                    double w1 = (cx - px) * (ay - py) - (cy - py) * (ax - px);
                    double w2 = (ax - px) * (by - py) - (ay - py) * (bx - px);
                    bool inside = area > 0 ? (w0 >= 0 && w1 >= 0 && w2 >= 0) : (w0 <= 0 && w1 <= 0 && w2 <= 0);
                    if (inside) mask[j * nx + i] = true;
                }
            }
            // ребра — щоб тонкі (ребром до площини) трикутники не давали розривів
            Line(mask, nx, ny, ax, ay, bx, by);
            Line(mask, nx, ny, bx, by, cx, cy);
            Line(mask, nx, ny, cx, cy, ax, ay);
        }
        return (mask, nx, ny);
    }

    private static void Line(bool[] mask, int nx, int ny, double x0, double y0, double x1, double y1)
    {
        int steps = (int)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) * 2) + 1;
        for (int k = 0; k <= steps; k++)
        {
            double t = (double)k / steps;
            int i = (int)(x0 + (x1 - x0) * t), j = (int)(y0 + (y1 - y0) * t);
            if (i >= 0 && i < nx && j >= 0 && j < ny) mask[j * nx + i] = true;
        }
    }

    /// <summary>Заповнює внутрішні порожнини і залишає лише найбільшу зв'язну компоненту.</summary>
    private static void FillHolesKeepLargest(bool[] mask, int nx, int ny)
    {
        // 1) зовнішня область — заливка від меж
        var outside = new bool[mask.Length];
        var stack = new Stack<int>();
        for (int i = 0; i < nx; i++) { stack.Push(i); stack.Push((ny - 1) * nx + i); }
        for (int j = 0; j < ny; j++) { stack.Push(j * nx); stack.Push(j * nx + nx - 1); }
        while (stack.Count > 0)
        {
            int id = stack.Pop();
            if (outside[id] || mask[id]) continue;
            outside[id] = true;
            int i = id % nx, j = id / nx;
            if (i > 0) stack.Push(id - 1);
            if (i < nx - 1) stack.Push(id + 1);
            if (j > 0) stack.Push(id - nx);
            if (j < ny - 1) stack.Push(id + nx);
        }
        for (int k = 0; k < mask.Length; k++) mask[k] = !outside[k];

        // 2) найбільша 8-зв'язна компонента
        var label = new int[mask.Length];
        int best = 0, bestSize = 0, current = 0;
        for (int start = 0; start < mask.Length; start++)
        {
            if (!mask[start] || label[start] != 0) continue;
            current++;
            int size = 0;
            stack.Push(start);
            label[start] = current;
            while (stack.Count > 0)
            {
                int id = stack.Pop();
                size++;
                int i = id % nx, j = id / nx;
                for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int ii = i + di, jj = j + dj;
                    if (ii < 0 || jj < 0 || ii >= nx || jj >= ny) continue;
                    int n = jj * nx + ii;
                    if (mask[n] && label[n] == 0) { label[n] = current; stack.Push(n); }
                }
            }
            if (size > bestSize) { bestSize = size; best = current; }
        }
        for (int k = 0; k < mask.Length; k++) mask[k] = label[k] == best && best != 0;
    }

    private static readonly (int dx, int dy)[] Dirs =
        { (0, 1), (1, 1), (1, 0), (1, -1), (0, -1), (-1, -1), (-1, 0), (-1, 1) }; // за годинниковою (y вгору)

    private static int DirIndex(int dx, int dy)
    {
        for (int k = 0; k < 8; k++) if (Dirs[k].dx == dx && Dirs[k].dy == dy) return k;
        return 6;
    }

    /// <summary>Трасування зовнішньої межі (Moore-neighbor з критерієм зупинки Джейкоба).</summary>
    private static List<(int i, int j)> TraceContour(bool[] mask, int nx, int ny)
    {
        bool Solid(int i, int j) => i >= 0 && j >= 0 && i < nx && j < ny && mask[j * nx + i];
        int si = -1, sj = -1;
        for (int j = 0; j < ny && si < 0; j++)
            for (int i = 0; i < nx; i++)
                if (mask[j * nx + i]) { si = i; sj = j; break; }
        var contour = new List<(int, int)>();
        if (si < 0) return contour;

        contour.Add((si, sj));
        int ci = si, cj = sj, bDir = 6; // backtrack — захід
        (int, int) second = (-1, -1);
        int maxIter = 8 * nx * ny;
        for (int iter = 0; iter < maxIter; iter++)
        {
            int found = -1;
            for (int k = 1; k <= 8; k++)
            {
                int d = (bDir + k) % 8;
                if (Solid(ci + Dirs[d].dx, cj + Dirs[d].dy)) { found = d; break; }
            }
            if (found < 0) break; // ізольована клітинка
            int prev = (found + 7) % 8;
            int bpI = ci + Dirs[prev].dx, bpJ = cj + Dirs[prev].dy;
            int ni = ci + Dirs[found].dx, nj = cj + Dirs[found].dy;
            // зупинка: повернулися в стартову клітинку і наступний крок повторює перший
            if (iter == 0) second = (ni, nj);
            else if (ci == si && cj == sj && (ni, nj) == second) break;
            bDir = DirIndex(bpI - ni, bpJ - nj);
            ci = ni; cj = nj;
            if (ci == si && cj == sj) continue;
            contour.Add((ci, cj));
        }
        return contour;
    }

    private static List<Vec2> Smooth(List<Vec2> pts, int passes)
    {
        for (int p = 0; p < passes; p++)
        {
            var r = new List<Vec2>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[(i - 1 + pts.Count) % pts.Count];
                var c = pts[(i + 1) % pts.Count];
                r.Add(pts[i] * 0.5 + (a + c) * 0.25);
            }
            pts = r;
        }
        return pts;
    }

    public static List<Vec2> DouglasPeucker(List<Vec2> pts, double tol)
    {
        if (pts.Count < 4) return pts;
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int a, int b)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            double maxD = 0;
            int idx = -1;
            var ab = pts[b] - pts[a];
            double len = Math.Max(ab.Length, 1e-15);
            for (int i = a + 1; i < b; i++)
            {
                double d = Math.Abs(Vec2.Cross(ab, pts[i] - pts[a])) / len;
                if (d > maxD) { maxD = d; idx = i; }
            }
            if (idx >= 0 && maxD > tol)
            {
                keep[idx] = true;
                stack.Push((a, idx));
                stack.Push((idx, b));
            }
        }
        return pts.Where((_, i) => keep[i]).ToList();
    }
}
