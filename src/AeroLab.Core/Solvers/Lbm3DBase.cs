using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Спільна частина 3D-аеротруби D3Q19: розміщення й вокселізація тіла, розміри труби, в'язкість,
/// історія сил, асинхронні знімки поля. Обчислювальне ядро — у нащадках (процесор або відеокарта).
/// </summary>
public abstract class Lbm3DBase
{
    public static readonly int[] Cx = { 0, 1, -1, 0, 0, 0, 0, 1, -1, 1, -1, 1, -1, 1, -1, 0, 0, 0, 0 };
    public static readonly int[] Cy = { 0, 0, 0, 1, -1, 0, 0, 1, -1, -1, 1, 0, 0, 0, 0, 1, -1, 1, -1 };
    public static readonly int[] Cz = { 0, 0, 0, 0, 0, 1, -1, 0, 0, 0, 0, 1, -1, -1, 1, 1, -1, -1, 1 };
    public static readonly float[] Wt = BuildWeights();
    public static readonly int[] Opp = BuildMap(q => (-Cx[q], -Cy[q], -Cz[q]));
    public static readonly int[] MirY = BuildMap(q => (Cx[q], -Cy[q], Cz[q]));
    public static readonly int[] MirZ = BuildMap(q => (Cx[q], Cy[q], -Cz[q]));
    public const int Q = 19;

    protected readonly object Sync = new();
    private readonly object _historyLock = new();
    private readonly List<Lbm3DSample> _history = new();
    private FlowField3D? _pending;
    private volatile bool _snapshotRequested;

    protected readonly bool[] SolidMask;
    /// <summary>Номер колеса + 1 для твердих комірок шин (інакше 0); null — коліс немає або вони не виділені.</summary>
    protected readonly byte[]? WheelTag;
    /// <summary>Колеса в координатах решітки: центр (X, Y), кутова швидкість Ω (рад/крок), радіус.</summary>
    protected readonly (float X, float Y, float Omega, float R)[] WheelsGrid = Array.Empty<(float, float, float, float)>();
    /// <summary>
    /// Для рідинних комірок біля шини, що обертається: номер + 1 у <see cref="WheelWallVel"/> (інакше 0); null — коліс, що обертаються, немає.
    /// </summary>
    protected readonly int[]? WheelCell;
    /// <summary>
    /// Швидкість поверхні шини для комірки (по 3 числа): Ω × (p − c) у центрі комірки без складової вздовж нормалі
    /// сходинки вокселів (n ∥ Σ w·c за ланками до шини) — тоді відбиття від рухомої стінки не додає й не забирає масу:
    /// Σ 6·w·(c·u) = 6·(Σ w·c)·u = 0. (c·u в середині ланки дорівнює c·u в центрі комірки, бо c·(Ω × c) = 0.)
    /// </summary>
    protected readonly float[] WheelWallVel = Array.Empty<float>();
    /// <summary>Пристінна функція: фізична в'язкість (у одиницях решітки) і в'язкість решітки.</summary>
    protected readonly float NuPhys, NuLattice;
    protected readonly bool UseWallModel;
    /// <summary>
    /// Обмеження пристінної функції (однакові на процесорі й відеокарті): не нижче рядка j = 3 (щілина з дорогою),
    /// лише біля «рівної» стінки (|Σw·c| ≥ 0.7·Σw; плоска стінка — 4/3, ввігнутий кут — 0.64, щілина — 0),
    /// швидкість ковзання ≤ 1.2·U.
    /// </summary>
    protected const int WallModelMinJ = 3;
    protected const float WallPlanarity = 0.7f, WallSlipMaxU = 1.2f;
    // перетворення координат моделі (м) у решітку: поворот на кут атаки навколо центру габаритів, масштаб, зсув
    private readonly Vec3 _c0, _offset;
    private readonly double _rotA;
    protected readonly float U, Tau0, SmagConst, SpongeStrength;
    protected readonly bool Belt;
    protected readonly LbmBoundary BoundaryMode;
    /// <summary>Ділянка сліду (по X, у клітинках) для початкового збурення.</summary>
    protected readonly double WakeFrom, WakeTo;

    public Lbm3DSettings Settings { get; }
    /// <summary>Тіло в координатах решітки (для відображення).</summary>
    public Mesh3D GridMesh { get; }
    public double CellsPerMeter { get; }
    public double LengthCells { get; }
    public int FrontalCells { get; }
    public int PlanformCells { get; }
    public double ReynoldsEffective { get; }
    public double Tau => Tau0;
    public int Nx { get; }
    public int Ny { get; }
    public int Nz { get; }
    public long Iteration { get; private set; }
    public bool IsUnstable { get; private set; }
    public Lbm3DSample Last { get; private set; }
    public double ConvectiveTime => Iteration * U / LengthCells;
    public double FrontalAreaM2 => FrontalCells / (CellsPerMeter * CellsPerMeter);
    public double PlanformAreaM2 => PlanformCells / (CellsPerMeter * CellsPerMeter);
    /// <summary>Назва обчислювального пристрою.</summary>
    public virtual string Backend => "процесор";
    /// <summary>Кроків в одній серії фонового циклу.</summary>
    protected virtual int Batch => 5;

    protected Lbm3DBase(Mesh3D mesh, Lbm3DSettings s)
    {
        Settings = s;
        U = (float)s.ULattice;
        var rotor = s.Rotor;
        // ротор у трубі — без підлоги (рухома підлога → площини ковзання)
        BoundaryMode = rotor != null && s.Boundary == LbmBoundary.MovingGround ? LbmBoundary.FreeSlip : s.Boundary;
        SpongeStrength = (float)s.SpongeStrength;
        Belt = s.MovingBelt && rotor == null;
        double scale, ox, oy, oz;
        List<Vec3> rot;
        Vec3 c0 = default;
        double a = 0;

        if (rotor != null)
        {
            // ---- ротор: труба навколо диска (тіло — гондола в координатах ротора, без повороту)
            var (bmin, bmax) = rotor.Domain();
            rot = mesh.Vertices.ToList();
            double dX = bmax.X - bmin.X, dY = bmax.Y - bmin.Y, dZ = bmax.Z - bmin.Z;
            scale = Math.Cbrt(Math.Max(s.CellBudget, 20_000) / (dX * dY * dZ));
            Nx = Math.Max(40, (int)Math.Round(dX * scale));
            Ny = Math.Max(20, (int)Math.Round(dY * scale));
            Nz = Math.Max(20, (int)Math.Round(dZ * scale));
            CellsPerMeter = scale;
            LengthCells = rotor.Rotor.Diameter * scale;
            ox = -bmin.X * scale;
            oy = 0.5 * Ny;
            oz = 0.5 * Nz;
            WakeFrom = WakeTo = -1;
        }
        else
        {
            // ---- розміщення тіла: поворот на кут атаки, підбір розмірів труби, масштаб, зсув
            var (min0, max0) = mesh.Bounds();
            c0 = (min0 + max0) * 0.5;
            a = -s.AlphaDeg * Math.PI / 180;
            var cc = c0;
            double aa = a;
            rot = mesh.Vertices.Select(v => (v - cc).RotateXYZ(0, 0, aa)).ToList();
            var min = rot.Aggregate(Vec3.Min);
            var max = rot.Aggregate(Vec3.Max);
            double L = Math.Max(max.X - min.X, 1e-9), H = Math.Max(max.Y - min.Y, 1e-9), Wd = Math.Max(max.Z - min.Z, 1e-9);
            bool ground = s.Boundary == LbmBoundary.MovingGround;

            double marginY = Math.Max(0.9 * H, 0.6 * L);
            double marginZ = Math.Max(0.9 * Math.Min(Wd, Math.Max(H, L)), 0.6 * H);
            double dX = L * s.DomainLengthFactor;
            // з підлогою потік обходить тіло лише зверху й з боків — запас над тілом більший (блокаж ≈ 10 %)
            double dY = ground ? s.GroundClearance + H + Math.Max(2.0 * H, 0.5 * L) : H + 2 * marginY;
            double dZ = Wd + 2 * marginZ;
            scale = Math.Cbrt(Math.Max(s.CellBudget, 20_000) / (dX * dY * dZ));
            Nx = Math.Max(40, (int)Math.Round(dX * scale));
            Ny = Math.Max(20, (int)Math.Round(dY * scale) + (ground ? 2 : 0));
            Nz = Math.Max(20, (int)Math.Round(dZ * scale));
            CellsPerMeter = scale;
            LengthCells = L * scale;
            ox = 1.04 * L * scale - min.X * scale; // ≈ 1 довжина тіла перед ним
            oz = 0.5 * Nz - 0.5 * (min.Z + max.Z) * scale;
            oy = ground
                ? 1.0 + s.GroundClearance * scale - min.Y * scale
                : 0.5 * Ny - 0.5 * (min.Y + max.Y) * scale;
            WakeFrom = max.X * scale + ox;
            WakeTo = WakeFrom + 2 * LengthCells;
        }
        GridMesh = mesh.WithVertices(rot.Select(v => new Vec3(v.X * scale + ox, v.Y * scale + oy, v.Z * scale + oz)));
        _c0 = c0;
        _rotA = a;
        _offset = new Vec3(ox, oy, oz);
        SolidMask = Voxelizer.Voxelize(GridMesh, Nx, Ny, Nz);
        if (rotor != null) Actuator = new ActuatorLine(rotor, scale, new Vec3(ox, oy, oz), s.ULattice, Nx, Ny, Nz);

        // колеса: тверді комірки шин отримують номер колеса — рух поверхні (якщо обертаються) задає межова умова,
        // а закон стінки до шин не застосовується (контакт нерухомої шини з рухомою дорогою з ковзанням нестійкий)
        if (rotor == null && (s.RotateWheels || s.WallModel) && s.Wheels is { Count: > 0 } wheels)
        {
            var list = new List<(float, float, float, float)>();
            var tag = new byte[Nx * Ny * Nz];
            int marked = 0;
            int lo0 = Nx, lo1 = Ny, lo2 = Nz, hi0 = -1, hi1 = -1, hi2 = -1;
            foreach (var w in wheels.Take(250))
            {
                var c = ToGrid(w.Center);
                double r = w.Radius * scale, hw = w.HalfWidth * scale;
                if (r < 1) continue;
                // нижня точка шини рухається разом з підлогою (+U уздовж потоку): u = Ω × (p − c), Ω = U / R навколо +Z
                list.Add(((float)c.X, (float)c.Y, s.RotateWheels ? (float)(s.ULattice / r) : 0f, (float)r));
                byte id = (byte)list.Count;
                int i0 = Math.Max(0, (int)(c.X - r - 2)), i1 = Math.Min(Nx - 1, (int)(c.X + r + 2));
                int j0 = Math.Max(0, (int)(c.Y - r - 2)), j1 = Math.Min(Ny - 1, (int)(c.Y + r + 2));
                int k0 = Math.Max(0, (int)(c.Z - hw - 2)), k1 = Math.Min(Nz - 1, (int)(c.Z + hw + 2));
                for (int k = k0; k <= k1; k++)
                for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    int id3 = Id(i, j, k);
                    if (!SolidMask[id3] || tag[id3] != 0) continue;
                    double dx = i + 0.5 - c.X, dy = j + 0.5 - c.Y, dz = k + 0.5 - c.Z;
                    if (dx * dx + dy * dy <= (r + 0.9) * (r + 0.9) && Math.Abs(dz) <= hw + 0.9)
                    {
                        tag[id3] = id;
                        marked++;
                        lo0 = Math.Min(lo0, i); lo1 = Math.Min(lo1, j); lo2 = Math.Min(lo2, k);
                        hi0 = Math.Max(hi0, i); hi1 = Math.Max(hi1, j); hi2 = Math.Max(hi2, k);
                    }
                }
            }
            if (marked > 0) { WheelTag = tag; WheelsGrid = list.ToArray(); }

            // швидкість шини для кожної рідинної комірки біля неї — дотична до сходинки вокселів (без притоку маси)
            if (marked > 0 && WheelsGrid.Any(w => w.Omega != 0))
            {
                var cellMap = new int[Nx * Ny * Nz];
                var vel = new List<float>();
                for (int k = Math.Max(0, lo2 - 1); k <= Math.Min(Nz - 1, hi2 + 1); k++)
                for (int j = Math.Max(0, lo1 - 1); j <= Math.Min(Ny - 1, hi1 + 1); j++)
                for (int i = Math.Max(0, lo0 - 1); i <= Math.Min(Nx - 1, hi0 + 1); i++)
                {
                    int id3 = Id(i, j, k);
                    if (SolidMask[id3]) continue;
                    double nxs = 0, nys = 0, nzs = 0;
                    int t = 0;
                    for (int q = 1; q < Q; q++)
                    {
                        int a2 = i - Cx[q], b2 = j - Cy[q], c2 = k - Cz[q];
                        if (a2 < 0 || b2 < 0 || c2 < 0 || a2 >= Nx || b2 >= Ny || c2 >= Nz) continue;
                        int sid = Id(a2, b2, c2);
                        if (!SolidMask[sid] || tag[sid] == 0) continue;
                        t = tag[sid];
                        nxs += Wt[q] * Cx[q]; nys += Wt[q] * Cy[q]; nzs += Wt[q] * Cz[q];
                    }
                    if (t == 0) continue;
                    var (wx, wy, om, _) = WheelsGrid[t - 1];
                    double ux = -om * (j + 0.5 - wy), uy = om * (i + 0.5 - wx), uz = 0;
                    double nn = Math.Sqrt(nxs * nxs + nys * nys + nzs * nzs);
                    if (nn > 1e-9)
                    {
                        nxs /= nn; nys /= nn; nzs /= nn;
                        double un = ux * nxs + uy * nys + uz * nzs;
                        ux -= un * nxs; uy -= un * nys; uz -= un * nzs;
                    }
                    vel.Add((float)ux); vel.Add((float)uy); vel.Add((float)uz);
                    cellMap[id3] = vel.Count / 3;
                }
                WheelCell = cellMap;
                WheelWallVel = vel.ToArray();
            }
        }

        int front = 0, plan = 0;
        for (int k = 0; k < Nz; k++)
        for (int j = 0; j < Ny; j++)
            for (int i = 0; i < Nx; i++)
                if (SolidMask[Id(i, j, k)]) { front++; break; }
        for (int k = 0; k < Nz; k++)
        for (int i = 0; i < Nx; i++)
            for (int j = 0; j < Ny; j++)
                if (SolidMask[Id(i, j, k)]) { plan++; break; }
        if (front == 0 && rotor == null) throw new InvalidOperationException("Тіло не потрапило в сітку (вокселізація дала 0 комірок).");
        FrontalCells = front;
        PlanformCells = plan;

        // ---- в'язкість
        double nu = s.ULattice * LengthCells / Math.Max(s.TargetReynolds, 1);
        double tau = Math.Max(3 * nu + 0.5, s.MinTau);
        Tau0 = (float)tau;
        ReynoldsEffective = s.ULattice * LengthCells / ((tau - 0.5) / 3);
        SmagConst = (float)(18 * Math.Sqrt(2) * s.Smagorinsky * s.Smagorinsky);
        NuLattice = (float)((tau - 0.5) / 3);
        NuPhys = (float)(s.ULattice * LengthCells / Math.Max(s.TargetReynolds, 1));
        // закон стінки має сенс, лише коли фізичне Re помітно більше за досяжне на решітці
        UseWallModel = s.WallModel && rotor == null && s.TargetReynolds > 2 * ReynoldsEffective;
    }

    /// <summary>Пристінна функція увімкнена (фізичне Re набагато більше за Re решітки).</summary>
    public bool WallModelActive => UseWallModel;
    /// <summary>Кількість коліс, що обертаються.</summary>
    public int RotatingWheels => WheelsGrid.Count(w => w.Omega != 0);

    /// <summary>Точка моделі (м, як у вихідній сітці) → координати решітки.</summary>
    public Vec3 ToGrid(Vec3 model) => Transform.ToGrid(model);

    /// <summary>Координати решітки → точка моделі (м).</summary>
    public Vec3 ToModel(Vec3 grid) => Transform.ToModel(grid);

    /// <summary>Перетворення модель ↔ решітка (легке, без поля — щоб порівнювати прогони з різними сітками).</summary>
    public GridTransform Transform => new(_c0, _rotA, CellsPerMeter, _offset);

    /// <summary>
    /// Швидкість «ковзання» стінки за законом стінки (κ = 0.41, E = 9): за дотичною швидкістю ut у першому вузлі
    /// (на відстані ½ клітинки від стінки) — швидкість тертя uτ, напруження τw = uτ², і швидкість стінки us,
    /// за якої в'язке напруження решітки ν·(ut − us)/½ дорівнює τw. Повертає частку us/ut ∈ [0, 0.97].
    /// </summary>
    public static float WallSlipFraction(float ut, float nuPhys, float nuLat)
    {
        if (!(ut > 1e-7f)) return 0;
        const float y = 0.5f, kappa = 0.41f, e = 9f;
        float utau = MathF.Sqrt(nuPhys * ut / y); // в'язкий підшар: u⁺ = y⁺
        if (y * utau / nuPhys > 11.81f)
        {
            // логарифмічний закон ut/uτ = ln(E·y⁺)/κ — Ньютон по uτ
            utau = MathF.Max(utau, 0.03f * ut);
            for (int n = 0; n < 6; n++)
            {
                float lg = MathF.Log(MathF.Max(e * y * utau / nuPhys, 1.0001f));
                float g = utau * lg / kappa - ut, dg = (lg + 1) / kappa;
                utau = MathF.Max(utau - g / dg, 1e-7f);
            }
        }
        float us = ut - y * utau * utau / nuLat;
        return Math.Clamp(us / ut, 0f, 0.97f);
    }

    /// <summary>Ротор (лінії сил лопатей) або null для звичайного продування тіла.</summary>
    public ActuatorLine? Actuator { get; }

    protected int Id(int i, int j, int k) => (k * Ny + j) * Nx + i;
    public bool IsSolid(int i, int j, int k) => SolidMask[Id(i, j, k)];

    protected void MarkUnstable() => IsUnstable = true;

    public IReadOnlyList<Lbm3DSample> History { get { lock (_historyLock) return _history.ToArray(); } }

    public (double Cd, double Cl, double Cs) Averaged()
    {
        var a = AveragedFull();
        return (a.Cd, a.Cl, a.Cs);
    }

    /// <summary>
    /// Середні за останньою частиною історії (типово — чвертю) коефіцієнти разом з моментом Cm (див. <see cref="Lbm3DSample"/>).
    /// </summary>
    public Lbm3DSample AveragedFull(double tail = 0.25)
    {
        lock (_historyLock)
        {
            if (_history.Count == 0) return new Lbm3DSample(Iteration, double.NaN, double.NaN, double.NaN, double.NaN);
            int n = Math.Max(1, (int)(_history.Count * Math.Clamp(tail, 0.01, 1.0)));
            int from = Math.Max(0, _history.Count - n);
            double cd = 0, cl = 0, cs = 0, cm = 0;
            for (int k = from; k < _history.Count; k++) { cd += _history[k].Cd; cl += _history[k].Cl; cs += _history[k].Cs; cm += _history[k].Cm; }
            int c = _history.Count - from;
            return new Lbm3DSample(Iteration, cd / c, cl / c, cs / c, cm / c);
        }
    }

    /// <summary>
    /// Розподіл підйомної сили по осях (коефіцієнти за міделем): рівновага моментів відносно точки на підлозі
    /// посередині між осями. xFront, xRear — осі вздовж потоку, yGround — рівень підлоги (усе в клітинках решітки).
    /// </summary>
    public static (double Front, double Rear) AxleSplit(Lbm3DSample s, double xFront, double xRear, double yGround)
    {
        double wb = xRear - xFront;
        if (!(Math.Abs(wb) > 1e-9)) return (double.NaN, double.NaN);
        double xm = 0.5 * (xFront + xRear);
        double mo = s.Cm - xm * s.Cl + yGround * s.Cd; // момент відносно (xm, yGround)
        return (0.5 * s.Cl - mo / wb, 0.5 * s.Cl + mo / wb);
    }

    /// <summary>Число Струхаля за коливаннями бічної або підйомної сили (D — висота тіла поперек потоку, у клітинках).</summary>
    public (double St, double Amplitude) Strouhal()
    {
        var h = History;
        if (ConvectiveTime < 8 || h.Count < 64) return (double.NaN, 0);
        var tail = h.Skip(h.Count / 2).ToArray();
        var a = SignalAnalysis.DominantFrequency(tail.Select(p => p.Cl).ToArray(), 10);
        var b = SignalAnalysis.DominantFrequency(tail.Select(p => p.Cs).ToArray(), 10);
        var (f, amp) = b.Amplitude > a.Amplitude ? b : a;
        if (!double.IsFinite(f) || amp < 0.005) return (double.NaN, amp);
        var (min, max) = GridMesh.Bounds();
        return (f * (max.Y - min.Y) / U, amp);
    }

    public FlowField3D? TakeSnapshot()
    {
        _snapshotRequested = true;
        return Interlocked.Exchange(ref _pending, null);
    }

    public void RunUntilCancelled(CancellationToken ct, int batch = 0)
    {
        if (batch <= 0) batch = Batch;
        while (!ct.IsCancellationRequested && !IsUnstable)
        {
            Step(batch);
            if (_snapshotRequested)
            {
                _snapshotRequested = false;
                Interlocked.Exchange(ref _pending, Snapshot());
            }
        }
    }

    /// <summary>Виконує count кроків; сили — методом обміну імпульсом.</summary>
    public void Step(int count)
    {
        lock (Sync)
        {
            if (IsUnstable) return;
            var forces = new List<(long It, double Fx, double Fy, double Fz, double Mz)>();
            long start = Iteration;
            int done = Advance(count, start, forces);
            Iteration = start + done;
            double norm = 0.5 * U * U * Math.Max(FrontalCells, 1);
            foreach (var (it, fx, fy, fz, mz) in forces)
            {
                var sample = new Lbm3DSample(it, fx / norm, fy / norm, fz / norm, mz / norm);
                if (!double.IsFinite(fx) || !double.IsFinite(fy) || !double.IsFinite(fz)) IsUnstable = true;
                lock (_historyLock)
                {
                    Last = sample;
                    if (it % 10 == 0) _history.Add(sample);
                }
            }
        }
    }

    /// <summary>
    /// Ядро: виконати до count кроків, починаючи з ітерації start; додати сили для ітерацій,
    /// кратних 10 (можна й для всіх). Повертає кількість виконаних кроків.
    /// </summary>
    protected abstract int Advance(int count, long start, List<(long It, double Fx, double Fy, double Fz, double Mz)> forces);

    /// <summary>Знімок поля (блокує обчислення на час копіювання).</summary>
    public FlowField3D Snapshot()
    {
        lock (Sync) return SnapshotCore();
    }

    protected abstract FlowField3D SnapshotCore();

    /// <summary>Рівноважна функція розподілу D3Q19.</summary>
    public static float Feq(int q, float rho, float ux, float uy, float uz)
    {
        float cu = Cx[q] * ux + Cy[q] * uy + Cz[q] * uz;
        float u2 = ux * ux + uy * uy + uz * uz;
        return Wt[q] * rho * (1f + 3f * cu + 4.5f * cu * cu - 1.5f * u2);
    }

    private static float[] BuildWeights()
    {
        var w = new float[Q];
        for (int q = 0; q < Q; q++)
        {
            int s = Math.Abs(Cx[q]) + Math.Abs(Cy[q]) + Math.Abs(Cz[q]);
            w[q] = s == 0 ? 1f / 3 : s == 1 ? 1f / 18 : 1f / 36;
        }
        return w;
    }

    private static int[] BuildMap(Func<int, (int x, int y, int z)> target)
    {
        var map = new int[Q];
        for (int q = 0; q < Q; q++)
        {
            var (x, y, z) = target(q);
            for (int p = 0; p < Q; p++)
                if (Cx[p] == x && Cy[p] == y && Cz[p] == z) { map[q] = p; break; }
        }
        return map;
    }
}
