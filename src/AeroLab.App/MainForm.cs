using AeroLab.App.Controls;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>
/// Головне вікно: верхня панель (проєкт, експорт, тема), бічна навігація сторінками, ліва панель параметрів
/// задачі з картками, що згортаються, і робоча область. Розмітка будується в коді; кольори — з <see cref="Theme"/>.
/// </summary>
public sealed partial class MainForm : Form
{
    // ---- геометрія
    private ComboBox _cmbShape = null!, _cmbMeshAxes = null!;
    private TextBox _txtNaca = null!;
    private NumericUpDown _numLength = null!, _numHeight = null!, _numSpan = null!, _numScale = null!;
    private NumericUpDown _numRotX = null!, _numRotY = null!, _numRotZ = null!, _numPanels = null!;
    private CheckBox _chkLifting = null!;
    private Button _btnImport = null!, _btnApplyGeometry = null!;
    private Label _lblImport = null!;

    // ---- потік
    private ComboBox _cmbFluid = null!, _cmbTransition = null!;
    private NumericUpDown _numAltitude = null!, _numVelocity = null!, _numAlpha = null!;
    private TextBox _txtDensity = null!, _txtViscosity = null!, _txtSound = null!;
    private Label _lblFlowInfo = null!;

    // ---- розрахунок
    private Button _btnAnalyze = null!, _btnPolar = null!, _btnSpeed = null!;
    private NumericUpDown _numAlphaFrom = null!, _numAlphaTo = null!, _numAlphaStep = null!;
    private NumericUpDown _numVFrom = null!, _numVTo = null!, _numVStep = null!;
    private CheckBox _chkFiniteSpan = null!, _chkCompressibility = null!, _chkViscous = null!;

    // ---- LBM
    private ComboBox _cmbLbmRes = null!, _cmbLbmBoundary = null!;
    private NumericUpDown _numClearance = null!;
    private Button _btnLbmStart = null!, _btnLbmStop = null!;
    private Label _lblLbmInfo = null!;

    // ---- візуалізація
    private TabControl _tabs = null!;
    private TabPage _tabField = null!, _tabCp = null!, _tabPolar = null!, _tabSpeed = null!, _tabLbm = null!, _tabReport = null!;
    private FieldView _fieldView = null!;
    private ComboBox _cmbFieldMode = null!, _cmbFieldSource = null!, _cmbPolarMode = null!, _cmbSpeedMode = null!;
    private CheckBox _chkStreamlines = null!, _chkParticles = null!;
    private LineChart _cpChart = null!, _polarChart = null!, _speedChart = null!, _lbmChart = null!;
    private TextBox _txtReport = null!;
    private ToolStripStatusLabel _status = null!;
    private ToolStripProgressBar _progress = null!;

    // ---- оболонка
    private NavRail _nav = null!;
    private ParamsPanel _params = null!;
    private HeaderBar _header = null!;
    private StatusStrip _statusStrip = null!;
    private ContextMenuStrip _themeMenu = null!, _exportMenu = null!;
    private ThemedButton _btnQuickTheme = null!;
    private readonly List<Bitmap> _menuImages = new();

    public MainForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Segoe UI", 9f);
        Text = "AeroLab — аеродинамічні розрахунки та віртуальна аеротруба";
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, S(1600), S(960));
        Size = new Size(Math.Min(S(1600), work.Width - 16), Math.Min(S(960), work.Height - 16));
        MinimumSize = new Size(Math.Min(S(1000), work.Width - 16), Math.Min(S(650), work.Height - 16));
        StartPosition = FormStartPosition.CenterScreen;
        BuildUi();
        WireEvents();
        OnShapeChanged(this, EventArgs.Empty);
        OnFluidChanged(this, EventArgs.Empty);
        ApplyGeometry();
        ApplyTheme();
        Theme.Changed += OnThemeChanged;
        Lang.Apply(this);
        Lang.Apply(_exportMenu);
        Lang.Apply(_themeMenu);
        Lang.Apply(_examplesMenu);
        Lang.Changed += OnLanguageChanged;
        FormClosed += (_, _) => { Theme.Changed -= OnThemeChanged; Lang.Changed -= OnLanguageChanged; };
    }

    private int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    private void BuildUi()
    {
        SuspendLayout();

        // ======== робоча область: сторінки без ярликів (вибір — у бічній навігації)
        _tabs = new PagesHost { Dock = DockStyle.Fill };

        _tabField = new TabPage("Поле потоку");
        _fieldView = new FieldView { Dock = DockStyle.Fill };
        _cmbFieldMode = Combo(S(200), "Швидкість |V|/V∞", "Коефіцієнт тиску Cp", "Завихореність ω");
        _cmbFieldSource = Combo(S(190), "Панельний метод", "LBM (аеротруба)");
        _chkStreamlines = Check("Лінії течії", true);
        _chkParticles = Check("Частинки", true);
        _btnGif2D = MakeGifButton();
        _tabField.Controls.Add(_fieldView);
        _tabField.Controls.Add(Strip(Lbl("Величина"), _cmbFieldMode, Lbl("Джерело"), _cmbFieldSource, _chkStreamlines, _chkParticles, _btnGif2D));

        _tabCp = new TabPage("Розподіл Cp");
        _cpChart = new LineChart { Dock = DockStyle.Fill };
        _tabCp.Controls.Add(_cpChart);
        var cpExp = Btn("Експеримент Cp (CSV)…", S(180));
        var cpExpClear = Btn("Прибрати експеримент", S(160));
        cpExp.Click += (_, _) => SafeRun(LoadCpExperiment);
        cpExpClear.Click += (_, _) => { _cpExp = null; UpdateCpChart(); };
        _tabCp.Controls.Add(Strip(cpExp, cpExpClear));

        _tabPolar = new TabPage("Поляра");
        _polarChart = new LineChart { Dock = DockStyle.Fill };
        _cmbPolarMode = Combo(S(230), "CL(α)", "CD(α)", "CL(CD) — поляра Лілієнталя", "Якість L/D(α)", "CM(α)");
        var cmpAdd = Btn("＋ До порівняння", S(140));
        var cmpClear = Btn("Очистити порівняння", S(150));
        var expLoad = Btn("Експеримент (CSV)…", S(150));
        var expClear = Btn("Прибрати експеримент", S(160));
        cmpAdd.Click += (_, _) => SafeRun(AddPolarToCompare);
        cmpClear.Click += (_, _) => { _polarCompare.Clear(); UpdatePolarChart(); };
        expLoad.Click += (_, _) => SafeRun(LoadPolarExperiment);
        expClear.Click += (_, _) => { _polarExp = null; UpdatePolarChart(); };
        _tabPolar.Controls.Add(_polarChart);
        _tabPolar.Controls.Add(Strip(Lbl("Графік"), _cmbPolarMode, cmpAdd, cmpClear, expLoad, expClear));

        _tabSpeed = new TabPage("Серія швидкостей");
        _speedChart = new LineChart { Dock = DockStyle.Fill };
        _cmbSpeedMode = Combo(S(260), "Сила опору D(V)", "Підйомна сила L(V)", "CD(Re)", "CD за міделем (V)");
        _tabSpeed.Controls.Add(_speedChart);
        _tabSpeed.Controls.Add(Strip(Lbl("Графік"), _cmbSpeedMode));

        _tabLbm = new TabPage("LBM: збіжність");
        _lbmChart = new LineChart { Dock = DockStyle.Fill, EmptyText = "Запустіть аеротрубу LBM (розділ «4» на панелі параметрів)." };
        _tabLbm.Controls.Add(_lbmChart);

        _tabReport = new TabPage("Звіт");
        _txtReport = new ThemedTextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, Font = new Font("Consolas", 10f), BorderStyle = BorderStyle.None,
        };
        _tabReport.Controls.Add(_txtReport);

        var tab3D = BuildTunnel3DTab();
        var tabPanel3D = BuildPanel3DTab();
        var tabWing = BuildWingTab();
        var tabTraj = BuildTrajectoryTab();
        var tabPerf = BuildPerformanceTab();
        var tabRotor = BuildRotorTab();
        var tabOpt = BuildOptimizeTab();
        _tabs.TabPages.AddRange(new[]
        {
            _tabField, tab3D, tabPanel3D, _tabCp, _tabPolar, _tabSpeed, _tabLbm, tabWing, tabTraj, tabPerf, tabRotor, tabOpt, _tabReport,
        });

        _nav = new NavRail(_tabs);
        _nav.AddGroup("Аналіз обтікання",
            new(Glyphs.Flow, "Поле потоку", _tabField), new(Glyphs.Cube, "3D-аеротруба", tab3D),
            new(Glyphs.Contrast, "3D-панелі", tabPanel3D),
            new(Glyphs.AreaChart, "Розподіл тиску Cp", _tabCp), new(Glyphs.Pulse, "Поляра", _tabPolar),
            new(Glyphs.Speed, "Серія швидкостей", _tabSpeed), new(Glyphs.Converge, "LBM: збіжність", _tabLbm));
        _nav.AddGroup("Інструменти",
            new(Glyphs.Plane, "Крило 3D (VLM)", tabWing), new(Glyphs.Send, "Траєкторія", tabTraj),
            new(Glyphs.Car, "Авто / Літак", tabPerf), new(Glyphs.Rotor, "Гвинт / Вітряк", tabRotor),
            new(Glyphs.Sliders, "Оптимізація профілю", tabOpt));
        _nav.AddGroup("Результати", new NavRail.Item(Glyphs.Report, "Звіт", _tabReport));

        // ======== ліва панель параметрів задачі
        _params = new ParamsPanel(S(384), "Параметри задачі");
        var left = _params.Body;

        var g = AddGroup(left, "1. Геометрія об'єкта");
        _cmbShape = Combo(S(150), "Профіль NACA 4", "Циліндр", "Еліпс", "Конус (переріз)", "Кузов авто (купе)",
                          "Прямокутник / пластина", "Імпорт профілю (.dat/.csv)", "Імпорт 3D (Blender, glTF, OBJ, STL, PLY)");
        AddRow(g, "Тип об'єкта", _cmbShape);
        AddRow(g, "Код NACA (4 цифри)", _txtNaca = new ThemedTextBox { Text = "2412" });
        AddRow(g, "Довжина / хорда, м", _numLength = Num(0.001m, 1000, 1, 3, 0.1m));
        AddRow(g, "Висота / діаметр, м", _numHeight = Num(0.001m, 1000, 0.3m, 3, 0.05m));
        AddRow(g, "Розмах / ширина, м", _numSpan = Num(0.001m, 1000, 5, 3, 0.1m));
        AddRow(g, "Масштаб", _numScale = Num(0.001m, 1000, 1, 3, 0.1m));
        _cmbMeshAxes = Combo(S(150), "Авто (за файлом)", "X — потік, Y — вгору", "Z — вгору (Blender, CAD)", "Y — вгору (glTF, OBJ)");
        AddRow(g, "Осі 3D-файлу", _cmbMeshAxes);
        AddRow(g, "3D поворот X, °", _numRotX = Num(-180, 180, 0, 1, 90));
        AddRow(g, "3D поворот Y, °", _numRotY = Num(-180, 180, 0, 1, 90));
        AddRow(g, "3D поворот Z, °", _numRotZ = Num(-180, 180, 0, 1, 90));
        AddRow(g, "Кількість панелей", _numPanels = Num(40, 400, 160, 0, 20));
        _chkLifting = Check("Гостра задня кромка (умова Кутти)");
        AddFull(g, _chkLifting);
        _btnImport = Btn("Імпорт файлу…");
        _btnApplyGeometry = Btn("⟳ Оновити геометрію");
        AddFull(g, Buttons(_btnImport, _btnApplyGeometry));
        _lblImport = Theme.Role(new Label { AutoSize = true, MaximumSize = new Size(S(320), 0), Text = "Файл не вибрано" }, TextRole.Muted);
        AddFull(g, _lblImport);
        BuildCarShapeGroup(left);

        var f = AddGroup(left, "2. Потік і середовище");
        _cmbFluid = Combo(S(150), "Повітря (рівень моря)", "Повітря (МСА, висота)", "Вода (20 °C)", "Користувацьке");
        AddRow(f, "Середовище", _cmbFluid);
        AddRow(f, "Висота МСА, м", _numAltitude = Num(0, 20000, 0, 0, 500));
        AddRow(f, "Швидкість V, м/с", _numVelocity = Num(0.01m, 2000, 30, 2, 1));
        AddRow(f, "Кут атаки α, °", _numAlpha = Num(-90, 90, 4, 2, 1));
        AddRow(f, "Густина ρ, кг/м³", _txtDensity = new ThemedTextBox());
        AddRow(f, "В'язкість μ, Па·с", _txtViscosity = new ThemedTextBox());
        AddRow(f, "Швидкість звуку, м/с", _txtSound = new ThemedTextBox());
        _cmbTransition = Combo(S(150), "Авто (за Re, Мішель)", "Ламінарний", "Турбулентний");
        AddRow(f, "Режим прим. шару", _cmbTransition);
        _lblFlowInfo = InfoLabel();
        AddFull(f, _lblFlowInfo);

        var a = AddGroup(left, "3. Розрахунок (панельний метод)");
        _chkFiniteSpan = Check("3D-поправки скінченного розмаху", true);
        _chkCompressibility = Check("Стисливість (П–Г, хвильовий опір, надзвук)", true);
        _chkViscous = Check("В'язко-нев'язка взаємодія (як XFOIL)", true);
        AddFull(a, _chkFiniteSpan);
        AddFull(a, _chkCompressibility);
        AddFull(a, _chkViscous);
        _btnAnalyze = Btn("▶ Розрахувати", S(312));
        Primary(_btnAnalyze);
        AddFull(a, _btnAnalyze);
        AddRow(a, "α від / до, °", Pair(_numAlphaFrom = Num(-30, 60, -4, 1, 1), _numAlphaTo = Num(-30, 60, 18, 1, 1)));
        AddRow(a, "крок α, °", _numAlphaStep = Num(0.1m, 10, 1, 1, 0.5m));
        AddFull(a, _btnPolar = Btn("Побудувати поляру", S(312)));
        AddRow(a, "V від / до, м/с", Pair(_numVFrom = Num(0.1m, 2000, 5, 1, 5), _numVTo = Num(0.1m, 2000, 80, 1, 5)));
        AddRow(a, "крок V, м/с", _numVStep = Num(0.1m, 500, 5, 1, 1));
        AddFull(a, _btnSpeed = Btn("Серія за швидкістю", S(312)));

        var l = AddGroup(left, "4. Аеротруба 2D (Lattice Boltzmann)");
        _cmbLbmRes = Combo(S(150), "Швидко 300×128", "Стандарт 420×180", "Детально 600×256");
        _cmbLbmRes.SelectedIndex = 1;
        AddRow(l, "Сітка", _cmbLbmRes);
        _cmbLbmBoundary = Combo(S(150), "Вільний потік", "Стінки труби", "Підлога (авто)");
        AddRow(l, "Межі", _cmbLbmBoundary);
        AddRow(l, "Кліренс (підлога), м", _numClearance = Num(0, 10, 0.12m, 3, 0.01m));
        _btnLbmStart = Btn("▶ Старт / скинути", S(154));
        _btnLbmStop = Btn("■ Стоп", S(154));
        _btnLbmStop.Enabled = false;
        AddFull(l, Buttons(_btnLbmStart, _btnLbmStop));
        _lblLbmInfo = Theme.Role(new Label { AutoSize = true, MaximumSize = new Size(S(320), 0), Text = "Не запущено" }, TextRole.Muted);
        AddFull(l, _lblLbmInfo);

        foreach (var (c, tip) in new (Control, string)[]
                 {
                     (_chkLifting, "Для профілів крила: потік сходить із гострої задньої кромки, що й створює циркуляцію та підйомну силу."),
                     (_chkFiniteSpan, "Крило скінченного розмаху: індуктивний опір і менший нахил CL(α) за подовженням (поправки Прандтля)."),
                     (_chkCompressibility, "Поправка Прандтля–Глауерта на стисливість, хвильовий опір біля M ≈ 1 і надзвукова теорія."),
                     (_chkViscous, "Для профілів: товщина витіснення примежового шару «потовщує» профіль і змінює тиск — розрахунок повторюється до збіжності, як у XFOIL. CL стає реалістичнішим (зазвичай на 3–10 % менший за нев'язкий)."),
                     (_btnAnalyze, "Розрахунок обтікання панельним методом при заданих швидкості й куті атаки: Cp, CL, CD, CM і поле потоку."),
                     (_btnPolar, "Серія розрахунків за кутом атаки: CL(α), CD(α), якість L/D."),
                     (_btnSpeed, "Серія розрахунків за швидкістю: сили опору й підйому та CD(Re)."),
                     (_btnLbmStart, "Віртуальна аеротруба 2D: метод ґраткових рівнянь Больцмана, видно вихори й слід за тілом у реальному часі."),
                 })
            Theme.Tips.SetToolTip(c, tip);

        BuildHeader();

        // ======== рядок стану
        _statusStrip = new StatusStrip { SizingGrip = false, Padding = new Padding(S(10), 0, S(10), 0) };
        _status = new ToolStripStatusLabel("Готово") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _progress = new ToolStripProgressBar { Visible = false, Size = new Size(S(160), S(16)) };
        _statusStrip.Items.Add(_status);
        _statusStrip.Items.Add(_progress);

        Controls.Add(_tabs);
        Controls.Add(_params);
        Controls.Add(_nav);
        Controls.Add(_header);
        Controls.Add(_statusStrip);

        _nav.Compact = Theme.NavCompact ?? Width < S(1500);
        _nav.CompactChanged += (_, _) => { Theme.NavCompact = _nav.Compact; Theme.Save(); };
        _params.Collapsed = Theme.ParamsCollapsed;
        _params.CollapsedChanged += (_, _) => { Theme.ParamsCollapsed = _params.Collapsed; Theme.Save(); };
        ResumeLayout(true);
    }

    // ---------------------------------------------------------------- верхня панель і тема

    private void BuildHeader()
    {
        _header = new HeaderBar("AeroLab", "аеродинамічні розрахунки · віртуальна аеротруба");
        var open = HeaderButton(Glyphs.Open, "Відкрити", "Відкрити проєкт (.aerolab)");
        var save = HeaderButton(Glyphs.Save, "Зберегти", "Зберегти проєкт: геометрію, потік, ротор і результати");
        var export = HeaderButton(Glyphs.Export, "Експорт", "Експорт результатів у CSV, JSON або PNG");
        _btnQuickTheme = HeaderButton(Glyphs.Moon, "", "Світла / темна тема");
        var theme = HeaderButton(Glyphs.Palette, "Тема", "Тема оформлення й акцентний колір");
        open.Click += (_, _) => SafeRun(OpenProject);
        save.Click += (_, _) => SafeRun(SaveProject);

        _exportMenu = new ContextMenuStrip { ShowImageMargin = false, Padding = new Padding(S(2)) };
        foreach (var (text, action) in new (string, Action)[]
                 {
                     ("Розподіл Cp → CSV", ExportCp), ("Поляра → CSV", ExportPolar), ("Серія швидкостей → CSV", ExportSpeed),
                     ("Поле потоку → CSV", ExportField), ("Аеротруба LBM → CSV", ExportLbm), ("Усі результати → JSON", ExportJson),
                     ("Поточна сторінка → PNG", ExportPng),
                 })
            _exportMenu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => SafeRun(action)) { Padding = new Padding(S(4), S(3), S(4), S(3)) });
        export.Click += (_, _) => _exportMenu.Show(export, new Point(0, export.Height + S(2)));

        _themeMenu = new ContextMenuStrip { Padding = new Padding(S(2)) };
        foreach (var (text, mode) in new[] { ("Світла", ThemeMode.Light), ("Темна", ThemeMode.Dark), ("Як у Windows", ThemeMode.System) })
            _themeMenu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => Theme.Set(mode, Theme.AccentIndex)) { Tag = mode });
        _themeMenu.Items.Add(new ToolStripSeparator());
        _themeMenu.Items.Add(new ToolStripMenuItem("Акцентний колір") { Enabled = false });
        for (int i = 0; i < Theme.Accents.Length; i++)
        {
            int k = i;
            _themeMenu.Items.Add(new ToolStripMenuItem(Theme.Accents[i].Name, null, (_, _) => Theme.Set(Theme.Mode, k)) { Tag = k });
        }
        theme.Click += (_, _) => _themeMenu.Show(theme, new Point(theme.Width - _themeMenu.Width, theme.Height + S(2)));
        _btnQuickTheme.Click += (_, _) => Theme.Set(Theme.IsDark ? ThemeMode.Light : ThemeMode.Dark, Theme.AccentIndex);

        var examples = HeaderButton(Glyphs.Lightbulb, "Приклади", "Готові приклади в один клік");
        var help = HeaderButton(Glyphs.Help, "", "З чого почати");
        var language = HeaderButton(Glyphs.Globe, "English", "Мова інтерфейсу: українська / English");
        BuildExamplesUi(examples, help, language);

        var gap = new Panel { Width = S(10), Height = S(30), Margin = new Padding(0) };
        var gap2 = new Panel { Width = S(10), Height = S(30), Margin = new Padding(0) };
        _header.Actions.Controls.AddRange(new Control[] { examples, help, gap2, open, save, export, gap, language, _btnQuickTheme, theme });
    }

    private ThemedButton HeaderButton(string glyph, string text, string tip)
    {
        var b = new ThemedButton
        {
            Kind = ButtonKind.Subtle, Glyph = glyph, Text = text, Height = S(34), Margin = new Padding(S(2), 0, S(2), 0),
            IconOnly = text.Length == 0,
        };
        b.Width = text.Length == 0 ? S(36) : b.FitWidth();
        Theme.Tips.SetToolTip(b, tip);
        return b;
    }

    private void OnThemeChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(OnThemeChanged); return; }
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        var p = Theme.P;
        Theme.Apply(this);
        Theme.StyleStrip(_themeMenu, p);
        Theme.StyleStrip(_exportMenu, p);
        Theme.StyleStrip(_examplesMenu, p);
        foreach (var bmp in _menuImages) bmp.Dispose();
        _menuImages.Clear();
        foreach (ToolStripItem it in _themeMenu.Items)
        {
            if (it is not ToolStripMenuItem mi) continue;
            mi.Checked = mi.Tag switch { ThemeMode m => m == Theme.Mode, int a => a == Theme.AccentIndex, _ => false };
            if (mi.Tag is int ai)
            {
                // кружечок кольору акценту для поточної (світлої/темної) теми
                var bmp = new Bitmap(16, 16);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using var b = new SolidBrush(p.Dark ? Theme.Accents[ai].Dark : Theme.Accents[ai].Light);
                    g.FillEllipse(b, 2, 2, 12, 12);
                }
                _menuImages.Add(bmp);
                mi.Image = bmp;
            }
        }
        _btnQuickTheme.Glyph = p.Dark ? Glyphs.Sun : Glyphs.Moon;
        Theme.Tips.SetToolTip(_btnQuickTheme, p.Dark ? "Увімкнути світлу тему" : "Увімкнути темну тему");
    }

    // ---------------------------------------------------------------- фабрики елементів

    private TableLayoutPanel AddGroup(FlowLayoutPanel host, string title)
    {
        var card = new Card(title) { Margin = new Padding(0, 0, 0, S(10)) };
        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(162)));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(155)));
        card.Controls.Add(t);
        host.Controls.Add(card);
        return t;
    }

    private void AddRow(TableLayoutPanel t, string label, Control c)
    {
        int row = t.RowCount++;
        var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(S(2), S(6), S(2), S(2)) };
        c.Margin = new Padding(S(2), S(3), S(2), S(3));
        if (c is not FlowLayoutPanel) c.Width = S(150);
        if (Hints.TryGetValue(label, out var hint))
        {
            Theme.Tips.SetToolTip(l, hint);
            Theme.Tips.SetToolTip(c, hint);
            l.Cursor = Cursors.Help;
        }
        t.Controls.Add(l, 0, row);
        t.Controls.Add(c, 1, row);
    }

    private void AddFull(TableLayoutPanel t, Control c)
    {
        int row = t.RowCount++;
        c.Margin = new Padding(S(2), S(4), S(2), S(2));
        t.Controls.Add(c, 0, row);
        t.SetColumnSpan(c, 2);
    }

    private ComboBox Combo(int width, params string[] items)
    {
        var c = new ThemedCombo { Width = width, Font = Font };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }

    private NumericUpDown Num(decimal min, decimal max, decimal value, int decimals, decimal inc) => new ThemedNumeric
    {
        Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = inc, Value = value,
        TextAlign = HorizontalAlignment.Right, Width = S(150),
    };

    private Button Btn(string text, int? width = null) => new ThemedButton
    {
        Text = text, Width = width ?? S(150), Height = S(32), Margin = new Padding(S(2)),
    };

    /// <summary>Головна дія розділу: кнопка кольору акценту.</summary>
    private static void Primary(Button b)
    {
        if (b is ThemedButton tb) tb.Kind = ButtonKind.Primary;
        else b.Font = new Font(b.Font, FontStyle.Bold);
    }

    private CheckBox Check(string text, bool on = false) => new ThemedCheck
    {
        Text = text, Checked = on, AutoSize = true, Margin = new Padding(S(8), S(7), 0, 0),
    };

    private Label Lbl(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(S(10), S(10), S(2), 0) };

    private Label InfoLabel(string text = "") =>
        Theme.Role(new Label { AutoSize = true, MaximumSize = new Size(S(318), 0), Text = text }, TextRole.Info);

    private FlowLayoutPanel Buttons(params Button[] buttons)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(buttons);
        return p;
    }

    private FlowLayoutPanel Pair(NumericUpDown a, NumericUpDown b)
    {
        a.Width = b.Width = S(72);
        a.Margin = b.Margin = new Padding(0, 0, S(4), 0);
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(S(2)) };
        p.Controls.Add(a);
        p.Controls.Add(b);
        return p;
    }

    /// <summary>Панель інструментів над графіком (переноситься в кілька рядків на вузькому вікні).</summary>
    private FlowLayoutPanel Strip(params Control[] items)
    {
        var p = new Toolbar
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            Padding = new Padding(S(6), S(5), S(6), S(6)),
        };
        foreach (var c in items) AlignInRow(c);
        // підпис і його список/повзунок переносяться разом (не лишається «Межі» в кінці рядка без самого списку)
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i] is Label { MaximumSize.Width: 0 } caption && i + 1 < items.Length && items[i + 1] is not (Label or Separator))
            {
                var unit = new FlowLayoutPanel
                {
                    AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                    Margin = Padding.Empty, Padding = Padding.Empty,
                };
                unit.Controls.Add(caption);
                unit.Controls.Add(items[++i]);
                p.Controls.Add(unit);
            }
            else p.Controls.Add(items[i]);
        }
        return p;
    }

    /// <summary>Розрив рядка панелі інструментів після елемента (або після пари «підпис + елемент», що його містить).</summary>
    private static void BreakAfter(FlowLayoutPanel strip, Control c)
    {
        while (c.Parent != null && c.Parent != strip) c = c.Parent;
        if (c.Parent == strip) strip.SetFlowBreak(c, true);
    }

    /// <summary>Вирівнює елемент панелі інструментів по центру рядка (кнопки, списки, написи й прапорці різної висоти).</summary>
    private void AlignInRow(Control c)
    {
        int left = c.Margin.Left, right = c.Margin.Right;
        switch (c)
        {
            case Button b:
                b.Height = S(30);
                c.Margin = new Padding(Math.Max(left, S(3)), S(2), right, S(2));
                break;
            case ComboBox:
                c.Margin = new Padding(Math.Max(left, S(3)), S(5), Math.Max(right, S(3)), S(2));
                break;
            case CheckBox:
                c.Margin = new Padding(left, S(7), right, S(2));
                break;
            case TrackBar:
                c.Margin = new Padding(left, S(4), right, 0);
                break;
            case Label { MaximumSize.Width: 0 }:
                c.Margin = new Padding(left, S(9), right, 0);
                break;
        }
    }
}
