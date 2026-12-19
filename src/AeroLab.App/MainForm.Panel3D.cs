using AeroLab.App.Controls;
using AeroLab.App.Rendering;
using AeroLab.App.Ui;
using AeroLab.Core.Geometry;
using AeroLab.Core.Solvers;

namespace AeroLab.App;

/// <summary>Вкладка «3D-панелі»: потенціальне обтікання будь-якої 3D-моделі (Гесс–Сміт), Cp на поверхні й лінії течії.</summary>
public sealed partial class MainForm
{
    private TabPage _tabPanel3D = null!;
    private Viewport3D _p3View = null!;
    private LineChart _p3Chart = null!;
    private ComboBox _p3Mode = null!, _p3Body = null!, _p3Panels = null!;
    private CheckBox _p3Ground = null!, _p3Streams = null!;
    private Button _p3Run = null!;
    private Label _p3Info = null!;
    private Panel3DResult? _p3;
    private List<(Vec3[] Points, double[] Speed)> _p3Lines = new();
    private string _p3Name = "";
    private bool _p3Sphere;
    private double _p3Length = 1;
    private CancellationTokenSource? _p3Cts;

    private TabPage BuildPanel3DTab()
    {
        var (tab, side, main) = ToolTab("3D-панелі");
        _tabPanel3D = tab;
        var g = AddGroup(side, "3D-панельний метод");
        _p3Body = Combo(S(150), "З розділу «1. Геометрія»", "Сфера (перевірка з теорією)");
        AddRow(g, "Тіло", _p3Body);
        _p3Panels = Combo(S(150), "800 (швидко)", "1500", "2500 (детально)");
        _p3Panels.SelectedIndex = 1;
        AddRow(g, "Панелей (макс.)", _p3Panels);
        _p3Ground = Check("Земля (дзеркальне відображення)", true);
        _p3Streams = Check("Лінії течії", true);
        AddFull(g, _p3Ground);
        AddFull(g, _p3Streams);
        _p3Run = Btn("▶ Розрахувати 3D-панелі", S(300));
        Primary(_p3Run);
        AddFull(g, _p3Run);
        var r = AddGroup(side, "Результат");
        _p3Info = InfoLabel("Потенціальний потік навколо 3D-моделі: тиск Cp на кожній панелі поверхні. " +
                            "Швидкість і кут атаки — з розділу «2. Потік». Без відриву й тертя: опір тиску ≈ 0 (парадокс д'Аламбера), " +
                            "зате добре видно зони розрідження й гальмування та вплив землі.");
        AddFull(r, _p3Info);

        Theme.Tips.SetToolTip(_p3Ground, "Площина дороги під тілом (метод дзеркальних відображень) — для авто; для крила чи літака у вільному потоці вимкніть.");
        Theme.Tips.SetToolTip(_p3Panels, "Густіша модель спрощується до цієї кількості трикутників; більше — точніше, але повільніше (матриця N×N).");
        Theme.Tips.SetToolTip(_p3Run, "Метод Гесса–Сміта: джерела на трикутних панелях, умова непротікання, розв'язок GMRES.");

        _p3View = new Viewport3D { Dock = DockStyle.Fill };
        (_p3Chart, _p3Mode, var host) = ChartWithModes("Cp у площині симетрії", "Швидкість |V|/V∞ у площині симетрії");
        _p3Chart.EmptyText = "Натисніть «▶ Розрахувати 3D-панелі».";
        main.Controls.Add(ViewAndChart(_p3View, host, 0.62));
        _p3Run.Click += async (_, _) => await RunPanel3DAsync();
        _p3Mode.SelectedIndexChanged += (_, _) => UpdatePanel3DChart();
        _p3Body.SelectedIndexChanged += (_, _) => _p3Ground.Checked = _p3Body.SelectedIndex == 0 && Kind == ShapeKind.CarBody;
        return tab;
    }

    private async Task RunPanel3DAsync()
    {
        if (_p3Cts != null) { _p3Cts.Cancel(); return; }
        try
        {
            Mesh3D mesh;
            double refLen;
            string name;
            _p3Sphere = _p3Body.SelectedIndex == 1;
            if (_p3Sphere)
            {
                mesh = MeshBuilder.Sphere(0.5, _p3Panels.SelectedIndex switch { 0 => 28, 2 => 50, _ => 38 });
                refLen = 1;
                name = "Сфера D = 1 м";
            }
            else (mesh, refLen, name, _, _) = BuildTunnelMeshFull(null, SweepParam.None, 0);
            int max = _p3Panels.SelectedIndex switch { 0 => 800, 2 => 2500, _ => 1500 };
            var (min, mx) = mesh.Bounds();
            double size = Math.Max(mx.X - min.X, Math.Max(mx.Y - min.Y, mx.Z - min.Z));
            double? ground = _p3Ground.Checked && !_p3Sphere ? min.Y - 0.01 * size : null;
            var settings = new Panel3DSettings
            {
                MaxPanels = max, AlphaDeg = _p3Sphere ? 0 : (double)_numAlpha.Value, GroundY = ground,
            };
            bool streams = _p3Streams.Checked;
            _p3Name = name;
            _p3Length = refLen;
            _p3Cts = new CancellationTokenSource();
            var ct = _p3Cts.Token;
            _p3Run.Text = "■ Стоп";
            _progress.Visible = true;
            _progress.Value = 0;
            _status.Text = $"3D-панелі: «{name}», до {max} панелей — матриця впливу й GMRES…";
            var prog = new Progress<double>(v => _progress.Value = Math.Clamp((int)(v * 100), 0, 100));
            var (res, lines) = await Task.Run(() =>
            {
                var res = Panel3DSolver.Solve(mesh, settings, v => ((IProgress<double>)prog).Report(0.85 * v), ct);
                var lines = streams ? TracePanel3DLines(res, ct) : new List<(Vec3[], double[])>();
                return (res, lines);
            }, ct);
            _p3 = res;
            _p3Lines = lines;
            RefreshPanel3DView(resetCamera: true);
            UpdatePanel3DChart();
            UpdatePanel3DInfo();
            _status.Text = $"3D-панелі: {res.Panels} панелей, GMRES {res.Iterations} ітерацій, {res.Elapsed.TotalSeconds:0.0} с.";
        }
        catch (OperationCanceledException) { _status.Text = "3D-панелі: зупинено."; }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _p3Cts?.Dispose();
            _p3Cts = null;
            _p3Run.Text = "▶ Розрахувати 3D-панелі";
            _progress.Visible = false;
        }
    }

    /// <summary>Лінії течії потенціального потоку: гребінка перед тілом, інтегрування RK2 до сліду.</summary>
    private static List<(Vec3[] Points, double[] Speed)> TracePanel3DLines(Panel3DResult res, CancellationToken ct)
    {
        var (min, max) = res.Mesh.Bounds();
        double L = max.X - min.X, H = max.Y - min.Y, W = max.Z - min.Z, size = Math.Max(L, Math.Max(H, W));
        double h = 0.012 * size;
        double x0 = min.X - 0.35 * size, x1 = max.X + 0.9 * size;
        double ylo = res.GroundY is { } gy ? Math.Max(gy + 0.04 * H, min.Y + 0.05 * H) : min.Y - 0.15 * H;
        double yhi = max.Y + 0.25 * H;
        var seeds = new List<Vec3>();
        int ny = 7, nz = 5;
        for (int j = 0; j < ny; j++)
        for (int k = 0; k < nz; k++)
        {
            double y = ylo + (yhi - ylo) * (j + 0.5) / ny;
            double z = (min.Z + max.Z) / 2 + (k - (nz - 1) / 2.0) / ((nz - 1) / 2.0) * 0.55 * Math.Max(W, 0.3 * size);
            seeds.Add(new Vec3(x0, y, z));
        }
        var lines = new (Vec3[], double[])[seeds.Count];
        Parallel.For(0, seeds.Count, new ParallelOptions { CancellationToken = ct }, s =>
        {
            var pts = new List<Vec3> { seeds[s] };
            var sp = new List<double>();
            var p = seeds[s];
            var v = res.VelocityAt(p);
            sp.Add(v.Length);
            for (int step = 0; step < 900 && p.X < x1; step++)
            {
                double vl = Math.Max(v.Length, 1e-3);
                var mid = p + v * (0.5 * h / vl);
                var vm = res.VelocityAt(mid);
                double ml = Math.Max(vm.Length, 1e-3);
                p += vm * (h / ml);
                if (res.GroundY is { } g && p.Y < g) break;
                v = res.VelocityAt(p);
                if (!double.IsFinite(v.X) || v.Length > 4) break;
                pts.Add(p);
                sp.Add(v.Length);
            }
            lines[s] = (pts.ToArray(), sp.ToArray());
        });
        return lines.Where(l => l.Item1.Length > 2).ToList();
    }

    private void RefreshPanel3DView(bool resetCamera = false)
    {
        if (_p3View == null || _p3 is not { } r) return;
        var scene = new Scene3D();
        var mesh = r.Mesh;
        var (min, max) = mesh.Bounds();
        const double cpLim = 1.0;
        for (int t = 0; t < r.Panels; t++)
        {
            scene.Triangles.Add(new Tri3
            {
                A = mesh.Vertices[mesh.Indices[3 * t]], B = mesh.Vertices[mesh.Indices[3 * t + 1]], C = mesh.Vertices[mesh.Indices[3 * t + 2]],
                Color = ColorMaps.Lookup(ColorMaps.Diverging, r.Cp[t], -cpLim, cpLim), Lit = true,
            });
        }
        var lo = min;
        var hi = max;
        foreach (var (pts, speed) in _p3Lines)
        {
            var colors = speed.Select(s => ColorMaps.Lookup(ColorMaps.Turbo, s, 0, 1.6)).ToArray();
            scene.Lines.Add(new Line3(pts, colors) { Glow = 0.9f });
            foreach (var p in pts) { lo = Vec3.Min(lo, p); hi = Vec3.Max(hi, p); }
        }
        if (r.GroundY is { } g)
        {
            // дорога — темна смуга під тілом
            double y = g, x0 = lo.X, x1 = hi.X, z0 = lo.Z - 0.2 * (hi.Z - lo.Z), z1 = hi.Z + 0.2 * (hi.Z - lo.Z);
            int road = unchecked((int)0xFF3A3F47);
            scene.Triangles.Add(new Tri3 { A = new Vec3(x0, y, z0), B = new Vec3(x1, y, z0), C = new Vec3(x1, y, z1), Color = road, Lit = true });
            scene.Triangles.Add(new Tri3 { A = new Vec3(x0, y, z0), B = new Vec3(x1, y, z1), C = new Vec3(x0, y, z1), Color = road, Lit = true });
            lo = Vec3.Min(lo, new Vec3(x0, y, z0));
            hi = Vec3.Max(hi, new Vec3(x1, y, z1));
        }
        scene.Min = lo;
        scene.Max = hi;
        var pad = (max - min) * 0.25;
        scene.Focus = (min - pad, max + pad);
        scene.ColorBarLut = ColorMaps.Diverging;
        scene.ColorMin = -cpLim;
        scene.ColorMax = cpLim;
        scene.ColorBarLabel = "Cp";
        _p3View.Caption = $"3D-панелі · {_p3Name} · {r.Panels} панелей · α = {(_p3Sphere ? 0 : _numAlpha.Value):0.#}°";
        _p3View.SetScene(scene, resetCamera);
    }

    private void UpdatePanel3DInfo()
    {
        if (_p3 is not { } r) return;
        var flow = ReadFlow();
        double q = flow.DynamicPressure;
        double cpMin = r.Cp.Min(), cpMax = r.Cp.Max();
        var text = $"Панелей: {r.Panels}; GMRES: {r.Iterations} ітерацій, нев'язка {r.Residual:0.#E+0}; {r.Elapsed.TotalSeconds:0.0} с.\n" +
                   $"Cp від {cpMin:0.00} до {cpMax:0.00} (теорія: у точці гальмування 1).\n" +
                   $"Сили тиску (база — мідель {r.ReferenceArea:G3} м²): CD = {r.Cd:0.000}, CL = {r.Cl:0.000}";
        if (!_p3Sphere) text += $"; при V = {flow.Velocity:G3} м/с: L = {r.Cl * q * r.ReferenceArea:0} Н";
        text += "\nПотенціальний потік: опір тиску ≈ 0 (парадокс д'Аламбера) — опір і відрив дивіться в 3D-аеротрубі.";
        if (r.SkippedThinParts > 0)
            text += $"\nТонких частин пропущено: {r.SkippedThinParts} (антикрило, стійки — тонші за панелі; притиск крила дає 3D-труба або VLM).";
        if (_p3Sphere)
        {
            double err = SphereCpError(r);
            text += $"\nСфера: середнє відхилення від теорії Cp = 1 − 9/4·sin²θ — {err:0.000}.";
        }
        _p3Info.Text = text;
    }

    /// <summary>Середня абсолютна похибка Cp на сфері (центр у початку координат) відносно точного розв'язку.</summary>
    public static double SphereCpError(Panel3DResult r)
    {
        double sum = 0;
        for (int i = 0; i < r.Panels; i++)
        {
            var c = r.Centroids[i];
            double rr = c.Length, cos = -c.X / Math.Max(rr, 1e-12);
            double exact = 1 - 2.25 * (1 - cos * cos);
            sum += Math.Abs(r.Cp[i] - exact);
        }
        return sum / Math.Max(1, r.Panels);
    }

    private void UpdatePanel3DChart()
    {
        if (_p3 is not { } r) { _p3Chart.Clear(); return; }
        var (min, max) = r.Mesh.Bounds();
        double zc = 0.5 * (min.Z + max.Z), L = Math.Max(max.X - min.X, 1e-9);
        double band = 0.06 * Math.Max(max.Z - min.Z, 1e-9);
        bool speed = _p3Mode.SelectedIndex == 1;
        var up = new List<(double X, double Y)>();
        var lo = new List<(double X, double Y)>();
        for (int i = 0; i < r.Panels; i++)
        {
            var c = r.Centroids[i];
            if (Math.Abs(c.Z - zc) > band) continue;
            double y = speed ? r.SurfaceVelocity[i].Length : r.Cp[i];
            (r.Normals[i].Y >= 0 ? up : lo).Add(((c.X - min.X) / L, y));
        }
        up.Sort();
        lo.Sort();
        var series = new List<ChartSeries>
        {
            new("Верхня поверхня", up.Select(p => p.X).ToArray(), up.Select(p => p.Y).ToArray(), Color.FromArgb(0, 103, 192), markers: true),
            new("Нижня поверхня", lo.Select(p => p.X).ToArray(), lo.Select(p => p.Y).ToArray(), Color.FromArgb(202, 80, 16), markers: true),
        };
        if (_p3Sphere)
        {
            var xs = Enumerable.Range(0, 121).Select(k => k / 120.0).ToArray();
            var ys = xs.Select(x =>
            {
                double cos = 1 - 2 * x; // x/L = 0 — передня точка гальмування
                double sin2 = 1 - cos * cos;
                return speed ? 1.5 * Math.Sqrt(sin2) : 1 - 2.25 * sin2;
            }).ToArray();
            series.Add(new ChartSeries("Теорія (потенціальний потік)", xs, ys, Color.FromArgb(16, 124, 64)));
        }
        if (speed) _p3Chart.SetData("Швидкість |V|/V∞ у площині симетрії", "x / L", "|V| / V∞", false, series.ToArray());
        else _p3Chart.SetData("Cp у площині симетрії", "x / L", "Cp", true, series.ToArray());
    }

    private async Task ExamplePanel3DAsync()
    {
        _p3Body.SelectedIndex = 1;
        _p3Ground.Checked = false;
        _tabs.SelectedTab = _tabPanel3D;
        await RunPanel3DAsync();
    }
}
