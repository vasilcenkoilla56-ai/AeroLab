using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

public sealed class Lbm3DSettings
{
    /// <summary>
    /// Бюджет комірок решітки. Розміри Nx×Ny×Nz підбираються під пропорції тіла
    /// (простір перед тілом ≈ 0.8L, слід ≈ 2L, бічні запаси — від висоти/ширини).
    /// </summary>
    public int CellBudget { get; init; } = 520_000;
    public double ULattice { get; init; } = 0.1;
    /// <summary>Фізичне число Рейнольдса (за довжиною тіла вздовж потоку).</summary>
    public double TargetReynolds { get; init; } = 1000;
    public double MinTau { get; init; } = 0.51;
    public double Smagorinsky { get; init; } = 0.14;
    public LbmBoundary Boundary { get; init; } = LbmBoundary.FreeSlip;
    /// <summary>Кут атаки (поворот тіла навколо осі Z, «+» — ніс угору).</summary>
    public double AlphaDeg { get; init; }
    /// <summary>Кліренс над рухомою підлогою, у метрах моделі.</summary>
    public double GroundClearance { get; init; }
    /// <summary>Довжина труби в довжинах тіла.</summary>
    public double DomainLengthFactor { get; init; } = 1 / 0.23;
    /// <summary>Додаток до часу релаксації в губці біля виходу (0 — без губки).</summary>
    public double SpongeStrength { get; init; } = 1.5;
    /// <summary>
    /// false (типово) — підлога як площина ковзання: без пограничного шару, як рухома стрічка у трубі.
    /// true — рухома стрічка з прилипанням. При досяжних у LBM Re ~ 10²–10³ вона дає штучне в'язке тертя
    /// у зазорі під днищем завтовшки 1–3 клітинки й завищує CD у рази.
    /// </summary>
    public bool MovingBelt { get; init; }
    /// <summary>
    /// Ротор у трубі (лінії сил лопатей). Тоді сітка тіла — гондола в координатах ротора, труба будується навколо диска,
    /// а ULattice слід брати з <see cref="RotorTunnelSpec.ChooseULattice"/>.
    /// </summary>
    public RotorTunnelSpec? Rotor { get; init; }
    /// <summary>Колеса (у координатах моделі, м) — для обертання разом з рухомою підлогою.</summary>
    public IReadOnlyList<WheelSpec>? Wheels { get; init; }
    /// <summary>Колеса обертаються: поверхня шини рухається, нижня точка — зі швидкістю підлоги.</summary>
    public bool RotateWheels { get; init; }
    /// <summary>
    /// Пристінна функція (закон стінки для фізичного Re): поверхня тіла «ковзає» так, щоб тертя дорівнювало тертю
    /// турбулентного примежового шару при TargetReynolds, а не в'язкому тертю грубої решітки з її малим Re.
    /// </summary>
    public bool WallModel { get; init; }
}

/// <summary>Розміщення моделі в решітці: поворот на кут атаки навколо центру габаритів C0, масштаб і зсув.</summary>
public readonly record struct GridTransform(Vec3 C0, double RotA, double Scale, Vec3 Offset)
{
    public Vec3 ToGrid(Vec3 model) => (model - C0).RotateXYZ(0, 0, RotA) * Scale + Offset;
    public Vec3 ToModel(Vec3 grid) => ((grid - Offset) * (1 / Scale)).RotateXYZ(0, 0, -RotA) + C0;
}

/// <summary>Колесо: центр осі (м, координати моделі), радіус і половина ширини; вісь — уздовж Z.</summary>
public readonly record struct WheelSpec(Vec3 Center, double Radius, double HalfWidth);

/// <summary>
/// Сили на тіло за крок: коефіцієнти за міделем і момент Cm = Σ(x·Fy − y·Fx) навколо початку координат решітки
/// (у клітинках, з тією самою нормою, що й коефіцієнти) — з нього рахується розподіл підйомної сили по осях.
/// </summary>
public readonly record struct Lbm3DSample(long Iteration, double Cd, double Cl, double Cs, double Cm = 0);

/// <summary>
/// 3D-аеротруба на процесорі: D3Q19 (BGK + Смагоринський), «pull»-схема по рядках (Parallel.For).
/// Межі тіла — half-way bounce-back, сили — обмін імпульсом, коефіцієнти — за площею міделя.
/// Внутрішні комірки без твердих сусідів (переважна більшість) рахуються швидким шляхом: 19 напрямків
/// розписано явно, по <see cref="Vector{T}"/>.Count комірок за раз (SIMD), без перевірок меж.
/// </summary>
public sealed class Lbm3DSolver : Lbm3DBase
{
    private float[][] _f, _g;
    private readonly float[] _feqIn = new float[Q];
    private readonly double[] _rowFx, _rowFy, _rowFz, _rowMz;
    /// <summary>Рідинна комірка всередині домену без твердих сусідів і без сили лопатей — для швидкого шляху.</summary>
    private readonly bool[] _fast;
    /// <summary>Добавка до τ у губці біля виходу (за i).</summary>
    private readonly float[] _sponge;
    private static readonly int VecWidth = Vector.IsHardwareAccelerated ? Vector<float>.Count : int.MaxValue;

    public Lbm3DSolver(Mesh3D mesh, Lbm3DSettings s) : base(mesh, s)
    {
        int n = Nx * Ny * Nz;
        _f = new float[Q][];
        _g = new float[Q][];
        for (int q = 0; q < Q; q++) { _f[q] = new float[n]; _g[q] = new float[n]; }
        for (int q = 0; q < Q; q++) _feqIn[q] = Feq(q, 1f, U, 0, 0);
        _rowFx = new double[Ny * Nz];
        _rowFy = new double[Ny * Nz];
        _rowFz = new double[Ny * Nz];
        _rowMz = new double[Ny * Nz];
        _sponge = new float[Nx];
        int spongeStart = (int)(0.85 * Nx);
        for (int i = spongeStart + 1; i < Nx; i++)
        {
            float r = (float)(i - spongeStart) / (Nx - spongeStart);
            _sponge[i] = SpongeStrength * r * r;
        }
        _fast = BuildFastMask();

        Parallel.For(0, Nz, k =>
        {
            for (int j = 0; j < Ny; j++)
            for (int i = 0; i < Nx; i++)
            {
                int id = Id(i, j, k);
                if (SolidMask[id]) continue;
                // мале асиметричне збурення в сліді — для швидшого розвитку нестаціонарності
                float uz = i > WakeFrom && i < WakeTo && j > Ny / 2 ? 0.02f * U : 0f;
                for (int q = 0; q < Q; q++) _f[q][id] = Feq(q, 1f, U, 0, uz);
            }
        });
    }

    protected override int Advance(int count, long start, List<(long It, double Fx, double Fy, double Fz, double Mz)> forces)
    {
        int done = 0;
        var act = Actuator;
        for (int s = 0; s < count && !IsUnstable; s++)
        {
            if (act != null)
            {
                // лінії сил: швидкість у точках лопатей → сили → гауссове розмазування (сила з попереднього кроку
                // ще в підобласті — нею виправляється швидкість за схемою Гуо)
                act.ComputeOnCpu(start + done, SampleVelocity);
                act.FllcOnCpu();
                act.SpreadOnCpu();
            }
            Parallel.For(0, Ny * Nz, Row);
            (_f, _g) = (_g, _f);
            done++;
            if (act != null && (start + done) % 10 == 0) act.Record(start + done, act.PointForce);
            double fx = 0, fy = 0, fz = 0, mz = 0;
            for (int r = 0; r < _rowFx.Length; r++) { fx += _rowFx[r]; fy += _rowFy[r]; fz += _rowFz[r]; mz += _rowMz[r]; }
            forces.Add((start + done, fx, fy, fz, mz));
        }
        return done;
    }

    private void Row(int row)
    {
        int ny = Ny, nz = Nz, nx = Nx;
        int j = row % ny, k = row / ny;
        int baseId = row * nx;
        Span<float> fl = stackalloc float[Q];
        Span<float> feq = stackalloc float[Q];
        double fxA = 0, fyA = 0, fzA = 0, mzA = 0;
        var solid = SolidMask;
        var tags = WheelTag;
        var wcell = WheelCell;
        var wvel = WheelWallVel;
        var fast = _fast;
        bool ok = true;
        // об'єм, де діє сила лопатей (схема Гуо)
        var act = Actuator;
        float[]? box = null;
        int boxRow = 0, boxX0 = 0, boxNx = 0;
        if (act != null && j >= act.BoxY0 && j < act.BoxY0 + act.BoxNy && k >= act.BoxZ0 && k < act.BoxZ0 + act.BoxNz)
        {
            box = act.BoxForce;
            boxRow = ((k - act.BoxZ0) * act.BoxNy + (j - act.BoxY0)) * act.BoxNx;
            boxX0 = act.BoxX0;
            boxNx = act.BoxNx;
        }
        for (int i = 0; i < nx; i++)
        {
            int id = baseId + i;
            if (fast[id])
            {
                int end = i + 1;
                while (end < nx && fast[baseId + end]) end++;
                if (end - i >= VecWidth)
                {
                    ok &= FastRun(id, i, end - i);
                    i = end - 1;
                    continue;
                }
            }
            if (solid[id]) continue;
            if (i == 0)
            {
                for (int q = 0; q < Q; q++) _g[q][id] = _feqIn[q];
                continue;
            }
            // пристінна функція: стінка тіла «ковзає» вздовж дотичної швидкості (половина зазору — за законом стінки)
            float swx = 0, swy = 0, swz = 0;
            if (UseWallModel) WallSlip(i, j, k, id, out swx, out swy, out swz);
            // швидкість шини колеса, що обертається (дотична до стінки, заздалегідь для кожної комірки)
            float wvx = 0, wvy = 0, wvz = 0;
            if (wcell != null && wcell[id] != 0)
            {
                int m3 = 3 * (wcell[id] - 1);
                wvx = wvel[m3]; wvy = wvel[m3 + 1]; wvz = wvel[m3 + 2];
            }
            for (int q = 0; q < Q; q++)
            {
                int sx = i - Cx[q], sy = j - Cy[q], sz = k - Cz[q];
                float val;
                if (sx >= nx) val = _f[q][id - 1];
                else if (sy < 0 || sy >= ny) val = WallY(q, i, j, k, id, sy < 0);
                else if (sz < 0 || sz >= nz) val = WallZ(q, i, j, k, id);
                else
                {
                    int sid = (sz * ny + sy) * nx + sx;
                    if (solid[sid])
                    {
                        // відбиття від стінки, що рухається зі швидкістю u_w: f_q = f̃_opp + 6·w_q·ρ·(c_q·u_w)
                        int o = Opp[q];
                        float fo = _f[o][id];
                        val = fo;
                        if (tags != null && tags[sid] != 0) val += 6f * Wt[q] * (Cx[q] * wvx + Cy[q] * wvy + Cz[q] * wvz);
                        else if (UseWallModel) val += 6f * Wt[q] * (Cx[q] * swx + Cy[q] * swy + Cz[q] * swz);
                        // обмін імпульсом: c_opp·(f̃_opp + f_q) — сила на тіло й момент навколо осі Z
                        double m = fo + val, dfx = m * Cx[o], dfy = m * Cy[o];
                        fxA += dfx;
                        fyA += dfy;
                        fzA += m * Cz[o];
                        mzA += (i + 0.5) * dfy - (j + 0.5) * dfx;
                    }
                    else val = _f[q][sid];
                }
                fl[q] = val;
            }

            float rho = 0, mx = 0, my = 0, mz = 0;
            for (int q = 0; q < Q; q++) { float v = fl[q]; rho += v; mx += v * Cx[q]; my += v * Cy[q]; mz += v * Cz[q]; }
            if (!(rho > 0) || !float.IsFinite(rho)) { MarkUnstable(); rho = 1; }
            float bfx = 0, bfy = 0, bfz = 0;
            bool forced = false;
            if (box != null && i >= boxX0 && i < boxX0 + boxNx)
            {
                int b3 = 3 * (boxRow + i - boxX0);
                bfx = box[b3]; bfy = box[b3 + 1]; bfz = box[b3 + 2];
                forced = true;
            }
            float ux = (mx + 0.5f * bfx) / rho, uy = (my + 0.5f * bfy) / rho, uz = (mz + 0.5f * bfz) / rho;
            if (i == nx - 1)
            {
                ux = MathF.Max(ux, 0);
                for (int q = 0; q < Q; q++) _g[q][id] = Feq(q, 1f, ux, uy, uz);
                continue;
            }
            if (!forced)
            {
                CollideScalar(fl, id, rho, mx, my, mz, ux, uy, uz, _sponge[i]);
                continue;
            }

            float pxx = 0, pyy = 0, pzz = 0, pxy = 0, pxz = 0, pyz = 0;
            for (int q = 0; q < Q; q++)
            {
                feq[q] = Feq(q, rho, ux, uy, uz);
                float ne = fl[q] - feq[q];
                pxx += Cx[q] * Cx[q] * ne; pyy += Cy[q] * Cy[q] * ne; pzz += Cz[q] * Cz[q] * ne;
                pxy += Cx[q] * Cy[q] * ne; pxz += Cx[q] * Cz[q] * ne; pyz += Cy[q] * Cz[q] * ne;
            }
            float pi = MathF.Sqrt(pxx * pxx + pyy * pyy + pzz * pzz + 2 * (pxy * pxy + pxz * pxz + pyz * pyz));
            float tau = 0.5f * (Tau0 + MathF.Sqrt(Tau0 * Tau0 + SmagConst * pi / rho)) + _sponge[i];
            float omega = 1f / tau;
            // джерело Гуо: (1 − ω/2)·w·[3(c − u)·F + 9(c·u)(c·F)]
            float sf = 1f - 0.5f * omega, uf = ux * bfx + uy * bfy + uz * bfz;
            for (int q = 0; q < Q; q++)
            {
                float cf = Cx[q] * bfx + Cy[q] * bfy + Cz[q] * bfz;
                float cu = Cx[q] * ux + Cy[q] * uy + Cz[q] * uz;
                _g[q][id] = fl[q] - omega * (fl[q] - feq[q]) + sf * Wt[q] * (3f * (cf - uf) + 9f * cu * cf);
            }
        }
        if (!ok) MarkUnstable();
        _rowFx[row] = fxA;
        _rowFy[row] = fyA;
        _rowFz[row] = fzA;
        _rowMz[row] = mzA;
    }

    /// <summary>
    /// Швидкість ковзання стінки для рідинної комірки біля тіла: нормаль — з напрямків на тверді сусідні комірки,
    /// дотична швидкість — з власних функцій розподілу (після зіткнення моменти ті самі), частка — за законом стінки.
    /// </summary>
    private void WallSlip(int i, int j, int k, int id, out float sx, out float sy, out float sz)
    {
        sx = sy = sz = 0;
        // біля підлоги (щілина між тілом і дорогою) закон стінки не застосовуємо
        if (j < WallModelMinJ) return;
        float nx = 0, ny = 0, nz = 0, sumW = 0;
        var tags = WheelTag;
        for (int q = 1; q < Q; q++)
        {
            int a = i - Cx[q], b = j - Cy[q], c = k - Cz[q];
            if (a < 0 || b < 0 || c < 0 || a >= Nx || b >= Ny || c >= Nz) continue;
            int sid = Id(a, b, c);
            if (!SolidMask[sid] || (tags != null && tags[sid] != 0)) continue;
            nx += Wt[q] * Cx[q]; ny += Wt[q] * Cy[q]; nz += Wt[q] * Cz[q];
            sumW += Wt[q];
        }
        float nn = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        // у щілинах і ввігнутих кутах (тверді сусіди з різних боків) нормаль невизначена — без ковзання
        if (nn < 1e-6f || nn < WallPlanarity * sumW) return;
        nx /= nn; ny /= nn; nz /= nn;
        float rho = 0, mx = 0, my = 0, mz = 0;
        for (int q = 0; q < Q; q++) { float v = _f[q][id]; rho += v; mx += v * Cx[q]; my += v * Cy[q]; mz += v * Cz[q]; }
        if (!(rho > 0)) return;
        float ux = mx / rho, uy = my / rho, uz = mz / rho;
        float un = ux * nx + uy * ny + uz * nz;
        float tx = ux - un * nx, ty = uy - un * ny, tz = uz - un * nz;
        float ut = MathF.Sqrt(tx * tx + ty * ty + tz * tz);
        float frac = WallSlipFraction(ut, NuPhys, NuLattice);
        // швидкість ковзання не більша за WallSlipMaxU·U (захист від розгону в зонах прискорення)
        float us = frac * ut, cap = WallSlipMaxU * U;
        if (us > cap) frac *= cap / us;
        sx = frac * tx; sy = frac * ty; sz = frac * tz;
    }

    private bool[] BuildFastMask()
    {
        int nx = Nx, ny = Ny, nz = Nz, plane = nx * ny;
        var fast = new bool[nx * ny * nz];
        var off = new int[Q];
        for (int q = 0; q < Q; q++) off[q] = Cx[q] + Cy[q] * nx + Cz[q] * plane;
        var act = Actuator;
        var solid = SolidMask;
        Parallel.For(1, Math.Max(1, nz - 1), k =>
        {
            for (int j = 1; j < ny - 1; j++)
            for (int i = 1; i < nx - 1; i++) // i = 0 — вхід, i = nx − 1 — вихід
            {
                int id = (k * ny + j) * nx + i;
                if (solid[id]) continue;
                if (act != null && i >= act.BoxX0 && i < act.BoxX0 + act.BoxNx && j >= act.BoxY0 && j < act.BoxY0 + act.BoxNy &&
                    k >= act.BoxZ0 && k < act.BoxZ0 + act.BoxNz) continue;
                bool ok = true;
                for (int q = 1; q < Q && ok; q++) ok = !solid[id - off[q]];
                fast[id] = ok;
            }
        });
        return fast;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> Ld(float[] a, int i) => Vector.LoadUnsafe(ref MemoryMarshal.GetArrayDataReference(a), (nuint)i);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void St(float[] a, int i, Vector<float> v) => v.StoreUnsafe(ref MemoryMarshal.GetArrayDataReference(a), (nuint)i);

    /// <summary>Зіткнення пари протилежних напрямків: feq± = wρ(1 − 1.5u² + 4.5(c·u)²) ± 3wρ(c·u).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Pair(float[] gp, float[] gm, int id, Vector<float> fp, Vector<float> fm, Vector<float> cu,
                             Vector<float> ow, Vector<float> bu, Vector<float> omc, Vector<float> c3, Vector<float> c45)
    {
        var sym = bu + c45 * cu * cu;
        var anti = c3 * cu;
        St(gp, id, omc * fp + ow * (sym + anti));
        St(gm, id, omc * fm + ow * (sym - anti));
    }

    /// <summary>
    /// Зіткнення однієї комірки без зовнішньої сили (ті самі розгорнуті формули, що й у <see cref="FastRun"/>):
    /// для комірок біля стінок і тіла, де потоки вже зібрано з урахуванням меж у <paramref name="f"/>.
    /// </summary>
    private void CollideScalar(Span<float> f, int id, float rho, float mx, float my, float mz, float ux, float uy, float uz, float sp)
    {
        var g = _g;
        float f0 = f[0], f1 = f[1], f2 = f[2], f3 = f[3], f4 = f[4], f5 = f[5], f6 = f[6], f7 = f[7], f8 = f[8], f9 = f[9],
              f10 = f[10], f11 = f[11], f12 = f[12], f13 = f[13], f14 = f[14], f15 = f[15], f16 = f[16], f17 = f[17], f18 = f[18];
        float r3 = rho * (1f / 3f);
        float pxx = (f1 + f2) + (f7 + f8) + (f9 + f10) + (f11 + f12) + (f13 + f14) - r3 - mx * ux;
        float pyy = (f3 + f4) + (f7 + f8) + (f9 + f10) + (f15 + f16) + (f17 + f18) - r3 - my * uy;
        float pzz = (f5 + f6) + (f11 + f12) + (f13 + f14) + (f15 + f16) + (f17 + f18) - r3 - mz * uz;
        float pxy = (f7 + f8) - (f9 + f10) - mx * uy;
        float pxz = (f11 + f12) - (f13 + f14) - mx * uz;
        float pyz = (f15 + f16) - (f17 + f18) - my * uz;
        float pi = MathF.Sqrt(pxx * pxx + pyy * pyy + pzz * pzz + 2f * (pxy * pxy + pxz * pxz + pyz * pyz));
        float tau = 0.5f * (Tau0 + MathF.Sqrt(Tau0 * Tau0 + SmagConst * pi / rho)) + sp;
        float om = 1f / tau, omc = 1f - om;
        float bu = 1f - 1.5f * (ux * ux + uy * uy + uz * uz);
        g[0][id] = omc * f0 + om * r3 * bu;
        float o1 = om * rho * (1f / 18f), o2 = om * rho * (1f / 36f);
        PairS(g[1], g[2], id, f1, f2, ux, o1, bu, omc);
        PairS(g[3], g[4], id, f3, f4, uy, o1, bu, omc);
        PairS(g[5], g[6], id, f5, f6, uz, o1, bu, omc);
        PairS(g[7], g[8], id, f7, f8, ux + uy, o2, bu, omc);
        PairS(g[9], g[10], id, f9, f10, ux - uy, o2, bu, omc);
        PairS(g[11], g[12], id, f11, f12, ux + uz, o2, bu, omc);
        PairS(g[13], g[14], id, f13, f14, ux - uz, o2, bu, omc);
        PairS(g[15], g[16], id, f15, f16, uy + uz, o2, bu, omc);
        PairS(g[17], g[18], id, f17, f18, uy - uz, o2, bu, omc);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PairS(float[] gp, float[] gm, int id, float fp, float fm, float cu, float ow, float bu, float omc)
    {
        float sym = bu + 4.5f * cu * cu, anti = 3f * cu;
        gp[id] = omc * fp + ow * (sym + anti);
        gm[id] = omc * fm + ow * (sym - anti);
    }

    /// <summary>
    /// Швидкий шлях для серії з <paramref name="len"/> ≥ ширини вектора внутрішніх комірок рядка, що починається з комірки
    /// <paramref name="id0"/> (x = <paramref name="i0"/>). Останній блок перекривається з попереднім — обчислення чисте
    /// (читає f, пише g), тож повторний запис дає те саме. Повертає false, якщо десь ρ ≤ 0 або NaN.
    /// </summary>
    private bool FastRun(int id0, int i0, int len)
    {
        int w = Vector<float>.Count, nx = Nx, pl = Nx * Ny;
        var f = _f;
        var g = _g;
        float[] a0 = f[0], a1 = f[1], a2 = f[2], a3 = f[3], a4 = f[4], a5 = f[5], a6 = f[6], a7 = f[7], a8 = f[8], a9 = f[9],
                a10 = f[10], a11 = f[11], a12 = f[12], a13 = f[13], a14 = f[14], a15 = f[15], a16 = f[16], a17 = f[17], a18 = f[18];
        float[] b0 = g[0], b1 = g[1], b2 = g[2], b3 = g[3], b4 = g[4], b5 = g[5], b6 = g[6], b7 = g[7], b8 = g[8], b9 = g[9],
                b10 = g[10], b11 = g[11], b12 = g[12], b13 = g[13], b14 = g[14], b15 = g[15], b16 = g[16], b17 = g[17], b18 = g[18];
        float[] sp = _sponge;
        var one = Vector<float>.One;
        var half = new Vector<float>(0.5f);
        var third = new Vector<float>(1f / 3f);
        var w1 = new Vector<float>(1f / 18f);
        var w2 = new Vector<float>(1f / 36f);
        var c15 = new Vector<float>(1.5f);
        var c3 = new Vector<float>(3f);
        var c45 = new Vector<float>(4.5f);
        var two = new Vector<float>(2f);
        var tau0 = new Vector<float>(Tau0);
        var tau0sq = new Vector<float>(Tau0 * Tau0);
        var smag = new Vector<float>(SmagConst);
        bool ok = true;
        int s = 0;
        while (true)
        {
            int id = id0 + s;
            // pull: f_q(x) = f_q(x − c_q)
            var f0 = Ld(a0, id);
            var f1 = Ld(a1, id - 1);
            var f2 = Ld(a2, id + 1);
            var f3 = Ld(a3, id - nx);
            var f4 = Ld(a4, id + nx);
            var f5 = Ld(a5, id - pl);
            var f6 = Ld(a6, id + pl);
            var f7 = Ld(a7, id - 1 - nx);
            var f8 = Ld(a8, id + 1 + nx);
            var f9 = Ld(a9, id - 1 + nx);
            var f10 = Ld(a10, id + 1 - nx);
            var f11 = Ld(a11, id - 1 - pl);
            var f12 = Ld(a12, id + 1 + pl);
            var f13 = Ld(a13, id - 1 + pl);
            var f14 = Ld(a14, id + 1 - pl);
            var f15 = Ld(a15, id - nx - pl);
            var f16 = Ld(a16, id + nx + pl);
            var f17 = Ld(a17, id - nx + pl);
            var f18 = Ld(a18, id + nx - pl);

            var rho = ((f0 + f1) + (f2 + f3)) + ((f4 + f5) + (f6 + f7)) + ((f8 + f9) + (f10 + f11)) +
                      ((f12 + f13) + (f14 + f15)) + ((f16 + f17) + f18);
            if (!Vector.GreaterThanAll(rho, Vector<float>.Zero)) ok = false;
            var mx = (f1 - f2) + (f7 - f8) + (f9 - f10) + (f11 - f12) + (f13 - f14);
            var my = (f3 - f4) + (f7 - f8) - (f9 - f10) + (f15 - f16) + (f17 - f18);
            var mz = (f5 - f6) + (f11 - f12) - (f13 - f14) + (f15 - f16) - (f17 - f18);
            var inv = one / rho;
            var ux = mx * inv;
            var uy = my * inv;
            var uz = mz * inv;

            // Смагоринський: нерівноважні напруження Π = Σc·c·f − ρ/3·δ − ρ·u·u (другий момент feq D3Q19 точний)
            var r3 = rho * third;
            var pxx = (f1 + f2) + (f7 + f8) + (f9 + f10) + (f11 + f12) + (f13 + f14) - r3 - mx * ux;
            var pyy = (f3 + f4) + (f7 + f8) + (f9 + f10) + (f15 + f16) + (f17 + f18) - r3 - my * uy;
            var pzz = (f5 + f6) + (f11 + f12) + (f13 + f14) + (f15 + f16) + (f17 + f18) - r3 - mz * uz;
            var pxy = (f7 + f8) - (f9 + f10) - mx * uy;
            var pxz = (f11 + f12) - (f13 + f14) - mx * uz;
            var pyz = (f15 + f16) - (f17 + f18) - my * uz;
            var pi = Vector.SquareRoot(pxx * pxx + pyy * pyy + pzz * pzz + two * (pxy * pxy + pxz * pxz + pyz * pyz));
            var tau = half * (tau0 + Vector.SquareRoot(tau0sq + smag * pi * inv)) + Ld(sp, i0 + s);
            var om = one / tau;
            var omc = one - om;

            var bu = one - c15 * (ux * ux + uy * uy + uz * uz);
            St(b0, id, omc * f0 + om * (rho * third) * bu);
            var o1 = om * (w1 * rho);
            var o2 = om * (w2 * rho);
            Pair(b1, b2, id, f1, f2, ux, o1, bu, omc, c3, c45);
            Pair(b3, b4, id, f3, f4, uy, o1, bu, omc, c3, c45);
            Pair(b5, b6, id, f5, f6, uz, o1, bu, omc, c3, c45);
            Pair(b7, b8, id, f7, f8, ux + uy, o2, bu, omc, c3, c45);
            Pair(b9, b10, id, f9, f10, ux - uy, o2, bu, omc, c3, c45);
            Pair(b11, b12, id, f11, f12, ux + uz, o2, bu, omc, c3, c45);
            Pair(b13, b14, id, f13, f14, ux - uz, o2, bu, omc, c3, c45);
            Pair(b15, b16, id, f15, f16, uy + uz, o2, bu, omc, c3, c45);
            Pair(b17, b18, id, f17, f18, uy - uz, o2, bu, omc, c3, c45);

            if (s == len - w) break;
            s = Math.Min(s + w, len - w);
        }
        return ok;
    }

    /// <summary>
    /// Швидкість у довільній точці решітки (трилінійно за центрами комірок, тверді комірки пропускаються).
    /// У масиві — функції розподілу після зіткнення, тож за Гуо u = (Σf·c − F/2)/ρ.
    /// </summary>
    private (float, float, float) SampleVelocity(float x, float y, float z)
    {
        float gx = x - 0.5f, gy = y - 0.5f, gz = z - 0.5f;
        int i0 = Math.Clamp((int)MathF.Floor(gx), 0, Nx - 2);
        int j0 = Math.Clamp((int)MathF.Floor(gy), 0, Ny - 2);
        int k0 = Math.Clamp((int)MathF.Floor(gz), 0, Nz - 2);
        float tx = gx - i0, ty = gy - j0, tz = gz - k0;
        var act = Actuator!;
        var box = act.BoxForce;
        float su = 0, sv = 0, sw = 0, ws = 0;
        for (int c = 0; c < 8; c++)
        {
            int di = c & 1, dj = (c >> 1) & 1, dk = (c >> 2) & 1;
            int i = i0 + di, j = j0 + dj, k = k0 + dk;
            int id = Id(i, j, k);
            if (SolidMask[id]) continue;
            float wt = (di == 1 ? tx : 1 - tx) * (dj == 1 ? ty : 1 - ty) * (dk == 1 ? tz : 1 - tz);
            float rho = 0, mx = 0, my = 0, mz = 0;
            for (int q = 0; q < Q; q++) { float v = _f[q][id]; rho += v; mx += v * Cx[q]; my += v * Cy[q]; mz += v * Cz[q]; }
            int b = act.BoxIndex(i, j, k);
            if (b >= 0) { mx -= 0.5f * box[3 * b]; my -= 0.5f * box[3 * b + 1]; mz -= 0.5f * box[3 * b + 2]; }
            su += wt * mx / rho;
            sv += wt * my / rho;
            sw += wt * mz / rho;
            ws += wt;
        }
        return ws > 1e-6f ? (su / ws, sv / ws, sw / ws) : (0f, 0f, 0f);
    }

    private float WallY(int q, int i, int j, int k, int id, bool bottom)
    {
        if (BoundaryMode == LbmBoundary.TunnelWalls) return _f[Opp[q]][id];
        if (BoundaryMode == LbmBoundary.MovingGround && bottom && Belt) return _f[Opp[q]][id] + 6f * Wt[q] * Cx[q] * U;
        int si = Math.Clamp(i - Cx[q], 0, Nx - 1), sk = Math.Clamp(k - Cz[q], 0, Nz - 1);
        return _f[MirY[q]][Id(si, j, sk)];
    }

    private float WallZ(int q, int i, int j, int k, int id)
    {
        if (BoundaryMode == LbmBoundary.TunnelWalls) return _f[Opp[q]][id];
        int si = Math.Clamp(i - Cx[q], 0, Nx - 1), sj = Math.Clamp(j - Cy[q], 0, Ny - 1);
        return _f[MirZ[q]][Id(si, sj, k)];
    }

    protected override FlowField3D SnapshotCore()
    {
        var field = new FlowField3D(Nx, Ny, Nz);
        float qn = 0.5f * U * U;
        Parallel.For(0, Nz, k =>
        {
            for (int j = 0; j < Ny; j++)
            for (int i = 0; i < Nx; i++)
            {
                int id = Id(i, j, k);
                if (SolidMask[id]) { field.Solid[id] = true; continue; }
                float rho = 0, mx = 0, my = 0, mz = 0;
                for (int q = 0; q < Q; q++)
                {
                    float v = _f[q][id];
                    rho += v; mx += v * Cx[q]; my += v * Cy[q]; mz += v * Cz[q];
                }
                field.U[id] = mx / rho / U;
                field.V[id] = my / rho / U;
                field.W[id] = mz / rho / U;
                field.Cp[id] = (rho - 1f) / 3f / qn;
            }
        });
        return field;
    }
}
