using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Знімок 3D-поля в координатах решітки: центр вокселя (i,j,k) — точка (i+0.5, j+0.5, k+0.5).
/// U, V, W нормовано на швидкість потоку; Cp — коефіцієнт тиску.
/// </summary>
public sealed class FlowField3D
{
    public FlowField3D(int nx, int ny, int nz)
    {
        Nx = nx; Ny = ny; Nz = nz;
        int n = nx * ny * nz;
        U = new float[n]; V = new float[n]; W = new float[n]; Cp = new float[n];
        Solid = new bool[n];
    }

    public int Nx { get; }
    public int Ny { get; }
    public int Nz { get; }
    public float[] U { get; }
    public float[] V { get; }
    public float[] W { get; }
    public float[] Cp { get; }
    public bool[] Solid { get; }

    public int Index(int i, int j, int k) => (k * Ny + j) * Nx + i;
    public float Speed(int id) => MathF.Sqrt(U[id] * U[id] + V[id] * V[id] + W[id] * W[id]);

    /// <summary>Трилінійна інтерполяція швидкості; false — поза доменом або поруч з тілом.</summary>
    public bool TrySample(Vec3 p, out Vec3 vel)
    {
        vel = default;
        double fx = p.X - 0.5, fy = p.Y - 0.5, fz = p.Z - 0.5;
        if (fx < 0 || fy < 0 || fz < 0 || fx >= Nx - 1 || fy >= Ny - 1 || fz >= Nz - 1) return false;
        int i = (int)fx, j = (int)fy, k = (int)fz;
        double tx = fx - i, ty = fy - j, tz = fz - k;
        double u = 0, v = 0, w = 0;
        for (int c = 0; c < 8; c++)
        {
            int di = c & 1, dj = (c >> 1) & 1, dk = (c >> 2) & 1;
            int id = Index(i + di, j + dj, k + dk);
            if (Solid[id]) return false;
            double wt = (di == 1 ? tx : 1 - tx) * (dj == 1 ? ty : 1 - ty) * (dk == 1 ? tz : 1 - tz);
            u += wt * U[id]; v += wt * V[id]; w += wt * W[id];
        }
        vel = new Vec3(u, v, w);
        return true;
    }

    /// <summary>Значення в найближчому рідинному вокселі (для забарвлення поверхні), NaN — якщо немає.</summary>
    public float NearestFluid(float[] values, Vec3 p)
    {
        int i = (int)Math.Floor(p.X), j = (int)Math.Floor(p.Y), k = (int)Math.Floor(p.Z);
        if (i < 0 || j < 0 || k < 0 || i >= Nx || j >= Ny || k >= Nz) return float.NaN;
        int id = Index(i, j, k);
        return Solid[id] ? float.NaN : values[id];
    }
}

/// <summary>Лінії течії в 3D (RK2 по напрямку швидкості).</summary>
public static class Streamlines3D
{
    public sealed record Line(List<Vec3> Points, List<float> Speeds);

    public static List<Line> Trace(FlowField3D f, IEnumerable<Vec3> seeds, double step = 0.7, int? maxSteps = null)
    {
        int limit = maxSteps ?? (int)(3.0 * (f.Nx + f.Ny + f.Nz) / step);
        var seedList = seeds.ToList();
        var result = new Line?[seedList.Count];
        Parallel.For(0, seedList.Count, s =>
        {
            var p = seedList[s];
            var pts = new List<Vec3> { p };
            var spd = new List<float>();
            if (!f.TrySample(p, out var v0)) return;
            spd.Add((float)v0.Length);
            for (int n = 0; n < limit; n++)
            {
                if (!f.TrySample(p, out var v1)) break;
                double s1 = v1.Length;
                if (s1 < 1e-4) break;
                var mid = p + v1 * (0.5 * step / s1);
                if (!f.TrySample(mid, out var v2)) break;
                double s2 = v2.Length;
                if (s2 < 1e-4) break;
                p += v2 * (step / s2);
                pts.Add(p);
                spd.Add((float)s2);
            }
            if (pts.Count > 3) result[s] = new Line(pts, spd);
        });
        return result.Where(l => l != null).Select(l => l!).ToList();
    }
}
