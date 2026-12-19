using AeroLab.App.Controls;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;

namespace AeroLab.App.Rendering;

/// <summary>Колір поверхні тіла: тиск, однотонна або різниця тиску з базовим прогоном.</summary>
public enum Surface3DMode { Pressure, Plain, Delta }

/// <summary>Січна площина: поздовжні (XY, XZ) або поперечна YZ (за тілом — вихори сліду).</summary>
public enum Slice3DMode { None, Vertical, Horizontal, Transverse }

/// <summary>Що показує площина: швидкість, тиск, втрати повного тиску (слід), поздовжня завихореність (вихори).</summary>
public enum SliceQuantity { Speed, Cp, TotalPressureLoss, Vorticity }

/// <summary>Вигляд ліній течії: світлові струмені (як дим у трубі), неонові або тонкі кольорові (колір — швидкість).</summary>
public enum Stream3DStyle { Glow, Neon, Thin }

/// <summary>Звідки стартують лінії: гребінка в площині симетрії (як димова гребінка) або сітка по всьому перерізу.</summary>
public enum Stream3DSeeding { Rake, Volume }

public sealed record Scene3DOptions(Surface3DMode Surface, Slice3DMode Slice, double SlicePosition,
                                    SliceQuantity Quantity, bool Streamlines, int StreamlineDensity,
                                    Stream3DStyle Style = Stream3DStyle.Thin, Stream3DSeeding Seeding = Stream3DSeeding.Volume)
{
    /// <summary>Точки димових зондів (координати решітки): з кожної виходить окремий світловий струмінь.</summary>
    public IReadOnlyList<Vec3>? Probes { get; init; }
    /// <summary>Cp базового прогону в точці решітки поточного прогону (NaN — немає) — для режиму «ΔCp до бази».</summary>
    public Func<Vec3, float>? BaseCpAt { get; init; }
}

/// <summary>Збирає 3D-сцену аеротруби: зал труби, тіло (за тиском), січна площина, лінії течії, димові зонди.</summary>
public static class SceneBuilder3D
{
    private const double CpLimit = 1.2, SpeedMax = 1.6, DeltaLimit = 0.5;

    /// <summary>Колір світлових струменів: білий з легким холодним відтінком.</summary>
    private static readonly int SmokeColor = Color.FromArgb(222, 236, 255).ToArgb();
    /// <summary>Струмінь димового зонда — теплий білий, щоб відрізнявся від гребінки.</summary>
    private static readonly int ProbeColor = Color.FromArgb(255, 222, 160).ToArgb();

    /// <summary>rotorBlades = false — лопаті ротора не входять у сцену (їх малює рухомий шар в'юпорта), лишається коло диска.</summary>
    public static Scene3D Build(Lbm3DBase s, FlowField3D? f, Scene3DOptions o, bool rotorBlades = true)
    {
        int nx = s.Nx, ny = s.Ny, nz = s.Nz;
        var scene = new Scene3D { Min = new Vec3(0, 0, 0), Max = new Vec3(nx, ny, nz) };
        scene.Room = new Room3D(scene.Min, scene.Max, s.Settings.Boundary == LbmBoundary.MovingGround);
        AddBody(scene, s, f, o, o.Style == Stream3DStyle.Glow && o.Streamlines);
        if (s.Actuator == null && s.GridMesh.Vertices.Count > 0)
        {
            // камера — на тіло з околом (лінії над ним і слід позаду), а не на всю довгу трубу
            var (bmin, bmax) = s.GridMesh.Bounds();
            double len = bmax.X - bmin.X, hgt = bmax.Y - bmin.Y, wid = bmax.Z - bmin.Z;
            var lo = new Vec3(bmin.X - 0.3 * len, bmin.Y - 0.1 * hgt, bmin.Z - 0.1 * wid);
            var hi = new Vec3(bmax.X + 0.5 * len, bmax.Y + 0.6 * hgt, bmax.Z + 0.1 * wid);
            scene.Focus = (Vec3.Max(lo, scene.Min), Vec3.Min(hi, scene.Max));
        }
        if (s.Actuator is { } act)
        {
            if (rotorBlades) RotorDrawing.AddTunnelRotor(scene, act, act.Theta(s.Iteration));
            else RotorDrawing.AddRing(scene, act);
        }
        (double Min, double Max)? sliceRange = null;
        if (f != null && o.Slice != Slice3DMode.None) sliceRange = AddSlice(scene, s, f, o);
        if (f != null && o.Streamlines) AddStreamlines(scene, s, f, o);
        if (f != null && o.Probes is { Count: > 0 }) AddProbes(scene, s, f, o.Probes);

        if (f != null && o.Slice != Slice3DMode.None && sliceRange is { } sr)
        {
            switch (o.Quantity)
            {
                case SliceQuantity.Speed: SetBar(scene, ColorMaps.Turbo, sr.Min, sr.Max, "|V| / V∞"); break;
                case SliceQuantity.Cp: SetBar(scene, ColorMaps.Diverging, sr.Min, sr.Max, "Cp"); break;
                case SliceQuantity.TotalPressureLoss: SetBar(scene, ColorMaps.Turbo, sr.Min, sr.Max, "втрати 1 − Cp₀"); break;
                default: SetBar(scene, ColorMaps.Diverging, sr.Min, sr.Max, "ωx·L / V∞"); break;
            }
        }
        else if (f != null && o.Surface == Surface3DMode.Delta && o.BaseCpAt != null)
            SetBar(scene, ColorMaps.Diverging, -DeltaLimit, DeltaLimit, "ΔCp (зараз − база)");
        else if (f != null && o.Surface == Surface3DMode.Pressure)
            SetBar(scene, ColorMaps.Diverging, -CpLimit, CpLimit, "Cp");
        else if (f != null && o.Streamlines && o.Style != Stream3DStyle.Glow)
            SetBar(scene, ColorMaps.Turbo, 0, SpeedMax, "|V| / V∞");
        return scene;
    }

    private static void SetBar(Scene3D scene, int[] lut, double min, double max, string label)
    {
        scene.ColorBarLut = lut;
        scene.ColorMin = min;
        scene.ColorMax = max;
        scene.ColorBarLabel = label;
    }

    /// <summary>Cp у найближчій рідинній комірці біля трикутника (по нормалі в обидва боки).</summary>
    private static float SurfaceValue(Func<Vec3, float> at, Vec3 center, Vec3 n)
    {
        foreach (double d in new[] { 1.2, -1.2, 2.2, -2.2 })
        {
            float v = at(center + n * d);
            if (!float.IsNaN(v)) return v;
        }
        return float.NaN;
    }

    private static void AddBody(Scene3D scene, Lbm3DBase s, FlowField3D? f, Scene3DOptions o, bool graphite)
    {
        var mesh = s.GridMesh;
        var v = mesh.Vertices;
        var ind = mesh.Indices;
        // під світловими струменями — темний графіт (як кузов у димовій трубі), інакше — світлий метал
        int plain = (graphite ? Color.FromArgb(84, 90, 100) : Color.FromArgb(196, 202, 214)).ToArgb();
        int noData = Color.FromArgb(120, 124, 132).ToArgb();
        var mode = o.Surface;
        if (mode == Surface3DMode.Delta && o.BaseCpAt == null) mode = Surface3DMode.Pressure;
        var baseAt = o.BaseCpAt;
        var tris = new Tri3[ind.Count / 3];
        Parallel.For(0, tris.Length, t =>
        {
            Vec3 a = v[ind[3 * t]], b = v[ind[3 * t + 1]], c = v[ind[3 * t + 2]];
            int color = plain;
            if (f != null && mode != Surface3DMode.Plain)
            {
                var center = (a + b + c) / 3;
                var n = Vec3.Cross(b - a, c - a).Normalized();
                float cp = SurfaceValue(p => f.NearestFluid(f.Cp, p), center, n);
                if (mode == Surface3DMode.Pressure)
                {
                    if (!float.IsNaN(cp)) color = ColorMaps.Lookup(ColorMaps.Diverging, cp, -CpLimit, CpLimit);
                }
                else
                {
                    float cb = SurfaceValue(baseAt!, center, n);
                    color = float.IsNaN(cp) || float.IsNaN(cb) ? noData : ColorMaps.Lookup(ColorMaps.Diverging, cp - cb, -DeltaLimit, DeltaLimit);
                }
            }
            tris[t] = new Tri3 { A = a, B = b, C = c, Color = color, Lit = true };
        });
        scene.Triangles.AddRange(tris);
    }

    /// <summary>Поздовжня завихореність ωx = ∂W/∂y − ∂V/∂z (центральні різниці; біля стінок — односторонні), на клітинку.</summary>
    private static float VorticityX(FlowField3D f, int i, int j, int k)
    {
        float D(float[] a, int dj, int dk)
        {
            int jp = Math.Min(j + dj, f.Ny - 1), kp = Math.Min(k + dk, f.Nz - 1);
            int jm = Math.Max(j - dj, 0), km = Math.Max(k - dk, 0);
            int ip = f.Index(i, jp, kp), im = f.Index(i, jm, km), ic = f.Index(i, j, k);
            bool sp = f.Solid[ip], sm = f.Solid[im];
            if (sp && sm) return 0;
            if (sp) { ip = ic; jp = j; kp = k; }
            if (sm) { im = ic; jm = j; km = k; }
            int span = (jp - jm) + (kp - km);
            return span == 0 ? 0 : (a[ip] - a[im]) / span;
        }
        return D(f.W, 1, 0) - D(f.V, 0, 1);
    }

    /// <summary>Кольоровий переріз потоку площиною; повертає діапазон шкали.</summary>
    private static (double Min, double Max) AddSlice(Scene3D scene, Lbm3DBase s, FlowField3D f, Scene3DOptions o)
    {
        int nx = f.Nx, ny = f.Ny, nz = f.Nz;
        // площина: фіксована координата (вісь «along»), дві інші — (u, v)
        var mode = o.Slice;
        int along = mode switch { Slice3DMode.Vertical => nz, Slice3DMode.Horizontal => ny, _ => nx };
        int level = Math.Clamp((int)Math.Round(o.SlicePosition * (along - 1)), 0, along - 1);
        double plane = level + 0.5;
        int nu = mode == Slice3DMode.Transverse ? nz : nx;
        int nv = mode switch { Slice3DMode.Vertical => ny, Slice3DMode.Horizontal => nz, _ => ny };
        int st = Math.Max(1, (int)Math.Ceiling(Math.Max(nu, nv) / 320.0)); // для великих сіток (відеокарта) — проріджування
        int Cell(int u, int v) => mode switch
        {
            Slice3DMode.Vertical => f.Index(u, v, level),
            Slice3DMode.Horizontal => f.Index(u, level, v),
            _ => f.Index(level, v, u),
        };
        Vec3 P(double u, double v) => mode switch
        {
            Slice3DMode.Vertical => new Vec3(u, v, plane),
            Slice3DMode.Horizontal => new Vec3(u, plane, v),
            _ => new Vec3(plane, v, u),
        };

        // значення в комірках (з проріджуванням), потім — шкала
        int cu = (nu + st - 1) / st, cv = (nv + st - 1) / st;
        var val = new float[cu * cv];
        double scaleL = s.Actuator != null ? 2 * s.Actuator.TipRadius : s.LengthCells;
        Parallel.For(0, cv, b =>
        {
            for (int a = 0; a < cu; a++)
            {
                int u = Math.Min(a * st + st / 2, nu - 1), v = Math.Min(b * st + st / 2, nv - 1);
                int id = Cell(u, v);
                if (f.Solid[id]) { val[b * cu + a] = float.NaN; continue; }
                float sp = f.Speed(id);
                val[b * cu + a] = o.Quantity switch
                {
                    SliceQuantity.Speed => sp,
                    SliceQuantity.Cp => f.Cp[id],
                    SliceQuantity.TotalPressureLoss => 1 - (f.Cp[id] + sp * sp),
                    _ => (float)(scaleL * mode switch
                    {
                        Slice3DMode.Vertical => VorticityX(f, u, v, level),
                        Slice3DMode.Horizontal => VorticityX(f, u, level, v),
                        _ => VorticityX(f, level, v, u),
                    }),
                };
            }
        });
        double lo, hi;
        int[] lut;
        switch (o.Quantity)
        {
            case SliceQuantity.Speed: lo = 0; hi = SpeedMax; lut = ColorMaps.Turbo; break;
            case SliceQuantity.Cp: lo = -CpLimit; hi = CpLimit; lut = ColorMaps.Diverging; break;
            case SliceQuantity.TotalPressureLoss: lo = 0; hi = 1; lut = ColorMaps.Turbo; break;
            default:
            {
                // шкала завихореності — за 98-м перцентилем |ωx| на площині
                var mags = val.Where(x => !float.IsNaN(x)).Select(Math.Abs).OrderBy(x => x).ToArray();
                double p98 = mags.Length == 0 ? 1 : mags[(int)(0.98 * (mags.Length - 1))];
                hi = Math.Max(1, Math.Round(p98, p98 < 10 ? 1 : 0));
                lo = -hi;
                lut = ColorMaps.Diverging;
                break;
            }
        }
        for (int b = 0; b < cv; b++)
        for (int a = 0; a < cu; a++)
        {
            float x = val[b * cu + a];
            if (float.IsNaN(x)) continue;
            int color = ColorMaps.Lookup(lut, x, lo, hi);
            int u0 = a * st, v0 = b * st, u1 = Math.Min(u0 + st, nu), v1 = Math.Min(v0 + st, nv);
            Vec3 p00 = P(u0, v0), p10 = P(u1, v0), p11 = P(u1, v1), p01 = P(u0, v1);
            scene.Triangles.Add(new Tri3 { A = p00, B = p10, C = p11, Color = color });
            scene.Triangles.Add(new Tri3 { A = p00, B = p11, C = p01, Color = color });
        }
        return (lo, hi);
    }

    private static void AddStreamlines(Scene3D scene, Lbm3DBase s, FlowField3D f, Scene3DOptions o)
    {
        int density = o.StreamlineDensity;
        var seeds = new List<Vec3>();
        if (s.Actuator is { } act)
        {
            double R = act.TipRadius;
            if (o.Seeding == Stream3DSeeding.Rake)
            {
                // вертикальна гребінка через вісь ротора: видно стиснення струменя й закрутку за диском
                int n = Math.Max(8, density * 3 / 2);
                for (int a = 0; a < n; a++)
                {
                    double y = act.Center.Y + R * (-1.45 + 2.9 * (a + 0.5) / n);
                    if (y > 1 && y < f.Ny - 1) seeds.Add(new Vec3(1.6, y, act.Center.Z + 0.03 * R));
                }
            }
            else
            {
                // кільця ліній перед диском (0.45R, 0.9R усередині струменя, 1.4R — обхідний потік):
                // видно стиснення або розширення струменя й закрутку за лопатями, а лопаті лишаються видимими
                double k = Math.Max(0.5, density / 12.0);
                foreach (var (frac, count) in new[] { (0.45, 8), (0.9, 16), (1.4, 10) })
                {
                    int c = Math.Max(4, (int)Math.Round(count * k));
                    for (int a = 0; a < c; a++)
                    {
                        double ang = 2 * Math.PI * (a + 0.25) / c;
                        seeds.Add(new Vec3(1.6, act.Center.Y + frac * R * Math.Cos(ang), act.Center.Z + frac * R * Math.Sin(ang)));
                    }
                }
            }
            AddLines(scene, f, seeds, o.Style);
            return;
        }
        var (min, max) = s.GridMesh.Bounds();
        double len = max.X - min.X, hgt = max.Y - min.Y;
        if (o.Seeding == Stream3DSeeding.Rake)
        {
            // димова гребінка в площині симетрії тіла: рівний ряд струменів від низу тіла до ~½ його висоти над ним
            bool ground = s.Settings.Boundary == LbmBoundary.MovingGround;
            double pad = Math.Max(0.5 * hgt, 0.1 * len) + 2;
            double y0 = ground ? Math.Max(1.2, min.Y + 0.1 * hgt) : min.Y - pad;
            double y1 = max.Y + pad;
            y0 = Math.Max(1.2, y0);
            y1 = Math.Min(f.Ny - 1.2, y1);
            int n = Math.Max(8, density + 2);
            double zc = 0.5 * (min.Z + max.Z);
            for (int a = 0; a < n; a++)
                seeds.Add(new Vec3(1.6, y0 + (y1 - y0) * (a + 0.5) / n, zc));
        }
        else
        {
            double padY = Math.Max(0.35 * hgt, 0.2 * len) + 2;
            double padZ = Math.Max(0.15 * (max.Z - min.Z), 0.2 * len) + 2;
            double y0 = Math.Max(1, min.Y - padY), y1 = Math.Min(f.Ny - 1, max.Y + padY);
            double z0 = Math.Max(1, min.Z - padZ), z1 = Math.Min(f.Nz - 1, max.Z + padZ);
            int my = Math.Max(3, density * 2 / 3), mz = Math.Max(3, density);
            for (int a = 0; a < my; a++)
            for (int b = 0; b < mz; b++)
                seeds.Add(new Vec3(1.6, y0 + (y1 - y0) * (a + 0.5) / my, z0 + (z1 - z0) * (b + 0.5) / mz));
        }
        AddLines(scene, f, seeds, o.Style);
    }

    /// <summary>
    /// Димові зонди: з кожної точки — світловий струмінь униз за потоком, як від димової палички в аеротрубі,
    /// і сама «паличка» (коротка сіра лінія проти потоку) з яскравою цяткою на кінці.
    /// </summary>
    private static void AddProbes(Scene3D scene, Lbm3DBase s, FlowField3D f, IReadOnlyList<Vec3> probes)
    {
        double size = s.Actuator != null ? 2 * s.Actuator.TipRadius : s.LengthCells;
        int wand = Color.FromArgb(150, 156, 166).ToArgb();
        foreach (var p0 in probes)
        {
            // біля самої стінки інтерполяція неможлива — зсуваємо точку від тіла (вгору й проти потоку)
            Vec3? start = null;
            foreach (var d in new[] { new Vec3(0, 0, 0), new Vec3(0, 1, 0), new Vec3(-1, 1, 0), new Vec3(0, 2, 0), new Vec3(-2, 2, 0), new Vec3(0, -1, 0), new Vec3(0, 3, 0) })
                if (f.TrySample(p0 + d, out _)) { start = p0 + d; break; }
            if (start is not { } p) continue;
            var lines = Streamlines3D.Trace(f, new[] { p });
            foreach (var line in lines)
            {
                var pts = line.Points;
                var time = new float[pts.Count];
                for (int k = 1; k < pts.Count; k++)
                {
                    double v = Math.Max(0.05, 0.5 * (line.Speeds[k - 1] + line.Speeds[Math.Min(k, line.Speeds.Count - 1)]));
                    time[k] = time[k - 1] + (float)((pts[k] - pts[k - 1]).Length / v);
                }
                scene.Lines.Add(new Line3(pts.ToArray(), new[] { ProbeColor }, time) { Glow = 1.25f });
            }
            var tip = new Vec3(-0.07 * size, 0.04 * size, 0);
            scene.Lines.Add(new Line3(new[] { p + tip, p }, new[] { wand }));
            scene.Lines.Add(new Line3(new[] { p - new Vec3(0.4, 0, 0), p + new Vec3(0.4, 0, 0) }, new[] { ProbeColor }) { Glow = 1.6f });
        }
    }

    private static void AddLines(Scene3D scene, FlowField3D f, List<Vec3> seeds, Stream3DStyle style)
    {
        foreach (var line in Streamlines3D.Trace(f, seeds))
        {
            var pts = line.Points;
            if (pts.Count < 2) continue;
            int[] colors = style == Stream3DStyle.Glow
                ? new[] { SmokeColor }
                : line.Speeds.Select(sp => ColorMaps.Lookup(ColorMaps.Turbo, sp, 0, SpeedMax)).ToArray();
            // час руху частинки вздовж лінії: Σ ds / |V| (у клітинках на V∞) — для анімованих імпульсів
            var time = new float[pts.Count];
            for (int k = 1; k < pts.Count; k++)
            {
                double v = Math.Max(0.05, 0.5 * (line.Speeds[k - 1] + line.Speeds[Math.Min(k, line.Speeds.Count - 1)]));
                time[k] = time[k - 1] + (float)((pts[k] - pts[k - 1]).Length / v);
            }
            scene.Lines.Add(new Line3(pts.ToArray(), colors, time)
            {
                Glow = style switch { Stream3DStyle.Glow => 1f, Stream3DStyle.Neon => 0.85f, _ => 0f },
            });
        }
    }
}
