using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Приклади в один клік, вікно «З чого почати» і перемикач мови інтерфейсу.</summary>
public sealed partial class MainForm
{
    private ContextMenuStrip _examplesMenu = null!;
    private ThemedButton _btnLanguage = null!, _btnExamples = null!, _btnHelp = null!;

    private sealed record Example(string Title, string Note, Func<Task> Run);

    private IReadOnlyList<Example> Examples() => new Example[]
    {
        new("Купе з антикрилом (3D-труба)", "Світлові струмені, притиск на осях, аеробаланс.", ExampleCoupe3DAsync),
        new("Профіль крила в 2D-трубі (вихори)", "NACA 2412 при α = 12°: слід і зрив вихорів у реальному часі.", ExampleAirfoilLbm),
        new("Циліндр: доріжка Кармана", "Почергові вихори за циліндром, число Струхаля.", ExampleCylinderLbm),
        new("Крило літака (NACA 2412, VLM)", "Розподіл навантаження по розмаху, індуктивний опір, зрив.", ExampleWingAsync),
        new("Ротор вітряка (BEMT)", "Вітряк D 10 м: потужність, Cp(λ), міцність лопатей.", ExampleWindTurbineAsync),
        new("Повітряний гвинт у 3D-трубі", "Гвинт легкомоторного літака обертається в потоці LBM.", ExamplePropeller3DAsync),
        new("Кручений м'яч (траєкторія)", "Футбольний м'яч зі штрафного: ефект Магнуса.", ExampleBallAsync),
        new("Сфера в 3D-панельному методі", "Потенціальне обтікання 3D-тіла: Cp на поверхні.", ExamplePanel3DAsync),
    };

    private void BuildExamplesUi(ThemedButton examples, ThemedButton help, ThemedButton language)
    {
        _btnExamples = examples;
        _btnHelp = help;
        _btnLanguage = language;
        _examplesMenu = new ContextMenuStrip { ShowImageMargin = false, Padding = new Padding(S(2)) };
        foreach (var ex in Examples())
        {
            var item = new ToolStripMenuItem(ex.Title, null, async (_, _) => await RunExampleAsync(ex))
            {
                Padding = new Padding(S(4), S(4), S(4), S(4)), ToolTipText = ex.Note,
            };
            _examplesMenu.Items.Add(item);
        }
        examples.Click += (_, _) => _examplesMenu.Show(examples, new Point(0, examples.Height + S(2)));
        help.Click += (_, _) => ShowWelcome(firstRun: false);
        language.Click += (_, _) => Lang.Set(Lang.English ? UiLanguage.Uk : UiLanguage.En);
        UpdateLanguageButton();
        Shown += (_, _) =>
        {
            if (!Theme.WelcomeShown) BeginInvoke(() => ShowWelcome(firstRun: true));
        };
    }

    private void UpdateLanguageButton()
    {
        _btnLanguage.Text = Lang.English ? "Українська" : "English";
        foreach (var b in new[] { _btnLanguage, _btnExamples })
            b.Width = b.FitWidth();
    }

    private void OnLanguageChanged()
    {
        if (IsDisposed) return;
        UpdateLanguageButton();
        Lang.Apply(_examplesMenu);
        Lang.Apply(_exportMenu);
        Lang.Apply(_themeMenu);
        foreach (Control c in _header.Actions.Controls)
            if (c is ThemedButton { IconOnly: false } b) b.Width = b.FitWidth();
        _nav.Invalidate();
        if (_tabs.SelectedTab == _tab3D) Rebuild3DScene(false);
        RefreshPanel3DView();
    }

    private async Task RunExampleAsync(Example ex)
    {
        try
        {
            _status.Text = "Приклад: " + ex.Title;
            await ex.Run();
        }
        catch (Exception e) { ShowError(e); }
    }

    // ---------------------------------------------------------------- приклади

    private void SetShape(int index, decimal velocity, decimal alpha)
    {
        Stop3D();
        _cmbShape.SelectedIndex = index;
        _numVelocity.Value = velocity;
        _numAlpha.Value = alpha;
        ApplyGeometry();
    }

    private async Task ExampleCoupe3DAsync()
    {
        _cmbFluid.SelectedIndex = 0;
        SetShape(4, 40, 0);
        _csWheels.Checked = true;
        _csWing.Checked = true;
        _csWingAngle.Value = 10;
        ApplyGeometry();
        _cmb3DObject.SelectedIndex = 0;
        _cmb3DBoundary.SelectedIndex = 2;
        _cmb3DSurface.SelectedIndex = 0;
        _cmb3DSlice.SelectedIndex = 0;
        _cmb3DLines.SelectedIndex = 0;
        _chk3DWheels.Checked = true;
        _tabs.SelectedTab = _tab3D;
        await Start3DAsync();
    }

    private Task ExampleAirfoilLbm()
    {
        _txtNaca.Text = "2412";
        SetShape(0, 30, 12);
        _cmbLbmBoundary.SelectedIndex = 0;
        _cmbFieldSource.SelectedIndex = 1;
        _cmbFieldMode.SelectedIndex = 2;
        _tabs.SelectedTab = _tabField;
        StartLbm();
        return Task.CompletedTask;
    }

    private Task ExampleCylinderLbm()
    {
        SetShape(1, 10, 0);
        _cmbLbmBoundary.SelectedIndex = 0;
        _cmbFieldSource.SelectedIndex = 1;
        _cmbFieldMode.SelectedIndex = 2;
        _tabs.SelectedTab = _tabField;
        StartLbm();
        return Task.CompletedTask;
    }

    private async Task ExampleWingAsync()
    {
        _txtNaca.Text = "2412";
        SetShape(0, 50, 4);
        _tabs.SelectedTab = _tabWing;
        await RunWingAsync();
    }

    private async Task ExampleWindTurbineAsync()
    {
        _rMode.SelectedIndex = 1;
        _rPreset.SelectedIndex = 6; // «Вітряк: 3 лоп., D 10 м, склопластик»
        _tabs.SelectedTab = _tabRotor;
        await RunRotorAsync();
    }

    private async Task ExamplePropeller3DAsync()
    {
        Stop3D();
        _rMode.SelectedIndex = 0;
        _rPreset.SelectedIndex = 1; // «Легкомоторний літак: 2 лоп., D 1.8 м, дерево»
        _tabs.SelectedTab = _tabRotor;
        await RunRotorAsync();
        _cmb3DObject.SelectedIndex = 1;
        _cmb3DBoundary.SelectedIndex = 0;
        _tabs.SelectedTab = _tab3D;
        await Start3DAsync();
    }

    private async Task ExampleBallAsync()
    {
        _tKind.SelectedIndex = 0;   // футбольний м'яч
        _tSpinType.SelectedIndex = 2; // бічне обертання — м'яч «закручується»
        _tSpin.Value = Math.Clamp(600, _tSpin.Minimum, _tSpin.Maximum);
        _tSpeed.Value = Math.Clamp(28, _tSpeed.Minimum, _tSpeed.Maximum);
        _tAngle.Value = Math.Clamp(16, _tAngle.Minimum, _tAngle.Maximum);
        _tabs.SelectedTab = _tabTraj;
        await RunTrajectoryAsync();
    }

    // ---------------------------------------------------------------- «З чого почати»

    private void ShowWelcome(bool firstRun)
    {
        using var dlg = new WelcomeForm(Examples().Select(e => (e.Title, e.Note)).ToList());
        dlg.ShowDialog(this);
        if (firstRun || dlg.DontShowAgain)
        {
            Theme.WelcomeShown = dlg.DontShowAgain || firstRun;
            Theme.Save();
        }
        if (dlg.Chosen is { } k && k >= 0 && k < Examples().Count)
            _ = RunExampleAsync(Examples()[k]);
    }
}

/// <summary>Вікно першого запуску: три кроки і приклади в один клік.</summary>
public sealed class WelcomeForm : Form
{
    private readonly ThemedCheck _dont;
    public int? Chosen { get; private set; }
    public bool DontShowAgain => _dont.Checked;

    public WelcomeForm(IReadOnlyList<(string Title, string Note)> examples)
    {
        int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Segoe UI", 9.5f);
        Text = "З чого почати";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(S(720), S(560));

        var title = new Label
        {
            Text = "Ласкаво просимо до AeroLab", Font = Fonts.Semibold(15f), AutoSize = true,
            Location = new Point(S(24), S(18)),
        };
        var steps = Theme.Role(new Label
        {
            AutoSize = false, Location = new Point(S(24), S(58)), Size = new Size(S(672), S(112)),
            Text = "1. Оберіть об'єкт у розділі «1. Геометрія»: профіль NACA, кузов авто або 3D-модель з Blender.\n" +
                   "2. Задайте швидкість і кут атаки в розділі «2. Потік і середовище».\n" +
                   "3. Натисніть «▶ Розрахувати» (панельний метод) або відкрийте «3D-аеротруба» → «▶ Старт 3D».\n" +
                   "Наведіть мишу на будь-який параметр — з'явиться підказка. Мову можна змінити кнопкою вгорі.",
        }, TextRole.Normal);
        var sub = Theme.Role(new Label
        {
            Text = "Або почніть з готового прикладу:", AutoSize = true, Location = new Point(S(24), S(176)),
        }, TextRole.Muted);

        var grid = new TableLayoutPanel
        {
            Location = new Point(S(20), S(202)), Size = new Size(S(680), S(290)), ColumnCount = 2,
            RowCount = (examples.Count + 1) / 2,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int i = 0; i < grid.RowCount; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / grid.RowCount));
        for (int i = 0; i < examples.Count; i++)
        {
            int k = i;
            var b = new ThemedButton { Text = examples[i].Title, Dock = DockStyle.Fill, Margin = new Padding(S(4)) };
            Theme.Tips.SetToolTip(b, examples[i].Note);
            b.Click += (_, _) => { Chosen = k; DialogResult = DialogResult.OK; Close(); };
            grid.Controls.Add(b, i % 2, i / 2);
        }

        _dont = new ThemedCheck { Text = "Не показувати знову", AutoSize = true, Checked = true, Location = new Point(S(24), S(512)) };
        var start = new ThemedButton
        {
            Text = "Почати", Kind = ButtonKind.Primary, Size = new Size(S(140), S(34)),
            Location = new Point(ClientSize.Width - S(164), S(506)),
        };
        start.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        AcceptButton = start;
        CancelButton = start;

        Controls.AddRange(new Control[] { title, steps, sub, grid, _dont, start });
        Theme.Apply(this);
        Lang.Apply(this);
    }
}

