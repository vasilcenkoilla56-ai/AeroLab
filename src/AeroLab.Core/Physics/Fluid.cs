namespace AeroLab.Core.Physics;

/// <summary>Властивості середовища.</summary>
public sealed record Fluid(string Name, double Density, double DynamicViscosity, double SpeedOfSound)
{
    /// <summary>Кінематична в'язкість ν = μ/ρ, м²/с.</summary>
    public double KinematicViscosity => DynamicViscosity / Density;

    public static Fluid AirSeaLevel => Isa(0) with { Name = "Повітря (МСА, рівень моря)" };
    public static Fluid Water20C => new("Вода (20 °C)", 998.2, 1.002e-3, 1482.0);

    /// <summary>Міжнародна стандартна атмосфера (0…20 км), в'язкість за Сазерлендом.</summary>
    public static Fluid Isa(double altitudeM)
    {
        const double g = 9.80665, R = 287.053, gamma = 1.4;
        double h = Math.Clamp(altitudeM, 0, 20000);
        double T, p;
        if (h <= 11000)
        {
            T = 288.15 - 0.0065 * h;
            p = 101325.0 * Math.Pow(T / 288.15, g / (R * 0.0065));
        }
        else
        {
            T = 216.65;
            double p11 = 101325.0 * Math.Pow(216.65 / 288.15, g / (R * 0.0065));
            p = p11 * Math.Exp(-g * (h - 11000) / (R * T));
        }
        double rho = p / (R * T);
        double mu = 1.458e-6 * Math.Pow(T, 1.5) / (T + 110.4);
        double a = Math.Sqrt(gamma * R * T);
        return new Fluid($"Повітря (МСА, {h:0} м)", rho, mu, a);
    }
}

public enum FlowRegime { Laminar, Transitional, Turbulent }

/// <summary>Як моделюється перехід ламінарного примежового шару в турбулентний.</summary>
public enum TransitionMode
{
    /// <summary>Вільний перехід за критерієм Мішеля (залежить від Re).</summary>
    Auto,
    /// <summary>Примусово ламінарний шар (перехід лише при ламінарному відриві).</summary>
    Laminar,
    /// <summary>Примусово турбулентний шар від критичної точки («турбулізатор»).</summary>
    Turbulent,
}

/// <summary>Умови набігаючого потоку.</summary>
public sealed record FlowConditions(double Velocity, double AlphaDeg, Fluid Fluid)
{
    public double AlphaRad => AlphaDeg * Math.PI / 180.0;
    public double DynamicPressure => 0.5 * Fluid.Density * Velocity * Velocity;
    public double Mach => Velocity / Fluid.SpeedOfSound;
    public double Reynolds(double length) => Fluid.Density * Velocity * length / Fluid.DynamicViscosity;
}

public static class FlowRegimes
{
    /// <summary>Класифікація зовнішнього обтікання за числом Рейнольдса (за характерною довжиною).</summary>
    public static FlowRegime Classify(double re) =>
        re < 5e5 ? FlowRegime.Laminar : re < 3e6 ? FlowRegime.Transitional : FlowRegime.Turbulent;

    public static string Describe(FlowRegime r) => r switch
    {
        FlowRegime.Laminar => "ламінарний",
        FlowRegime.Transitional => "перехідний",
        _ => "турбулентний",
    };

    public static string DescribeMach(double m) => m switch
    {
        < 0.3 => "нестисливий",
        < 0.7 => "дозвуковий (поправка Прандтля–Глауерта)",
        < 1.0 => "навколозвуковий (хвильовий опір за Локом)",
        < 1.2 => "трансзвуковий (інтерполяція, низька точність)",
        < 5.0 => "надзвуковий (метод місцевого нахилу поверхні)",
        _ => "гіперзвуковий (модифікована теорія Ньютона)",
    };
}
