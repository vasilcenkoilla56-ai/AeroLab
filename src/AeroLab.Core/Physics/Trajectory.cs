using AeroLab.Core.Geometry;

namespace AeroLab.Core.Physics;

public enum ProjectileKind
{
    /// <summary>Сфера / м'яч: CD(Re) + ефект Магнуса від обертання.</summary>
    Sphere,
    /// <summary>Тіло зі сталими площами опору CD·A і підйомної сили CL·A (напр., з аеродинамічного розрахунку).</summary>
    CustomBody,
    /// <summary>Парашутист: вільне падіння, на заданій висоті — розкриття купола.</summary>
    Parachute,
}

/// <summary>Модель опору сфери: кореляція Моррісона (2013) з перенесеною кризою опору.</summary>
public sealed record SphereDragModel(double CriticalReynolds = 2.63e5, double PostCrisisMinCd = 0.0, double ConstantCd = double.NaN)
{
    public static SphereDragModel Smooth => new();

    public double Cd(double re)
    {
        if (double.IsFinite(ConstantCd)) return ConstantCd;
        re = Math.Max(re, 1e-3);
        double rs = re * 2.63e5 / CriticalReynolds; // криза опору зсувається разом з Re_кр
        double cd = 24 / re + 2.6 * (re / 5) / (1 + Math.Pow(re / 5, 1.52))
                    + 0.411 * Math.Pow(rs / 2.63e5, -7.94) / (1 + Math.Pow(rs / 2.63e5, -8.0))
                    + 0.25 * (rs / 1e6) / (1 + rs / 1e6);
        return Math.Max(cd, re > CriticalReynolds ? PostCrisisMinCd : 0);
    }
}

public sealed record TrajectorySettings
{
    public ProjectileKind Kind { get; init; } = ProjectileKind.Sphere;
    public double Mass { get; init; } = 0.43;
    public double Diameter { get; init; } = 0.22;
    public SphereDragModel Drag { get; init; } = new(1.6e5, 0.2);
    public double SpinRpm { get; init; }
    /// <summary>Вісь обертання (осі застосунку: X — вперед, Y — вгору, Z — праворуч). +Z — нижнє обертання (backspin).</summary>
    public Vec3 SpinAxis { get; init; } = new(0, 0, 1);
    public double Speed { get; init; } = 25;
    public double ElevationDeg { get; init; } = 20;
    public double Height0 { get; init; }
    /// <summary>Вітер (м/с): X — попутний (+) / зустрічний (−), Z — боковий.</summary>
    public Vec3 Wind { get; init; }
    /// <summary>Густина і в'язкість за МСА залежно від висоти (для повітря); інакше — стале середовище.</summary>
    public bool StandardAtmosphere { get; init; } = true;
    public double BaseAltitude { get; init; }
    public Fluid Fluid { get; init; } = Fluid.AirSeaLevel;
    public double CdA { get; init; } = 0.1;
    public double ClA { get; init; }
    public double FreeFallCdA { get; init; } = 0.45;
    public double CanopyArea { get; init; } = 30;
    public double CanopyCd { get; init; } = 1.3;
    public double DeployHeight { get; init; } = 1200;
    public double DeployDuration { get; init; } = 3;
    public double MaxTime { get; init; } = 1800;
}

public sealed record TrajectoryPoint(double T, Vec3 P, Vec3 V, double AccelG, double Reynolds, double Cd);

public sealed class TrajectoryResult
{
    public required List<TrajectoryPoint> Points { get; init; }
    public required List<TrajectoryPoint> Vacuum { get; init; }
    public double Range { get; init; }
    public double Drift { get; init; }
    public double MaxHeight { get; init; }
    public double FlightTime { get; init; }
    public double ImpactSpeed { get; init; }
    public double ImpactAngleDeg { get; init; }
    public double MaxSpeed { get; init; }
    public double TerminalVelocity { get; init; }
    public double MaxAccelG { get; init; }
    public double DeployTime { get; init; } = double.NaN;
    public double VacuumRange { get; init; }
    public double VacuumMaxHeight { get; init; }
    public double LaunchReynolds { get; init; }
    public double LaunchCd { get; init; }
    public double LaunchCl { get; init; }
    public required List<string> Notes { get; init; }
}

/// <summary>Політ тіла в атмосфері: інтегрування рівнянь руху методом Рунге–Кутти 4-го порядку.</summary>
public static class TrajectorySolver
{
    public const double G = 9.80665;

    /// <summary>Коефіцієнт підйомної сили Магнуса за параметром обертання S = ωr/V (Савицький та ін., 2003).</summary>
    public static double MagnusCl(double spinRatio) =>
        spinRatio < 0.1 ? 1.5 * spinRatio : Math.Min(0.09 + 0.6 * spinRatio, 0.4);

    public static TrajectoryResult Simulate(TrajectorySettings s)
    {
        if (s.Mass <= 0) throw new ArgumentException("Маса має бути додатною.");
        var notes = new List<string>();
        double area = Math.PI * s.Diameter * s.Diameter / 4, radius = s.Diameter / 2;
        double omega = s.SpinRpm * 2 * Math.PI / 60;
        var axis = s.SpinAxis.Normalized();
        double deployT = double.NaN;

        (double rho, double mu) Air(double h)
        {
            if (!s.StandardAtmosphere) return (s.Fluid.Density, s.Fluid.DynamicViscosity);
            var f = Fluid.Isa(s.BaseAltitude + Math.Max(h, 0));
            return (f.Density, f.DynamicViscosity);
        }

        double CdAAt(double t)
        {
            if (s.Kind != ProjectileKind.Parachute) return s.CdA;
            double canopy = s.CanopyArea * s.CanopyCd;
            if (double.IsNaN(deployT) || t < deployT) return s.FreeFallCdA;
            double k = Math.Clamp((t - deployT) / Math.Max(s.DeployDuration, 1e-3), 0, 1);
            return s.FreeFallCdA + (canopy - s.FreeFallCdA) * k * k;
        }

        // прискорення та діагностика (Re, CD)
        (Vec3 a, double re, double cd, double cl) Accel(double t, Vec3 p, Vec3 v, bool drag)
        {
            var g = new Vec3(0, -G, 0);
            if (!drag) return (g, 0, 0, 0);
            var vr = v - s.Wind;
            double sp = vr.Length;
            if (sp < 1e-9) return (g, 0, 0, 0);
            var (rho, mu) = Air(p.Y);
            var dir = vr / sp;
            double q = 0.5 * rho * sp * sp;
            if (s.Kind == ProjectileKind.Sphere)
            {
                double re = rho * sp * s.Diameter / mu;
                double cd = s.Drag.Cd(re);
                double cl = omega > 0 ? MagnusCl(omega * radius / sp) : 0;
                var f = dir * (-q * area * cd);
                var side = Vec3.Cross(axis, dir);
                if (cl > 0 && side.Length > 1e-9) f += side.Normalized() * (q * area * cl);
                return (g + f / s.Mass, re, cd, cl);
            }
            double cda = CdAAt(t);
            var force = dir * (-q * cda);
            if (s.Kind == ProjectileKind.CustomBody && s.ClA != 0)
            {
                var up = new Vec3(0, 1, 0) - dir * dir.Y;
                if (up.Length > 1e-9) force += up.Normalized() * (q * s.ClA);
            }
            return (g + force / s.Mass, rho * sp * Math.Sqrt(Math.Max(cda, 1e-9)) / mu, cda, 0);
        }

        double el = s.ElevationDeg * Math.PI / 180;
        var v0 = new Vec3(s.Speed * Math.Cos(el), s.Speed * Math.Sin(el), 0);
        var p0 = new Vec3(0, s.Height0, 0);
        double dt = s.Kind == ProjectileKind.Parachute ? 0.01 : 0.002;

        List<TrajectoryPoint> Run(bool drag, out double maxG)
        {
            var pts = new List<TrajectoryPoint>();
            Vec3 p = p0, v = v0;
            double t = 0;
            maxG = 0;
            int every = Math.Max(1, (int)(0.02 / dt));
            var a0 = Accel(0, p, v, drag);
            pts.Add(new TrajectoryPoint(0, p, v, (a0.a - new Vec3(0, -G, 0)).Length / G, a0.re, a0.cd));
            for (long k = 1; t < s.MaxTime; k++)
            {
                var (k1, _, _, _) = Accel(t, p, v, drag);
                var (k2, _, _, _) = Accel(t + dt / 2, p + v * (dt / 2), v + k1 * (dt / 2), drag);
                var (k3, _, _, _) = Accel(t + dt / 2, p + (v + k1 * (dt / 2)) * (dt / 2), v + k2 * (dt / 2), drag);
                var (k4, _, _, _) = Accel(t + dt, p + (v + k2 * (dt / 2)) * dt, v + k3 * dt, drag);
                var pn = p + (v + (k1 + k2 + k3) * (dt / 6)) * dt;
                var vn = v + (k1 + k2 * 2 + k3 * 2 + k4) * (dt / 6);
                t += dt;
                if (drag && s.Kind == ProjectileKind.Parachute && double.IsNaN(deployT) && pn.Y <= s.DeployHeight) deployT = t;
                var acc = Accel(t, pn, vn, drag);
                double gl = (acc.a - new Vec3(0, -G, 0)).Length / G;
                maxG = Math.Max(maxG, gl);
                if (pn.Y < 0 && v.Y < 0)
                {
                    double f = p.Y / (p.Y - pn.Y);
                    pts.Add(new TrajectoryPoint(t - dt + f * dt, Vec3.Lerp(p, pn, f), Vec3.Lerp(v, vn, f), gl, acc.re, acc.cd));
                    return pts;
                }
                p = pn;
                v = vn;
                if (k % every == 0) pts.Add(new TrajectoryPoint(t, p, v, gl, acc.re, acc.cd));
            }
            notes.Add($"Політ перервано на t = {s.MaxTime:0} с (об'єкт ще не приземлився).");
            return pts;
        }

        var traj = Run(true, out double maxAccel);
        var vac = Run(false, out _);
        var last = traj[^1];
        var lv = vac[^1];
        var launch = Accel(0, p0, v0, true);

        // встановлена швидкість на рівні старту (для поточної конфігурації)
        var (rho0, _) = Air(s.Height0);
        double cdaTerm = s.Kind switch
        {
            ProjectileKind.Sphere => area * launch.cd,
            ProjectileKind.Parachute => s.CanopyArea * s.CanopyCd,
            _ => s.CdA,
        };
        double vTerm = cdaTerm > 0 ? Math.Sqrt(2 * s.Mass * G / (rho0 * cdaTerm)) : double.PositiveInfinity;

        if (s.Kind == ProjectileKind.Sphere)
        {
            if (launch.re > 0.5 * s.Drag.CriticalReynolds && launch.re < 2 * s.Drag.CriticalReynolds && double.IsNaN(s.Drag.ConstantCd))
                notes.Add($"Re = {launch.re:0.##E+0} — поблизу кризи опору (Re_кр ≈ {s.Drag.CriticalReynolds:0.#E+0}): CD різко змінюється зі швидкістю.");
            if (omega > 0) notes.Add($"Параметр обертання S = ωr/V = {omega * radius / s.Speed:0.000}, CL Магнуса = {launch.cl:0.000} (обертання вважається сталим).");
        }
        if (s.Kind == ProjectileKind.Parachute && !double.IsNaN(deployT))
            notes.Add($"Купол розкрито на t = {deployT:0.0} с; пікове перевантаження {maxAccel:0.0} g.");

        double horizontal(TrajectoryPoint p) => Math.Sqrt(p.P.X * p.P.X + p.P.Z * p.P.Z);
        return new TrajectoryResult
        {
            Points = traj,
            Vacuum = vac,
            Range = horizontal(last),
            Drift = last.P.Z,
            MaxHeight = traj.Max(p => p.P.Y),
            FlightTime = last.T,
            ImpactSpeed = last.V.Length,
            ImpactAngleDeg = Math.Atan2(-last.V.Y, Math.Sqrt(last.V.X * last.V.X + last.V.Z * last.V.Z)) * 180 / Math.PI,
            MaxSpeed = traj.Max(p => p.V.Length),
            TerminalVelocity = vTerm,
            MaxAccelG = maxAccel,
            DeployTime = deployT,
            VacuumRange = horizontal(lv),
            VacuumMaxHeight = vac.Max(p => p.P.Y),
            LaunchReynolds = launch.re,
            LaunchCd = launch.cd,
            LaunchCl = launch.cl,
            Notes = notes,
        };
    }
}
