using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Регулярна сітка поля потоку (центри клітинок у X0 + i·Dx, Y0 + j·Dy), довжини в частках хорди.
/// U, V нормовано на V∞; Cp — коефіцієнт тиску. Спільний формат для панельного методу і LBM.
/// </summary>
public sealed class FlowFieldGrid
{
    public FlowFieldGrid(int nx, int ny, double x0, double y0, double dx, double dy)
    {
        Nx = nx; Ny = ny; X0 = x0; Y0 = y0; Dx = dx; Dy = dy;
        U = new float[nx * ny];
        V = new float[nx * ny];
        Cp = new float[nx * ny];
        Solid = new bool[nx * ny];
    }

    public int Nx { get; }
    public int Ny { get; }
    public double X0 { get; }
    public double Y0 { get; }
    public double Dx { get; }
    public double Dy { get; }
    public double X1 => X0 + (Nx - 1) * Dx;
    public double Y1 => Y0 + (Ny - 1) * Dy;
    public float[] U { get; }
    public float[] V { get; }
    public float[] Cp { get; }
    public bool[] Solid { get; }
    public string Source { get; init; } = "";

    public float Speed(int id) => MathF.Sqrt(U[id] * U[id] + V[id] * V[id]);

    /// <summary>Завихореність ω = ∂v/∂x − ∂u/∂y (центральні різниці).</summary>
    public float[] ComputeVorticity()
    {
        var w = new float[Nx * Ny];
        for (int j = 1; j < Ny - 1; j++)
        for (int i = 1; i < Nx - 1; i++)
        {
            int id = j * Nx + i;
            if (Solid[id] || Solid[id + 1] || Solid[id - 1] || Solid[id + Nx] || Solid[id - Nx]) continue;
            float dvdx = (V[id + 1] - V[id - 1]) / (float)(2 * Dx);
            float dudy = (U[id + Nx] - U[id - Nx]) / (float)(2 * Dy);
            w[id] = dvdx - dudy;
        }
        return w;
    }

    /// <summary>Білінійна інтерполяція швидкості; false — поза сіткою або біля тіла.</summary>
    public bool TrySample(double x, double y, out double u, out double v)
    {
        u = v = 0;
        double fi = (x - X0) / Dx, fj = (y - Y0) / Dy;
        if (fi < 0 || fj < 0 || fi >= Nx - 1 || fj >= Ny - 1) return false;
        int i = (int)fi, j = (int)fj;
        double tx = fi - i, ty = fj - j;
        int a = j * Nx + i, b = a + 1, c = a + Nx, d = c + 1;
        if (Solid[a] || Solid[b] || Solid[c] || Solid[d]) return false;
        u = (U[a] * (1 - tx) + U[b] * tx) * (1 - ty) + (U[c] * (1 - tx) + U[d] * tx) * ty;
        v = (V[a] * (1 - tx) + V[b] * tx) * (1 - ty) + (V[c] * (1 - tx) + V[d] * tx) * ty;
        return true;
    }
}

public static class Streamlines
{
    /// <summary>Лінії течії від вхідної межі (інтегрування RK2 по напрямку швидкості).</summary>
    public static List<List<Vec2>> Trace(FlowFieldGrid g, int count = 36)
    {
        var lines = new List<List<Vec2>>(count);
        double h = 0.6 * Math.Min(g.Dx, g.Dy);
        int maxSteps = 4 * (g.Nx + g.Ny);
        for (int k = 0; k < count; k++)
        {
            double y = g.Y0 + (k + 0.5) / count * (g.Y1 - g.Y0);
            var p = new Vec2(g.X0 + g.Dx, y);
            var line = new List<Vec2> { p };
            for (int step = 0; step < maxSteps; step++)
            {
                if (!Dir(g, p, out var d1)) break;
                if (!Dir(g, p + d1 * (0.5 * h), out var d2)) break;
                p += d2 * h;
                line.Add(p);
            }
            if (line.Count > 2) lines.Add(line);
        }
        return lines;
    }

    private static bool Dir(FlowFieldGrid g, Vec2 p, out Vec2 d)
    {
        d = Vec2.Zero;
        if (!g.TrySample(p.X, p.Y, out double u, out double v)) return false;
        double s = Math.Sqrt(u * u + v * v);
        if (s < 1e-4) return false;
        d = new Vec2(u / s, v / s);
        return true;
    }
}
