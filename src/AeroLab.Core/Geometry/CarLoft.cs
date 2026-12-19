using AeroLab.Core.Physics;
using AeroLab.Core.Results;
using AeroLab.Core.Solvers;

namespace AeroLab.Core.Geometry;

/// <summary>
/// Параметри 3D-форми авто з трьох видів. Вид збоку — силует кузова (Body2D), вид зверху — ширина в плані W(x),
/// вид спереду — ширина за висотою Wf(y). Без файлів видів використовуються параметричні профілі.
/// </summary>
public sealed record CarShapeOptions
{
    public double Width { get; init; } = 1.9;
    public double NoseWidth { get; init; } = 0.80;
    public double TailWidth { get; init; } = 0.88;
    public double RoofWidth { get; init; } = 0.70;
    public double Beltline { get; init; } = 0.55;
    /// <summary>Показник суперееліпса перерізу: 2 — еліпс, 6–10 — майже прямокутний.</summary>
    public double Roundness { get; init; } = 4;
    /// <summary>Вид зверху: замкнений контур (x — довжина, y — ширина), будь-які одиниці — вписується в L × W.</summary>
    public IReadOnlyList<Vec2>? TopView { get; init; }
    /// <summary>Вид спереду: замкнений контур (x — ширина, y — висота) — вписується в W × H.</summary>
    public IReadOnlyList<Vec2>? FrontView { get; init; }
    public bool Wheels { get; init; } = true;
    public double WheelDiameter { get; init; } = 0.66;
    public double WheelWidth { get; init; } = 0.245;
    public double FrontAxle { get; init; } = 0.17;
    public double RearAxle { get; init; } = 0.79;
    /// <summary>Кліренс: колеса виступають під днище на цю величину (стоять на підлозі).</summary>
    public double Clearance { get; init; } = 0.12;
    public bool RearWing { get; init; }
    public double WingChord { get; init; } = 0.30;
    public double WingSpanFraction { get; init; } = 0.85;
    public double WingHeight { get; init; } = 0.25;
    /// <summary>Кут атаки антикрила на притискання, °.</summary>
    public double WingAngle { get; init; } = 8;
    public string WingNaca { get; init; } = "6412";
    public int Stations { get; init; } = 72;
    public int Ring { get; init; } = 40;

    public double WingSpan => WingSpanFraction * Width;
    public double WingArea => WingChord * WingSpan;
}

/// <summary>Побудова 3D-сітки авто: «лофт» перерізів (перетин трьох силуетів з округленням), колеса, антикрило.</summary>
public static class CarLoft
{
    public static Mesh3D Build(Body2D side, CarShapeOptions o) => Build(side, o, out _);

    /// <summary>Колеса авто (центр осі, радіус, половина ширини) — ті самі, що й у сітці.</summary>
    public static IReadOnlyList<WheelSpec> Wheels(Body2D side, CarShapeOptions o)
    {
        Build(side, o with { RearWing = false, Stations = 24, Ring = 12 }, out var w);
        return w;
    }

    /// <summary>Точки контакту передніх і задніх коліс з підлогою (x — уздовж потоку, y — низ шини, z = 0).</summary>
    public static (Vec3 Front, Vec3 Rear) AxlePoints(Body2D side, CarShapeOptions o)
    {
        var (x0, yb, x1, _) = side.Bounds;
        double L = x1 - x0, y = yb - o.Clearance;
        return (new Vec3(x0 + o.FrontAxle * L, y, 0), new Vec3(x0 + o.RearAxle * L, y, 0));
    }

    public static Mesh3D Build(Body2D side, CarShapeOptions o, out List<WheelSpec> wheels)
    {
        wheels = new List<WheelSpec>();
        var pts = side.Points;
        var (x0, yb, x1, yt) = side.Bounds;
        double L = x1 - x0, H = yt - yb, half = o.Width / 2;
        var top = o.TopView is { } tv ? ShapeFactory.FitToBox(tv, L, o.Width).Select(p => new Vec2(p.X + x0, p.Y - half)).ToList() : null;
        var front = o.FrontView is { } fv ? ShapeFactory.FitToBox(fv, o.Width, H).Select(p => new Vec2(p.X - half, p.Y + yb)).ToList() : null;

        double HalfWidth(double x)
        {
            if (top != null) return SpanAt(top, x, vertical: true) is { } s ? 0.5 * (s.Max - s.Min) : 0;
            double xn = (x - x0) / L;
            double plan = 1 - (1 - o.NoseWidth) * Math.Pow(Math.Max(0, 1 - xn / 0.25), 2)
                            - (1 - o.TailWidth) * Math.Pow(Math.Max(0, 1 - (1 - xn) / 0.2), 2);
            return half * plan;
        }
        double FrontHalf(double y)
        {
            if (front != null) return SpanAt(front, y, vertical: false) is { } s ? 0.5 * (s.Max - s.Min) : 0;
            double yn = (y - yb) / H;
            return yn <= o.Beltline ? half : half * (1 - (1 - o.RoofWidth) * Math.Pow((yn - o.Beltline) / (1 - o.Beltline), 1.5));
        }

        int K = Math.Max(8, o.Stations), N = Math.Max(8, o.Ring / 2 * 2), hn = N / 2;
        double ex = Math.Clamp(o.Roundness, 1.5, 20);
        var rings = new List<Vec3[]>();
        for (int k = 0; k < K; k++)
        {
            double x = x0 + L * (0.002 + 0.996 * 0.5 * (1 - Math.Cos(Math.PI * k / (K - 1))));
            if (SpanAt(pts, x, vertical: true) is not { } ys) continue;
            double w = HalfWidth(x);
            var ring = new Vec3[N];
            for (int i = 0; i <= hn; i++)
            {
                double eta = 0.5 * (1 - Math.Cos(Math.PI * i / hn));
                double y = ys.Min + (ys.Max - ys.Min) * eta;
                double s = Math.Pow(Math.Max(0, 1 - Math.Pow(Math.Abs(2 * eta - 1), ex)), 1 / ex);
                double hw = Math.Max(0, Math.Min(w * s, FrontHalf(y)));
                ring[i] = new Vec3(x, y, hw);
                if (i > 0 && i < hn) ring[N - i] = new Vec3(x, y, -hw);
            }
            rings.Add(ring);
        }
        var body = new Mesh3D { Name = side.Name };
        for (int k = 0; k + 1 < rings.Count; k++)
        for (int i = 0; i < N; i++)
        {
            int j = (i + 1) % N;
            Vec3 a = rings[k][i], b = rings[k][j], c = rings[k + 1][j], d = rings[k + 1][i];
            body.AddTriangle(a, b, c);
            body.AddTriangle(a, c, d);
        }
        Cap(body, rings[0], flip: true);
        Cap(body, rings[^1], flip: false);

        var mesh = new Mesh3D { Name = side.Name };
        mesh.Append(body);

        if (o.Wheels)
        {
            double r = o.WheelDiameter / 2, cy = yb + r - o.Clearance;
            foreach (double ax in new[] { o.FrontAxle, o.RearAxle })
            {
                double x = x0 + ax * L, zc = Math.Max(HalfWidth(x), 0.3 * half) - 0.5 * o.WheelWidth;
                foreach (double sgn in new[] { -1.0, 1.0 })
                {
                    mesh.Append(Cylinder(new Vec3(x, cy, sgn * zc), r, o.WheelWidth / 2, 28));
                    wheels.Add(new WheelSpec(new Vec3(x, cy, sgn * zc), r, o.WheelWidth / 2));
                }
            }
        }

        if (o.RearWing)
        {
            var sec = WingSection(o);
            var (sx0, sy0, sx1, _) = Body2D.ComputeBounds(sec.Points);
            double te = x0 + 0.995 * L, le = te - (sx1 - sx0);
            double deck = SpanAt(pts, le + 0.5 * (sx1 - sx0), vertical: true)?.Max ?? yt;
            double baseY = deck + o.WingHeight;
            var placed = new Body2D(sec.Name, sec.Points.Select(p => new Vec2(p.X - sx0 + le, p.Y - sy0 + baseY)), true);
            mesh.Append(MeshBuilder.Extrude(placed, o.WingSpan));
            // стійки антикрила
            double sw = 0.6 * o.WingChord, st = Math.Max(0.025, 0.01 * L);
            foreach (double sgn in new[] { -1.0, 1.0 })
            {
                var box = Mesh3D.Box(sw, Math.Max(o.WingHeight + 0.02 * H, 0.02), st);
                var off = new Vec3(le + 0.2 * o.WingChord, deck - 0.02 * H, sgn * 0.3 * o.WingSpan - st / 2);
                mesh.Append(box.WithVertices(box.Vertices.Select(v => v + off)));
            }
        }
        return mesh;
    }

    /// <summary>Переріз антикрила: перевернутий профіль NACA, повернутий носом униз на кут атаки (у метрах).</summary>
    public static Body2D WingSection(CarShapeOptions o)
    {
        var naca = ShapeFactory.Naca4(o.WingNaca, o.WingChord, 80);
        var pivot = new Vec2(0.25 * o.WingChord, 0);
        double a = o.WingAngle * Math.PI / 180; // проти годинникової стрілки = носом униз (потік уздовж +X)
        return new Body2D("Антикрило", naca.Points.Select(p => new Vec2(p.X, -p.Y).RotateAround(pivot, a)), true, o.WingChord);
    }

    /// <summary>Аеродинаміка антикрила (CL &lt; 0 — притискна сила), віднесена до площі хорда × розмах.</summary>
    public static (double Cl, double Cd, double Area) RearWingAero(CarShapeOptions o, FlowConditions flow)
    {
        var naca = ShapeFactory.Naca4(o.WingNaca, o.WingChord, 140);
        var inverted = new Body2D("Антикрило", naca.Points.Select(p => new Vec2(p.X, -p.Y)), true, o.WingChord).WithSpan(o.WingSpan);
        var r = AeroAnalyzer.Analyze(inverted, flow with { AlphaDeg = -o.WingAngle }, new AnalysisSettings());
        return (r.CL3D, r.CD3D, o.WingArea);
    }

    private static void Cap(Mesh3D m, Vec3[] ring, bool flip)
    {
        var c = ring.Aggregate((a, b) => a + b) / ring.Length;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            if (flip) m.AddTriangle(c, b, a); else m.AddTriangle(c, a, b);
        }
    }

    private static Mesh3D Cylinder(Vec3 c, double r, double halfWidth, int seg)
    {
        var m = new Mesh3D { Name = "колесо" };
        Vec3 P(int k, double z) => new(c.X + r * Math.Cos(2 * Math.PI * k / seg), c.Y + r * Math.Sin(2 * Math.PI * k / seg), c.Z + z);
        var c0 = c + new Vec3(0, 0, -halfWidth);
        var c1 = c + new Vec3(0, 0, halfWidth);
        for (int k = 0; k < seg; k++)
        {
            Vec3 a = P(k, -halfWidth), b = P(k + 1, -halfWidth), d = P(k, halfWidth), e = P(k + 1, halfWidth);
            m.AddTriangle(a, b, e);
            m.AddTriangle(a, e, d);
            m.AddTriangle(c0, b, a);
            m.AddTriangle(c1, d, e);
        }
        return m;
    }

    /// <summary>Перетин контуру прямою x = v (vertical) або y = v: мінімальна й максимальна друга координата.</summary>
    public static (double Min, double Max)? SpanAt(IReadOnlyList<Vec2> poly, double v, bool vertical)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        int n = poly.Count;
        for (int i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            double ua = vertical ? a.X : a.Y, ub = vertical ? b.X : b.Y;
            if ((ua - v) * (ub - v) > 0 || Math.Abs(ub - ua) < 1e-15) continue;
            double t = (v - ua) / (ub - ua);
            double w = vertical ? a.Y + t * (b.Y - a.Y) : a.X + t * (b.X - a.X);
            min = Math.Min(min, w);
            max = Math.Max(max, w);
        }
        return double.IsFinite(min) && max > min ? (min, max) : null;
    }
}
