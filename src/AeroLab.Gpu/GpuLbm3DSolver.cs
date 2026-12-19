using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;
using ComputeSharp;

namespace AeroLab.Gpu;

/// <summary>
/// 3D-аеротруба D3Q19 на відеокарті (DirectX 12 через ComputeSharp). Та сама схема, що й на процесорі
/// (<see cref="Lbm3DSolver"/>): «pull»-перенесення, межі, BGK + Смагоринський, губка на виході.
/// Функції розподілу зберігаються як SoA у двох буферах (напрямки 0–9 і 10–18), бо одне подання
/// буфера в DirectX 12 обмежене 2²⁷ елементами. Сила рахується кожні 10 кроків лише по граничних комірках.
/// </summary>
public sealed class GpuLbm3DSolver : Lbm3DBase, IDisposable
{
    /// <summary>Байтів відеопам'яті на комірку: 2 × 19 float + маска + знімок.</summary>
    public const int BytesPerCell = 2 * 19 * 4 + 4 + 16;
    /// <summary>Межа кількості комірок через ліміт 2²⁷ елементів на буфер (10 напрямків в одному буфері).</summary>
    public const int MaxCellsByViewLimit = (1 << 27) / 10;

    private readonly GraphicsDevice _dev;
    private ReadWriteBuffer<float> _fA, _fB, _gA, _gB;
    private readonly ReadOnlyBuffer<int> _solid, _cells;
    private readonly ReadOnlyBuffer<Float4> _wheels;
    private readonly ReadWriteBuffer<Float4> _force;
    private readonly Float4[] _forceHost;
    private readonly int _cellCount;
    private ReadWriteBuffer<Float4>? _macro;
    private Float4[]? _macroHost;
    private bool _disposed;
    // ротор (лінії сил): сила в підобласті, сили й положення точок лопатей, геометрія точок, таблиця профілю
    private readonly ReadWriteBuffer<Float4> _box;
    private readonly ReadWriteBuffer<Float4>? _pts, _pos;
    private readonly ReadWriteBuffer<float>? _dw;
    private readonly ReadOnlyBuffer<Float4>? _geom;
    private readonly ReadOnlyBuffer<Float2>? _table;
    private readonly ReadOnlyBuffer<float>? _phase;
    private readonly float[]? _ptsHost;

    public override string Backend => $"відеокарта {_dev.Name}";
    protected override int Batch => 40;

    /// <summary>Найпотужніша апаратна відеокарта з DirectX 12 (за обсягом власної пам'яті) або null.</summary>
    public static GraphicsDevice? BestDevice()
    {
        try
        {
            return GraphicsDevice.EnumerateDevices().Where(d => d.IsHardwareAccelerated)
                                 .OrderByDescending(d => (long)d.DedicatedMemorySize).FirstOrDefault();
        }
        catch (Exception) { return null; }
    }

    /// <summary>Скільки комірок вміщується (60 % власної пам'яті, але не більше межі подання буфера).</summary>
    public static int MaxCells(GraphicsDevice d) =>
        (int)Math.Min(MaxCellsByViewLimit, (long)d.DedicatedMemorySize * 6 / 10 / BytesPerCell);

    public GpuLbm3DSolver(Mesh3D mesh, Lbm3DSettings s, GraphicsDevice? device = null) : base(mesh, s)
    {
        _dev = device ?? BestDevice() ?? throw new InvalidOperationException("Не знайдено відеокарти з підтримкою DirectX 12.");
        int n = Nx * Ny * Nz;
        if (n > MaxCells(_dev))
            throw new InvalidOperationException($"Сітка {n / 1e6:0.0} млн комірок не вміщується у відеопам'ять ({_dev.Name}: до {MaxCells(_dev) / 1e6:0.0} млн).");
        _fA = _dev.AllocateReadWriteBuffer<float>(10 * n, AllocationMode.Clear);
        _fB = _dev.AllocateReadWriteBuffer<float>(9 * n, AllocationMode.Clear);
        _gA = _dev.AllocateReadWriteBuffer<float>(10 * n, AllocationMode.Clear);
        _gB = _dev.AllocateReadWriteBuffer<float>(9 * n, AllocationMode.Clear);

        // 0 — рідина, 1 — нерухома стінка, 2 + w — шина колеса w;
        // −(m + 1) — рідинна комірка біля шини, що обертається, m — номер її швидкості стінки в _wheels
        var solid = new int[n];
        var tags = WheelTag;
        var wcell = WheelCell;
        for (int i = 0; i < n; i++)
            solid[i] = !SolidMask[i] ? (wcell != null && wcell[i] != 0 ? -wcell[i] : 0) : tags != null && tags[i] != 0 ? 1 + tags[i] : 1;
        _solid = _dev.AllocateReadOnlyBuffer(solid);
        var wv = WheelWallVel;
        _wheels = _dev.AllocateReadOnlyBuffer(wv.Length == 0
            ? new[] { new Float4(0, 0, 0, 0) }
            : Enumerable.Range(0, wv.Length / 3).Select(m => new Float4(wv[3 * m], wv[3 * m + 1], wv[3 * m + 2], 0)).ToArray());

        // рідинні комірки, що межують з тілом (сюди «прилітають» відбиті функції розподілу)
        var mark = new bool[n];
        int nx = Nx, ny = Ny, nz = Nz;
        for (int k = 0; k < nz; k++)
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++)
        {
            int id = (k * ny + j) * nx + i;
            if (!SolidMask[id]) continue;
            for (int q = 1; q < Q; q++)
            {
                int a = i + Cx[q], b = j + Cy[q], c = k + Cz[q];
                if (a < 0 || b < 0 || c < 0 || a >= nx || b >= ny || c >= nz) continue;
                int nb = (c * ny + b) * nx + a;
                if (!SolidMask[nb]) mark[nb] = true;
            }
        }
        var cells = new List<int>();
        for (int i = 0; i < n; i++) if (mark[i]) cells.Add(i);
        _cellCount = cells.Count;
        if (_cellCount == 0) cells.Add(0);
        _cells = _dev.AllocateReadOnlyBuffer(cells.ToArray());
        _force = _dev.AllocateReadWriteBuffer<Float4>(cells.Count);
        _forceHost = new Float4[cells.Count];

        if (Actuator is { } act)
        {
            _box = _dev.AllocateReadWriteBuffer<Float4>(act.BoxCells, AllocationMode.Clear);
            _pts = _dev.AllocateReadWriteBuffer<Float4>(act.Count, AllocationMode.Clear);
            _pos = _dev.AllocateReadWriteBuffer<Float4>(act.Count, AllocationMode.Clear);
            _dw = _dev.AllocateReadWriteBuffer<float>(act.Count, AllocationMode.Clear);
            _geom = _dev.AllocateReadOnlyBuffer(Enumerable.Range(0, act.PointsPerBlade)
                .Select(k => new Float4(act.R[k], act.Chord[k], act.Beta[k], act.Dr[k])).ToArray());
            // таблиці cl, cd для кожної точки лопаті (профіль перерізу), підряд по 721 значенню
            _table = _dev.AllocateReadOnlyBuffer(Enumerable.Range(0, act.PointsPerBlade * ActuatorLine.TableSize)
                .Select(m => new Float2(act.TableCl[m], act.TableCd[m])).ToArray());
            _phase = _dev.AllocateReadOnlyBuffer(act.Phase);
            _ptsHost = new float[4 * act.Count];
        }
        else _box = _dev.AllocateReadWriteBuffer<Float4>(1, AllocationMode.Clear);

        _dev.For(Nx, Ny, Nz, new InitShader(_fA, _fB, _solid, Nx, Ny, Nz, U, (float)WakeFrom, (float)WakeTo));
    }

    protected override int Advance(int count, long start, List<(long It, double Fx, double Fy, double Fz, double Mz)> forces)
    {
        int boundary = (int)BoundaryMode, belt = Belt ? 1 : 0;
        int wallModel = UseWallModel ? 1 : 0;
        var act = Actuator;
        int bx0 = act?.BoxX0 ?? 0, by0 = act?.BoxY0 ?? 0, bz0 = act?.BoxZ0 ?? 0;
        int bnx = act?.BoxNx ?? 0, bny = act?.BoxNy ?? 0, bnz = act?.BoxNz ?? 0;
        int done = 0;
        while (done < count)
        {
            long it = start + done;
            int toForce = (int)(10 - it % 10);
            int chunk = Math.Min(count - done, toForce);
            bool force = (it + chunk) % 10 == 0;
            using (var ctx = _dev.CreateComputeContext())
            {
                for (int s = 0; s < chunk; s++)
                {
                    if (act != null)
                    {
                        // лінії сил: точки лопатей (стара сила ще в підобласті) → нове поле сил
                        ctx.For(act.Count, new ActuatorShader(_fA, _fB, _solid, _box, _geom!, _table!, _phase!, _pts!, _pos!, _dw!, Nx, Ny, Nz,
                            act.PointsPerBlade, act.Blades, bx0, by0, bz0, bnx, bny, bnz,
                            (float)act.Center.X, (float)act.Center.Y, (float)act.Center.Z,
                            (float)act.Theta(it + s), (float)act.OmegaLattice, act.Sign));
                        ctx.Barrier(_pts!);
                        ctx.Barrier(_pos!);
                        ctx.Barrier(_dw!);
                        ctx.For(act.Count, new FllcShader(_geom!, _pos!, _dw!, act.PointsPerBlade, act.Blades,
                            (float)act.RootRadius, (float)act.TipRadius, ActuatorLine.Epsilon, ActuatorLine.FllcRelax));
                        ctx.For(act.BoxCells, new SpreadShader(_box, _pts!, _pos!, act.Count, bx0, by0, bz0, bnx, bny, bnz, ActuatorLine.Epsilon));
                        ctx.Barrier(_box);
                        ctx.Barrier(_dw!);
                    }
                    // як і на процесорі: сила ітерації k — з функцій розподілу після зіткнення на кроці k − 1
                    if (force && s == chunk - 1 && _cellCount > 0)
                        ctx.For(_cellCount, new ForceShader(_fA, _fB, _solid, _cells, _force, _wheels, Nx, Ny, Nz, _cellCount,
                                                            wallModel, NuPhys, NuLattice, U));
                    ctx.For(Nx, Ny, Nz, new StreamCollideShader(_fA, _fB, _gA, _gB, _solid, Nx, Ny, Nz, boundary, belt,
                                                                 U, Tau0, SmagConst, SpongeStrength, _box, bx0, by0, bz0, bnx, bny, bnz,
                                                                 _wheels, wallModel, NuPhys, NuLattice));
                    (_fA, _gA) = (_gA, _fA);
                    (_fB, _gB) = (_gB, _fB);
                    ctx.Barrier(_fA);
                    ctx.Barrier(_fB);
                    ctx.Barrier(_gA);
                    ctx.Barrier(_gB);
                    if (act != null) ctx.Barrier(_box);
                }
            }
            done += chunk;
            if (force)
            {
                double fx = 0, fy = 0, fz = 0, mz = 0;
                if (_cellCount > 0)
                {
                    _force.CopyTo(_forceHost);
                    for (int i = 0; i < _cellCount; i++) { fx += _forceHost[i].X; fy += _forceHost[i].Y; fz += _forceHost[i].Z; mz += _forceHost[i].W; }
                }
                if (act != null)
                {
                    _pts!.CopyTo(System.Runtime.InteropServices.MemoryMarshal.Cast<float, Float4>(_ptsHost!.AsSpan()));
                    act.Record(start + done, _ptsHost);
                }
                forces.Add((start + done, fx, fy, fz, mz));
                if (!double.IsFinite(fx + fy + fz)) { MarkUnstable(); break; }
            }
        }
        return done;
    }

    protected override FlowField3D SnapshotCore()
    {
        int n = Nx * Ny * Nz;
        _macro ??= _dev.AllocateReadWriteBuffer<Float4>(n);
        _macroHost ??= new Float4[n];
        _dev.For(Nx, Ny, Nz, new MacroShader(_fA, _fB, _solid, _macro, Nx, Ny, Nz));
        _macro.CopyTo(_macroHost);
        var field = new FlowField3D(Nx, Ny, Nz);
        float qn = 0.5f * U * U, inv = 1f / U;
        var host = _macroHost;
        Parallel.For(0, Nz, k =>
        {
            int from = k * Nx * Ny, to = from + Nx * Ny;
            for (int id = from; id < to; id++)
            {
                if (SolidMask[id]) { field.Solid[id] = true; continue; }
                var m = host[id];
                field.U[id] = m.Y * inv;
                field.V[id] = m.Z * inv;
                field.W[id] = m.W * inv;
                field.Cp[id] = (m.X - 1f) / 3f / qn;
            }
        });
        return field;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (Sync)
        {
            _fA.Dispose(); _fB.Dispose(); _gA.Dispose(); _gB.Dispose();
            _solid.Dispose(); _cells.Dispose(); _force.Dispose(); _macro?.Dispose(); _wheels.Dispose();
            _box.Dispose(); _pts?.Dispose(); _pos?.Dispose(); _dw?.Dispose(); _geom?.Dispose(); _table?.Dispose(); _phase?.Dispose();
        }
    }
}
