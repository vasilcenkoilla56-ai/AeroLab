using System.Text;
using AeroLab.App.Controls;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Вкладка «Оптимізація»: пошук профілю NACA 4 з найкращою якістю або CLmax.</summary>
public sealed partial class MainForm
{
    private TabPage _tabOpt = null!;
    private ComboBox _oGoal = null!;
    private NumericUpDown _oCl = null!, _oRe = null!, _oMach = null!, _oTmin = null!, _oTmax = null!, _oMmax = null!, _oEvals = null!;
    private TextBox _oStart = null!;
    private Button _oRun = null!, _oStop = null!, _oApply = null!, _oReFromFlow = null!;
    private Label _oInfo = null!;
    private LineChart _oShapes = null!, _oConv = null!;
    private OptimizerResult? _opt;
    private CancellationTokenSource? _oCts;

    private TabPage BuildOptimizeTab()
    {
        var (tab, side, main) = ToolTab("Оптимізація профілю");
        _tabOpt = tab;
        var g = AddGroup(side, "Мета й обмеження");
        _oGoal = Combo(S(150), "Макс. L/D при заданому CL", "Макс. L/D у діапазоні CL ± 0.3", "Макс. CLmax");
        AddRow(g, "Ціль", _oGoal);
        AddRow(g, "Робочий CL", _oCl = Num(-0.5m, 2, 0.5m, 3, 0.05m));
        AddRow(g, "Число Рейнольдса", _oRe = Num(10_000, 100_000_000, 1_000_000, 0, 100_000));
        _oReFromFlow = Btn("Re з розділів «Геометрія» і «Потік»", S(300));
        AddFull(g, _oReFromFlow);
        AddRow(g, "Число Маха", _oMach = Num(0, 0.7m, 0, 2, 0.05m));
        AddRow(g, "Мін. товщина, %", _oTmin = Num(4, 30, 10, 1, 1));
        AddRow(g, "Макс. товщина, %", _oTmax = Num(5, 40, 20, 1, 1));
        AddRow(g, "Макс. кривизна, %", _oMmax = Num(0, 9, 7, 1, 0.5m));
        AddRow(g, "Початковий профіль NACA", _oStart = new ThemedTextBox { Text = "2412" });
        AddRow(g, "Макс. оцінок", _oEvals = Num(20, 1000, 120, 0, 10));
        _oRun = Btn("▶ Оптимізувати");
        Primary(_oRun);
        _oStop = Btn("■ Стоп");
        _oStop.Enabled = false;
        AddFull(g, Buttons(_oRun, _oStop));
        _oApply = Btn("Застосувати код до геометрії", S(300));
        _oApply.Enabled = false;
        AddFull(g, _oApply);
        var r = AddGroup(side, "Результат");
        AddFull(r, _oInfo = InfoLabel("Профіль шукається в сімействі NACA 4 (кривизна m, її положення p, товщина t) методом Нелдера–Міда; " +
                                      "кожна оцінка — панельний метод з примежовим шаром."));

        _oShapes = new LineChart { Dock = DockStyle.Fill, EmptyText = "Тут з'являться форми профілів." };
        _oConv = new LineChart { Dock = DockStyle.Fill, EmptyText = "Тут з'явиться збіжність оптимізації." };
        main.Controls.Add(ViewAndChart(_oShapes, _oConv, 0.5));

        _oReFromFlow.Click += (_, _) => SafeRun(() =>
        {
            var flow = ReadFlow();
            double re = flow.Reynolds((double)_numLength.Value * (double)_numScale.Value);
            _oRe.Value = Math.Clamp((decimal)Math.Round(re), _oRe.Minimum, _oRe.Maximum);
            _oMach.Value = Math.Clamp((decimal)Math.Round(flow.Mach, 2), _oMach.Minimum, _oMach.Maximum);
        });
        _oGoal.SelectedIndexChanged += (_, _) => _oCl.Enabled = _oGoal.SelectedIndex != 2;
        _oRun.Click += async (_, _) => await RunOptimizeAsync();
        _oStop.Click += (_, _) => _oCts?.Cancel();
        _oApply.Click += (_, _) => SafeRun(() =>
        {
            if (_opt == null || _opt.BestCode.Length != 4) return;
            _cmbShape.SelectedIndex = (int)ShapeKind.Naca4;
            _txtNaca.Text = _opt.BestCode;
            ApplyGeometry();
            _status.Text = $"Геометрію оновлено: NACA {_opt.BestCode}";
        });
        return tab;
    }

    private async Task RunOptimizeAsync()
    {
        try
        {
            string code = _oStart.Text.Trim();
            ShapeFactory.Naca4(code, 1, 40);
            var start = new AirfoilDesign((code[0] - '0') / 100.0, Math.Max((code[1] - '0') / 10.0, 0.4), int.Parse(code[2..]) / 100.0);
            if (_oTmax.Value <= _oTmin.Value) throw new ArgumentException("Максимальна товщина має бути більшою за мінімальну.");
            var s = new OptimizerSettings
            {
                Goal = (AirfoilGoal)_oGoal.SelectedIndex, TargetCl = D(_oCl), Reynolds = D(_oRe), Mach = D(_oMach),
                MinThickness = D(_oTmin) / 100, MaxThickness = D(_oTmax) / 100, MaxCamber = D(_oMmax) / 100,
                Transition = ReadSettings().Transition, MaxEvaluations = (int)_oEvals.Value,
            };
            _oRun.Enabled = false;
            _oStop.Enabled = true;
            _oApply.Enabled = false;
            _oCts = new CancellationTokenSource();
            var ct = _oCts.Token;
            var steps = new List<OptimizerStep>();
            var progress = new Progress<OptimizerStep>(st =>
            {
                steps.Add(st);
                _status.Text = $"Оптимізація: оцінка {st.Evaluation}, поточне {st.Objective:0.###}, найкраще {st.Best:0.###} ({st.Design.Describe()})";
                if (steps.Count % 4 == 0) DrawConvergence(steps);
            });
            _opt = await Task.Run(() => AirfoilOptimizer.Optimize(s, start, progress, ct), ct);
            DrawConvergence(_opt.History);
            ShowOptimization(code);
        }
        catch (OperationCanceledException) { _status.Text = "Оптимізацію зупинено."; }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _oRun.Enabled = true;
            _oStop.Enabled = false;
        }
    }

    private void DrawConvergence(IReadOnlyList<OptimizerStep> h)
    {
        if (h.Count == 0) return;
        var x = h.Select(s => (double)s.Evaluation).ToArray();
        _oConv.SetData("Збіжність оптимізації", "№ оцінки", _oGoal.SelectedIndex == 2 ? "CLmax" : "L/D", false,
            new ChartSeries("Поточна оцінка", x, h.Select(s => s.Objective).ToArray(), Color.FromArgb(160, 170, 190), markers: true, line: false),
            new ChartSeries("Найкраще", x, h.Select(s => s.Best).ToArray(), Red));
    }

    private void ShowOptimization(string startCode)
    {
        var o = _opt;
        if (o == null) return;
        var sb = new StringBuilder();
        sb.AppendLine($"Ціль: {o.ObjectiveName}");
        sb.AppendLine($"Початковий NACA {startCode}: {o.InitialObjective:0.###}");
        sb.AppendLine($"Оптимум ({o.Best.Describe()}): {o.BestObjective:0.###}");
        sb.AppendLine($"Найближчий код: NACA {o.BestCode} → {o.CodeObjective:0.###}" +
                      (double.IsFinite(o.CodeCd) ? $" (α = {o.CodeAlpha:0.0}°, CD = {o.CodeCd:0.00000})" : $" (α = {o.CodeAlpha:0.0}°)"));
        double gain = (o.CodeObjective / o.InitialObjective - 1) * 100;
        sb.AppendLine($"Покращення: {gain:+0.0;-0.0}% за {o.History.Count} оцінок");
        _oInfo.Text = sb.ToString();
        _oApply.Enabled = o.BestCode.Length == 4;
        _oApply.Text = $"Застосувати NACA {o.BestCode} до геометрії";

        ChartSeries Contour(Body2D b, string name, Color c)
        {
            var pts = b.Points.Concat(new[] { b.Points[0] }).ToArray();
            return new ChartSeries(name, pts.Select(p => p.X).ToArray(), pts.Select(p => p.Y).ToArray(), c);
        }
        var init = ShapeFactory.Naca4Params(o.Initial.M, o.Initial.P, o.Initial.T, 1, 120, $"Початковий NACA {startCode}");
        var best = ShapeFactory.Naca4Params(o.Best.M, o.Best.P, o.Best.T, 1, 120);
        var shapes = new List<ChartSeries> { Contour(init, $"Початковий NACA {startCode}", Color.Gray), Contour(best, "Неперервний оптимум", Blue) };
        if (o.BestCode.Length == 4) shapes.Add(Contour(ShapeFactory.Naca4(o.BestCode, 1, 120), $"NACA {o.BestCode}", Red));
        _oShapes.SetData("Форми профілів (вертикальний масштаб збільшено)", "x / c", "y / c", false, shapes.ToArray());
        _status.Text = $"Оптимізація завершена: NACA {o.BestCode}, {o.ObjectiveName} = {o.CodeObjective:0.###}";
    }
}
