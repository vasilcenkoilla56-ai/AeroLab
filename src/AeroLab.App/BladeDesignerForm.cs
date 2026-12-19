using System.Drawing.Drawing2D;
using System.Globalization;
using AeroLab.App.Ui;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;

namespace AeroLab.App;

/// <summary>
/// Конструктор лопаті: таблиця перерізів (r/R, хорда c/R, кут β, профіль NACA, стріловидність s/R) з живим
/// переглядом плану лопаті й крутки. Між перерізами хорда, кут і стріловидність інтерполюються монотонним
/// кубічним сплайном, профілі змішуються лінійно.
/// </summary>
public sealed class BladeDesignerForm : Form
{
    private readonly DataGridView _grid;
    private readonly Panel _preview;
    private readonly Label _status;
    private readonly double _diameter, _hubDiameter;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public List<BladeSection> Sections { get; private set; }

    private int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    public BladeDesignerForm(IReadOnlyList<BladeSection> sections, double diameter, double hubDiameter, string title)
    {
        _diameter = diameter;
        _hubDiameter = hubDiameter;
        Sections = sections.OrderBy(s => s.RFrac).ToList();
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Segoe UI", 9f);
        Text = "Конструктор лопаті — " + title;
        Size = new Size(S(1060), S(700));
        MinimumSize = new Size(S(820), S(520));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;

        _grid = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersWidth = S(36),
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.CellSelect,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        };
        _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _grid.Columns.Add(Col("r", "r / R", 60));
        _grid.Columns.Add(Col("c", "Хорда c / R", 80));
        _grid.Columns.Add(Col("mm", "Хорда, мм", 70, readOnly: true));
        _grid.Columns.Add(Col("beta", "Кут β, °", 65));
        _grid.Columns.Add(Col("naca", "NACA", 60));
        _grid.Columns.Add(Col("sweep", "Стріловидн. s / R", 85));
        _grid.CellEndEdit += (_, _) => FromGrid(true);
        _grid.CellValidating += (_, e) =>
        {
            if (e.ColumnIndex is 0 or 1 or 3 or 5 && !TryNum(e.FormattedValue?.ToString(), out double _))
            {
                e.Cancel = true;
                _status!.Text = "Введіть число (крапка або кома як роздільник).";
            }
        };

        var add = new ThemedButton { Text = "+ Переріз", Width = S(100), Height = S(30) };
        var del = new ThemedButton { Text = "− Видалити", Width = S(100), Height = S(30) };
        var pitch = new ThemedButton { Text = "Сталий крок…", Width = S(120), Height = S(30) };
        var naca = new ThemedButton { Text = "Профіль для всіх…", Width = S(140), Height = S(30) };
        var scaleC = new ThemedButton { Text = "Хорда × k…", Width = S(110), Height = S(30) };
        add.Click += (_, _) => AddSection();
        del.Click += (_, _) => DeleteSection();
        pitch.Click += (_, _) => SetPitch();
        naca.Click += (_, _) => SetNacaAll();
        scaleC.Click += (_, _) => ScaleChord();
        // автовисота: на вузькій панелі кнопки переносяться в другий ряд і лишаються видимими
        var tools = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            Padding = new Padding(S(2), S(3), 0, S(3)),
        };
        tools.Controls.AddRange(new Control[] { add, del, pitch, naca, scaleC });

        _status = Theme.Role(new Label { Dock = DockStyle.Bottom, Height = S(44), Padding = new Padding(S(6)) }, TextRole.Info);
        var ok = new ThemedButton { Text = "Застосувати", Width = S(120), Height = S(32), DialogResult = DialogResult.None };
        var cancel = new ThemedButton { Text = "Скасувати", Width = S(110), Height = S(32), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => Accept();
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(42), FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(S(4)) };
        bottom.Controls.AddRange(new Control[] { cancel, ok });
        AcceptButton = ok;
        CancelButton = cancel;

        var left = new Panel { Dock = DockStyle.Fill };
        left.Controls.Add(_grid);
        left.Controls.Add(tools);
        left.Controls.Add(_status);

        _preview = new DoubleBufferedPanel { Dock = DockStyle.Fill };
        _preview.Paint += (_, e) => DrawPreview(e.Graphics, _preview.ClientRectangle);
        _preview.Resize += (_, _) => _preview.Invalidate();

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = S(6) };
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(_preview);
        Controls.Add(split);
        Controls.Add(bottom);
        Shown += (_, _) => split.SplitterDistance = S(520);

        ToGrid();
        FromGrid(false);
        ok.Kind = ButtonKind.Primary;
        Theme.Apply(this);
    }

    private DataGridViewTextBoxColumn Col(string name, string header, int width, bool readOnly = false) => new()
    {
        Name = name, HeaderText = header, FillWeight = width, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.NotSortable,
        DefaultCellStyle = readOnly ? new DataGridViewCellStyle { ForeColor = Color.Gray } : new DataGridViewCellStyle(),
    };

    private static bool TryNum(string? s, out double v) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, Inv, out v) && double.IsFinite(v);

    private void ToGrid()
    {
        _grid.Rows.Clear();
        foreach (var s in Sections)
            _grid.Rows.Add(s.RFrac.ToString("0.###", Inv), s.ChordFrac.ToString("0.####", Inv),
                           (s.ChordFrac * _diameter / 2 * 1000).ToString("0.#", Inv), s.BetaDeg.ToString("0.##", Inv),
                           s.Naca, s.SweepFrac.ToString("0.###", Inv));
    }

    /// <summary>Таблиця → перерізи (з перевіркою); sort — упорядкувати рядки за r/R.</summary>
    private bool FromGrid(bool sort)
    {
        var list = new List<BladeSection>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            string V(int c) => row.Cells[c].Value?.ToString() ?? "";
            if (!TryNum(V(0), out double r) || !TryNum(V(1), out double c) || !TryNum(V(3), out double b))
            {
                _status.Text = $"Рядок {row.Index + 1}: r/R, хорда й кут мають бути числами.";
                _preview.Invalidate();
                return false;
            }
            TryNum(V(5), out double sw);
            list.Add(new BladeSection(r, c, b, V(4).Trim(), sw));
        }
        string? err = BladeShape.Validate(list);
        if (err == null)
        {
            Sections = list.OrderBy(s => s.RFrac).ToList();
            if (sort && !list.SequenceEqual(Sections)) ToGrid();
            else
                for (int i = 0; i < _grid.Rows.Count && i < Sections.Count; i++)
                    _grid.Rows[i].Cells[2].Value = (Sections[i].ChordFrac * _diameter / 2 * 1000).ToString("0.#", Inv);
            double hubFrac = _hubDiameter / _diameter;
            _status.Text = Sections[0].RFrac > hubFrac + 0.02
                ? $"Перший переріз (r/R = {Sections[0].RFrac:0.###}) далі від втулки (r/R = {hubFrac:0.###}): до нього хорда й кут сталі."
                : $"{Sections.Count} перерізів; площа лопаті в плані {PlanArea():0.####} м². Між перерізами — монотонний сплайн.";
        }
        else _status.Text = "⚠ " + err;
        _preview.Invalidate();
        return err == null;
    }

    private double PlanArea()
    {
        double R = _diameter / 2, rh = _hubDiameter / 2, a = 0;
        const int n = 200;
        for (int k = 0; k < n; k++)
        {
            double r = rh + (k + 0.5) * (R - rh) / n;
            a += BladeShape.ChordFrac(Sections, r / R) * R * (R - rh) / n;
        }
        return a;
    }

    private void AddSection()
    {
        if (!FromGrid(true)) return;
        int i = Math.Clamp(_grid.CurrentCell?.RowIndex ?? Sections.Count - 2, 0, Sections.Count - 2);
        var a = Sections[i];
        var b = Sections[i + 1];
        double r = 0.5 * (a.RFrac + b.RFrac);
        var (na, nb, t) = BladeShape.Profile(Sections, r);
        Sections.Insert(i + 1, new BladeSection(Math.Round(r, 4), Math.Round(BladeShape.ChordFrac(Sections, r), 5),
            Math.Round(BladeShape.BetaDeg(Sections, r), 2), t < 0.5 ? na : nb, Math.Round(BladeShape.SweepFrac(Sections, r), 4)));
        ToGrid();
        FromGrid(false);
        _grid.CurrentCell = _grid.Rows[i + 1].Cells[0];
    }

    private void DeleteSection()
    {
        if (_grid.Rows.Count <= 2) { _status.Text = "Потрібно щонайменше два перерізи."; return; }
        int i = _grid.CurrentCell?.RowIndex ?? -1;
        if (i < 0) return;
        _grid.Rows.RemoveAt(i);
        FromGrid(true);
    }

    private string? Ask(string prompt, string value)
    {
        using var f = new Form
        {
            Text = "Конструктор лопаті", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(S(380), S(110)), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font,
        };
        var l = new Label { Text = prompt, Location = new Point(S(10), S(10)), AutoSize = true, MaximumSize = new Size(S(360), 0) };
        var t = new ThemedTextBox { Text = value, Location = new Point(S(10), S(42)), Width = S(360) };
        var ok = new ThemedButton { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(S(200), S(72)), Width = S(80) };
        var cancel = new ThemedButton { Text = "Скасувати", DialogResult = DialogResult.Cancel, Location = new Point(S(290), S(72)), Width = S(80) };
        f.Controls.AddRange(new Control[] { l, t, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        ok.Kind = ButtonKind.Primary;
        Theme.Apply(f);
        return f.ShowDialog(this) == DialogResult.OK ? t.Text : null;
    }

    private void SetPitch()
    {
        if (!FromGrid(true)) return;
        double r75 = 0.75 * _diameter / 2, b75 = BladeShape.BetaDeg(Sections, 0.75);
        double h0 = 2 * Math.PI * r75 * Math.Tan(b75 * Math.PI / 180);
        if (Ask("Геометричний крок H, м: кут кожного перерізу β = atan(H / 2πr).", h0.ToString("0.###", Inv)) is not { } s) return;
        if (!TryNum(s, out double h) || h <= 0) { _status.Text = "Крок має бути додатним числом."; return; }
        Sections = Sections.Select(x => x with { BetaDeg = Math.Round(Math.Atan(h / (Math.PI * _diameter * Math.Max(x.RFrac, 1e-3))) * 180 / Math.PI, 2) }).ToList();
        ToGrid();
        FromGrid(false);
    }

    private void SetNacaAll()
    {
        if (!FromGrid(true)) return;
        if (Ask("Профіль NACA для всіх перерізів (4 цифри), або два через «-» — від кореня до кінця з плавною зміною товщини (напр. 4418-4409):",
                Sections[0].Naca + "-" + Sections[^1].Naca) is not { } s) return;
        var parts = s.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        try
        {
            foreach (var p in parts) ShapeFactory.Naca4(p, 1, 20);
            if (parts.Length == 1) Sections = Sections.Select(x => x with { Naca = parts[0] }).ToList();
            else if (parts.Length == 2)
            {
                // кривизна — з кореневого коду; товщина змінюється лінійно від кореня до кінця
                int t0 = int.Parse(parts[0][2..], Inv), t1 = int.Parse(parts[1][2..], Inv);
                double r0 = Sections[0].RFrac, r1 = Sections[^1].RFrac;
                Sections = Sections.Select(x =>
                {
                    double f = (x.RFrac - r0) / Math.Max(r1 - r0, 1e-9);
                    string camber = f < 0.5 ? parts[0][..2] : parts[1][..2];
                    int t = (int)Math.Round(t0 + (t1 - t0) * f);
                    return x with { Naca = camber + Math.Clamp(t, 1, 99).ToString("00", Inv) };
                }).ToList();
            }
            else { _status.Text = "Вкажіть один або два коди NACA."; return; }
        }
        catch (FormatException e) { _status.Text = e.Message; return; }
        ToGrid();
        FromGrid(false);
    }

    private void ScaleChord()
    {
        if (!FromGrid(true)) return;
        if (Ask("Помножити хорду всіх перерізів на k (наприклад 1.2 — ширша лопать, більша тяга й потужність):", "1.2") is not { } s) return;
        if (!TryNum(s, out double k) || k <= 0) { _status.Text = "k має бути додатним числом."; return; }
        Sections = Sections.Select(x => x with { ChordFrac = Math.Round(x.ChordFrac * k, 5) }).ToList();
        ToGrid();
        FromGrid(false);
    }

    private void Accept()
    {
        _grid.EndEdit();
        if (!FromGrid(true)) return;
        DialogResult = DialogResult.OK;
        Close();
    }

    // ---------------------------------------------------------------- перегляд

    private void DrawPreview(Graphics g, Rectangle r)
    {
        var pal = Theme.P;
        g.Clear(pal.ChartBack);
        using var textB = new SolidBrush(pal.Text);
        using var dimB = new SolidBrush(pal.ChartText);
        using var axisP = new Pen(pal.ChartAxis);
        using var textP = new Pen(pal.Text);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font("Segoe UI", 8.5f);
        float lh = font.GetHeight(g);
        var secs = Sections;
        if (secs.Count < 2) return;
        double R = _diameter / 2, rh = _hubDiameter / 2;

        // ---- план лопаті (розгорнутий): уздовж осі — r, поперек — положення кромок; передня кромка — вгору (у бік обертання)
        int n = 120;
        var rs = Enumerable.Range(0, n + 1).Select(k => rh / R + (1 - rh / R) * k / n).ToArray();
        var le = rs.Select(f => -BladeShape.SweepFrac(secs, f) + 0.25 * BladeShape.ChordFrac(secs, f)).ToArray();
        var te = rs.Select(f => -BladeShape.SweepFrac(secs, f) - 0.75 * BladeShape.ChordFrac(secs, f)).ToArray();
        double yMax = Math.Max(le.Max(), 0.05), yMin = Math.Min(te.Min(), -0.05);
        var plan = new RectangleF(r.Left + S(40), r.Top + lh + S(14), r.Width - S(60), (r.Height - lh * 4) * 0.5f);
        double sx = plan.Width / 1.0, sy = Math.Min(plan.Height / (yMax - yMin), sx);
        float cy0 = (float)(plan.Top + plan.Height / 2 + (yMax + yMin) / 2 * sy);
        PointF P(double f, double y) => new((float)(plan.Left + f * sx), (float)(cy0 - y * sy));
        g.DrawString(Lang.T("План лопаті (у частках R; передня кромка — вгорі, обертання — вгору)"), font, textB, r.Left + S(8), r.Top + S(4));
        using (var axis = new Pen(pal.ChartAxis) { DashStyle = DashStyle.Dash })
        {
            g.DrawLine(axis, P(0, 0), P(1, 0));
            g.DrawLine(axis, P(rh / R, yMin), P(rh / R, yMax));
        }
        var poly = le.Select((y, k) => P(rs[k], y)).Concat(te.Select((y, k) => P(rs[k], y)).Reverse()).ToArray();
        using (var fill = new LinearGradientBrush(new PointF(plan.Left, 0), new PointF(plan.Right, 0), Color.FromArgb(180, 196, 220), Color.FromArgb(120, 150, 196)))
            g.FillPolygon(fill, poly);
        g.DrawPolygon(axisP, poly);
        // лінія чверті хорди і перерізи
        using (var q = new Pen(Color.FromArgb(200, 80, 40), 1.2f))
            g.DrawLines(q, rs.Select(f => P(f, -BladeShape.SweepFrac(secs, f))).ToArray());
        foreach (var s in secs)
        {
            double y0 = -s.SweepFrac + 0.25 * s.ChordFrac, y1 = -s.SweepFrac - 0.75 * s.ChordFrac;
            g.DrawLine(textP, P(s.RFrac, y0), P(s.RFrac, y1));
            var lbl = s.Naca;
            var sz = g.MeasureString(lbl, font);
            var pt = P(s.RFrac, y1);
            g.DrawString(lbl, font, dimB, pt.X - sz.Width / 2, pt.Y + 2);
        }

        // ---- крутка β(r) і відносна товщина
        var chart = new RectangleF(r.Left + S(40), plan.Bottom + lh * 2 + S(10), r.Width - S(60), r.Bottom - plan.Bottom - lh * 3 - S(26));
        if (chart.Height < 30) return;
        g.DrawString(Lang.T("Кут β(r), ° (синій) і товщина профілю t/c, % (сірий)"), font, textB, chart.Left - S(32), chart.Top - lh - S(4));
        var betas = rs.Select(f => BladeShape.BetaDeg(secs, f)).ToArray();
        var thick = rs.Select(f =>
        {
            var (a, b, t) = BladeShape.Profile(secs, f);
            double ta = int.Parse(a[2..], Inv), tb = int.Parse(b[2..], Inv);
            return ta + (tb - ta) * t;
        }).ToArray();
        double bMin = Math.Min(0, Math.Floor(Math.Min(betas.Min(), thick.Min()) / 10) * 10);
        double bMax = Math.Max(10, Math.Ceiling(Math.Max(betas.Max(), thick.Max()) / 10) * 10);
        PointF C(double f, double v) => new((float)(chart.Left + f * chart.Width), (float)(chart.Bottom - (v - bMin) / (bMax - bMin) * chart.Height));
        g.DrawRectangle(axisP, chart.X, chart.Y, chart.Width, chart.Height);
        for (double v = bMin; v <= bMax + 1e-9; v += 10)
        {
            var p = C(0, v);
            using var gp = new Pen(pal.ChartGrid);
            g.DrawLine(gp, chart.Left, p.Y, chart.Right, p.Y);
            g.DrawString(v.ToString("0", Inv), font, dimB, chart.Left - S(26), p.Y - lh / 2);
        }
        for (int k = 0; k <= 5; k++)
        {
            double f = k / 5.0;
            var p = C(f, bMin);
            g.DrawString(f.ToString("0.0", Inv), font, dimB, p.X - S(8), chart.Bottom + 2);
        }
        g.DrawString("r / R", font, dimB, chart.Right - S(30), chart.Bottom + lh + 2);
        using (var tp = new Pen(Color.Gray, 1.5f) { DashStyle = DashStyle.Dash })
            g.DrawLines(tp, rs.Select((f, k) => C(f, thick[k])).ToArray());
        using (var bp = new Pen(Theme.Readable(Color.FromArgb(31, 119, 180)), 2f))
            g.DrawLines(bp, rs.Select((f, k) => C(f, betas[k])).ToArray());
        foreach (var s in secs)
        {
            var p = C(s.RFrac, s.BetaDeg);
            using (var wb = new SolidBrush(pal.ChartBack)) g.FillEllipse(wb, p.X - 3.5f, p.Y - 3.5f, 7, 7);
            g.DrawEllipse(Pens.SteelBlue, p.X - 3.5f, p.Y - 3.5f, 7, 7);
        }
    }

    private sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel() => DoubleBuffered = true;
    }
}
