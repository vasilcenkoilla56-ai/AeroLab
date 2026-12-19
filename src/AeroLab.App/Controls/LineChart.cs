using System.Drawing.Drawing2D;
using AeroLab.App.Ui;

namespace AeroLab.App.Controls;

public sealed class ChartSeries
{
    public ChartSeries(string name, double[] x, double[] y, Color color, bool markers = false, bool line = true)
    {
        Name = name; X = x; Y = y; Color = color; Markers = markers; Line = line;
    }

    public bool Line { get; }

    public string Name { get; }
    public double[] X { get; }
    public double[] Y { get; }
    public Color Color { get; }
    public bool Markers { get; }
}

/// <summary>Простий лінійний графік: авто-масштаб, «гарні» поділки, легенда, інверсія осі Y.</summary>
public sealed class LineChart : Control, IThemed
{
    private readonly List<ChartSeries> _series = new();
    private string _title = "", _xLabel = "", _yLabel = "";
    private bool _invertY;

    public LineChart()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyText { get; set; } = "Немає даних — виконайте розрахунок.";

    public void SetData(string title, string xLabel, string yLabel, bool invertY, params ChartSeries[] series)
    {
        _title = title; _xLabel = xLabel; _yLabel = yLabel; _invertY = invertY;
        _series.Clear();
        _series.AddRange(series.Where(s => s.X.Length > 0));
        Invalidate();
    }

    public void Clear() { _series.Clear(); Invalidate(); }

    public void ApplyTheme(Palette p) => Invalidate();

    protected override void OnPaint(PaintEventArgs e) => Render(e.Graphics, ClientRectangle);

    public Bitmap RenderToBitmap(int width, int height)
    {
        var bmp = new Bitmap(width, height);
        using var g = Graphics.FromImage(bmp);
        Render(g, new Rectangle(0, 0, width, height));
        return bmp;
    }

    private void Render(Graphics g, Rectangle r)
    {
        var pal = Theme.P;
        g.Clear(pal.ChartBack);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var font = new Font("Segoe UI", 9f);
        using var bold = new Font("Segoe UI", 10f, FontStyle.Bold);
        using var gray = new SolidBrush(pal.ChartText);
        using var textBrush = new SolidBrush(pal.Text);

        var pts = _series.SelectMany(s => s.X.Zip(s.Y)).Where(p => double.IsFinite(p.First) && double.IsFinite(p.Second)).ToList();
        if (pts.Count == 0)
        {
            var size = g.MeasureString(EmptyText, font);
            g.DrawString(Lang.T(EmptyText), font, gray, r.Left + (r.Width - size.Width) / 2, r.Top + (r.Height - size.Height) / 2);
            return;
        }

        double xmin = pts.Min(p => p.First), xmax = pts.Max(p => p.First);
        double ymin = pts.Min(p => p.Second), ymax = pts.Max(p => p.Second);
        Expand(ref xmin, ref xmax);
        Expand(ref ymin, ref ymax);
        double xs = NiceStep((xmax - xmin) / 7), ys = NiceStep((ymax - ymin) / 6);
        xmin = Math.Floor(xmin / xs) * xs; xmax = Math.Ceiling(xmax / xs) * xs;
        double dataTop = _invertY ? ymin : ymax;
        ymin = Math.Floor(ymin / ys) * ys; ymax = Math.Ceiling(ymax / ys) * ys;
        // лінія точно на верхній рамці зливається з нею (напр. «Допустиме напруження») — ще одна поділка зверху
        if (!_invertY && ymax - dataTop < 0.02 * ys) ymax += ys;
        else if (_invertY && dataTop - ymin < 0.02 * ys) ymin -= ys;

        float lh = font.GetHeight(g);
        float yLabelW = new[] { ymin, ymax, (ymin + ymax) / 2 }.Max(v => g.MeasureString(Fmt(v, ys), font).Width);
        var plot = new RectangleF(r.Left + yLabelW + lh + 16, r.Top + lh * 2 + 8,
                                  0, 0);
        plot.Width = r.Right - plot.Left - 16;
        plot.Height = r.Bottom - plot.Top - lh * 2 - 14;
        if (plot.Width < 20 || plot.Height < 20) return;

        float X(double v) => (float)(plot.Left + (v - xmin) / (xmax - xmin) * plot.Width);
        float Y(double v) => _invertY
            ? (float)(plot.Top + (v - ymin) / (ymax - ymin) * plot.Height)
            : (float)(plot.Bottom - (v - ymin) / (ymax - ymin) * plot.Height);

        using var gridPen = new Pen(pal.ChartGrid);
        using var axisPen = new Pen(pal.ChartAxis);
        for (double v = xmin; v <= xmax + xs * 0.01; v += xs)
        {
            float x = X(v);
            g.DrawLine(gridPen, x, plot.Top, x, plot.Bottom);
            var s = Fmt(v, xs);
            var sz = g.MeasureString(s, font);
            g.DrawString(s, font, gray, x - sz.Width / 2, plot.Bottom + 3);
        }
        for (double v = ymin; v <= ymax + ys * 0.01; v += ys)
        {
            float y = Y(v);
            g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
            var s = Fmt(v, ys);
            var sz = g.MeasureString(s, font);
            g.DrawString(s, font, gray, plot.Left - sz.Width - 4, y - sz.Height / 2);
        }
        if (ymin < 0 && ymax > 0) g.DrawLine(axisPen, plot.Left, Y(0), plot.Right, Y(0));
        g.DrawRectangle(axisPen, plot.X, plot.Y, plot.Width, plot.Height);

        var oldClip = g.Clip;
        g.SetClip(plot);
        foreach (var s in _series)
        {
            using var pen = new Pen(Theme.Readable(s.Color), 2f);
            using var brush = new SolidBrush(Theme.Readable(s.Color));
            var seg = new List<PointF>();
            for (int i = 0; i <= s.X.Length; i++)
            {
                bool ok = i < s.X.Length && double.IsFinite(s.X[i]) && double.IsFinite(s.Y[i]);
                if (ok) seg.Add(new PointF(X(s.X[i]), Y(s.Y[i])));
                if (!ok || i == s.X.Length)
                {
                    if (s.Line && seg.Count > 1) g.DrawLines(pen, seg.ToArray());
                    if (s.Markers) foreach (var p in seg) g.FillEllipse(brush, p.X - 3, p.Y - 3, 6, 6);
                    seg.Clear();
                }
            }
        }
        g.Clip = oldClip;

        // підписи
        g.DrawString(Lang.T(_title), bold, textBrush, plot.Left, r.Top + 4);
        var xl = g.MeasureString(_xLabel, font);
        g.DrawString(Lang.T(_xLabel), font, gray, plot.Left + (plot.Width - xl.Width) / 2, plot.Bottom + lh + 4);
        var st = g.Save();
        g.TranslateTransform(r.Left + 2, plot.Top + plot.Height / 2);
        g.RotateTransform(-90);
        var yl = g.MeasureString(_yLabel, font);
        g.DrawString(Lang.T(_yLabel), font, gray, -yl.Width / 2, 0);
        g.Restore(st);

        // легенда
        float ly = plot.Top + 6;
        float lw = _series.Count == 0 ? 0 : _series.Max(s => g.MeasureString(s.Name, font).Width) + 34;
        if (_series.Count > 1 || !string.IsNullOrEmpty(_series[0].Name))
        {
            using var bg = new SolidBrush(Color.FromArgb(225, pal.ChartBack));
            g.FillRectangle(bg, plot.Right - lw - 8, ly - 2, lw + 4, _series.Count * (lh + 2) + 4);
            foreach (var s in _series)
            {
                using var pen = new Pen(Theme.Readable(s.Color), 2.5f);
                g.DrawLine(pen, plot.Right - lw - 2, ly + lh / 2, plot.Right - lw + 20, ly + lh / 2);
                g.DrawString(Lang.T(s.Name), font, textBrush, plot.Right - lw + 24, ly);
                ly += lh + 2;
            }
        }
    }

    private static void Expand(ref double min, ref double max)
    {
        if (max - min < 1e-12)
        {
            double d = Math.Abs(min) > 1e-9 ? Math.Abs(min) * 0.1 : 1;
            min -= d; max += d;
        }
    }

    private static double NiceStep(double raw)
    {
        if (raw <= 0 || !double.IsFinite(raw)) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double f = raw / p;
        return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
    }

    private static string Fmt(double v, double step)
    {
        if (Math.Abs(v) < step * 1e-6) v = 0;
        double av = Math.Abs(v);
        if (av != 0 && (av >= 1e5 || av < 1e-3)) return v.ToString("0.##E+0");
        int dec = Math.Max(0, (int)Math.Ceiling(-Math.Log10(step)));
        return v.ToString("F" + Math.Min(dec, 6));
    }
}
