using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

public enum LbmBoundary
{
    /// <summary>Верх/низ — умова ковзання (наближення безмежного потоку).</summary>
    FreeSlip,
    /// <summary>Тверді стінки аеротруби (прилипання).</summary>
    TunnelWalls,
    /// <summary>Рухома підлога зі швидкістю потоку (для автомобілів), верх — ковзання.</summary>
    MovingGround,
}

public sealed class LbmSettings
{
    public int Nx { get; init; } = 420;
    public int Ny { get; init; } = 180;
    /// <summary>Швидкість потоку в решіткових одиницях (Ma_lb = U·√3 &lt; 0.2).</summary>
    public double ULattice { get; init; } = 0.08;
    public double TargetReynolds { get; init; } = 1000;
    /// <summary>Мінімальний час релаксації (стійкість) — обмежує досяжне Re.</summary>
    public double MinTau { get; init; } = 0.51;
    public double Smagorinsky { get; init; } = 0.12;
    public LbmBoundary Boundary { get; init; } = LbmBoundary.FreeSlip;
    /// <summary>Кліренс над підлогою в частках хорди (для MovingGround).</summary>
    public double GroundClearance { get; init; } = 0.05;
    /// <summary>false — підлога як площина ковзання (типово); true — рухома стрічка з прилипанням (див. Lbm3DSettings).</summary>
    public bool MovingBelt { get; init; }
}

public readonly record struct LbmSample(long Iteration, double Cd, double Cl);

/// <summary>
/// Решітковий метод Больцмана D2Q9 (BGK + підсіткова модель Смагоринського) для 2D-аеротруби.
/// Тіло — у віконній системі координат (потік вздовж +X), довжини в частках хорди.
/// Сили — методом обміну імпульсом на межі (half-way bounce-back).
/// </summary>
public sealed class LbmSolver
{
    private static readonly int[] Cx = { 0, 1, 0, -1, 0, 1, -1, -1, 1 };
    private static readonly int[] Cy = { 0, 0, 1, 0, -1, 1, 1, -1, -1 };
    private static readonly int[] Opp = { 0, 3, 4, 1, 2, 7, 8, 5, 6 };
    private static readonly int[] MirrorY = { 0, 1, 4, 3, 2, 8, 7, 6, 5 };
    private static readonly float[] W = { 4f / 9, 1f / 9, 1f / 9, 1f / 9, 1f / 9, 1f / 36, 1f / 36, 1f / 36, 1f / 36 };

    private readonly object _sync = new();        // стан решітки (Step / Snapshot)
    private readonly object _historyLock = new(); // історія коефіцієнтів — коротко, без очікування кроку
    private FlowFieldGrid? _pendingSnapshot;
    private volatile bool _snapshotRequested;
    private float[][] _f, _g;
    private readonly bool[] _solid;
    private readonly int _nx, _ny;
    private readonly float _u, _tau0, _cs2Smag;
    private readonly float[] _feqInlet = new float[9];
    private readonly double[] _rowFx, _rowFy;
    private readonly LbmBoundary _boundary;
    private readonly List<LbmSample> _history = new();
    /// <summary>Внутрішня рідинна комірка без твердих сусідів — швидкий шлях (SIMD, без перевірок меж).</summary>
    private readonly bool[] _fast;
    private readonly float[] _sponge;
    private static readonly int VecWidth = Vector.IsHardwareAccelerated ? Vector<float>.Count : int.MaxValue;

    public LbmSettings Settings { get; }
    public double CellsPerChord { get; }
    public double X0 { get; }
    public double Y0 { get; }
    public double Dx => 1.0 / CellsPerChord;
    public double Tau => _tau0;
    public double ReynoldsEffective { get; }
    public long Iteration { get; private set; }
    public bool IsUnstable { get; private set; }
    public double ConvectiveTime => Iteration * _u / CellsPerChord;
    public LbmSample Last { get; private set; }

    public LbmSolver(Body2D windBody, LbmSettings settings)
    {
        Settings = settings;
        _nx = settings.Nx;
        _ny = settings.Ny;
        _u = (float)settings.ULattice;
        _boundary = settings.Boundary;

        var (bx0, by0, bx1, by1) = windBody.Bounds;
        double w = Math.Max(bx1 - bx0, 0.05), h = Math.Max(by1 - by0, 0.05);
        double blockage = settings.Boundary == LbmBoundary.MovingGround ? 0.28 : 0.15;
        CellsPerChord = Math.Max(10, Math.Min(Math.Min(0.28 * _nx / w, blockage * _ny / h), 200));
        double dx = 1.0 / CellsPerChord;
        double xOff = 0.22 * _nx;
        X0 = bx0 + (0.5 - xOff) * dx;
        if (settings.Boundary == LbmBoundary.MovingGround)
            Y0 = by0 - (1.0 + settings.GroundClearance * CellsPerChord) * dx + 0.5 * dx;
        else
            Y0 = 0.5 * (by0 + by1) - 0.5 * _ny * dx + 0.5 * dx;

        double nu = settings.ULattice * CellsPerChord / Math.Max(settings.TargetReynolds, 1);
        double tau = 3 * nu + 0.5;
        if (tau < settings.MinTau) tau = settings.MinTau;
        _tau0 = (float)tau;
        ReynoldsEffective = settings.ULattice * CellsPerChord / ((tau - 0.5) / 3);
        float c = (float)settings.Smagorinsky;
        _cs2Smag = 18f * MathF.Sqrt(2f) * c * c;

        int n = _nx * _ny;
        _solid = new bool[n];
        Parallel.For(0, _ny, j =>
        {
            for (int i = 0; i < _nx; i++)
                _solid[j * _nx + i] = windBody.Contains(new Vec2(X0 + i * dx, Y0 + j * dx));
        });

        _f = new float[9][];
        _g = new float[9][];
        for (int q = 0; q < 9; q++) { _f[q] = new float[n]; _g[q] = new float[n]; }
        for (int q = 0; q < 9; q++) _feqInlet[q] = Feq(q, 1f, _u, 0f);
        _rowFx = new double[_ny];
        _rowFy = new double[_ny];
        _sponge = new float[_nx];
        int spongeStart = (int)(0.85 * _nx);
        for (int i = spongeStart + 1; i < _nx; i++)
        {
            float r = (float)(i - spongeStart) / (_nx - spongeStart);
            _sponge[i] = 1.5f * r * r;
        }
        _fast = new bool[n];
        for (int j = 1; j < _ny - 1; j++)
        for (int i = 1; i < _nx - 1; i++) // i = 0 — вхід, i = nx − 1 — вихід
        {
            int id = j * _nx + i;
            bool ok = !_solid[id];
            for (int q = 1; q < 9 && ok; q++) ok = !_solid[id - Cx[q] - Cy[q] * _nx];
            _fast[id] = ok;
        }

        int wakeFrom = (int)xOff, wakeTo = (int)(xOff + 2.5 * w * CellsPerChord);
        for (int j = 0; j < _ny; j++)
        for (int i = 0; i < _nx; i++)
        {
            int id = j * _nx + i;
            if (_solid[id]) continue;
            // мала асиметрична збурена складова — щоб запустити зрив вихорів
            float uy = i > wakeFrom && i < wakeTo && j > _ny / 2 ? 0.03f * _u : 0f;
            for (int q = 0; q < 9; q++) _f[q][id] = Feq(q, 1f, _u, uy);
        }
    }

    public IReadOnlyList<LbmSample> History { get { lock (_historyLock) return _history.ToArray(); } }

    /// <summary>
    /// Число Струхаля St = f·D/U за коливаннями Cl в останній половині історії (D — висота тіла в частках хорди).
    /// NaN, якщо історія коротка (t·U/c &lt; 20) або коливань немає.
    /// </summary>
    public (double St, double Amplitude) Strouhal(double heightChords)
    {
        var h = History;
        if (ConvectiveTime < 20 || h.Count < 64) return (double.NaN, 0);
        var cl = h.Skip(h.Count / 2).Select(p => p.Cl).ToArray();
        var (f, amp) = SignalAnalysis.DominantFrequency(cl, 10); // вибірка кожні 10 ітерацій
        if (!double.IsFinite(f) || amp < 0.01) return (double.NaN, amp);
        return (f * heightChords * CellsPerChord / _u, amp);
    }

    /// <summary>Середні Cd, Cl за останню чверть історії.</summary>
    public (double Cd, double Cl) Averaged()
    {
        lock (_historyLock)
        {
            if (_history.Count == 0) return (double.NaN, double.NaN);
            int from = Math.Max(0, _history.Count - Math.Max(1, _history.Count / 4));
            double cd = 0, cl = 0;
            for (int k = from; k < _history.Count; k++) { cd += _history[k].Cd; cl += _history[k].Cl; }
            int cnt = _history.Count - from;
            return (cd / cnt, cl / cnt);
        }
    }

    public void Step(int count)
    {
        lock (_sync)
        {
            for (int s = 0; s < count && !IsUnstable; s++)
            {
                Parallel.For(0, _ny, StreamCollideRow);
                (_f, _g) = (_g, _f);
                Iteration++;
                double fx = 0, fy = 0;
                for (int j = 0; j < _ny; j++) { fx += _rowFx[j]; fy += _rowFy[j]; }
                double norm = 0.5 * _u * _u * CellsPerChord;
                var sample = new LbmSample(Iteration, fx / norm, fy / norm);
                lock (_historyLock)
                {
                    Last = sample;
                    if (Iteration % 10 == 0) _history.Add(sample);
                }
                if (!double.IsFinite(fx) || !double.IsFinite(fy)) IsUnstable = true;
            }
        }
    }

    private void StreamCollideRow(int j)
    {
        Span<float> fl = stackalloc float[9];
        Span<float> feq = stackalloc float[9];
        double fxAcc = 0, fyAcc = 0;
        int nx = _nx, ny = _ny;
        var fast = _fast;
        bool ok = true;
        for (int i = 0; i < nx; i++)
        {
            int id = j * nx + i;
            if (fast[id])
            {
                int end = i + 1;
                while (end < nx && fast[j * nx + end]) end++;
                if (end - i >= VecWidth)
                {
                    ok &= FastRun(id, i, end - i);
                    i = end - 1;
                    continue;
                }
            }
            if (_solid[id]) continue;
            if (i == 0)
            {
                for (int q = 0; q < 9; q++) _g[q][id] = _feqInlet[q];
                continue;
            }
            for (int q = 0; q < 9; q++)
            {
                int si = i - Cx[q], sj = j - Cy[q];
                float val;
                if (si >= nx) val = _f[q][id - 1]; // вихід: екстраполяція
                else if (sj < 0 || sj >= ny) val = WallValue(q, i, j, id, bottom: sj < 0);
                else
                {
                    int sid = sj * nx + si;
                    if (_solid[sid])
                    {
                        int o = Opp[q];
                        val = _f[o][id];
                        fxAcc += 2.0 * val * Cx[o];
                        fyAcc += 2.0 * val * Cy[o];
                    }
                    else val = _f[q][sid];
                }
                fl[q] = val;
            }

            float rho = 0, mx = 0, my = 0;
            for (int q = 0; q < 9; q++) { rho += fl[q]; mx += fl[q] * Cx[q]; my += fl[q] * Cy[q]; }
            if (rho <= 0 || !float.IsFinite(rho)) { IsUnstable = true; rho = 1; }
            float ux = mx / rho, uy = my / rho;
            if (i == nx - 1)
            {
                // вихід: фіксований тиск (ρ = 1) і екстрапольована швидкість — опорний рівень тиску
                ux = MathF.Max(ux, 0f);
                for (int q = 0; q < 9; q++) _g[q][id] = Feq(q, 1f, ux, uy);
                continue;
            }

            float pxx = 0, pyy = 0, pxy = 0;
            for (int q = 0; q < 9; q++)
            {
                feq[q] = Feq(q, rho, ux, uy);
                float ne = fl[q] - feq[q];
                pxx += Cx[q] * Cx[q] * ne;
                pyy += Cy[q] * Cy[q] * ne;
                pxy += Cx[q] * Cy[q] * ne;
            }
            float pi = MathF.Sqrt(pxx * pxx + pyy * pyy + 2 * pxy * pxy);
            float tau = 0.5f * (_tau0 + MathF.Sqrt(_tau0 * _tau0 + _cs2Smag * pi / rho)) + _sponge[i];
            float omega = 1f / tau;
            for (int q = 0; q < 9; q++) _g[q][id] = fl[q] - omega * (fl[q] - feq[q]);
        }
        if (!ok) IsUnstable = true;
        _rowFx[j] = fxAcc;
        _rowFy[j] = fyAcc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> Ld(float[] a, int i) => Vector.LoadUnsafe(ref MemoryMarshal.GetArrayDataReference(a), (nuint)i);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void St(float[] a, int i, Vector<float> v) => v.StoreUnsafe(ref MemoryMarshal.GetArrayDataReference(a), (nuint)i);

    /// <summary>
    /// Швидкий шлях D2Q9 для серії з <paramref name="len"/> ≥ ширини вектора внутрішніх комірок рядка (див. Lbm3DSolver):
    /// 9 напрямків розписано явно, останній блок перекривається з попереднім (обчислення чисте).
    /// </summary>
    private bool FastRun(int id0, int i0, int len)
    {
        int w = Vector<float>.Count, nx = _nx;
        float[] a0 = _f[0], a1 = _f[1], a2 = _f[2], a3 = _f[3], a4 = _f[4], a5 = _f[5], a6 = _f[6], a7 = _f[7], a8 = _f[8];
        float[] b0 = _g[0], b1 = _g[1], b2 = _g[2], b3 = _g[3], b4 = _g[4], b5 = _g[5], b6 = _g[6], b7 = _g[7], b8 = _g[8];
        float[] sp = _sponge;
        var one = Vector<float>.One;
        var half = new Vector<float>(0.5f);
        var third = new Vector<float>(1f / 3f);
        var w0 = new Vector<float>(4f / 9f);
        var w1 = new Vector<float>(1f / 9f);
        var w2 = new Vector<float>(1f / 36f);
        var c15 = new Vector<float>(1.5f);
        var c3 = new Vector<float>(3f);
        var c45 = new Vector<float>(4.5f);
        var two = new Vector<float>(2f);
        var tau0 = new Vector<float>(_tau0);
        var tau0sq = new Vector<float>(_tau0 * _tau0);
        var smag = new Vector<float>(_cs2Smag);
        bool ok = true;
        int s = 0;
        while (true)
        {
            int id = id0 + s;
            // напрямки: 0 (0,0), 1 (1,0), 2 (0,1), 3 (−1,0), 4 (0,−1), 5 (1,1), 6 (−1,1), 7 (−1,−1), 8 (1,−1)
            var f0 = Ld(a0, id);
            var f1 = Ld(a1, id - 1);
            var f2 = Ld(a2, id - nx);
            var f3 = Ld(a3, id + 1);
            var f4 = Ld(a4, id + nx);
            var f5 = Ld(a5, id - 1 - nx);
            var f6 = Ld(a6, id + 1 - nx);
            var f7 = Ld(a7, id + 1 + nx);
            var f8 = Ld(a8, id - 1 + nx);
            var rho = ((f0 + f1) + (f2 + f3)) + ((f4 + f5) + (f6 + f7)) + f8;
            if (!Vector.GreaterThanAll(rho, Vector<float>.Zero)) ok = false;
            var mx = (f1 - f3) + (f5 - f6) + (f8 - f7);
            var my = (f2 - f4) + (f5 + f6) - (f7 + f8);
            var inv = one / rho;
            var ux = mx * inv;
            var uy = my * inv;
            // Смагоринський: Π = Σc·c·f − ρ/3·δ − ρ·u·u
            var r3 = rho * third;
            var diag = (f5 + f6) + (f7 + f8);
            var pxx = (f1 + f3) + diag - r3 - mx * ux;
            var pyy = (f2 + f4) + diag - r3 - my * uy;
            var pxy = (f5 + f7) - (f6 + f8) - mx * uy;
            var pi = Vector.SquareRoot(pxx * pxx + pyy * pyy + two * pxy * pxy);
            var tau = half * (tau0 + Vector.SquareRoot(tau0sq + smag * pi * inv)) + Ld(sp, i0 + s);
            var om = one / tau;
            var omc = one - om;
            var bu = one - c15 * (ux * ux + uy * uy);
            St(b0, id, omc * f0 + om * (w0 * rho) * bu);
            var o1 = om * (w1 * rho);
            var o2 = om * (w2 * rho);
            Pair(b1, b3, id, f1, f3, ux, o1, bu, omc, c3, c45);
            Pair(b2, b4, id, f2, f4, uy, o1, bu, omc, c3, c45);
            Pair(b5, b7, id, f5, f7, ux + uy, o2, bu, omc, c3, c45);
            Pair(b6, b8, id, f6, f8, uy - ux, o2, bu, omc, c3, c45);
            if (s == len - w) break;
            s = Math.Min(s + w, len - w);
        }
        return ok;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Pair(float[] gp, float[] gm, int id, Vector<float> fp, Vector<float> fm, Vector<float> cu,
                             Vector<float> ow, Vector<float> bu, Vector<float> omc, Vector<float> c3, Vector<float> c45)
    {
        var sym = bu + c45 * cu * cu;
        var anti = c3 * cu;
        St(gp, id, omc * fp + ow * (sym + anti));
        St(gm, id, omc * fm + ow * (sym - anti));
    }

    private float WallValue(int q, int i, int j, int id, bool bottom)
    {
        switch (_boundary)
        {
            case LbmBoundary.TunnelWalls:
                return _f[Opp[q]][id];
            case LbmBoundary.MovingGround when bottom && Settings.MovingBelt:
                return _f[Opp[q]][id] + 6f * W[q] * Cx[q] * _u;
            default:
                int si = Math.Clamp(i - Cx[q], 0, _nx - 1);
                return _f[MirrorY[q]][j * _nx + si];
        }
    }

    private static float Feq(int q, float rho, float ux, float uy)
    {
        float cu = Cx[q] * ux + Cy[q] * uy;
        float u2 = ux * ux + uy * uy;
        return W[q] * rho * (1f + 3f * cu + 4.5f * cu * cu - 1.5f * u2);
    }

    /// <summary>
    /// Неблокуючий запит знімка для UI: обчислювальний потік виконає його після поточної серії кроків
    /// (<see cref="RunUntilCancelled"/>). Повертає готовий знімок або null, якщо його ще немає.
    /// </summary>
    public FlowFieldGrid? TakeSnapshot()
    {
        _snapshotRequested = true;
        return Interlocked.Exchange(ref _pendingSnapshot, null);
    }

    /// <summary>Цикл обчислень у фоновому потоці (серії по batch кроків) з обробкою запитів на знімок.</summary>
    public void RunUntilCancelled(CancellationToken ct, int batch = 10)
    {
        while (!ct.IsCancellationRequested && !IsUnstable)
        {
            Step(batch);
            if (_snapshotRequested)
            {
                _snapshotRequested = false;
                Interlocked.Exchange(ref _pendingSnapshot, Snapshot());
            }
        }
    }

    /// <summary>Знімок поля: швидкості нормовано на U, Cp = (p − p∞)/q∞.</summary>
    public FlowFieldGrid Snapshot()
    {
        lock (_sync)
        {
            var grid = new FlowFieldGrid(_nx, _ny, X0, Y0, Dx, Dx) { Source = "LBM D2Q9" };
            float q = 0.5f * _u * _u;
            Parallel.For(0, _ny, j =>
            {
                for (int i = 0; i < _nx; i++)
                {
                    int id = j * _nx + i;
                    if (_solid[id]) { grid.Solid[id] = true; continue; }
                    float rho = 0, mx = 0, my = 0;
                    for (int k = 0; k < 9; k++) { float v = _f[k][id]; rho += v; mx += v * Cx[k]; my += v * Cy[k]; }
                    grid.U[id] = mx / rho / _u;
                    grid.V[id] = my / rho / _u;
                    grid.Cp[id] = (rho - 1f) / 3f / q;
                }
            });
            return grid;
        }
    }
}
