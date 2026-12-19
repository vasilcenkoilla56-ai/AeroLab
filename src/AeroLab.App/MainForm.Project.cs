using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using AeroLab.App.Controls;
using AeroLab.Core.Geometry;
using AeroLab.Core.Results;

namespace AeroLab.App;

/// <summary>Файл проєкту (.aerolab), порівняння поляр, експериментальні дані для накладання на графіки.</summary>
public sealed partial class MainForm
{
    private const string ProjectFilter = "Проєкт AeroLab (*.aerolab)|*.aerolab|JSON (*.json)|*.json";
    private string? _meshPath;
    private readonly List<(string Label, List<PolarPoint> Data)> _polarCompare = new();
    private (string Name, double[] A, double[] Cl, double[] Cd, double[] Cm)? _polarExp;
    private (string Name, double[] X, double[] Cp)? _cpExp;

    private static readonly Color[] ComparePalette =
    {
        Color.FromArgb(148, 103, 189), Color.FromArgb(140, 86, 75), Color.FromArgb(227, 119, 194),
        Color.FromArgb(127, 127, 127), Color.FromArgb(188, 189, 34), Color.FromArgb(23, 190, 207),
    };

    // ---------------------------------------------------------------- проєкт

    /// <summary>Поля форми з елементами вводу (ім'я поля → елемент), крім службових.</summary>
    private IEnumerable<(string Name, Control Control)> PersistentControls()
    {
        foreach (var f in typeof(MainForm).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            // шаблон ротора — лише дія (перерізи зберігаються окремо); інакше відкриття проєкту перезаписало б лопать шаблоном
            if (f.Name is "_txtReport" or "_rPreset") continue;
            if (f.GetValue(this) is Control c && c is NumericUpDown or ComboBox or TextBox or CheckBox or TrackBar)
                yield return (f.Name, c);
        }
    }

    private void SaveProject()
    {
        if (AskSave(ProjectFilter, "project.aerolab") is not { } path) return;
        WriteProject(path);
        Saved(path);
    }

    private void WriteProject(string path)
    {
        var controls = new JsonObject();
        foreach (var (name, c) in PersistentControls())
        {
            controls[name] = c switch
            {
                NumericUpDown n => JsonValue.Create(n.Value.ToString(CultureInfo.InvariantCulture)),
                ComboBox cb => JsonValue.Create(cb.SelectedIndex),
                CheckBox ch => JsonValue.Create(ch.Checked),
                TrackBar tb => JsonValue.Create(tb.Value),
                _ => JsonValue.Create(c.Text),
            };
        }
        var root = new JsonObject
        {
            ["format"] = "AeroLab project",
            ["version"] = 1,
            ["saved"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
            ["files"] = new JsonObject
            {
                ["profile"] = _importPath, ["mesh"] = _meshPath,
                ["carSide"] = _carSidePath, ["carTop"] = _carTopPath, ["carFront"] = _carFrontPath,
            },
            ["controls"] = controls,
        };
        if (_rSections is { Count: >= 2 } secs)
        {
            var arr = new JsonArray();
            foreach (var s in secs)
                arr.Add(new JsonObject
                {
                    ["r"] = s.RFrac, ["chord"] = s.ChordFrac, ["beta"] = s.BetaDeg, ["naca"] = s.Naca, ["sweep"] = s.SweepFrac,
                });
            root["rotorBlade"] = arr;
        }
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private void OpenProject()
    {
        using var dlg = new OpenFileDialog { Title = "Відкрити проєкт", Filter = ProjectFilter };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        ReadProject(dlg.FileName);
    }

    private void ReadProject(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                   ?? throw new InvalidDataException("Файл не є проєктом AeroLab.");
        if ((string?)root["format"] != "AeroLab project") throw new InvalidDataException("Файл не є проєктом AeroLab.");
        var values = root["controls"] as JsonObject ?? new JsonObject();
        var all = PersistentControls().ToDictionary(p => p.Name, p => p.Control);

        void Apply(string name, Control c)
        {
            if (values[name] is not JsonNode v) return;
            try
            {
                switch (c)
                {
                    case NumericUpDown n:
                        if (decimal.TryParse((string?)v, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d))
                            n.Value = Math.Clamp(d, n.Minimum, n.Maximum);
                        break;
                    case ComboBox cb:
                        int i = (int)v;
                        if (i >= 0 && i < cb.Items.Count) cb.SelectedIndex = i;
                        break;
                    case CheckBox ch: ch.Checked = (bool)v; break;
                    case TrackBar tb: tb.Value = Math.Clamp((int)v, tb.Minimum, tb.Maximum); break;
                    default: c.Text = (string?)v ?? c.Text; break;
                }
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException) { }
        }

        _meshImport = null; // щоб зміна «Осі 3D-файлу» не перебудовувала модель попереднього проєкту
        _mesh = null;
        // перерізи лопаті — до списків: «Форма лопаті: перерізи» тоді не створює стартову таблицю
        _rSections = null;
        if (root["rotorBlade"] is JsonArray blade)
        {
            var list = new List<AeroLab.Core.Solvers.BladeSection>();
            foreach (var n in blade.OfType<JsonObject>())
                list.Add(new AeroLab.Core.Solvers.BladeSection((double?)n["r"] ?? 0, (double?)n["chord"] ?? 0.1, (double?)n["beta"] ?? 0,
                                                              (string?)n["naca"] ?? "4412", (double?)n["sweep"] ?? 0));
            if (AeroLab.Core.Solvers.BladeShape.Validate(list) == null) _rSections = list.OrderBy(s => s.RFrac).ToList();
        }
        // порядок: тип тіла → інші списки (вони скидають числа на типові) → числа → текст → прапорці
        var keepSections = _rSections; // зміна типу ротора скидає перерізи — повертаємо їх після неї
        Apply("_cmbShape", _cmbShape);
        Apply("_rMode", _rMode);
        _rSections = keepSections;
        foreach (var (n, c) in all.Where(p => p.Value is ComboBox && p.Key is not ("_cmbShape" or "_rMode"))) Apply(n, c);
        foreach (var (n, c) in all.Where(p => p.Value is NumericUpDown or TrackBar)) Apply(n, c);
        foreach (var (n, c) in all.Where(p => p.Value is TextBox)) Apply(n, c);
        foreach (var (n, c) in all.Where(p => p.Value is CheckBox)) Apply(n, c);
        _rotor = null;
        _rotorStruct = null;
        UpdateBladeShapeControls();
        UpdateRotorChart();

        var files = root["files"] as JsonObject;
        string? F(string key) => (string?)files?[key] is { } p && File.Exists(p) ? p : null;
        _importPath = F("profile");
        _meshPath = F("mesh");
        if (_meshPath != null)
        {
            if (BlenderBridge.IsBlend(_meshPath)) _status.Text = "Blender відкриває модель проєкту…";
            Cursor = Cursors.WaitCursor;
            try { SetMeshImport(MeshImporter.Import(_meshPath), _meshPath); }
            finally { Cursor = Cursors.Default; }
        }
        if (_importPath != null || _meshPath != null) _lblImport.Text = Path.GetFileName(_meshPath ?? _importPath);
        RestoreCarViews(F("carSide"), F("carTop"), F("carFront"));
        ApplyGeometry();
        UpdateFlowInfo();
        _status.Text = "Відкрито проєкт: " + path;
    }

    // ---------------------------------------------------------------- порівняння й експеримент

    private void AddPolarToCompare()
    {
        if (_polar.Count == 0) throw new InvalidOperationException("Спочатку побудуйте поляру.");
        if (_polarCompare.Count >= ComparePalette.Length) _polarCompare.RemoveAt(0);
        _polarCompare.Add((_polarInfo, _polar.ToList()));
        UpdatePolarChart();
        _status.Text = $"Поляру додано до порівняння ({_polarCompare.Count}). Змініть геометрію чи потік і побудуйте нову.";
    }

    /// <summary>CSV з колонками α, CL, CD, [CM] (заголовок необов'язковий; роздільник — кома, крапка з комою, табуляція).</summary>
    private void LoadPolarExperiment()
    {
        using var dlg = new OpenFileDialog { Title = "Експериментальна поляра (α, CL, CD, CM)", Filter = "CSV / TXT (*.csv;*.txt;*.dat)|*.csv;*.txt;*.dat|Усі файли|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var (cols, map) = ReadTable(dlg.FileName, new[] { "alpha", "cl", "cd", "cm" });
        double[] Col(int k) => map[k] >= 0 && map[k] < cols.Count ? cols[map[k]].ToArray() : cols[0].Select(_ => double.NaN).ToArray();
        _polarExp = (Path.GetFileNameWithoutExtension(dlg.FileName), Col(0), Col(1), Col(2), Col(3));
        UpdatePolarChart();
        _tabs.SelectedTab = _tabPolar;
    }

    private void LoadCpExperiment()
    {
        using var dlg = new OpenFileDialog { Title = "Експериментальний розподіл Cp (x/c, Cp)", Filter = "CSV / TXT (*.csv;*.txt;*.dat)|*.csv;*.txt;*.dat|Усі файли|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var (cols, map) = ReadTable(dlg.FileName, new[] { "x", "cp" });
        if (cols.Count < 2) throw new InvalidDataException("Потрібні щонайменше дві колонки: x/c і Cp.");
        _cpExp = (Path.GetFileNameWithoutExtension(dlg.FileName), cols[Math.Max(map[0], 0)].ToArray(), cols[map[1] >= 0 ? map[1] : 1].ToArray());
        UpdateCpChart();
        _tabs.SelectedTab = _tabCp;
    }

    /// <summary>Читає числову таблицю; повертає колонки і номери колонок для заданих імен (або за порядком).</summary>
    private static (List<List<double>> Cols, int[] Map) ReadTable(string path, string[] names)
    {
        var cols = new List<List<double>>();
        int[] map = Enumerable.Range(0, names.Length).ToArray();
        foreach (var raw in File.ReadLines(path))
        {
            if (raw.TrimStart().StartsWith('#')) continue;
            var parts = raw.Split(new[] { ',', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var nums = new double[parts.Length];
            bool numeric = true;
            for (int i = 0; i < parts.Length && numeric; i++)
                numeric = double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out nums[i]);
            if (!numeric)
            {
                if (cols.Count == 0)
                {
                    var head = parts.Select(p => p.Trim().ToLowerInvariant().Replace("α", "alpha").Replace("/c", "")).ToList();
                    for (int k = 0; k < names.Length; k++)
                    {
                        int idx = head.FindIndex(h => h == names[k] || h.StartsWith(names[k]));
                        if (idx >= 0) map[k] = idx; else if (head.Count > 0) map[k] = -1;
                    }
                }
                continue;
            }
            while (cols.Count < nums.Length) cols.Add(Enumerable.Repeat(double.NaN, cols.Count == 0 ? 0 : cols[0].Count).ToList());
            for (int i = 0; i < cols.Count; i++) cols[i].Add(i < nums.Length ? nums[i] : double.NaN);
        }
        if (cols.Count == 0 || cols[0].Count == 0) throw new InvalidDataException("У файлі немає числових рядків.");
        return (cols, map);
    }

    private static (double[] X, double[] Y, string Xl, string Yl) PolarAxes(int mode, double[] a, double[] cl, double[] cd, double[] cm) => mode switch
    {
        0 => (a, cl, "α, °", "CL"),
        1 => (a, cd, "α, °", "CD"),
        2 => (cd, cl, "CD", "CL"),
        3 => (a, cl.Zip(cd, (l, d) => d > 0 ? l / d : double.NaN).ToArray(), "α, °", "L / D"),
        _ => (a, cm, "α, °", "CM (c/4)"),
    };

    private static ChartSeries PolarSeries(List<PolarPoint> p, string name, Color c, int mode, bool markers)
    {
        var (x, y, _, _) = PolarAxes(mode, p.Select(q => q.AlphaDeg).ToArray(), p.Select(q => q.CL).ToArray(),
                                     p.Select(q => q.CD).ToArray(), p.Select(q => q.CM).ToArray());
        return new ChartSeries(name, x, y, c, markers);
    }
}
