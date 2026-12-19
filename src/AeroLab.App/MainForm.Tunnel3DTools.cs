using AeroLab.App.Controls;
using AeroLab.App.Rendering;
using AeroLab.App.Ui;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;
using AeroLab.Gpu;

namespace AeroLab.App;

/// <summary>
/// Інструменти 3D-труби: димові зонди (клік у сцені), базовий прогін і порівняння з ним (ΔCD, ΔCL, ΔCp на поверхні),
/// фото 4K, відео MP4 і аеромапа — серія прогонів за кутом антикрила, кліренсом або кутом атаки.
/// </summary>
public sealed partial class MainForm
{
    private Button _btn3DProbe = null!, _btn3DProbeClear = null!, _btn3DBase = null!, _btn3DBaseClear = null!;
    private Button _btn3DSweep = null!, _btn3DPhoto = null!, _btn3DVideo = null!;
    private readonly List<Vec3> _probes3 = new();
    private Mp4Writer? _video3D;
    private readonly System.Windows.Forms.Timer _video3DTimer = new() { Interval = 33 };
    private int _videoDropped;

    /// <summary>Збережений базовий прогін для порівняння: коефіцієнти, сили на осях, поле тиску й розміщення моделі.</summary>
    private sealed record Tunnel3DBase(string Name, Lbm3DSample Coeffs, double QA, (double Front, double Rear)? Axles,
                                       FlowField3D Field, GridTransform Transform, double T);

    /// <summary>
    /// Нижче цього t·U/L слід ще коливається повільно: на купе середній CL за коротким вікном «гуляє» на ±0.05,
    /// тобто більше, ніж ефект кута антикрила (−0.04 між 0° і 10° на сітці 3 млн).
    /// </summary>
    private const double CompareMinT = 8;
    private Tunnel3DBase? _base3;

    private void Build3DToolButtons()
    {
        _btn3DProbe = Btn("✦ Димовий зонд", S(146));
        _btn3DProbeClear = Btn("✕ Зонди", S(84));
        _btn3DBase = Btn("☆ Зберегти як базу", S(168));
        _btn3DBaseClear = Btn("✕ База", S(76));
        _btn3DSweep = Btn("Аеромапа…", S(112));
        _btn3DPhoto = Btn("Фото 4K", S(96));
        _btn3DVideo = Btn("● Відео MP4", S(126));
        if (_btn3DPhoto is ThemedButton tp) tp.Glyph = Glyphs.Camera;
        _btn3DProbeClear.Enabled = _btn3DBaseClear.Enabled = false;
        foreach (var (c, tip) in new (Control, string)[]
                 {
                     (_btn3DProbe, "Режим димового зонда: клікніть по тілу, площині або простору перед ним — звідти піде окремий " +
                                   "світловий струмінь, як від димової палички в аеротрубі. Швидкість і тиск у точці — у рядку стану."),
                     (_btn3DProbeClear, "Прибрати всі димові зонди."),
                     (_btn3DBase, "Запам'ятати поточний прогін як базу: далі для нового варіанта форми показуються ΔCD, ΔCL, " +
                                  "зміна притиску на осях, а поверхня «ΔCp до бази» фарбується різницею тиску."),
                     (_btn3DBaseClear, "Забути базовий прогін."),
                     (_btn3DSweep, "Аеромапа: серія прогонів за кутом антикрила, кліренсом або кутом атаки — притиск, опір, якість і аеробаланс."),
                     (_btn3DPhoto, "Зберегти кадр 3D-труби у 4K (3840×2160, PNG)."),
                     (_btn3DVideo, "Запис відео MP4 (1920×1080, 30 кадрів/с) засобами Windows; ще раз — зупинити й зберегти."),
                 })
            Theme.Tips.SetToolTip(c, tip);
    }

    private void Wire3DTools()
    {
        _btn3DProbe.Click += (_, _) => SetProbeMode(!_view3D.PickMode);
        _btn3DProbeClear.Click += (_, _) =>
        {
            _probes3.Clear();
            _btn3DProbeClear.Enabled = false;
            Rebuild3DScene(false);
            Update3DAnimation();
        };
        _view3D.Picked += (_, e) => SafeRun(() => AddProbe(e));
        _btn3DBase.Click += (_, _) => SafeRun(SaveBase3D);
        _btn3DBaseClear.Click += (_, _) =>
        {
            _base3 = null;
            _btn3DBaseClear.Enabled = false;
            if (_cmb3DSurface.SelectedIndex == 2) _cmb3DSurface.SelectedIndex = 0;
            Update3DInfo();
            Rebuild3DScene(false);
        };
        _cmb3DSurface.SelectedIndexChanged += (_, _) =>
        {
            if (_cmb3DSurface.SelectedIndex == 2 && _base3 == null)
                _status.Text = Lang.T("ΔCp до бази: спершу збережіть прогін кнопкою «☆ Зберегти як базу», потім змініть форму й запустіть знову.");
        };
        _btn3DPhoto.Click += (_, _) => SafeRun(SavePhoto3D);
        _btn3DVideo.Click += async (_, _) => await ToggleVideo3DAsync();
        _video3DTimer.Tick += (_, _) => CaptureVideo3D();
        _btn3DSweep.Click += (_, _) => SafeRun(OpenAeroMap);
        FormClosing += (_, _) => { _video3DTimer.Stop(); _video3D?.Dispose(); };
    }

    // ---------------------------------------------------------------- димові зонди

    private void SetProbeMode(bool on)
    {
        _view3D.PickMode = on;
        if (_btn3DProbe is ThemedButton tb) tb.Kind = on ? ButtonKind.Primary : ButtonKind.Normal;
        if (on) _status.Text = Lang.T("Димовий зонд: клікніть по тілу, площині перерізу або в простір перед тілом (зонд стане в площині симетрії).");
    }

    private void AddProbe(PickEventArgs e)
    {
        var s = _lbm3;
        var f = _field3;
        if (s == null || f == null) { _status.Text = Lang.T("Спершу запустіть 3D-трубу (▶ Старт 3D)."); return; }
        Vec3 p;
        if (e.Hit is { } hit)
            p = e.OnBody ? hit + e.Normal * 1.6 : hit;
        else
        {
            // повз тіло — точка в площині симетрії тіла (або осі ротора)
            double zc = s.Actuator?.Center.Z ?? 0.5 * (s.GridMesh.Bounds().Min.Z + s.GridMesh.Bounds().Max.Z);
            if (Math.Abs(e.Direction.Z) < 1e-6) return;
            double t = (zc - e.Origin.Z) / e.Direction.Z;
            if (t <= 0) return;
            p = e.Origin + e.Direction * t;
        }
        if (p.X < 1 || p.Y < 1 || p.Z < 1 || p.X > s.Nx - 2 || p.Y > s.Ny - 2 || p.Z > s.Nz - 2)
        {
            _status.Text = Lang.T("Зонд поза трубою — клікніть ближче до тіла.");
            return;
        }
        if (_probes3.Count >= 12) _probes3.RemoveAt(0);
        _probes3.Add(p);
        _btn3DProbeClear.Enabled = true;
        var m = s.ToModel(p);
        string at = $"x = {m.X:0.00}, y = {m.Y:0.00}, z = {m.Z:0.00} м";
        _status.Text = f.TrySample(p, out var v)
            ? $"Димовий зонд ({at}): |V|/V∞ = {v.Length:0.00}, Cp = {f.NearestFluid(f.Cp, p):0.00}"
            : $"Димовий зонд ({at}) — біля стінки, струмінь стартує трохи далі від поверхні.";
        Rebuild3DScene(false);
        Update3DAnimation();
    }

    // ---------------------------------------------------------------- база й порівняння

    private void SaveBase3D()
    {
        var s = _lbm3;
        if (s == null || _field3 == null || s.History.Count == 0)
            throw new InvalidOperationException("Немає прогону: запустіть 3D-трубу й дочекайтеся усталення (t·U/L ≈ 3–5).");
        if (s.Actuator != null) throw new InvalidOperationException("Порівняння з базою — для тіл (ротор порівнюється з BEMT).");
        var avg = s.AveragedFull();
        double qa = _lbm3Q * s.FrontalAreaM2;
        _base3 = new Tunnel3DBase(_lbm3Name, avg, qa, AxleCoefficients(s, avg, _lbm3Axles), _field3, s.Transform, s.ConvectiveTime);
        _btn3DBaseClear.Enabled = true;
        _status.Text = $"Базу збережено: «{_lbm3Name}», CD = {avg.Cd:0.000}, CL = {avg.Cl:0.000}. Змініть форму (антикрило, кліренс, кут) і запустіть знову.";
        Update3DInfo();
    }

    /// <summary>Cp базового прогону в точці решітки поточного прогону (через координати моделі).</summary>
    private Func<Vec3, float>? BaseCpFunc(Lbm3DBase s)
    {
        if (_base3 is not { } b || s.Actuator != null) return null;
        var cur = s.Transform;
        var bt = b.Transform;
        var bf = b.Field;
        return p => bf.NearestFluid(bf.Cp, bt.ToGrid(cur.ToModel(p)));
    }

    /// <summary>Рядок порівняння з базою: ΔCD, ΔCL, сили й зміна аеробалансу.</summary>
    private string? BaseCompareText(Lbm3DBase s, Lbm3DSample avg)
    {
        if (_base3 is not { } b || !double.IsFinite(avg.Cd)) return null;
        static string Pct(double now, double was) => Math.Abs(was) > 1e-6 ? $" ({100 * (now / was - 1):+0.0;-0.0;0.0} %)" : "";
        double qa = _lbm3Q * s.FrontalAreaM2;
        double dNow = avg.Cd * qa, dWas = b.Coeffs.Cd * b.QA, lNow = avg.Cl * qa, lWas = b.Coeffs.Cl * b.QA;
        string text = $"Порівняно з базою «{b.Name}»: опір D {dNow:0} Н проти {dWas:0} Н{Pct(dNow, dWas)}, " +
                      $"{(lNow < 0 || lWas < 0 ? $"притиск {-lNow:0} Н проти {-lWas:0} Н" : $"підйомна сила {lNow:0} Н проти {lWas:0} Н")}" +
                      $" (ΔCD·A = {(dNow - dWas) / _lbm3Q:+0.000;-0.000} м², ΔCL·A = {(lNow - lWas) / _lbm3Q:+0.000;-0.000} м²)";
        if (AxleCoefficients(s, avg, _lbm3Axles) is { } a && b.Axles is { } ba)
        {
            // задня вісь — там, де діє антикрило; притиск зі знаком «+», підйом — «−»
            text += $"; притиск задньої осі {-a.Rear * qa:0} Н проти {-ba.Rear * b.QA:0} Н";
            if (avg.Cl < -0.02 && b.Coeffs.Cl < -0.02)
                text += $"; баланс {100 * a.Front / avg.Cl:0} % проти {100 * ba.Front / b.Coeffs.Cl:0} % спереду";
        }
        double tMin = Math.Min(s.ConvectiveTime, b.T);
        if (tMin < CompareMinT)
            text += $". Увага: прогін короткий (t·U/L = {tMin:0.0} < {CompareMinT:0}) — слід ще коливається, і різниця може бути шумом; " +
                    "дайте обом прогонам попрацювати до t·U/L ≈ 10";
        return text;
    }

    // ---------------------------------------------------------------- фото й відео

    private void SavePhoto3D()
    {
        if (_lbm3 == null) throw new InvalidOperationException("Спершу запустіть 3D-трубу (▶ Старт 3D).");
        if (AskSave("Зображення PNG (*.png)|*.png", "aerolab_tunnel3d_4k.png") is not { } path) return;
        UseWaitCursor = true;
        try
        {
            using var bmp = _view3D.RenderToBitmap(3840, 2160);
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            Saved(path);
        }
        finally { UseWaitCursor = false; }
    }

    private async Task ToggleVideo3DAsync()
    {
        try
        {
            if (_video3D == null)
            {
                if (_lbm3 == null) throw new InvalidOperationException("Спершу запустіть 3D-трубу (▶ Старт 3D).");
                if (AskSave("Відео MP4 (*.mp4)|*.mp4", "aerolab_tunnel3d.mp4") is not { } path) return;
                _video3D = new Mp4Writer(path, 1920, 1080, 30);
                _videoDropped = 0;
                _tabs.SelectedTab = _tab3D;
                _btn3DVideo.Text = Lang.T("■ Зберегти відео");
                _video3DTimer.Start();
                return;
            }
            _video3DTimer.Stop();
            var rec = _video3D;
            _video3D = null;
            _btn3DVideo.Text = Lang.T("● Відео MP4");
            _status.Text = Lang.T("Відео: завершення файлу…");
            await rec.FinishAsync();
            int frames = rec.Frames;
            rec.Dispose();
            if (frames == 0) { File.Delete(rec.Path); _status.Text = Lang.T("Відео: кадрів не записано."); return; }
            Saved(rec.Path);
            _status.Text += $" ({frames} кадрів, {frames / 30.0:0.0} с{(_videoDropped > 0 ? $", пропущено {_videoDropped}" : "")})";
        }
        catch (Exception ex)
        {
            _video3DTimer.Stop();
            _video3D?.Dispose();
            _video3D = null;
            _btn3DVideo.Text = Lang.T("● Відео MP4");
            ShowError(ex);
        }
    }

    private void CaptureVideo3D()
    {
        var rec = _video3D;
        if (rec == null) return;
        if (_chkGifOrbit.Checked) _view3D.Orbit(0.012);
        using var bmp = _view3D.RenderToBitmap(rec.Width, rec.Height);
        if (!rec.Add(bmp)) _videoDropped++;
        _btn3DVideo.Text = Lang.T($"■ Зберегти відео ({rec.Frames / 30.0:0.0} с)");
        if (rec.Frames >= 30 * 120) _ = ToggleVideo3DAsync(); // не більше двох хвилин
    }

    // ---------------------------------------------------------------- аеромапа

    private void OpenAeroMap()
    {
        if (_cmb3DObject.SelectedIndex == 1)
            throw new InvalidOperationException("Аеромапа — для тіла з розділу «1. Геометрія» (ротор досліджується серією на вкладці «Гвинт / Вітряк»).");
        Stop3D();
        bool car = Kind == ShapeKind.CarBody;
        var (budget, device) = GridChoice();
        var options = new List<(SweepParam, string, double, double, double)>();
        if (car && _csWing.Checked) options.Add((SweepParam.WingAngle, "Кут антикрила, °", 0, 16, 4));
        if (car || _cmb3DBoundary.SelectedIndex == 2) options.Add((SweepParam.Clearance, "Кліренс, м", 0.06, 0.18, 0.04));
        options.Add((SweepParam.Alpha, "Кут атаки (тангаж), °", -2, 4, 2));
        using var dlg = new AeroMapForm(options, async (param, value, tEnd, progress, ct) =>
        {
            var job = BuildBodyJob(budget, param, value);
            Lbm3DBase solver = await Task.Run<Lbm3DBase>(() =>
                device != null ? new GpuLbm3DSolver(job.Mesh, job.Settings, device) : new Lbm3DSolver(job.Mesh, job.Settings), ct);
            try
            {
                await Task.Run(() =>
                {
                    while (solver.ConvectiveTime < tEnd && !solver.IsUnstable)
                    {
                        ct.ThrowIfCancellationRequested();
                        solver.Step(device != null ? 40 : 10);
                        progress(solver.ConvectiveTime / tEnd);
                    }
                }, ct);
                var avg = solver.AveragedFull(0.5); // друга половина прогону: менше шуму від коливань сліду
                double qa = job.Q * solver.FrontalAreaM2;
                var ax = AxleCoefficients(solver, avg, job.Axles);
                return new AeroMapPoint(value, avg.Cd, avg.Cl, avg.Cd * qa, avg.Cl * qa,
                                        ax is { } a ? a.Front * qa : double.NaN, ax is { } b ? b.Rear * qa : double.NaN, solver.IsUnstable);
            }
            finally { (solver as IDisposable)?.Dispose(); }
        }, $"{_cmb3DRes.Text} · V = {ReadFlow().Velocity:G3} м/с · {(LbmBoundary)_cmb3DBoundary.SelectedIndex switch
        {
            LbmBoundary.MovingGround => "рухома підлога", LbmBoundary.TunnelWalls => "стінки труби", _ => "вільний потік",
        }}");
        dlg.ShowDialog(this);
    }
}
