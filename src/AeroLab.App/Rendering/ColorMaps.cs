namespace AeroLab.App.Rendering;

/// <summary>Палітри для теплових карт (таблиці з 256 кольорів у форматі ARGB).</summary>
public static class ColorMaps
{
    /// <summary>Послідовна палітра «Turbo» (поліноміальне наближення) — для модуля швидкості.</summary>
    public static readonly int[] Turbo = Build(t =>
    {
        double r = 0.13572138 + t * (4.61539260 + t * (-42.66032258 + t * (132.13108234 + t * (-152.94239396 + t * 59.28637943))));
        double g = 0.09140261 + t * (2.19418839 + t * (4.84296658 + t * (-14.18503333 + t * (4.27729857 + t * 2.82956604))));
        double b = 0.10667330 + t * (12.64194608 + t * (-60.58204836 + t * (110.36276771 + t * (-89.90310912 + t * 27.34824973))));
        return (r, g, b);
    });

    /// <summary>Розбіжна палітра синій–білий–червоний — для Cp і завихореності.</summary>
    public static readonly int[] Diverging = Build(t =>
    {
        (double r, double g, double b) lo = (0.23, 0.30, 0.75), mid = (0.95, 0.95, 0.95), hi = (0.71, 0.02, 0.15);
        if (t < 0.5)
        {
            double k = t / 0.5;
            return (lo.r + (mid.r - lo.r) * k, lo.g + (mid.g - lo.g) * k, lo.b + (mid.b - lo.b) * k);
        }
        double s = (t - 0.5) / 0.5;
        return (mid.r + (hi.r - mid.r) * s, mid.g + (hi.g - mid.g) * s, mid.b + (hi.b - mid.b) * s);
    });

    public static int Lookup(int[] lut, double value, double min, double max)
    {
        double t = max > min ? (value - min) / (max - min) : 0.5;
        int k = (int)(Math.Clamp(t, 0, 1) * (lut.Length - 1) + 0.5);
        return lut[k];
    }

    private static int[] Build(Func<double, (double r, double g, double b)> f)
    {
        var lut = new int[256];
        for (int i = 0; i < 256; i++)
        {
            var (r, g, b) = f(i / 255.0);
            lut[i] = Color.FromArgb(255, C(r), C(g), C(b)).ToArgb();
        }
        return lut;
    }

    private static int C(double v) => (int)Math.Clamp(Math.Round(v * 255), 0, 255);
}
