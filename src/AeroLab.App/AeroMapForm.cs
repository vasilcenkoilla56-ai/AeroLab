using System.Globalization;
using System.Text;
using AeroLab.App.Controls;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Точка аеромапи: значення параметра, коефіцієнти за міделем і сили (Н) — повні й на осях.</summary>
public sealed record AeroMapPoint(double Value, double Cd, double Cl, double Drag, double Lift, double FrontLift, double RearLift, bool Unstable)
{
    public double Downforce => -Lift;
    /// <summary>Частка притиску (або підйому) на передній осі, %.</summary>
    public double FrontShare => Math.Abs(Lift) > 1e-9 && double.IsFinite(FrontLift) ? 100 * FrontLift / Lift : double.NaN;
    /// <summary>Аеродинамічна якість на притиск −L/D.</summary>
    public double Efficiency => Drag > 1e-9 ? -Lift / Drag : double.NaN;
}

/// <summary>
/// Аеромапа: серія прогонів 3D-труби за одним параметром (кут антикрила, кліренс, кут атаки) з усталенням кожного
/// до заданого t·U/L — графіки притиску, опору, сил на осях, аеробалансу й якості, таблиця й експорт CSV.
/// </summary>
public sealed class AeroMapForm : Form
{
    public delegate Task<AeroMapPoint> RunPoint(MainForm.SweepParam param, double value, double tEnd, Action<double> progress, CancellationToken ct);

    private readonly List<(MainForm.SweepParam Param, string Label, double From, double To, double Step)> _options;
    private readonly RunPoint _run;
    private readonly ComboBox _cmbParam, _cmbChart;
    private readonly ThemedNumeric _numFrom, _numTo, _numStep, _numT;
    private readonly ThemedButton _btnRun, _btnStop, _btnCsv;
    private readonly LineChart _chart;
    private readonly TextBox _table;
    private readonly Label _lblStatus;
    private readonly List<AeroMapPoint> _points = new();
    private CancellationTokenSource? _cts;
    private Task? _task;
    private string _paramLabel = "";

    public AeroMapForm(List<(MainForm.SweepParam, string, double, double, double)> options, RunPoint run, string subtitle)
    {
        _options = options;
        _run = run;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Segoe UI", 9f);
        Text = Lang.T("Аеромапа — серія прогонів 3D-труби") + " · " + Lang.T(subtitle);
        Size = new Size(this.S(1180), this.S(780));
        MinimumSize = new Size(this.S(860), this.S(560));
        StartPosition = FormStartPosition.CenterParent;
        ShowIcon = false;

        _cmbParam = new ThemedCombo { Width = this.S(200), Font = Font };
        foreach (var o in options) _cmbParam.Items.Add(o.Item2);
        _numFrom = Num(-30, 30, 3);
        _numTo = Num(-30, 30, 3);
        _numStep = Num(0.001m, 20, 3);
        _numT = Num(2, 15, 1);
        _numT.Value = 8; // коротші прогони (t ≈ 4) дають розкид CL ±0.05 — більший за ефект кута антикрила
        _btnRun = new ThemedButton { Text = "▶ Запустити серію", Kind = ButtonKind.Primary, Height = this.S(30) };
        _btnRun.Width = _btnRun.FitWidth();
        _btnStop = new ThemedButton { Text = "■ Стоп", Enabled = false, Height = this.S(30) };
        _btnStop.Width = _btnStop.FitWidth();
        _btnCsv = new ThemedButton { Text = "Зберегти CSV…", Enabled = false, Height = this.S(30) };
        _btnCsv.Width = _btnCsv.FitWidth();
        _cmbChart = new ThemedCombo { Width = this.S(220), Font = Font };
        _cmbChart.Items.AddRange(new object[] { "Притиск і опір, Н", "Притиск на осях, Н", "Аеробаланс, % спереду", "Якість −L/D" });
        _cmbChart.SelectedIndex = 0;

        var strip = new Toolbar
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            Padding = new Padding(this.S(6), this.S(5), this.S(6), this.S(6)),
        };
        strip.Controls.AddRange(new Control[]
        {
            Cap("Параметр"), _cmbParam, Cap("від"), _numFrom, Cap("до"), _numTo, Cap("крок"), _numStep,
            Cap("усталення t·U/L"), _numT, _btnRun, _btnStop, new Separator(), Cap("Графік"), _cmbChart, _btnCsv,
        });
        foreach (Control c in strip.Controls)
            c.Margin = c switch
            {
                Label => new Padding(this.S(8), this.S(9), this.S(2), 0),
                Button => new Padding(this.S(4), this.S(2), 0, this.S(2)),
                _ => new Padding(this.S(2), this.S(5), this.S(2), this.S(2)),
            };
        _chart = new LineChart { Dock = DockStyle.Fill, EmptyText = "Задайте діапазон і натисніть «▶ Запустити серію». Кожна точка — окремий прогін до усталення." };
        _table = new ThemedTextBox
        {
            Dock = DockStyle.Bottom, Height = this.S(170), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None,
        };
        _lblStatus = Theme.Role(new Label
        {
            Dock = DockStyle.Bottom, AutoSize = false, Height = this.S(28), TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(this.S(10), 0, 0, 0),
            Text = "Кожна точка рахується від початку (нова сітка); на відеокарті — десятки секунд, на процесорі — хвилини.",
        }, TextRole.Muted);
        Controls.Add(_chart);
        Controls.Add(_lblStatus);
        Controls.Add(_table);
        Controls.Add(strip);

        _cmbParam.SelectedIndexChanged += (_, _) => ApplyRange();
        _cmbParam.SelectedIndex = 0;
        _cmbChart.SelectedIndexChanged += (_, _) => UpdateChart();
        _btnRun.Click += async (_, _) => await RunAsync();
        _btnStop.Click += (_, _) => _cts?.Cancel();
        _btnCsv.Click += (_, _) => SaveCsv();
        FormClosing += (_, e) =>
        {
            if (_task is { IsCompleted: false })
            {
                _cts?.Cancel();
                e.Cancel = true;
                _task.ContinueWith(_ => BeginInvoke(Close), TaskScheduler.Default);
            }
        };
        Theme.Changed += OnTheme;
        FormClosed += (_, _) => Theme.Changed -= OnTheme;
        Lang.Apply(this);
        Theme.Apply(this);
        UpdateChart();
    }

    private void OnTheme()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(OnTheme); return; }
        Theme.Apply(this);
    }

    private ThemedNumeric Num(decimal min, decimal max, int decimals) => new()
    {
        Minimum = min, Maximum = max, DecimalPlaces = decimals, Width = this.S(76), TextAlign = HorizontalAlignment.Right,
        Increment = decimals >= 2 ? 0.01m : 1,
    };

    private static Label Cap(string text) => new() { Text = text, AutoSize = true };

    private void ApplyRange()
    {
        var o = _options[_cmbParam.SelectedIndex];
        int dec = o.Param == MainForm.SweepParam.Clearance ? 3 : 1;
        foreach (var n in new[] { _numFrom, _numTo, _numStep })
        {
            n.DecimalPlaces = dec;
            n.Increment = dec == 3 ? 0.01m : 1;
        }
        _numFrom.Value = (decimal)o.From;
        _numTo.Value = (decimal)o.To;
        _numStep.Value = (decimal)o.Step;
    }

    private async Task RunAsync()
    {
        var o = _options[_cmbParam.SelectedIndex];
        double from = (double)_numFrom.Value, to = (double)_numTo.Value, step = Math.Abs((double)_numStep.Value);
        if (step <= 0) return;
        var values = new List<double>();
        for (double v = from; from <= to ? v <= to + 1e-9 : v >= to - 1e-9; v += from <= to ? step : -step)
        {
            values.Add(Math.Round(v, 6));
            if (values.Count > 40) break;
        }
        _points.Clear();
        _paramLabel = Lang.T(o.Label);
        UpdateChart();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _btnRun.Enabled = _cmbParam.Enabled = false;
        _btnStop.Enabled = true;
        _btnCsv.Enabled = false;
        double tEnd = (double)_numT.Value;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _task = Task.CompletedTask;
        try
        {
            for (int n = 0; n < values.Count; n++)
            {
                double v = values[n];
                int k = n;
                SetStatus($"Точка {k + 1} з {values.Count} ({_paramLabel} = {v:0.###}): вокселізація…");
                var run = _run(o.Param, v, tEnd, frac =>
                {
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke(() => SetStatus($"Точка {k + 1} з {values.Count} ({_paramLabel} = {v:0.###}): {Math.Min(1, frac):P0} · " +
                                                    $"минуло {sw.Elapsed:mm\\:ss}"));
                }, ct);
                _task = run;
                var p = await run;
                _points.Add(p);
                UpdateChart();
                _btnCsv.Enabled = true;
            }
            SetStatus($"Готово: {_points.Count} точок за {sw.Elapsed:mm\\:ss}. Сили — при швидкості з розділу «2»; коефіцієнти завищені " +
                      "через низьке Re решітки, але порівнювати варіанти між собою можна.");
        }
        catch (OperationCanceledException) { SetStatus($"Зупинено: готово {_points.Count} точок."); }
        catch (Exception ex) { SetStatus("Помилка: " + ex.Message); }
        finally
        {
            _btnRun.Enabled = _cmbParam.Enabled = true;
            _btnStop.Enabled = false;
            _btnCsv.Enabled = _points.Count > 0;
        }
    }

    private void SetStatus(string text) => _lblStatus.Text = Lang.T(text);

    private void UpdateChart()
    {
        if (_points.Count == 0)
        {
            _chart.Clear();
            _table.Text = "";
            return;
        }
        var x = _points.Select(p => p.Value).ToArray();
        var acc = Theme.Readable(Theme.P.Accent);
        var red = Theme.Readable(Color.FromArgb(214, 72, 52));
        var green = Theme.Readable(Color.FromArgb(40, 150, 90));
        switch (_cmbChart.SelectedIndex)
        {
            case 0:
                _chart.SetData(Lang.T("Притиск і опір"), _paramLabel, Lang.T("сила, Н"), false,
                    new ChartSeries(Lang.T("притиск −L"), x, _points.Select(p => p.Downforce).ToArray(), acc, true),
                    new ChartSeries(Lang.T("опір D"), x, _points.Select(p => p.Drag).ToArray(), red, true));
                break;
            case 1:
                _chart.SetData(Lang.T("Притиск на осях"), _paramLabel, Lang.T("сила, Н"), false,
                    new ChartSeries(Lang.T("передня вісь"), x, _points.Select(p => -p.FrontLift).ToArray(), acc, true),
                    new ChartSeries(Lang.T("задня вісь"), x, _points.Select(p => -p.RearLift).ToArray(), green, true));
                break;
            case 2:
                _chart.SetData(Lang.T("Аеробаланс"), _paramLabel, Lang.T("% притиску на передній осі"), false,
                    new ChartSeries(Lang.T("аеробаланс"), x, _points.Select(p => p.FrontShare).ToArray(), acc, true));
                break;
            default:
                _chart.SetData(Lang.T("Аеродинамічна якість на притиск"), _paramLabel, "−L/D", false,
                    new ChartSeries("−L/D", x, _points.Select(p => p.Efficiency).ToArray(), acc, true));
                break;
        }
        var sb = new StringBuilder();
        sb.AppendLine(Lang.T($"{_paramLabel,-24} {"CD",8} {"CL",8} {"опір D, Н",11} {"притиск, Н",11} {"перед, Н",10} {"зад, Н",10} {"баланс, %",10} {"−L/D",7}"));
        foreach (var p in _points)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{p.Value,-24:0.###} {p.Cd,8:0.000} {p.Cl,8:0.000} {p.Drag,11:0} {p.Downforce,11:0} {-p.FrontLift,10:0} {-p.RearLift,10:0} {p.FrontShare,10:0.0} {p.Efficiency,7:0.00}{(p.Unstable ? "  ⚠" : "")}"));
        _table.Text = sb.ToString();
    }

    private void SaveCsv()
    {
        using var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "aerolab_aeromap.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var sb = new StringBuilder();
        sb.AppendLine("value,cd,cl,drag_N,downforce_N,front_downforce_N,rear_downforce_N,front_share_pct,minus_L_over_D,unstable");
        foreach (var p in _points)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{p.Value},{p.Cd:G6},{p.Cl:G6},{p.Drag:G6},{p.Downforce:G6},{-p.FrontLift:G6},{-p.RearLift:G6},{p.FrontShare:G4},{p.Efficiency:G4},{(p.Unstable ? 1 : 0)}"));
        File.WriteAllText(dlg.FileName, sb.ToString());
        SetStatus("Збережено: " + dlg.FileName);
    }
}
