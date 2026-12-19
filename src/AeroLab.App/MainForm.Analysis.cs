using System.Text;
using AeroLab.App.Controls;
using AeroLab.Core.Physics;
using AeroLab.Core.Solvers;

namespace AeroLab.App;

/// <summary>Розрахунки панельним методом, поляра, серія швидкостей, графіки та звіт.</summary>
public sealed partial class MainForm
{
    private static readonly Color Blue = Color.FromArgb(31, 119, 180);
    private static readonly Color Red = Color.FromArgb(214, 39, 40);
    private static readonly Color Green = Color.FromArgb(44, 160, 44);
    private static readonly Color Orange = Color.FromArgb(255, 127, 14);
    private string _polarInfo = "", _speedInfo = "";

    private async Task RunAnalysisAsync()
    {
        if (_busy) return;
        try
        {
            _body = BuildBody();
            var body = _body;
            var flow = ReadFlow();
            var settings = ReadSettings();
            SetBusy(true, "Розрахунок панельним методом і поля потоку…");
            var (result, field) = await Task.Run(() =>
            {
                var r = AeroAnalyzer.Analyze(body, flow, settings);
                return (r, AeroAnalyzer.SampleField(r));
            });
            _result = result;
            _panelField = field;
            if (_cmbFieldSource.SelectedIndex != 0) _cmbFieldSource.SelectedIndex = 0; else ShowField();
            UpdateCpChart();
            UpdateReport();
            _status.Text = $"{result.BodyName}: CL = {result.CL:0.0000}, CD = {result.CD:0.00000}, " +
                           $"CM = {result.CM:0.0000}, Re = {result.Reynolds:0.##E+0}";
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); }
    }

    private async Task RunPolarAsync()
    {
        if (_busy) return;
        try
        {
            _body = BuildBody();
            var body = _body;
            var flow = ReadFlow();
            var settings = ReadSettings();
            double a0 = (double)_numAlphaFrom.Value, a1 = (double)_numAlphaTo.Value, da = (double)_numAlphaStep.Value;
            SetBusy(true, "Побудова поляри…");
            var progress = new Progress<double>(p => _progress.Value = (int)(p * 100));
            _polar = await Task.Run(() => AeroAnalyzer.Polar(body, flow.Fluid, flow.Velocity, a0, a1, da, settings, progress));
            _polarInfo = $"{body.Name}, V = {flow.Velocity:G4} м/с, Re = {flow.Reynolds(body.ReferenceLength):0.##E+0}" +
                         (settings.FiniteSpan && body.IsLifting ? $", крило розмахом {body.Span:G4} м" : ", 2D");
            UpdatePolarChart();
            _tabs.SelectedTab = _tabPolar;
            var best = _polar.Where(p => double.IsFinite(p.LiftToDrag)).MaxBy(p => p.LiftToDrag);
            var clmax = _polar.MaxBy(p => p.CL);
            _status.Text = $"Поляра: {_polar.Count} точок; CLmax = {clmax?.CL:0.000} при α = {clmax?.AlphaDeg:0.#}°; " +
                           $"max L/D = {best?.LiftToDrag:0.0} при α = {best?.AlphaDeg:0.#}°";
            UpdateReport();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); }
    }

    private async Task RunSpeedAsync()
    {
        if (_busy) return;
        try
        {
            _body = BuildBody();
            var body = _body;
            var flow = ReadFlow();
            var settings = ReadSettings();
            double v0 = (double)_numVFrom.Value, v1 = (double)_numVTo.Value, dv = (double)_numVStep.Value;
            if (v1 < v0) throw new ArgumentException("Кінцева швидкість має бути не меншою за початкову.");
            SetBusy(true, "Серія розрахунків за швидкістю…");
            var progress = new Progress<double>(p => _progress.Value = (int)(p * 100));
            _speed = await Task.Run(() => AeroAnalyzer.SpeedSweep(body, flow.Fluid, flow.AlphaDeg, v0, v1, dv, settings, progress));
            _speedInfo = $"{body.Name}, α = {flow.AlphaDeg:0.##}°, {flow.Fluid.Name}";
            UpdateSpeedChart();
            _tabs.SelectedTab = _tabSpeed;
            _status.Text = $"Серія: {_speed.Count} точок, V = {v0}…{v1} м/с";
            UpdateReport();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); }
    }

    /// <summary>live = true — черговий кадр живого розрахунку (шкала кольорів згладжується, частинки не перезапускаються).</summary>
    private void ShowField(bool live = false)
    {
        if (_cmbFieldSource.SelectedIndex == 1)
        {
            if (_lbm != null && _lbmField != null)
                _fieldView.SetField(_lbmField, _lbmBody?.Points,
                    $"Аеротруба LBM D2Q9 · Re(LBM) = {_lbm.ReynoldsEffective:0} · ітерація {_lbm.Iteration:N0}", live);
            else
                _fieldView.SetField(null, _lbmBody?.Points ?? _result?.WindBody?.Points, "LBM не запущено — натисніть «Старт» у розділі 4.");
        }
        else if (_result != null && _panelField != null)
        {
            _fieldView.SetField(_panelField, _result.WindBody!.Points,
                $"Потенціальний потік (панельний метод) · {_result.BodyName} · α = {_result.AlphaDeg:0.##}° · CL = {_result.CL:0.000}");
        }
        else if (_body != null)
        {
            var wind = AeroAnalyzer.ToWindFrame(_body, (double)_numAlpha.Value);
            _fieldView.SetField(null, wind.Points, $"Геометрія: {_body.Name}");
        }
    }

    private void UpdateCpChart()
    {
        if (_result == null && _cpExp == null) { _cpChart.Clear(); return; }
        var series = new List<ChartSeries>();
        string title = "Розподіл Cp (вісь Cp інвертована)";
        if (_result != null)
        {
            var up = _result.Cp.Where(p => p.Upper).OrderBy(p => p.X).ToList();
            var lo = _result.Cp.Where(p => !p.Upper).OrderBy(p => p.X).ToList();
            var sep = _result.Cp.Where(p => p.Separated).ToList();
            title = $"Розподіл Cp: {_result.BodyName}, α = {_result.AlphaDeg:0.##}°, Re = {_result.Reynolds:0.##E+0}, M = {_result.Mach:0.00} (вісь Cp інвертована)";
            series.Add(new ChartSeries("Верхня поверхня", up.Select(p => p.X).ToArray(), up.Select(p => p.Cp).ToArray(), Blue));
            series.Add(new ChartSeries("Нижня поверхня", lo.Select(p => p.X).ToArray(), lo.Select(p => p.Cp).ToArray(), Red));
            series.Add(new ChartSeries("Зона відриву (базовий тиск)", sep.Select(p => p.X).ToArray(), sep.Select(p => p.Cp).ToArray(),
                                       Color.Gray, markers: true, line: false));
            if (_result.Mach >= 0.3 && _result.Mach < 1 && double.IsFinite(_result.MachCritical))
            {
                double cpc = Core.Physics.GasDynamics.CpCritical(_result.Mach);
                series.Add(new ChartSeries($"Cp* (звукова швидкість, M = {_result.Mach:0.00})", new[] { 0.0, 1.0 }, new[] { cpc, cpc }, Orange));
            }
        }
        if (_cpExp is { } e)
            series.Add(new ChartSeries($"Експеримент: {e.Name}", e.X, e.Cp, Color.Black, markers: true, line: false));
        _cpChart.SetData(title, "x / c", "Cp", invertY: true, series.ToArray());
    }

    private void UpdatePolarChart()
    {
        if (_polar.Count == 0 && _polarCompare.Count == 0 && _polarExp == null) { _polarChart.Clear(); return; }
        int mode = _cmbPolarMode.SelectedIndex;
        var main = mode switch { 1 => Red, 2 => Green, 3 => Orange, _ => Blue };
        var series = new List<ChartSeries>();
        for (int i = 0; i < _polarCompare.Count; i++)
            series.Add(PolarSeries(_polarCompare[i].Data, $"{i + 1}: {_polarCompare[i].Label}", ComparePalette[i % ComparePalette.Length], mode, false));
        if (_polar.Count > 0) series.Add(PolarSeries(_polar, _polarCompare.Count > 0 || _polarExp != null ? $"Поточна: {_polarInfo}" : "", main, mode, true));
        if (_polarExp is { } e)
        {
            var (x, y, _, _) = PolarAxes(mode, e.A, e.Cl, e.Cd, e.Cm);
            series.Add(new ChartSeries($"Експеримент: {e.Name}", x, y, Color.Black, markers: true, line: false));
        }
        var (_, _, xl, yl) = PolarAxes(mode, Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>());
        string t = _polar.Count > 0 ? $"Поляра: {_polarInfo}" : "Порівняння поляр";
        _polarChart.SetData(t, xl, yl, false, series.ToArray());
    }

    private void UpdateSpeedChart()
    {
        if (_speed.Count == 0) { _speedChart.Clear(); return; }
        var v = _speed.Select(p => p.Velocity).ToArray();
        string t = $"Серія за швидкістю: {_speedInfo}";
        switch (_cmbSpeedMode.SelectedIndex)
        {
            case 0: _speedChart.SetData(t, "V, м/с", "D, Н", false, new ChartSeries("Опір", v, _speed.Select(p => p.Drag).ToArray(), Red, true)); break;
            case 1: _speedChart.SetData(t, "V, м/с", "L, Н", false, new ChartSeries("Підйомна сила", v, _speed.Select(p => p.Lift).ToArray(), Blue, true)); break;
            case 2:
                _speedChart.SetData(t, "Re", "CD", false,
                    new ChartSeries("CD(Re)", _speed.Select(p => p.Reynolds).ToArray(), _speed.Select(p => p.CD).ToArray(), Green, true));
                break;
            default:
                _speedChart.SetData(t, "V, м/с", "CD (за міделем)", false,
                    new ChartSeries("CD міделя", v, _speed.Select(p => p.DragFrontalCoefficient).ToArray(), Orange, true));
                break;
        }
    }

    private void UpdateReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== AeroLab — звіт розрахунку ===");
        sb.AppendLine($"Дата: {DateTime.Now:yyyy-MM-dd HH:mm}");
        if (_body != null)
        {
            sb.AppendLine();
            sb.AppendLine($"Об'єкт:            {_body.Name}{(_body.IsLifting ? " (гостра задня кромка, умова Кутти)" : " (без циркуляції)")}");
            sb.AppendLine($"Хорда / довжина:   {_body.ReferenceLength:G5} м;  висота: {_body.Height:G5} м;  розмах: {_body.Span:G5} м");
            sb.AppendLine($"Площа перерізу:    {_body.Area:G5} м²;  панелей: {_body.Count}");
            if (_meshInfo != null && Kind == Core.Geometry.ShapeKind.ImportedMesh)
                sb.AppendLine($"3D-модель:         {_meshInfo.Triangles:N0} трикутників; площа поверхні {_meshInfo.SurfaceArea:G5}; " +
                              $"об'єм {_meshInfo.Volume:G5}; мідель {_meshInfo.FrontalArea:G5} (до масштабу)");
        }
        var r = _result;
        if (r != null)
        {
            sb.AppendLine();
            sb.AppendLine($"Середовище:        {r.FluidName}: ρ = {r.Density:G5} кг/м³, μ = {r.Viscosity:G4} Па·с");
            sb.AppendLine($"Потік:             V = {r.Velocity:G5} м/с, α = {r.AlphaDeg:0.##}°, q∞ = {r.DynamicPressure:G5} Па");
            sb.AppendLine($"Число Рейнольдса:  Re = {r.Reynolds:0.###E+0} ({FlowRegimes.Describe(r.Regime)} режим; модель ПШ: {r.Transition})");
            sb.AppendLine($"Число Маха:        M = {r.Mach:0.0000} ({FlowRegimes.DescribeMach(r.Mach)})");
            sb.AppendLine($"Стисливість:       {r.CompressibilityModel}; Mкр = {Fmt(r.MachCritical)}; хвильовий CD = {r.CDWave:0.00000}");
            sb.AppendLine();
            sb.AppendLine("--- 2D-коефіцієнти (на одиницю розмаху, база — хорда) ---");
            sb.AppendLine($"CL  = {r.CL,10:0.00000}     (нев'язкий: {r.CLInviscid:0.00000}{(r.ViscousIterations > 0 ? $"; в'язко-нев'язка взаємодія: {r.ViscousIterations} ітер." : "")})");
            sb.AppendLine($"CD  = {r.CD,10:0.00000}     (тертя + форма: {r.CDFriction:0.00000}; тиск від відриву: {r.CDPressure:0.00000})");
            sb.AppendLine($"CM  = {r.CM,10:0.00000}     (відносно c/4, «+» — на кабрування)");
            sb.AppendLine($"L/D = {r.LiftToDrag,10:0.00}");
            sb.AppendLine($"Перехід ПШ:  верх x/c = {Fmt(r.XTransitionUpper)}, низ x/c = {Fmt(r.XTransitionLower)}");
            sb.AppendLine($"Відрив:      верх x/c = {Fmt(r.XSeparationUpper)}, низ x/c = {Fmt(r.XSeparationLower)}");
            sb.AppendLine($"Сили на 1 м розмаху: L' = {r.LiftPerSpan:G5} Н/м, D' = {r.DragPerSpan:G5} Н/м, M' = {r.MomentPerSpan:G5} Н·м/м");
            sb.AppendLine();
            sb.AppendLine($"--- 3D-оцінка (розмах {r.Span:G4} м{(ReadSettings().FiniteSpan ? ", з поправками" : ", екструзія перерізу")}) ---");
            sb.AppendLine($"CL = {r.CL3D:0.0000}, CD = {r.CD3D:0.00000}");
            sb.AppendLine($"Підйомна сила L = {r.Lift3D:G5} Н, сила опору D = {r.Drag3D:G5} Н");
            sb.AppendLine($"Площа міделя = {r.FrontalArea:G5} м²,  CD за міделем = {r.CDFrontal:0.0000}");
            if (r.Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Примітки:");
                foreach (var w in r.Warnings) sb.AppendLine(" • " + w);
            }
        }
        if (_polar.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"--- Поляра: {_polarInfo} ---");
            sb.AppendLine("   α, °        CL          CD          CM       L/D   відрив(верх)");
            foreach (var p in _polar)
                sb.AppendLine($"{p.AlphaDeg,7:0.##} {p.CL,10:0.0000} {p.CD,11:0.00000} {p.CM,11:0.0000} {p.LiftToDrag,9:0.0} {Fmt(p.XSepUpper),10}");
        }
        if (_speed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"--- Серія за швидкістю: {_speedInfo} ---");
            sb.AppendLine("  V, м/с        Re        M        CL         CD        L, Н         D, Н");
            foreach (var p in _speed)
                sb.AppendLine($"{p.Velocity,8:0.##} {p.Reynolds,10:0.00E+0} {p.Mach,8:0.000} {p.CL,9:0.0000} {p.CD,10:0.00000} {p.Lift,11:G5} {p.Drag,12:G5}");
        }
        if (_lbm != null)
        {
            var (cd, cl) = _lbm.Averaged();
            sb.AppendLine();
            sb.AppendLine("--- Аеротруба LBM ---");
            sb.AppendLine($"Re(LBM) = {_lbm.ReynoldsEffective:0}, ітерацій: {_lbm.Iteration:N0}, t·U/c = {_lbm.ConvectiveTime:0.0}");
            sb.AppendLine($"Середні: Cd = {cd:0.0000}, Cl = {cl:0.0000} (2D, база — хорда)");
        }
        if (_vlm is { } v)
        {
            sb.AppendLine();
            sb.AppendLine($"--- Крило 3D (VLM): NACA {v.Wing.Naca}, b = {v.Wing.Span:G4} м, c0 = {v.Wing.RootChord:G4} м, звуження {v.Wing.TaperRatio:0.##}, " +
                          $"стрілоподібність {v.Wing.SweepDeg:0.#}°, V {v.Wing.DihedralDeg:0.#}°, закрутка {v.Wing.TwistTipDeg:0.#}° ---");
            sb.AppendLine($"S = {v.Wing.Area:G4} м², λ = {v.Wing.AspectRatio:0.00}; α = {v.AlphaDeg:0.##}°: CL = {v.CL:0.0000}, CDi = {v.CDi:0.00000}, " +
                          $"CDp = {v.CDp:0.00000}, L/D = {v.LiftToDrag:0.0}, e = {v.Oswald:0.000}");
            sb.AppendLine($"CLα = {v.LiftSlope:0.000} 1/рад, фокус {v.NeutralPointMac * 100:0.0}% САХ, зрив з α = {v.AlphaStall:0.0}° (CLmax ≈ {v.CLMax:0.00}) " +
                          $"на y/(b/2) = {v.StallStationEta:0.00}; L = {v.Lift:G5} Н, D = {v.Drag:G5} Н");
        }
        if (_traj is { } tr)
        {
            sb.AppendLine();
            sb.AppendLine($"--- Траєкторія: {_tKind.Text} ---");
            sb.AppendLine($"Дальність {tr.Range:G5} м (без опору {tr.VacuumRange:G5} м), висота {tr.MaxHeight:G5} м, час {tr.FlightTime:G4} с, " +
                          $"знос {tr.Drift:G4} м, швидкість удару {tr.ImpactSpeed:G4} м/с");
        }
        if (_carPerf is { } cp)
            sb.AppendLine($"\n--- Автомобіль ---\nVmax = {cp.TopSpeed * 3.6:0} км/год; 0–100 за {cp.Time0To100:0.00} с; гальмування 100→0: {cp.Braking100To0:0.0} м");
        if (_planePerf is { } pp)
            sb.AppendLine($"\n--- Літак ---\nVs = {pp.StallSpeed:0.0} м/с; L/Dmax = {pp.MaxLiftToDrag:0.0} при {pp.MinDragSpeed:0.0} м/с; " +
                          $"ВШmax = {pp.MaxClimbRate:0.00} м/с; Vmax = {pp.MaxSpeed:0.0} м/с; стеля {pp.ServiceCeiling:0} м");
        if (_rotor is { } ro)
        {
            var p = ro.Point;
            sb.AppendLine();
            sb.AppendLine(ro.Rotor.Mode == RotorMode.Propeller
                ? $"--- Гвинт D = {ro.Rotor.Diameter:G3} м, {ro.Rotor.Blades} лоп., NACA {ro.Rotor.Naca} ---\nV = {p.V:G4} м/с, {p.Rpm:0} об/хв: T = {p.Thrust:G5} Н, P = {p.Power / 1000:G4} кВт, η = {p.Efficiency:0.000}, J = {p.AdvanceOrTsr:0.000}"
                : $"--- Вітряк D = {ro.Rotor.Diameter:G3} м, {ro.Rotor.Blades} лоп., NACA {ro.Rotor.Naca} ---\nV = {p.V:G4} м/с, {p.Rpm:0} об/хв: P = {p.Power / 1000:G4} кВт, Cp = {p.CP:0.000}, λ = {p.AdvanceOrTsr:0.00}");
        }
        if (_lbm3 is { Actuator: { } act } l3 && act.History.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"--- Ротор у 3D-трубі (лінії сил, {l3.Backend}, сітка {l3.Nx}×{l3.Ny}×{l3.Nz}, {act.Revolutions(l3.Iteration):0.0} об.) ---");
            sb.AppendLine(RotorTunnelInfo(l3, act).Split('\n').Skip(1).Aggregate((a, b) => a + "\n" + b));
        }
        if (_opt is { } o)
            sb.AppendLine($"\n--- Оптимізація профілю ---\n{o.ObjectiveName}: {o.InitialObjective:0.###} → NACA {o.BestCode}: {o.CodeObjective:0.###} " +
                          $"(неперервний оптимум {o.Best.Describe()}: {o.BestObjective:0.###})");
        _txtReport.Text = sb.ToString();
    }

    private static string Fmt(double v) => double.IsFinite(v) ? v.ToString("0.000") : "—";
}
