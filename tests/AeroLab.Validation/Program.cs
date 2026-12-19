using System.Diagnostics;
using System.Globalization;
using AeroLab.Core.Geometry;
using AeroLab.Core.Physics;
using AeroLab.Core.Results;
using AeroLab.Core.Solvers;

// Валідація чисельних методів AeroLab на задачах з відомими розв'язками / експериментальними даними.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;
int failed = 0, passed = 0;

void Check(string name, double value, double lo, double hi)
{
    bool ok = double.IsFinite(value) && value >= lo && value <= hi;
    if (ok) passed++; else failed++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name,-58} = {value,10:G5}   очікується [{lo:G4}; {hi:G4}]");
}

var air = Fluid.AirSeaLevel;
double V(double re, double c) => re * air.DynamicViscosity / (air.Density * c);

// 1. Циліндр, потенціальний потік: Cp = 1 − 4 sin²θ
{
    var cyl = ShapeFactory.Cylinder(1.0, 120).NormalizedToChord();
    var sol = PanelSolver.Solve(cyl.Points, kutta: false);
    double maxErr = 0;
    for (int i = 0; i < sol.Count; i++)
    {
        var c = sol.ControlPoints[i] - new Vec2(0.5, 0);
        double th = Math.Atan2(c.Y, c.X);
        maxErr = Math.Max(maxErr, Math.Abs(sol.Cp[i] - (1 - 4 * Math.Sin(th) * Math.Sin(th))));
    }
    Check("Циліндр: max |Cp − точний|", maxErr, 0, 0.02);
    var v = sol.VelocityAt(new Vec2(0.5, 0.6)); // r = 1.2R: точне |V| = 1 + (R/r)² = 1.6944
    Check("Циліндр: |V|/V∞ у полі (r = 1.2R, точне 1.694)", v.Length, 1.68, 1.71);
}

// 2. Профілі NACA, нев'язкий потік
{
    var n0012 = ShapeFactory.Naca4("0012", 1.0, 160);
    var r0 = AeroAnalyzer.Analyze(n0012, new FlowConditions(V(3e6, 1), 0, air));
    Check("NACA 0012, α=0°: CL", r0.CL, -1e-3, 1e-3);
    var r5 = AeroAnalyzer.Analyze(n0012, new FlowConditions(V(3e6, 1), 5, air));
    Check("NACA 0012, α=5°: CL (нев'язкий)", r5.CLInviscid, 0.56, 0.66);
    Check("NACA 0012, α=5°: CM(c/4)", r5.CM, -0.02, 0.02);
    var n2412 = ShapeFactory.Naca4("2412", 1.0, 160);
    var r2 = AeroAnalyzer.Analyze(n2412, new FlowConditions(V(3e6, 1), 0, air));
    Check("NACA 2412, α=0°: CL", r2.CL, 0.2, 0.32);
    Check("NACA 2412, α=0°: CM(c/4)", r2.CM, -0.07, -0.03);
}

// 3. Профільний опір (експеримент NACA 0012, Re = 3·10⁶: CD ≈ 0.006)
{
    var n0012 = ShapeFactory.Naca4("0012", 1.0, 160);
    var r = AeroAnalyzer.Analyze(n0012, new FlowConditions(V(3e6, 1), 0, air));
    Check("NACA 0012, Re=3e6, α=0°: CD", r.CD, 0.004, 0.010);
    Console.WriteLine($"      перехід: верх x/c={r.XTransitionUpper:0.000}, низ x/c={r.XTransitionLower:0.000}");
    var rt = AeroAnalyzer.Analyze(n0012, new FlowConditions(V(3e6, 1), 0, air),
                                  new AnalysisSettings { Transition = TransitionMode.Turbulent });
    Check("NACA 0012, Re=3e6, турбулізований ПШ: CD > вільного", rt.CD - r.CD, 1e-4, 0.01);
    var r4 = AeroAnalyzer.Analyze(ShapeFactory.Naca4("2412", 1.0, 160), new FlowConditions(V(2e6, 1), 4, air));
    Check("NACA 2412, Re=2e6, α=4°: CD (експ. ≈ 0.007)", r4.CD, 0.005, 0.012);
    Check("NACA 2412, Re=2e6, α=4°: CL (експ. ≈ 0.65)", r4.CL, 0.6, 0.78);
}

// 4. Циліндр: криза опору
{
    var cyl = ShapeFactory.Cylinder(1.0, 160);
    var sub = AeroAnalyzer.Analyze(cyl, new FlowConditions(V(1e4, 1), 0, air));
    Check("Циліндр, Re=1e4 (докритичний): CD", sub.CD, 0.8, 1.5);
    var sup = AeroAnalyzer.Analyze(cyl, new FlowConditions(V(2e6, 1), 0, air));
    Check("Циліндр, Re=2e6 (надкритичний): CD", sup.CD, 0.15, 0.7);
}

// 5. Поляра NACA 0012 (Re = 1e6): максимум CL і зрив
{
    var polar = AeroAnalyzer.Polar(ShapeFactory.Naca4("0012", 1, 160), air, V(1e6, 1), 0, 20, 2,
                                   new AnalysisSettings { FiniteSpan = false });
    Console.WriteLine("      α     CL      CD       CM     xsep_up");
    foreach (var p in polar)
        Console.WriteLine($"      {p.AlphaDeg,4:0} {p.CL,7:0.000} {p.CD,8:0.0000} {p.CM,7:0.000} {p.XSepUpper,7:0.00}");
    Check("NACA 0012, Re=1e6: CLmax поляри", polar.Max(p => p.CL), 0.9, 2.0);
}

// 6. Атмосфера
Check("МСА 0 м: ρ", Fluid.Isa(0).Density, 1.224, 1.226);
Check("МСА 11 км: ρ", Fluid.Isa(11000).Density, 0.36, 0.368);

// 7. Імпорт 3D: паралелепіпед 4×1.5×2 м через STL
{
    string tmp = Path.Combine(Path.GetTempPath(), "aerolab_box_test.stl");
    MeshImporter.SaveBinaryStl(Mesh3D.Box(4, 1.5, 2), tmp);
    var mesh = MeshImporter.Load(tmp);
    File.Delete(tmp);
    Check("STL: кількість трикутників", mesh.TriangleCount, 12, 12);
    var s = Silhouette.FromMesh(mesh, 120);
    Check("Силует: площа міделя (очікується 3.0 м²)", s.FrontalArea, 2.9, 3.1);
    Check("Силует: площа бічного контуру (очікується 6.0 м²)", s.Body.Area, 5.7, 6.2);
    Check("Силует: розмах (2.0 м)", s.Body.Span, 1.99, 2.01);
}

// 8. Кузов авто — сума сил скінченна
{
    var car = ShapeFactory.CarBody(4.5, 1.3, 180).WithSpan(1.9);
    var r = AeroAnalyzer.Analyze(car, new FlowConditions(30, 0, air));
    Check("Кузов купе, 30 м/с: CD (на мідель, 3D-поправка)", r.CDFrontal, 0.2, 0.5);
    Console.WriteLine($"      CD2D={r.CD:0.0000} (тертя {r.CDFriction:0.0000}, відрив {r.CDPressure:0.0000}), CL={r.CL:0.000}, " +
                      $"відрив: верх x/c={r.XSeparationUpper:0.00}, низ x/c={r.XSeparationLower:0.00}, " +
                      $"перехід: верх {r.XTransitionUpper:0.00}, низ {r.XTransitionLower:0.00}");
}

// 9. Файли-приклади з теки samples
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "samples"))) dir = dir.Parent;
    if (dir == null) { Console.WriteLine("FAIL  тека samples не знайдена"); failed++; }
    else
    {
        string s = Path.Combine(dir.FullName, "samples");
        var prof = ShapeFactory.FromPointFile(Path.Combine(s, "naca4415_selig.dat"), 1.0, true, 160);
        var r = AeroAnalyzer.Analyze(prof, new FlowConditions(V(3e6, 1), 0, air), new AnalysisSettings { FiniteSpan = false });
        Check("Імпорт NACA 4415 (.dat), α=0°: CL (теорія ≈ 0.45–0.5)", r.CL, 0.4, 0.56);
        var mesh = MeshImporter.Load(Path.Combine(s, "coupe_lowpoly.obj"));
        var sil = Silhouette.FromMesh(mesh, 160);
        Check("Імпорт coupe_lowpoly.obj: мідель (≈ 1.15×1.85 = 2.13 м²)", sil.FrontalArea, 2.0, 2.25);
        var rc = AeroAnalyzer.Analyze(sil.Body, new FlowConditions(30, 0, air));
        Check("Імпорт coupe_lowpoly.obj: CD за міделем", rc.CDFrontal, 0.15, 0.8);
    }
}

// 10. Експорт CSV / JSON
{
    var body = ShapeFactory.Naca4("2412", 1, 120);
    var r = AeroAnalyzer.Analyze(body, new FlowConditions(30, 4, air));
    var polar = AeroAnalyzer.Polar(body, air, 30, 0, 4, 2);
    var speed = AeroAnalyzer.SpeedSweep(body, air, 4, 10, 30, 10);
    string dir = Path.Combine(Path.GetTempPath(), "aerolab_export_test");
    Directory.CreateDirectory(dir);
    AeroLab.Core.Export.ResultExporter.CpToCsv(r, Path.Combine(dir, "cp.csv"));
    AeroLab.Core.Export.ResultExporter.PolarToCsv(polar, Path.Combine(dir, "polar.csv"));
    AeroLab.Core.Export.ResultExporter.SpeedToCsv(speed, Path.Combine(dir, "speed.csv"));
    AeroLab.Core.Export.ResultExporter.FieldToCsv(AeroAnalyzer.SampleField(r, 60), Path.Combine(dir, "field.csv"));
    AeroLab.Core.Export.ResultExporter.ToJson(Path.Combine(dir, "all.json"), r, polar, speed);
    Check("Експорт: рядків у cp.csv (120 панелей + заголовок)", File.ReadAllLines(Path.Combine(dir, "cp.csv")).Length, 121, 121);
    var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "all.json")));
    Check("Експорт: CL у JSON збігається", json.RootElement.GetProperty("analysis").GetProperty("CL").GetDouble() - r.CL, -1e-9, 1e-9);
    Check("Експорт: точок поляри в JSON", json.RootElement.GetProperty("polar").GetArrayLength(), 3, 3);
    Directory.Delete(dir, true);
}

// 11. 3D: вокселізація і тріангуляція
{
    var sphere = MeshBuilder.Sphere(10, 48);
    var moved = new Mesh3D();
    foreach (var v in sphere.Vertices) moved.Vertices.Add(v + new Vec3(16, 16, 16));
    moved.Indices.AddRange(sphere.Indices);
    var solid = Voxelizer.Voxelize(moved, 32, 32, 32);
    Check("Вокселізація сфери R=10: об'єм (4/3·π·R³ = 4189)", solid.Count(b => b), 4000, 4500);
    var car = ShapeFactory.CarBody(4.5, 1.3, 160);
    var tris = MeshBuilder.Triangulate(car.Points);
    double triArea = tris.Sum(t => 0.5 * Math.Abs(Vec2.Cross(car.Points[t.b] - car.Points[t.a], car.Points[t.c] - car.Points[t.a])));
    Check("Тріангуляція силуету авто: площа = площі контуру", triArea / car.Area, 0.999, 1.001);
    var wing = MeshBuilder.Extrude(ShapeFactory.Naca4("0012", 1, 80), 3);
    Check("Видавлене крило: об'єм = площа × розмах (0.0821·3)", wing.Volume(), 0.243, 0.250);
}

// 14. Стисливість: Mкр, хвильовий опір, надзвук (теорія Аккерета для ромбоподібного профілю)
{
    var n0012 = ShapeFactory.Naca4("0012", 1.0, 160);
    double a0 = air.SpeedOfSound;
    var r05 = AeroAnalyzer.Analyze(n0012, new FlowConditions(0.5 * a0, 0, air));
    Check("NACA 0012, α=0°: критичне число Маха (≈ 0.72–0.74)", r05.MachCritical, 0.68, 0.80);
    var r85 = AeroAnalyzer.Analyze(n0012, new FlowConditions(0.85 * a0, 0, air));
    Check("NACA 0012: ріст CD від M=0.5 до M=0.85 (хвильовий опір)", r85.CD - r05.CD, 0.002, 0.05);
    var diamond = new Body2D("ромб 5%", new[] { new Vec2(1, 0), new Vec2(0.5, -0.025), new Vec2(0, 0), new Vec2(0.5, 0.025) }, false)
        .Resampled(200);
    var s0 = AeroAnalyzer.Analyze(diamond, new FlowConditions(2 * a0, 0, air), new AnalysisSettings { FiniteSpan = false });
    Check("Ромб t/c=5%, M=2, α=0°: хвильовий CD (Аккерет 0.00577)", s0.CDWave, 0.0050, 0.0068);
    var s4 = AeroAnalyzer.Analyze(diamond, new FlowConditions(2 * a0, 4, air), new AnalysisSettings { FiniteSpan = false });
    Check("Ромб t/c=5%, M=2, α=4°: CL (Аккерет 0.161)", s4.CL, 0.15, 0.18);
    var s3 = AeroAnalyzer.Analyze(diamond, new FlowConditions(3 * a0, 4, air), new AnalysisSettings { FiniteSpan = false });
    Check("Ромб, α=4°: CL(M=3) / CL(M=2) (Аккерет √3/√8 = 0.612)", s3.CL / s4.CL, 0.56, 0.68);
}

// 15. Метод вихрової решітки (VLM)
{
    var flow = new FlowConditions(40, 4, air);
    var rect = new WingGeometry { Span = 6, RootChord = 1, TaperRatio = 1, DihedralDeg = 0, TwistTipDeg = 0, Naca = "0012" };
    var vr = VortexLattice.Analyze(rect, flow, alphaStep: 0);
    Check("VLM: прямокутне крило AR=6, CLα, 1/рад (теорія несучої поверхні ≈ 4.3–4.5)", vr.LiftSlope, 4.15, 4.7);
    Check("VLM: прямокутне крило AR=6, коеф. Освальда e", vr.Oswald, 0.88, 1.0);
    Check("VLM: прямокутне крило — зрив починається біля кореня (y/(b/2))", vr.StallStationEta, 0, 0.45);
    var taper = VortexLattice.Analyze(rect with { TaperRatio = 0.4 }, flow, alphaStep: 0);
    Check("VLM: звуження 0.4 наближає e до 1 (e − e_прямок.)", taper.Oswald - vr.Oswald, 0.005, 0.12);
    var swept = VortexLattice.Analyze(rect with { SweepDeg = 35, TaperRatio = 0.3, Span = 8 }, flow, alphaStep: 0);
    Check("VLM: стрілоподібне звужене крило — зрив на законцовці", swept.StallStationEta, 0.55, 1.0);
    Check("VLM: нейтральна точка прямокутного крила (≈ 0.25 САХ)", vr.NeutralPointMac, 0.2, 0.3);
    Console.WriteLine($"      VLM AR=6: CL={vr.CL:0.000}, CDi={vr.CDi:0.00000}, CDp={vr.CDp:0.00000}, αзриву={vr.AlphaStall:0.0}°, CLmax={vr.CLMax:0.00}");
}

// 16. Траєкторії
{
    var ball = new TrajectorySettings { Speed = 25, ElevationDeg = 20 };
    var t0 = TrajectorySolver.Simulate(ball);
    Check("Траєкторія без опору: дальність v²·sin2θ/g = 40.97 м", t0.VacuumRange, 40.85, 41.1);
    Check("Футбольний м'яч 25 м/с, 20°: дальність / дальність без опору", t0.Range / t0.VacuumRange, 0.6, 0.98);
    var spin = TrajectorySolver.Simulate(ball with { SpinRpm = 600, SpinAxis = new Vec3(0, 0, 1) });
    Check("Нижнє обертання (Магнус) збільшує висоту польоту, м", spin.MaxHeight - t0.MaxHeight, 0.3, 10);
    var curl = TrajectorySolver.Simulate(ball with { SpinRpm = 600, SpinAxis = new Vec3(0, -1, 0) });
    Check("Бічне обертання: знос праворуч (+Z), м", curl.Drift, 0.5, 10);
    var fall = new TrajectorySettings
    {
        Kind = ProjectileKind.Parachute, Mass = 80, Speed = 0.1, ElevationDeg = 0, Height0 = 4000, DeployHeight = -1,
    };
    var ff = TrajectorySolver.Simulate(fall);
    Check("Вільне падіння парашутиста (CdA=0.45): швидкість біля землі ≈ 53 м/с", ff.ImpactSpeed, 50, 56);
    var chute = TrajectorySolver.Simulate(fall with { DeployHeight = 1200 });
    Check("Купол 30 м², Cd=1.3: швидкість приземлення ≈ 5.7 м/с", chute.ImpactSpeed, 5.0, 6.5);
}

// 17. Характеристики авто та літака
{
    var car = new CarParams { Mass = 1500, Cd = 0.30, FrontalArea = 2.0, Cl = 0, PowerKw = 300 };
    var cp = CarDynamics.Analyze(car);
    Check("Авто 300 кВт, CdA=0.6: макс. швидкість, км/год (баланс потужностей ≈ 320)", cp.TopSpeed * 3.6, 305, 332);
    Check("Авто 300 кВт, задній привід: розгін 0–100 км/год, с", cp.Time0To100, 3.5, 6.5);
    Check("Гальмування 100→0 при μ=1: шлях, м (v²/2μg = 39.3)", cp.Braking100To0, 36, 40);
    var down = CarDynamics.Analyze(car with { Cl = -0.5 });
    Check("Притискна сила збільшує бічне прискорення на 250 км/год, g", down.Speeds.Last(p => p.V < 250 / 3.6).LateralG
                                                                          - cp.Speeds.Last(p => p.V < 250 / 3.6).LateralG, 0.1, 1.0);
    var ap = new AircraftParams();
    var plane = FlightPerformance.Analyze(ap);
    double ldTheory = 1 / (2 * Math.Sqrt(ap.Cd0 / (Math.PI * ap.Oswald * ap.AspectRatio)));
    Check("Літак типу Cessna 172: швидкість звалювання, м/с (≈ 26)", plane.StallSpeed, 24, 29);
    Check("Літак: макс. якість / 1/(2√(k·CD0))", plane.MaxLiftToDrag / ldTheory, 0.999, 1.001);
    Check("Літак: макс. вертикальна швидкість, м/с (C172: 3.7)", plane.MaxClimbRate, 3, 6);
    Check("Літак: макс. швидкість, м/с (C172: ≈ 60–63)", plane.MaxSpeed, 52, 72);
    Check("Літак: практична стеля, м (C172: ≈ 4300)", plane.ServiceCeiling, 3500, 6500);
}

// 18. Теорія елемента лопаті (BEMT)
{
    var prop = new RotorGeometry();
    double disk = Math.PI * prop.Radius * prop.Radius;
    var st = Bemt.Analyze(prop, air, 0, 2400);
    double fom = Math.Pow(st.Point.Thrust, 1.5) / (st.Point.Power * Math.Sqrt(2 * air.Density * disk));
    Check("Гвинт D=1.8 м, 2400 об/хв, V=0: якість висіння FOM (0.5–0.8)", fom, 0.45, 0.85);
    var cr = Bemt.Analyze(prop, air, 50, 2400);
    double etaIdeal = 2 / (1 + Math.Sqrt(1 + cr.Point.Thrust / (0.5 * air.Density * 50 * 50 * disk)));
    Console.WriteLine($"      гвинт: статична тяга {st.Point.Thrust:0} Н при {st.Point.Power / 1000:0.0} кВт; V=50: T={cr.Point.Thrust:0} Н, η={cr.Point.Efficiency:0.000}, J={cr.Point.AdvanceOrTsr:0.00}");
    Check("Гвинт, V=50 м/с (J≈0.7): ККД", cr.Point.Efficiency, 0.6, 0.9);
    Check("Гвинт: ККД / ідеальний ККД Фруда (< 1)", cr.Point.Efficiency / etaIdeal, 0.6, 0.999);
    var wt = new RotorGeometry { Mode = RotorMode.WindTurbine, Diameter = 10, HubDiameter = 1, Blades = 3, DesignTsr = 7 };
    double rpm = 7 * 8 / wt.Radius * 60 / (2 * Math.PI);
    var tr = Bemt.Analyze(wt, air, 8, rpm);
    Check("Вітряк D=10 м, λ=7, оптимальна лопать: Cp (межа Бетца 0.593)", tr.Point.CP, 0.40, 0.56);
    Check("Вітряк: максимум Cp серії швидохідності < межі Бетца", tr.Sweep.Max(p => p.CP), 0.40, 0.593);
}

// 26. Лопать з перерізами: еквівалентність простій лопаті, шаблони, маса й міцність
{
    var prop = new RotorGeometry();
    var tab = Bemt.BuildAirfoils(prop, air, 50, 2400);
    var simple = Bemt.Analyze(prop, air, 50, 2400, tab);
    var sec = Bemt.Analyze(prop with { Sections = BladeShape.FromSimple(prop) }, air, 50, 2400, new BladeAirfoils(tab.Main));
    Check("Перерізи з простої лопаті (та сама таблиця): тяга / проста лопать", sec.Point.Thrust / simple.Point.Thrust, 0.995, 1.005);
    Check("Перерізи з простої лопаті: потужність / проста лопать", sec.Point.Power / simple.Point.Power, 0.995, 1.005);
    var own = Bemt.Analyze(prop with { Sections = BladeShape.FromSimple(prop) }, air, 50, 2400);
    Check("Перерізи з власними таблицями (Re кожного перерізу): тяга / проста лопать", own.Point.Thrust / simple.Point.Thrust, 0.95, 1.05);

    var p12 = BladeStructure.SectionProps("0012");
    Check("NACA 0012: площа перерізу / c² (≈ 0.685·t = 0.0822)", p12.Area, 0.0805, 0.0830);
    Check("NACA 0012: найдальша точка від нейтральної осі y/c (= t/2)", p12.YMax, 0.0595, 0.0605);

    // стала хорда, симетричний профіль: відцентрова сила в корені — ρAω²(R² − r₀²)/2
    var bar = new RotorGeometry
    {
        Diameter = 2, HubDiameter = 0.2, Blades = 2, Naca = "0012", RootChord = 0.1, TipChord = 0.1, Pitch = 1, Elements = 60,
    };
    var steel = BladeStructure.Materials.First(m => m.Density > 7000);
    var bs = BladeStructure.Analyze(Bemt.Analyze(bar, air, 0, 3000), steel, 100);
    double omega = 3000 * 2 * Math.PI / 60, area = p12.Area * 0.01;
    double fExact = steel.Density * area * omega * omega * (1 - 0.01) / 2;
    Check("Відцентрова сила в корені / ρAω²(R² − r₀²)/2", bs.RootCentrifugal / fExact, 0.995, 1.005);
    Check("Маса лопаті / ρA(R − r₀)", bs.BladeMass / (steel.Density * area * 0.9), 0.995, 1.005);
    var hollow = BladeStructure.Analyze(Bemt.Analyze(bar, air, 0, 3000), steel, 30);
    Check("Порожниста лопать (заповнення 30 %): маса / суцільна", hollow.BladeMass / bs.BladeMass, 0.299, 0.301);

    int okProps = 0, okTurb = 0, okStrength = 0;
    foreach (var pr in RotorPresets.All)
    {
        var res = Bemt.Analyze(pr.Geometry, air, pr.Velocity, pr.Rpm);
        var str = BladeStructure.Analyze(res, BladeStructure.Materials[pr.Material], pr.FillPercent);
        bool turbine = pr.Geometry.Mode == RotorMode.WindTurbine;
        if (!turbine && res.Point.Thrust > 0 && res.Point.Efficiency is > 0.45 and < 0.95) okProps++;
        if (turbine && res.Point.CP is > 0.4 and < 0.593) okTurb++;
        if (str.SafetyFactor is > 1.5 and < 1000 && str.BladeMass > 0) okStrength++;
    }
    int nTurb = RotorPresets.All.Count(p => p.Geometry.Mode == RotorMode.WindTurbine);
    Console.WriteLine($"      шаблонів: {RotorPresets.All.Count} (вітряків {nTurb})");
    Check("Шаблони гвинтів: тяга > 0 і ККД 0.45–0.95 (кількість)", okProps, RotorPresets.All.Count - nTurb, RotorPresets.All.Count - nTurb);
    Check("Шаблони вітряків: Cp 0.4 – межа Бетца (кількість)", okTurb, nTurb, nTurb);
    Check("Шаблони: запас міцності лопатей > 1.5 (кількість)", okStrength, RotorPresets.All.Count, RotorPresets.All.Count);
}

// 19. Оптимізація профілю
{
    var sw = Stopwatch.StartNew();
    var opt = AirfoilOptimizer.Optimize(new OptimizerSettings { TargetCl = 0.5, Reynolds = 1e6, MinThickness = 0.10, MaxEvaluations = 60 },
                                        new AirfoilDesign(0.0, 0.4, 0.15));
    Console.WriteLine($"      оптимізація: {opt.History.Count} оцінок за {sw.Elapsed.TotalSeconds:0.0} с; NACA 0015: L/D = {opt.InitialObjective:0.0} → " +
                      $"{opt.Best.Describe()}: L/D = {opt.BestObjective:0.0}; найближчий код NACA {opt.BestCode}: L/D = {opt.CodeObjective:0.0}");
    Check("Оптимізація L/D при CL=0.5: покращення відносно NACA 0015", opt.BestObjective / opt.InitialObjective, 1.02, 3);
    Check("Оптимізація: товщина не менша за обмеження 10%", opt.Best.T, 0.0999, 0.2);
    Check("Оптимізація: найближчий код NACA не гірший за 90% оптимуму", opt.CodeObjective / opt.BestObjective, 0.9, 1.2);
}

// 20. 3D-форма авто з трьох видів
{
    var side = ShapeFactory.CarBody(4.5, 1.3, 160);
    var opts = new CarShapeOptions { Width = 1.9, Wheels = false };
    var loft = CarLoft.Build(side, opts);
    Check("Лофт кузова: об'єм / (L·H·W)", loft.Volume() / (4.5 * 1.3 * 1.9), 0.4, 0.75);
    var full = CarLoft.Build(side, opts with { Wheels = true, RearWing = true });
    Check("Лофт з колесами й антикрилом: кількість частин (1 + 4 + 1 + 2)", full.PartStarts.Count + 1, 8, 8);
    var (wcl, wcd, _) = CarLoft.RearWingAero(opts with { RearWing = true }, new FlowConditions(50, 0, air));
    Check("Антикрило (перевернутий NACA 6412, 8°): CL < 0 (притиск)", wcl, -1.6, -0.4);
    var moved = full.WithVertices(full.Vertices.Select(v => new Vec3(v.X * 8 + 4, v.Y * 8 + 6, v.Z * 8 + 10)));
    int withParts = Voxelizer.Voxelize(moved, 46, 22, 20).Count(b => b);
    var bodyOnly = loft.WithVertices(loft.Vertices.Select(v => new Vec3(v.X * 8 + 4, v.Y * 8 + 6, v.Z * 8 + 10)));
    int bodyCells = Voxelizer.Voxelize(bodyOnly, 46, 22, 20).Count(b => b);
    Check("Вокселізація частин: колеса й антикрило додають комірки (×)", (double)withParts / bodyCells, 1.02, 1.4);
}

// 25. Імпорт з Blender: .blend (через Blender у фоні), glTF, OBJ, PLY, STL — та сама модель в осях труби
{
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root != null && !Directory.Exists(Path.Combine(root.FullName, "samples"))) root = root.Parent;
    string bdir = Path.Combine(root!.FullName, "samples", "blender");
    // модель з samples/blender/make_blender_car.py: у Blender перед — у −Y, Z — вгору; довжина 4.2, висота 1.8, ширина 1.95 м
    var glb = MeshImporter.Import(Path.Combine(bdir, "blender_car.glb"));
    var car = MeshImporter.ApplyAxes(glb.Mesh, glb.Axes);
    var (rmin, rmax) = car.Bounds();
    double refVol = car.Parts().Sum(p => p.Volume());
    Check("Blender .glb: об'єктів (кузов, кабіна, колеса через Mirror)", car.PartStarts.Count + 1, 3, 3);
    Check("Blender .glb: ніс (перед −Y у Blender) на min X = −2.1 м", rmin.X, -2.1001, -2.0999);
    Check("Blender .glb: висота Y 0…1.8, ширина Z ±0.975 м — макс. похибка", new[]
          { Math.Abs(rmin.Y), Math.Abs(rmax.Y - 1.8), Math.Abs(rmin.Z + 0.975), Math.Abs(rmax.Z - 0.975), Math.Abs(rmax.X - 2.1) }.Max(), 0, 1e-4);

    double worst = 0;
    var notes = new List<string>();
    foreach (var (file, auto, parts) in new[]
             { ("blender_car.gltf", MeshAxes.YUp, 3), ("blender_car.obj", MeshAxes.YUp, 3), ("blender_car.ply", MeshAxes.ZUp, 1), ("blender_car.stl", MeshAxes.AsIs, 1) })
    {
        var imp = MeshImporter.Import(Path.Combine(bdir, file));
        // STL з Blender 4–5 не має підпису в заголовку — осі задає користувач («Z — вгору»)
        var m = MeshImporter.ApplyAxes(imp.Mesh, file.EndsWith(".stl") ? MeshAxes.ZUp : imp.Axes);
        var (mn, mx) = m.Bounds();
        double err = Math.Max(Math.Max((mn - rmin).Length, (mx - rmax).Length), Math.Abs(m.Parts().Sum(p => p.Volume()) / refVol - 1));
        if (imp.Axes != auto || m.PartStarts.Count + 1 != parts || m.TriangleCount != car.TriangleCount) err = double.PositiveInfinity;
        notes.Add($"{Path.GetExtension(file)}: осі {imp.Axes}, об'єктів {m.PartStarts.Count + 1}, Δ={err:G2}");
        worst = Math.Max(worst, err);
    }
    Console.WriteLine("      " + string.Join("; ", notes));
    Check("Blender: .gltf/.obj/.ply/.stl збігаються з .glb (габарити й об'єм, макс. відхилення)", worst, 0, 1e-4);

    // ASCII STL зі старого Blender: кілька «solid» — окремі частини, підпис → Z — вгору
    string stlPath = Path.Combine(Path.GetTempPath(), "aerolab_blender_ascii.stl");
    File.WriteAllText(stlPath, string.Join("\n",
        "solid Exported from Blender-2.93.0", "facet normal 0 0 1", "outer loop", "vertex 0 0 0", "vertex 1 0 0", "vertex 0 1 0", "endloop", "endfacet",
        "endsolid Exported from Blender-2.93.0", "solid Wing", "facet normal 0 0 1", "outer loop", "vertex 0 0 1", "vertex 1 0 1", "vertex 0 1 1",
        "endloop", "endfacet", "endsolid Wing"));
    var astl = MeshImporter.Import(stlPath);
    File.Delete(stlPath);
    Check("ASCII STL з Blender: частин (solid-блоків) і осі Z — вгору", astl.PartNames.Count + (astl.Axes == MeshAxes.ZUp ? 0 : 100), 2, 2);

    // glTF: ієрархія вузлів (T·R·S батька × matrix дитини), буфер у data URI
    var tri = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
    var raw = new byte[36];
    Buffer.BlockCopy(tri, 0, raw, 0, 36);
    string s45 = Math.Sqrt(0.5).ToString("R", CultureInfo.InvariantCulture);
    string gltf = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"AeroLab test\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}]," +
                  "\"nodes\":[{\"name\":\"Parent\",\"translation\":[1,2,3],\"rotation\":[0," + s45 + ",0," + s45 + "],\"scale\":[2,2,2],\"children\":[1]}," +
                  "{\"name\":\"Child\",\"mesh\":0,\"matrix\":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,1,1]}]," +
                  "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}]," +
                  "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"}]," +
                  "\"bufferViews\":[{\"buffer\":0,\"byteLength\":36}]," +
                  "\"buffers\":[{\"byteLength\":36,\"uri\":\"data:application/octet-stream;base64," + Convert.ToBase64String(raw) + "\"}]}";
    string gltfPath = Path.Combine(Path.GetTempPath(), "aerolab_nodes_test.gltf");
    File.WriteAllText(gltfPath, gltf);
    var gm = MeshImporter.Import(gltfPath).Mesh;
    File.Delete(gltfPath);
    // (0,0,0)→(3,2,3), (1,0,0)→(3,2,1), (0,1,0)→(3,4,3): зсув дитини (0,0,1), масштаб 2, поворот 90° навколо Y, зсув (1,2,3)
    var expect = new[] { new Vec3(3, 2, 3), new Vec3(3, 2, 1), new Vec3(3, 4, 3) };
    double gErr = Enumerable.Range(0, 3).Max(i => (gm.Vertices[gm.Indices[i]] - expect[i]).Length);
    Check("glTF: перетворення вузлів (TRS батька × matrix дитини), макс. похибка", gErr, 0, 1e-6);

    // вокселізація частин у своїх габаритах = вокселізація кожної на всій сітці
    var grid = car.WithVertices(car.Vertices.Select(v => new Vec3((v.X + 2.1) * 10 + 8, v.Y * 10 + 3, (v.Z + 0.975) * 10 + 5)));
    int gx = 60, gy = 26, gz = 30;
    var fast = Voxelizer.Voxelize(grid, gx, gy, gz);
    var slow = new bool[gx * gy * gz];
    foreach (var part in grid.Parts())
    {
        var one = Voxelizer.Voxelize(part, gx, gy, gz);
        for (int i = 0; i < slow.Length; i++) slow[i] |= one[i];
    }
    Voxelizer.FillCavities(slow, gx, gy, gz);
    Check("Вокселізація об'єктів у своїх габаритах = на всій сітці (різних комірок)", Enumerable.Range(0, slow.Length).Count(i => slow[i] != fast[i]), 0, 0);
    // відкриті частини, що разом замикають об'єм (кузов окремо від «скла»): порожнина всередині заповнюється
    var box = Mesh3D.Box(4.4, 4.4, 4.4);
    var lower = new Mesh3D();
    var upper = new Mesh3D();
    for (int t = 0; t < 12; t++)
        (t < 6 ? lower : upper).AddTriangle(box.Vertices[box.Indices[3 * t]] + new Vec3(3.3, 3.3, 3.3),
                                            box.Vertices[box.Indices[3 * t + 1]] + new Vec3(3.3, 3.3, 3.3),
                                            box.Vertices[box.Indices[3 * t + 2]] + new Vec3(3.3, 3.3, 3.3));
    var halves = new Mesh3D();
    halves.Append(lower);
    halves.Append(upper);
    var hv = Voxelizer.Voxelize(halves, 12, 12, 12);
    Check("Дві відкриті половини коробки: центр твердий, комірок ≥ 4.4³ = 85", hv[(5 * 12 + 5) * 12 + 5] ? hv.Count(b => b) : 0, 85, 216);

    string? blender = BlenderBridge.FindBlender();
    if (blender == null) Console.WriteLine("      Blender не знайдено — перевірку .blend пропущено");
    else
    {
        var sw = Stopwatch.StartNew();
        var bl = MeshImporter.Import(Path.Combine(bdir, "blender_car.blend"));
        var bm = MeshImporter.ApplyAxes(bl.Mesh, bl.Axes);
        var (bmin, bmax) = bm.Bounds();
        Console.WriteLine($"      .blend через {Path.GetFileName(blender)}: {sw.Elapsed.TotalSeconds:0.0} с, {bl.Generator}, об'єкти: {string.Join(", ", bl.PartNames)}");
        Check(".blend: прихований об'єкт, камера й світло пропущені — об'єктів", bl.PartNames.Count, 3, 3);
        Check(".blend = .glb (модифікатори Bevel і Mirror застосовано): відхилення", Math.Max(Math.Max((bmin - rmin).Length, (bmax - rmax).Length),
              Math.Abs(bm.Parts().Sum(p => p.Volume()) / refVol - 1)), 0, 1e-4);
    }

    if (Environment.GetEnvironmentVariable("AEROLAB_SKIP_LBM") != "1")
    {
        var lbm = new Lbm3DSolver(car, new Lbm3DSettings { CellBudget = 260_000, TargetReynolds = 1e5 });
        var sil = Silhouette.FromMesh(car, 160);
        while (lbm.ConvectiveTime < 4 && !lbm.IsUnstable) lbm.Step(50);
        Console.WriteLine($"      модель з Blender у 3D-трубі: сітка {lbm.Nx}×{lbm.Ny}×{lbm.Nz}, мідель {lbm.FrontalAreaM2:0.00} м² " +
                          $"(силует {sil.FrontalArea:0.00} м²), Cd = {lbm.Averaged().Cd:0.00}");
        // ~7 клітинок/м: «сходинки» контуру додають ≈ півклітинки по периметру (на 12 і 48 клітинках/м — 1.09 і 1.02);
        // модель боком дала б ×2.7 — тест ловить саме неправильну орієнтацію
        Check("Модель з Blender у 3D-трубі: мідель вокселів / силуету", lbm.FrontalAreaM2 / sil.FrontalArea, 0.9, 1.35);
        Check("Модель з Blender у 3D-трубі: Cd (тупе тіло)", lbm.IsUnstable ? double.NaN : lbm.Averaged().Cd, 0.2, 2.5);
    }
}

// 21. Спектр і GIF
{
    var rnd = new Random(1);
    var sig = Enumerable.Range(0, 3000).Select(i => Math.Sin(2 * Math.PI * 0.0123 * i) + 0.3 * (rnd.NextDouble() - 0.5)).ToArray();
    Check("ДПФ: домінантна частота синусоїди з шумом (0.0123)", SignalAnalysis.DominantFrequency(sig, 1).Frequency, 0.0121, 0.0125);

    // GIF: кодування → власне декодування LZW → порівняння кольорів
    int w = 300, h = 200;
    var colors = Enumerable.Range(0, 200).Select(_ => unchecked((int)0xFF000000) | (rnd.Next(32) * 8 << 16) | (rnd.Next(32) * 8 << 8) | rnd.Next(32) * 8).ToArray();
    var frame = new int[w * h];
    for (int i = 0; i < frame.Length; i++) frame[i] = colors[(i / 7 + i % 13 + rnd.Next(3)) % colors.Length];
    using var ms = new MemoryStream();
    var gif = new AeroLab.Core.Export.GifEncoder(ms, w, h, 10);
    gif.AddFrame(frame);
    gif.AddFrame(frame.Reverse().ToArray());
    gif.Finish();
    var decoded = TestGif.Decode(ms.ToArray());
    Check("GIF: кількість декодованих кадрів", decoded.Count, 2, 2);
    int maxErr = 0;
    for (int i = 0; i < frame.Length; i++)
        foreach (int sh in new[] { 0, 8, 16 })
            maxErr = Math.Max(maxErr, Math.Abs(((decoded[0][i] >> sh) & 255) - ((frame[i] >> sh) & 255)));
    Check("GIF: макс. похибка кольору після LZW-декодування (≤ 8)", maxErr, 0, 8);
}

// 12. 3D LBM: сфера, Re = 100 (експеримент CD ≈ 1.09; блокаж ~12 % завищує)
if (Environment.GetEnvironmentVariable("AEROLAB_SKIP_LBM") != "1")
{
    var lbm3 = new Lbm3DSolver(MeshBuilder.Sphere(0.5, 40), new Lbm3DSettings { CellBudget = 260_000, TargetReynolds = 100 });
    var sw = Stopwatch.StartNew();
    while (lbm3.ConvectiveTime < 18 && !lbm3.IsUnstable) lbm3.Step(50);
    var (cd3, cl3, cs3) = lbm3.Averaged();
    Console.WriteLine($"      LBM 3D: {lbm3.Iteration} ітерацій за {sw.Elapsed.TotalSeconds:0.0} с, " +
                      $"{lbm3.Iteration * (double)lbm3.Nx * lbm3.Ny * lbm3.Nz / sw.Elapsed.TotalSeconds / 1e6:0.0} MLUPS, " +
                      $"сітка {lbm3.Nx}×{lbm3.Ny}×{lbm3.Nz}, D = {lbm3.LengthCells:0.0} клітинок, Re = {lbm3.ReynoldsEffective:0}");
    Check("LBM 3D сфера Re=100: CD", cd3, 0.9, 1.9);
    Check("LBM 3D сфера Re=100: |CL|, |CS| (симетрія)", Math.Max(Math.Abs(cl3), Math.Abs(cs3)), 0, 0.1);
}

// 22. 3D LBM на відеокарті: збіг з процесором і швидкість
if (Environment.GetEnvironmentVariable("AEROLAB_SKIP_LBM") != "1")
{
    var dev = AeroLab.Gpu.GpuLbm3DSolver.BestDevice();
    if (dev == null) Console.WriteLine("      GPU: відеокарту з DirectX 12 не знайдено — перевірку пропущено");
    else
    {
        Console.WriteLine($"      GPU: {dev.Name}, {(long)dev.DedicatedMemorySize / 1e9:0.0} ГБ, до {AeroLab.Gpu.GpuLbm3DSolver.MaxCells(dev) / 1e6:0.0} млн комірок");
        var st = new Lbm3DSettings { CellBudget = 260_000, TargetReynolds = 100 };
        var cpu = new Lbm3DSolver(MeshBuilder.Sphere(0.5, 40), st);
        using var gpu = new AeroLab.Gpu.GpuLbm3DSolver(MeshBuilder.Sphere(0.5, 40), st, dev);
        cpu.Step(600);
        gpu.Step(600);
        Console.WriteLine($"      ітерація 600: CPU Cd = {cpu.Last.Cd:0.000000}, GPU Cd = {gpu.Last.Cd:0.000000}");
        Check("GPU = CPU: Cd після 600 кроків (відносна різниця)", Math.Abs(gpu.Last.Cd - cpu.Last.Cd) / Math.Abs(cpu.Last.Cd), 0, 2e-3);
        var fc = cpu.Snapshot();
        var fg = gpu.Snapshot();
        double du = 0;
        for (int i = 0; i < fc.U.Length; i++) if (!fc.Solid[i]) du = Math.Max(du, Math.Abs(fc.U[i] - fg.U[i]) + Math.Abs(fc.W[i] - fg.W[i]));
        Check("GPU = CPU: макс. різниця поля швидкості |ΔU|+|ΔW| (у V∞)", du, 0, 2e-3);

        int budget = Math.Min(8_000_000, AeroLab.Gpu.GpuLbm3DSolver.MaxCells(dev));
        using var big = new AeroLab.Gpu.GpuLbm3DSolver(MeshBuilder.Sphere(0.5, 40), new Lbm3DSettings { CellBudget = budget, TargetReynolds = 2000 }, dev);
        big.Step(20);
        var sw = Stopwatch.StartNew();
        big.Step(200);
        double mlups = 200.0 * big.Nx * big.Ny * big.Nz / sw.Elapsed.TotalSeconds / 1e6;
        Console.WriteLine($"      GPU: сітка {big.Nx}×{big.Ny}×{big.Nz} ({big.Nx * (double)big.Ny * big.Nz / 1e6:0.0} млн), D = {big.LengthCells:0} клітинок, " +
                          $"{mlups:0} MLUPS, Cd = {big.Last.Cd:0.000}");
        Check("GPU: швидкість, млн вузлів/с (CPU ≈ 80–100)", mlups, 100, 1e6);
    }
}

// 23. Гвинт у 3D-трубі: лінії сил лопатей у LBM проти BEMT (та сама таблиця профілю)
if (Environment.GetEnvironmentVariable("AEROLAB_SKIP_LBM") != "1")
{
    var prop = new RotorGeometry();
    const double v = 50, rpm = 2400;
    var table = Bemt.BuildAirfoils(prop, air, v, rpm);
    var bemt = Bemt.Analyze(prop, air, v, rpm, table);
    var spec = new RotorTunnelSpec(prop, table, v, rpm, air.Density);
    var st = new Lbm3DSettings { CellBudget = 520_000, ULattice = spec.ChooseULattice(bemt.Point.Thrust), TargetReynolds = 1e7, Rotor = spec };
    var alm = new Lbm3DSolver(spec.Nacelle(), st);
    var act = alm.Actuator!;
    alm.Step(1);
    double sumBox = 0, sumPts = 0;
    for (int i = 0; i < act.BoxCells; i++) sumBox += act.BoxForce[3 * i];
    for (int i = 0; i < act.Count; i++) sumPts += act.PointForce[4 * i];
    Check("Лінії сил: гауссове розмазування зберігає силу (Σ комірок / Σ точок)", sumBox / sumPts, 0.995, 1.005);
    var sw = Stopwatch.StartNew();
    while (alm.ConvectiveTime < 4 && !alm.IsUnstable) alm.Step(50);
    var p = act.Result();
    var pc = act.Result(blockageCorrected: true);
    var bemtC = Bemt.Analyze(prop, air, pc.V, rpm, table);
    Console.WriteLine($"      гвинт у трубі: сітка {alm.Nx}×{alm.Ny}×{alm.Nz}, D = {alm.LengthCells:0} клітинок, {alm.Iteration} кроків " +
                      $"({act.Revolutions(alm.Iteration):0.0} об.) за {sw.Elapsed.TotalSeconds:0} с; T = {p.Thrust:0} Н (BEMT {bemt.Point.Thrust:0}), " +
                      $"P = {p.Power / 1000:0.0} кВт (BEMT {bemt.Point.Power / 1000:0.0}); V' = {pc.V:0.00} м/с: η = {pc.Efficiency:0.000} (BEMT {bemtC.Point.Efficiency:0.000})");
    Check("Гвинт у 3D-трубі (процесор): тяга / BEMT", p.Thrust / bemt.Point.Thrust, 0.92, 1.12);
    Check("Гвинт у 3D-трубі: потужність / BEMT", p.Power / bemt.Point.Power, 0.92, 1.10);
    Check("Гвинт у трубі: поправка на блокаж V'/V (Глауерт ≈ 0.994)", pc.V / v, 0.985, 0.999);
    Check("Гвинт у трубі: ККД при V' / BEMT при V'", pc.Efficiency / bemtC.Point.Efficiency, 0.96, 1.06);
    var load = act.LastLoad;
    Check("Гвинт у трубі: спад навантаження до кінця лопаті (dT/dr кінця / максимум)", load[^1] / load.Max(), 0.3, 0.97);
}

// 24. Ротор на відеокарті: збіг з процесором; вітряк з поправкою на блокаж
if (Environment.GetEnvironmentVariable("AEROLAB_SKIP_LBM") != "1" && AeroLab.Gpu.GpuLbm3DSolver.BestDevice() is { } rdev)
{
    var prop = new RotorGeometry();
    var table = Bemt.BuildAirfoils(prop, air, 50, 2400);
    var spec = new RotorTunnelSpec(prop, table, 50, 2400, air.Density);
    var st = new Lbm3DSettings { CellBudget = 260_000, ULattice = 0.08, TargetReynolds = 1e7, Rotor = spec };
    var cpu = new Lbm3DSolver(spec.Nacelle(), st);
    using (var gpu = new AeroLab.Gpu.GpuLbm3DSolver(spec.Nacelle(), st, rdev))
    {
        cpu.Step(300);
        gpu.Step(300);
        double tc = cpu.Actuator!.History[^1].Thrust, tg = gpu.Actuator!.History[^1].Thrust;
        Console.WriteLine($"      ротор, крок 300: CPU T = {tc:0.000} Н, GPU T = {tg:0.000} Н");
        Check("Ротор: GPU = CPU — тяга після 300 кроків (відносна різниця)", Math.Abs(tg - tc) / Math.Abs(tc), 0, 2e-3);
        var fc = cpu.Snapshot();
        var fg = gpu.Snapshot();
        double du = 0;
        for (int i = 0; i < fc.U.Length; i++) if (!fc.Solid[i]) du = Math.Max(du, Math.Abs(fc.U[i] - fg.U[i]) + Math.Abs(fc.W[i] - fg.W[i]));
        Check("Ротор: GPU = CPU — макс. різниця поля швидкості (у V∞)", du, 0, 5e-3);
    }

    // лопать з перерізами: свої таблиці в кожній точці й фазовий зсув від стріловидності
    {
        var sab = RotorPresets.All.First(p => p.Geometry.Sections!.Any(s => s.SweepFrac != 0));
        var sTab = Bemt.BuildAirfoils(sab.Geometry, air, sab.Velocity, sab.Rpm);
        var sSpec = new RotorTunnelSpec(sab.Geometry, sTab, sab.Velocity, sab.Rpm, air.Density);
        var sSt = new Lbm3DSettings { CellBudget = 260_000, ULattice = 0.06, TargetReynolds = 1e7, Rotor = sSpec };
        var sc = new Lbm3DSolver(sSpec.Nacelle(), sSt);
        using var sg = new AeroLab.Gpu.GpuLbm3DSolver(sSpec.Nacelle(), sSt, rdev);
        sc.Step(200);
        sg.Step(200);
        double tc = sc.Actuator!.History[^1].Thrust, tg = sg.Actuator!.History[^1].Thrust;
        double qc = sc.Actuator.History[^1].Torque, qg = sg.Actuator.History[^1].Torque;
        Console.WriteLine($"      шаблеподібний ротор, крок 200: CPU T = {tc:0.0} Н, Q = {qc:0.0}; GPU T = {tg:0.0} Н, Q = {qg:0.0}");
        Check("Лопать з перерізами й стріловидністю: GPU = CPU — тяга", Math.Abs(tg - tc) / Math.Abs(tc), 0, 2e-3);
        Check("Лопать з перерізами й стріловидністю: GPU = CPU — момент", Math.Abs(qg - qc) / Math.Abs(qc), 0, 2e-3);
    }

    var wt = new RotorGeometry { Mode = RotorMode.WindTurbine, Diameter = 10, HubDiameter = 1, Blades = 3, DesignTsr = 7 };
    double wv = 8, wrpm = 7 * wv / wt.Radius * 60 / (2 * Math.PI);
    var wtab = Bemt.BuildAirfoils(wt, air, wv, wrpm);
    var wspec = new RotorTunnelSpec(wt, wtab, wv, wrpm, air.Density);
    var wst = new Lbm3DSettings
    {
        CellBudget = Math.Min(3_000_000, AeroLab.Gpu.GpuLbm3DSolver.MaxCells(rdev) * 9 / 10), ULattice = wspec.ChooseULattice(0),
        TargetReynolds = 1e7, Rotor = wspec,
    };
    using var wl = new AeroLab.Gpu.GpuLbm3DSolver(wspec.Nacelle(), wst, rdev);
    var sw = Stopwatch.StartNew();
    while (wl.ConvectiveTime < 3.5 && !wl.IsUnstable) wl.Step(100);
    var raw = wl.Actuator!.Result();
    var cor = wl.Actuator.Result(blockageCorrected: true);
    var wb = Bemt.Analyze(wt, air, cor.V, wrpm, wtab);
    Console.WriteLine($"      вітряк у трубі (GPU, D = {wl.LengthCells:0} клітинок, {sw.Elapsed.TotalSeconds:0} с): Cp у трубі = {raw.CP:0.000}, " +
                      $"V' = {cor.V:0.00} м/с, Cp(V') = {cor.CP:0.000}, BEMT при V': Cp = {wb.Point.CP:0.000}, λ' = {cor.AdvanceOrTsr:0.00}");
    Check("Вітряк у трубі: блокаж збільшує швидкість вільного потоку V'/V (≈ 1.03–1.05)", cor.V / wv, 1.01, 1.07);
    Check("Вітряк у трубі: Cp з поправкою на блокаж < межі Бетца", cor.CP, 0.40, 0.593);
    Check("Вітряк у трубі: Cp(V') / BEMT при V'", cor.CP / wb.Point.CP, 0.9, 1.12);
}

// 25. В'язко-нев'язка взаємодія (як XFOIL): δ* зменшує CL відносно нев'язкого
{
    var vii = new AnalysisSettings { ViscousCoupling = true };
    var n2412 = ShapeFactory.Naca4("2412", 1.0, 160);
    var sw = Stopwatch.StartNew();
    var r = AeroAnalyzer.Analyze(n2412, new FlowConditions(V(3e6, 1), 4, air), vii);
    var r0 = AeroAnalyzer.Analyze(n2412, new FlowConditions(V(3e6, 1), 4, air));
    Console.WriteLine($"      VII NACA 2412 α=4°: CL {r.CLInviscid:0.0000} → {r.CL:0.0000} ({r.ViscousIterations} ітерацій, {sw.ElapsedMilliseconds} мс), " +
                      $"CD {r0.CD:0.00000} → {r.CD:0.00000}, CM {r0.CM:0.0000} → {r.CM:0.0000}");
    Check("VII NACA 2412 α=4°, Re=3e6: ітерацій до збіжності", r.ViscousIterations, 1, 39);
    Check("VII NACA 2412 α=4°: CL в'язкий / нев'язкий (XFOIL ≈ 0.93)", r.CL / r.CLInviscid, 0.86, 0.985);
    Check("VII NACA 2412 α=4°: CL (XFOIL ≈ 0.70, експ. ≈ 0.66)", r.CL, 0.6, 0.74);
    Check("VII NACA 2412 α=4°: |CM| зменшується (декамберинг)", Math.Abs(r.CM) / Math.Abs(r0.CM), 0.7, 1.0);
    Check("VII NACA 2412 α=4°: CD (експ. ≈ 0.0065–0.0075)", r.CD, 0.0045, 0.0105);
    var s0 = AeroAnalyzer.Analyze(ShapeFactory.Naca4("0012", 1.0, 160), new FlowConditions(V(3e6, 1), 0, air), vii);
    Check("VII NACA 0012 α=0°: CL (симетрія)", s0.CL, -2e-3, 2e-3);
    var s8 = AeroAnalyzer.Analyze(ShapeFactory.Naca4("0012", 1.0, 160), new FlowConditions(V(1e6, 1), 8, air), vii);
    Check("VII NACA 0012 α=8°, Re=1e6: CL в'язкий / нев'язкий", s8.CL / s8.CLInviscid, 0.8, 0.99);
}

// 26. 3D-панельний метод: сфера (точно Cp = 1 − 9/4·sin²θ) і сфера біля землі
{
    var sw = Stopwatch.StartNew();
    var res = Panel3DSolver.Solve(MeshBuilder.Sphere(0.5, 38), new Panel3DSettings { MaxPanels = 1500 });
    double err = 0, cpMax = double.MinValue, cpMin = double.MaxValue;
    for (int i = 0; i < res.Panels; i++)
    {
        var c = res.Centroids[i];
        double cos = -c.X / c.Length;
        err += Math.Abs(res.Cp[i] - (1 - 2.25 * (1 - cos * cos)));
        cpMax = Math.Max(cpMax, res.Cp[i]);
        cpMin = Math.Min(cpMin, res.Cp[i]);
    }
    err /= res.Panels;
    Console.WriteLine($"      3D-панелі, сфера: {res.Panels} панелей, GMRES {res.Iterations} ітер., нев'язка {res.Residual:0.0E+0}, {sw.Elapsed.TotalSeconds:0.0} с");
    Check("3D-панелі сфера: середня |Cp − точний|", err, 0, 0.03);
    Check("3D-панелі сфера: Cp max (точка гальмування, точно 1)", cpMax, 0.9, 1.02);
    Check("3D-панелі сфера: Cp min (екватор, точно −1.25)", cpMin, -1.33, -1.15);
    Check("3D-панелі сфера: |CD| (парадокс д'Аламбера)", Math.Abs(res.Cd), 0, 0.03);
    Check("3D-панелі сфера: нев'язка GMRES", res.Residual, 0, 1e-5);
    Check("3D-панелі сфера: |V|/V∞ у полі (r = 1.5R, θ = 90°, точно 1.148)", res.VelocityAt(new Vec3(0, 0.75, 0)).Length, 1.13, 1.165);
    var g = Panel3DSolver.Solve(MeshBuilder.Sphere(0.5, 30), new Panel3DSettings { MaxPanels = 1000, GroundY = -0.6 });
    Console.WriteLine($"      сфера біля землі (зазор 0.1D): CL = {g.Cl:0.000}, CD = {g.Cd:0.000}");
    Check("3D-панелі: сфера біля землі притягується до неї (CL < 0)", g.Cl, -1.0, -0.01);
    var side = ShapeFactory.CarBody(4.4, 1.25, 160);
    var car = CarLoft.Build(side, new CarShapeOptions { RearWing = true });
    var prepared = Panel3DSolver.Prepare(car, 1500);
    Console.WriteLine($"      спрощення сітки авто: {car.TriangleCount} → {prepared.TriangleCount} трикутників");
    Check("3D-панелі: спрощення сітки авто (≤ 1500 трикутників)", prepared.TriangleCount, 500, 1500);
    var carRes = Panel3DSolver.Solve(car, new Panel3DSettings { MaxPanels = 1200, GroundY = car.Bounds().Min.Y - 0.02 });
    Console.WriteLine($"      авто біля землі: {carRes.Panels} панелей, тонких частин пропущено {carRes.SkippedThinParts}, " +
                      $"Cp {carRes.Cp.Min():0.00}…{carRes.Cp.Max():0.00}, CL = {carRes.Cl:0.000}, CS = {carRes.Cs:0.0000}");
    Check("3D-панелі авто: Cp max ≈ 1 (точка гальмування на носі)", carRes.Cp.Max(), 0.85, 1.05);
    // тонке антикрило при такому розмірі панелей сингулярне (раніше Cp ≈ −55 і CL ≈ +3) — його пропущено
    Check("3D-панелі авто: тонке антикрило й стійки пропущено", carRes.SkippedThinParts, 1, 3);
    Check("3D-панелі авто: без сингулярних піків (Cp min)", carRes.Cp.Min(), -6, -0.5);
    Check("3D-панелі авто: дорога притягує кузов (CL < 0)", carRes.Cl, -1.5, -0.05);
    Check("3D-панелі авто: симетрія — бічна сила |CS|", Math.Abs(carRes.Cs), 0, 0.01);
    var sides = Panel3DSolver.Prepare(car, 800).Parts().Select(q => q.TriangleCount).ToList();
    Check("3D-панелі: спрощення симетричне (колеса, 800 панелей: частин)", sides.Count, 5, 5);
}

// 27. Притиск по осях, перетворення координат, колеса
{
    var axle = Lbm3DBase.AxleSplit(new Lbm3DSample(0, 0, -1, 0, Cm: -1 * 50), 20, 80, 0);
    Check("Осі: сила посередині бази ділиться навпіл (частка спереду)", axle.Front / (axle.Front + axle.Rear), 0.499, 0.501);
    var front = Lbm3DBase.AxleSplit(new Lbm3DSample(0, 0, -1, 0, Cm: -1 * 20), 20, 80, 0);
    Check("Осі: сила над передньою віссю — вся на передній", front.Front, -1.0001, -0.9999);
    var tr = new GridTransform(new Vec3(1, 2, 3), 0.2, 37.5, new Vec3(10, 5, 20));
    var p0 = new Vec3(0.3, -0.7, 1.1);
    Check("GridTransform: модель → сітка → модель (похибка)", (tr.ToModel(tr.ToGrid(p0)) - p0).Length, 0, 1e-12);
    float f1 = Lbm3DBase.WallSlipFraction(0.05f, 1e-6f, 1e-3f), f2 = Lbm3DBase.WallSlipFraction(0.05f, 1e-3f, 1e-3f);
    Check("Закон стінки: ковзання при великому Re (частка 0…0.97)", f1, 0.05, 0.97);
    Check("Закон стінки: при Re сітки = Re фізичному ковзання мале", f2, 0, f1);
}

if (Environment.GetEnvironmentVariable("AEROLAB_SKIP_LBM") != "1")
{
    var side = ShapeFactory.CarBody(4.4, 1.25, 160);
    var opts = new CarShapeOptions();
    var mesh = CarLoft.Build(side, opts, out var wheels);
    Lbm3DSettings St(bool wallModel, bool rotate) => new()
    {
        CellBudget = 200_000, TargetReynolds = 1e7, Boundary = LbmBoundary.MovingGround, Wheels = wheels, RotateWheels = rotate,
        WallModel = wallModel,
    };
    // найбільша швидкість у рідині (частки V∞) — «гарячі» комірки біля коліс означають нестійку межову умову
    static double MaxSpeed(Lbm3DBase s)
    {
        var f = s.Snapshot();
        double m = 0;
        for (int i = 0; i < f.U.Length; i++)
            if (!f.Solid[i]) m = Math.Max(m, Math.Sqrt(f.U[i] * f.U[i] + f.V[i] * f.V[i] + f.W[i] * f.W[i]));
        return m;
    }
    var spin = new Lbm3DSolver(mesh, St(false, true));
    Check("Колеса: позначено обертових коліс", spin.RotatingWheels, 4, 4);
    var wall = new Lbm3DSolver(mesh, St(true, false));
    var plain = new Lbm3DSolver(mesh, St(false, false));
    Check("Закон стінки увімкнено (Re фіз ≫ Re сітки)", wall.WallModelActive ? 1 : 0, 1, 1);
    Check("Закон стінки з нерухомими колесами: обертових коліс 0", wall.RotatingWheels, 0, 0);
    var sw = Stopwatch.StartNew();
    while (wall.ConvectiveTime < 5 && !wall.IsUnstable) { wall.Step(50); plain.Step(50); spin.Step(50); }
    var aw = wall.AveragedFull();
    var ap = plain.AveragedFull();
    var asn = spin.AveragedFull();
    Console.WriteLine($"      авто в 3D-трубі ({wall.Nx}×{wall.Ny}×{wall.Nz}, {sw.Elapsed.TotalSeconds:0} с): CD без/із законом стінки {ap.Cd:0.000}/{aw.Cd:0.000}, " +
                      $"колеса обертаються: CD {asn.Cd:0.000}, CL {ap.Cl:0.000} → {asn.Cl:0.000}");
    Check("Закон стінки: стійкий розрахунок авто", wall.IsUnstable ? 1 : 0, 0, 0);
    Check("Закон стінки зменшує опір (CD із / без)", aw.Cd / ap.Cd, 0.5, 0.995);
    Check("Обертові колеса: стійкий розрахунок", spin.IsUnstable ? 1 : 0, 0, 0);
    Check("Обертові колеса: без «гарячих» комірок (max|V| / V∞)", MaxSpeed(spin), 1, 2.5);
    Check("Закон стінки: без «гарячих» комірок (max|V| / V∞)", MaxSpeed(wall), 1, 2.5);
    // на цій грубій сітці (R колеса ≈ 2.6 клітинки) ефект обертання неточний; на 6 млн клітинок див. тест відеокарти нижче
    Check("Обертові колеса: CD у межах ±30 % від нерухомих (груба сітка)", asn.Cd / ap.Cd, 0.7, 1.3);

    if (AeroLab.Gpu.GpuLbm3DSolver.BestDevice() is { } wdev)
    {
        var st = St(true, true);
        var cpu = new Lbm3DSolver(mesh, st);
        using var gpu = new AeroLab.Gpu.GpuLbm3DSolver(mesh, st, wdev);
        cpu.Step(300);
        gpu.Step(300);
        Console.WriteLine($"      авто, крок 300: CPU Cd/Cl/Cm = {cpu.Last.Cd:0.0000}/{cpu.Last.Cl:0.0000}/{cpu.Last.Cm:0.0000}, " +
                          $"GPU = {gpu.Last.Cd:0.0000}/{gpu.Last.Cl:0.0000}/{gpu.Last.Cm:0.0000}");
        Check("Колеса + закон стінки: GPU = CPU — Cd (відносна різниця)", Math.Abs(gpu.Last.Cd - cpu.Last.Cd) / Math.Abs(cpu.Last.Cd), 0, 3e-3);
        Check("Колеса + закон стінки: GPU = CPU — Cl (різниця, частки Cd)", Math.Abs(gpu.Last.Cl - cpu.Last.Cl) / Math.Abs(cpu.Last.Cd), 0, 3e-3);
        Check("GPU = CPU — момент Cm (різниця, частки |Cm|)", Math.Abs(gpu.Last.Cm - cpu.Last.Cm) / Math.Max(Math.Abs(cpu.Last.Cm), 1e-9), 0, 5e-3);

        // густа сітка (τ ≈ 0.51): нерухомі колеса на рухомій дорозі із законом стінки раніше розходились до NaN за t ≈ 0.6,
        // а біля коліс, що обертаються, з'являлись комірки з |V| ≈ 6·V∞ (притік маси на сходинках вокселів)
        int fineBudget = (int)Math.Min(6_000_000L, AeroLab.Gpu.GpuLbm3DSolver.MaxCells(wdev) * 8L / 10);
        foreach (bool rot in new[] { false, true })
        {
            var fs = new Lbm3DSettings
            {
                CellBudget = fineBudget, TargetReynolds = 1e7, Boundary = LbmBoundary.MovingGround, Wheels = wheels,
                RotateWheels = rot, WallModel = true,
            };
            using var fine = new AeroLab.Gpu.GpuLbm3DSolver(mesh, fs, wdev);
            var fsw = Stopwatch.StartNew();
            while (fine.ConvectiveTime < 2.5 && !fine.IsUnstable) fine.Step(100);
            double vmax = MaxSpeed(fine);
            string what = rot ? "колеса обертаються" : "колеса нерухомі";
            Console.WriteLine($"      відеокарта {fine.Nx}×{fine.Ny}×{fine.Nz}, τ = {fine.Tau:0.000}, {what}, закон стінки: " +
                              $"t = {fine.ConvectiveTime:0.0} за {fsw.Elapsed.TotalSeconds:0} с, max|V| = {vmax:0.00}·V∞, CD = {fine.Last.Cd:0.000}");
            Check($"Густа сітка, {what} + закон стінки: стійкий розрахунок", fine.IsUnstable ? 1 : 0, 0, 0);
            Check($"Густа сітка, {what}: без «гарячих» комірок (max|V| / V∞)", vmax, 1, 2.5);
        }

        // антикрило 10° проти кузова без крила (порівняння варіантів): притиск задньої осі має зрости.
        // Сітка 3 млн, t = 8, середнє за другу половину: різниця ≈ −0.05 у CL задньої осі, шум між чвертями ≈ 0.02.
        // На 1.5 млн ефект (−0.02) тоне в шумі — тому тест лише на відеокарті з запасом пам'яті.
        int wingBudget = (int)Math.Min(3_000_000L, AeroLab.Gpu.GpuLbm3DSolver.MaxCells(wdev) * 8L / 10);
        if (wingBudget >= 2_500_000)
        {
            var rear = new double[2];
            var cls = new double[2];
            var wsw = Stopwatch.StartNew();
            for (int v = 0; v < 2; v++)
            {
                var o = new CarShapeOptions { RearWing = v == 1, WingAngle = 10 };
                var wm = CarLoft.Build(side, o, out var ww);
                var (fa, ra) = CarLoft.AxlePoints(side, o);
                using var ws = new AeroLab.Gpu.GpuLbm3DSolver(wm, new Lbm3DSettings
                {
                    CellBudget = wingBudget, TargetReynolds = 1.2e7, Boundary = LbmBoundary.MovingGround, Wheels = ww,
                    RotateWheels = true, WallModel = true,
                }, wdev);
                while (ws.ConvectiveTime < 8 && !ws.IsUnstable) ws.Step(200);
                var avg = ws.AveragedFull(0.5);
                rear[v] = Lbm3DBase.AxleSplit(avg, ws.ToGrid(fa).X, ws.ToGrid(ra).X, 0).Rear;
                cls[v] = avg.Cl;
            }
            Console.WriteLine($"      антикрило 10° (3D-труба, {wingBudget / 1e6:0.0} млн, t = 8, {wsw.Elapsed.TotalSeconds:0} с): " +
                              $"CL {cls[0]:0.000} → {cls[1]:0.000}, CL задньої осі {rear[0]:0.000} → {rear[1]:0.000}");
            Check("Антикрило 10° у 3D-трубі: притиск задньої осі зростає (ΔCL задньої осі)", rear[1] - rear[0], -0.15, -0.02);
            Check("Антикрило 10° у 3D-трубі: сумарний CL зменшується", cls[1] - cls[0], -0.2, -0.01);
        }
    }
}

// 13. LBM: циліндр, Re = 100 (експеримент CD ≈ 1.35; блокаж 15 % і груба сітка завищують)
if (Environment.GetEnvironmentVariable("AEROLAB_SKIP_LBM") != "1")
{
    var cyl = AeroAnalyzer.ToWindFrame(ShapeFactory.Cylinder(1, 120), 0);
    var lbm = new LbmSolver(cyl, new LbmSettings { Nx = 400, Ny = 200, TargetReynolds = 100 });
    var sw = Stopwatch.StartNew();
    while (lbm.ConvectiveTime < 60 && !lbm.IsUnstable) lbm.Step(200);
    var (cd, cl) = lbm.Averaged();
    Console.WriteLine($"      LBM: {lbm.Iteration} ітерацій за {sw.Elapsed.TotalSeconds:0.0} с, " +
                      $"{lbm.Iteration * 400.0 * 200 / sw.Elapsed.TotalSeconds / 1e6:0.0} MLUPS, D={lbm.CellsPerChord:0} клітинок");
    Check("LBM циліндр Re=100: CD", cd, 1.1, 1.9);
    Check("LBM циліндр Re=100: |CL| середнє", Math.Abs(cl), 0, 0.15);
    var hist = lbm.History;
    double clAmp = hist.Skip(hist.Count / 2).Max(h => Math.Abs(h.Cl));
    Check("LBM циліндр Re=100: амплітуда CL (зрив вихорів)", clAmp, 0.1, 0.8);
    Check("LBM циліндр Re=100: число Струхаля (експ. 0.164; блокаж завищує)", lbm.Strouhal(cyl.Height).St, 0.14, 0.24);
}

Console.WriteLine($"\nРезультат: {passed} пройдено, {failed} не пройдено.");
return failed == 0 ? 0 : 1;

/// <summary>Мінімальний декодер GIF (для перевірки кодера): локальні палітри, LZW.</summary>
static class TestGif
{
    public static List<int[]> Decode(byte[] d)
    {
        int p = 6, w = d[p] | d[p + 1] << 8, h = d[p + 2] | d[p + 3] << 8;
        p += 7;
        var frames = new List<int[]>();
        while (p < d.Length)
        {
            byte b = d[p++];
            if (b == 0x3B) break;
            if (b == 0x21) { p++; while (d[p] != 0) p += d[p] + 1; p++; continue; }
            if (b != 0x2C) throw new InvalidDataException("GIF: невідомий блок");
            byte packed = d[p + 8];
            p += 9;
            int palSize = 2 << (packed & 7);
            var pal = new int[palSize];
            for (int i = 0; i < palSize; i++) pal[i] = unchecked((int)0xFF000000) | d[p + 3 * i] << 16 | d[p + 3 * i + 1] << 8 | d[p + 3 * i + 2];
            p += 3 * palSize;
            int minCode = d[p++];
            var data = new List<byte>();
            while (d[p] != 0) { int len = d[p++]; for (int i = 0; i < len; i++) data.Add(d[p++]); }
            p++;
            var idx = Lzw(data.ToArray(), minCode, w * h);
            frames.Add(idx.Select(i => pal[i]).ToArray());
        }
        return frames;
    }

    private static List<byte> Lzw(byte[] data, int minCode, int count)
    {
        int clear = 1 << minCode, eoi = clear + 1, size = minCode + 1, next = clear + 2;
        var dict = new List<byte[]>();
        void Reset() { dict.Clear(); for (int i = 0; i < clear; i++) dict.Add(new[] { (byte)i }); dict.Add(Array.Empty<byte>()); dict.Add(Array.Empty<byte>()); size = minCode + 1; next = clear + 2; }
        Reset();
        var output = new List<byte>(count);
        int bitPos = 0;
        byte[]? prev = null;
        while (true)
        {
            int code = 0;
            for (int i = 0; i < size; i++, bitPos++)
                if ((data[bitPos >> 3] >> (bitPos & 7) & 1) != 0) code |= 1 << i;
            if (code == clear) { Reset(); prev = null; continue; }
            if (code == eoi) break;
            byte[] entry;
            if (code < dict.Count) entry = dict[code];
            else if (prev != null && code == dict.Count) entry = prev.Append(prev[0]).ToArray();
            else throw new InvalidDataException("GIF: пошкоджений LZW-код");
            output.AddRange(entry);
            if (prev != null && dict.Count < 4096)
            {
                dict.Add(prev.Append(entry[0]).ToArray());
                if (dict.Count == 1 << size && size < 12) size++;
            }
            prev = entry;
        }
        return output;
    }
}
