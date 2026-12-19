using System.Collections.Concurrent;
using AeroLab.App.Controls;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;

namespace AeroLab.App.Rendering;

/// <summary>Лопаті ротора (профілі NACA з круткою і стріловидністю) для 3D-сцен: вкладка «Гвинт / Вітряк» і 3D-труба.</summary>
public static class RotorDrawing
{
    /// <summary>
    /// Переріз для малювання: радіус, хорда, кут β, колір; Phase — кутовий зсув від стріловидності (рад, назад — від'ємний);
    /// Shape — контур профілю для хорди 1 (null — профіль лопаті за замовчуванням).
    /// </summary>
    public readonly record struct Station(double R, double Chord, double BetaDeg, int Color, double Phase = 0, Vec2[]? Shape = null);

    private static readonly ConcurrentDictionary<(string, int), Vec2[]> Shapes = new();

    private static Vec2[] Naca(string code, int points) =>
        Shapes.GetOrAdd((code.Trim(), points), k => ShapeFactory.Naca4(k.Item1, 1, k.Item2).Points.ToArray());

    /// <summary>Контур профілю лопаті на радіусі r (змішування профілів сусідніх перерізів).</summary>
    public static Vec2[] ShapeAt(RotorGeometry g, double r, int points)
    {
        var (a, b, t) = g.ProfileAt(r);
        var pa = Naca(a, points);
        if (a == b || t <= 1e-6) return pa;
        var pb = Naca(b, points);
        if (pb.Length != pa.Length) return t < 0.5 ? pa : pb;
        var res = new Vec2[pa.Length];
        for (int i = 0; i < res.Length; i++) res[i] = pa[i] + (pb[i] - pa[i]) * t;
        return res;
    }

    /// <summary>
    /// Лопаті навколо осі X з центром center; лопать 0 — під кутом theta0 (рад) від +Y, обертання в напрямку
    /// e_θ = (0, −sin θ, cos θ) — так само, як у моделі ліній сил. Передня кромка йде в бік обертання.
    /// </summary>
    public static void AddBlades(Scene3D scene, Vec3 center, IReadOnlyList<Station> stations, int blades, double theta0,
                                 bool propeller, string naca, int sectionPoints = 36)
    {
        var sec = Naca(naca, sectionPoints);
        var x = new Vec3(1, 0, 0);
        for (int b = 0; b < blades; b++)
        {
            double psi = theta0 + 2 * Math.PI * b / blades;
            Vec3[] Section(Station s)
            {
                double ps = psi + s.Phase;
                var er = new Vec3(0, Math.Cos(ps), Math.Sin(ps));
                var et = new Vec3(0, -Math.Sin(ps), Math.Cos(ps));
                double be = s.BetaDeg * Math.PI / 180;
                var d = et * -Math.Cos(be) + x * Math.Sin(be);
                var n = propeller ? et * -Math.Sin(be) - x * Math.Cos(be) : et * Math.Sin(be) + x * Math.Cos(be);
                var shape = s.Shape is { } sh && sh.Length == sec.Length ? sh : sec;
                var res = new Vec3[shape.Length];
                for (int i = 0; i < shape.Length; i++)
                    res[i] = center + er * s.R + d * ((shape[i].X - 0.25) * s.Chord) + n * (shape[i].Y * s.Chord);
                return res;
            }
            var prev = Section(stations[0]);
            for (int k = 1; k < stations.Count; k++)
            {
                var cur = Section(stations[k]);
                int color = stations[k].Color;
                for (int i = 0; i < prev.Length; i++)
                {
                    int j = (i + 1) % prev.Length;
                    scene.Triangles.Add(new Tri3 { A = prev[i], B = prev[j], C = cur[j], Color = color, Lit = true });
                    scene.Triangles.Add(new Tri3 { A = prev[i], B = cur[j], C = cur[i], Color = color, Lit = true });
                }
                prev = cur;
            }
        }
    }

    /// <summary>
    /// Ротор у 3D-трубі: лопаті в положенні theta (рад; колір — навантаження dT/dr) і коло диска.
    /// Для анімації кут береться з плавного «візуального» номера кроку, а не з останньої серії розрахунку.
    /// </summary>
    public static void AddTunnelRotor(Scene3D scene, ActuatorLine act, double theta, bool ring = true)
    {
        var load = act.LastLoad;
        double max = Math.Max(1e-9, load.Max(Math.Abs));
        // від сріблястого (мале навантаження) до помаранчевого (максимум) — не плутати з картою швидкості в потоці
        int Col(int k)
        {
            double t = Math.Clamp(Math.Abs(load[k]) / max, 0, 1);
            return Color.FromArgb((int)(185 + 70 * t), (int)(190 - 40 * t), (int)(200 - 160 * t)).ToArgb();
        }
        const double deg = 180 / Math.PI;
        const int pts = 24;
        var g = act.Spec.Rotor;
        double cell = act.CellSize;
        Station St(double r, int k) =>
            new(r, act.Chord[k], act.Beta[k] * deg, Col(k), act.Phase[k], g.HasSections ? ShapeAt(g, r * cell, pts) : null);
        int n = act.PointsPerBlade, step = Math.Max(1, (int)Math.Ceiling(n / 40.0));
        var st = new List<Station>(n / step + 3) { St(act.RootRadius, 0) };
        for (int k = 0; k < n; k += step) st.Add(St(act.R[k], k));
        if ((n - 1) % step != 0) st.Add(St(act.R[n - 1], n - 1));
        st.Add(St(act.TipRadius, n - 1));
        AddBlades(scene, act.Center, st, act.Blades, theta, act.Spec.IsPropeller, g.HasSections ? g.Sections![0].Naca : g.Naca, pts);

        if (ring) AddRing(scene, act);
    }

    /// <summary>Коло, яке описують кінці лопатей.</summary>
    public static void AddRing(Scene3D scene, ActuatorLine act)
    {
        var circle = Enumerable.Range(0, 73).Select(m =>
        {
            double a = 2 * Math.PI * m / 72;
            return act.Center + new Vec3(0, Math.Cos(a), Math.Sin(a)) * act.TipRadius;
        }).ToArray();
        scene.Lines.Add(new Line3(circle, new[] { Color.FromArgb(150, 160, 185).ToArgb() }));
    }
}
