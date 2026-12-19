using AeroLab.App.Ui;
using System.Globalization;
using AeroLab.App.Controls;
using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Results;
using AeroLab.Core.Solvers;

namespace AeroLab.App;

/// <summary>Стан, події, зчитування параметрів геометрії та потоку.</summary>
public sealed partial class MainForm
{
    private Body2D? _body;
    private Mesh3D? _mesh;
    private MeshImport? _meshImport; // сітка у вихідних осях файлу; _mesh — вона ж в осях труби
    private string? _importPath;
    private Silhouette.Result? _meshInfo;
    private AnalysisResult? _result;
    private FlowFieldGrid? _panelField;
    private List<PolarPoint> _polar = new();
    private List<SpeedPoint> _speed = new();
    private ShapeKind _lastKind = (ShapeKind)(-1);
    private bool _busy;

    private ShapeKind Kind => (ShapeKind)_cmbShape.SelectedIndex;

    private void WireEvents()
    {
        _cmbShape.SelectedIndexChanged += OnShapeChanged;
        _cmbFluid.SelectedIndexChanged += OnFluidChanged;
        _numAltitude.ValueChanged += OnFluidChanged;
        foreach (var n in new[] { _numVelocity, _numLength, _numScale })
            n.ValueChanged += (_, _) => UpdateFlowInfo();
        foreach (var t in new[] { _txtDensity, _txtViscosity, _txtSound })
            t.TextChanged += (_, _) => UpdateFlowInfo();

        _btnImport.Click += async (_, _) => await ImportFileAsync();
        _cmbMeshAxes.SelectedIndexChanged += (_, _) => SafeRun(OnMeshAxesChanged);
        _btnApplyGeometry.Click += (_, _) => SafeRun(ApplyGeometry);
        _btnAnalyze.Click += async (_, _) => await RunAnalysisAsync();
        _btnPolar.Click += async (_, _) => await RunPolarAsync();
        _btnSpeed.Click += async (_, _) => await RunSpeedAsync();
        _btnLbmStart.Click += (_, _) => SafeRun(StartLbm);
        _btnLbmStop.Click += (_, _) => StopLbm();

        _cmbFieldMode.SelectedIndexChanged += (_, _) => _fieldView.Mode = (FieldMode)_cmbFieldMode.SelectedIndex;
        _cmbFieldSource.SelectedIndexChanged += (_, _) => ShowField();
        _chkStreamlines.CheckedChanged += (_, _) => _fieldView.ShowStreamlines = _chkStreamlines.Checked;
        _chkParticles.CheckedChanged += (_, _) => _fieldView.ShowParticles = _chkParticles.Checked;
        _cmbPolarMode.SelectedIndexChanged += (_, _) => UpdatePolarChart();
        _cmbSpeedMode.SelectedIndexChanged += (_, _) => UpdateSpeedChart();

        _lbmTimer.Tick += OnLbmTick;
        FormClosing += (_, _) => { _lbmCts?.Cancel(); _lbmTimer.Stop(); };
        WireTunnel3D();
        WireGif();
    }

    // ---------------------------------------------------------------- геометрія

    private void OnShapeChanged(object? sender, EventArgs e)
    {
        var k = Kind;
        bool mesh = k == ShapeKind.ImportedMesh, imported = k is ShapeKind.ImportedProfile or ShapeKind.ImportedMesh;
        _txtNaca.Enabled = k == ShapeKind.Naca4;
        _numHeight.Enabled = k is ShapeKind.Ellipse or ShapeKind.Cone or ShapeKind.CarBody or ShapeKind.Rectangle;
        _numSpan.Enabled = !mesh;
        _numRotX.Enabled = _numRotY.Enabled = _numRotZ.Enabled = _cmbMeshAxes.Enabled = mesh;
        _btnImport.Enabled = imported;
        _chkLifting.Enabled = imported;
        _numLength.Enabled = k != ShapeKind.ImportedMesh;
        _carShapeBox.Visible = k == ShapeKind.CarBody;

        if (k != _lastKind)
        {
            (decimal L, decimal H, decimal span, bool lifting) d = k switch
            {
                ShapeKind.Naca4 => (1m, 0.12m, 5m, true),
                ShapeKind.Cylinder => (0.1m, 0.1m, 1m, false),
                ShapeKind.Ellipse => (1m, 0.4m, 1m, false),
                ShapeKind.Cone => (1m, 0.5m, 0.5m, false),
                ShapeKind.CarBody => (4.5m, 1.3m, 1.9m, false),
                ShapeKind.Rectangle => (1m, 0.2m, 1m, false),
                ShapeKind.ImportedProfile => (1m, 0.12m, 5m, true),
                _ => (1m, 1m, 1m, false),
            };
            _numLength.Value = d.L;
            _numHeight.Value = d.H;
            _numSpan.Value = d.span;
            _chkLifting.Checked = d.lifting;
            _cmbLbmBoundary.SelectedIndex = k == ShapeKind.CarBody ? 2 : 0;
            if (k is ShapeKind.CarBody or ShapeKind.ImportedMesh) _numAlpha.Value = 0; // положення задає сама модель
            if (_lastKind is ShapeKind.ImportedProfile or ShapeKind.ImportedMesh && k != _lastKind)
            {
                _importPath = null;
                _mesh = null;
                _meshImport = null;
                _lblImport.Text = "Файл не вибрано";
            }
            _lastKind = k;
        }
        UpdateFlowInfo();
    }

    private Body2D BuildBody()
    {
        int panels = (int)_numPanels.Value;
        double L = (double)_numLength.Value, H = (double)_numHeight.Value, span = (double)_numSpan.Value;
        double scale = (double)_numScale.Value;
        Body2D body = Kind switch
        {
            ShapeKind.Naca4 => ShapeFactory.Naca4(_txtNaca.Text, L, panels),
            ShapeKind.Cylinder => ShapeFactory.Cylinder(L, panels),
            ShapeKind.Ellipse => ShapeFactory.Ellipse(L, H, panels),
            ShapeKind.Cone => ShapeFactory.Cone(L, H, panels),
            ShapeKind.CarBody => _carSidePath != null ? ShapeFactory.CarFromFile(_carSidePath, L, H, panels) : ShapeFactory.CarBody(L, H, panels),
            ShapeKind.Rectangle => ShapeFactory.Rectangle(L, H, panels),
            ShapeKind.ImportedProfile => _importPath != null
                ? ShapeFactory.FromPointFile(_importPath, L, _chkLifting.Checked, panels)
                : throw new InvalidOperationException("Спочатку імпортуйте файл профілю (кнопка «Імпорт файлу…»)."),
            _ => BuildFromMesh(panels),
        };
        if (Kind != ShapeKind.ImportedMesh) body = body.WithSpan(span);
        if (Math.Abs(scale - 1) > 1e-12) body = body.Scaled(scale);
        return body;
    }

    private Body2D BuildFromMesh(int panels)
    {
        if (_mesh == null) throw new InvalidOperationException("Спочатку імпортуйте 3D-модель (кнопка «Імпорт файлу…»: .blend, .glb, .obj, .stl, .ply).");
        var m = _mesh.Transformed(1.0, (double)_numRotX.Value, (double)_numRotY.Value, (double)_numRotZ.Value);
        _meshInfo = Silhouette.FromMesh(m, panels);
        var b = _meshInfo.Body;
        return new Body2D(b.Name, b.Points, _chkLifting.Checked, b.ReferenceLength)
        {
            Span = b.Span,
            FrontalAreaOverride = b.FrontalAreaOverride,
            SourceInfo = b.SourceInfo,
        };
    }

    private void ApplyGeometry()
    {
        if (Kind == ShapeKind.ImportedMesh) UpdateMeshLabel();
        _body = BuildBody();
        _result = null;
        _panelField = null;
        var wind = AeroAnalyzer.ToWindFrame(_body, (double)_numAlpha.Value);
        if (_cmbFieldSource.SelectedIndex != 0) _cmbFieldSource.SelectedIndex = 0;
        _fieldView.SetField(null, wind.Points, $"Геометрія: {_body.Name} (у частках хорди, α = {_numAlpha.Value}°)");
        _cpChart.Clear();
        _status.Text = $"Геометрія: {_body.Name}; c = {_body.ReferenceLength:G4} м, висота = {_body.Height:G4} м, " +
                       $"розмах = {_body.Span:G4} м, панелей: {_body.Count}" +
                       (_body.FrontalAreaOverride is double fa ? $", мідель = {fa:G4} м²" : "");
        UpdateFlowInfo();
    }

    private async Task ImportFileAsync()
    {
        if (_busy) return;
        bool mesh = Kind == ShapeKind.ImportedMesh;
        using var dlg = new OpenFileDialog
        {
            Title = mesh ? "Імпорт 3D-моделі (Blender .blend, glTF, OBJ, STL, PLY)" : "Імпорт профілю",
            Filter = mesh ? MeshImporter.DialogFilter : "Профілі (*.dat;*.txt;*.csv)|*.dat;*.txt;*.csv|Усі файли|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!mesh)
        {
            SafeRun(() =>
            {
                _importPath = dlg.FileName;
                _lblImport.Text = Path.GetFileName(dlg.FileName);
                ApplyGeometry();
            });
            return;
        }
        try
        {
            string path = dlg.FileName;
            string? blender = null;
            if (BlenderBridge.IsBlend(path) && (blender = BlenderBridge.FindBlender() ?? AskBlenderPath()) == null) return;
            SetBusy(true, blender != null
                ? "Blender у фоновому режимі відкриває файл і передає сітки об'єктів (кілька секунд)…"
                : "Читання 3D-моделі…");
            var imp = await Task.Run(() => MeshImporter.Import(path, blender));
            SetMeshImport(imp, path);
            ApplyGeometry();
            if (_lbm3Cts is not { IsCancellationRequested: false }) Preview3D();
            _status.Text = $"Імпортовано {Path.GetFileName(path)}: об'єктів {imp.Mesh.PartStarts.Count + 1}, " +
                           $"трикутників {imp.Mesh.TriangleCount:N0}. Перевірте орієнтацію у 3D-перегляді (потік — уздовж синьої стрілки).";
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); }
    }

    /// <summary>Blender не знайдено автоматично: запропонувати вказати blender.exe (шлях запам'ятовується).</summary>
    private string? AskBlenderPath()
    {
        var answer = MessageBox.Show(this,
            "Щоб відкрити .blend, потрібен встановлений Blender — AeroLab запускає його у фоновому режимі.\n\n" +
            "Blender не знайдено автоматично. Вказати файл blender.exe?\n\n" +
            "Інший варіант: у Blender — File → Export → glTF 2.0 (.glb) і відкрити .glb (Blender тоді не потрібен).",
            "AeroLab — імпорт з Blender", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return null;
        using var dlg = new OpenFileDialog { Title = "Де встановлено Blender?", Filter = "Blender (blender.exe)|blender*.exe|Програми (*.exe)|*.exe" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return null;
        BlenderBridge.RememberPath(dlg.FileName);
        return dlg.FileName;
    }

    private void SetMeshImport(MeshImport imp, string path)
    {
        _meshImport = imp;
        _meshPath = path;
        _mesh = MeshImporter.ApplyAxes(imp.Mesh, ResolveMeshAxes());
    }

    private MeshAxes ResolveMeshAxes() => _cmbMeshAxes.SelectedIndex switch
    {
        1 => MeshAxes.AsIs,
        2 => MeshAxes.ZUp,
        3 => MeshAxes.YUp,
        _ => _meshImport?.Axes ?? MeshAxes.AsIs,
    };

    private void OnMeshAxesChanged()
    {
        if (_meshImport == null || _meshPath == null || Kind != ShapeKind.ImportedMesh) return;
        _mesh = MeshImporter.ApplyAxes(_meshImport.Mesh, ResolveMeshAxes());
        ApplyGeometry();
        if (_lbm3Cts is not { IsCancellationRequested: false }) Preview3D();
    }

    /// <summary>Підпис імпортованої моделі: джерело, об'єкти, розміри в осях труби (з поворотом і масштабом), підказки.</summary>
    private void UpdateMeshLabel()
    {
        if (_meshImport is not { } imp || _mesh == null || _meshPath == null) return;
        var m = _mesh.Transformed((double)_numScale.Value, (double)_numRotX.Value, (double)_numRotY.Value, (double)_numRotZ.Value);
        var (min, max) = m.Bounds();
        var d = max - min;
        int parts = imp.Mesh.PartStarts.Count + 1;
        string names = imp.PartNames.Count > 1
            ? " (" + string.Join(", ", imp.PartNames.Take(6)) + (imp.PartNames.Count > 6 ? ", …" : "") + ")" : "";
        var axes = ResolveMeshAxes();
        string src = imp.Generator != null ? $"{imp.Format}, {imp.Generator}" : imp.Format;
        string text = $"{Path.GetFileName(_meshPath)} — {src}.\n" +
                      $"Об'єктів: {parts}{names}; трикутників: {imp.Mesh.TriangleCount:N0}.\n" +
                      $"У трубі: довжина X {d.X:G4} × висота Y {d.Y:G4} × ширина Z {d.Z:G4} м.\n" +
                      $"Осі файлу: {(_cmbMeshAxes.SelectedIndex == 0 ? "авто — " : "")}{MeshImporter.Describe(axes)}.";
        if (_cmbMeshAxes.SelectedIndex == 0 && !imp.FromBlender && imp.Axes == MeshAxes.AsIs)
            text += "\nФайл не каже, де «верх». Якщо модель з Blender — оберіть «Z — вгору».";
        if (d.Z > 1.15 * d.X || d.Y > 1.5 * d.X)
            text += "\nЯкщо модель стоїть до потоку боком — поверніть на 90° навколо Y (або X).";
        double size = Math.Max(d.X, Math.Max(d.Y, d.Z));
        if (size > 100) text += "\nРозміри великі — якщо файл у міліметрах, задайте масштаб 0.001.";
        _lblImport.Text = text;
    }

    // ---------------------------------------------------------------- потік

    private void OnFluidChanged(object? sender, EventArgs e)
    {
        int k = _cmbFluid.SelectedIndex;
        Fluid? f = k switch
        {
            0 => Fluid.AirSeaLevel,
            1 => Fluid.Isa((double)_numAltitude.Value),
            2 => Fluid.Water20C,
            _ => null,
        };
        _numAltitude.Enabled = k == 1;
        bool custom = k == 3;
        _txtDensity.ReadOnly = _txtViscosity.ReadOnly = _txtSound.ReadOnly = !custom;
        if (f != null)
        {
            _txtDensity.Text = f.Density.ToString("G6", CultureInfo.InvariantCulture);
            _txtViscosity.Text = f.DynamicViscosity.ToString("G5", CultureInfo.InvariantCulture);
            _txtSound.Text = f.SpeedOfSound.ToString("G6", CultureInfo.InvariantCulture);
        }
        UpdateFlowInfo();
    }

    private Fluid ReadFluid()
    {
        double P(TextBox t, string what)
        {
            var s = t.Text.Trim().Replace(',', '.');
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v <= 0)
                throw new FormatException($"Некоректне значення: {what}.");
            return v;
        }
        string name = _cmbFluid.SelectedIndex switch
        {
            0 => Fluid.AirSeaLevel.Name,
            1 => Fluid.Isa((double)_numAltitude.Value).Name,
            2 => Fluid.Water20C.Name,
            _ => "Користувацьке середовище",
        };
        return new Fluid(name, P(_txtDensity, "густина"), P(_txtViscosity, "в'язкість"), P(_txtSound, "швидкість звуку"));
    }

    private FlowConditions ReadFlow() => new((double)_numVelocity.Value, (double)_numAlpha.Value, ReadFluid());

    private AnalysisSettings ReadSettings() => new()
    {
        Transition = (TransitionMode)_cmbTransition.SelectedIndex,
        FiniteSpan = _chkFiniteSpan.Checked,
        CompressibilityCorrection = _chkCompressibility.Checked,
        ViscousCoupling = _chkViscous.Checked,
    };

    private void UpdateFlowInfo()
    {
        if (_lblFlowInfo == null) return;
        try
        {
            var flow = ReadFlow();
            double L = Kind == ShapeKind.ImportedMesh && _body != null
                ? _body.ReferenceLength
                : (double)_numLength.Value * (double)_numScale.Value;
            double re = flow.Reynolds(L);
            var regime = FlowRegimes.Classify(re);
            _lblFlowInfo.Text = $"Re = {re:0.###E+0} — {FlowRegimes.Describe(regime)} режим\n" +
                                $"M = {flow.Mach:0.000} — {FlowRegimes.DescribeMach(flow.Mach)}\n" +
                                $"q∞ = {flow.DynamicPressure:G5} Па, ν = {flow.Fluid.KinematicViscosity:0.###E+0} м²/с";
        }
        catch (Exception ex)
        {
            _lblFlowInfo.Text = "⚠ " + ex.Message;
        }
    }

    // ---------------------------------------------------------------- службове

    private void SafeRun(Action action)
    {
        try { action(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex)
    {
        _status.Text = "Помилка: " + ex.Message;
        MessageBox.Show(this, Lang.T(ex.Message), "AeroLab", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        foreach (var b in new[] { _btnAnalyze, _btnPolar, _btnSpeed, _btnApplyGeometry, _btnImport })
            b.Enabled = !busy && (b != _btnImport || Kind is ShapeKind.ImportedProfile or ShapeKind.ImportedMesh);
        _progress.Visible = busy;
        _progress.Value = 0;
        if (message != null) _status.Text = message;
        Cursor = busy ? Cursors.AppStarting : Cursors.Default;
    }
}
