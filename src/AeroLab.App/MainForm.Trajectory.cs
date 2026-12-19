using System.Text;
using AeroLab.App.Controls;
using AeroLab.App.Rendering;
using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Solvers;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Вкладка «Траєкторія»: політ м'яча, снаряда, тіла з розрахованими CD/CL, парашутиста.</summary>
public sealed partial class MainForm
{
    private TabPage _tabTraj = null!;
    private ComboBox _tKind = null!, _tSpinType = null!;
    private NumericUpDown _tMass = null!, _tDiam = null!, _tCdA = null!, _tClA = null!, _tSpin = null!;
    private NumericUpDown _tSpeed = null!, _tAngle = null!, _tH0 = null!, _tWindX = null!, _tWindZ = null!;
    private NumericUpDown _tCanopy = null!, _tCanopyCd = null!, _tDeploy = null!, _tFreeCdA = null!;
    private CheckBox _tIsa = null!;
    private Button _tRun = null!;
    private Label _tInfo = null!;
    private Viewport3D _tView = null!;
    private LineChart _tChart = null!;
    private ComboBox _tMode = null!;
    private TrajectoryResult? _traj;

    private static readonly string[] TrajKinds =
    {
        "Футбольний м'яч", "Тенісний м'яч", "М'яч для гольфу", "Бейсбольний м'яч", "Ядро (гладка сфера)",
        "Поточна геометрія (CD, CL з розрахунку)", "Парашутист", "Користувацький (CD·A, CL·A)",
    };

    private TabPage BuildTrajectoryTab()
    {
        var (tab, side, main) = ToolTab("Траєкторія");
        _tabTraj = tab;
        var g = AddGroup(side, "Об'єкт");
        _tKind = Combo(S(150), TrajKinds);
        AddRow(g, "Тип", _tKind);
        AddRow(g, "Маса, кг", _tMass = Num(0.001m, 100000, 0.43m, 3, 0.1m));
        AddRow(g, "Діаметр, м", _tDiam = Num(0.001m, 10, 0.22m, 4, 0.01m));
        AddRow(g, "CD·A, м²", _tCdA = Num(0, 1000, 0.1m, 4, 0.01m));
        AddRow(g, "CL·A, м²", _tClA = Num(-1000, 1000, 0, 4, 0.01m));
        AddRow(g, "Обертання, об/хв", _tSpin = Num(0, 20000, 0, 0, 100));
        _tSpinType = Combo(S(150), "Нижнє (backspin)", "Верхнє (topspin)", "Бічне вправо", "Бічне вліво");
        AddRow(g, "Напрям обертання", _tSpinType);

        var l = AddGroup(side, "Запуск і атмосфера");
        AddRow(l, "Швидкість, м/с", _tSpeed = Num(0, 3000, 25, 2, 1));
        AddRow(l, "Кут до горизонту, °", _tAngle = Num(-90, 90, 20, 1, 1));
        AddRow(l, "Початкова висота, м", _tH0 = Num(0, 40000, 0, 1, 1));
        AddRow(l, "Вітер попутний (+), м/с", _tWindX = Num(-100, 100, 0, 1, 1));
        AddRow(l, "Вітер боковий, м/с", _tWindZ = Num(-100, 100, 0, 1, 1));
        _tIsa = new ThemedCheck { Text = "Густина повітря за висотою (МСА)", AutoSize = true, Checked = true };
        AddFull(l, _tIsa);

        var p = AddGroup(side, "Парашут");
        AddRow(p, "Площа купола, м²", _tCanopy = Num(1, 1000, 30, 1, 1));
        AddRow(p, "CD купола", _tCanopyCd = Num(0.1m, 3, 1.3m, 2, 0.05m));
        AddRow(p, "Висота розкриття, м", _tDeploy = Num(-1, 40000, 1000, 0, 100));
        AddRow(p, "CD·A у вільному падінні, м²", _tFreeCdA = Num(0.01m, 10, 0.45m, 3, 0.05m));

        _tRun = Btn("▶ Розрахувати траєкторію", S(300));
        Primary(_tRun);
        var r = AddGroup(side, "Результат");
        AddFull(r, _tRun);
        AddFull(r, _tInfo = InfoLabel("Середовище (густина, в'язкість) береться з розділу «2. Потік»."));

        _tView = new Viewport3D { Dock = DockStyle.Fill };
        (_tChart, _tMode, var host) = ChartWithModes("Висота y(x) і політ без опору", "Швидкість V(t)", "Бічний знос z(x)",
                                                     "Перевантаження від аеродинаміки, g", "Коефіцієнт опору CD (t)");
        main.Controls.Add(ViewAndChart(_tView, host, 0.5));

        _tKind.SelectedIndexChanged += (_, _) => ApplyTrajectoryPreset();
        _tMode.SelectedIndexChanged += (_, _) => UpdateTrajectoryChart();
        _tRun.Click += async (_, _) => await RunTrajectoryAsync();
        ApplyTrajectoryPreset();
        return tab;
    }

    private void ApplyTrajectoryPreset()
    {
        int k = _tKind.SelectedIndex;
        void Set(decimal m, decimal d, decimal v, decimal ang, decimal h0, decimal spin)
        {
            _tMass.Value = m; _tDiam.Value = d; _tSpeed.Value = v; _tAngle.Value = ang; _tH0.Value = h0; _tSpin.Value = spin;
        }
        switch (k)
        {
            case 0: Set(0.43m, 0.22m, 25, 20, 0, 0); break;
            case 1: Set(0.057m, 0.067m, 40, 6, 2.5m, 0); break;
            case 2: Set(0.0459m, 0.0427m, 70, 12, 0, 3000); _tSpinType.SelectedIndex = 0; break;
            case 3: Set(0.145m, 0.074m, 45, 30, 1, 1800); _tSpinType.SelectedIndex = 0; break;
            case 4: Set(7.26m, 0.12m, 14, 40, 2.1m, 0); break;
            case 5: Set(1, 0.1m, Math.Min(_numVelocity.Value, 3000), 10, 0, 0); break;
            case 6: Set(80, 0.5m, 50, 0, 3000, 0); break;
            default: Set(1, 0.1m, 30, 30, 0, 0); break;
        }
        bool sphere = k <= 4, chute = k == 6;
        _tDiam.Enabled = _tSpin.Enabled = _tSpinType.Enabled = sphere;
        _tCdA.Enabled = _tClA.Enabled = k == 7;
        _tCanopy.Enabled = _tCanopyCd.Enabled = _tDeploy.Enabled = _tFreeCdA.Enabled = chute;
    }

    private TrajectorySettings ReadTrajectory()
    {
        int k = _tKind.SelectedIndex;
        var kind = k <= 4 ? ProjectileKind.Sphere : k == 6 ? ProjectileKind.Parachute : ProjectileKind.CustomBody;
        var drag = k switch
        {
            0 => new SphereDragModel(1.6e5, 0.2),        // футбольний м'яч зі швами
            1 => new SphereDragModel(ConstantCd: 0.55),   // ворсистий тенісний м'яч
            2 => new SphereDragModel(4.5e4, 0.23),        // лунки зсувають кризу опору
            3 => new SphereDragModel(1.5e5, 0.3),         // шви бейсбольного м'яча
            _ => SphereDragModel.Smooth,
        };
        double cda = D(_tCdA), cla = D(_tClA);
        if (k == 5)
        {
            var body = BuildBody();
            var res = _result ?? AeroAnalyzer.Analyze(body, ReadFlow(), ReadSettings());
            double sref = res.Chord * res.Span;
            cda = res.CD3D * sref;
            cla = res.CL3D * sref;
            _tCdA.Value = (decimal)Math.Clamp(cda, 0, 1000);
            _tClA.Value = (decimal)Math.Clamp(cla, -1000, 1000);
        }
        var axis = _tSpinType.SelectedIndex switch
        {
            0 => new Vec3(0, 0, 1), 1 => new Vec3(0, 0, -1), 2 => new Vec3(0, -1, 0), _ => new Vec3(0, 1, 0),
        };
        var fluid = ReadFluid();
        bool air = _cmbFluid.SelectedIndex <= 1;
        return new TrajectorySettings
        {
            Kind = kind, Mass = D(_tMass), Diameter = D(_tDiam), Drag = drag, SpinRpm = D(_tSpin), SpinAxis = axis,
            Speed = D(_tSpeed), ElevationDeg = D(_tAngle), Height0 = D(_tH0), Wind = new Vec3(D(_tWindX), 0, D(_tWindZ)),
            StandardAtmosphere = air && _tIsa.Checked, BaseAltitude = _cmbFluid.SelectedIndex == 1 ? D(_numAltitude) : 0,
            Fluid = fluid, CdA = cda, ClA = cla, FreeFallCdA = D(_tFreeCdA), CanopyArea = D(_tCanopy),
            CanopyCd = D(_tCanopyCd), DeployHeight = D(_tDeploy),
        };
    }

    private async Task RunTrajectoryAsync()
    {
        try
        {
            var s = ReadTrajectory();
            _tRun.Enabled = false;
            _status.Text = "Інтегрування траєкторії (Рунге–Кутта 4)…";
            _traj = await Task.Run(() => TrajectorySolver.Simulate(s));
            ShowTrajectory();
            UpdateReport();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _tRun.Enabled = true; }
    }

    private void ShowTrajectory()
    {
        var t = _traj;
        if (t == null) return;
        var sb = new StringBuilder();
        sb.AppendLine($"Дальність: {t.Range:G5} м (без опору {t.VacuumRange:G5} м)");
        sb.AppendLine($"Макс. висота: {t.MaxHeight:G5} м (без опору {t.VacuumMaxHeight:G5} м)");
        sb.AppendLine($"Час польоту: {t.FlightTime:G4} с;  бічний знос: {t.Drift:G4} м");
        sb.AppendLine($"Швидкість удару: {t.ImpactSpeed:G4} м/с ({t.ImpactSpeed * 3.6:0} км/год), кут {t.ImpactAngleDeg:0.#}°");
        sb.AppendLine($"Макс. швидкість: {t.MaxSpeed:G4} м/с;  усталена швидкість падіння: {t.TerminalVelocity:G4} м/с");
        sb.AppendLine($"На старті: Re = {t.LaunchReynolds:0.##E+0}, CD = {t.LaunchCd:0.###}" + (t.LaunchCl > 0 ? $", CL = {t.LaunchCl:0.###}" : ""));
        sb.AppendLine($"Макс. аеродинамічне перевантаження: {t.MaxAccelG:0.00} g");
        foreach (var n in t.Notes) sb.AppendLine("• " + n);
        _tInfo.Text = sb.ToString();
        _tView.Caption = $"Траєкторія: {_tKind.Text} · колір — швидкість, сіра — без опору повітря";
        _tView.SetScene(BuildTrajectoryScene(t), true);
        UpdateTrajectoryChart();
        _status.Text = $"Траєкторія: дальність {t.Range:G4} м, висота {t.MaxHeight:G4} м, час {t.FlightTime:G4} с";
    }

    private static Scene3D BuildTrajectoryScene(TrajectoryResult t)
    {
        var scene = new Scene3D();
        var pts = t.Points.Select(p => p.P).ToList();
        var all = pts.Concat(t.Vacuum.Select(p => p.P)).ToList();
        var min = all.Aggregate(Vec3.Min);
        var max = all.Aggregate(Vec3.Max);
        double ext = Math.Max(Math.Max(max.X - min.X, max.Y - min.Y), Math.Max(max.Z - min.Z, 1));
        min = new Vec3(min.X - 0.1 * ext, 0, Math.Min(min.Z, -0.15 * ext));
        max = new Vec3(max.X + 0.1 * ext, max.Y, Math.Max(max.Z, 0.15 * ext));
        double vmax = Math.Max(t.Points.Max(p => p.V.Length), 1e-6);
        var lut = ColorMaps.Turbo;
        var colors = t.Points.Select(p => ColorMaps.Lookup(lut, p.V.Length, 0, vmax)).ToArray();
        scene.Lines.Add(new Line3(pts.ToArray(), colors));
        scene.Lines.Add(new Line3(t.Vacuum.Select(p => p.P).ToArray(), new[] { Color.FromArgb(150, 150, 160).ToArgb() }));
        // тінь на землі
        scene.Lines.Add(new Line3(pts.Select(p => new Vec3(p.X, 0.002 * ext, p.Z)).ToArray(), new[] { Color.FromArgb(70, 75, 90).ToArgb() }));
        // земля
        int ground = Color.FromArgb(38, 52, 40).ToArgb(), grid = Color.FromArgb(62, 80, 64).ToArgb();
        scene.Triangles.Add(new Tri3 { A = new(min.X, 0, min.Z), B = new(max.X, 0, min.Z), C = new(max.X, 0, max.Z), Color = ground });
        scene.Triangles.Add(new Tri3 { A = new(min.X, 0, min.Z), B = new(max.X, 0, max.Z), C = new(min.X, 0, max.Z), Color = ground });
        double step = NiceGrid(ext / 8);
        for (double x = Math.Ceiling(min.X / step) * step; x <= max.X; x += step)
            scene.Lines.Add(new Line3(new[] { new Vec3(x, 0.001 * ext, min.Z), new Vec3(x, 0.001 * ext, max.Z) }, new[] { grid }));
        for (double z = Math.Ceiling(min.Z / step) * step; z <= max.Z; z += step)
            scene.Lines.Add(new Line3(new[] { new Vec3(min.X, 0.001 * ext, z), new Vec3(max.X, 0.001 * ext, z) }, new[] { grid }));
        // точка падіння
        var land = pts[^1];
        int mark = Color.FromArgb(255, 90, 90).ToArgb();
        double m = 0.03 * ext;
        scene.Lines.Add(new Line3(new[] { land + new Vec3(-m, 0, -m), land + new Vec3(m, 0, m) }, new[] { mark }));
        scene.Lines.Add(new Line3(new[] { land + new Vec3(-m, 0, m), land + new Vec3(m, 0, -m) }, new[] { mark }));
        scene.Lines.Add(new Line3(new[] { pts[0], new Vec3(pts[0].X, 0, pts[0].Z) }, new[] { mark }));
        scene.Min = min;
        scene.Max = max;
        scene.ColorBarLut = lut;
        scene.ColorMin = 0;
        scene.ColorMax = vmax;
        scene.ColorBarLabel = "V, м/с";
        return scene;
    }

    private static double NiceGrid(double raw)
    {
        double p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-9))));
        double f = raw / p;
        return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
    }

    private void UpdateTrajectoryChart()
    {
        var t = _traj;
        if (t == null) { _tChart.Clear(); return; }
        var pts = t.Points;
        string title = $"Траєкторія: {_tKind.Text}";
        var x = pts.Select(p => Math.Sqrt(p.P.X * p.P.X + p.P.Z * p.P.Z)).ToArray();
        var time = pts.Select(p => p.T).ToArray();
        switch (_tMode.SelectedIndex)
        {
            case 0:
                _tChart.SetData(title, "відстань, м", "висота, м", false,
                    new ChartSeries("З опором повітря", x, pts.Select(p => p.P.Y).ToArray(), Blue),
                    new ChartSeries("Без опору", t.Vacuum.Select(p => p.P.X).ToArray(), t.Vacuum.Select(p => p.P.Y).ToArray(), Color.Gray));
                break;
            case 1:
                _tChart.SetData(title, "t, с", "V, м/с", false,
                    new ChartSeries("|V|", time, pts.Select(p => p.V.Length).ToArray(), Red),
                    new ChartSeries("Без опору", t.Vacuum.Select(p => p.T).ToArray(), t.Vacuum.Select(p => p.V.Length).ToArray(), Color.Gray));
                break;
            case 2:
                _tChart.SetData(title, "x, м", "z, м", false, new ChartSeries("Бічний знос", pts.Select(p => p.P.X).ToArray(),
                                                                                pts.Select(p => p.P.Z).ToArray(), Green));
                break;
            case 3:
                _tChart.SetData(title, "t, с", "g", false, new ChartSeries("Аеродинамічне перевантаження", time,
                                                                         pts.Select(p => p.AccelG).ToArray(), Orange));
                break;
            default:
                _tChart.SetData(title, "t, с", _tKind.SelectedIndex <= 4 ? "CD" : "CD·A, м²", false,
                    new ChartSeries("Опір", time, pts.Select(p => p.Cd).ToArray(), Blue));
                break;
        }
    }
}
