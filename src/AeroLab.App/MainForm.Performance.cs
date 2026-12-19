using System.Text;
using AeroLab.App.Controls;
using AeroLab.Core.Physics;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Вкладка «Авто / Літак»: динаміка автомобіля та льотні характеристики з аеродинамічних коефіцієнтів.</summary>
public sealed partial class MainForm
{
    private TabPage _tabPerf = null!;
    private ComboBox _pKind = null!, _cDrive = null!;
    private Card _pCarBox = null!, _pPlaneBox = null!;
    private NumericUpDown _cMass = null!, _cCd = null!, _cArea = null!, _cCl = null!, _cCop = null!, _cPower = null!, _cEta = null!;
    private NumericUpDown _cCrr = null!, _cMu = null!, _cFront = null!, _cBase = null!, _cCg = null!, _cEngine = null!;
    private CheckBox _cWing = null!;
    private NumericUpDown _cWingArea = null!, _cWingCl = null!, _cWingCd = null!;
    private NumericUpDown _aMass = null!, _aArea = null!, _aAr = null!, _aCd0 = null!, _aE = null!, _aClMax = null!;
    private NumericUpDown _aPower = null!, _aEta = null!, _aProp = null!, _aAlt = null!, _aGlideH = null!;
    private Button _pRun = null!, _pFromResult = null!;
    private Label _pInfo = null!;
    private LineChart _pChart = null!;
    private ComboBox _pMode = null!;
    private CarPerformance? _carPerf;
    private AircraftPerformance? _planePerf;

    private static readonly string[] CarModes =
        { "Потужність на подолання опору P(V)", "Розгін V(t)", "Притискна сила на осях", "Бічне прискорення в повороті, g", "Витрата пального, л/100 км" };
    private static readonly string[] PlaneModes =
        { "Потрібна і наявна потужність", "Вертикальна швидкість набору", "Сила опору D(V)", "Швидкість зниження при плануванні" };

    private TabPage BuildPerformanceTab()
    {
        var (tab, side, main) = ToolTab("Авто / Літак");
        _tabPerf = tab;
        var top = AddGroup(side, "Режим");
        _pKind = Combo(S(150), "Автомобіль", "Літак");
        AddRow(top, "Об'єкт", _pKind);

        var c = AddGroup(side, "Автомобіль");
        _pCarBox = (Card)c.Parent!;
        AddRow(c, "Маса, кг", _cMass = Num(1, 100000, 1500, 0, 50));
        AddRow(c, "CD (за міделем)", _cCd = Num(0.01m, 3, 0.30m, 3, 0.01m));
        AddRow(c, "Площа міделя, м²", _cArea = Num(0.1m, 50, 2.0m, 2, 0.1m));
        AddRow(c, "CL кузова (− притиск)", _cCl = Num(-5, 5, -0.10m, 3, 0.05m));
        AddRow(c, "Центр тиску, частка бази", _cCop = Num(-0.5m, 1.5m, 0.55m, 2, 0.05m));
        AddRow(c, "Потужність, кВт", _cPower = Num(1, 5000, 300, 0, 10));
        AddRow(c, "ККД трансмісії", _cEta = Num(0.3m, 1, 0.90m, 2, 0.01m));
        AddRow(c, "Опір коченню Crr", _cCrr = Num(0, 0.1m, 0.012m, 4, 0.001m));
        AddRow(c, "Зчеплення шин μ", _cMu = Num(0.1m, 3, 1.0m, 2, 0.05m));
        _cDrive = Combo(S(150), "Задній", "Передній", "Повний");
        AddRow(c, "Привід", _cDrive);
        AddRow(c, "Вага на передній осі", _cFront = Num(0.2m, 0.8m, 0.45m, 2, 0.01m));
        AddRow(c, "Колісна база, м", _cBase = Num(1, 10, 2.45m, 2, 0.05m));
        AddRow(c, "Висота центру мас, м", _cCg = Num(0.1m, 3, 0.50m, 2, 0.05m));
        AddRow(c, "ККД двигуна", _cEngine = Num(0.1m, 0.6m, 0.30m, 2, 0.01m));
        _cWing = new ThemedCheck { Text = "Антикрило (за задньою віссю)", AutoSize = true };
        AddFull(c, _cWing);
        AddRow(c, "Площа антикрила, м²", _cWingArea = Num(0, 10, 0.4m, 2, 0.05m));
        AddRow(c, "CL антикрила", _cWingCl = Num(-4, 4, -1.0m, 2, 0.1m));
        AddRow(c, "CD антикрила", _cWingCd = Num(0, 2, 0.12m, 3, 0.01m));

        var a = AddGroup(side, "Літак");
        _pPlaneBox = (Card)a.Parent!;
        AddRow(a, "Маса, кг", _aMass = Num(1, 1_000_000, 1100, 0, 50));
        AddRow(a, "Площа крила, м²", _aArea = Num(0.1m, 2000, 16.2m, 2, 0.5m));
        AddRow(a, "Подовження λ", _aAr = Num(1, 50, 7.3m, 2, 0.1m));
        AddRow(a, "CD0 (без підйомної сили)", _aCd0 = Num(0.005m, 0.5m, 0.032m, 4, 0.001m));
        AddRow(a, "Коеф. Освальда e", _aE = Num(0.3m, 1, 0.75m, 3, 0.01m));
        AddRow(a, "CLmax", _aClMax = Num(0.3m, 4, 1.6m, 2, 0.05m));
        AddRow(a, "Потужність, кВт", _aPower = Num(0, 100000, 120, 0, 5));
        AddRow(a, "ККД лопатей гвинта", _aEta = Num(0.3m, 1, 0.85m, 2, 0.01m));
        AddRow(a, "Діаметр гвинта, м", _aProp = Num(0.1m, 10, 1.9m, 2, 0.05m));
        AddRow(a, "Висота польоту, м", _aAlt = Num(0, 20000, 0, 0, 500));
        AddRow(a, "Висота для планування, м", _aGlideH = Num(1, 20000, 1000, 0, 100));

        var r = AddGroup(side, "Розрахунок");
        _pFromResult = Btn("Коефіцієнти з розрахунку / VLM", S(300));
        _pRun = Btn("▶ Розрахувати характеристики", S(300));
        Primary(_pRun);
        AddFull(r, _pFromResult);
        AddFull(r, _pRun);
        AddFull(r, _pInfo = InfoLabel());

        (_pChart, _pMode, var host) = ChartWithModes(CarModes);
        main.Controls.Add(host);

        _pKind.SelectedIndexChanged += (_, _) => OnPerfKindChanged();
        _pMode.SelectedIndexChanged += (_, _) => UpdatePerfChart();
        _pRun.Click += (_, _) => SafeRun(RunPerformance);
        _pFromResult.Click += (_, _) => SafeRun(PerfFromResults);
        OnPerfKindChanged();
        return tab;
    }

    private bool PerfIsCar => _pKind.SelectedIndex == 0;

    private void OnPerfKindChanged()
    {
        _pCarBox.Visible = PerfIsCar;
        _pPlaneBox.Visible = !PerfIsCar;
        _pMode.Items.Clear();
        _pMode.Items.AddRange(PerfIsCar ? CarModes : PlaneModes);
        _pMode.SelectedIndex = 0;
        _pInfo.Text = PerfIsCar
            ? "Кнопка вище бере CD, CL і мідель з розрахунку панельним методом (кузов) — або задайте свої."
            : "Кнопка вище бере площу, подовження, e, CLmax і профільний опір з вкладки «Крило 3D (VLM)».";
        UpdatePerfChart();
    }

    private void PerfFromResults()
    {
        static decimal Fit(NumericUpDown n, double v) => Math.Clamp((decimal)v, n.Minimum, n.Maximum);
        if (PerfIsCar)
        {
            var res = _result ?? throw new InvalidOperationException("Спочатку виконайте розрахунок (▶ Розрахувати) для кузова.");
            double sref = res.Chord * res.Span;
            _cCd.Value = Fit(_cCd, res.CDFrontal);
            _cArea.Value = Fit(_cArea, res.FrontalArea);
            _cCl.Value = Fit(_cCl, res.CL3D * sref / res.FrontalArea);
            _status.Text = $"Взято з розрахунку: CD = {res.CDFrontal:0.000}, A = {res.FrontalArea:0.00} м², CL = {res.CL3D * sref / res.FrontalArea:0.000}";
            if (Kind == Core.Geometry.ShapeKind.CarBody && _csWing.Checked)
            {
                var (wcl, wcd, warea) = Core.Geometry.CarLoft.RearWingAero(ReadCarShape(), ReadFlow());
                _cWing.Checked = true;
                _cWingArea.Value = Fit(_cWingArea, warea);
                _cWingCl.Value = Fit(_cWingCl, wcl);
                _cWingCd.Value = Fit(_cWingCd, wcd);
                _status.Text += $"; антикрило: S = {warea:0.00} м², CL = {wcl:0.00}, CD = {wcd:0.000}";
            }
        }
        else
        {
            var v = _vlm ?? throw new InvalidOperationException("Спочатку розрахуйте крило на вкладці «Крило 3D (VLM)».");
            _aArea.Value = Fit(_aArea, v.Wing.Area);
            _aAr.Value = Fit(_aAr, v.Wing.AspectRatio);
            _aE.Value = Fit(_aE, double.IsFinite(v.Oswald) ? v.Oswald * 0.85 : 0.75);
            _aCd0.Value = Fit(_aCd0, v.Polar.Count > 0 ? v.Polar.Min(p => p.CDp) + 0.015 : v.CDp + 0.015);
            if (double.IsFinite(v.CLMax)) _aClMax.Value = Fit(_aClMax, v.CLMax);
            _status.Text = "Взято з VLM: S, λ, e (× 0.85 на фюзеляж), CD0 = профільний + 0.015 (фюзеляж, оперення), CLmax.";
        }
    }

    private void RunPerformance()
    {
        var sb = new StringBuilder();
        if (PerfIsCar)
        {
            var c = new CarParams
            {
                Mass = D(_cMass), Cd = D(_cCd), FrontalArea = D(_cArea), Cl = D(_cCl), CenterOfPressure = D(_cCop),
                PowerKw = D(_cPower), DrivetrainEfficiency = D(_cEta), RollingResistance = D(_cCrr), TireMu = D(_cMu),
                Drive = _cDrive.SelectedIndex switch { 1 => DriveLayout.Front, 2 => DriveLayout.AllWheel, _ => DriveLayout.Rear },
                FrontWeightFraction = D(_cFront), Wheelbase = D(_cBase), CgHeight = D(_cCg), EngineEfficiency = D(_cEngine),
                WingArea = _cWing.Checked ? D(_cWingArea) : 0, WingCl = D(_cWingCl), WingCd = D(_cWingCd),
                AirDensity = ReadFluid().Density,
            };
            var p = CarDynamics.Analyze(c);
            _carPerf = p;
            static string T(double t) => double.IsFinite(t) ? $"{t:0.00} с" : "—";
            sb.AppendLine($"Макс. швидкість: {p.TopSpeed * 3.6:0} км/год ({p.TopSpeed:0.0} м/с)");
            sb.AppendLine($"Розгін 0–100: {T(p.Time0To100)};  0–200: {T(p.Time0To200)}");
            sb.AppendLine($"402 м (¼ милі): {T(p.QuarterMileTime)}" + (double.IsFinite(p.QuarterMileSpeed) ? $", {p.QuarterMileSpeed * 3.6:0} км/год" : ""));
            sb.AppendLine($"Пробуксовка (обмеження зчепленням) до {p.TractionLimitedUntil * 3.6:0} км/год");
            sb.AppendLine($"Гальмівний шлях 100→0: {p.Braking100To0:0.0} м");
            foreach (double kmh in new[] { 100.0, 200.0 })
            {
                double v = kmh / 3.6;
                sb.AppendLine($"При {kmh:0} км/год: опір {p.DragAt(v):0} Н, притиск {p.DownforceAt(v):0} Н, " +
                              $"потужність на опір повітря {p.DragAt(v) * v / 1000:0.0} кВт");
            }
            sb.AppendLine($"Витрата: 90 км/год — {CarDynamics.FuelConsumption(c, 25):0.0} л/100 км; 130 км/год — {CarDynamics.FuelConsumption(c, 130 / 3.6):0.0} л/100 км");
            foreach (var n in p.Notes) sb.AppendLine("• " + n);
            _status.Text = $"Авто: Vmax = {p.TopSpeed * 3.6:0} км/год, 0–100 за {T(p.Time0To100)}";
        }
        else
        {
            var ap = new AircraftParams
            {
                Mass = D(_aMass), WingArea = D(_aArea), AspectRatio = D(_aAr), Cd0 = D(_aCd0), Oswald = D(_aE), ClMax = D(_aClMax),
                PowerKw = D(_aPower), PropEfficiency = D(_aEta), PropDiameter = D(_aProp), Altitude = D(_aAlt),
            };
            var p = FlightPerformance.Analyze(ap);
            _planePerf = p;
            static string K(double v) => $"{v:0.0} м/с ({v * 3.6:0} км/год)";
            sb.AppendLine($"Густина на висоті {ap.Altitude:0} м: {p.Density:0.000} кг/м³");
            sb.AppendLine($"Швидкість звалювання: {K(p.StallSpeed)}");
            sb.AppendLine($"Найвигідніша (макс. L/D = {p.MaxLiftToDrag:0.0}): {K(p.MinDragSpeed)}");
            sb.AppendLine($"Економічна (мін. потужність): {K(p.MinPowerSpeed)}");
            sb.AppendLine($"Макс. вертикальна швидкість: {p.MaxClimbRate:0.00} м/с при {K(p.BestClimbSpeed)}");
            sb.AppendLine($"Макс. горизонтальна швидкість: {K(p.MaxSpeed)}");
            sb.AppendLine($"Практична стеля (ВШ = 0.5 м/с): {p.ServiceCeiling:0} м");
            sb.AppendLine($"Планування без двигуна: мін. зниження {p.MinSinkRate:0.00} м/с; з {D(_aGlideH):0} м — " +
                          $"{p.GlideRangePerKm * D(_aGlideH) / 1000:0.0} км (штиль)");
            foreach (var n in p.Notes) sb.AppendLine("• " + n);
            _status.Text = $"Літак: Vs = {p.StallSpeed:0.0} м/с, ВШmax = {p.MaxClimbRate:0.0} м/с, Vmax = {p.MaxSpeed:0.0} м/с";
        }
        _pInfo.Text = sb.ToString();
        UpdatePerfChart();
        UpdateReport();
    }

    private void UpdatePerfChart()
    {
        if (PerfIsCar)
        {
            var p = _carPerf;
            if (p == null) { _pChart.Clear(); return; }
            var v = p.Speeds.Select(s => s.V * 3.6).ToArray();
            string t = $"Автомобіль: Vmax = {p.TopSpeed * 3.6:0} км/год";
            switch (_pMode.SelectedIndex)
            {
                case 0:
                    _pChart.SetData(t, "V, км/год", "P, кВт", false,
                        new ChartSeries("Опір повітря (на колесах)", v, p.Speeds.Select(s => s.AeroPowerKw).ToArray(), Blue),
                        new ChartSeries("Опір коченню", v, p.Speeds.Select(s => s.RollPowerKw).ToArray(), Green),
                        new ChartSeries("Потрібна від двигуна", v, p.Speeds.Select(s => s.EnginePowerKw).ToArray(), Red),
                        new ChartSeries("Потужність двигуна", new[] { v[0], v[^1] }, new[] { D(_cPower), D(_cPower) }, Color.Gray));
                    break;
                case 1:
                    _pChart.SetData(t, "t, с", "V, км/год", false,
                        new ChartSeries("Розгін", p.Acceleration.Select(a => a.T).ToArray(), p.Acceleration.Select(a => a.V * 3.6).ToArray(), Red));
                    break;
                case 2:
                    _pChart.SetData(t, "V, км/год", "притискна сила, Н", false,
                        new ChartSeries("Передня вісь", v, p.Speeds.Select(s => s.DownforceFront).ToArray(), Blue),
                        new ChartSeries("Задня вісь", v, p.Speeds.Select(s => s.DownforceRear).ToArray(), Red));
                    break;
                case 3:
                    _pChart.SetData(t, "V, км/год", "a_бічне, g", false,
                        new ChartSeries("Макс. бічне прискорення", v, p.Speeds.Select(s => s.LateralG).ToArray(), Green));
                    break;
                default:
                    _pChart.SetData(t, "V, км/год", "л / 100 км", false,
                        new ChartSeries("Витрата на сталій швидкості", v, p.Speeds.Select(s => s.FuelL100).ToArray(), Orange));
                    break;
            }
        }
        else
        {
            var p = _planePerf;
            if (p == null) { _pChart.Clear(); return; }
            var v = p.Speeds.Select(s => s.V).ToArray();
            string t = $"Літак: Vs = {p.StallSpeed:0.0} м/с, L/Dmax = {p.MaxLiftToDrag:0.0}";
            switch (_pMode.SelectedIndex)
            {
                case 0:
                    _pChart.SetData(t, "V, м/с", "P, кВт", false,
                        new ChartSeries("Потрібна", v, p.Speeds.Select(s => s.PowerRequiredKw).ToArray(), Red),
                        new ChartSeries("Наявна (гвинт)", v, p.Speeds.Select(s => s.PowerAvailableKw).ToArray(), Blue));
                    break;
                case 1:
                    _pChart.SetData(t, "V, м/с", "Vy, м/с", false,
                        new ChartSeries("Вертикальна швидкість", v, p.Speeds.Select(s => s.ClimbRate).ToArray(), Green));
                    break;
                case 2:
                    _pChart.SetData(t, "V, м/с", "D, Н", false, new ChartSeries("Опір", v, p.Speeds.Select(s => s.Drag).ToArray(), Red));
                    break;
                default:
                    _pChart.SetData(t, "V, м/с", "швидкість зниження, м/с", true,
                        new ChartSeries("Поляра планування", v, p.Speeds.Select(s => s.SinkRate).ToArray(), Orange));
                    break;
            }
        }
    }
}
