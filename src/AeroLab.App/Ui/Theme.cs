using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace AeroLab.App.Ui;

public enum ThemeMode { Light, Dark, System }

/// <summary>Роль тексту: тема фарбує його відповідним кольором.</summary>
public enum TextRole { Normal, Muted, Info, Warning }

/// <summary>Роль фону контейнера; Inherit — фон батька (успадкування WinForms).</summary>
public enum BackRole { Inherit, Window, Nav, Card }

/// <summary>Елемент, що сам малюється кольорами теми.</summary>
public interface IThemed
{
    void ApplyTheme(Palette p);
}

/// <summary>Палітра теми: інтерфейс, графіки, 3D-сцена.</summary>
public sealed record Palette(
    bool Dark,
    Color Window, Color Nav, Color Card, Color Border,
    Color Text, Color Muted, Color Accent, Color AccentText, Color AccentSoft,
    Color Input, Color InputBorder, Color Hover, Color Pressed,
    Color Info, Color Warning,
    Color ChartBack, Color ChartGrid, Color ChartAxis, Color ChartText,
    Color ViewTop, Color ViewBottom, Color Wall, Color WallSeam, Color Floor, Color FloorSeam);

/// <summary>
/// Теми оформлення: світла, темна або як у Windows, плюс акцентний колір. Вибір зберігається
/// у %AppData%\AeroLab\settings.json. <see cref="Apply"/> перефарбовує дерево елементів; власні елементи
/// (<see cref="IThemed"/>) малюються кольорами <see cref="P"/>.
/// </summary>
public static class Theme
{
    public static readonly (string Name, Color Light, Color Dark)[] Accents =
    {
        ("Синій", Color.FromArgb(0, 103, 192), Color.FromArgb(96, 170, 255)),
        ("Бірюзовий", Color.FromArgb(0, 128, 138), Color.FromArgb(56, 204, 212)),
        ("Фіолетовий", Color.FromArgb(112, 72, 200), Color.FromArgb(178, 150, 255)),
        ("Помаранчевий", Color.FromArgb(202, 80, 16), Color.FromArgb(255, 150, 80)),
        ("Зелений", Color.FromArgb(16, 124, 64), Color.FromArgb(92, 204, 128)),
    };

    /// <summary>Файл налаштувань вигляду (тести підміняють його, щоб не чіпати налаштування користувача).</summary>
    public static string SettingsPath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AeroLab", "settings.json");

    public static ThemeMode Mode { get; private set; } = ThemeMode.Light;
    public static int AccentIndex { get; private set; }
    public static Palette P { get; private set; } = Build(false, 0);
    /// <summary>Номер версії палітри (для кешів малювання).</summary>
    public static int Version { get; private set; }

    /// <summary>Згорнута навігація (лише значки); null — за шириною вікна.</summary>
    public static bool? NavCompact { get; set; }
    public static bool ParamsCollapsed { get; set; }
    /// <summary>Мова інтерфейсу: "uk" або "en".</summary>
    public static string Language { get; set; } = "uk";
    /// <summary>Підказку «з чого почати» вже показано.</summary>
    public static bool WelcomeShown { get; set; }

    public static event Action? Changed;

    /// <summary>Шрифт значків: Segoe Fluent Icons (Windows 11) або Segoe MDL2 Assets (Windows 10).</summary>
    public static string IconFont { get; } = DetectIconFont();

    private static string DetectIconFont()
    {
        try
        {
            using var fonts = new System.Drawing.Text.InstalledFontCollection();
            var names = fonts.Families.Select(f => f.Name).ToHashSet();
            return names.Contains("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        }
        catch { return "Segoe MDL2 Assets"; }
    }

    public static bool IsDark => P.Dark;

    // ---------------------------------------------------------------- вибір і збереження

    public static void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath));
                if (s != null)
                {
                    Mode = Enum.IsDefined(s.Theme) ? s.Theme : ThemeMode.Light;
                    AccentIndex = Math.Clamp(s.Accent, 0, Accents.Length - 1);
                    NavCompact = s.NavCompact;
                    ParamsCollapsed = s.ParamsCollapsed;
                    Language = s.Language == "en" ? "en" : "uk";
                    WelcomeShown = s.WelcomeShown;
                }
            }
        }
        catch { /* пошкоджений файл — типові налаштування */ }
        P = Build(EffectiveDark(Mode), AccentIndex);
        Version++;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (Mode == ThemeMode.System && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color &&
                SystemDark() != P.Dark)
                Set(Mode, AccentIndex);
        };
    }

    public static void Set(ThemeMode mode, int accent)
    {
        Mode = mode;
        AccentIndex = Math.Clamp(accent, 0, Accents.Length - 1);
        P = Build(EffectiveDark(mode), AccentIndex);
        Version++;
        Save();
        Changed?.Invoke();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Settings
            {
                Theme = Mode, Accent = AccentIndex, NavCompact = NavCompact, ParamsCollapsed = ParamsCollapsed,
                Language = Language, WelcomeShown = WelcomeShown,
            }));
        }
        catch { /* без прав на запис — тема просто не запам'ятається */ }
    }

    private sealed class Settings
    {
        public ThemeMode Theme { get; set; }
        public int Accent { get; set; }
        public bool? NavCompact { get; set; }
        public bool ParamsCollapsed { get; set; }
        public string? Language { get; set; }
        public bool WelcomeShown { get; set; }
    }

    private static bool EffectiveDark(ThemeMode m) => m == ThemeMode.Dark || (m == ThemeMode.System && SystemDark());

    private static bool SystemDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- палітри

    private static Palette Build(bool dark, int accent)
    {
        var (_, al, ad) = Accents[accent];
        if (!dark)
        {
            var card = Color.FromArgb(255, 255, 255);
            return new Palette(false,
                Window: Color.FromArgb(243, 245, 248), Nav: Color.FromArgb(234, 237, 242), Card: card, Border: Color.FromArgb(220, 224, 231),
                Text: Color.FromArgb(27, 31, 38), Muted: Color.FromArgb(99, 107, 119), Accent: al, AccentText: Color.White,
                AccentSoft: Mix(card, al, 0.12),
                Input: Color.FromArgb(251, 252, 253), InputBorder: Color.FromArgb(203, 209, 218), Hover: Color.FromArgb(229, 233, 239),
                Pressed: Color.FromArgb(216, 222, 231), Info: Mix(al, Color.Black, 0.18), Warning: Color.FromArgb(176, 96, 0),
                ChartBack: card, ChartGrid: Color.FromArgb(231, 234, 239), ChartAxis: Color.FromArgb(150, 157, 167), ChartText: Color.FromArgb(78, 85, 96),
                // зал труби — середньо-сірий студійний, щоб білі світлові струмені лишались контрастними
                ViewTop: Color.FromArgb(126, 132, 142), ViewBottom: Color.FromArgb(170, 175, 183),
                Wall: Color.FromArgb(146, 152, 161), WallSeam: Color.FromArgb(128, 134, 143),
                Floor: Color.FromArgb(108, 113, 121), FloorSeam: Color.FromArgb(94, 99, 107));
        }
        var cardD = Color.FromArgb(37, 40, 47);
        return new Palette(true,
            Window: Color.FromArgb(25, 27, 32), Nav: Color.FromArgb(31, 34, 40), Card: cardD, Border: Color.FromArgb(53, 57, 66),
            Text: Color.FromArgb(230, 233, 238), Muted: Color.FromArgb(152, 159, 170), Accent: ad, AccentText: Color.FromArgb(14, 16, 20),
            AccentSoft: Mix(cardD, ad, 0.2),
            Input: Color.FromArgb(45, 49, 57), InputBorder: Color.FromArgb(70, 75, 86), Hover: Color.FromArgb(52, 56, 65),
            Pressed: Color.FromArgb(62, 67, 78), Info: Mix(ad, Color.White, 0.15), Warning: Color.FromArgb(255, 190, 92),
            ChartBack: Color.FromArgb(31, 34, 40), ChartGrid: Color.FromArgb(50, 54, 63), ChartAxis: Color.FromArgb(112, 119, 131),
            ChartText: Color.FromArgb(188, 194, 204),
            ViewTop: Color.FromArgb(14, 16, 21), ViewBottom: Color.FromArgb(34, 38, 47),
            Wall: Color.FromArgb(38, 42, 51), WallSeam: Color.FromArgb(52, 57, 68),
            Floor: Color.FromArgb(27, 30, 37), FloorSeam: Color.FromArgb(44, 48, 58));
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (int)Math.Round(a.R + (b.R - a.R) * t), (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>Колір серії графіка, читабельний на фоні теми (темні кольори в темній темі світлішають).</summary>
    public static Color Readable(Color c)
    {
        if (!P.Dark) return c;
        double l = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        return l >= 0.42 ? c : Mix(c, Color.White, Math.Min(0.75, (0.42 - l) / (1 - l) + 0.15));
    }

    // ---------------------------------------------------------------- ролі

    private sealed class Roles
    {
        public TextRole Text;
        public BackRole Back;
        public bool ScrollHooked, TitleHooked;
    }

    private static readonly ConditionalWeakTable<Control, Roles> RoleTable = new();

    public static T Role<T>(T c, TextRole role) where T : Control
    {
        RoleTable.GetOrCreateValue(c).Text = role;
        c.ForeColor = RoleColor(role, P);
        return c;
    }

    public static T Back<T>(T c, BackRole role) where T : Control
    {
        RoleTable.GetOrCreateValue(c).Back = role;
        if (BackColorOf(role, P) is { } col) c.BackColor = col;
        return c;
    }

    private static Color RoleColor(TextRole r, Palette p) => r switch
    {
        TextRole.Muted => p.Muted,
        TextRole.Info => p.Info,
        TextRole.Warning => p.Warning,
        _ => p.Text,
    };

    private static Color? BackColorOf(BackRole r, Palette p) => r switch
    {
        BackRole.Window => p.Window,
        BackRole.Nav => p.Nav,
        BackRole.Card => p.Card,
        _ => null,
    };

    // ---------------------------------------------------------------- перефарбування дерева

    /// <summary>Перефарбовує елемент і всіх нащадків кольорами поточної теми.</summary>
    public static void Apply(Control root)
    {
        var p = P;
        root.SuspendLayout();
        try { Walk(root, p); }
        finally { root.ResumeLayout(false); }
        root.Invalidate(true);
    }

    private static void Walk(Control c, Palette p)
    {
        ApplyOne(c, p);
        if (c.ContextMenuStrip != null) StyleStrip(c.ContextMenuStrip, p);
        // внутрішні частини складених стандартних елементів фарбує сам елемент
        if (c is NumericUpDown or DataGridView or ComboBox or TextBoxBase) return;
        foreach (Control ch in c.Controls) Walk(ch, p);
    }

    private static void ApplyOne(Control c, Palette p)
    {
        RoleTable.TryGetValue(c, out var roles);
        if (c is TextBoxBase { Multiline: true } or DataGridView || c is ScrollableControl { AutoScroll: true } and not Form)
            DarkScroll(c, roles ??= RoleTable.GetOrCreateValue(c));
        switch (c)
        {
            case IThemed t:
                t.ApplyTheme(p);
                break;
            case Form f:
                f.BackColor = p.Window;
                f.ForeColor = p.Text;
                TitleBar(f, p, roles ?? RoleTable.GetOrCreateValue(f));
                break;
            case TabPage tp:
                tp.UseVisualStyleBackColor = false;
                tp.BackColor = p.Window;
                tp.ForeColor = p.Text;
                break;
            case SplitContainer sc:
                sc.BackColor = p.Border;
                break;
            case SplitterPanel sp:
                sp.BackColor = p.Window;
                break;
            case DataGridView g:
                StyleGrid(g, p);
                break;
            case NumericUpDown n:
                n.BackColor = p.Input;
                n.ForeColor = p.Text;
                break;
            case TextBoxBase tb:
                tb.BackColor = p.Input;
                tb.ForeColor = p.Text;
                break;
            case ComboBox cb:
                cb.BackColor = p.Input;
                cb.ForeColor = p.Text;
                break;
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = p.Input;
                b.ForeColor = p.Text;
                b.FlatAppearance.BorderColor = p.InputBorder;
                b.FlatAppearance.MouseOverBackColor = p.Hover;
                b.FlatAppearance.MouseDownBackColor = p.Pressed;
                break;
            case TrackBar tr:
                tr.BackColor = EffectiveBack(tr.Parent, p);
                break;
            case ToolStrip ts:
                StyleStrip(ts, p);
                break;
            case Label or CheckBox or RadioButton:
                c.ResetBackColor();
                if (roles is { Text: not TextRole.Normal }) c.ForeColor = RoleColor(roles.Text, p);
                else c.ResetForeColor();
                break;
            case ScrollableControl:
                if (roles != null && BackColorOf(roles.Back, p) is { } col) c.BackColor = col;
                else if (c is not UserControl) c.ResetBackColor();
                c.ResetForeColor();
                break;
        }
    }

    /// <summary>Фактичний (непрозорий) колір фону під елементом.</summary>
    public static Color EffectiveBack(Control? c, Palette p)
    {
        for (; c != null; c = c.Parent)
        {
            if (c is Card or Toolbar) return p.Card;
            if (c is HeaderBar or NavRail) return p.Nav;
            if (c is ParamsPanel) return p.Window;
            if (RoleTable.TryGetValue(c, out var r) && BackColorOf(r.Back, p) is { } col) return col;
            if (c is TabPage or Form or SplitterPanel) return p.Window;
        }
        return p.Window;
    }

    private static void StyleGrid(DataGridView g, Palette p)
    {
        g.EnableHeadersVisualStyles = false;
        g.BorderStyle = BorderStyle.None;
        g.BackgroundColor = p.Card;
        g.GridColor = p.Border;
        g.DefaultCellStyle.BackColor = p.Input;
        g.DefaultCellStyle.ForeColor = p.Text;
        g.DefaultCellStyle.SelectionBackColor = p.AccentSoft;
        g.DefaultCellStyle.SelectionForeColor = p.Text;
        g.ColumnHeadersDefaultCellStyle.BackColor = p.Nav;
        g.ColumnHeadersDefaultCellStyle.ForeColor = p.Text;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = p.Nav;
        g.ColumnHeadersDefaultCellStyle.SelectionForeColor = p.Text;
        g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        g.RowHeadersDefaultCellStyle.BackColor = p.Nav;
        g.RowHeadersDefaultCellStyle.ForeColor = p.Text;
        g.RowHeadersDefaultCellStyle.SelectionBackColor = p.AccentSoft;
        g.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        foreach (DataGridViewColumn col in g.Columns)
            if (col.ReadOnly) col.DefaultCellStyle.ForeColor = p.Muted;
    }

    public static void StyleStrip(ToolStrip ts, Palette p)
    {
        if (ts.Renderer is not ThemedStripRenderer) ts.Renderer = new ThemedStripRenderer();
        ts.BackColor = ts is ToolStripDropDown ? p.Card : p.Nav;
        ts.ForeColor = p.Text;
        foreach (ToolStripItem it in ts.Items) StyleItem(it, p);
        ts.Invalidate();
    }

    private static void StyleItem(ToolStripItem it, Palette p)
    {
        it.ForeColor = p.Text;
        if (it is ToolStripDropDownItem dd && dd.HasDropDownItems) StyleStrip(dd.DropDown, p);
    }

    // ---------------------------------------------------------------- Win32: темний заголовок і смуги прокрутки

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    private static void TitleBar(Form f, Palette p, Roles roles)
    {
        if (!f.IsHandleCreated)
        {
            if (!roles.TitleHooked)
            {
                roles.TitleHooked = true;
                f.HandleCreated += (_, _) => TitleBarNow(f, P);
            }
            return;
        }
        TitleBarNow(f, p);
    }

    private static void TitleBarNow(Form f, Palette p)
    {
        try
        {
            int dark = p.Dark ? 1 : 0;
            if (DwmSetWindowAttribute(f.Handle, 20, ref dark, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref dark, 4);
            // Windows 11: колір заголовка = колір верхньої панелі (на Windows 10 атрибути просто ігноруються)
            int cap = ColorTranslator.ToWin32(p.Nav), txt = ColorTranslator.ToWin32(p.Text), border = ColorTranslator.ToWin32(p.Border);
            DwmSetWindowAttribute(f.Handle, 35, ref cap, 4);
            DwmSetWindowAttribute(f.Handle, 36, ref txt, 4);
            DwmSetWindowAttribute(f.Handle, 34, ref border, 4);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    private static void DarkScroll(Control c, Roles roles)
    {
        if (c.IsHandleCreated) ScrollNow(c, P);
        if (roles.ScrollHooked) return;
        roles.ScrollHooked = true;
        c.HandleCreated += (_, _) => ScrollNow(c, P);
    }

    private static void ScrollNow(Control c, Palette p)
    {
        try { SetWindowTheme(c.Handle, p.Dark ? "DarkMode_Explorer" : "Explorer", null); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    // ---------------------------------------------------------------- підказки

    private static ToolTip? _tips;

    /// <summary>Спільні підказки у кольорах теми (з перенесенням довгого тексту).</summary>
    public static ToolTip Tips => _tips ??= MakeTips();

    private static ToolTip MakeTips()
    {
        var t = new ToolTip { OwnerDraw = true, AutoPopDelay = 30000, InitialDelay = 450, ReshowDelay = 120 };
        var font = new Font("Segoe UI", 9f);
        const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        t.Popup += (_, e) =>
        {
            string text = Lang.T(t.GetToolTip(e.AssociatedControl) ?? "");
            int dpi = e.AssociatedControl?.DeviceDpi ?? 96;
            int pad = 10 * dpi / 96, max = 380 * dpi / 96;
            var sz = TextRenderer.MeasureText(text, font, new Size(max, int.MaxValue), flags);
            e.ToolTipSize = new Size(Math.Min(max, sz.Width) + 2 * pad, sz.Height + 2 * pad);
        };
        t.Draw += (_, e) =>
        {
            var p = P;
            int dpi = e.AssociatedControl?.DeviceDpi ?? 96;
            int pad = 10 * dpi / 96;
            using (var b = new SolidBrush(p.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var pen = new Pen(p.Border)) e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            var r = Rectangle.Inflate(e.Bounds, -pad, -pad);
            TextRenderer.DrawText(e.Graphics, Lang.T(e.ToolTipText), font, r, p.Text, flags);
        };
        return t;
    }
}

/// <summary>Рядок стану й меню у кольорах теми.</summary>
public sealed class ThemedStripRenderer : ToolStripProfessionalRenderer
{
    public ThemedStripRenderer() : base(new Table()) { RoundedEdges = false; }

    private static Palette P => Theme.P;

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var b = new SolidBrush(e.ToolStrip is ToolStripDropDown ? P.Card : P.Nav);
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(P.Border);
        if (e.ToolStrip is ToolStripDropDown)
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        else if (e.ToolStrip is StatusStrip)
            e.Graphics.DrawLine(pen, 0, 0, e.ToolStrip.Width, 0);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        using var b = new SolidBrush(P.Card);
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
        using var b = new SolidBrush(P.Hover);
        using var path = Draw.Round(r, 4);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.FillPath(b, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? P.Text : P.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = P.Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(P.Border);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        r.Inflate(2, 2);
        using var b = new SolidBrush(P.AccentSoft);
        e.Graphics.FillRectangle(b, r);
        using var f = new Font(Theme.IconFont, 9f);
        TextRenderer.DrawText(e.Graphics, Glyphs.Check, f, r, P.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private sealed class Table : ProfessionalColorTable
    {
        public Table() => UseSystemColors = false;
        public override Color MenuItemSelected => P.Hover;
        public override Color MenuItemBorder => P.Hover;
        public override Color MenuBorder => P.Border;
        public override Color ToolStripDropDownBackground => P.Card;
        public override Color ImageMarginGradientBegin => P.Card;
        public override Color ImageMarginGradientMiddle => P.Card;
        public override Color ImageMarginGradientEnd => P.Card;
        public override Color SeparatorDark => P.Border;
        public override Color SeparatorLight => P.Border;
        public override Color StatusStripGradientBegin => P.Nav;
        public override Color StatusStripGradientEnd => P.Nav;
        public override Color CheckBackground => P.AccentSoft;
        public override Color CheckSelectedBackground => P.AccentSoft;
        public override Color CheckPressedBackground => P.AccentSoft;
        public override Color MenuItemSelectedGradientBegin => P.Hover;
        public override Color MenuItemSelectedGradientEnd => P.Hover;
        public override Color MenuItemPressedGradientBegin => P.Pressed;
        public override Color MenuItemPressedGradientEnd => P.Pressed;
        public override Color ToolStripBorder => P.Border;
    }
}

/// <summary>Значки шрифту Segoe Fluent Icons / MDL2 Assets.</summary>
public static class Glyphs
{
    public const string Flow = "", Cube = "", AreaChart = "", Pulse = "", Speed = "",
        Converge = "", Plane = "", Send = "", Car = "", Rotor = "", Sliders = "",
        Report = "", Open = "", Save = "", Export = "", Palette = "", Sun = "",
        Moon = "", Contrast = "", Menu = "", Left = "", Right = "", Down = "",
        Up = "", Play = "", Stop = "", Record = "", Add = "", Edit = "",
        Check = "", Info = "", Remove = "", Refresh = "", Globe = "", Lightbulb = "", Help = "", Folder = "", Camera = "";

    /// <summary>Значок для текстового символу на початку напису кнопки (▶, ■, ● …).</summary>
    public static (string? glyph, string text) Split(string text)
    {
        if (text.Length < 2 || text[1] != ' ') return (null, text);
        string? g = text[0] switch
        {
            '▶' => Play, '■' => Stop, '●' => Record, '＋' or '+' => Add, '−' => Remove, '✎' => Edit, '⟳' => Refresh,
            _ => null,
        };
        return g == null ? (null, text) : (g, text[2..]);
    }
}

/// <summary>Допоміжне малювання: заокруглені прямокутники.</summary>
public static class Draw
{
    public static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        float d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
