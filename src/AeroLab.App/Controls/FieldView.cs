using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AeroLab.App.Rendering;
using AeroLab.App.Ui;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;

namespace AeroLab.App.Controls;

public enum FieldMode { Speed, Pressure, Vorticity }

/// <summary>
/// Візуалізація поля потоку: теплова карта, лінії течії, контур тіла, шкала кольорів і анімовані частинки.
/// Статична частина (карта, лінії, осі) малюється один раз на нове поле в кешований растр, а кожен кадр анімації
/// лише переносить його й домальовує частинки, що рухаються з локальною швидкістю потоку.
/// </summary>
public sealed class FieldView : Control, IThemed
{
    private FlowFieldGrid? _grid;
    private IReadOnlyList<Vec2>? _outline;
    private List<List<Vec2>>? _streams;
    private Bitmap? _heat;
    private double _vmin, _vmax;
    private bool _haveRange;
    private FieldMode _mode = FieldMode.Speed;
    private bool _showStreamlines = true;

    // кеш статичного шару
    private Bitmap? _static;
    private Size _staticSize;
    private int _version, _staticVersion = -1;
    private FrameLayout _layout;

    // частинки
    private const int ParticleCount = 700, Trail = 7;
    private readonly float[] _px = new float[ParticleCount], _py = new float[ParticleCount];
    private readonly float[] _age = new float[ParticleCount], _life = new float[ParticleCount];
    private readonly float[] _tx = new float[ParticleCount * Trail], _ty = new float[ParticleCount * Trail];
    private readonly bool[] _alive = new bool[ParticleCount];
    private int _head;
    private bool _particlesReady;
    private readonly Random _rnd = new(12345);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private double _lastTick;
    private bool _showParticles = true;

    private readonly record struct FrameLayout(RectangleF Frame, double Scale, double Wx0, double Wy0, double Wx1, double Wy1, bool Valid)
    {
        public PointF S(double x, double y) => new((float)(Frame.Left + (x - Wx0) * Scale), (float)(Frame.Top + (Wy1 - y) * Scale));
    }

    public FieldView()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        _timer.Tick += (_, _) => OnParticleTick();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Caption { get; set; } = "";
    public FlowFieldGrid? Grid => _grid;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public FieldMode Mode
    {
        get => _mode;
        set { _mode = value; _haveRange = false; RebuildHeat(false); Changed(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowStreamlines
    {
        get => _showStreamlines;
        set { _showStreamlines = value; if (value && _streams == null && _grid != null) _streams = Streamlines.Trace(_grid); Changed(); }
    }

    /// <summary>Анімовані частинки, що рухаються з локальною швидкістю потоку.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowParticles
    {
        get => _showParticles;
        set { _showParticles = value; UpdateTimer(); Invalidate(); }
    }

    /// <summary>
    /// Нове поле. live = true — кадр живого розрахунку: межі шкали кольорів згладжуються в часі (без мерехтіння),
    /// частинки продовжують рух без перезапуску.
    /// </summary>
    public void SetField(FlowFieldGrid? grid, IReadOnlyList<Vec2>? outline, string caption, bool live = false)
    {
        bool sameGeometry = _grid != null && grid != null && grid.Nx == _grid.Nx && grid.Ny == _grid.Ny &&
                            grid.X0 == _grid.X0 && grid.Y0 == _grid.Y0 && grid.Dx == _grid.Dx;
        _grid = grid;
        _outline = outline;
        Caption = caption;
        _streams = grid != null && _showStreamlines ? Streamlines.Trace(grid) : null;
        if (!live) _haveRange = false;
        RebuildHeat(live);
        if (!(live && sameGeometry)) _particlesReady = false;
        UpdateTimer();
        Changed();
    }

    public void ApplyTheme(Palette p) => Changed();

    private void Changed()
    {
        _version++;
        Invalidate();
    }

    private void UpdateTimer() => _timer.Enabled = _showParticles && _grid != null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _heat?.Dispose();
            _static?.Dispose();
        }
        base.Dispose(disposing);
    }

    private string ScaleLabel => _mode switch
    {
        FieldMode.Speed => "|V| / V∞",
        FieldMode.Pressure => "Cp",
        _ => "ω·c / V∞",
    };

    private void RebuildHeat(bool live)
    {
        _heat?.Dispose();
        _heat = null;
        var g = _grid;
        if (g == null) return;
        int n = g.Nx * g.Ny;
        float[] values;
        switch (_mode)
        {
            case FieldMode.Speed:
                values = new float[n];
                for (int i = 0; i < n; i++) values[i] = g.Speed(i);
                break;
            case FieldMode.Pressure: values = g.Cp; break;
            default: values = g.ComputeVorticity(); break;
        }
        // перцентилі за вибіркою (≤ 20 тис. значень) — швидко навіть для живого поля
        int stride = Math.Max(1, n / 20000);
        var sample = new List<float>(n / stride + 1);
        for (int i = 0; i < n; i += stride) if (!g.Solid[i] && float.IsFinite(values[i])) sample.Add(values[i]);
        if (sample.Count == 0) return;
        sample.Sort();
        float P(double q) => sample[(int)Math.Clamp(q * (sample.Count - 1), 0, sample.Count - 1)];
        double lo, hi;
        int[] lut;
        switch (_mode)
        {
            case FieldMode.Speed:
                lo = Math.Min(P(0.005), 0.9); hi = Math.Max(lo + 0.2, P(0.995)); lut = ColorMaps.Turbo; break;
            case FieldMode.Pressure:
                double lim = Math.Max(1.0, Math.Max(Math.Abs(P(0.01)), Math.Abs(P(0.99))));
                lo = -lim; hi = lim; lut = ColorMaps.Diverging; break;
            default:
                double w = Math.Max(1e-3, Math.Max(Math.Abs(P(0.02)), Math.Abs(P(0.98))));
                lo = -w; hi = w; lut = ColorMaps.Diverging; break;
        }
        if (live && _haveRange)
        {
            // живий розрахунок: шкала повільно підлаштовується (стала часу ~ 5 кадрів)
            _vmin += 0.2 * (lo - _vmin);
            _vmax += 0.2 * (hi - _vmax);
        }
        else { _vmin = lo; _vmax = hi; }
        _haveRange = true;

        var pixels = new int[n];
        int solid = Color.FromArgb(70, 70, 76).ToArgb();
        double vmin = _vmin, vmax = _vmax;
        Parallel.For(0, g.Ny, j =>
        {
            int row = g.Ny - 1 - j; // вісь Y вгору
            for (int i = 0; i < g.Nx; i++)
            {
                int id = j * g.Nx + i;
                pixels[row * g.Nx + i] = g.Solid[id] ? solid : ColorMaps.Lookup(lut, values[id], vmin, vmax);
            }
        });
        var bmp = new Bitmap(g.Nx, g.Ny, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, g.Nx, g.Ny), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int row = 0; row < g.Ny; row++)
            Marshal.Copy(pixels, row * g.Nx, data.Scan0 + row * data.Stride, g.Nx);
        bmp.UnlockBits(data);
        _heat = bmp;
    }

    // ---------------------------------------------------------------- частинки

    private void OnParticleTick()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTick, 0, 0.1);
        _lastTick = now;
        if (!Visible || !IsHandleCreated || _grid == null || !_layout.Valid) return;
        Advance(dt);
        Invalidate();
    }

    /// <summary>
    /// Нова частинка. Щільність лишається рівною, бо: частинка, що вилетіла за край, народжується на вході
    /// (притік = витоку), а «померла від віку» — у випадковому місці; час життя без пам'яті (експоненційний),
    /// тож смерть не залежить від положення.
    /// </summary>
    private bool Spawn(int p, FlowFieldGrid g, bool inlet = false)
    {
        var L = _layout;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            double x = inlet ? L.Wx0 + 0.012 * (L.Wx1 - L.Wx0) * _rnd.NextDouble()
                             : L.Wx0 + (L.Wx1 - L.Wx0) * _rnd.NextDouble();
            double y = L.Wy0 + (L.Wy1 - L.Wy0) * _rnd.NextDouble();
            if (!g.TrySample(x, y, out _, out _)) continue;
            _px[p] = (float)x;
            _py[p] = (float)y;
            // з входу частинка «прилітає ззовні» — одразу видима, без появи
            _age[p] = inlet ? 0.6f : 0f;
            _life[p] = _age[p] + (float)(-4.5 * Math.Log(1 - _rnd.NextDouble()));
            for (int k = 0; k < Trail; k++) { _tx[p * Trail + k] = (float)x; _ty[p * Trail + k] = (float)y; }
            _alive[p] = true;
            return true;
        }
        _alive[p] = false;
        return false;
    }

    private void Advance(double dt)
    {
        var g = _grid!;
        var L = _layout;
        if (!_particlesReady)
        {
            for (int p = 0; p < ParticleCount; p++)
            {
                Spawn(p, g);
                _age[p] = (float)(_rnd.NextDouble() * _life[p]); // різний вік — без одночасного згасання
            }
            _particlesReady = true;
        }
        // вільний потік (|V| = 1) перетинає вікно приблизно за 5 с
        double k = (L.Wx1 - L.Wx0) / 5 * dt;
        _head = (_head + 1) % Trail;
        for (int p = 0; p < ParticleCount; p++)
        {
            if (!_alive[p] && !Spawn(p, g)) continue;
            double x = _px[p], y = _py[p];
            _age[p] += (float)dt;
            double u2 = 0, v2 = 0;
            bool ok = g.TrySample(x, y, out double u1, out double v1) &&
                      g.TrySample(x + 0.5 * k * u1, y + 0.5 * k * v1, out u2, out v2);
            if (!ok)
            {
                // за межами поля: вилетіла в правій частині вікна — на вхід, інакше (тіло, бічна межа) — будь-де
                Spawn(p, g, inlet: x > 0.5 * (L.Wx0 + L.Wx1));
                continue;
            }
            if (_age[p] > _life[p]) { Spawn(p, g); continue; }
            x += k * u2;
            y += k * v2;
            _px[p] = (float)x;
            _py[p] = (float)y;
            _tx[p * Trail + _head] = (float)x;
            _ty[p * Trail + _head] = (float)y;
        }
    }

    private void DrawParticles(Graphics gr, FrameLayout L)
    {
        if (!_showParticles || _grid == null || !_particlesReady) return;
        bool light = _mode == FieldMode.Speed && _heat != null || _heat == null && Theme.P.Dark;
        Color baseColor = light ? Color.White : Color.FromArgb(25, 25, 30);
        // три групи прозорості (поява, повна, згасання) — три виклики малювання замість сотень
        using var p0 = new GraphicsPath();
        using var p1 = new GraphicsPath();
        using var p2 = new GraphicsPath();
        var pts = new PointF[Trail];
        for (int p = 0; p < ParticleCount; p++)
        {
            if (!_alive[p]) continue;
            for (int s = 0; s < Trail; s++)
            {
                int idx = p * Trail + (_head + 1 + s) % Trail; // від найстарішої до найновішої
                pts[s] = L.S(_tx[idx], _ty[idx]);
            }
            float fade = Math.Min(Math.Min(1f, _age[p] / 0.5f), Math.Min(1f, (_life[p] - _age[p]) / 0.8f));
            var path = fade < 0.35f ? p0 : fade < 0.75f ? p1 : p2;
            path.StartFigure();
            path.AddLines(pts);
        }
        gr.SetClip(L.Frame);
        gr.SmoothingMode = SmoothingMode.AntiAlias;
        int a = light ? 230 : 200;
        using (var pen = new Pen(Color.FromArgb(a / 4, baseColor), 1.5f)) gr.DrawPath(pen, p0);
        using (var pen = new Pen(Color.FromArgb(a * 3 / 5, baseColor), 1.5f)) gr.DrawPath(pen, p1);
        using (var pen = new Pen(Color.FromArgb(a, baseColor), 1.6f)) gr.DrawPath(pen, p2);
        gr.ResetClip();
    }

    // ---------------------------------------------------------------- малювання

    protected override void OnPaint(PaintEventArgs e)
    {
        var size = ClientSize;
        if (size.Width < 2 || size.Height < 2) return;
        if (_static == null || _staticSize != size || _staticVersion != _version)
        {
            _static?.Dispose();
            _static = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_static)) _layout = RenderStatic(g, new Rectangle(Point.Empty, size));
            _staticSize = size;
            _staticVersion = _version;
        }
        e.Graphics.DrawImageUnscaled(_static, 0, 0);
        DrawParticles(e.Graphics, _layout);
    }

    public Bitmap RenderToBitmap(int width, int height)
    {
        var bmp = new Bitmap(width, height);
        using var g = Graphics.FromImage(bmp);
        var L = RenderStatic(g, new Rectangle(0, 0, width, height));
        // частинки — у світових координатах, тож переносяться на будь-який розмір кадру
        if (L.Valid) DrawParticles(g, L);
        return bmp;
    }

    private FrameLayout RenderStatic(Graphics gr, Rectangle r)
    {
        var pal = Theme.P;
        gr.Clear(pal.ChartBack);
        using var textBrush = new SolidBrush(pal.Text);
        gr.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font("Segoe UI", 9f);
        float lh = font.GetHeight(gr);

        // світові межі
        double wx0, wy0, wx1, wy1;
        if (_grid != null)
        {
            wx0 = _grid.X0 - _grid.Dx / 2; wx1 = _grid.X1 + _grid.Dx / 2;
            wy0 = _grid.Y0 - _grid.Dy / 2; wy1 = _grid.Y1 + _grid.Dy / 2;
        }
        else if (_outline is { Count: > 2 })
        {
            var b = Body2D.ComputeBounds(_outline);
            double size = Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY);
            wx0 = b.MinX - 0.4 * size; wx1 = b.MaxX + 0.6 * size;
            wy0 = (b.MinY + b.MaxY) / 2 - 0.6 * size; wy1 = (b.MinY + b.MaxY) / 2 + 0.6 * size;
        }
        else
        {
            const string msg = "Задайте геометрію та виконайте розрахунок.";
            var sz = gr.MeasureString(msg, font);
            using var muted = new SolidBrush(pal.Muted);
            gr.DrawString(Lang.T(msg), font, muted, r.Left + (r.Width - sz.Width) / 2, r.Top + (r.Height - sz.Height) / 2);
            return default;
        }

        var area = new RectangleF(r.Left + 50, r.Top + lh + 12, r.Width - 50 - 90, r.Height - lh * 2 - 40);
        if (area.Width < 20 || area.Height < 20) return default;
        double scale = Math.Min(area.Width / (wx1 - wx0), area.Height / (wy1 - wy0));
        float ox = (float)(area.Left + (area.Width - (wx1 - wx0) * scale) / 2);
        float oy = (float)(area.Top + (area.Height - (wy1 - wy0) * scale) / 2);
        var frame = new RectangleF(ox, oy, (float)((wx1 - wx0) * scale), (float)((wy1 - wy0) * scale));
        var L = new FrameLayout(frame, scale, wx0, wy0, wx1, wy1, true);
        PointF S(Vec2 p) => L.S(p.X, p.Y);

        if (_heat != null)
        {
            gr.InterpolationMode = InterpolationMode.Bilinear;
            gr.PixelOffsetMode = PixelOffsetMode.Half;
            gr.DrawImage(_heat, frame);
            gr.PixelOffsetMode = PixelOffsetMode.Default;
        }
        else
        {
            using var gridPen = new Pen(pal.ChartGrid);
            for (double x = Math.Ceiling(wx0 * 4) / 4; x <= wx1; x += 0.25)
                gr.DrawLine(gridPen, S(new Vec2(x, wy0)), S(new Vec2(x, wy1)));
            for (double y = Math.Ceiling(wy0 * 4) / 4; y <= wy1; y += 0.25)
                gr.DrawLine(gridPen, S(new Vec2(wx0, y)), S(new Vec2(wx1, y)));
        }

        if (_showStreamlines && _streams != null)
        {
            var c = _mode == FieldMode.Speed ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(110, 20, 20, 20);
            using var pen = new Pen(c, 1.1f);
            foreach (var line in _streams)
                if (line.Count > 1) gr.DrawLines(pen, line.Select(S).ToArray());
        }

        if (_outline is { Count: > 2 })
        {
            var poly = _outline.Select(S).ToArray();
            using var fill = new SolidBrush(_heat != null ? Color.FromArgb(70, 70, 76) : pal.Dark ? Color.FromArgb(74, 81, 94) : Color.FromArgb(180, 190, 200));
            gr.FillPolygon(fill, poly);
            using var outlinePen = new Pen(_heat == null && pal.Dark ? Color.FromArgb(170, 178, 190) : Color.Black);
            gr.DrawPolygon(outlinePen, poly);
        }

        using var axisPen = new Pen(pal.ChartAxis);
        gr.DrawRectangle(axisPen, frame.X, frame.Y, frame.Width, frame.Height);
        DrawTicks(gr, font, frame, wx0, wx1, wy0, wy1, pal);

        // стрілка потоку
        using (var arrow = new Pen(pal.Text, 2f) { CustomEndCap = new AdjustableArrowCap(4, 5) })
        {
            gr.DrawLine(arrow, frame.Left + 10, frame.Top + 14, frame.Left + 50, frame.Top + 14);
            gr.DrawString("V∞", font, textBrush, frame.Left + 54, frame.Top + 14 - lh / 2);
        }

        gr.DrawString(Lang.T(Caption), font, textBrush, r.Left + 50, r.Top + 4);
        if (_heat != null) DrawColorBar(gr, font, new RectangleF(frame.Right + 18, frame.Top, 16, frame.Height), pal);
        // частинки рухаються лише там, де відоме поле швидкості
        return _grid != null ? L : default;
    }

    private static void DrawTicks(Graphics g, Font font, RectangleF f, double x0, double x1, double y0, double y1, Palette pal)
    {
        double step = Nice((x1 - x0) / 8);
        using var tick = new Pen(pal.ChartAxis);
        using var tb = new SolidBrush(pal.ChartText);
        string L(double v) => (Math.Abs(v) < step * 1e-6 ? 0 : v).ToString("0.##");
        for (double v = Math.Ceiling(x0 / step) * step; v <= x1; v += step)
        {
            float x = (float)(f.Left + (v - x0) / (x1 - x0) * f.Width);
            g.DrawLine(tick, x, f.Bottom, x, f.Bottom + 4);
            var s = L(v);
            var sz = g.MeasureString(s, font);
            g.DrawString(s, font, tb, x - sz.Width / 2, f.Bottom + 5);
        }
        for (double v = Math.Ceiling(y0 / step) * step; v <= y1; v += step)
        {
            float y = (float)(f.Bottom - (v - y0) / (y1 - y0) * f.Height);
            g.DrawLine(tick, f.Left - 4, y, f.Left, y);
            var s = L(v);
            var sz = g.MeasureString(s, font);
            g.DrawString(s, font, tb, f.Left - sz.Width - 5, y - sz.Height / 2);
        }
        g.DrawString("x / c", font, tb, f.Right - 30, f.Bottom + 5 + font.GetHeight(g));
    }

    private void DrawColorBar(Graphics g, Font font, RectangleF bar, Palette pal)
    {
        var lut = _mode == FieldMode.Speed ? ColorMaps.Turbo : ColorMaps.Diverging;
        int h = Math.Max(2, (int)bar.Height);
        for (int k = 0; k < h; k++)
        {
            double t = 1 - (double)k / (h - 1);
            using var b = new SolidBrush(Color.FromArgb(lut[(int)(t * (lut.Length - 1))]));
            g.FillRectangle(b, bar.Left, bar.Top + k, bar.Width, 1.5f);
        }
        using (var bp = new Pen(pal.ChartAxis)) g.DrawRectangle(bp, bar.X, bar.Y, bar.Width, bar.Height);
        using var tb = new SolidBrush(pal.Text);
        for (int k = 0; k <= 4; k++)
        {
            double v = _vmax - (_vmax - _vmin) * k / 4;
            float y = bar.Top + bar.Height * k / 4;
            g.DrawString(v.ToString("0.##"), font, tb, bar.Right + 3, y - font.GetHeight(g) / 2);
        }
        g.DrawString(Lang.T(ScaleLabel), font, tb, bar.Left - 8, bar.Top - font.GetHeight(g) - 4);
    }

    private static double Nice(double raw)
    {
        double p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-9))));
        double f = raw / p;
        return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
    }
}
