using AeroLab.App.Ui;
using System.Drawing.Imaging;
using AeroLab.App.Controls;
using AeroLab.Core.Export;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;

namespace AeroLab.App;

/// <summary>Аеротруба LBM у реальному часі та експорт результатів.</summary>
public sealed partial class MainForm
{
    // кадри поля ~20 за секунду (частинки в полі рухаються ще плавніше — з власним таймером)
    private readonly System.Windows.Forms.Timer _lbmTimer = new() { Interval = 50 };
    private readonly System.Diagnostics.Stopwatch _gif2DClock = System.Diagnostics.Stopwatch.StartNew();
    private LbmSolver? _lbm;
    private Body2D? _lbmBody;
    private FlowFieldGrid? _lbmField;
    private CancellationTokenSource? _lbmCts;
    private double _lbmReynoldsPhysical, _lbmSt = double.NaN;
    private int _lbmTicks;

    private void StartLbm()
    {
        StopLbm();
        _body = BuildBody();
        var flow = ReadFlow();
        var (nx, ny) = _cmbLbmRes.SelectedIndex switch { 0 => (300, 128), 2 => (600, 256), _ => (420, 180) };
        var boundary = (LbmBoundary)_cmbLbmBoundary.SelectedIndex;
        _lbmBody = AeroAnalyzer.ToWindFrame(_body, flow.AlphaDeg);
        _lbmReynoldsPhysical = flow.Reynolds(_body.ReferenceLength);
        var solver = new LbmSolver(_lbmBody, new LbmSettings
        {
            Nx = nx,
            Ny = ny,
            TargetReynolds = _lbmReynoldsPhysical,
            Boundary = boundary,
            GroundClearance = (double)_numClearance.Value / _body.ReferenceLength,
        });
        _lbm = solver;
        _lbmField = solver.Snapshot();
        var cts = new CancellationTokenSource();
        _lbmCts = cts;
        Task.Run(() => solver.RunUntilCancelled(cts.Token));
        _lbmTicks = 0;
        _lbmTimer.Start();
        _btnLbmStop.Enabled = true;
        _tabs.SelectedTab = _tabField;
        if (_cmbFieldSource.SelectedIndex != 1) _cmbFieldSource.SelectedIndex = 1; else ShowField();
        _status.Text = $"LBM запущено: сітка {nx}×{ny}, {solver.CellsPerChord:0} клітинок на хорду, Re(LBM) = {solver.ReynoldsEffective:0}";
    }

    private void StopLbm()
    {
        _lbmCts?.Cancel();
        _lbmTimer.Stop();
        _btnLbmStop.Enabled = false;
        if (_lbm != null)
        {
            _lbmField = _lbm.Snapshot(); // чекає щонайбільше одну серію кроків
            if (_cmbFieldSource.SelectedIndex == 1) ShowField();
            UpdateLbmInfo();
            UpdateLbmChart();
        }
    }

    private void OnLbmTick(object? sender, EventArgs e)
    {
        var solver = _lbm;
        if (solver == null) return;
        var snapshot = solver.TakeSnapshot(); // не блокує UI: знімок готує обчислювальний потік
        if (snapshot != null)
        {
            _lbmField = snapshot;
            bool shown = false;
            if (_cmbFieldSource.SelectedIndex == 1 && _tabs.SelectedTab == _tabField) { ShowField(live: true); shown = true; }
            // GIF: кадр не частіше, ніж його тривалість у файлі (80 мс)
            if (_gif2D != null && _cmbFieldSource.SelectedIndex == 1 && _gif2DClock.ElapsedMilliseconds >= 80)
            {
                if (!shown) ShowField(live: true);
                CaptureGif2D();
                _gif2DClock.Restart();
            }
        }
        // підпис і графік — рідше: текст не мусить мерехтіти щокадру
        if (++_lbmTicks % 3 == 0) UpdateLbmInfo();
        if (_lbmTicks % 12 == 0 && _tabs.SelectedTab == _tabLbm) UpdateLbmChart();
        if (solver.IsUnstable)
        {
            StopLbm();
            MessageBox.Show(this, Lang.T("Розрахунок LBM став чисельно нестійким. Зменшіть кут атаки або оберіть детальнішу сітку."),
                            "AeroLab", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void UpdateLbmInfo()
    {
        var s = _lbm;
        if (s == null) { _lblLbmInfo.Text = "Не запущено"; return; }
        var (cd, cl) = s.Averaged();
        string limit = s.ReynoldsEffective < _lbmReynoldsPhysical * 0.99
            ? $"Re фіз = {_lbmReynoldsPhysical:0.##E+0} → обмежено сіткою до {s.ReynoldsEffective:0}"
            : $"Re = {s.ReynoldsEffective:0}";
        if (_lbmTicks % 10 == 0 || !(_lbmCts is { IsCancellationRequested: false }))
            _lbmSt = _lbmBody != null ? s.Strouhal(_lbmBody.Height).St : double.NaN;
        string st = "";
        if (double.IsFinite(_lbmSt) && _lbmBody != null && _body != null)
        {
            double hPhys = _lbmBody.Height * _body.ReferenceLength;
            st = $"\nЗрив вихорів: St = f·h/U = {_lbmSt:0.000}; при V = {_numVelocity.Value} м/с f ≈ {_lbmSt * (double)_numVelocity.Value / hPhys:G3} Гц";
        }
        _lblLbmInfo.Text = $"{limit} (τ = {s.Tau:0.000})\n" +
                           $"Ітерація {s.Iteration:N0}, t·U/c = {s.ConvectiveTime:0.0}, клітинок/хорду: {s.CellsPerChord:0}\n" +
                           $"Cd = {s.Last.Cd:0.0000} (сер. {cd:0.0000})\nCl = {s.Last.Cl:0.0000} (сер. {cl:0.0000})" + st +
                           (s.IsUnstable ? "\n⚠ нестійкість" : "");
    }

    private void UpdateLbmChart()
    {
        var s = _lbm;
        if (s == null) { _lbmChart.Clear(); return; }
        var h = s.History;
        double k = s.Settings.ULattice / s.CellsPerChord;
        var t = h.Select(p => p.Iteration * k).ToArray();
        _lbmChart.SetData($"Збіжність LBM: Re = {s.ReynoldsEffective:0}", "t · U / c", "коефіцієнт", false,
            new ChartSeries("Cd", t, h.Select(p => p.Cd).ToArray(), Color.FromArgb(214, 39, 40)),
            new ChartSeries("Cl", t, h.Select(p => p.Cl).ToArray(), Color.FromArgb(31, 119, 180)));
    }

    // ---------------------------------------------------------------- експорт

    private string? AskSave(string filter, string name)
    {
        using var dlg = new SaveFileDialog { Filter = filter, FileName = name, OverwritePrompt = true };
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
    }

    private const string CsvFilter = "CSV (*.csv)|*.csv";

    private void ExportCp()
    {
        if (_result == null) throw new InvalidOperationException("Спочатку виконайте розрахунок.");
        if (AskSave(CsvFilter, "cp_distribution.csv") is { } p) { ResultExporter.CpToCsv(_result, p); Saved(p); }
    }

    private void ExportPolar()
    {
        if (_polar.Count == 0) throw new InvalidOperationException("Спочатку побудуйте поляру.");
        if (AskSave(CsvFilter, "polar.csv") is { } p) { ResultExporter.PolarToCsv(_polar, p); Saved(p); }
    }

    private void ExportSpeed()
    {
        if (_speed.Count == 0) throw new InvalidOperationException("Спочатку виконайте серію за швидкістю.");
        if (AskSave(CsvFilter, "speed_sweep.csv") is { } p) { ResultExporter.SpeedToCsv(_speed, p); Saved(p); }
    }

    private void ExportField()
    {
        var g = _fieldView.Grid ?? throw new InvalidOperationException("Немає поля потоку для експорту.");
        if (AskSave(CsvFilter, "flow_field.csv") is { } p) { ResultExporter.FieldToCsv(g, p); Saved(p); }
    }

    private void ExportLbm()
    {
        if (_lbm3 != null && (_tabs.SelectedTab == _tab3D || _lbm == null))
        {
            if (_lbm3.Actuator is { } act)
            {
                if (AskSave(CsvFilter, "rotor_tunnel_history.csv") is { } pr)
                {
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    var lines = new List<string> { "iteration,revolutions,thrust_N,torque_Nm,power_W" };
                    lines.AddRange(act.History.Select(h => string.Format(inv, "{0},{1:0.####},{2:G6},{3:G6},{4:G6}",
                        h.Iteration, act.Revolutions(h.Iteration), h.Thrust, h.Torque, h.Torque * act.Spec.Omega)));
                    File.WriteAllLines(pr, lines);
                    Saved(pr);
                }
                return;
            }
            if (AskSave(CsvFilter, "lbm3d_history.csv") is { } p3) { ResultExporter.Lbm3DHistoryToCsv(_lbm3.History, p3); Saved(p3); }
            return;
        }
        if (_lbm == null) throw new InvalidOperationException("Аеротруба LBM ще не запускалася.");
        if (AskSave(CsvFilter, "lbm_history.csv") is { } p) { ResultExporter.LbmHistoryToCsv(_lbm.History, p); Saved(p); }
    }

    private void ExportJson()
    {
        if (_result == null && _polar.Count == 0 && _speed.Count == 0 && _lbm == null && _lbm3 == null)
            throw new InvalidOperationException("Немає результатів для експорту.");
        object? lbm3 = null;
        if (_lbm3 != null)
        {
            var (cd3, cl3, cs3) = _lbm3.Averaged();
            lbm3 = new
            {
                body = _lbm3Name,
                grid = new[] { _lbm3.Nx, _lbm3.Ny, _lbm3.Nz },
                reynoldsEffective = _lbm3.ReynoldsEffective,
                reynoldsPhysical = _lbm3RePhys,
                iterations = _lbm3.Iteration,
                frontalAreaM2 = _lbm3.FrontalAreaM2,
                cdMean = cd3,
                clMean = cl3,
                csMean = cs3,
                history = _lbm3.History,
                rotor = _lbm3.Actuator is { } act
                    ? new
                    {
                        model = "actuator line (Gaussian ε = 2 cells) + filtered lifting line correction",
                        blockageRatio = act.Spec.BlockageRatio,
                        inTunnel = act.Result(),
                        blockageCorrected = act.Result(blockageCorrected: true),
                        bemtAtTunnelSpeed = _lbm3Bemt?.Point,
                        loadPerMeter = act.LastLoad,
                        radiusM = act.R.Select(r => r * act.CellSize).ToArray(),
                        history = act.History,
                    }
                    : null,
            };
        }
        object? lbm = null;
        if (_lbm != null)
        {
            var (cd, cl) = _lbm.Averaged();
            lbm = new
            {
                reynoldsEffective = _lbm.ReynoldsEffective,
                reynoldsPhysical = _lbmReynoldsPhysical,
                iterations = _lbm.Iteration,
                cellsPerChord = _lbm.CellsPerChord,
                cdMean = cd,
                clMean = cl,
                history = _lbm.History,
            };
        }
        if (AskSave("JSON (*.json)|*.json", "aerolab_results.json") is { } p)
        {
            ResultExporter.ToJson(p, _result, _polar.Count > 0 ? _polar : null, _speed.Count > 0 ? _speed : null,
                                  new { lbm2d = lbm, lbm3d = lbm3 });
            Saved(p);
        }
    }

    private void ExportPng()
    {
        var items = _tabs.SelectedTab is { } tab ? Exportables(tab) : new List<Control>();
        if (items.Count == 0) throw new InvalidOperationException("Оберіть вкладку з полем потоку, 3D-виглядом або графіком.");
        const int w = 1600;
        int h = items.Count == 1 ? 1000 : 800;
        var bmp = new Bitmap(w, h * items.Count);
        using (var g = Graphics.FromImage(bmp))
        {
            for (int i = 0; i < items.Count; i++)
            {
                using var part = RenderExportable(items[i], w, h);
                g.DrawImageUnscaled(part, 0, i * h);
            }
        }
        using (bmp)
        {
            if (AskSave("PNG (*.png)|*.png", "aerolab.png") is { } p) { bmp.Save(p, ImageFormat.Png); Saved(p); }
        }
    }

    private void Saved(string path) => _status.Text = "Збережено: " + path;
}
