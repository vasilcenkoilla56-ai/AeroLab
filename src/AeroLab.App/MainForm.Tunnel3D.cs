using AeroLab.App.Controls;
using AeroLab.App.Rendering;
using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Solvers;
using AeroLab.Gpu;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Вкладка «3D-труба»: D3Q19 LBM з об'ємною візуалізацією в реальному часі.</summary>
public sealed partial class MainForm
{
    private TabPage _tab3D = null!;
    private Viewport3D _view3D = null!;
    private Button _btn3DStart = null!, _btn3DStop = null!;
    private ComboBox _cmb3DRes = null!, _cmb3DBoundary = null!, _cmb3DSurface = null!, _cmb3DSlice = null!, _cmb3DQuantity = null!;
    private ComboBox _cmb3DObject = null!, _cmb3DLines = null!, _cmb3DSeed = null!;
    private CheckBox _chk3DWheels = null!, _chk3DWallModel = null!;
    // ротор у трубі: BEMT при тих самих умовах (для порівняння) і середовище запуску
    private RotorResult? _lbm3Bemt, _lbm3BemtAtV;
    private Fluid _lbm3Fluid = Fluid.Isa(0);
    private TrackBar _trk3DSlice = null!;
    private CheckBox _chk3DAnim = null!;
    private bool Streams3DOn => _cmb3DLines.SelectedIndex != 3;
    private Label _lbl3DInfo = null!;

    private readonly System.Windows.Forms.Timer _lbm3Timer = new() { Interval = 200 };
    // сцена будується у фоні (камера лишається плавною); лопаті ротора — рухомий шар в'юпорта
    private bool _scene3Busy, _scene3Again;
    // «візуальний» номер кроку: розрахунок іде серіями (на відеокарті — по 40 кроків), а лопаті мають крутитися рівно
    private readonly System.Diagnostics.Stopwatch _visClock = System.Diagnostics.Stopwatch.StartNew();
    private double _visIt, _visRate, _visLastT, _visItT;
    private long _visLastIt;
    private Lbm3DBase? _lbm3;
    private FlowField3D? _field3;
    private CancellationTokenSource? _lbm3Cts;
    private Task? _lbm3Task;
    private readonly Lazy<ComputeSharp.GraphicsDevice?> _gpu = new(GpuLbm3DSolver.BestDevice);
    private double _lbm3RePhys, _lbm3Q, _lbm3St = double.NaN;
    private int _lbm3Ticks;
    private string _lbm3Name = "";
    private bool _lbm3Starting, _lbm3Lifting;
    /// <summary>Точки контакту передніх і задніх коліс (координати моделі) для розподілу сили по осях; Estimated — осі припущені.</summary>
    private (Vec3 Front, Vec3 Rear, bool Estimated)? _lbm3Axles;

    /// <summary>Параметр серії прогонів (аеромапи).</summary>
    public enum SweepParam { None, WingAngle, Clearance, Alpha }

    /// <summary>Усе, що потрібно для прогону тіла в трубі: сітка, налаштування, назва, осі.</summary>
    private sealed record BodyJob(Mesh3D Mesh, Lbm3DSettings Settings, string Name, double RefLength, double Q, bool Lifting,
                                  (Vec3 Front, Vec3 Rear, bool Estimated)? Axles);

    private TabPage BuildTunnel3DTab()
    {
        _tab3D = new TabPage("3D-труба");
        // низький ракурс спереду-збоку, як фото в аеротрубі
        _view3D = new Viewport3D { Dock = DockStyle.Fill, DefaultView = (-0.42, 0.13) };
        _btn3DStart = Btn("▶ Старт 3D", S(124));
        Primary(_btn3DStart);
        _btn3DStop = Btn("■ Стоп", S(90));
        _btn3DStop.Enabled = false;
        _cmb3DRes = Combo(S(210), "Процесор: 0.25 млн комірок", "Процесор: 0.5 млн", "Процесор: 1.2 млн",
                          "Відеокарта: 3 млн", "Відеокарта: 6 млн", "Відеокарта: 12 млн");
        _cmb3DRes.SelectedIndex = 1;
        _cmb3DObject = Combo(S(240), "Тіло з розділу «1. Геометрія»", "Ротор з вкладки «Гвинт / Вітряк»");
        _cmb3DObject.SelectedIndex = 0;
        _cmb3DBoundary = Combo(S(140), "Вільний потік", "Стінки труби", "Підлога (авто)");
        _chk3DWheels = Check("Колеса обертаються", true);
        _chk3DWallModel = Check("Закон стінки (реальне Re)", true);
        _cmb3DSurface = Combo(S(150), "Тиск Cp", "Однотонна", "ΔCp до бази");
        _cmb3DSurface.SelectedIndex = 1;
        _cmb3DLines = Combo(S(226), "Світлові струмені (дим)", "Неонові: колір — швидкість", "Тонкі лінії: колір — швидкість", "Без ліній");
        _cmb3DSeed = Combo(S(196), "Гребінка в площині симетрії", "Об'ємна сітка");
        _cmb3DSlice = Combo(S(170), "Без площини", "Вертикальна (XY)", "Горизонтальна (XZ)", "Поперечна (YZ)");
        _cmb3DQuantity = Combo(S(180), "|V| / V∞", "Cp", "Втрати повного тиску", "Вихровість ωx");
        _trk3DSlice = new TrackBar
        {
            Minimum = 0, Maximum = 100, Value = 50, TickStyle = TickStyle.None, Width = S(120), Height = S(26),
            Margin = new Padding(S(2), S(4), S(2), 0),
        };
        _chk3DAnim = Check("Анімація", true);
        _lbl3DInfo = Theme.Role(new Label
        {
            AutoSize = true, Margin = new Padding(S(6), S(6), 0, S(2)),
            Text = "Тіло береться з розділу «1. Геометрія»: імпортована 3D-модель або параметрична фігура, " +
                   "видавлена на розмах (конус — тіло обертання). Кут атаки й швидкість — з розділу «2».\n" +
                   "Ротор (гвинт або вітряк) — з вкладки «Гвинт / Вітряк»: лопаті обертаються в потоці як лінії сил, " +
                   "тяга й потужність порівнюються з BEMT.",
        }, TextRole.Info);

        _btnGif3D = MakeGifButton();
        _chkGifOrbit = Check("обертати камеру", true);
        Build3DToolButtons();
        var row1 = new Control[]
        {
            _btn3DStart, _btn3DStop, new Separator(), Lbl("Об'єкт"), _cmb3DObject, Lbl("Сітка"), _cmb3DRes, Lbl("Межі"), _cmb3DBoundary,
            _chk3DWheels, _chk3DWallModel,
        };
        var row2 = new Control[]
        {
            Lbl("Поверхня"), _cmb3DSurface, Lbl("Струмені"), _cmb3DLines, _cmb3DSeed, new Separator(), Lbl("Площина"), _cmb3DSlice,
            _trk3DSlice, _cmb3DQuantity,
        };
        var row3 = new Control[]
        {
            _btn3DProbe, _btn3DProbeClear, new Separator(), _btn3DBase, _btn3DBaseClear, _btn3DSweep, new Separator(),
            _chk3DAnim, _btn3DPhoto, _btn3DVideo, _btnGif3D, _chkGifOrbit,
        };
        var strip = Strip(row1.Concat(row2).Concat(row3).ToArray());
        BreakAfter(strip, _chk3DWallModel);
        BreakAfter(strip, _cmb3DQuantity);
        BreakAfter(strip, _chkGifOrbit);
        strip.Controls.Add(_lbl3DInfo);
        foreach (var (c, tip) in new (Control, string)[]
                 {
                     (_btn3DStart, "Побудувати модель у віртуальній аеротрубі (D3Q19 LBM) і запустити розрахунок у реальному часі."),
                     (_cmb3DRes, "Кількість комірок розрахункової сітки: більше — детальніше, але повільніше. Відеокарта рахує в 20–30 разів швидше."),
                     (_cmb3DLines, "Світлові струмені — як дим у справжній аеротрубі; неонові й тонкі лінії — колір показує швидкість потоку."),
                     (_cmb3DSeed, "Гребінка — ряд струменів у вертикальній площині симетрії тіла (як димова гребінка в трубі); " +
                                  "об'ємна сітка — лінії по всьому перерізу потоку."),
                     (_cmb3DSurface, "Колір поверхні тіла: розподіл тиску Cp, однотонна або різниця тиску з базовим прогоном (☆ Зберегти як базу)."),
                     (_cmb3DSlice, "Кольоровий переріз потоку площиною; повзунок пересуває площину. Поперечна площина за тілом показує вихори сліду."),
                     (_cmb3DQuantity, "Швидкість, тиск, втрати повного тиску (слід за тілом — як гребінка тиску в трубі) або поздовжня " +
                                      "завихореність (вихори з країв крила й коліс обертаються в різні боки)."),
                     (_chk3DAnim, "Світлові імпульси біжать уздовж струменів зі швидкістю потоку; лопаті ротора обертаються."),
                     (_chk3DWheels, "Шини обертаються разом з рухомою підлогою (нижня точка — зі швидкістю дороги), як у трубі для авто."),
                     (_chk3DWallModel, "Пристінна функція: тертя на поверхні — як у турбулентного примежового шару при справжньому Re, " +
                                       "а не в'язке тертя грубої сітки. Зменшує завищення опору."),
                 })
            Theme.Tips.SetToolTip(c, tip);
        _tab3D.Controls.Add(_view3D);
        _tab3D.Controls.Add(strip);
        return _tab3D;
    }

    private void WireTunnel3D()
    {
        _btn3DStart.Click += async (_, _) => await Start3DAsync();
        _btn3DStop.Click += (_, _) => Stop3D();
        foreach (var c in new[] { _cmb3DSurface, _cmb3DQuantity })
            c.SelectedIndexChanged += (_, _) => Rebuild3DScene(false);
        _cmb3DSlice.SelectedIndexChanged += (_, _) =>
        {
            // поперечна площина — одразу за тілом (там вихори сліду), поздовжні — посередині
            if (_cmb3DSlice.SelectedIndex == 3 && _lbm3 is { Actuator: null } s && s.GridMesh.Vertices.Count > 0)
            {
                var (_, max) = s.GridMesh.Bounds();
                _trk3DSlice.Value = Math.Clamp((int)Math.Round(100 * (max.X + 0.15 * s.LengthCells) / s.Nx), 0, 100);
            }
            Rebuild3DScene(false);
        };
        _trk3DSlice.ValueChanged += (_, _) => Rebuild3DScene(false);
        _cmb3DLines.SelectedIndexChanged += (_, _) => { Rebuild3DScene(false); Update3DAnimation(); };
        _cmb3DSeed.SelectedIndexChanged += (_, _) => Rebuild3DScene(false);
        _chk3DAnim.CheckedChanged += (_, _) => Update3DAnimation();
        _tabs.SelectedIndexChanged += (_, _) => { if (_tabs.SelectedTab == _tab3D) Rebuild3DScene(false); };
        _lbm3Timer.Tick += On3DTick;
        _view3D.AnimationFrame += (_, _) => UpdateRotorOverlay();
        _cmbShape.SelectedIndexChanged += (_, _) =>
        {
            _cmb3DBoundary.SelectedIndex = Kind == ShapeKind.CarBody ? 2 : 0;
            Update3DWheelsOption();
        };
        _cmb3DBoundary.SelectedIndexChanged += (_, _) => Update3DWheelsOption();
        _cmb3DObject.SelectedIndexChanged += (_, _) => Update3DWheelsOption();
        _csWheels.CheckedChanged += (_, _) => Update3DWheelsOption();
        Wire3DTools();
        FormClosing += (_, _) =>
        {
            _lbm3Cts?.Cancel();
            _lbm3Timer.Stop();
            _lbm3Task?.Wait(3000);
            (_lbm3 as IDisposable)?.Dispose();
        };
        // відеокарту шукаємо у фоні: якщо є — пропонуємо її типово
        Shown += (_, _) => Task.Run(() => _gpu.Value).ContinueWith(t =>
        {
            if (t.Result is { } d && IsHandleCreated && !IsDisposed)
                BeginInvoke(() =>
                {
                    if (_lbm3 == null) _cmb3DRes.SelectedIndex = 4;
                    _lbl3DInfo.Text += $"\nЗнайдено відеокарту {d.Name} ({(long)d.DedicatedMemorySize / 1e9:0.#} ГБ) — розрахунок у ~20–30 разів швидший.";
                });
        }, TaskScheduler.Default);
        Update3DWheelsOption();
    }

    /// <summary>Обертання коліс має сенс лише для авто з колесами на рухомій підлозі.</summary>
    private void Update3DWheelsOption() =>
        _chk3DWheels.Enabled = _cmb3DObject.SelectedIndex == 0 && Kind == ShapeKind.CarBody && _csWheels.Checked && _cmb3DBoundary.SelectedIndex == 2;

    /// <summary>3D-сітка об'єкта з поточних параметрів геометрії (метри).</summary>
    private (Mesh3D mesh, double refLength, string name) BuildTunnelMesh()
    {
        var (mesh, refLen, name, _, _) = BuildTunnelMeshFull(null, SweepParam.None, 0);
        return (mesh, refLen, name);
    }

    /// <summary>Сітка тіла з колесами й осями; carOverride — змінена форма авто (серія за кутом антикрила чи кліренсом).</summary>
    private (Mesh3D mesh, double refLength, string name, List<WheelSpec>? wheels, (Vec3, Vec3, bool)? axles)
        BuildTunnelMeshFull(CarShapeOptions? carOverride, SweepParam param, double value)
    {
        if (Kind == ShapeKind.ImportedMesh)
        {
            if (_mesh == null) throw new InvalidOperationException("Спочатку імпортуйте 3D-модель (кнопка «Імпорт файлу…»: .blend, .glb, .obj, .stl, .ply).");
            var m = _mesh.Transformed((double)_numScale.Value, (double)_numRotX.Value, (double)_numRotY.Value, (double)_numRotZ.Value);
            var (min, max) = m.Bounds();
            double len = max.X - min.X, zc = 0.5 * (min.Z + max.Z);
            // осі імпортованої моделі невідомі — типові звиси авто (≈ 18 % і 82 % довжини)
            var axles = (new Vec3(min.X + 0.18 * len, min.Y, zc), new Vec3(min.X + 0.82 * len, min.Y, zc), true);
            return (m, len, _mesh.Name, null, axles);
        }
        var body = BuildBody();
        if (Kind == ShapeKind.CarBody)
        {
            var o = carOverride ?? ReadCarShape();
            if (param == SweepParam.WingAngle) o = o with { WingAngle = value };
            if (param == SweepParam.Clearance) o = o with { Clearance = value };
            var mesh = CarLoft.Build(body, o, out var wheels);
            var (fa, ra) = CarLoft.AxlePoints(body, o);
            return (mesh, body.ReferenceLength, body.Name, o.Wheels ? wheels : null, (fa, ra, false));
        }
        var other = Kind == ShapeKind.Cone ? MeshBuilder.Revolve(body) : MeshBuilder.Extrude(body, body.Span);
        return (other, body.ReferenceLength, body.Name, null, null);
    }

    /// <summary>Готує прогін тіла (той самий для кнопки «Старт» і для серії прогонів аеромапи).</summary>
    private BodyJob BuildBodyJob(int budget, SweepParam param = SweepParam.None, double value = 0)
    {
        var flow = ReadFlow();
        if (param == SweepParam.Alpha) flow = flow with { AlphaDeg = value };
        var (mesh, refLen, name, wheels, axles) = BuildTunnelMeshFull(null, param, value);
        bool car = Kind == ShapeKind.CarBody;
        var boundary = (LbmBoundary)_cmb3DBoundary.SelectedIndex;
        double clearance = param == SweepParam.Clearance ? value : (double)_numClearance.Value;
        var settings = new Lbm3DSettings
        {
            CellBudget = budget,
            TargetReynolds = flow.Reynolds(refLen),
            Boundary = boundary,
            AlphaDeg = flow.AlphaDeg,
            // з колесами сітка вже стоїть на підлозі (колеса виступають під днище на величину кліренсу)
            GroundClearance = car && _csWheels.Checked ? 0 : clearance,
            Wheels = wheels,
            RotateWheels = _chk3DWheels.Checked && _chk3DWheels.Enabled && wheels != null,
            WallModel = _chk3DWallModel.Checked,
        };
        bool lifting = Kind is ShapeKind.Naca4 or ShapeKind.ImportedProfile || _chkLifting.Checked;
        // осі — для авто й моделей на підлозі
        var ax = car || (Kind == ShapeKind.ImportedMesh && boundary == LbmBoundary.MovingGround) ? axles : null;
        string label = param switch
        {
            SweepParam.WingAngle => $"{name}, антикрило {value:0.#}°",
            SweepParam.Clearance => $"{name}, кліренс {value * 1000:0} мм",
            SweepParam.Alpha => $"{name}, α = {value:0.#}°",
            _ => name,
        };
        return new BodyJob(mesh, settings, label, refLen, flow.DynamicPressure, lifting, ax);
    }

    /// <summary>Бюджет комірок і відеокарта для вибраної сітки.</summary>
    private (int Budget, ComputeSharp.GraphicsDevice? Device) GridChoice()
    {
        int res = _cmb3DRes.SelectedIndex;
        int budget = res switch { 0 => 260_000, 2 => 1_200_000, 3 => 3_000_000, 4 => 6_000_000, 5 => 12_000_000, _ => 520_000 };
        ComputeSharp.GraphicsDevice? device = null;
        if (res >= 3)
        {
            device = _gpu.Value ?? throw new InvalidOperationException(
                "Відеокарту з підтримкою DirectX 12 не знайдено — оберіть сітку для процесора.");
            budget = Math.Min(budget, GpuLbm3DSolver.MaxCells(device) * 9 / 10);
        }
        return (budget, device);
    }

    private async Task Start3DAsync()
    {
        if (_lbm3Starting) return;
        try
        {
            _lbm3Starting = true;
            Stop3D();
            Mesh3D mesh = null!;
            double refLen = 0;
            string name = "";
            RotorTunnelSpec? rotorSpec = null;
            RotorResult? bemt = null;
            BodyJob? job = null;
            if (_cmb3DObject.SelectedIndex == 1)
            {
                // ротор з вкладки «Гвинт / Вітряк»: та сама таблиця профілю, що й для BEMT
                var g = ReadRotorGeometry();
                var fluid = ReadFluid();
                double v = D(_rV), rpm = D(_rRpm), tip = rpm * 2 * Math.PI / 60 * g.Radius;
                if (v < 0.05 * tip)
                    throw new InvalidOperationException(
                        $"Для продування потрібен потік: задайте на вкладці «Гвинт / Вітряк» швидкість не менше {0.05 * tip:0.#} м/с " +
                        "(у трубі з майже нерухомим повітрям слід за гвинтом не встигає сформуватися). Статичну тягу (V = 0) рахує BEMT.");
                _btn3DStart.Enabled = false;
                _status.Text = "Ротор у трубі: таблиця профілю лопаті й BEMT для порівняння…";
                var (table, b) = await Task.Run(() =>
                {
                    var t = Bemt.BuildAirfoils(g, fluid, v, rpm);
                    return (t, Bemt.Analyze(g, fluid, v, rpm, t));
                });
                bemt = b;
                _rotor = b;
                _rotorStruct = ComputeStructure(b);
                ShowRotor();
                rotorSpec = new RotorTunnelSpec(g, table, v, rpm, fluid.Density);
                _lbm3Fluid = fluid;
                mesh = rotorSpec.Nacelle();
                refLen = g.Diameter;
                name = $"{(rotorSpec.IsPropeller ? "гвинт" : "вітряк")} D = {g.Diameter:G3} м, {g.Blades} лоп., {g.ProfileLabel}, " +
                       $"{rpm:0} об/хв, V = {v:G3} м/с";
            }
            var (budget, device) = GridChoice();
            if (rotorSpec == null)
            {
                job = BuildBodyJob(budget);
                (mesh, refLen, name) = (job.Mesh, job.RefLength, job.Name);
            }
            // попередній розрахунок мусить завершитися, перш ніж звільнити його пам'ять (відеокарти)
            if (_lbm3Task != null) await _lbm3Task;
            (_lbm3 as IDisposable)?.Dispose();
            _lbm3 = null;
            var settings = rotorSpec != null
                ? new Lbm3DSettings
                {
                    CellBudget = budget,
                    ULattice = rotorSpec.ChooseULattice(bemt!.Point.Thrust),
                    TargetReynolds = _lbm3Fluid.Density * rotorSpec.Velocity * refLen / _lbm3Fluid.DynamicViscosity,
                    // підлога для ротора не має сенсу — тоді площини ковзання
                    Boundary = _cmb3DBoundary.SelectedIndex == 1 ? LbmBoundary.TunnelWalls : LbmBoundary.FreeSlip,
                    Rotor = rotorSpec,
                }
                : job!.Settings;
            _btn3DStart.Enabled = false;
            _status.Text = $"3D: вокселізація «{name}» ({mesh.TriangleCount:N0} трикутників), ~{budget / 1e6:0.##} млн комірок" +
                           (device != null ? $", відеокарта {device.Name}…" : "…");
            Lbm3DBase solver = await Task.Run<Lbm3DBase>(() =>
                device != null ? new GpuLbm3DSolver(mesh, settings, device) : new Lbm3DSolver(mesh, settings));
            _lbm3Ticks = 0;
            _lbm3St = double.NaN;
            _lbm3 = solver;
            _lbm3RePhys = settings.TargetReynolds;
            _lbm3Q = rotorSpec != null ? 0.5 * rotorSpec.Density * rotorSpec.Velocity * rotorSpec.Velocity : job!.Q;
            _lbm3Name = name;
            _lbm3Lifting = rotorSpec == null && job!.Lifting;
            _lbm3Axles = job?.Axles;
            _lbm3Bemt = bemt;
            _lbm3BemtAtV = null;
            _probes3.Clear();
            var (nx, ny, nz) = (solver.Nx, solver.Ny, solver.Nz);
            _field3 = solver.Snapshot();
            _view3D.SetOverlay(null);
            Rebuild3DScene(true);
            var cts = new CancellationTokenSource();
            _lbm3Cts = cts;
            _lbm3Task = Task.Run(() =>
            {
                try { solver.RunUntilCancelled(cts.Token); }
                catch (Exception ex) { BeginInvoke(() => { Stop3D(); ShowError(ex); }); }
            });
            _visIt = _visLastIt = 0;
            _visRate = 0;
            _visLastT = _visItT = _visClock.Elapsed.TotalSeconds;
            _lbm3Timer.Start();
            _btn3DStop.Enabled = true;
            UpdateRotorOverlay();
            Update3DAnimation();
            _tabs.SelectedTab = _tab3D;
            _status.Text = $"3D-труба ({solver.Backend}): {name}, сітка {nx}×{ny}×{nz}, {solver.LengthCells:0} клітинок на " +
                           $"{(rotorSpec != null ? "діаметр ротора" : "довжину")}, " +
                           $"Re(LBM) = {solver.ReynoldsEffective:0}" +
                           (solver.WallModelActive ? ", закон стінки" : "") +
                           (solver.RotatingWheels > 0 ? $", колес обертається: {solver.RotatingWheels}" : "");
        }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _lbm3Starting = false;
            _btn3DStart.Enabled = true;
        }
    }

    private void Stop3D()
    {
        _lbm3Cts?.Cancel();
        _lbm3Timer.Stop();
        _btn3DStop.Enabled = false;
        if (_lbm3 != null)
        {
            _field3 = _lbm3.Snapshot();
            Rebuild3DScene(false);
            Update3DInfo();
            UpdateRotorOverlay();
        }
        Update3DAnimation();
    }

    private bool Running3D => _lbm3 != null && _lbm3Cts is { IsCancellationRequested: false };

    /// <summary>Анімація в'юпорта: обертання лопатей під час розрахунку та імпульси на лініях течії.</summary>
    private void Update3DAnimation()
    {
        bool pulses = _chk3DAnim.Checked && (Streams3DOn || _probes3.Count > 0) && _lbm3 != null;
        bool rotor = _chk3DAnim.Checked && Running3D && _lbm3?.Actuator != null;
        _view3D.FlowPulses = pulses;
        _view3D.Animate = pulses || rotor;
        if (!_view3D.Animate) _view3D.Invalidate();
    }

    /// <summary>Плавний номер кроку для малювання лопатей: прогноз за середнім темпом, м'яко підтягнутий до справжнього.</summary>
    private double VisualIteration(Lbm3DBase s)
    {
        long it = s.Iteration;
        double now = _visClock.Elapsed.TotalSeconds;
        if (!Running3D || !_chk3DAnim.Checked) { _visIt = it; _visLastIt = it; _visLastT = _visItT = now; return it; }
        if (it != _visLastIt)
        {
            double dtIt = now - _visItT;
            if (dtIt > 1e-3 && it > _visLastIt)
            {
                double rate = (it - _visLastIt) / dtIt;
                _visRate = _visRate <= 0 ? rate : 0.7 * _visRate + 0.3 * rate;
            }
            _visLastIt = it;
            _visItT = now;
        }
        _visIt += _visRate * (now - _visLastT);
        _visLastT = now;
        double err = it - _visIt;
        // розрахунок рахує серіями: дозволене відставання/випередження — кілька серій, далі — ривок до справжнього
        if (Math.Abs(err) > Math.Max(200, 3 * _visRate)) _visIt = it;
        else _visIt += 0.1 * err;
        return _visIt;
    }

    /// <summary>Лопаті ротора в рухомому шарі в'юпорта (статична сцена будується рідше й у фоні).</summary>
    private void UpdateRotorOverlay()
    {
        var s = _lbm3;
        if (s?.Actuator is not { } act) { if (s != null) _view3D.SetOverlay(null); return; }
        if (_tabs.SelectedTab != _tab3D && Running3D) return;
        double it = VisualIteration(s);
        var overlay = new Scene3D();
        RotorDrawing.AddTunnelRotor(overlay, act, act.OmegaLattice * it % (2 * Math.PI), ring: false);
        _view3D.SetOverlay(overlay);
    }

    private void On3DTick(object? sender, EventArgs e)
    {
        var s = _lbm3;
        if (s == null) return;
        // знімок великої сітки з відеокарти — сотні МБ: не частіше ніж раз на ~1 с
        var snap = s is GpuLbm3DSolver && _lbm3Ticks % 3 != 0 ? null : s.TakeSnapshot();
        if (snap != null)
        {
            _field3 = snap;
            if (_tabs.SelectedTab == _tab3D) Rebuild3DScene(false);
        }
        if (!_view3D.Animate) UpdateRotorOverlay();
        Update3DInfo();
        if (s.IsUnstable)
        {
            Stop3D();
            MessageBox.Show(this, Lang.T("3D-розрахунок став чисельно нестійким. Оберіть детальнішу сітку або менший кут атаки."),
                            "AeroLab", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Rebuild3DScene(bool resetCamera)
    {
        var s = _lbm3;
        if (s == null) return;
        int ls = _cmb3DLines.SelectedIndex;
        var opts = new Scene3DOptions(
            (Surface3DMode)_cmb3DSurface.SelectedIndex,
            (Slice3DMode)_cmb3DSlice.SelectedIndex,
            _trk3DSlice.Value / 100.0,
            (SliceQuantity)_cmb3DQuantity.SelectedIndex,
            Streams3DOn,
            StreamlineDensity: 12,
            Style: ls switch { 0 => Stream3DStyle.Glow, 1 => Stream3DStyle.Neon, _ => Stream3DStyle.Thin },
            Seeding: (Stream3DSeeding)_cmb3DSeed.SelectedIndex)
        {
            Probes = _probes3.Count > 0 ? _probes3.ToArray() : null,
            BaseCpAt = BaseCpFunc(s),
        };
        _trk3DSlice.Enabled = _cmb3DQuantity.Enabled = _cmb3DSlice.SelectedIndex != 0;
        _cmb3DSeed.Enabled = Streams3DOn;
        _view3D.Caption = Lang.T($"3D-аеротруба LBM D3Q19 ({s.Backend}) · {_lbm3Name} · сітка {s.Nx}×{s.Ny}×{s.Nz} · ітерація {s.Iteration:N0}" +
                          (!opts.Streamlines ? "" : opts.Style == Stream3DStyle.Glow ? " · світлові струмені" : " · колір струменів — швидкість") +
                          (_probes3.Count > 0 ? $" · димових зондів: {_probes3.Count}" : ""));
        var field = _field3;
        if (resetCamera)
        {
            _view3D.SetScene(SceneBuilder3D.Build(s, field, opts, rotorBlades: false), true);
            return;
        }
        // збирання сцени (тиск на поверхні, площина, лінії течії) — у фоні; поки воно йде, нові запити зливаються в один
        if (_scene3Busy) { _scene3Again = true; return; }
        _scene3Busy = true;
        Task.Run(() => SceneBuilder3D.Build(s, field, opts, rotorBlades: false)).ContinueWith(t =>
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke(() =>
            {
                _scene3Busy = false;
                if (t.IsCompletedSuccessfully && ReferenceEquals(_lbm3, s)) _view3D.SetScene(t.Result, false);
                if (_scene3Again) { _scene3Again = false; Rebuild3DScene(false); }
            });
        }, TaskScheduler.Default);
    }

    /// <summary>Розподіл підйомної сили (коефіцієнти за міделем) між передньою й задньою осями.</summary>
    private static (double Front, double Rear)? AxleCoefficients(Lbm3DBase s, Lbm3DSample avg, (Vec3 Front, Vec3 Rear, bool Estimated)? axles)
    {
        if (axles is not { } a || !double.IsFinite(avg.Cm)) return null;
        var gf = s.ToGrid(a.Front);
        var gr = s.ToGrid(a.Rear);
        double yGround = s.Settings.Boundary == LbmBoundary.MovingGround ? 0 : 0.5 * (gf.Y + gr.Y);
        var split = Lbm3DBase.AxleSplit(avg, gf.X, gr.X, yGround);
        return double.IsFinite(split.Front) ? split : null;
    }

    /// <summary>Текст про сили на осях: притиск (або підйом) спереду й ззаду і аеробаланс.</summary>
    private static string AxleText((double Front, double Rear) c, double cl, double qa, bool estimated)
    {
        double ff = c.Front * qa, fr = c.Rear * qa;
        string est = estimated ? " (осі — оцінка: 18 % і 82 % довжини)" : "";
        if (cl < 0)
        {
            string bal = Math.Abs(cl) > 0.02 ? $"; аеробаланс {100 * c.Front / cl:0} % спереду" : "";
            return $"Притиск: передня вісь {-ff:0} Н, задня {-fr:0} Н{bal}{est}";
        }
        // сумарно кузов піднімається, але одна з осей може мати притиск — пишемо знак для кожної окремо
        static string One(double lift) => lift <= 0 ? $"притиск {-lift:0} Н" : $"підйом {lift:0} Н";
        return $"Сумарного притиску немає: передня вісь — {One(ff)}, задня — {One(fr)}{est}";
    }

    private void Update3DInfo()
    {
        var s = _lbm3;
        if (s == null) return;
        if (s.Actuator is { } act)
        {
            _lbl3DInfo.Text = RotorTunnelInfo(s, act);
            return;
        }
        var avg = s.AveragedFull();
        double cd = avg.Cd, cl = avg.Cl, cs = avg.Cs;
        double area = s.FrontalAreaM2, plan = s.PlanformAreaM2;
        double drag = cd * _lbm3Q * area, lift = cl * _lbm3Q * area;
        string re = s.ReynoldsEffective < _lbm3RePhys * 0.99
            ? $"Re фіз = {_lbm3RePhys:0.##E+0} → у LBM {s.ReynoldsEffective:0} (обмеження сітки{(s.WallModelActive ? "; тертя — за законом стінки" : "")})"
            : $"Re = {s.ReynoldsEffective:0}";
        string coeffs = _lbm3Lifting
            ? $"за площею в плані S = {plan:G3} м²: CL = {cl * area / plan:0.000}, CD = {cd * area / plan:0.0000}"
            : $"за міделем A = {area:G3} м²: CD = {cd:0.000}, CL = {cl:0.000}, CS = {cs:0.000}";
        if (++_lbm3Ticks % 10 == 0 || _lbm3Cts is not { IsCancellationRequested: false }) _lbm3St = s.Strouhal().St;
        if (double.IsFinite(_lbm3St)) coeffs += $"; St = {_lbm3St:0.000}";
        string text =
            $"{re}; {s.Backend}; сітка {s.Nx}×{s.Ny}×{s.Nz}, {s.LengthCells:0} клітинок на довжину; ітерація {s.Iteration:N0}, " +
            $"t·U/L = {s.ConvectiveTime:0.0} (усталення ≈ 3–5; для порівняння варіантів ≥ 8)" +
            (s.RotatingWheels > 0 ? $"; колеса обертаються ({s.RotatingWheels})" : "") + "\n" +
            $"Середні коефіцієнти {coeffs}   |   оцінка сил при заданій V: D ≈ {drag:G4} Н, L ≈ {lift:G4} Н" +
            (s.IsUnstable ? "   ⚠ нестійкість" : "");
        if (double.IsFinite(cl) && AxleCoefficients(s, avg, _lbm3Axles) is { } ax)
            text += "\n" + AxleText(ax, cl, _lbm3Q * area, _lbm3Axles!.Value.Estimated);
        if (BaseCompareText(s, avg) is { } cmp) text += "\n" + cmp;
        _lbl3DInfo.Text = text;
    }

    /// <summary>BEMT при еквівалентній швидкості вільного потоку V' (кеш: перераховується, коли V' помітно зміниться).</summary>
    private RotorResult? BemtAt(ActuatorLine act, double v)
    {
        if (!double.IsFinite(v) || v <= 0) return null;
        if (_lbm3BemtAtV is { } c && Math.Abs(c.Point.V - v) < 1e-3 * act.Spec.Velocity) return c;
        _lbm3BemtAtV = Bemt.Analyze(act.Spec.Rotor, _lbm3Fluid, v, act.Spec.Rpm, act.Spec.Airfoils);
        return _lbm3BemtAtV;
    }

    /// <summary>Підсумок ротора в трубі: сирі величини, поправка на блокаж і порівняння з BEMT.</summary>
    private string RotorTunnelInfo(Lbm3DBase s, ActuatorLine act)
    {
        static string Pct(double a, double b) => b != 0 && double.IsFinite(a / b) ? $"{100 * (a / b - 1):+0.0;-0.0;0.0} %" : "—";
        bool prop = act.Spec.IsPropeller;
        string head = $"Ротор у трубі — лінії сил лопатей ({s.Backend}); сітка {s.Nx}×{s.Ny}×{s.Nz}, D = {s.LengthCells:0} клітинок; " +
                      $"ітерація {s.Iteration:N0}, обертів {act.Revolutions(s.Iteration):0.0}, t·V/D = {s.ConvectiveTime:0.0} (усталення ≈ 3–4)" +
                      (s.IsUnstable ? "   ⚠ нестійкість" : "");
        if (act.History.Count == 0) return head;
        var p = act.Result();
        var pc = act.Result(blockageCorrected: true);
        var b = BemtAt(act, pc.V)?.Point;
        // опір гондоли не показуємо: при Re решітки ~10³ тертя на ній у десятки разів більше за реальне
        // (як і в справжніх трубах, тяга гвинта — без опору його кріплення)
        string raw = prop
            ? $"У трубі при V = {p.V:G3} м/с: тяга T = {p.Thrust:0} Н, потужність P = {p.Power / 1000:0.0} кВт, ККД η = {p.Efficiency:0.000}, " +
              $"CT = {p.CT:0.0000}, CP = {p.CP:0.0000}, J = {p.AdvanceOrTsr:0.000}"
            : $"У трубі при V = {p.V:G3} м/с: потужність P = {p.Power / 1000:0.00} кВт, Cp = {p.CP:0.000}, тяга на башту T = {p.Thrust:0} Н, " +
              $"λ = {p.AdvanceOrTsr:0.00}";
        string cor = $"Поправка на стінки (диск займає {act.Spec.BlockageRatio:P1} перерізу): еквівалентний вільний потік V' = {pc.V:0.00} м/с → " +
                     (prop ? $"η = {pc.Efficiency:0.000}, J = {pc.AdvanceOrTsr:0.000}" : $"Cp = {pc.CP:0.000}, λ = {pc.AdvanceOrTsr:0.00}");
        string cmp = b == null ? "" : prop
            ? $"BEMT при V': T = {b.Thrust:0} Н, P = {b.Power / 1000:0.0} кВт, η = {b.Efficiency:0.000}  →  труба: тяга {Pct(pc.Thrust, b.Thrust)}, " +
              $"потужність {Pct(pc.Power, b.Power)}, ККД {Pct(pc.Efficiency, b.Efficiency)}"
            : $"BEMT при V': P = {b.Power / 1000:0.00} кВт, Cp = {b.CP:0.000}, T = {b.Thrust:0} Н  →  труба: потужність {Pct(pc.Power, b.Power)}, " +
              $"тяга {Pct(pc.Thrust, b.Thrust)}";
        return $"{head}\n{raw}\n{cor}\n{cmp}";
    }
}
