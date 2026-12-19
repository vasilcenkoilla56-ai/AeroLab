using System.Globalization;

namespace AeroLab.Core.Geometry;

public enum ShapeKind
{
    Naca4,
    Cylinder,
    Ellipse,
    Cone,
    CarBody,
    Rectangle,
    ImportedProfile,
    ImportedMesh,
}

/// <summary>Генератори параметричних 2D-перерізів. Усі розміри — у метрах, потік вздовж +X.</summary>
public static class ShapeFactory
{
    /// <summary>Профіль NACA 4-digit (напр. "2412") з косинусним розбиттям і закритою задньою кромкою.</summary>
    public static Body2D Naca4(string code, double chord, int panels)
    {
        code = code.Trim();
        if (code.Length != 4 || !code.All(char.IsDigit))
            throw new FormatException("Код NACA має складатися з 4 цифр, наприклад 0012 або 2412.");
        double m = (code[0] - '0') / 100.0;
        double p = (code[1] - '0') / 10.0;
        double t = int.Parse(code[2..], CultureInfo.InvariantCulture) / 100.0;
        if (t <= 0) throw new FormatException("Товщина профілю NACA має бути більшою за 0.");
        return Naca4Params(m, p, t, chord, panels, $"NACA {code}");
    }

    /// <summary>Профіль сімейства NACA 4 з неперервними параметрами: кривизна m, її положення p, товщина t (частки хорди).</summary>
    public static Body2D Naca4Params(double m, double p, double t, double chord, int panels, string? name = null)
    {
        if (t <= 0) throw new ArgumentException("Товщина профілю має бути більшою за 0.");
        name ??= FormattableString.Invariant($"NACA m={m * 100:0.##}% p={p * 10:0.##} t={t * 100:0.##}%");
        int n = Math.Max(10, panels / 2);
        var upper = new Vec2[n + 1];
        var lower = new Vec2[n + 1];
        for (int k = 0; k <= n; k++)
        {
            double x = 0.5 * (1 - Math.Cos(Math.PI * k / n));
            double yt = 5 * t * (0.2969 * Math.Sqrt(x) - 0.1260 * x - 0.3516 * x * x
                                 + 0.2843 * x * x * x - 0.1036 * x * x * x * x);
            double yc = 0, dyc = 0;
            if (m > 0 && p > 0)
            {
                if (x < p)
                {
                    yc = m / (p * p) * (2 * p * x - x * x);
                    dyc = 2 * m / (p * p) * (p - x);
                }
                else
                {
                    yc = m / ((1 - p) * (1 - p)) * (1 - 2 * p + 2 * p * x - x * x);
                    dyc = 2 * m / ((1 - p) * (1 - p)) * (p - x);
                }
            }
            double th = Math.Atan(dyc);
            upper[k] = new Vec2(x - yt * Math.Sin(th), yc + yt * Math.Cos(th));
            lower[k] = new Vec2(x + yt * Math.Sin(th), yc - yt * Math.Cos(th));
        }

        var pts = new List<Vec2>(2 * n);
        for (int k = n; k >= 0; k--) pts.Add(lower[k] * chord);  // ЗК → нижня поверхня → ПК
        for (int k = 1; k < n; k++) pts.Add(upper[k] * chord);   // ПК → верхня поверхня
        return new Body2D(name, pts, isLifting: true, chord);
    }

    public static Body2D Cylinder(double diameter, int panels) =>
        Ellipse(diameter, diameter, panels, $"Циліндр D={diameter:G4} м");

    public static Body2D Ellipse(double length, double height, int panels, string? name = null)
    {
        int n = Math.Max(16, panels);
        double a = length / 2, b = height / 2;
        var pts = new Vec2[n];
        for (int k = 0; k < n; k++)
        {
            double phi = -2 * Math.PI * k / n; // за годинниковою стрілкою, від задньої точки
            pts[k] = new Vec2(a + a * Math.Cos(phi), b * Math.Sin(phi));
        }
        return new Body2D(name ?? $"Еліпс {length:G4}×{height:G4} м", pts, isLifting: false, length);
    }

    /// <summary>Осьовий переріз конуса (клин) вершиною назустріч потоку.</summary>
    public static Body2D Cone(double length, double baseDiameter, int panels)
    {
        double h = baseDiameter / 2;
        var pts = new[] { new Vec2(length, 0), new Vec2(length, -h), new Vec2(0, 0), new Vec2(length, h) };
        return new Body2D($"Конус L={length:G4} м, D={baseDiameter:G4} м", pts, false, length).Resampled(panels);
    }

    public static Body2D Rectangle(double length, double height, int panels)
    {
        double h = height / 2;
        var pts = new[]
        {
            new Vec2(length, 0), new Vec2(length, -h), new Vec2(0, -h),
            new Vec2(0, 0), new Vec2(0, h), new Vec2(length, h),
        };
        return new Body2D($"Прямокутник {length:G4}×{height:G4} м", pts, false, length).Resampled(panels);
    }

    /// <summary>Бічний силует спортивного купе (fastback). Контрольні точки в частках L і H.</summary>
    public static Body2D CarBody(double length, double height, int panels)
    {
        (double x, double y)[] ctrl =
        {
            (1.000, 0.40), (0.985, 0.20), (0.950, 0.07), (0.880, 0.02), (0.700, 0.00),
            (0.300, 0.00), (0.100, 0.02), (0.030, 0.10), (0.000, 0.25), (0.015, 0.36),
            (0.080, 0.44), (0.250, 0.52), (0.380, 0.60), (0.500, 0.90), (0.600, 0.97),
            (0.700, 0.92), (0.850, 0.68), (0.960, 0.55),
        };
        var cp = ctrl.Select(c => new Vec2(c.x * length, c.y * height)).ToArray();
        var dense = CatmullRomClosed(cp, 24);
        return new Body2D($"Кузов купе {length:G4}×{height:G4} м", dense, false, length).Resampled(panels);
    }

    /// <summary>
    /// Імпорт профілю з текстового файлу (.dat у форматі Selig, .txt, .csv): пари «x y».
    /// Нерозпізнані рядки (заголовок) ігноруються. Нормовані координати (x ≤ ~1) масштабуються до хорди.
    /// </summary>
    /// <summary>Пари чисел «x y» з текстового файлу (роздільники: пробіл, табуляція, кома, крапка з комою).</summary>
    public static List<Vec2> ReadPoints(string path)
    {
        var pts = new List<Vec2>();
        foreach (var raw in File.ReadLines(path))
        {
            var parts = raw.Split(new[] { ' ', '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
                pts.Add(new Vec2(x, y));
        }
        if (pts.Count < 5) throw new InvalidDataException("У файлі знайдено замало точок (потрібно ≥ 5 пар «x y»).");
        return pts;
    }

    /// <summary>Замкнений контур з файлу, вписаний у прямокутник width × height (від (0,0)).</summary>
    public static List<Vec2> FitToBox(IReadOnlyList<Vec2> pts, double width, double height)
    {
        var b = Body2D.ComputeBounds(pts);
        double sx = width / Math.Max(b.MaxX - b.MinX, 1e-12), sy = height / Math.Max(b.MaxY - b.MinY, 1e-12);
        return pts.Select(p => new Vec2((p.X - b.MinX) * sx, (p.Y - b.MinY) * sy)).ToList();
    }

    /// <summary>Бічний силует авто з файлу контуру, масштабований до довжини L і висоти H.</summary>
    public static Body2D CarFromFile(string path, double length, double height, int panels) =>
        new Body2D($"Кузов ({Path.GetFileNameWithoutExtension(path)}) {length:G4}×{height:G4} м",
                   FitToBox(ReadPoints(path), length, height), false, length) { SourceInfo = path }.Resampled(panels);

    public static Body2D FromPointFile(string path, double chord, bool lifting, int panels)
    {
        var pts = ReadPoints(path);

        var b = Body2D.ComputeBounds(pts);
        double len = b.MaxX - b.MinX;
        double scale = len <= 1.05 ? chord / len : 1.0; // нормований профіль → до заданої хорди
        pts = pts.Select(p => new Vec2((p.X - b.MinX) * scale, p.Y * scale)).ToList();

        // закриваємо малий зазор задньої кромки (Selig: перша і остання точки біля ЗК)
        double gap = (pts[0] - pts[^1]).Length;
        if (gap > 0 && gap < 0.02 * len * scale)
        {
            var mid = Vec2.Lerp(pts[0], pts[^1], 0.5);
            pts[0] = mid;
            pts[^1] = mid;
        }
        string name = Path.GetFileNameWithoutExtension(path);
        return new Body2D(name, pts, lifting, len * scale) { SourceInfo = path }.Resampled(panels);
    }

    /// <summary>Замкнений центростремальний сплайн Кетмелла–Рома.</summary>
    public static List<Vec2> CatmullRomClosed(IReadOnlyList<Vec2> cp, int samplesPerSegment)
    {
        int n = cp.Count;
        var result = new List<Vec2>(n * samplesPerSegment);
        for (int i = 0; i < n; i++)
        {
            var p0 = cp[(i - 1 + n) % n];
            var p1 = cp[i];
            var p2 = cp[(i + 1) % n];
            var p3 = cp[(i + 2) % n];
            double t0 = 0;
            double t1 = t0 + Math.Sqrt(Math.Max((p1 - p0).Length, 1e-12));
            double t2 = t1 + Math.Sqrt(Math.Max((p2 - p1).Length, 1e-12));
            double t3 = t2 + Math.Sqrt(Math.Max((p3 - p2).Length, 1e-12));
            for (int k = 0; k < samplesPerSegment; k++)
            {
                double t = t1 + (t2 - t1) * k / samplesPerSegment;
                var a1 = p0 * ((t1 - t) / (t1 - t0)) + p1 * ((t - t0) / (t1 - t0));
                var a2 = p1 * ((t2 - t) / (t2 - t1)) + p2 * ((t - t1) / (t2 - t1));
                var a3 = p2 * ((t3 - t) / (t3 - t2)) + p3 * ((t - t2) / (t3 - t2));
                var b1 = a1 * ((t2 - t) / (t2 - t0)) + a2 * ((t - t0) / (t2 - t0));
                var b2 = a2 * ((t3 - t) / (t3 - t1)) + a3 * ((t - t1) / (t3 - t1));
                result.Add(b1 * ((t2 - t) / (t2 - t1)) + b2 * ((t - t1) / (t2 - t1)));
            }
        }
        return result;
    }
}
