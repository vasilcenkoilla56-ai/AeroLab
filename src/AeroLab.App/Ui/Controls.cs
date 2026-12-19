using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AeroLab.App.Ui;

internal static class Dpi
{
    public static int S(this Control c, int v) => (int)Math.Round(v * c.DeviceDpi / 96.0);
    public static float Sf(this Control c, float v) => v * c.DeviceDpi / 96f;
}

internal static class Fonts
{
    private static readonly Dictionary<(string, float, FontStyle), Font> Cache = new();

    public static Font Get(string family, float pt, FontStyle style = FontStyle.Regular)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue((family, pt, style), out var f)) Cache[(family, pt, style)] = f = new Font(family, pt, style);
            return f;
        }
    }

    public static Font Icon(float pt) => Get(Theme.IconFont, pt);
    public static Font Ui(float pt, FontStyle style = FontStyle.Regular) => Get("Segoe UI", pt, style);
    public static Font Semibold(float pt) => Get("Segoe UI Semibold", pt);
}

public enum ButtonKind { Normal, Primary, Subtle }

/// <summary>Плоска кнопка із заокругленими кутами, станами наведення/натискання і значком.</summary>
public class ThemedButton : Button, IThemed
{
    private bool _hover, _down;
    private ButtonKind _kind;
    private string? _glyph;

    public ThemedButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ButtonKind Kind { get => _kind; set { _kind = value; Invalidate(); } }

    /// <summary>Значок перед написом (<see cref="Glyphs"/>); без нього — за першим символом напису (▶, ■, ●…).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IconOnly { get; set; }

    public void ApplyTheme(Palette p) => Invalidate();

    /// <summary>Ширина, що вміщує значок і напис.</summary>
    public int FitWidth()
    {
        var (glyph, label) = _glyph != null ? (_glyph, Lang.T(Text)) : Glyphs.Split(Lang.T(Text));
        int w = TextRenderer.MeasureText(label, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        if (glyph != null) w += TextRenderer.MeasureText(glyph, Fonts.Icon(10f), Size.Empty, TextFormatFlags.NoPadding).Width + this.S(8);
        return w + this.S(26);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        var g = e.Graphics;
        var back = Theme.EffectiveBack(Parent, p);
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool en = Enabled;
        Color fill, border, text;
        switch (_kind)
        {
            case ButtonKind.Primary:
                fill = !en ? Theme.Mix(p.Accent, back, 0.55)
                     : _down ? Theme.Mix(p.Accent, Color.Black, 0.18)
                     : _hover ? Theme.Mix(p.Accent, p.Dark ? Color.White : Color.Black, 0.1) : p.Accent;
                border = fill;
                text = en ? p.AccentText : Theme.Mix(p.AccentText, fill, 0.35);
                break;
            case ButtonKind.Subtle:
                fill = !en ? back : _down ? p.Pressed : _hover ? p.Hover : back;
                border = fill;
                text = en ? p.Text : p.Muted;
                break;
            default:
                fill = !en ? Theme.Mix(p.Input, back, 0.5) : _down ? p.Pressed : _hover ? p.Hover : p.Input;
                border = en && _hover ? Theme.Mix(p.InputBorder, p.Text, 0.18) : p.InputBorder;
                text = en ? p.Text : p.Muted;
                break;
        }
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Draw.Round(r, this.Sf(5)))
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            if (Focused && ShowFocusCues && _kind != ButtonKind.Primary) border = p.Accent;
            if (border != fill) using (var pen = new Pen(border)) g.DrawPath(pen, path);
        }

        var (glyph, label) = _glyph != null ? (_glyph, Lang.T(Text)) : Glyphs.Split(Lang.T(Text));
        if (IconOnly) label = "";
        var font = _kind == ButtonKind.Primary ? Fonts.Semibold(Font.SizeInPoints) : Font;
        var iconFont = Fonts.Icon(Math.Max(8f, Font.SizeInPoints + 1f));
        const TextFormatFlags tf = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix;
        int gw = glyph == null ? 0 : TextRenderer.MeasureText(g, glyph, iconFont, Size.Empty, tf).Width;
        int gap = glyph != null && label.Length > 0 ? this.S(7) : 0;
        int lw = label.Length == 0 ? 0 : TextRenderer.MeasureText(g, label, font, Size.Empty, tf).Width;
        int pad = this.S(8);
        int x = Math.Max(pad, (Width - gw - gap - lw) / 2);
        if (glyph != null)
        {
            TextRenderer.DrawText(g, glyph, iconFont, new Rectangle(x, 0, gw + 2, Height), text, tf);
            x += gw + gap;
        }
        if (label.Length > 0)
            TextRenderer.DrawText(g, label, font, new Rectangle(x, 0, Math.Max(1, Width - x - pad / 2), Height), text,
                                  tf | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Прапорець із заокругленим квадратиком і галочкою кольору акценту.</summary>
public sealed class ThemedCheck : CheckBox, IThemed
{
    private bool _hover;

    public ThemedCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
    }

    public void ApplyTheme(Palette p) => Invalidate();

    public override Size GetPreferredSize(Size proposedSize)
    {
        var s = base.GetPreferredSize(proposedSize);
        string tr = Lang.T(Text);
        if (!ReferenceEquals(tr, Text))
            s.Width += TextRenderer.MeasureText(tr, Font).Width - TextRenderer.MeasureText(Text, Font).Width;
        return new Size(s.Width + this.S(8), Math.Max(s.Height, this.S(20)));
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        var g = e.Graphics;
        var back = Theme.EffectiveBack(Parent, p);
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int box = this.S(16);
        var r = new RectangleF(0.5f, (Height - box) / 2f + 0.5f, box - 1, box - 1);
        bool en = Enabled;
        using (var path = Draw.Round(r, this.Sf(4)))
        {
            if (Checked)
            {
                var fill = en ? (_hover ? Theme.Mix(p.Accent, p.Dark ? Color.White : Color.Black, 0.1) : p.Accent) : Theme.Mix(p.Muted, back, 0.4);
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using var pen = new Pen(en ? p.AccentText : back, this.Sf(1.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                float x0 = r.Left, y0 = r.Top, s = r.Width;
                g.DrawLines(pen, new[]
                {
                    new PointF(x0 + 0.24f * s, y0 + 0.52f * s), new PointF(x0 + 0.43f * s, y0 + 0.7f * s), new PointF(x0 + 0.77f * s, y0 + 0.33f * s),
                });
            }
            else
            {
                using (var b = new SolidBrush(en ? p.Input : back)) g.FillPath(b, path);
                using var pen = new Pen(en && _hover ? p.Accent : Theme.Mix(p.InputBorder, p.Text, 0.15));
                g.DrawPath(pen, path);
            }
        }
        int tx = box + this.S(7);
        TextRenderer.DrawText(g, Lang.T(Text), Font, new Rectangle(tx, 0, Math.Max(1, Width - tx), Height), en ? p.Text : p.Muted,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

/// <summary>Список вибору (лише з переліку), повністю намальований кольорами теми, разом із випадним списком.</summary>
public sealed class ThemedCombo : ComboBox, IThemed
{
    private const int WM_PAINT = 0x000F, WM_PRINTCLIENT = 0x0318;
    private bool _hover;

    public ThemedCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawVariable;
        FlatStyle = FlatStyle.Flat;
        MaxDropDownItems = 16;
        IntegralHeight = false;
        ItemHeight = Font.Height + 3;
    }

    public void ApplyTheme(Palette p)
    {
        BackColor = p.Card;
        ForeColor = p.Text;
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ItemHeight = Font.Height + 3;
    }

    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        e.ItemHeight = this.S(26);
        base.OnMeasureItem(e);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var p = Theme.P;
        var g = e.Graphics;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        using (var b = new SolidBrush(edit ? p.Input : selected ? p.AccentSoft : p.Card)) g.FillRectangle(b, e.Bounds);
        if (selected && !edit)
        {
            using var acc = new SolidBrush(p.Accent);
            g.FillRectangle(acc, e.Bounds.Left, e.Bounds.Top + this.S(5), this.S(3), e.Bounds.Height - this.S(10));
        }
        var tr = new Rectangle(e.Bounds.Left + this.S(10), e.Bounds.Top, e.Bounds.Width - this.S(12), e.Bounds.Height);
        TextRenderer.DrawText(g, Lang.T(GetItemText(Items[e.Index])), Font, tr, p.Text,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void WndProc(ref Message m)
    {
        if ((m.Msg == WM_PAINT || m.Msg == WM_PRINTCLIENT) && DropDownStyle == ComboBoxStyle.DropDownList)
        {
            if (m.WParam != IntPtr.Zero)
            {
                using var g = Graphics.FromHdc(m.WParam);
                PaintClosed(g);
            }
            else
            {
                var ps = new PAINTSTRUCT();
                IntPtr hdc = BeginPaint(m.HWnd, ref ps);
                try
                {
                    using var buf = BufferedGraphicsManager.Current.Allocate(hdc, ClientRectangle);
                    PaintClosed(buf.Graphics);
                    buf.Render();
                }
                finally { EndPaint(m.HWnd, ref ps); }
            }
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    private void PaintClosed(Graphics g)
    {
        var p = Theme.P;
        var back = Theme.EffectiveBack(Parent, p);
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool en = Enabled, active = Focused || DroppedDown;
        var fill = !en ? Theme.Mix(p.Input, back, 0.5) : _hover && !DroppedDown ? p.Hover : p.Input;
        var border = active && en ? p.Accent : _hover && en ? Theme.Mix(p.InputBorder, p.Text, 0.18) : p.InputBorder;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Draw.Round(r, this.Sf(4)))
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            using var pen = new Pen(border);
            g.DrawPath(pen, path);
        }
        int arrow = this.S(24);
        string text = Lang.T((SelectedIndex >= 0 ? GetItemText(SelectedItem) : Text) ?? "");
        TextRenderer.DrawText(g, text, Font, new Rectangle(this.S(8), 0, Math.Max(1, Width - this.S(8) - arrow), Height), en ? p.Text : p.Muted,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, Glyphs.Down, Fonts.Icon(7.5f), new Rectangle(Width - arrow, 0, arrow - this.S(4), Height), en ? p.Muted : Theme.Mix(p.Muted, back, 0.5),
                              TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnDropDown(EventArgs e) { Invalidate(); base.OnDropDown(e); }
    protected override void OnDropDownClosed(EventArgs e) { Invalidate(); base.OnDropDownClosed(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public int left, top, right, bottom;
        public int fRestore, fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }

    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
}

/// <summary>Числове поле: рамка й кнопки ▲▼ у кольорах теми.</summary>
public sealed class ThemedNumeric : NumericUpDown, IThemed
{
    private readonly Control? _buttons;
    private bool _hover;

    public ThemedNumeric()
    {
        BorderStyle = BorderStyle.FixedSingle;
        if (Controls.Count > 0 && Controls[0] is not TextBox)
        {
            _buttons = Controls[0];
            // подвійна буферизація кнопок: перемальовування поверх стандартних — без мерехтіння
            typeof(Control).GetMethod("SetStyle", BindingFlags.Instance | BindingFlags.NonPublic)?
                .Invoke(_buttons, new object[] { ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true });
            _buttons.Paint += PaintButtons;
            _buttons.MouseMove += (_, _) => _buttons.Invalidate();
            _buttons.MouseLeave += (_, _) => _buttons.Invalidate();
            _buttons.MouseDown += (_, _) => _buttons.Invalidate();
            _buttons.MouseUp += (_, _) => _buttons.Invalidate();
            _buttons.MouseEnter += (_, _) => { _hover = true; Invalidate(); };
            _buttons.MouseLeave += (_, _) => { _hover = false; Invalidate(); };
        }
        foreach (Control c in Controls)
            if (c is TextBox tb)
            {
                tb.MouseEnter += (_, _) => { _hover = true; Invalidate(); };
                tb.MouseLeave += (_, _) => { _hover = false; Invalidate(); };
            }
    }

    public void ApplyTheme(Palette p)
    {
        BackColor = p.Input;
        ForeColor = p.Text;
        Invalidate();
        _buttons?.Invalidate();
    }

    protected override void OnEnter(EventArgs e) { Invalidate(); base.OnEnter(e); }
    protected override void OnLeave(EventArgs e) { Invalidate(); base.OnLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); _buttons?.Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        e.Graphics.Clear(Enabled ? p.Input : Theme.Mix(p.Input, Theme.EffectiveBack(Parent, p), 0.5));
        var border = ContainsFocus && Enabled ? p.Accent : _hover && Enabled ? Theme.Mix(p.InputBorder, p.Text, 0.18) : p.InputBorder;
        using var pen = new Pen(border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private void PaintButtons(object? sender, PaintEventArgs e)
    {
        if (sender is not Control c) return;
        var p = Theme.P;
        var g = e.Graphics;
        var r = c.ClientRectangle;
        g.Clear(Enabled ? p.Input : Theme.Mix(p.Input, Theme.EffectiveBack(Parent, p), 0.5));
        var pt = c.PointToClient(MousePosition);
        bool over = Enabled && r.Contains(pt), down = over && (MouseButtons & MouseButtons.Left) != 0;
        int half = r.Height / 2;
        if (over)
        {
            using var hb = new SolidBrush(down ? p.Pressed : p.Hover);
            g.FillRectangle(hb, pt.Y < half ? new Rectangle(0, 0, r.Width, half) : new Rectangle(0, half, r.Width, r.Height - half));
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Enabled ? p.Muted : Theme.Mix(p.Muted, p.Input, 0.5), c.Sf(1.3f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = r.Width / 2f, w = c.Sf(3.2f), h = c.Sf(1.8f);
        float yu = half / 2f + 0.5f, yd = half + (r.Height - half) / 2f;
        g.DrawLines(pen, new[] { new PointF(cx - w, yu + h), new PointF(cx, yu - h), new PointF(cx + w, yu + h) });
        g.DrawLines(pen, new[] { new PointF(cx - w, yd - h), new PointF(cx, yd + h), new PointF(cx + w, yd - h) });
    }
}

/// <summary>Текстове поле з рамкою кольору теми (акцент — у фокусі).</summary>
public sealed class ThemedTextBox : TextBox, IThemed
{
    private const int WM_NCPAINT = 0x0085;

    public ThemedTextBox() => BorderStyle = BorderStyle.FixedSingle;

    public void ApplyTheme(Palette p)
    {
        BackColor = p.Input;
        ForeColor = p.Text;
        RedrawFrame();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WM_NCPAINT && BorderStyle == BorderStyle.FixedSingle) PaintFrame();
    }

    private void PaintFrame()
    {
        IntPtr dc = GetWindowDC(Handle);
        if (dc == IntPtr.Zero) return;
        try
        {
            using var g = Graphics.FromHdc(dc);
            using var pen = new Pen(Focused && Enabled ? Theme.P.Accent : Theme.P.InputBorder);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        finally { ReleaseDC(Handle, dc); }
    }

    private void RedrawFrame()
    {
        if (IsHandleCreated) RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x0400 | 0x0001); // RDW_FRAME | RDW_INVALIDATE
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); RedrawFrame(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); RedrawFrame(); }

    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr rgn, uint flags);
}

/// <summary>
/// Картка розділу параметрів: заокруглена панель із заголовком (номер кроку в «пігулці») і згортанням
/// клацанням по заголовку. Вміст — перший дочірній елемент (таблиця параметрів).
/// </summary>
public sealed class Card : Panel, IThemed
{
    private readonly string _badge, _title;
    private bool _collapsed, _hoverHeader;

    public Card(string title)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw |
                 ControlStyles.UserPaint, true);
        var m = Regex.Match(title, @"^(\d+(?:\.\d+)?)\.?\s+(.+)$");
        (_badge, _title) = m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : ("", title);
        Text = title;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(this.S(12), HeaderH, this.S(12), this.S(12));
        BackColor = Theme.P.Card;
    }

    private int HeaderH => this.S(42);

    /// <summary>Заголовок без номера поточною мовою: у словнику заголовки записані з номером («1. Геометрія об'єкта»).</summary>
    private string TitleText()
    {
        if (_badge.Length == 0 || !Lang.English) return Lang.T(_title);
        var m = Regex.Match(Lang.T(Text), @"^\d+(?:\.\d+)?\.?\s+(.+)$");
        return m.Success ? m.Groups[1].Value : Lang.T(_title);
    }

    public event EventHandler? CollapsedChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Collapsed
    {
        get => _collapsed;
        set
        {
            if (_collapsed == value) return;
            _collapsed = value;
            SuspendLayout();
            foreach (Control c in Controls) c.Visible = !value;
            if (value)
            {
                AutoSize = false;
                Height = HeaderH;
            }
            else AutoSize = true;
            ResumeLayout(true);
            Invalidate();
            CollapsedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ApplyTheme(Palette p)
    {
        BackColor = p.Card;
        ForeColor = p.Text;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var p = Theme.P;
        var g = e.Graphics;
        g.Clear(Theme.EffectiveBack(Parent, p));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Draw.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), this.Sf(8));
        using (var b = new SolidBrush(p.Card)) g.FillPath(b, path);
        using var pen = new Pen(p.Border);
        g.DrawPath(pen, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int x = this.S(12), hh = HeaderH;
        if (_badge.Length > 0)
        {
            var bf = Fonts.Semibold(8.5f);
            int bw = Math.Max(this.S(22), TextRenderer.MeasureText(_badge, bf).Width + this.S(4));
            var br = new RectangleF(x, (hh - this.S(22)) / 2f, bw, this.S(22));
            using (var path = Draw.Round(br, this.Sf(11)))
            using (var b = new SolidBrush(p.AccentSoft)) g.FillPath(b, path);
            TextRenderer.DrawText(g, _badge, bf, Rectangle.Round(br), p.Accent,
                                  TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            x += bw + this.S(8);
        }
        int chevron = this.S(28);
        TextRenderer.DrawText(g, TitleText(), Fonts.Semibold(10f), new Rectangle(x, 0, Math.Max(1, Width - x - chevron), hh), p.Text,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, _collapsed ? Glyphs.Down : Glyphs.Up, Fonts.Icon(8f), new Rectangle(Width - chevron - this.S(6), 0, chevron, hh),
                              _hoverHeader ? p.Text : p.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool h = e.Y < HeaderH;
        if (h != _hoverHeader)
        {
            _hoverHeader = h;
            Cursor = h ? Cursors.Hand : Cursors.Default;
            Invalidate(new Rectangle(0, 0, Width, HeaderH));
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverHeader) { _hoverHeader = false; Cursor = Cursors.Default; Invalidate(new Rectangle(0, 0, Width, HeaderH)); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && e.Y < HeaderH) Collapsed = !Collapsed;
    }
}

/// <summary>Панель інструментів над графіком або в'юпортом (фон картки, нижня рамка).</summary>
public sealed class Toolbar : FlowLayoutPanel, IThemed
{
    public Toolbar()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.P.Card;
    }

    public void ApplyTheme(Palette p)
    {
        BackColor = p.Card;
        ForeColor = p.Text;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.P.Border);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>Вертикальний розділювач груп на панелі інструментів.</summary>
public sealed class Separator : Control, IThemed
{
    public Separator()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Size = new Size(this.S(13), this.S(26));
        Margin = new Padding(0, this.S(4), 0, 0);
    }

    public void ApplyTheme(Palette p) => Invalidate();

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        e.Graphics.Clear(Theme.EffectiveBack(Parent, p));
        using var pen = new Pen(p.Border);
        e.Graphics.DrawLine(pen, Width / 2, this.S(3), Width / 2, Height - this.S(3));
    }
}

/// <summary>Вкладки без ярликів: сторінку вибирає бічна навігація.</summary>
public sealed class PagesHost : TabControl
{
    public PagesHost()
    {
        Appearance = TabAppearance.FlatButtons;
        ItemSize = new Size(0, 1);
        SizeMode = TabSizeMode.Fixed;
    }

    protected override void WndProc(ref Message m)
    {
        // TCM_ADJUSTRECT: сторінка займає всю площу елемента
        if (m.Msg == 0x1328 && !DesignMode) { m.Result = (IntPtr)1; return; }
        base.WndProc(ref m);
    }
}

/// <summary>Бічна навігація: групи сторінок зі значками; згортається до вузької смуги значків.</summary>
public sealed class NavRail : Control, IThemed
{
    public sealed record Item(string Glyph, string Text, TabPage Page);

    private readonly TabControl _tabs;
    private readonly List<(string Name, Item[] Items)> _groups = new();
    private readonly List<(Rectangle R, Item? Item)> _hits = new();
    private bool _compact;
    private int _hover = -1;
    private string? _tip;

    public NavRail(TabControl tabs)
    {
        _tabs = tabs;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Left;
        Width = this.S(212);
        tabs.SelectedIndexChanged += (_, _) => Invalidate();
    }

    public event EventHandler? CompactChanged;

    public void AddGroup(string name, params Item[] items) { _groups.Add((name, items)); Invalidate(); }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            Width = value ? this.S(52) : this.S(212);
            Invalidate();
            CompactChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ApplyTheme(Palette p) => Invalidate();

    private void BuildHits()
    {
        _hits.Clear();
        int x = this.S(6), w = Width - this.S(12), y = this.S(8);
        _hits.Add((new Rectangle(x, y, _compact ? w : this.S(40), this.S(36)), null));
        y += this.S(46);
        for (int gi = 0; gi < _groups.Count; gi++)
        {
            y += _compact ? (gi == 0 ? 0 : this.S(14)) : this.S(30);
            foreach (var it in _groups[gi].Items)
            {
                _hits.Add((new Rectangle(x, y, w, this.S(36)), it));
                y += this.S(38);
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        var g = e.Graphics;
        g.Clear(p.Nav);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(p.Border)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
        BuildHits();
        const TextFormatFlags mid = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        var icon = Fonts.Icon(12f);

        // кнопка згортання
        var tr = _hits[0].R;
        if (_hover == 0) using (var path = Draw.Round(tr, this.Sf(6))) using (var b = new SolidBrush(p.Hover)) g.FillPath(b, path);
        TextRenderer.DrawText(g, Glyphs.Menu, icon, tr, p.Text, mid | TextFormatFlags.HorizontalCenter);

        int hi = 1, y = this.S(54);
        for (int gi = 0; gi < _groups.Count; gi++)
        {
            if (_compact)
            {
                if (gi > 0)
                {
                    using var pen = new Pen(p.Border);
                    g.DrawLine(pen, this.S(14), y + this.S(7), Width - this.S(14), y + this.S(7));
                    y += this.S(14);
                }
            }
            else
            {
                TextRenderer.DrawText(g, Lang.T(_groups[gi].Name).ToUpperInvariant(), Fonts.Semibold(7.5f),
                                      new Rectangle(this.S(18), y, Width - this.S(24), this.S(30)), p.Muted,
                                      TextFormatFlags.Bottom | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                y += this.S(30);
            }
            foreach (var it in _groups[gi].Items)
            {
                var r = _hits[hi].R;
                bool sel = _tabs.SelectedTab == it.Page;
                if (sel || _hover == hi)
                {
                    using var path = Draw.Round(r, this.Sf(6));
                    using var b = new SolidBrush(sel ? p.AccentSoft : p.Hover);
                    g.FillPath(b, path);
                }
                if (sel)
                {
                    using var bar = Draw.Round(new RectangleF(r.Left + this.Sf(1), r.Top + this.Sf(10), this.Sf(3), r.Height - this.Sf(20)), this.Sf(1.5f));
                    using var ab = new SolidBrush(p.Accent);
                    g.FillPath(ab, bar);
                }
                var ir = new Rectangle(r.Left, r.Top, _compact ? r.Width : this.S(40), r.Height);
                TextRenderer.DrawText(g, it.Glyph, icon, ir, sel ? p.Accent : p.Text, mid | TextFormatFlags.HorizontalCenter);
                if (!_compact)
                    TextRenderer.DrawText(g, Lang.T(it.Text), sel ? Fonts.Semibold(9.5f) : Fonts.Ui(9.5f),
                                          new Rectangle(r.Left + this.S(44), r.Top, r.Width - this.S(48), r.Height), p.Text,
                                          mid | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                hi++;
                y += this.S(38);
            }
        }
    }

    private int HitTest(Point pt)
    {
        if (_hits.Count == 0) BuildHits();
        for (int i = 0; i < _hits.Count; i++) if (_hits[i].R.Contains(pt)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = HitTest(e.Location);
        if (h == _hover) return;
        _hover = h;
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
        string? tip = h == 0 ? (_compact ? "Розгорнути меню" : "Згорнути меню") : h > 0 && _compact ? _hits[h].Item!.Text : null;
        if (tip != _tip)
        {
            _tip = tip;
            Theme.Tips.Hide(this);
            if (tip != null) Theme.Tips.Show(tip, this, Width + this.S(4), _hits[h].R.Top + this.S(4), 2500);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        _tip = null;
        Theme.Tips.Hide(this);
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        int h = HitTest(e.Location);
        if (h == 0) Compact = !Compact;
        else if (h > 0) _tabs.SelectedTab = _hits[h].Item!.Page;
    }
}

/// <summary>Верхня панель: логотип, назва й дії праворуч.</summary>
public sealed class HeaderBar : Panel, IThemed
{
    private readonly string _title, _subtitle;

    public HeaderBar(string title, string subtitle)
    {
        _title = title;
        _subtitle = subtitle;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Top;
        Height = this.S(54);
        Actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Padding = new Padding(0, this.S(10), this.S(10), 0),
        };
        Theme.Back(Actions, BackRole.Nav);
        Controls.Add(Actions);
    }

    public FlowLayoutPanel Actions { get; }

    public void ApplyTheme(Palette p)
    {
        BackColor = p.Nav;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        var g = e.Graphics;
        g.Clear(p.Nav);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);

        // логотип: акцентний квадрат з профілем крила й лініями течії
        float s = this.Sf(32), x0 = this.Sf(14), y0 = (Height - s) / 2f;
        using (var path = Draw.Round(new RectangleF(x0, y0, s, s), this.Sf(8)))
        using (var b = new LinearGradientBrush(new PointF(x0, y0), new PointF(x0 + s, y0 + s), Theme.Mix(p.Accent, Color.White, 0.15), Theme.Mix(p.Accent, Color.Black, 0.2)))
            g.FillPath(b, path);
        var foil = new List<PointF>();
        for (int k = 0; k <= 24; k++)
        {
            double t = 1 - Math.Cos(Math.PI * k / 24) * 0.5 - 0.5;
            double yt = 5 * 0.16 * (0.2969 * Math.Sqrt(t) - 0.126 * t - 0.3516 * t * t + 0.2843 * t * t * t - 0.1036 * t * t * t * t);
            foil.Add(new PointF((float)(x0 + s * (0.16 + 0.68 * t)), (float)(y0 + s * (0.56 - 0.68 * yt - 0.06 * t))));
        }
        for (int k = 24; k >= 0; k--)
        {
            double t = 1 - Math.Cos(Math.PI * k / 24) * 0.5 - 0.5;
            double yt = 5 * 0.16 * (0.2969 * Math.Sqrt(t) - 0.126 * t - 0.3516 * t * t + 0.2843 * t * t * t - 0.1036 * t * t * t * t);
            foil.Add(new PointF((float)(x0 + s * (0.16 + 0.68 * t)), (float)(y0 + s * (0.56 + 0.68 * yt - 0.06 * t))));
        }
        using (var wb = new SolidBrush(Color.FromArgb(245, 255, 255, 255))) g.FillPolygon(wb, foil.ToArray());
        using (var lp = new Pen(Color.FromArgb(190, 255, 255, 255), this.Sf(1.3f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawBezier(lp, x0 + s * 0.1f, y0 + s * 0.3f, x0 + s * 0.35f, y0 + s * 0.18f, x0 + s * 0.62f, y0 + s * 0.2f, x0 + s * 0.9f, y0 + s * 0.3f);
            g.DrawBezier(lp, x0 + s * 0.1f, y0 + s * 0.8f, x0 + s * 0.4f, y0 + s * 0.84f, x0 + s * 0.66f, y0 + s * 0.8f, x0 + s * 0.9f, y0 + s * 0.74f);
        }

        int tx = (int)(x0 + s + this.Sf(12));
        var tf = Fonts.Semibold(13f);
        var tsz = TextRenderer.MeasureText(g, _title, tf, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, _title, tf, new Rectangle(tx, 0, tsz.Width + 4, Height), p.Text,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        int sx = tx + tsz.Width + this.S(12);
        int room = Width - Actions.Width - sx - this.S(8);
        if (room > this.S(80))
            TextRenderer.DrawText(g, Lang.T(_subtitle), Fonts.Ui(9f), new Rectangle(sx, this.S(2), room, Height), p.Muted,
                                  TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

/// <summary>Ліва панель параметрів задачі із заголовком; згортається у вузьку смугу.</summary>
public sealed class ParamsPanel : Panel, IThemed
{
    private readonly string _title;
    private readonly ThemedButton _toggle;
    private readonly int _expandedWidth;
    private bool _collapsed;

    public ParamsPanel(int width, string title)
    {
        _title = title;
        _expandedWidth = width;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Left;
        Width = width;
        Padding = new Padding(0, this.S(46), 1, 0);
        Body = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(this.S(12), this.S(2), this.S(4), this.S(12)),
        };
        _toggle = new ThemedButton
        {
            Kind = ButtonKind.Subtle, Glyph = Glyphs.Left, IconOnly = true, Size = new Size(this.S(32), this.S(32)),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        _toggle.Click += (_, _) => Collapsed = !Collapsed;
        Theme.Tips.SetToolTip(_toggle, "Згорнути / розгорнути панель параметрів");
        Controls.Add(Body);
        Controls.Add(_toggle);
        PlaceToggle();
        Theme.Back(this, BackRole.Window);
    }

    public FlowLayoutPanel Body { get; }

    public event EventHandler? CollapsedChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Collapsed
    {
        get => _collapsed;
        set
        {
            if (_collapsed == value) return;
            _collapsed = value;
            Body.Visible = !value;
            Width = value ? this.S(46) : _expandedWidth;
            _toggle.Glyph = value ? Glyphs.Right : Glyphs.Left;
            Cursor = value ? Cursors.Hand : Cursors.Default;
            PlaceToggle();
            Invalidate();
            CollapsedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void PlaceToggle() =>
        _toggle.Location = _collapsed ? new Point(this.S(7), this.S(8)) : new Point(Width - this.S(42), this.S(8));

    public void ApplyTheme(Palette p)
    {
        BackColor = p.Window;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.P;
        var g = e.Graphics;
        g.Clear(p.Window);
        using (var pen = new Pen(p.Border)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
        if (_collapsed)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var st = g.Save();
            g.TranslateTransform(Width / 2f - this.Sf(9), this.Sf(56));
            g.RotateTransform(90);
            using var b = new SolidBrush(p.Muted);
            g.DrawString(Lang.T(_title), Fonts.Semibold(9.5f), b, 0, 0);
            g.Restore(st);
            return;
        }
        TextRenderer.DrawText(g, Glyphs.Sliders, Fonts.Icon(11f), new Rectangle(this.S(16), 0, this.S(24), this.S(46)), p.Accent,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, Lang.T(_title), Fonts.Semibold(10.5f), new Rectangle(this.S(44), 0, Width - this.S(96), this.S(46)), p.Text,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (_collapsed && e.Button == MouseButtons.Left) Collapsed = false;
    }
}
