using System.Text;
using AeroLab.App.Controls;
using AeroLab.App.Rendering;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Вкладка «Крило 3D (VLM)»: метод вихрової решітки для трапецієподібного крила.</summary>
public sealed partial class MainForm
{
    private TabPage _tabWing = null!;
    private NumericUpDown _wSpan = null!, _wRoot = null!, _wTaper = null!, _wSweep = null!, _wDihedral = null!, _wTwist = null!;
    private NumericUpDown _wNs = null!, _wNc = null!;
    private TextBox _wNaca = null!;
    private Button _wRun = null!, _wFromGeom = null!;
    private Label _wInfo = null!;
    private Viewport3D _wView = null!;
    private LineChart _wChart = null!;
    private ComboBox _wMode = null!;
    private VlmResult? _vlm;

    private TabPage BuildWingTab()
    {
        var (tab, side, main) = ToolTab("Крило 3D (VLM)");
        _tabWing = tab;
        var g = AddGroup(side, "Геометрія крила");
        AddRow(g, "Розмах b, м", _wSpan = Num(0.1m, 200, 10, 2, 0.5m));
        AddRow(g, "Коренева хорда, м", _wRoot = Num(0.01m, 50, 1.6m, 3, 0.1m));
        AddRow(g, "Звуження c_к/c_0", _wTaper = Num(0.05m, 1.5m, 0.5m, 2, 0.05m));
        AddRow(g, "Стрілоподібність ¼, °", _wSweep = Num(-45, 70, 0, 1, 5));
        AddRow(g, "Поперечне V, °", _wDihedral = Num(-20, 20, 3, 1, 1));
        AddRow(g, "Закрутка законцовки, °", _wTwist = Num(-15, 15, -2, 1, 0.5m));
        AddRow(g, "Профіль NACA", _wNaca = new ThemedTextBox { Text = "2412" });
        AddRow(g, "Панелей по розмаху", _wNs = Num(8, 120, 40, 0, 4));
        AddRow(g, "Панелей по хорді", _wNc = Num(1, 20, 6, 0, 1));
        _wFromGeom = Btn("З розділу «Геометрія»", S(300));
        AddFull(g, _wFromGeom);
        _wRun = Btn("▶ Розрахувати крило", S(300));
        Primary(_wRun);
        AddFull(g, _wRun);
        var r = AddGroup(side, "Результат");
        _wInfo = InfoLabel("Швидкість, середовище та кут атаки беруться з розділу «2. Потік», діапазон α для поляри — з розділу «3».");
        AddFull(r, _wInfo);

        _wView = new Viewport3D { Dock = DockStyle.Fill };
        (_wChart, _wMode, var host) = ChartWithModes(
            "Навантаження по розмаху c·cl / (c_сер·CL)", "cl секцій і cl_max профілю", "CL(α) крила",
            "Поляра крила CL(CD)", "Опір CDi і CDp від α", "Якість L/D(α)");
        main.Controls.Add(ViewAndChart(_wView, host, 0.48));
        _wRun.Click += async (_, _) => await RunWingAsync();
        _wFromGeom.Click += (_, _) =>
        {
            _wSpan.Value = Math.Clamp(_numSpan.Value, _wSpan.Minimum, _wSpan.Maximum);
            _wRoot.Value = Math.Clamp(_numLength.Value, _wRoot.Minimum, _wRoot.Maximum);
            if (Kind == ShapeKind.Naca4) _wNaca.Text = _txtNaca.Text;
        };
        _wMode.SelectedIndexChanged += (_, _) => UpdateWingChart();
        return tab;
    }

    private WingGeometry ReadWing() => new()
    {
        Span = D(_wSpan), RootChord = D(_wRoot), TaperRatio = D(_wTaper), SweepDeg = D(_wSweep),
        DihedralDeg = D(_wDihedral), TwistTipDeg = D(_wTwist), Naca = _wNaca.Text.Trim(),
        SpanPanels = (int)_wNs.Value, ChordPanels = (int)_wNc.Value,
    };

    private async Task RunWingAsync()
    {
        try
        {
            var wing = ReadWing();
            ShapeFactory.Naca4(wing.Naca, 1, 40); // перевірка коду
            var flow = ReadFlow();
            var tr = ReadSettings().Transition;
            double a0 = D(_numAlphaFrom), a1 = D(_numAlphaTo), da = D(_numAlphaStep);
            _wRun.Enabled = false;
            _status.Text = "VLM: таблиця профілю та розв'язок решітки…";
            _vlm = await Task.Run(() => VortexLattice.Analyze(wing, flow, tr, a0, a1, da));
            ShowWing();
            UpdateReport();
            _status.Text = $"Крило: CL = {_vlm.CL:0.000}, CD = {_vlm.CD:0.0000}, e = {_vlm.Oswald:0.000}, L = {_vlm.Lift:G4} Н";
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _wRun.Enabled = true; }
    }

    private void ShowWing()
    {
        var v = _vlm;
        if (v == null) return;
        var w = v.Wing;
        var sb = new StringBuilder();
        sb.AppendLine($"S = {w.Area:G4} м², λ = {w.AspectRatio:0.00}, САХ = {w.Mac:G4} м, Re(САХ) = {v.Reynolds:0.##E+0}");
        sb.AppendLine($"α = {v.AlphaDeg:0.##}°:  CL = {v.CL:0.0000},  CD = {v.CD:0.00000}");
        sb.AppendLine($"   індуктивний CDi = {v.CDi:0.00000}, профільний CDp = {v.CDp:0.00000}");
        sb.AppendLine($"   L/D = {v.LiftToDrag:0.0},  CM(¼ САХ) = {v.CM:0.0000}");
        sb.AppendLine($"Коеф. Освальда e = {v.Oswald:0.000};  CLα = {v.LiftSlope:0.000} 1/рад;  α₀ = {v.ZeroLiftAlpha:0.00}°");
        sb.AppendLine($"Фокус (нейтральна точка): {v.NeutralPointMac * 100:0.0}% САХ");
        sb.AppendLine($"Початок зриву: α = {v.AlphaStall:0.0}°, CLmax ≈ {v.CLMax:0.00} (cl_max профілю {v.SectionClMax:0.00})");
        sb.AppendLine($"Сили: L = {v.Lift:G5} Н,  D = {v.Drag:G5} Н (з них індуктивний {v.InducedDrag:G4} Н)");
        foreach (var warn in v.Warnings) sb.AppendLine("• " + warn);
        _wInfo.Text = sb.ToString();
        _wView.Caption = $"VLM: {w.Naca}, b = {w.Span:G4} м, α = {v.AlphaDeg:0.##}° · колір — перепад тиску ΔCp";
        _wView.SetScene(BuildWingScene(v), true);
        UpdateWingChart();
    }

    private static Scene3D BuildWingScene(VlmResult v)
    {
        var scene = new Scene3D();
        static Vec3 A(Vec3 p) => new(p.X, p.Z, p.Y); // аеро-осі → осі застосунку (X — потік, Y — вгору, Z — розмах)
        double max = Math.Max(1e-6, v.PanelDeltaCp.Max());
        var lut = ColorMaps.Turbo;
        int edge = Color.FromArgb(40, 40, 50).ToArgb();
        for (int i = 0; i < v.Panels.Length; i++)
        {
            var p = v.Panels[i];
            int c = ColorMaps.Lookup(lut, v.PanelDeltaCp[i], 0, max);
            scene.Triangles.Add(new Tri3 { A = A(p.C00), B = A(p.C10), C = A(p.C11), Color = c, Lit = true });
            scene.Triangles.Add(new Tri3 { A = A(p.C00), B = A(p.C11), C = A(p.C01), Color = c, Lit = true });
            scene.Lines.Add(new Line3(new[] { A(p.C00), A(p.C10), A(p.C11), A(p.C01), A(p.C00) }, new[] { edge }));
        }
        // кінцеві вихори та напрям потоку
        var w = v.Wing;
        int vortex = Color.FromArgb(230, 230, 240).ToArgb();
        foreach (double side in new[] { -1.0, 1.0 })
        {
            double y = side * w.Span / 2;
            var te = new Vec3(w.LeadingEdgeX(w.Span / 2) + w.TipChord, y, w.ZAt(w.Span / 2));
            var pts = new List<Vec3>();
            for (int k = 0; k <= 60; k++)
            {
                double t = k / 60.0 * 0.8 * w.Span, r = 0.012 * w.Span * Math.Min(1, t / (0.15 * w.Span));
                double ph = t / (0.025 * w.Span) * side;
                pts.Add(A(new Vec3(te.X + t, y - side * 0.015 * w.Span + r * Math.Cos(ph), te.Z + r * Math.Sin(ph))));
            }
            scene.Lines.Add(new Line3(pts.ToArray(), new[] { vortex }));
        }
        double x0 = -0.8 * w.RootChord;
        int arrow = Color.FromArgb(120, 200, 255).ToArgb();
        for (int k = -2; k <= 2; k++)
        {
            double z = k * w.Span / 5;
            scene.Lines.Add(new Line3(new[] { A(new Vec3(x0 - 0.6 * w.RootChord, z, -0.3 * w.RootChord)), A(new Vec3(x0, z, -0.3 * w.RootChord)) },
                                      new[] { arrow }));
        }
        var all = v.Panels.SelectMany(p => new[] { A(p.C00), A(p.C11) }).ToList();
        var min = all.Aggregate(Vec3.Min);
        var mx = all.Aggregate(Vec3.Max);
        scene.Min = min - new Vec3(w.RootChord, 0.2 * w.Span, 0);
        scene.Max = mx + new Vec3(1.2 * w.Span * 0.5, 0.2 * w.Span, 0);
        scene.ColorBarLut = lut;
        scene.ColorMin = 0;
        scene.ColorMax = max;
        scene.ColorBarLabel = "ΔCp";
        return scene;
    }

    private void UpdateWingChart()
    {
        var v = _vlm;
        if (v == null) { _wChart.Clear(); return; }
        var eta = v.StripEta;
        string t = $"Крило {v.Wing.Naca}: b = {v.Wing.Span:G4} м, λ = {v.Wing.AspectRatio:0.0}, α = {v.AlphaDeg:0.##}°";
        var pa = v.Polar.Select(p => p.AlphaDeg).ToArray();
        switch (_wMode.SelectedIndex)
        {
            case 0:
            {
                double cAvg = v.Wing.Area / v.Wing.Span;
                var load = eta.Select((_, i) => v.StripChord[i] * v.StripCl[i] / (cAvg * v.CL)).ToArray();
                var ell = eta.Select(e => 4 / Math.PI * Math.Sqrt(Math.Max(0, 1 - e * e))).ToArray();
                _wChart.SetData(t, "y / (b/2)", "c·cl / (c_сер·CL)", false,
                    new ChartSeries("VLM", eta, load, Blue, true), new ChartSeries("Еліптичний розподіл", eta, ell, Color.Gray));
                break;
            }
            case 1:
                _wChart.SetData(t, "y / (b/2)", "cl", false,
                    new ChartSeries("cl секції", eta, v.StripCl, Blue, true),
                    new ChartSeries("cl_max профілю", new[] { -1.0, 1.0 }, new[] { v.SectionClMax, v.SectionClMax }, Red));
                break;
            case 2:
                _wChart.SetData(t, "α, °", "CL", false, new ChartSeries("CL крила", pa, v.Polar.Select(p => p.CL).ToArray(), Blue, true),
                    new ChartSeries("CLmax (критична секція)", new[] { pa.FirstOrDefault(), pa.LastOrDefault() },
                                    new[] { v.CLMax, v.CLMax }, Red));
                break;
            case 3:
                _wChart.SetData(t, "CD", "CL", false,
                    new ChartSeries("CL(CD)", v.Polar.Select(p => p.CD).ToArray(), v.Polar.Select(p => p.CL).ToArray(), Green, true));
                break;
            case 4:
                _wChart.SetData(t, "α, °", "CD", false,
                    new ChartSeries("CDi (індуктивний)", pa, v.Polar.Select(p => p.CDi).ToArray(), Orange, true),
                    new ChartSeries("CDp (профільний)", pa, v.Polar.Select(p => p.CDp).ToArray(), Green, true),
                    new ChartSeries("CD", pa, v.Polar.Select(p => p.CD).ToArray(), Red, true));
                break;
            default:
                _wChart.SetData(t, "α, °", "L / D", false, new ChartSeries("L/D", pa, v.Polar.Select(p => p.LiftToDrag).ToArray(), Orange, true));
                break;
        }
    }
}
