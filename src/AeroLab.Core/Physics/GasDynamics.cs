namespace AeroLab.Core.Physics;

/// <summary>
/// Співвідношення газової динаміки для ідеального газу (γ = 1.4): косий стрибок, течія Прандтля–Маєра,
/// тиск гальмування за прямим стрибком, критичне число Маха, поправка Кармана–Цяня, тертя пластини.
/// </summary>
public static class GasDynamics
{
    public const double Gamma = 1.4;

    /// <summary>Перерахунок відношення тисків p/p∞ у коефіцієнт тиску.</summary>
    public static double CpFromPressureRatio(double pRatio, double mach) => 2 / (Gamma * mach * mach) * (pRatio - 1);

    /// <summary>Коефіцієнт тиску вакууму −2/(γM²).</summary>
    public static double CpVacuum(double mach) => -2 / (Gamma * mach * mach);

    /// <summary>Критичний Cp: місцева швидкість досягає звукової.</summary>
    public static double CpCritical(double mach)
    {
        double g = Gamma, m2 = mach * mach;
        return 2 / (g * m2) * (Math.Pow((2 + (g - 1) * m2) / (g + 1), g / (g - 1)) - 1);
    }

    /// <summary>Поправка стисливості Кармана–Цяня для нестисливого Cp₀.</summary>
    public static double KarmanTsien(double cp0, double mach)
    {
        double m2 = mach * mach, b = Math.Sqrt(Math.Max(1 - m2, 1e-6));
        return cp0 / (b + m2 / (1 + b) * cp0 / 2);
    }

    /// <summary>Критичне число Маха за мінімальним нестисливим Cp поверхні (Карман–Цянь).</summary>
    public static double CriticalMach(double cpMin0)
    {
        if (cpMin0 >= -1e-6) return 1.0;
        double lo = 0.05, hi = 0.999;
        for (int it = 0; it < 60; it++)
        {
            double m = 0.5 * (lo + hi);
            if (KarmanTsien(cpMin0, m) > CpCritical(m)) lo = m; else hi = m;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>Хвильовий опір за законом Лока: 20·(M − Mкр)⁴.</summary>
    public static double LockWaveDrag(double mach, double machCrit) =>
        mach <= machCrit ? 0 : 20 * Math.Pow(mach - machCrit, 4);

    // ---------------------------------------------------------------- Прандтль–Маєр

    /// <summary>Функція Прандтля–Маєра ν(M), рад.</summary>
    public static double PrandtlMeyer(double mach)
    {
        if (mach <= 1) return 0;
        double g = Gamma, k = Math.Sqrt((g + 1) / (g - 1)), m = Math.Sqrt(mach * mach - 1);
        return k * Math.Atan(m / k) - Math.Atan(m);
    }

    public static double PrandtlMeyerMax => Math.PI / 2 * (Math.Sqrt((Gamma + 1) / (Gamma - 1)) - 1);

    /// <summary>Обернена функція Прандтля–Маєра (бісекція в log M).</summary>
    public static double InversePrandtlMeyer(double nu)
    {
        if (nu <= 0) return 1;
        if (nu >= PrandtlMeyerMax) return double.PositiveInfinity;
        double lo = 0, hi = Math.Log(1e4);
        for (int it = 0; it < 80; it++)
        {
            double mid = 0.5 * (lo + hi);
            if (PrandtlMeyer(Math.Exp(mid) + 1) < nu) lo = mid; else hi = mid;
        }
        return Math.Exp(0.5 * (lo + hi)) + 1;
    }

    /// <summary>Відношення статичних тисків при ізоентропічній зміні числа Маха M1 → M2.</summary>
    public static double IsentropicPressureRatio(double m1, double m2)
    {
        double g = Gamma;
        return Math.Pow((1 + (g - 1) / 2 * m1 * m1) / (1 + (g - 1) / 2 * m2 * m2), g / (g - 1));
    }

    // ---------------------------------------------------------------- косий стрибок

    /// <summary>Кут повороту потоку θ за кутом стрибка β (рівняння θ–β–M).</summary>
    public static double DeflectionAngle(double mach, double beta)
    {
        double m2 = mach * mach, s = Math.Sin(beta);
        double num = 2 / Math.Tan(beta) * (m2 * s * s - 1);
        double den = m2 * (Gamma + Math.Cos(2 * beta)) + 2;
        return Math.Atan(num / den);
    }

    /// <summary>Максимальний кут повороту з приєднаним стрибком і відповідний кут стрибка.</summary>
    public static (double ThetaMax, double BetaMax) MaxDeflection(double mach)
    {
        double a = Math.Asin(1 / mach), b = Math.PI / 2;
        const double r = 0.6180339887498949;
        for (int it = 0; it < 80; it++)
        {
            double c = b - r * (b - a), d = a + r * (b - a);
            if (DeflectionAngle(mach, c) > DeflectionAngle(mach, d)) b = d; else a = c;
        }
        double beta = 0.5 * (a + b);
        return (DeflectionAngle(mach, beta), beta);
    }

    /// <summary>Кут слабкого косого стрибка β для кута повороту θ (NaN, якщо стрибок відходить).</summary>
    public static double ShockAngle(double mach, double theta)
    {
        var (tMax, bMax) = MaxDeflection(mach);
        if (theta > tMax) return double.NaN;
        double lo = Math.Asin(1 / mach), hi = bMax;
        for (int it = 0; it < 80; it++)
        {
            double mid = 0.5 * (lo + hi);
            if (DeflectionAngle(mach, mid) < theta) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>Cp за косим стрибком: 4/(γ+1)·(sin²β − 1/M²).</summary>
    public static double CpObliqueShock(double mach, double beta)
    {
        double s = Math.Sin(beta);
        return 4 / (Gamma + 1) * (s * s - 1 / (mach * mach));
    }

    /// <summary>Cp у точці гальмування за прямим стрибком (формула Релея для трубки Піто).</summary>
    public static double CpStagnation(double mach)
    {
        double g = Gamma, m2 = mach * mach;
        if (mach <= 1) return 2 / (g * m2) * (Math.Pow(1 + (g - 1) / 2 * m2, g / (g - 1)) - 1);
        double p02 = Math.Pow((g + 1) * (g + 1) * m2 / (4 * g * m2 - 2 * (g - 1)), g / (g - 1)) * (1 - g + 2 * g * m2) / (g + 1);
        return 2 / (g * m2) * (p02 - 1);
    }

    /// <summary>
    /// Метод місцевого нахилу поверхні для надзвукового потоку: δ &gt; 0 — навітряна сторона (дотичний клин,
    /// за відходу стрибка — модифікований Ньютон), δ ≤ 0 — розширення Прандтля–Маєра від набігаючого потоку.
    /// Тиск обмежено знизу донним тиском ≈ −1/M².
    /// </summary>
    public static double SurfaceCp(double mach, double delta)
    {
        if (delta > 0)
        {
            var (tMax, _) = MaxDeflection(mach);
            if (delta <= tMax) return CpObliqueShock(mach, ShockAngle(mach, delta));
            double cpT = CpObliqueShock(mach, ShockAngle(mach, tMax * 0.9999));
            double cpMax = CpStagnation(mach);
            double s2 = Math.Sin(delta) * Math.Sin(delta), s2t = Math.Sin(tMax) * Math.Sin(tMax);
            return cpT + (cpMax - cpT) * (s2 - s2t) / Math.Max(1 - s2t, 1e-9);
        }
        double nu = PrandtlMeyer(mach) - delta;
        double cp = nu >= PrandtlMeyerMax
            ? CpVacuum(mach)
            : CpFromPressureRatio(IsentropicPressureRatio(mach, InversePrandtlMeyer(nu)), mach);
        return Math.Max(cp, -1 / (mach * mach));
    }

    // ---------------------------------------------------------------- тертя

    /// <summary>
    /// Коефіцієнт тертя плоскої пластини (одна сторона): ламінарний Блазіус, турбулентний Прандтля–Шліхтінга,
    /// змішаний з переходом при Re = 5·10⁵; поправка стисливості (1 + 0.144 M²)^−0.65.
    /// </summary>
    public static double FlatPlateFriction(double re, double mach, TransitionMode mode)
    {
        re = Math.Max(re, 10);
        double lam = 1.328 / Math.Sqrt(re);
        double turb = 0.455 / Math.Pow(Math.Log10(re), 2.58);
        double cf = mode switch
        {
            TransitionMode.Laminar => lam,
            TransitionMode.Turbulent => turb,
            _ => re < 5e5 ? lam : Math.Max(lam, turb - 1700 / re),
        };
        return cf * Math.Pow(1 + 0.144 * mach * mach, -0.65);
    }
}
