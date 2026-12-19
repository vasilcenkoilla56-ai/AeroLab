using System.Text.Json.Serialization;
using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Solvers;

namespace AeroLab.Core.Results;

/// <summary>Точка розподілу тиску на поверхні (x/c у зв'язаній системі координат тіла).</summary>
public sealed record CpPoint(double X, double Y, double Cp, bool Upper, bool Separated);

public sealed record PolarPoint(double AlphaDeg, double CL, double CD, double CM, double XSepUpper, double XSepLower)
{
    public double LiftToDrag => CD > 0 ? CL / CD : double.NaN;
}

public sealed record SpeedPoint(double Velocity, double Reynolds, double Mach, double CL, double CD,
                                double Lift, double Drag, double DragFrontalCoefficient);

public sealed record AnalysisSettings
{
    public TransitionMode Transition { get; init; } = TransitionMode.Auto;
    public bool CompressibilityCorrection { get; init; } = true;
    /// <summary>
    /// 3D-поправки скінченного розмаху: для підйомних тіл — теорія несучої лінії Прандтля,
    /// для поганообтічних — емпіричне «бічне обтікання» зони відриву g = λ/(λ+1.5), λ = розмах/висота.
    /// </summary>
    public bool FiniteSpan { get; init; } = true;
    public double OswaldEfficiency { get; init; } = 0.9;
    /// <summary>
    /// В'язко-нев'язка взаємодія (як у XFOIL): товщина витіснення примежового шару повертається в панельний метод
    /// як видув через поверхню (транспірація), розрахунок повторюється до збіжності. Лише для профілів (з умовою Кутти).
    /// </summary>
    public bool ViscousCoupling { get; init; }
}

/// <summary>Повний результат одного розрахунку (панельний метод + примежовий шар).</summary>
public sealed class AnalysisResult
{
    public required string BodyName { get; init; }
    public required bool Lifting { get; init; }
    public required double Chord { get; init; }
    public required double Span { get; init; }
    public required double FrontalArea { get; init; }
    public required string FluidName { get; init; }
    public required double Density { get; init; }
    public required double Viscosity { get; init; }
    public required double Velocity { get; init; }
    public required double AlphaDeg { get; init; }
    public required double DynamicPressure { get; init; }
    public required double Reynolds { get; init; }
    public required double Mach { get; init; }
    public required FlowRegime Regime { get; init; }
    public required TransitionMode Transition { get; init; }

    // 2D-коефіцієнти (на одиницю розмаху, база — хорда)
    public required double CL { get; init; }
    public required double CLInviscid { get; init; }
    /// <summary>Ітерацій в'язко-нев'язкої взаємодії (0 — без неї).</summary>
    public int ViscousIterations { get; init; }
    public required double CD { get; init; }
    public required double CDFriction { get; init; }
    public required double CDPressure { get; init; }
    public required double CM { get; init; }
    /// <summary>Хвильовий опір (закон Лока / надзвуковий метод), входить у CD.</summary>
    public double CDWave { get; init; }
    /// <summary>Критичне число Маха (Карман–Цянь за мінімальним Cp).</summary>
    public double MachCritical { get; init; } = double.NaN;
    public string CompressibilityModel { get; init; } = "";
    public double LiftToDrag => CD > 0 ? CL / CD : double.NaN;

    // розмірні величини
    public required double LiftPerSpan { get; init; }
    public required double DragPerSpan { get; init; }
    public required double MomentPerSpan { get; init; }
    public required double CL3D { get; init; }
    public required double CD3D { get; init; }
    public required double Lift3D { get; init; }
    public required double Drag3D { get; init; }
    /// <summary>Коефіцієнт опору, віднесений до площі міделя.</summary>
    public required double CDFrontal { get; init; }

    public required double XTransitionUpper { get; init; }
    public required double XTransitionLower { get; init; }
    public required double XSeparationUpper { get; init; }
    public required double XSeparationLower { get; init; }

    public required List<CpPoint> Cp { get; init; }
    public required List<string> Warnings { get; init; }

    [JsonIgnore] public PanelSolution? Solution { get; init; }
    [JsonIgnore] public BoundaryLayerResult? BoundaryLayer { get; init; }
    /// <summary>Тіло у віконній системі (потік вздовж +X), у частках хорди.</summary>
    [JsonIgnore] public Body2D? WindBody { get; init; }
}
