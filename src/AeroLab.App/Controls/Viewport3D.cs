using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AeroLab.App.Ui;
using AeroLab.Core.Geometry;

namespace AeroLab.App.Controls;

public struct Tri3
{
    public Vec3 A, B, C;
    public int Color;
    public bool Lit;
}

public sealed class Line3
{
    public Line3(Vec3[] points, int[] colors, float[]? time = null) { Points = points; Colors = colors; Time = time; }
    public Vec3[] Points { get; }
    public int[] Colors { get; }
    /// <summary>Час руху частинки від початку лінії до кожної точки (клітинки / V∞) — для анімації імпульсів; null — без анімації.</summary>
    public float[]? Time { get; }
    /// <summary>Яскравість світіння: 0 — звичайна тонка лінія; більше 0 — світловий струмінь з ореолом (як дим у трубі).</summary>
    public float Glow { get; init; }
}

/// <summary>Зал аеротруби навколо сцени: підлога, стіни й стеля з панелей (малюються лише дальні від камери грані).</summary>
public sealed record Room3D(Vec3 Min, Vec3 Max, bool MovingGround);

/// <summary>Сцена для програмного рендера: трикутники (з освітленням або без) і полілінії.</summary>
public sealed class Scene3D
{
    public List<Tri3> Triangles { get; } = new();
    public List<Line3> Lines { get; } = new();
    public Vec3 Min { get; set; }
    public Vec3 Max { get; set; }
    /// <summary>Область, на яку наводиться камера за замовчуванням (тіло з околом); null — уся сцена.</summary>
    public (Vec3 Min, Vec3 Max)? Focus { get; set; }
    public Room3D? Room { get; set; }
    public int[]? ColorBarLut { get; set; }
    public double ColorMin { get; set; }
    public double ColorMax { get; set; }
    public string ColorBarLabel { get; set; } = "";
}

/// <summary>
/// 3D-в'юпорт без сторонніх бібліотек: перспективна камера-орбіта, растеризація трикутників
/// з z-буфером (паралельно смугами екрана), лінії з тестом глибини, накладки GDI+.
/// Світлові струмені: згладжені серцевини ліній + ореол (розмиття на ½ і ¼ роздільності) з м'яким насиченням,
/// як світло диму в аеротрубі. Статичний шар (зал, тіло, струмені) растеризується один раз для поточної камери,
/// а кожен кадр додає лише рухомий шар (лопаті ротора) і світлові імпульси-комети, що біжать уздовж ліній.
/// ЛКМ — обертання, ПКМ — зсув, колесо — масштаб, подвійний клік — скинути вигляд.
/// </summary>
public sealed class Viewport3D : Control, IThemed
{
    private const double Fov = 40 * Math.PI / 180;
    private Scene3D? _scene, _overlay;
    private double _yaw = -0.62, _pitch = 0.38, _dist = 10;
    private Vec3 _target;
    private Point _last;
    private MouseButtons _drag = MouseButtons.None;

    // кеш статичного шару для поточних камери, розміру, сцени й теми
    private readonly record struct CacheKey(int W, int H, double Yaw, double Pitch, double Dist, Vec3 Target, Scene3D? Scene, int Theme);
    private CacheKey? _cacheKey;
    private int[]? _cacheColor, _cacheGlow;
    private float[]? _cacheDepth;

    // робочі буфери світіння (перевикористовуються між кадрами того самого розміру)
    private float[]? _gCore, _gHalf, _gQuarter, _gTmp;

    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 33 };
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private double _lastFrameMs;

    /// <summary>Таблиця м'якого насичення світла: a = 1 − e^(−g), g ∈ [0, 8].</summary>
    private static readonly float[] Soft = Enumerable.Range(0, 1025).Select(i => (float)(1 - Math.Exp(-i / 128.0))).ToArray();

    public Viewport3D()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(24, 28, 36);
        _anim.Tick += (_, _) => OnAnimationTick();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Caption { get; set; } = "";

    /// <summary>Типовий вигляд камери (рискання й тангаж, рад) — для «скинути вигляд».</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public (double Yaw, double Pitch) DefaultView { get; set; } = (-0.62, 0.38);

    /// <summary>Кадр анімації: перед перемальовуванням (тут оновлюють рухомий шар).</summary>
    public event EventHandler? AnimationFrame;

    /// <summary>Безперервна анімація (рухомий шар і імпульси на лініях течії).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Animate
    {
        get => _anim.Enabled;
        set { if (_anim.Enabled != value) { _anim.Enabled = value; Invalidate(); } }
    }

    /// <summary>Імпульси, що біжать уздовж ліній з часом руху (<see cref="Line3.Time"/>).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FlowPulses { get; set; }

    /// <summary>Тривалість рендера останнього кадру, мс.</summary>
    public double LastFrameMs => _lastFrameMs;

    public void ApplyTheme(Palette p)
    {
        _cacheKey = null;
        Invalidate();
    }

    private void OnAnimationTick()
    {
        if (!Visible || !IsHandleCreated) return;
        AnimationFrame?.Invoke(this, EventArgs.Empty);
        Invalidate();
        // рендер забирає не більше ~40 % часу (решта — розрахунку на процесорі), але не частіше 30 кадрів/с
        _anim.Interval = (int)Math.Clamp(_lastFrameMs / 0.4, 33, 250);
    }

    public void SetScene(Scene3D? scene, bool resetCamera)
    {
        _scene = scene;
        if (resetCamera && scene != null) ResetCamera();
        Invalidate();
    }

    /// <summary>Рухомий шар, що малюється поверх сцени (не скидає кеш статичної частини).</summary>
    public void SetOverlay(Scene3D? overlay)
    {
        _overlay = overlay;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _anim.Dispose();
        base.Dispose(disposing);
    }

    public void ResetCamera()
    {
        if (_scene == null) return;
        var (min, max) = _scene.Focus ?? (_scene.Min, _scene.Max);
        _target = (min + max) * 0.5;
        double radius = (max - min).Length * 0.5;
        _dist = radius / Math.Sin(Fov / 2) * (_scene.Focus != null ? 1.0 : 0.85);
        (_yaw, _pitch) = DefaultView;
        Invalidate();
    }

    /// <summary>Повертає камеру навколо вертикальної осі (для анімації).</summary>
    public void Orbit(double dYaw)
    {
        _yaw += dYaw;
        Invalidate();
    }

    // ---------------------------------------------------------------- миша

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _drag = e.Button;
        _last = e.Location;
        _downAt = e.Location;
        Focus();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _drag = MouseButtons.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == MouseButtons.None) return;
        int dx = e.X - _last.X, dy = e.Y - _last.Y;
        _last = e.Location;
        if (_drag == MouseButtons.Left)
        {
            _yaw += dx * 0.008;
            _pitch = Math.Clamp(_pitch + dy * 0.008, -1.5, 1.5);
        }
        else
        {
            var (_, r, u) = Basis();
            double k = _dist * 0.0016;
            _target = _target - r * (dx * k) + u * (dy * k);
        }
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _dist *= e.Delta > 0 ? 0.9 : 1.1;
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        ResetCamera();
    }

    // ---------------------------------------------------------------- рендер

    private (Vec3 eye, Vec3 right, Vec3 up) Basis()
    {
        var eye = _target + new Vec3(Math.Cos(_pitch) * Math.Sin(_yaw), Math.Sin(_pitch), Math.Cos(_pitch) * Math.Cos(_yaw)) * _dist;
        var fwd = (_target - eye).Normalized();
        var right = Vec3.Cross(fwd, new Vec3(0, 1, 0)).Normalized();
        var up = Vec3.Cross(right, fwd);
        return (eye, right, up);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width < 2 || ClientSize.Height < 2) return;
        using var frame = RenderFrame(ClientSize.Width, ClientSize.Height);
        e.Graphics.DrawImageUnscaled(frame, 0, 0);
        DrawOverlay(e.Graphics, ClientRectangle, help: true);
    }

    public Bitmap RenderToBitmap(int width, int height)
    {
        var bmp = RenderFrame(width, height);
        using var g = Graphics.FromImage(bmp);
        DrawOverlay(g, new Rectangle(0, 0, width, height), help: false);
        return bmp;
    }

    /// <summary>Перспективна проєкція для кадру.</summary>
    private readonly struct Camera
    {
        private readonly Vec3 _right, _up, _fwd;
        private readonly double _focal, _near;
        private readonly int _w, _h;
        public readonly Vec3 Eye, Light;

        public Camera(Viewport3D v, int w, int h)
        {
            var (eye, right, up) = v.Basis();
            Eye = eye; _right = right; _up = up; _fwd = Vec3.Cross(up, right);
            _focal = 0.5 * h / Math.Tan(Fov / 2);
            _near = 0.02 * v._dist;
            _w = w; _h = h;
            Light = (-_fwd * 0.8 + up * 0.5 + right * 0.3).Normalized();
        }

        public bool Project(Vec3 v, out float sx, out float sy, out float iz)
        {
            var d = v - Eye;
            double zc = Vec3.Dot(d, _fwd);
            sx = sy = iz = 0;
            if (zc < _near) return false;
            sx = (float)(0.5 * _w + Vec3.Dot(d, _right) / zc * _focal);
            sy = (float)(0.5 * _h - Vec3.Dot(d, _up) / zc * _focal);
            iz = (float)(1.0 / zc);
            return true;
        }
    }

    private Bitmap RenderFrame(int w, int h)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var scene = _scene;
        var cam = new Camera(this, w, h);

        // статичний шар — з кешу, якщо камера, розмір, сцена й тема ті самі
        var key = new CacheKey(w, h, _yaw, _pitch, _dist, _target, scene, Theme.Version);
        if (_cacheColor == null || _cacheDepth == null || _cacheKey != key)
        {
            var p = Theme.P;
            var cc = new int[w * h];
            var cd = new float[w * h];
            for (int y = 0; y < h; y++)
                Array.Fill(cc, Theme.Mix(p.ViewTop, p.ViewBottom, (double)y / h).ToArgb(), y * w, w);
            if (scene?.Room is { } room) RenderRoom(room, cc, cd, w, h, cam, p);
            if (scene != null) RasterTriangles(scene.Triangles, cc, cd, w, h, cam);
            int[]? glow = null;
            if (scene != null && scene.Lines.Exists(l => l.Glow > 0))
            {
                glow = BuildGlow(scene.Lines, cd, w, h, cam);
                AddGlow(cc, glow, w, h, 1f);
            }
            _cacheColor = cc;
            _cacheDepth = cd;
            _cacheGlow = glow;
            _cacheKey = key;
        }
        var color = (int[])_cacheColor.Clone();
        var depth = (float[])_cacheDepth.Clone();

        if (scene != null)
        {
            var overlay = _overlay;
            if (overlay != null)
            {
                RasterTriangles(overlay.Triangles, color, depth, w, h, cam);
                // світло струменів лишається видимим і на лопатях (частково: лопать то перед, то за лінією)
                if (_cacheGlow != null) ReGlow(color, depth, _cacheDepth, _cacheGlow, w, h);
            }
            DrawLines(scene.Lines, color, depth, w, h, cam);
            if (overlay != null) DrawLines(overlay.Lines, color, depth, w, h, cam);
            if (FlowPulses) DrawPulses(scene, color, depth, w, h, cam);
        }

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++) Marshal.Copy(color, y * w, data.Scan0 + y * data.Stride, w);
        bmp.UnlockBits(data);
        _lastFrameMs = sw.Elapsed.TotalMilliseconds;
        return bmp;
    }

    // ---------------------------------------------------------------- зал аеротруби

    /// <summary>
    /// Підлога, стіни й стеля з панелей зі швами; видно лише грані, звернені всередину до камери (дальні),
    /// тож ближні стіни «прозорі» й зазирнути в трубу можна з будь-якого боку. Панелі світліші в центрі залу (прожектори).
    /// </summary>
    private static void RenderRoom(Room3D room, int[] color, float[] depth, int w, int h, Camera cam, Palette p)
    {
        Vec3 a = room.Min, b = room.Max;
        var size = b - a;
        double cell = Math.Max(2, Math.Round(Math.Max(size.Y, size.Z) / 5));
        var faces = new (Vec3 O, Vec3 U, Vec3 V, Vec3 N, bool Floor, double Tone)[]
        {
            (a, new Vec3(size.X, 0, 0), new Vec3(0, 0, size.Z), new Vec3(0, 1, 0), true, 1.0),                                  // підлога
            (new Vec3(a.X, b.Y, a.Z), new Vec3(size.X, 0, 0), new Vec3(0, 0, size.Z), new Vec3(0, -1, 0), false, 0.82),        // стеля
            (a, new Vec3(size.X, 0, 0), new Vec3(0, size.Y, 0), new Vec3(0, 0, 1), false, 1.0),                                  // задня стіна
            (new Vec3(a.X, a.Y, b.Z), new Vec3(size.X, 0, 0), new Vec3(0, size.Y, 0), new Vec3(0, 0, -1), false, 1.0),         // передня стіна
            (a, new Vec3(0, 0, size.Z), new Vec3(0, size.Y, 0), new Vec3(1, 0, 0), false, 0.92),                                 // вхід
            (new Vec3(b.X, a.Y, a.Z), new Vec3(0, 0, size.Z), new Vec3(0, size.Y, 0), new Vec3(-1, 0, 0), false, 0.92),        // вихід
        };
        var tris = new List<Tri3>();
        var seams = new List<(Vec3, Vec3, int)>();
        foreach (var f in faces)
        {
            if (Vec3.Dot(f.N, cam.Eye - (f.O + f.U * 0.5 + f.V * 0.5)) <= 0) continue;
            int nu = Math.Max(1, (int)Math.Round(f.U.Length / cell)), nv = Math.Max(1, (int)Math.Round(f.V.Length / cell));
            var baseColor = f.Floor ? p.Floor : p.Wall;
            for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++)
            {
                // яскравість панелі: прожектори над центром залу, стіни світліші вгорі; ледь помітна різниця сусідніх панелей
                double cu = (i + 0.5) / nu - 0.5, cv = (j + 0.5) / nv - 0.5;
                double spot = f.Floor ? 1 - 1.1 * (cu * cu + cv * cv) : 1 - 0.7 * cu * cu;
                double up = f.Floor ? 1 : 0.9 + 0.2 * (j + 0.5) / nv;
                double jitter = ((i * 7 + j * 13) % 5 - 2) * 0.008;
                double k = f.Tone * up * (0.86 + 0.18 * spot) + jitter;
                int c = Scale(baseColor, k);
                var o = f.O + f.U * ((double)i / nu) + f.V * ((double)j / nv);
                var du = f.U * (1.0 / nu);
                var dv = f.V * (1.0 / nv);
                tris.Add(new Tri3 { A = o, B = o + du, C = o + du + dv, Color = c });
                tris.Add(new Tri3 { A = o, B = o + du + dv, C = o + dv, Color = c });
            }
            int seam = (f.Floor ? p.FloorSeam : p.WallSeam).ToArgb();
            for (int i = 0; i <= nu; i++) seams.Add((f.O + f.U * ((double)i / nu), f.O + f.U * ((double)i / nu) + f.V, seam));
            for (int j = 0; j <= nv; j++) seams.Add((f.O + f.V * ((double)j / nv), f.O + f.V * ((double)j / nv) + f.U, seam));
            if (f.Floor && room.MovingGround)
            {
                // рухома стрічка підлоги (як у трубах для авто): дві світлі смуги вздовж потоку
                int belt = Theme.Mix(p.Floor, p.Wall, 0.6).ToArgb();
                foreach (double z in new[] { 0.3, 0.7 })
                    seams.Add((a + new Vec3(0, 0.02, size.Z * z), a + new Vec3(size.X, 0.02, size.Z * z), belt));
            }
        }
        AddFloorApron(room, cam, p, cell, tris, seams);
        RasterTriangles(tris, color, depth, w, h, cam);
        foreach (var (s0, s1, c) in seams)
        {
            // шов ділимо на частини: так лінії, що частково за камерою, не зникають повністю
            const int parts = 8;
            for (int k = 0; k < parts; k++)
            {
                var q0 = s0 + (s1 - s0) * ((double)k / parts);
                var q1 = s0 + (s1 - s0) * ((double)(k + 1) / parts);
                if (cam.Project(q0, out float ax, out float ay, out float az) && cam.Project(q1, out float bx, out float by, out float bz))
                    DrawLine(color, depth, w, h, ax, ay, az, bx, by, bz, c);
            }
        }
    }

    /// <summary>
    /// Підлога залу продовжується від ближньої (прозорої) стіни в бік камери — інакше під трубою видно порожнечу.
    /// Ті самі панелі й шви, що й на підлозі труби, трохи темніші.
    /// </summary>
    private static void AddFloorApron(Room3D room, Camera cam, Palette p, double cell, List<Tri3> tris, List<(Vec3, Vec3, int)> seams)
    {
        Vec3 a = room.Min, b = room.Max;
        var size = b - a;
        var eye = cam.Eye;
        if (eye.Y <= a.Y) return;
        double z0, z1;
        if (eye.Z > b.Z) { z0 = b.Z; z1 = b.Z + Math.Min(0.85 * (eye.Z - b.Z), 3 * size.Z); }
        else if (eye.Z < a.Z) { z1 = a.Z; z0 = a.Z - Math.Min(0.85 * (a.Z - eye.Z), 3 * size.Z); }
        else return;
        int nu = Math.Max(1, (int)Math.Round(size.X / cell)), nv = Math.Max(1, (int)Math.Ceiling((z1 - z0) / cell));
        double du = size.X / nu, dz = (z1 - z0) / nv;
        for (int i = 0; i < nu; i++)
        for (int j = 0; j < nv; j++)
        {
            double cu = (i + 0.5) / nu - 0.5;
            double jitter = ((i * 7 + j * 13) % 5 - 2) * 0.008;
            int c = Scale(p.Floor, 0.93 * (0.86 + 0.18 * (1 - 1.1 * cu * cu)) + jitter);
            var o = new Vec3(a.X + du * i, a.Y, z0 + dz * j);
            tris.Add(new Tri3 { A = o, B = o + new Vec3(du, 0, 0), C = o + new Vec3(du, 0, dz), Color = c });
            tris.Add(new Tri3 { A = o, B = o + new Vec3(du, 0, dz), C = o + new Vec3(0, 0, dz), Color = c });
        }
        int seam = p.FloorSeam.ToArgb();
        for (int i = 0; i <= nu; i++) seams.Add((new Vec3(a.X + du * i, a.Y, z0), new Vec3(a.X + du * i, a.Y, z1), seam));
        for (int j = 0; j <= nv; j++) seams.Add((new Vec3(a.X, a.Y, z0 + dz * j), new Vec3(b.X, a.Y, z0 + dz * j), seam));
    }

    private static int Scale(Color c, double k) =>
        Color.FromArgb(Math.Clamp((int)(c.R * k), 0, 255), Math.Clamp((int)(c.G * k), 0, 255), Math.Clamp((int)(c.B * k), 0, 255)).ToArgb();

    // ---------------------------------------------------------------- трикутники й лінії

    private static void RasterTriangles(List<Tri3> tris, int[] color, float[] depth, int w, int h, Camera cam)
    {
        int nt = tris.Count;
        if (nt == 0) return;
        var px = new float[nt * 3];
        var py = new float[nt * 3];
        var pz = new float[nt * 3];
        var tc = new int[nt];
        var ok = new bool[nt];
        Parallel.For(0, nt, t =>
        {
            var tr = tris[t];
            if (!cam.Project(tr.A, out px[3 * t], out py[3 * t], out pz[3 * t]) ||
                !cam.Project(tr.B, out px[3 * t + 1], out py[3 * t + 1], out pz[3 * t + 1]) ||
                !cam.Project(tr.C, out px[3 * t + 2], out py[3 * t + 2], out pz[3 * t + 2])) return;
            ok[t] = true;
            double shade = 1;
            if (tr.Lit)
            {
                var n = Vec3.Cross(tr.B - tr.A, tr.C - tr.A).Normalized();
                shade = 0.32 + 0.68 * Math.Abs(Vec3.Dot(n, cam.Light));
            }
            tc[t] = Shade(tr.Color, shade);
        });

        // растеризація смугами
        int bands = Math.Max(1, Environment.ProcessorCount * 2);
        int bandH = (h + bands - 1) / bands;
        Parallel.For(0, bands, b =>
        {
            int y0 = b * bandH, y1 = Math.Min(h, y0 + bandH);
            for (int t = 0; t < nt; t++)
                if (ok[t]) RasterTriangle(color, depth, w, y0, y1, px, py, pz, 3 * t, tc[t]);
        });
    }

    /// <summary>Тонкі лінії (тест глибини без запису); світлові струмені малює <see cref="BuildGlow"/>.</summary>
    private static void DrawLines(List<Line3> lines, int[] color, float[] depth, int w, int h, Camera cam)
    {
        foreach (var line in lines)
        {
            if (line.Glow > 0) continue;
            var p = line.Points;
            for (int s = 0; s + 1 < p.Length; s++)
            {
                if (!cam.Project(p[s], out float ax, out float ay, out float az) ||
                    !cam.Project(p[s + 1], out float bx, out float by, out float bz)) continue;
                int c = line.Colors.Length == 1 ? line.Colors[0] : line.Colors[Math.Min(s, line.Colors.Length - 1)];
                DrawLine(color, depth, w, h, ax, ay, az, bx, by, bz, c);
            }
        }
    }

    // ---------------------------------------------------------------- світлові струмені

    /// <summary>Масштаб ефектів світіння з висотою кадру (однаковий вигляд у вікні й при експорті).</summary>
    private static float GlowScale(int h) => Math.Clamp(h / 720f, 0.55f, 3f);

    /// <summary>
    /// Шар світіння: згладжені серцевини ліній (з тестом глибини) + вузький ореол (½ роздільності) + широкий (¼).
    /// Повертає упаковану «непрозорість світла» по каналах (R, G, B у байтах 16/8/0).
    /// </summary>
    private int[] BuildGlow(List<Line3> lines, float[] depth, int w, int h, Camera cam)
    {
        int n = w * h;
        var core = _gCore?.Length == 3 * n ? _gCore : _gCore = new float[3 * n];
        Array.Clear(core);
        float sc = GlowScale(h);
        foreach (var line in lines)
        {
            if (line.Glow <= 0) continue;
            var p = line.Points;
            for (int s = 0; s + 1 < p.Length; s++)
            {
                if (!cam.Project(p[s], out float ax, out float ay, out float az) ||
                    !cam.Project(p[s + 1], out float bx, out float by, out float bz)) continue;
                int c = line.Colors.Length == 1 ? line.Colors[0] : line.Colors[Math.Min(s, line.Colors.Length - 1)];
                float k = line.Glow / 255f;
                SoftLine(core, depth, w, h, ax, ay, az, bx, by, bz, ((c >> 16) & 255) * k, ((c >> 8) & 255) * k, (c & 255) * k, sc);
            }
        }

        int w2 = (w + 1) / 2, h2 = (h + 1) / 2, w4 = (w2 + 1) / 2, h4 = (h2 + 1) / 2;
        var half = _gHalf?.Length == 3 * w2 * h2 ? _gHalf : _gHalf = new float[3 * w2 * h2];
        var quarter = _gQuarter?.Length == 3 * w4 * h4 ? _gQuarter : _gQuarter = new float[3 * w4 * h4];
        var tmp = _gTmp?.Length >= 3 * w2 * h2 ? _gTmp : _gTmp = new float[3 * w2 * h2];
        Downsample(core, w, h, half, w2, h2);
        Downsample(half, w2, h2, quarter, w4, h4);
        int r2 = Math.Max(1, (int)Math.Round(1.6f * sc)), r4 = Math.Max(1, (int)Math.Round(3.2f * sc));
        for (int pass = 0; pass < 3; pass++) BoxBlur(half, tmp, w2, h2, r2);
        for (int pass = 0; pass < 3; pass++) BoxBlur(quarter, tmp, w4, h4, r4);

        // ваги: яскрава серцевина, помітний вузький ореол і м'яке широке сяйво
        // (широке сяйво сусідніх струменів підсумовується — тому воно слабке, щоб струмені не зливалися в смугу)
        float kc = 2.0f, kn = 1.5f * sc, kw = 1.9f * sc;
        var glow = new int[n];
        Parallel.For(0, h, y =>
        {
            float fy2 = Math.Clamp((y + 0.5f) / 2 - 0.5f, 0, h2 - 1), fy4 = Math.Clamp((y + 0.5f) / 4 - 0.5f, 0, h4 - 1);
            for (int x = 0; x < w; x++)
            {
                float fx2 = Math.Clamp((x + 0.5f) / 2 - 0.5f, 0, w2 - 1), fx4 = Math.Clamp((x + 0.5f) / 4 - 0.5f, 0, w4 - 1);
                int id = y * w + x;
                int packed = 0;
                for (int ch = 0; ch < 3; ch++)
                {
                    float g = kc * core[3 * id + ch] + kn * Bilinear(half, w2, h2, fx2, fy2, ch) + kw * Bilinear(quarter, w4, h4, fx4, fy4, ch);
                    if (g <= 1e-4f) continue;
                    int a = (int)(Soft[Math.Min(1024, (int)(g * 128))] * 255);
                    packed |= a << (16 - 8 * ch);
                }
                glow[id] = packed;
            }
        });
        return glow;
    }

    /// <summary>Згладжена лінія в RGB-накопичувач: кроки по ½ пікселя з білінійним розподілом і тестом глибини.</summary>
    private static void SoftLine(float[] acc, float[] depth, int w, int h, float ax, float ay, float az,
                                 float bx, float by, float bz, float r, float g, float b, float sc)
    {
        float dx = bx - ax, dy = by - ay;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len > 6000) return;
        int steps = Math.Max(1, (int)MathF.Ceiling(len * 2));
        float wgt = len / steps;
        // товщина серцевини росте з розміром кадру: дві паралельні проходи, зсунуті впоперек
        float nx = 0, ny = 0;
        int passes = sc > 1.25f ? 2 : 1;
        if (passes == 2 && len > 1e-3f) { nx = -dy / len * 0.5f * sc; ny = dx / len * 0.5f * sc; wgt *= 0.75f; }
        for (int pass = 0; pass < passes; pass++)
        {
            float ox = passes == 2 ? (pass == 0 ? nx : -nx) : 0, oy = passes == 2 ? (pass == 0 ? ny : -ny) : 0;
            // середини кроків: стики сусідніх відрізків не отримують подвійної ваги (інакше — світлі «щаблі»)
            for (int s = 0; s < steps; s++)
            {
                float t = (s + 0.5f) / steps;
                float x = ax + dx * t + ox - 0.5f, y = ay + dy * t + oy - 0.5f;
                int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
                if (x0 < 0 || y0 < 0 || x0 >= w - 1 || y0 >= h - 1) continue;
                float iz = (az + (bz - az) * t) * 1.004f;
                int cid = (int)(y + 0.5f) * w + (int)(x + 0.5f);
                if (iz < depth[cid]) continue;
                float fx = x - x0, fy = y - y0;
                Splat(acc, y0 * w + x0, (1 - fx) * (1 - fy) * wgt, r, g, b);
                Splat(acc, y0 * w + x0 + 1, fx * (1 - fy) * wgt, r, g, b);
                Splat(acc, (y0 + 1) * w + x0, (1 - fx) * fy * wgt, r, g, b);
                Splat(acc, (y0 + 1) * w + x0 + 1, fx * fy * wgt, r, g, b);
            }
        }
    }

    private static void Splat(float[] acc, int id, float k, float r, float g, float b)
    {
        acc[3 * id] += k * r;
        acc[3 * id + 1] += k * g;
        acc[3 * id + 2] += k * b;
    }

    private static void Downsample(float[] src, int w, int h, float[] dst, int w2, int h2)
    {
        Parallel.For(0, h2, y =>
        {
            int ya = Math.Min(2 * y, h - 1), yb = Math.Min(2 * y + 1, h - 1);
            for (int x = 0; x < w2; x++)
            {
                int xa = Math.Min(2 * x, w - 1), xb = Math.Min(2 * x + 1, w - 1);
                for (int ch = 0; ch < 3; ch++)
                    dst[3 * (y * w2 + x) + ch] = 0.25f * (src[3 * (ya * w + xa) + ch] + src[3 * (ya * w + xb) + ch] +
                                                          src[3 * (yb * w + xa) + ch] + src[3 * (yb * w + xb) + ch]);
            }
        });
    }

    /// <summary>Рамкове розмиття радіуса r (рядки, потім стовпці); три проходи ≈ гаусове.</summary>
    private static void BoxBlur(float[] buf, float[] tmp, int w, int h, int r)
    {
        float inv = 1f / (2 * r + 1);
        Parallel.For(0, h, y =>
        {
            int row = y * w;
            for (int ch = 0; ch < 3; ch++)
            {
                float sum = 0;
                for (int k = -r; k <= r; k++) sum += buf[3 * (row + Math.Clamp(k, 0, w - 1)) + ch];
                for (int x = 0; x < w; x++)
                {
                    tmp[3 * (row + x) + ch] = sum * inv;
                    sum += buf[3 * (row + Math.Min(x + r + 1, w - 1)) + ch] - buf[3 * (row + Math.Max(x - r, 0)) + ch];
                }
            }
        });
        Parallel.For(0, w, x =>
        {
            for (int ch = 0; ch < 3; ch++)
            {
                float sum = 0;
                for (int k = -r; k <= r; k++) sum += tmp[3 * (Math.Clamp(k, 0, h - 1) * w + x) + ch];
                for (int y = 0; y < h; y++)
                {
                    buf[3 * (y * w + x) + ch] = sum * inv;
                    sum += tmp[3 * (Math.Min(y + r + 1, h - 1) * w + x) + ch] - tmp[3 * (Math.Max(y - r, 0) * w + x) + ch];
                }
            }
        });
    }

    private static float Bilinear(float[] buf, int w, int h, float x, float y, int ch)
    {
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
        float fx = x - x0, fy = y - y0;
        float a = buf[3 * (y0 * w + x0) + ch], b = buf[3 * (y0 * w + x1) + ch];
        float c = buf[3 * (y1 * w + x0) + ch], d = buf[3 * (y1 * w + x1) + ch];
        return (a + (b - a) * fx) * (1 - fy) + (c + (d - c) * fx) * fy;
    }

    /// <summary>Світло поверх кольору з м'яким насиченням: c + (255 − c)·a.</summary>
    private static void AddGlow(int[] color, int[] glow, int w, int h, float strength)
    {
        int k = (int)(strength * 256);
        Parallel.For(0, h, y =>
        {
            for (int id = y * w, end = id + w; id < end; id++)
            {
                int g = glow[id];
                if (g == 0) continue;
                color[id] = AddLight(color[id], ((g >> 16) & 255) * k >> 8, ((g >> 8) & 255) * k >> 8, (g & 255) * k >> 8);
            }
        });
    }

    /// <summary>Пікселі рухомого шару (лопатей) отримують половину світла струменів.</summary>
    private static void ReGlow(int[] color, float[] depth, float[] staticDepth, int[] glow, int w, int h)
    {
        Parallel.For(0, h, y =>
        {
            for (int id = y * w, end = id + w; id < end; id++)
            {
                int g = glow[id];
                if (g == 0 || depth[id] == staticDepth[id]) continue;
                color[id] = AddLight(color[id], ((g >> 16) & 255) >> 1, ((g >> 8) & 255) >> 1, (g & 255) >> 1);
            }
        });
    }

    private static int AddLight(int c, int ar, int ag, int ab)
    {
        int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
        r += (255 - r) * ar / 255;
        g += (255 - g) * ag / 255;
        b += (255 - b) * ab / 255;
        return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
    }

    // ---------------------------------------------------------------- імпульси

    private float[]? _sprite;
    private int _spriteR;
    private float _spriteScale;

    /// <summary>Гаусова пляма для комет (кешується для масштабу кадру).</summary>
    private (float[] sprite, int r) Sprite(float sc)
    {
        if (_sprite != null && Math.Abs(_spriteScale - sc) < 1e-3f) return (_sprite, _spriteR);
        float sigma = 1.5f * sc;
        int r = Math.Max(2, (int)MathF.Ceiling(2.6f * sigma));
        var sp = new float[(2 * r + 1) * (2 * r + 1)];
        for (int dy = -r; dy <= r; dy++)
        for (int dx = -r; dx <= r; dx++)
            sp[(dy + r) * (2 * r + 1) + dx + r] = MathF.Exp(-(dx * dx + dy * dy) / (2 * sigma * sigma));
        _sprite = sp;
        _spriteR = r;
        _spriteScale = sc;
        return (sp, r);
    }

    /// <summary>
    /// Світлі імпульси, що біжать уздовж ліній течії зі швидкістю потоку (рівні проміжки часу руху частинки):
    /// там, де потік гальмується, імпульси згущуються. Вільний потік перетинає сцену приблизно за 6 с.
    /// На світлових струменях імпульс — комета з хвостом і ореолом, на тонких лініях — світла точка.
    /// </summary>
    private void DrawPulses(Scene3D scene, int[] color, float[] depth, int w, int h, Camera cam)
    {
        double span = Math.Max(1e-9, scene.Max.X - scene.Min.X);
        double rate = span / 6, spacing = span / 10;
        double phase = _clock.Elapsed.TotalSeconds * rate % spacing;
        float sc = GlowScale(h);
        var (sprite, sr) = Sprite(sc);
        const int tailSamples = 12;
        double tail = 0.32 * spacing;
        foreach (var line in scene.Lines)
        {
            var tm = line.Time;
            var p = line.Points;
            if (tm == null || tm.Length != p.Length || p.Length < 2) continue;
            if (line.Glow > 0)
            {
                for (double tau = phase; tau < tm[^1] + tail; tau += spacing)
                    for (int k = 0; k <= tailSamples; k++)
                    {
                        double tk = tau - tail * k / tailSamples;
                        if (tk < 0 || tk > tm[^1]) continue;
                        var q = PointAt(p, tm, tk, out int seg);
                        if (!cam.Project(q, out float sx, out float sy, out float iz)) continue;
                        int cx = (int)sx, cy = (int)sy;
                        if (cx < 0 || cy < 0 || cx >= w || cy >= h || iz * 1.004f < depth[cy * w + cx]) continue;
                        float fade = 1 - (float)k / tailSamples;
                        int c = line.Colors.Length == 1 ? line.Colors[0] : line.Colors[Math.Min(seg, line.Colors.Length - 1)];
                        SplatSprite(color, w, h, sx, sy, sprite, sr, c, line.Glow * (k == 0 ? 1f : 0.55f * fade * fade));
                    }
                continue;
            }
            int s0 = 0;
            for (double tau = phase; tau < tm[^1]; tau += spacing)
            {
                while (s0 < tm.Length - 2 && tm[s0 + 1] < tau) s0++;
                double dt = tm[s0 + 1] - tm[s0];
                double f = dt > 1e-9 ? Math.Clamp((tau - tm[s0]) / dt, 0, 1) : 0;
                var q = p[s0] + (p[s0 + 1] - p[s0]) * f;
                if (!cam.Project(q, out float sx, out float sy, out float iz)) continue;
                int c = line.Colors.Length == 1 ? line.Colors[0] : line.Colors[Math.Min(s0, line.Colors.Length - 1)];
                int bright = Blend(c, unchecked((int)0xFFFFFFFF), 0.65);
                int x0 = (int)sx, y0 = (int)sy;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = x0 + dx, y = y0 + dy;
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    int id = y * w + x;
                    if (iz * 1.004f >= depth[id]) color[id] = (dx == 0 || dy == 0) ? bright : Blend(color[id], bright, 0.5);
                }
            }
        }
    }

    /// <summary>Точка лінії в момент часу руху t (двійковий пошук відрізка).</summary>
    private static Vec3 PointAt(Vec3[] p, float[] tm, double t, out int seg)
    {
        int lo = 0, hi = tm.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (tm[mid] <= t) lo = mid; else hi = mid;
        }
        seg = lo;
        double dt = tm[hi] - tm[lo];
        double f = dt > 1e-9 ? Math.Clamp((t - tm[lo]) / dt, 0, 1) : 0;
        return p[lo] + (p[hi] - p[lo]) * f;
    }

    private static void SplatSprite(int[] color, int w, int h, float sx, float sy, float[] sprite, int r, int tint, float k)
    {
        int cx = (int)MathF.Round(sx), cy = (int)MathF.Round(sy);
        int size = 2 * r + 1;
        // яскрава серцевина — біла, ореол — у кольорі лінії
        int tr = (tint >> 16) & 255, tg = (tint >> 8) & 255, tb = tint & 255;
        for (int dy = -r; dy <= r; dy++)
        {
            int y = cy + dy;
            if (y < 0 || y >= h) continue;
            for (int dx = -r; dx <= r; dx++)
            {
                int x = cx + dx;
                if (x < 0 || x >= w) continue;
                float a = sprite[(dy + r) * size + dx + r] * k;
                if (a < 0.01f) continue;
                float white = Math.Clamp(a - 0.45f, 0, 1);
                int ar = (int)(255 * Math.Min(1, a * (tr / 255f + white)));
                int ag = (int)(255 * Math.Min(1, a * (tg / 255f + white)));
                int ab = (int)(255 * Math.Min(1, a * (tb / 255f + white)));
                int id = y * w + x;
                color[id] = AddLight(color[id], ar, ag, ab);
            }
        }
    }

    private static int Blend(int a, int b, double t)
    {
        int r = (int)(((a >> 16) & 255) * (1 - t) + ((b >> 16) & 255) * t);
        int g = (int)(((a >> 8) & 255) * (1 - t) + ((b >> 8) & 255) * t);
        int bl = (int)((a & 255) * (1 - t) + (b & 255) * t);
        return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | bl;
    }

    private static void RasterTriangle(int[] color, float[] depth, int w, int y0, int y1,
                                       float[] px, float[] py, float[] pz, int o, int c)
    {
        float x0 = px[o], x1 = px[o + 1], x2 = px[o + 2];
        float yA = py[o], yB = py[o + 1], yC = py[o + 2];
        float minY = MathF.Min(yA, MathF.Min(yB, yC)), maxY = MathF.Max(yA, MathF.Max(yB, yC));
        int ry0 = Math.Max(y0, (int)MathF.Floor(minY)), ry1 = Math.Min(y1 - 1, (int)MathF.Ceiling(maxY));
        if (ry0 > ry1) return;
        float area = (x1 - x0) * (yC - yA) - (yB - yA) * (x2 - x0);
        if (MathF.Abs(area) < 1e-6f) return;
        int rx0 = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
        int rx1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
        if (rx0 > rx1) return;
        float inv = 1f / area, z0 = pz[o], z1 = pz[o + 1], z2 = pz[o + 2];
        for (int y = ry0; y <= ry1; y++)
        {
            float cy = y + 0.5f;
            int row = y * w;
            for (int x = rx0; x <= rx1; x++)
            {
                float cx = x + 0.5f;
                float w0 = ((x2 - x1) * (cy - yB) - (yC - yB) * (cx - x1)) * inv;
                float w1 = ((x0 - x2) * (cy - yC) - (yA - yC) * (cx - x2)) * inv;
                float w2 = 1f - w0 - w1;
                if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                float iz = w0 * z0 + w1 * z1 + w2 * z2;
                int id = row + x;
                if (iz > depth[id]) { depth[id] = iz; color[id] = c; }
            }
        }
    }

    private static void DrawLine(int[] color, float[] depth, int w, int h, float ax, float ay, float az,
                                 float bx, float by, float bz, int c)
    {
        float dx = bx - ax, dy = by - ay;
        int steps = (int)MathF.Ceiling(MathF.Max(MathF.Abs(dx), MathF.Abs(dy)));
        if (steps > 4000) return;
        steps = Math.Max(steps, 1);
        for (int s = 0; s <= steps; s++)
        {
            float t = (float)s / steps;
            int x = (int)(ax + dx * t), y = (int)(ay + dy * t);
            if (x < 0 || y < 0 || x >= w - 1 || y >= h) continue;
            float iz = (az + (bz - az) * t) * 1.004f;
            int id = y * w + x;
            if (iz >= depth[id]) color[id] = c;
            if (iz >= depth[id + 1]) color[id + 1] = c;
        }
    }

    private static int Shade(int argb, double k)
    {
        int r = (int)Math.Min(255, ((argb >> 16) & 255) * k);
        int g = (int)Math.Min(255, ((argb >> 8) & 255) * k);
        int b = (int)Math.Min(255, (argb & 255) * k);
        return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
    }

    // ---------------------------------------------------------------- написи

    /// <summary>Напис на напівпрозорій темній «пігулці» — читабельний на будь-якому фоні сцени.</summary>
    private static void Pill(Graphics g, string text, Font font, float x, float y, Color fore, int alpha = 150)
    {
        if (string.IsNullOrEmpty(text)) return;
        var sz = g.MeasureString(text, font);
        var r = new RectangleF(x - 7, y - 3, sz.Width + 12, sz.Height + 5);
        using (var path = Draw.Round(r, 7))
        using (var b = new SolidBrush(Color.FromArgb(alpha, 12, 14, 18)))
            g.FillPath(b, path);
        using var tb = new SolidBrush(fore);
        g.DrawString(text, font, tb, x, y);
    }

    private void DrawOverlay(Graphics g, Rectangle r, bool help)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        // великі кадри (фото 4K, відео) — пропорційно більші написи
        float k0 = Math.Max(1f, r.Height / 900f);
        using var font = new Font("Segoe UI", 9f * k0);
        float lh = font.GetHeight(g);
        if (_scene == null)
        {
            string msg = Lang.T("Натисніть «▶ Старт 3D», щоб побудувати модель у трубі й запустити розрахунок.");
            var sz = g.MeasureString(msg, font);
            Pill(g, msg, font, r.Left + (r.Width - sz.Width) / 2, r.Top + (r.Height - sz.Height) / 2, Color.FromArgb(235, 238, 244), 120);
            return;
        }
        Pill(g, Caption, font, r.Left + 14 * k0, r.Top + 12 * k0, Color.White);
        if (help)
            Pill(g, Lang.T(PickMode
                     ? "Клік — поставити димовий зонд · ЛКМ — обертання · ПКМ — зсув · колесо — масштаб"
                     : "ЛКМ — обертання · ПКМ — зсув · колесо — масштаб · подвійний клік — скинути вигляд"),
                 font, r.Left + 14, r.Bottom - lh - 12, Color.FromArgb(200, 206, 216), 110);
        var lut = _scene.ColorBarLut;
        if (lut == null) return;
        string label = Lang.T(_scene.ColorBarLabel);
        float lw = g.MeasureString(label, font).Width;
        var bar = new RectangleF(r.Right - 74 * k0, r.Top + 52 * k0, 14 * k0, Math.Max(60, r.Height - 130 * k0));
        float boxW = Math.Max(70 * k0, lw + 14 * k0), boxL = Math.Min(bar.Left - 10 * k0, r.Right - 6 * k0 - boxW);
        using (var path = Draw.Round(new RectangleF(boxL, bar.Top - lh - 16 * k0, boxW, bar.Height + lh + 30 * k0), 8 * k0))
        using (var bg = new SolidBrush(Color.FromArgb(130, 12, 14, 18)))
            g.FillPath(bg, path);
        int hh = (int)bar.Height;
        for (int k = 0; k < hh; k++)
        {
            double t = 1 - (double)k / Math.Max(1, hh - 1);
            using var b = new SolidBrush(Color.FromArgb(lut[(int)(t * (lut.Length - 1))]));
            g.FillRectangle(b, bar.Left, bar.Top + k, bar.Width, 1.5f);
        }
        using (var pen = new Pen(Color.FromArgb(150, 255, 255, 255))) g.DrawRectangle(pen, bar.X, bar.Y, bar.Width, bar.Height);
        using var white = new SolidBrush(Color.FromArgb(235, 238, 244));
        for (int k = 0; k <= 4; k++)
        {
            double v = _scene.ColorMax - (_scene.ColorMax - _scene.ColorMin) * k / 4;
            g.DrawString(v.ToString("0.##"), font, white, bar.Right + 3 * k0, bar.Top + bar.Height * k / 4 - lh / 2);
        }
        g.DrawString(label, font, white, Math.Min(bar.Left - 4 * k0, r.Right - 10 * k0 - lw), bar.Top - lh - 8 * k0);
    }

    // ---------------------------------------------------------------- вибір точки (димовий зонд)

    /// <summary>Режим вибору точки: короткий клік ЛКМ (без перетягування) повідомляє <see cref="Picked"/>.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PickMode
    {
        get => _pickMode;
        set { _pickMode = value; Cursor = value ? Cursors.Cross : Cursors.Default; Invalidate(); }
    }
    private bool _pickMode;
    private Point _downAt;

    /// <summary>Клік у режимі вибору: промінь з камери і найближчий трикутник сцени (тіло або площина), якщо влучили.</summary>
    public event EventHandler<PickEventArgs>? Picked;

    /// <summary>Промінь з камери через точку вікна (координати сцени).</summary>
    public (Vec3 Origin, Vec3 Direction) RayAt(Point pt)
    {
        var (eye, right, up) = Basis();
        var fwd = Vec3.Cross(up, right);
        double focal = 0.5 * Math.Max(1, ClientSize.Height) / Math.Tan(Fov / 2);
        double dx = (pt.X - 0.5 * ClientSize.Width) / focal, dy = -(pt.Y - 0.5 * ClientSize.Height) / focal;
        return (eye, (fwd + right * dx + up * dy).Normalized());
    }

    /// <summary>Перетин променя з трикутниками сцени (Мьоллер — Трумбор): найближчий.</summary>
    public PickEventArgs Pick(Point pt)
    {
        var (o, d) = RayAt(pt);
        var res = new PickEventArgs(o, d);
        var scene = _scene;
        if (scene == null) return res;
        double best = double.PositiveInfinity;
        foreach (var t in scene.Triangles)
        {
            var e1 = t.B - t.A;
            var e2 = t.C - t.A;
            var p = Vec3.Cross(d, e2);
            double det = Vec3.Dot(e1, p);
            if (Math.Abs(det) < 1e-12) continue;
            double inv = 1 / det;
            var s = o - t.A;
            double u = Vec3.Dot(s, p) * inv;
            if (u < 0 || u > 1) continue;
            var q = Vec3.Cross(s, e1);
            double v = Vec3.Dot(d, q) * inv;
            if (v < 0 || u + v > 1) continue;
            double dist = Vec3.Dot(e2, q) * inv;
            if (dist <= 1e-9 || dist >= best) continue;
            best = dist;
            var n = Vec3.Cross(e1, e2).Normalized();
            res.Hit = o + d * dist;
            res.Normal = Vec3.Dot(n, d) > 0 ? -n : n; // до камери
            res.OnBody = t.Lit;
        }
        return res;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (!_pickMode || e.Button != MouseButtons.Left) return;
        if (Math.Abs(e.X - _downAt.X) + Math.Abs(e.Y - _downAt.Y) > this.S(4)) return;
        Picked?.Invoke(this, Pick(e.Location));
    }
}

/// <summary>Результат вибору точки у 3D-в'юпорті.</summary>
public sealed class PickEventArgs : EventArgs
{
    public PickEventArgs(Vec3 origin, Vec3 direction) { Origin = origin; Direction = direction; }
    public Vec3 Origin { get; }
    public Vec3 Direction { get; }
    /// <summary>Точка влучання або null — промінь нічого не перетнув.</summary>
    public Vec3? Hit { get; set; }
    /// <summary>Нормаль трикутника, повернута до камери.</summary>
    public Vec3 Normal { get; set; }
    /// <summary>Влучили в тіло (освітлений трикутник), а не в площину перерізу.</summary>
    public bool OnBody { get; set; }
}
