using System.Text;
using AeroLab.App.Controls;
using AeroLab.App.Rendering;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Вкладка «Гвинт / Вітряк»: теорія елемента лопаті (BEMT) з 3D-моделлю ротора.</summary>
public sealed partial class MainForm
{
    private TabPage _tabRotor = null!;
    private ComboBox _rMode = null!, _rPreset = null!, _rShape = null!, _rMaterial = null!;
    private NumericUpDown _rDiam = null!, _rHub = null!, _rBlades = null!, _rRootC = null!, _rTipC = null!, _rPitch = null!;
    private NumericUpDown _rTsr = null!, _rOffset = null!, _rElems = null!, _rV = null!, _rRpm = null!, _rFill = null!;
    private TextBox _rNaca = null!;
    private Button _rRun = null!, _rTunnel = null!, _rDesign = null!;
    private Label _rInfo = null!, _rShapeInfo = null!;
    private Viewport3D _rView = null!;
    private LineChart _rChart = null!;
    private ComboBox _rChartMode = null!;
    private RotorResult? _rotor;
    private BladeStructureResult? _rotorStruct;
    /// <summary>Перерізи лопаті з конструктора (зберігаються в проєкті).</summary>
    private List<BladeSection>? _rSections;
    private bool _rApplyingPreset;

    private static readonly string[] PropModes =
    {
        "ККД гвинта η(J)", "Коефіцієнти тяги CT і потужності CP (J)", "Тяга T(V)", "Навантаження по радіусу dT/dr", "Кут атаки по радіусу",
        "Хорда й крутка лопаті", "Напруження в лопаті (міцність)",
    };
    private static readonly string[] TurbineModes =
    {
        "Коефіцієнт потужності Cp(λ)", "Коефіцієнт тяги CT(λ)", "Потужність P(об/хв)", "Навантаження по радіусу dT/dr", "Кут атаки і індукція a по радіусу",
        "Хорда й крутка лопаті", "Напруження в лопаті (міцність)",
    };

    private TabPage BuildRotorTab()
    {
        var (tab, side, main) = ToolTab("Гвинт / Вітряк");
        _tabRotor = tab;
        var g = AddGroup(side, "Ротор");
        _rMode = Combo(S(150), "Повітряний гвинт", "Вітрогенератор");
        AddRow(g, "Тип", _rMode);
        _rPreset = Combo(S(300), new[] { "— шаблон: власні параметри —" }.Concat(RotorPresets.All.Select(p => p.Name)).ToArray());
        AddFull(g, _rPreset);
        AddRow(g, "Діаметр, м", _rDiam = Num(0.05m, 300, 1.8m, 3, 0.1m));
        AddRow(g, "Діаметр втулки, м", _rHub = Num(0.005m, 50, 0.25m, 3, 0.05m));
        AddRow(g, "Кількість лопатей", _rBlades = Num(1, 12, 2, 0, 1));
        _rShape = Combo(S(150), "Проста", "Перерізи");
        AddRow(g, "Форма лопаті", _rShape);
        _rDesign = Btn("✎ Конструктор лопаті…", S(300));
        AddFull(g, _rDesign);
        AddFull(g, _rShapeInfo = InfoLabel());
        AddRow(g, "Профіль NACA", _rNaca = new ThemedTextBox { Text = "4412" });
        AddRow(g, "Хорда біля кореня, м", _rRootC = Num(0.001m, 20, 0.16m, 3, 0.01m));
        AddRow(g, "Хорда на кінці, м", _rTipC = Num(0.001m, 20, 0.08m, 3, 0.01m));
        AddRow(g, "Геометричний крок, м", _rPitch = Num(0.01m, 50, 1.5m, 3, 0.05m));
        AddRow(g, "Розрахункова λ (вітряк)", _rTsr = Num(1, 15, 7, 1, 0.5m));
        AddRow(g, "Кут установки, °", _rOffset = Num(-30, 30, 0, 1, 0.5m));
        AddRow(g, "Елементів по радіусу", _rElems = Num(8, 100, 30, 0, 2));
        var m = AddGroup(side, "Маса й міцність лопатей");
        _rMaterial = Combo(S(150), BladeStructure.Materials.Select(x => x.Name).ToArray());
        AddRow(m, "Матеріал", _rMaterial);
        AddRow(m, "Заповнення перерізу, %", _rFill = Num(3, 100, 100, 0, 5));
        AddFull(m, InfoLabel("100 % — суцільна лопать; менше — порожниста (оболонка з лонжероном): маса падає швидше, ніж жорсткість."));
        var o = AddGroup(side, "Режим роботи");
        AddRow(o, "Швидкість потоку, м/с", _rV = Num(0, 500, 50, 2, 1));
        AddRow(o, "Оберти, об/хв", _rRpm = Num(1, 100000, 2400, 0, 50));
        _rRun = Btn("▶ Розрахувати ротор", S(300));
        Primary(_rRun);
        AddFull(o, _rRun);
        _rTunnel = Btn("▶ Продути в 3D-трубі", S(300));
        AddFull(o, _rTunnel);
        AddFull(o, _rInfo = InfoLabel("Густина і в'язкість — з розділу «2. Потік». «Продути в 3D-трубі» — ротор обертається " +
                                      "в потоці LBM (лопаті — лінії сил), сітка — з вкладки «3D-труба»."));

        _rView = new Viewport3D { Dock = DockStyle.Fill };
        (_rChart, _rChartMode, var host) = ChartWithModes(PropModes);
        main.Controls.Add(ViewAndChart(_rView, host, 0.5));
        _rMode.SelectedIndexChanged += (_, _) => OnRotorModeChanged();
        _rPreset.SelectedIndexChanged += (_, _) => SafeRun(ApplyRotorPreset);
        _rShape.SelectedIndexChanged += (_, _) => SafeRun(OnBladeShapeChanged);
        _rDesign.Click += (_, _) => SafeRun(OpenBladeDesigner);
        _rDiam.ValueChanged += (_, _) => UpdateShapeInfo();
        _rHub.ValueChanged += (_, _) => UpdateShapeInfo();
        _rMaterial.SelectedIndexChanged += (_, _) => RecomputeStructure();
        _rFill.ValueChanged += (_, _) => RecomputeStructure();
        _rChartMode.SelectedIndexChanged += (_, _) => UpdateRotorChart();
        _rRun.Click += async (_, _) => await RunRotorAsync();
        _rTunnel.Click += async (_, _) =>
        {
            _cmb3DObject.SelectedIndex = 1;
            await Start3DAsync();
        };
        OnRotorModeChanged();
        return tab;
    }

    private bool RotorIsProp => _rMode.SelectedIndex == 0;
    private bool RotorHasSections => _rShape.SelectedIndex == 1 && _rSections is { Count: >= 2 };

    private void OnRotorModeChanged()
    {
        bool prop = RotorIsProp;
        if (!_rApplyingPreset)
        {
            if (prop)
            {
                _rDiam.Value = 1.8m; _rHub.Value = 0.25m; _rBlades.Value = 2; _rNaca.Text = "4412"; _rV.Value = 50; _rRpm.Value = 2400;
            }
            else
            {
                _rDiam.Value = 10; _rHub.Value = 1; _rBlades.Value = 3; _rNaca.Text = "4412"; _rV.Value = 8;
                _rRpm.Value = Math.Round((decimal)(7 * 8 / 5.0 * 60 / (2 * Math.PI)));
            }
            _rSections = null;
            _rShape.SelectedIndex = 0;
            _rPreset.SelectedIndex = 0;
        }
        _rChartMode.Items.Clear();
        _rChartMode.Items.AddRange(prop ? PropModes : TurbineModes);
        _rChartMode.SelectedIndex = 0;
        _rotor = null;
        _rotorStruct = null;
        UpdateBladeShapeControls();
        UpdateRotorChart();
    }

    /// <summary>Поля простої лопаті доступні лише для неї; конструктор — для лопаті з перерізами.</summary>
    private void UpdateBladeShapeControls()
    {
        bool prop = RotorIsProp, simple = _rShape.SelectedIndex == 0;
        _rRootC.Enabled = _rTipC.Enabled = _rPitch.Enabled = prop && simple;
        _rTsr.Enabled = !prop && simple;
        _rNaca.Enabled = simple;
        UpdateShapeInfo();
    }

    private void UpdateShapeInfo()
    {
        if (_rShapeInfo == null) return;
        if (!RotorHasSections)
        {
            _rShapeInfo.Text = RotorIsProp
                ? "Проста лопать: лінійна хорда, сталий крок, один профіль. «Перерізи» — довільна хорда, крутка, профілі й стріловидність."
                : "Проста лопать: оптимальна за Шмітцом для заданої λ. «Перерізи» — власна форма лопаті.";
            return;
        }
        var s = _rSections!;
        double R = D(_rDiam) / 2;
        double cMax = s.Max(x => x.ChordFrac) * R;
        bool swept = s.Any(x => Math.Abs(x.SweepFrac) > 1e-4);
        var g = new RotorGeometry { Diameter = D(_rDiam), Sections = s, Naca = _rNaca.Text.Trim() };
        _rShapeInfo.Text = $"{s.Count} перерізів, {g.ProfileLabel}; хорда до {cMax * 1000:0.#} мм, " +
                           $"крутка {s[0].BetaDeg:0.#}° → {s[^1].BetaDeg:0.#}°" + (swept ? $", стріловидність кінця {s[^1].SweepFrac * R * 1000:0} мм" : "");
    }

    private void OnBladeShapeChanged()
    {
        if (_rApplyingPreset) return;
        if (_rShape.SelectedIndex == 1 && _rSections is not { Count: >= 2 })
        {
            // перехід до перерізів: стартова таблиця відтворює поточну просту лопать
            var g = ReadRotorGeometry(simpleOnly: true);
            IReadOnlyList<(double R, double Chord, double BetaDeg)>? st = null;
            if (!RotorIsProp)
            {
                Cursor = Cursors.WaitCursor;
                try
                {
                    var aero = Bemt.BuildAirfoils(g, ReadFluid(), D(_rV), D(_rRpm));
                    double rh = Math.Clamp(g.HubDiameter / 2, 0.01 * g.Radius, 0.6 * g.Radius);
                    st = Bemt.Stations(g, aero, Enumerable.Range(0, 41).Select(k => rh + (g.Radius - rh) * k / 40).ToArray());
                }
                finally { Cursor = Cursors.Default; }
            }
            _rSections = BladeShape.FromSimple(g, st);
        }
        _rotor = null;
        _rotorStruct = null;
        UpdateBladeShapeControls();
        UpdateRotorChart();
    }

    private void OpenBladeDesigner()
    {
        if (_rShape.SelectedIndex != 1) _rShape.SelectedIndex = 1; // створить стартові перерізи
        if (_rSections is not { Count: >= 2 }) return;
        using var dlg = new BladeDesignerForm(_rSections, D(_rDiam), D(_rHub), $"D = {D(_rDiam):G4} м, {(int)_rBlades.Value} лоп.");
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _rSections = dlg.Sections;
        _rPreset.SelectedIndex = 0;
        UpdateShapeInfo();
        _status.Text = "Лопать змінено — натисніть «Розрахувати ротор».";
    }

    private void ApplyRotorPreset()
    {
        int i = _rPreset.SelectedIndex - 1;
        if (i < 0 || _rApplyingPreset) return;
        var p = RotorPresets.All[i];
        var g = p.Geometry;
        _rApplyingPreset = true;
        try
        {
            _rMode.SelectedIndex = g.Mode == RotorMode.Propeller ? 0 : 1;
            _rDiam.Value = (decimal)g.Diameter;
            _rHub.Value = (decimal)g.HubDiameter;
            _rBlades.Value = g.Blades;
            _rNaca.Text = g.Naca;
            _rPitch.Value = Math.Clamp((decimal)g.Pitch, _rPitch.Minimum, _rPitch.Maximum);
            double R = g.Radius, rh = g.HubDiameter / 2;
            _rRootC.Value = Math.Clamp((decimal)Math.Round(BladeShape.ChordFrac(g.Sections!, rh / R) * R, 3), _rRootC.Minimum, _rRootC.Maximum);
            _rTipC.Value = Math.Clamp((decimal)Math.Round(BladeShape.ChordFrac(g.Sections!, 0.95) * R, 3), _rTipC.Minimum, _rTipC.Maximum);
            _rTsr.Value = (decimal)g.DesignTsr;
            _rOffset.Value = 0;
            _rV.Value = (decimal)p.Velocity;
            _rRpm.Value = (decimal)p.Rpm;
            _rMaterial.SelectedIndex = p.Material;
            _rFill.Value = (decimal)p.FillPercent;
            _rSections = g.Sections!.ToList();
            _rShape.SelectedIndex = 1;
        }
        finally { _rApplyingPreset = false; }
        _rotor = null;
        _rotorStruct = null;
        UpdateBladeShapeControls();
        UpdateRotorChart();
        _status.Text = $"Шаблон «{p.Name}»: {p.Note} Натисніть «Розрахувати ротор».";
    }

    /// <summary>Геометрія ротора з полів вкладки (з перевіркою). simpleOnly — без таблиці перерізів.</summary>
    private RotorGeometry ReadRotorGeometry(bool simpleOnly = false)
    {
        var g = new RotorGeometry
        {
            Mode = RotorIsProp ? RotorMode.Propeller : RotorMode.WindTurbine, Diameter = D(_rDiam), HubDiameter = D(_rHub),
            Blades = (int)_rBlades.Value, Naca = _rNaca.Text.Trim(), RootChord = D(_rRootC), TipChord = D(_rTipC),
            Pitch = D(_rPitch), DesignTsr = D(_rTsr), PitchOffsetDeg = D(_rOffset), Elements = (int)_rElems.Value,
            Sections = !simpleOnly && RotorHasSections ? _rSections!.ToList() : null,
        };
        if (g.HubDiameter >= g.Diameter * 0.8) throw new ArgumentException("Втулка завелика відносно діаметра ротора.");
        if (g.HasSections)
        {
            if (BladeShape.Validate(g.Sections!) is { } err) throw new ArgumentException("Перерізи лопаті: " + err);
        }
        else ShapeFactory.Naca4(g.Naca, 1, 40);
        return g;
    }

    private BladeStructureResult? ComputeStructure(RotorResult r)
    {
        try { return BladeStructure.Analyze(r, BladeStructure.Materials[Math.Max(0, _rMaterial.SelectedIndex)], D(_rFill)); }
        catch (Exception) { return null; }
    }

    private void RecomputeStructure()
    {
        if (_rotor == null) return;
        _rotorStruct = ComputeStructure(_rotor);
        ShowRotor();
    }

    private async Task RunRotorAsync()
    {
        try
        {
            var g = ReadRotorGeometry();
            var fluid = ReadFluid();
            double v = D(_rV), rpm = D(_rRpm);
            _rRun.Enabled = false;
            _status.Text = g.HasSections
                ? "BEMT: таблиці профілів перерізів (кожен при своєму Re) і розв'язок елементів лопаті…"
                : "BEMT: таблиця профілю і розв'язок елементів лопаті…";
            _rotor = await Task.Run(() => Bemt.Analyze(g, fluid, v, rpm));
            _rotorStruct = ComputeStructure(_rotor);
            ShowRotor();
            UpdateReport();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _rRun.Enabled = true; }
    }

    private void ShowRotor()
    {
        var r = _rotor;
        if (r == null) return;
        var p = r.Point;
        var sb = new StringBuilder();
        if (r.Rotor.Mode == RotorMode.Propeller)
        {
            sb.AppendLine($"Тяга T = {p.Thrust:G5} Н;  момент Q = {p.Torque:G5} Н·м");
            sb.AppendLine($"Потужність на валу P = {p.Power / 1000:G4} кВт");
            sb.AppendLine($"ККД η = {p.Efficiency:0.000};  J = V/(nD) = {p.AdvanceOrTsr:0.000}");
            sb.AppendLine($"CT = {p.CT:0.0000}, CP = {p.CP:0.0000}");
            if (p.Power > 0 && p.V < 1e-6)
            {
                double fom = Math.Pow(Math.Max(p.Thrust, 0), 1.5) / (p.Power * Math.Sqrt(2 * ReadFluid().Density * Math.PI * Math.Pow(r.Rotor.Radius, 2)));
                sb.AppendLine($"Статичний режим: якість висіння FOM = {fom:0.000}");
            }
        }
        else
        {
            sb.AppendLine($"Потужність P = {p.Power / 1000:G4} кВт;  Cp = {p.CP:0.000} (Бетц: 0.593)");
            sb.AppendLine($"Тяга на башту T = {p.Thrust:G5} Н;  CT = {p.CT:0.000}");
            sb.AppendLine($"Швидохідність λ = ΩR/V = {p.AdvanceOrTsr:0.00};  момент {p.Torque:G5} Н·м");
            if (r.Sweep.Count > 0)
            {
                var best = r.Sweep.MaxBy(s => s.CP)!;
                sb.AppendLine($"Оптимум серії: Cp = {best.CP:0.000} при λ = {best.AdvanceOrTsr:0.0} ({best.Rpm:0} об/хв)");
            }
        }
        sb.AppendLine($"Re(0.75R) = {r.Reynolds:0.##E+0};  Мах кінця лопаті {r.TipMach:0.00}");
        if (_rotorStruct is { } st)
        {
            string Mass(double kg) => kg >= 1000 ? $"{kg / 1000:0.##} т" : kg >= 1 ? $"{kg:0.##} кг" : $"{kg * 1000:0.#} г";
            sb.AppendLine($"Маса лопаті {Mass(st.BladeMass)} (ротора {Mass(st.RotorMass)}), {st.Material.Name}, заповнення {st.FillPercent:0} %");
            sb.AppendLine($"Біля кореня: відцентрова сила {st.RootCentrifugal / 1000:G4} кН, згинальний момент {st.RootFlapMoment:G4} Н·м");
            string verdict = st.SafetyFactor >= 2 ? "достатній" : st.SafetyFactor >= 1.3 ? "малий" : "⚠ лопать зруйнується";
            sb.AppendLine($"Найбільше напруження {st.MaxStressMPa:G3} МПа на r = {st.MaxStressR:G3} м; запас міцності {st.SafetyFactor:0.0} ({verdict})");
            sb.AppendLine($"Момент інерції {st.Inertia:G3} кг·м², енергія обертання {st.SpinEnergy / 1000:G3} кДж");
        }
        foreach (var n in r.Notes) sb.AppendLine("• " + n);
        _rInfo.Text = sb.ToString();
        _rView.Caption = $"{(r.Rotor.Mode == RotorMode.Propeller ? "Гвинт" : "Вітряк")} {r.Rotor.ProfileLabel}, {r.Rotor.Blades} лоп. · колір — навантаження dT/dr";
        _rView.SetScene(BuildRotorScene(r), true);
        UpdateRotorChart();
        _status.Text = r.Rotor.Mode == RotorMode.Propeller
            ? $"Гвинт: T = {p.Thrust:0} Н, P = {p.Power / 1000:0.0} кВт, η = {p.Efficiency:0.000}"
            : $"Вітряк: P = {p.Power / 1000:0.00} кВт, Cp = {p.CP:0.000}";
    }

    private static Scene3D BuildRotorScene(RotorResult r)
    {
        var scene = new Scene3D();
        var g = r.Rotor;
        var el = r.Elements;
        double maxLoad = Math.Max(1e-9, el.Max(e => Math.Abs(e.DTdr)));
        var lut = ColorMaps.Turbo;
        double rh = Math.Clamp(g.HubDiameter / 2, 0.01 * g.Radius, 0.6 * g.Radius);
        const int pts = 36;
        RotorDrawing.Station St(double rr, BladeElement e) =>
            new(rr, e.Chord, e.BetaDeg, ColorMaps.Lookup(lut, Math.Abs(e.DTdr), 0, maxLoad), -g.SweepAt(rr) / rr,
                g.HasSections ? RotorDrawing.ShapeAt(g, rr, pts) : null);
        var stations = new List<RotorDrawing.Station> { St(rh, el[0]) };
        foreach (var e in el) stations.Add(St(e.R, e));
        stations.Add(St(g.Radius, el[^1]));
        RotorDrawing.AddBlades(scene, new Vec3(0, 0, 0), stations, g.Blades, 0, g.Mode == RotorMode.Propeller,
                               g.HasSections ? g.Sections![0].Naca : g.Naca, pts);
        // втулка (обтічник)
        var hub = MeshBuilder.Sphere(Math.Max(rh, 0.04 * g.Radius) * 1.05, 24);
        int hubColor = Color.FromArgb(170, 175, 185).ToArgb();
        for (int t = 0; t < hub.TriangleCount; t++)
            scene.Triangles.Add(new Tri3
            {
                A = hub.Vertices[hub.Indices[3 * t]], B = hub.Vertices[hub.Indices[3 * t + 1]], C = hub.Vertices[hub.Indices[3 * t + 2]],
                Color = hubColor, Lit = true,
            });
        // вісь і напрям потоку
        double R = g.Radius;
        int axis = Color.FromArgb(120, 200, 255).ToArgb();
        scene.Lines.Add(new Line3(new[] { new Vec3(-1.2 * R, 0, 0), new Vec3(1.2 * R, 0, 0) }, new[] { Color.FromArgb(90, 90, 100).ToArgb() }));
        foreach (double yy in new[] { -0.7, 0.0, 0.7 })
            scene.Lines.Add(new Line3(new[] { new Vec3(-1.6 * R, yy * R, 1.1 * R), new Vec3(-0.9 * R, yy * R, 1.1 * R) }, new[] { axis }));
        scene.Min = new Vec3(-0.3 * R, -0.85 * R, -0.85 * R);
        scene.Max = new Vec3(0.3 * R, 0.85 * R, 0.85 * R);
        scene.ColorBarLut = lut;
        scene.ColorMin = 0;
        scene.ColorMax = maxLoad;
        scene.ColorBarLabel = "dT/dr, Н/м";
        return scene;
    }

    private void UpdateRotorChart()
    {
        var r = _rotor;
        if (r == null) { _rChart.Clear(); return; }
        bool prop = r.Rotor.Mode == RotorMode.Propeller;
        var sw = r.Sweep;
        var x = sw.Select(p => p.AdvanceOrTsr).ToArray();
        var rr = r.Elements.Select(e => e.R / r.Rotor.Radius).ToArray();
        string t = r.Rotor.HasSections
            ? $"{(prop ? "Гвинт" : "Вітряк")} D = {r.Rotor.Diameter:G3} м, {r.Rotor.Blades} лоп., {r.Rotor.ProfileLabel}, {r.Point.Rpm:0} об/хв, V = {r.Point.V:G3} м/с"
            : prop ? $"Гвинт D = {r.Rotor.Diameter:G3} м, крок {r.Rotor.Pitch:G3} м, {r.Point.Rpm:0} об/хв"
                   : $"Вітряк D = {r.Rotor.Diameter:G3} м, λ розр. = {r.Rotor.DesignTsr:0.#}, V = {r.Point.V:G3} м/с";
        switch (_rChartMode.SelectedIndex)
        {
            case 0:
                if (prop)
                    _rChart.SetData(t, "J = V/(nD)", "η", false, new ChartSeries("ККД", x, sw.Select(p => p.Efficiency).ToArray(), Green, true));
                else
                    _rChart.SetData(t, "λ = ΩR/V", "Cp", false, new ChartSeries("Cp", x, sw.Select(p => p.CP).ToArray(), Green, true),
                        new ChartSeries("Межа Бетца", new[] { x.FirstOrDefault(), x.LastOrDefault() }, new[] { 16.0 / 27, 16.0 / 27 }, Color.Gray));
                break;
            case 1:
                if (prop)
                    _rChart.SetData(t, "J", "коефіцієнт", false, new ChartSeries("CT", x, sw.Select(p => p.CT).ToArray(), Blue, true),
                        new ChartSeries("CP", x, sw.Select(p => p.CP).ToArray(), Red, true));
                else
                    _rChart.SetData(t, "λ", "CT", false, new ChartSeries("CT", x, sw.Select(p => p.CT).ToArray(), Blue, true));
                break;
            case 2:
                if (prop)
                    _rChart.SetData(t, "V, м/с", "T, Н", false, new ChartSeries("Тяга", sw.Select(p => p.V).ToArray(), sw.Select(p => p.Thrust).ToArray(), Blue, true));
                else
                    _rChart.SetData(t, "об/хв", "P, кВт", false, new ChartSeries("Потужність", sw.Select(p => p.Rpm).ToArray(),
                                                                                  sw.Select(p => p.Power / 1000).ToArray(), Red, true));
                break;
            case 3:
                _rChart.SetData(t, "r / R", "dT/dr, Н/м", false, new ChartSeries("Навантаження", rr, r.Elements.Select(e => e.DTdr).ToArray(), Blue, true));
                break;
            case 4:
                if (prop)
                    _rChart.SetData(t, "r / R", "α, °", false, new ChartSeries("Кут атаки", rr, r.Elements.Select(e => e.AlphaDeg).ToArray(), Orange, true));
                else
                    _rChart.SetData(t, "r / R", "α, ° / a·10", false,
                        new ChartSeries("Кут атаки, °", rr, r.Elements.Select(e => e.AlphaDeg).ToArray(), Orange, true),
                        new ChartSeries("Осьова індукція a × 10", rr, r.Elements.Select(e => e.AxialInduction * 10).ToArray(), Blue, true));
                break;
            case 5:
            {
                double R = r.Rotor.Radius;
                _rChart.SetData(t, "r / R", "β, ° / хорда c/R × 100", false,
                    new ChartSeries("Кут лопаті β, °", rr, r.Elements.Select(e => e.BetaDeg).ToArray(), Blue),
                    new ChartSeries("Хорда c/R × 100", rr, r.Elements.Select(e => e.Chord / R * 100).ToArray(), Green),
                    new ChartSeries("Стріловидність s/R × 100", rr, r.Elements.Select(e => r.Rotor.SweepAt(e.R) / R * 100).ToArray(), Orange));
                break;
            }
            default:
            {
                if (_rotorStruct is not { Stations.Count: > 0 } st) { _rChart.Clear(); break; }
                var xs = st.Stations.Select(s => s.R / r.Rotor.Radius).ToArray();
                _rChart.SetData($"{t} · {st.Material.Name}, заповнення {st.FillPercent:0} %", "r / R", "σ, МПа", false,
                    new ChartSeries("Напруження σ", xs, st.Stations.Select(s => s.StressMPa).ToArray(), Red, true),
                    new ChartSeries("від відцентрової сили", xs, st.Stations.Select((s, k) => s.Centrifugal / CentrifugalArea(r, st, k) / 1e6).ToArray(), Blue),
                    new ChartSeries("Допустиме", new[] { xs[0], xs[^1] }, new[] { st.Material.StrengthMPa, st.Material.StrengthMPa }, Color.Gray),
                    new ChartSeries("Допустиме / 2 (запас 2)", new[] { xs[0], xs[^1] }, new[] { st.Material.StrengthMPa / 2, st.Material.StrengthMPa / 2 }, Color.Silver));
                break;
            }
        }
    }

    /// <summary>Площа несучого перерізу на станції k (для частки напруження від відцентрової сили).</summary>
    private static double CentrifugalArea(RotorResult r, BladeStructureResult st, int k)
    {
        var e = r.Elements[k];
        var pr = BladeStructure.PropsAt(r.Rotor, st.Stations[k].R);
        return Math.Max(1e-12, st.FillPercent / 100 * pr.Area * e.Chord * e.Chord);
    }
}
