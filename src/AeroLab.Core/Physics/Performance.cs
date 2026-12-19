namespace AeroLab.Core.Physics;

public enum DriveLayout { Rear, Front, AllWheel }

/// <summary>Параметри автомобіля. Аеродинаміка: CL &lt; 0 — притискна сила.</summary>
public sealed record CarParams
{
    public double Mass { get; init; } = 1500;
    public double Cd { get; init; } = 0.30;
    public double FrontalArea { get; init; } = 2.0;
    public double Cl { get; init; } = -0.10;
    /// <summary>Центр тиску кузова в частках бази від передньої осі.</summary>
    public double CenterOfPressure { get; init; } = 0.55;
    public double WingArea { get; init; }
    public double WingCl { get; init; }
    public double WingCd { get; init; }
    /// <summary>Положення антикрила в частках бази від передньої осі (&gt; 1 — за задньою віссю).</summary>
    public double WingPosition { get; init; } = 1.1;
    public double PowerKw { get; init; } = 300;
    public double DrivetrainEfficiency { get; init; } = 0.90;
    public double RollingResistance { get; init; } = 0.012;
    public double TireMu { get; init; } = 1.0;
    public DriveLayout Drive { get; init; } = DriveLayout.Rear;
    public double FrontWeightFraction { get; init; } = 0.45;
    public double Wheelbase { get; init; } = 2.45;
    public double CgHeight { get; init; } = 0.50;
    public double EngineEfficiency { get; init; } = 0.30;
    /// <summary>Теплота згоряння пального, МДж/л (бензин ≈ 32).</summary>
    public double FuelEnergy { get; init; } = 32;
    public double AirDensity { get; init; } = 1.225;
    /// <summary>Множник ефективної маси (обертові частини трансмісії).</summary>
    public double RotatingMassFactor { get; init; } = 1.05;
}

public sealed record CarSpeedPoint(double V, double AeroPowerKw, double RollPowerKw, double EnginePowerKw, double DownforceFront,
                                   double DownforceRear, double LateralG, double FuelL100);

public sealed class CarPerformance
{
    public required double TopSpeed { get; init; }
    public double Time0To100 { get; init; } = double.NaN;
    public double Time0To200 { get; init; } = double.NaN;
    public double QuarterMileTime { get; init; } = double.NaN;
    public double QuarterMileSpeed { get; init; } = double.NaN;
    public required double Braking100To0 { get; init; }
    public required double TractionLimitedUntil { get; init; }
    public required List<CarSpeedPoint> Speeds { get; init; }
    public required List<(double T, double V, double X)> Acceleration { get; init; }
    public required Func<double, double> DragAt { get; init; }
    public required Func<double, double> DownforceAt { get; init; }
    public required List<string> Notes { get; init; }
}

/// <summary>Поздовжня динаміка автомобіля з аеродинамікою: максимальна швидкість, розгін, гальмування, витрата.</summary>
public static class CarDynamics
{
    private const double G = 9.80665;

    public static double Drag(CarParams c, double v) => 0.5 * c.AirDensity * v * v * (c.Cd * c.FrontalArea + c.WingCd * c.WingArea);

    /// <summary>Притискна сила (додатна — притискає) на передню та задню осі.</summary>
    public static (double Front, double Rear) Downforce(CarParams c, double v)
    {
        double q = 0.5 * c.AirDensity * v * v;
        double body = -q * c.Cl * c.FrontalArea, wing = -q * c.WingCl * c.WingArea;
        return (body * (1 - c.CenterOfPressure) + wing * (1 - c.WingPosition), body * c.CenterOfPressure + wing * c.WingPosition);
    }

    private static double Rolling(CarParams c, double v)
    {
        var (f, r) = Downforce(c, v);
        return c.RollingResistance * Math.Max(c.Mass * G + f + r, 0);
    }

    public static CarPerformance Analyze(CarParams c)
    {
        var notes = new List<string>();
        double p = c.PowerKw * 1000 * c.DrivetrainEfficiency;
        double Resist(double v) => Drag(c, v) + Rolling(c, v);

        // ---- максимальна швидкість: P·η = (D + Fr)·V
        double lo = 0.1, hi = 300;
        if (Resist(hi) * hi < p) notes.Add("Потужності вистачає понад 1080 км/год — обмеження швидкості не знайдено.");
        for (int it = 0; it < 80; it++)
        {
            double mid = 0.5 * (lo + hi);
            if (Resist(mid) * mid < p) lo = mid; else hi = mid;
        }
        double vTop = 0.5 * (lo + hi);

        // ---- розгін: обмеження за потужністю й зчепленням з перерозподілом ваги
        double mEff = c.Mass * c.RotatingMassFactor, h = c.CgHeight / c.Wheelbase;
        double Traction(double v, double a)
        {
            var (df, dr) = Downforce(c, v);
            double w = c.Mass * G, transfer = c.Mass * a * h;
            double nf = w * c.FrontWeightFraction - transfer + df, nr = w * (1 - c.FrontWeightFraction) + transfer + dr;
            double n = c.Drive switch
            {
                DriveLayout.Front => Math.Max(nf, 0),
                DriveLayout.Rear => Math.Max(nr, 0),
                _ => Math.Max(nf + nr, 0),
            };
            return c.TireMu * n;
        }
        var acc = new List<(double, double, double)>();
        double t = 0, vel = 0, x = 0, dt = 0.005, tractionUntil = 0;
        double t100 = double.NaN, t200 = double.NaN, tq = double.NaN, vq = double.NaN;
        acc.Add((0, 0, 0));
        while (t < 120 && vel < vTop * 0.995)
        {
            double a = 0, drive = 0;
            for (int k = 0; k < 4; k++)
            {
                double tr = Traction(vel, a);
                double pw = vel > 0.1 ? p / vel : double.PositiveInfinity;
                drive = Math.Min(pw, tr);
                a = (drive - Resist(vel)) / mEff;
            }
            if (drive < p / Math.Max(vel, 0.1) * 0.999) tractionUntil = vel;
            if (a <= 1e-4) break;
            double vn = vel + a * dt;
            x += 0.5 * (vel + vn) * dt;
            t += dt;
            if (double.IsNaN(t100) && vn >= 100 / 3.6) t100 = t;
            if (double.IsNaN(t200) && vn >= 200 / 3.6) t200 = t;
            if (double.IsNaN(tq) && x >= 402.336) { tq = t; vq = vn; }
            vel = vn;
            if (acc.Count == 0 || t - acc[^1].Item1 >= 0.1) acc.Add((t, vel, x));
        }
        notes.Add("Розгін — з ідеальною безступінчастою трансмісією (без перемикань і обмеження обертів): реальний час більший на 10–20 %.");

        // ---- гальмування 100 → 0 км/год (усі колеса, з аеродинамічним опором і притисканням)
        double vb = 100 / 3.6, xb = 0;
        while (vb > 0)
        {
            var (df, dr) = Downforce(c, vb);
            double decel = (c.TireMu * Math.Max(c.Mass * G + df + dr, 0) + Drag(c, vb)) / c.Mass;
            double vn = Math.Max(0, vb - decel * 0.001);
            xb += 0.5 * (vb + vn) * 0.001;
            vb = vn;
        }

        // ---- залежності від швидкості
        var speeds = new List<CarSpeedPoint>();
        double vMax = Math.Max(vTop * 1.05, 30);
        for (int i = 0; i <= 120; i++)
        {
            double v = vMax * i / 120;
            var (df, dr) = Downforce(c, v);
            double pa = Drag(c, v) * v / 1000, pr = Rolling(c, v) * v / 1000;
            double eng = (pa + pr) / c.DrivetrainEfficiency;
            double lat = c.TireMu * Math.Max(c.Mass * G + df + dr, 0) / (c.Mass * G);
            double fuel = v > 1 ? (Drag(c, v) + Rolling(c, v)) * 100_000 / (c.DrivetrainEfficiency * c.EngineEfficiency) / (c.FuelEnergy * 1e6) : double.NaN;
            speeds.Add(new CarSpeedPoint(v, pa, pr, eng, df, dr, lat, fuel));
        }
        if (c.Cl > 0 || c.Cl * c.FrontalArea + c.WingCl * c.WingArea > 0)
            notes.Add("Сумарний CL > 0 — кузов має підйомну силу: на високій швидкості зчеплення падає.");

        return new CarPerformance
        {
            TopSpeed = vTop, Time0To100 = t100, Time0To200 = t200, QuarterMileTime = tq, QuarterMileSpeed = vq,
            Braking100To0 = xb, TractionLimitedUntil = tractionUntil, Speeds = speeds, Acceleration = acc,
            DragAt = v => Drag(c, v), DownforceAt = v => { var (f, r) = Downforce(c, v); return f + r; }, Notes = notes,
        };
    }

    /// <summary>Витрата пального на сталій швидкості, л/100 км.</summary>
    public static double FuelConsumption(CarParams c, double v) =>
        (Drag(c, v) + Rolling(c, v)) * 100_000 / (c.DrivetrainEfficiency * c.EngineEfficiency) / (c.FuelEnergy * 1e6);
}

/// <summary>Параметри літака з параболічною полярою CD = CD0 + CL²/(π·e·λ).</summary>
public sealed record AircraftParams
{
    public double Mass { get; init; } = 1100;
    public double WingArea { get; init; } = 16.2;
    public double AspectRatio { get; init; } = 7.3;
    public double Cd0 { get; init; } = 0.032;
    public double Oswald { get; init; } = 0.75;
    public double ClMax { get; init; } = 1.6;
    public double PowerKw { get; init; } = 120;
    /// <summary>ККД профілю лопатей (втрати на тертя); імпульсні втрати рахуються окремо за діаметром гвинта.</summary>
    public double PropEfficiency { get; init; } = 0.85;
    public double PropDiameter { get; init; } = 1.9;
    public double Altitude { get; init; }
}

public sealed record AircraftSpeedPoint(double V, double PowerRequiredKw, double PowerAvailableKw, double ClimbRate, double Drag, double SinkRate);

public sealed class AircraftPerformance
{
    public required double StallSpeed { get; init; }
    public required double MinDragSpeed { get; init; }
    public required double MinPowerSpeed { get; init; }
    public required double MaxLiftToDrag { get; init; }
    public required double MinSinkRate { get; init; }
    public required double MaxClimbRate { get; init; }
    public required double BestClimbSpeed { get; init; }
    public required double MaxSpeed { get; init; }
    public required double ServiceCeiling { get; init; }
    public required double GlideRangePerKm { get; init; }
    public required double Density { get; init; }
    public required List<AircraftSpeedPoint> Speeds { get; init; }
    public required List<string> Notes { get; init; }
}

/// <summary>Льотні характеристики гвинтового літака (метод потужностей).</summary>
public static class FlightPerformance
{
    private const double G = 9.80665;

    /// <summary>Падіння потужності поршневого двигуна з висотою (Гагг–Феррар): P/P₀ = 1.132σ − 0.132.</summary>
    public static double PowerLapse(double altitude)
    {
        double sigma = Fluid.Isa(altitude).Density / Fluid.Isa(0).Density;
        return Math.Max(1.132 * sigma - 0.132, 0);
    }

    public static AircraftPerformance Analyze(AircraftParams a)
    {
        var notes = new List<string>();
        var (core, speeds) = Core(a, true);
        // практична стеля: найбільша висота, де максимальна вертикальна швидкість ≥ 0.5 м/с
        double ceiling;
        if (core.maxRc < 0.5) { ceiling = a.Altitude; notes.Add("На заданій висоті набір неможливий (ВШ < 0.5 м/с)."); }
        else
        {
            double lo = a.Altitude, hi = 20000;
            if (Core(a with { Altitude = hi }, false).core.maxRc >= 0.5) ceiling = hi;
            else
            {
                for (int it = 0; it < 40; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (Core(a with { Altitude = mid }, false).core.maxRc >= 0.5) lo = mid; else hi = mid;
                }
                ceiling = 0.5 * (lo + hi);
            }
        }
        if (core.vMax <= core.vStall) notes.Add("Потужності не вистачає для горизонтального польоту вище швидкості звалювання.");
        double ld = core.ldMax;
        return new AircraftPerformance
        {
            StallSpeed = core.vStall, MinDragSpeed = core.vMd, MinPowerSpeed = core.vMp, MaxLiftToDrag = ld,
            MinSinkRate = core.wMin, MaxClimbRate = core.maxRc, BestClimbSpeed = core.vY, MaxSpeed = core.vMax,
            ServiceCeiling = ceiling, GlideRangePerKm = ld, Density = core.rho, Speeds = speeds, Notes = notes,
        };
    }

    private static ((double vStall, double vMd, double vMp, double ldMax, double wMin, double maxRc, double vY, double vMax, double rho) core,
        List<AircraftSpeedPoint> speeds) Core(AircraftParams a, bool series)
    {
        double rho = Fluid.Isa(a.Altitude).Density, W = a.Mass * G, S = a.WingArea;
        double k = 1 / (Math.PI * a.Oswald * a.AspectRatio);
        double vStall = Math.Sqrt(2 * W / (rho * S * a.ClMax));
        double vMd = Math.Sqrt(2 * W / (rho * S)) * Math.Pow(k / a.Cd0, 0.25);
        double vMp = vMd / Math.Pow(3, 0.25);
        double ldMax = 1 / (2 * Math.Sqrt(k * a.Cd0));
        double Drag(double v)
        {
            double q = 0.5 * rho * v * v, cl = W / (q * S);
            return q * S * (a.Cd0 + k * cl * cl);
        }
        double pShaft = a.PowerKw * 1000 * a.PropEfficiency * PowerLapse(a.Altitude);
        double disk = Math.PI * a.PropDiameter * a.PropDiameter / 4;
        // теорія імпульсу (диск): P' = T·(V + vi), T = 2ρA(V + vi)·vi → корисна потужність T·V
        double PAvail(double v)
        {
            if (pShaft <= 0) return 0;
            double lo = 0, hi = 400;
            for (int it = 0; it < 60; it++)
            {
                double vi = 0.5 * (lo + hi);
                if (2 * rho * disk * (v + vi) * (v + vi) * vi < pShaft) lo = vi; else hi = vi;
            }
            double vI = 0.5 * (lo + hi);
            return pShaft / (v + vI) * v;
        }
        double Rc(double v) => (PAvail(v) - Drag(v) * v) / W;
        double vLow = Math.Max(vStall, 1e-3), vHigh = Math.Max(vLow * 8, 200);
        // максимальна ВШ — золотий перетин
        double x0 = vLow, x1 = vHigh;
        const double r = 0.6180339887498949;
        for (int it = 0; it < 80; it++)
        {
            double c1 = x1 - r * (x1 - x0), c2 = x0 + r * (x1 - x0);
            if (Rc(c1) > Rc(c2)) x1 = c2; else x0 = c1;
        }
        double vY = 0.5 * (x0 + x1), maxRc = Rc(vY);
        // максимальна швидкість: корінь Pa = Pr праворуч від vY
        double vMax = vLow;
        if (maxRc > 0)
        {
            double lo = vY, hi = vHigh;
            for (int it = 0; it < 80; it++)
            {
                double mid = 0.5 * (lo + hi);
                if (Rc(mid) > 0) lo = mid; else hi = mid;
            }
            vMax = 0.5 * (lo + hi);
        }
        double wMin = Drag(Math.Max(vMp, vStall)) * Math.Max(vMp, vStall) / W;
        var list = new List<AircraftSpeedPoint>();
        if (series)
        {
            double v0 = vStall * 0.95, v1 = Math.Max(vMax * 1.15, vMd * 2);
            for (int i = 0; i <= 120; i++)
            {
                double v = v0 + (v1 - v0) * i / 120;
                double d = Drag(v);
                list.Add(new AircraftSpeedPoint(v, d * v / 1000, PAvail(v) / 1000, Rc(v), d, d * v / W));
            }
        }
        return ((vStall, vMd, vMp, ldMax, wMin, maxRc, vY, vMax, rho), list);
    }
}
