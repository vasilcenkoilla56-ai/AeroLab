using AeroLab.Core.Geometry;

namespace AeroLab.Core.Solvers;

/// <summary>
/// Ротор у 3D-трубі: геометрія, режим роботи (V, об/хв) і таблиця профілю — та сама, що й для BEMT,
/// щоб різниця результатів показувала саме внесок розв'язаного потоку (сліду, кінцевих вихорів, закрутки).
/// Вісь ротора — X (за потоком), центр диска — початок координат.
/// </summary>
public sealed record RotorTunnelSpec(RotorGeometry Rotor, BladeAirfoils Airfoils, double Velocity, double Rpm, double Density)
{
    public double Omega => Rpm * 2 * Math.PI / 60;
    public double HubRadius => Math.Clamp(Rotor.HubDiameter / 2, 0.01 * Rotor.Radius, 0.6 * Rotor.Radius);
    public bool IsPropeller => Rotor.Mode == RotorMode.Propeller;

    /// <summary>Межі труби в координатах ротора: 1.5D перед диском, 3.5D за ним, переріз 3.2D × 3.2D (блокаж ≈ 8 %).</summary>
    public (Vec3 Min, Vec3 Max) Domain()
    {
        double d = Rotor.Diameter;
        return (new Vec3(-1.5 * d, -1.6 * d, -1.6 * d), new Vec3(3.5 * d, 1.6 * d, 1.6 * d));
    }

    /// <summary>
    /// Швидкість потоку в решітці: кінець лопаті проходить ≤ 0.5 клітинки за крок, а швидкість струменя за гвинтом
    /// (з імпульсної теорії за оцінкою тяги) лишається ≤ 0.16 — інакше стисливість решітки спотворює потік.
    /// </summary>
    public double ChooseULattice(double thrustEstimate)
    {
        double tip = Math.Max(Omega * Rotor.Radius, 1e-9);
        double u = Math.Min(0.08, 0.5 * Velocity / tip);
        if (IsPropeller && thrustEstimate > 0 && Velocity > 0)
        {
            double area = Math.PI * Rotor.Radius * Rotor.Radius;
            double far = Math.Sqrt(1 + 2 * thrustEstimate / (Density * area * Velocity * Velocity));
            u = Math.Min(u, 0.16 / far);
        }
        return u;
    }

    /// <summary>Частка перерізу труби, яку займає диск ротора.</summary>
    public double BlockageRatio
    {
        get
        {
            var (mn, mx) = Domain();
            return Math.PI * Rotor.Radius * Rotor.Radius / ((mx.Y - mn.Y) * (mx.Z - mn.Z));
        }
    }

    /// <summary>
    /// Поправка на блокаж труби: швидкість вільного потоку, за якої ротор мав би ту саму тягу й ту саму швидкість у диску,
    /// що й у трубі (імпульсна теорія диска в каналі: Garrett &amp; Cummins 2007, Bahaj et al. 2007). Для вітряка в трубі
    /// стінки проганяють через диск більше повітря (V' &gt; V), для гвинта — навпаки (V' &lt; V, як поправка Глауерта).
    /// thrust — сила потоку на ротор уздовж +X, Н (вітряк: +, гвинт: −).
    /// </summary>
    public double FreeStreamVelocity(double thrust)
    {
        double v = Velocity, b = BlockageRatio;
        if (v <= 0 || !double.IsFinite(thrust)) return v;
        var (mn, mx) = Domain();
        double t = thrust / (Density * v * v * (mx.Y - mn.Y) * (mx.Z - mn.Z)); // нормовано на ρV²C, V = 1
        if (Math.Abs(t) < 1e-9) return v;
        // u1 — швидкість у сліді, u2 — в обхідному потоці, uT — у диску (усе в частках V)
        double Residual(double u1, out double uT)
        {
            uT = double.NaN;
            double u2sq = u1 * u1 + 2 * t / b;
            if (u2sq <= 0) return double.NaN;
            double u2 = Math.Sqrt(u2sq);
            uT = u1 * (u2 - 1) / (b * (u2 - u1));
            double a1 = b * uT / u1;
            return a1 * u1 * u1 + (1 - a1) * u2 * u2 - 1 - (0.5 * u2 * u2 - 0.5 - t);
        }
        // фізичний інтервал: слід і обхідний потік по різні боки від V (u2 ≥ 0); на межах нев'язка має різні знаки
        double lo, hi;
        if (t > 0) { lo = Math.Sqrt(Math.Max(0, 1 - 2 * t / b)) + 1e-9; hi = 1 - 1e-9; }
        else { lo = Math.Max(1, Math.Sqrt(-2 * t / b)) + 1e-9; hi = Math.Sqrt(1 - 2 * t / b) - 1e-9; }
        if (lo >= hi) return v;
        double flo = Residual(lo, out _);
        if (!double.IsFinite(flo)) return v;
        double uTs = double.NaN;
        for (int it = 0; it < 200; it++)
        {
            double mid = 0.5 * (lo + hi);
            double fm = Residual(mid, out uTs);
            if (!double.IsFinite(fm)) return v;
            if (Math.Sign(fm) == Math.Sign(flo)) { lo = mid; flo = fm; } else hi = mid;
            if (hi - lo < 1e-12) break;
        }
        if (!double.IsFinite(uTs) || uTs <= 0) return v;
        // вільний потік: T = 2ρA·uT·(V' − uT)
        return v * (uTs + t / (2 * b * uTs));
    }

    /// <summary>Гондола (обтічник втулки + циліндр + звуження) у координатах ротора — тверде тіло в трубі.</summary>
    public Mesh3D Nacelle()
    {
        double rh = HubRadius, d = Rotor.Diameter;
        var prof = new List<Vec2>();
        for (int k = 0; k <= 12; k++)
        {
            double phi = Math.PI / 2 * k / 12;
            prof.Add(new Vec2(-1.5 * rh * Math.Cos(phi), rh * Math.Sin(phi)));
        }
        double end = 0.8 * d;
        prof.Add(new Vec2(end, rh));
        prof.Add(new Vec2(end + 3 * rh, 0.25 * rh));
        return MeshBuilder.RevolveProfile(prof, 32, "гондола");
    }
}

public readonly record struct RotorSample(long Iteration, double Thrust, double Torque);

/// <summary>
/// Модель «лопать — лінія сил» (actuator line, Sørensen &amp; Shen 2002) у решітці LBM. Кожна лопать — ряд точок по радіусу;
/// у кожній точці береться швидкість потоку, з таблиці профілю — cl і cd, а сила лопаті з протилежним знаком
/// розмазується гауссовим ядром (ширина ε = 2 клітинки) на сусідні комірки й входить у зіткнення як об'ємна сила (схема Гуо).
/// Сил тут не вигадано: тяга й момент — наслідок поля швидкостей, яке ротор сам собі навів (слід, закрутка, кінцеві вихори).
/// Лопаті обертаються навколо +X у напрямку e_θ = (0, −sin θ, cos θ).
/// </summary>
public sealed class ActuatorLine
{
    public const float Epsilon = 2f;
    public const int TableSize = 721; // α від −180° до 180° через 0.5°
    private const float CutRadius = 3f;

    private readonly object _lock = new();
    private readonly List<RotorSample> _history = new();
    private double[] _lastLoad;

    public RotorTunnelSpec Spec { get; }
    public int Blades { get; }
    public int PointsPerBlade { get; }
    public int Count => Blades * PointsPerBlade;
    /// <summary>Радіус, хорда (клітинки), кут установки (рад) і крок по радіусу (клітинки) точок лопаті.</summary>
    public float[] R { get; }
    public float[] Chord { get; }
    public float[] Beta { get; }
    public float[] Dr { get; }
    public double RootRadius { get; }
    public double TipRadius { get; }
    /// <summary>+1 — гвинт (α = β − φ), −1 — вітряк (α = φ − β).</summary>
    public float Sign { get; }
    /// <summary>Кутова швидкість, рад на крок решітки.</summary>
    public double OmegaLattice { get; }
    /// <summary>Центр диска в координатах решітки.</summary>
    public Vec3 Center { get; }
    /// <summary>Таблиці cl, cd для кожної точки лопаті: [k·TableSize + m] (профіль і Re перерізу на радіусі точки).</summary>
    public float[] TableCl { get; }
    public float[] TableCd { get; }
    /// <summary>Кутовий зсув точок лопаті від стріловидності, рад (назад — проти обертання, від'ємний).</summary>
    public float[] Phase { get; }

    /// <summary>Підобласть решітки, де діє об'ємна сила (диск ± 3ε).</summary>
    public int BoxX0 { get; }
    public int BoxY0 { get; }
    public int BoxZ0 { get; }
    public int BoxNx { get; }
    public int BoxNy { get; }
    public int BoxNz { get; }
    public int BoxCells => BoxNx * BoxNy * BoxNz;

    /// <summary>Перерахунок у фізичні одиниці: сила решітки → Н, клітинка → м.</summary>
    public double ForceToNewton { get; }
    public double CellSize { get; }

    /// <summary>Розрахунок на процесорі: сили в точках (fx, fy, fz, f_θ), положення точок і поле сил у підобласті.</summary>
    public float[] PointForce { get; }
    public float[] PointPos { get; }
    public float[] BoxForce => _box ??= new float[3 * BoxCells];
    private float[]? _box;

    public ActuatorLine(RotorTunnelSpec spec, double cellsPerMeter, Vec3 center, double uLattice, int nx, int ny, int nz)
    {
        Spec = spec;
        var g = spec.Rotor;
        Blades = Math.Max(1, g.Blades);
        Sign = spec.IsPropeller ? 1f : -1f;
        Center = center;
        CellSize = 1 / cellsPerMeter;
        double dt = uLattice * CellSize / Math.Max(spec.Velocity, 1e-9);
        OmegaLattice = spec.Omega * dt;
        double velScale = spec.Velocity / uLattice;
        ForceToNewton = spec.Density * velScale * velScale * CellSize * CellSize;

        double rh = spec.HubRadius, rt = g.Radius;
        RootRadius = rh * cellsPerMeter;
        TipRadius = rt * cellsPerMeter;
        // точки через ≈ 0.5 клітинки: лінія сил гладка при ε = 2
        int n = Math.Clamp((int)Math.Ceiling((TipRadius - RootRadius) / 0.5), 16, 160);
        PointsPerBlade = n;
        double drM = (rt - rh) / n;
        var radii = Enumerable.Range(0, n).Select(k => rh + (k + 0.5) * drM).ToArray();
        var st = Bemt.Stations(g, spec.Airfoils, radii);
        R = st.Select(s => (float)(s.R * cellsPerMeter)).ToArray();
        Chord = st.Select(s => (float)(s.Chord * cellsPerMeter)).ToArray();
        Beta = st.Select(s => (float)(s.BetaDeg * Math.PI / 180)).ToArray();
        Dr = Enumerable.Repeat((float)(drM * cellsPerMeter), n).ToArray();
        Phase = radii.Select(r => (float)(-g.SweepAt(r) / r)).ToArray();
        _lastLoad = new double[n];

        TableCl = new float[n * TableSize];
        TableCd = new float[n * TableSize];
        Parallel.For(0, n, k =>
        {
            for (int m = 0; m < TableSize; m++)
            {
                var (cl, cd) = spec.Airfoils.Lookup(radii[k], -180 + 0.5 * m);
                TableCl[k * TableSize + m] = (float)cl;
                TableCd[k * TableSize + m] = (float)cd;
            }
        });

        double reach = CutRadius * Epsilon + 1;
        BoxX0 = Math.Max(1, (int)Math.Floor(center.X - reach));
        BoxY0 = Math.Max(1, (int)Math.Floor(center.Y - TipRadius - reach));
        BoxZ0 = Math.Max(1, (int)Math.Floor(center.Z - TipRadius - reach));
        BoxNx = Math.Min(nx - 2, (int)Math.Ceiling(center.X + reach)) - BoxX0 + 1;
        BoxNy = Math.Min(ny - 2, (int)Math.Ceiling(center.Y + TipRadius + reach)) - BoxY0 + 1;
        BoxNz = Math.Min(nz - 2, (int)Math.Ceiling(center.Z + TipRadius + reach)) - BoxZ0 + 1;
        PointForce = new float[4 * Count];
        PointPos = new float[3 * Count];
    }

    /// <summary>Кут повороту лопаті 0 на кроці it (рад).</summary>
    public double Theta(long it) => OmegaLattice * it % (2 * Math.PI);
    public double Revolutions(long it) => OmegaLattice * it / (2 * Math.PI);

    /// <summary>Номер комірки підобласті або −1.</summary>
    public int BoxIndex(int i, int j, int k)
    {
        int bi = i - BoxX0, bj = j - BoxY0, bk = k - BoxZ0;
        if (bi < 0 || bj < 0 || bk < 0 || bi >= BoxNx || bj >= BoxNy || bk >= BoxNz) return -1;
        return (bk * BoxNy + bj) * BoxNx + bi;
    }

    /// <summary>cl, cd точки k з рівномірної таблиці (так само рахує шейдер відеокарти).</summary>
    public (float Cl, float Cd) Coefficients(int k, float alphaDeg)
    {
        float a = alphaDeg - 360f * MathF.Floor((alphaDeg + 180f) / 360f);
        float x = (a + 180f) * 2f;
        int m = Math.Clamp((int)MathF.Floor(x), 0, TableSize - 2) + k * TableSize;
        float t = x - (m - k * TableSize);
        return (TableCl[m] + t * (TableCl[m + 1] - TableCl[m]), TableCd[m] + t * (TableCd[m + 1] - TableCd[m]));
    }

    /// <summary>
    /// Сила, з якою точка лопаті діє на потік (на одиницю густини решітки): осьова й колова складові та циркуляція Γ.
    /// ua — осьова швидкість, ut — колова швидкість набігання (Ωr мінус закрутка потоку), dw — поправка скосу
    /// фільтрованої несучої лінії (додатна — проти підйомної сили).
    /// </summary>
    public (float Fa, float Ft, float Gamma) PointLoad(int k, float ua, float ut, float dw)
    {
        float phi0 = MathF.Atan2(ua, ut);
        ua += Sign * dw * MathF.Cos(phi0);
        ut -= Sign * dw * MathF.Sin(phi0);
        float phi = MathF.Atan2(ua, ut);
        float alpha = Sign * (Beta[k] - phi) * 57.29578f;
        var (cl, cd) = Coefficients(k, alpha);
        float w2 = ua * ua + ut * ut;
        float lift = 0.5f * w2 * Chord[k] * cl, drag = 0.5f * w2 * Chord[k] * cd;
        float cp = MathF.Cos(phi), sp = MathF.Sin(phi);
        return ((Sign * lift * cp - drag * sp) * Dr[k], (Sign * lift * sp + drag * cp) * Dr[k], 0.5f * MathF.Sqrt(w2) * Chord[k] * cl);
    }

    /// <summary>
    /// Поправка фільтрованої несучої лінії (Martínez-Tossas &amp; Meneveau, JFM 2019): гауссове ядро ширини ε розмазує
    /// вихори, що сходять з лопаті (особливо кінцевий), і недооцінює скіс потоку. Бракуючий скіс
    /// Δw(r) = (1/4π)·Σ γⱼ·[exp(−d²/ε²) − exp(−d²/ε*²)]/d, d = r − ρⱼ, ε* = min(0.25c, ε) — ядро, що відповідає несучій лінії;
    /// γⱼ — стрибки циркуляції між точками (на корені й кінці — увесь Γ). Релаксація в часі — як у статті.
    /// </summary>
    public void FllcOnCpu()
    {
        int n = PointsPerBlade;
        float e2 = Epsilon * Epsilon;
        for (int b = 0; b < Blades; b++)
        for (int k = 0; k < n; k++)
        {
            float eo = MathF.Min(0.25f * Chord[k], Epsilon), eo2 = eo * eo;
            float sum = 0;
            for (int j = 0; j <= n; j++)
            {
                float gj = (j < n ? Gamma[b * n + j] : 0f) - (j > 0 ? Gamma[b * n + j - 1] : 0f);
                float rho = j == 0 ? (float)RootRadius : j == n ? (float)TipRadius : 0.5f * (R[j - 1] + R[j]);
                float d = R[k] - rho, d2 = d * d;
                sum += gj * (MathF.Exp(-d2 / e2) - MathF.Exp(-d2 / eo2)) / d;
            }
            int p = b * n + k;
            Dw[p] = (1 - FllcRelax) * Dw[p] + FllcRelax * sum * 0.07957747f; // 1/(4π)
        }
    }

    public const float FllcRelax = 0.2f;
    /// <summary>Поправка скосу в точках (решіткова швидкість) і циркуляція на останньому кроці (процесор).</summary>
    public float[] Dw { get; private set; } = Array.Empty<float>();
    public float[] Gamma { get; private set; } = Array.Empty<float>();

    /// <summary>Крок на процесорі: сили в точках за поточним полем (sample — швидкість у точці решітки).</summary>
    public void ComputeOnCpu(long it, Func<float, float, float, (float U, float V, float W)> sample)
    {
        if (Dw.Length != Count) { Dw = new float[Count]; Gamma = new float[Count]; }
        float th0 = (float)Theta(it);
        float om = (float)OmegaLattice;
        for (int b = 0; b < Blades; b++)
        {
            float thb = th0 + 6.2831853f * b / Blades;
            for (int k = 0; k < PointsPerBlade; k++)
            {
                float th = thb + Phase[k];
                float ct = MathF.Cos(th), st = MathF.Sin(th);
                int p = b * PointsPerBlade + k;
                float px = (float)Center.X, py = (float)Center.Y + R[k] * ct, pz = (float)Center.Z + R[k] * st;
                var (ux, uy, uz) = sample(px, py, pz);
                float ut = om * R[k] - (-uy * st + uz * ct);
                var (fa, ft, gamma) = PointLoad(k, ux, ut, Dw[p]);
                Gamma[p] = gamma;
                PointForce[4 * p] = fa;
                PointForce[4 * p + 1] = -ft * st;
                PointForce[4 * p + 2] = ft * ct;
                PointForce[4 * p + 3] = ft;
                PointPos[3 * p] = px;
                PointPos[3 * p + 1] = py;
                PointPos[3 * p + 2] = pz;
            }
        }
    }

    /// <summary>Розмазування сил точок гауссовим ядром у підобласть (на процесорі).</summary>
    public void SpreadOnCpu()
    {
        var box = BoxForce;
        Array.Clear(box);
        float e2 = Epsilon * Epsilon, cut2 = CutRadius * CutRadius * e2;
        float norm = 1f / (Epsilon * Epsilon * Epsilon * 5.5683278f); // 1/(ε³ π^{3/2})
        int reach = (int)MathF.Ceiling(CutRadius * Epsilon) + 1;
        for (int p = 0; p < Count; p++)
        {
            float px = PointPos[3 * p], py = PointPos[3 * p + 1], pz = PointPos[3 * p + 2];
            float fx = PointForce[4 * p], fy = PointForce[4 * p + 1], fz = PointForce[4 * p + 2];
            int ci = (int)MathF.Floor(px), cj = (int)MathF.Floor(py), ck = (int)MathF.Floor(pz);
            for (int k = Math.Max(BoxZ0, ck - reach); k <= Math.Min(BoxZ0 + BoxNz - 1, ck + reach); k++)
            for (int j = Math.Max(BoxY0, cj - reach); j <= Math.Min(BoxY0 + BoxNy - 1, cj + reach); j++)
            for (int i = Math.Max(BoxX0, ci - reach); i <= Math.Min(BoxX0 + BoxNx - 1, ci + reach); i++)
            {
                float dx = i + 0.5f - px, dy = j + 0.5f - py, dz = k + 0.5f - pz;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 >= cut2) continue;
                float w = MathF.Exp(-d2 / e2) * norm;
                int id = 3 * (((k - BoxZ0) * BoxNy + (j - BoxY0)) * BoxNx + (i - BoxX0));
                box[id] += w * fx;
                box[id + 1] += w * fy;
                box[id + 2] += w * fz;
            }
        }
    }

    /// <summary>Запис тяги й моменту ротора (сили точок у форматі fx, fy, fz, f_θ).</summary>
    public void Record(long it, ReadOnlySpan<float> pts)
    {
        double t = 0, q = 0;
        var load = new double[PointsPerBlade];
        for (int b = 0; b < Blades; b++)
        for (int k = 0; k < PointsPerBlade; k++)
        {
            int p = b * PointsPerBlade + k;
            t += pts[4 * p];
            q += pts[4 * p + 3] * (double)R[k];
            load[k] += pts[4 * p] / Dr[k];
        }
        double f = Sign * ForceToNewton;
        for (int k = 0; k < load.Length; k++) load[k] *= f / CellSize;
        lock (_lock)
        {
            _history.Add(new RotorSample(it, f * t, f * q * CellSize));
            _lastLoad = load;
        }
    }

    public IReadOnlyList<RotorSample> History { get { lock (_lock) return _history.ToArray(); } }

    /// <summary>Навантаження dT/dr (усі лопаті, Н/м) у точках лопаті за останнім записом.</summary>
    public double[] LastLoad { get { lock (_lock) return (double[])_lastLoad.Clone(); } }

    /// <summary>Середні тяга (Н) і момент (Н·м) за останню чверть історії.</summary>
    public (double Thrust, double Torque) Averaged()
    {
        lock (_lock)
        {
            if (_history.Count == 0) return (double.NaN, double.NaN);
            int from = Math.Max(0, _history.Count - Math.Max(1, _history.Count / 4));
            double t = 0, q = 0;
            for (int i = from; i < _history.Count; i++) { t += _history[i].Thrust; q += _history[i].Torque; }
            int c = _history.Count - from;
            return (t / c, q / c);
        }
    }

    /// <summary>
    /// Режим роботи в тих самих величинах, що й BEMT (для гвинта T, Q, P, η, CT, CP, J; для вітряка P, Cp, CT, λ).
    /// blockageCorrected — віднесено до еквівалентної швидкості вільного потоку V' (поправка на стінки труби).
    /// </summary>
    public RotorPoint Result(bool blockageCorrected = false)
    {
        var (thrust, torque) = Averaged();
        double v = Spec.Velocity;
        // сила потоку на ротор уздовж +X: гвинт тягне проти потоку, вітряк зноситься за потоком
        if (blockageCorrected && double.IsFinite(thrust)) v = Spec.FreeStreamVelocity(-Sign * thrust);
        return MakePoint(v, thrust, torque);
    }

    private RotorPoint MakePoint(double v, double thrust, double torque)
    {
        var g = Spec.Rotor;
        double rho = Spec.Density, omega = Spec.Omega, n = Spec.Rpm / 60, d = g.Diameter;
        double power = torque * omega;
        if (Spec.IsPropeller)
        {
            double eta = power > 1e-9 && v > 0 ? thrust * v / power : 0;
            return new RotorPoint(v, Spec.Rpm, thrust, torque, power, eta,
                                  thrust / (rho * n * n * Math.Pow(d, 4)), power / (rho * n * n * n * Math.Pow(d, 5)), v / (n * d));
        }
        double area = Math.PI * g.Radius * g.Radius, qv = 0.5 * rho * v * v;
        double cp = power / (qv * v * area);
        return new RotorPoint(v, Spec.Rpm, thrust, torque, power, cp, thrust / (qv * area), cp, omega * g.Radius / v);
    }
}
