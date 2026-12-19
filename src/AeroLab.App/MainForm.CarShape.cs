using AeroLab.App.Controls;
using AeroLab.Core.Geometry;
using AeroLab.App.Ui;

namespace AeroLab.App;

/// <summary>Група «Авто: 3D-форма»: три види кузова, колеса, антикрило; 3D-перегляд.</summary>
public sealed partial class MainForm
{
    private Card _carShapeBox = null!;
    private NumericUpDown _csNose = null!, _csTail = null!, _csRoof = null!, _csBelt = null!, _csRound = null!;
    private CheckBox _csWheels = null!, _csWing = null!;
    private NumericUpDown _csWheelD = null!, _csWheelW = null!, _csFrontAxle = null!, _csRearAxle = null!;
    private NumericUpDown _csWingChord = null!, _csWingH = null!, _csWingAngle = null!, _csWingSpan = null!;
    private Button _csSide = null!, _csTop = null!, _csFront = null!, _csReset = null!, _csPreview = null!;
    private Label _csInfo = null!;
    private string? _carSidePath, _carTopPath, _carFrontPath;
    private List<Vec2>? _carTopPts, _carFrontPts;

    private void BuildCarShapeGroup(FlowLayoutPanel host)
    {
        var g = AddGroup(host, "1.1 Авто: 3D-форма (три види)");
        _carShapeBox = (Card)g.Parent!;
        AddRow(g, "Ширина носа (частка)", _csNose = Num(0.3m, 1, 0.80m, 2, 0.02m));
        AddRow(g, "Ширина корми (частка)", _csTail = Num(0.3m, 1, 0.88m, 2, 0.02m));
        AddRow(g, "Ширина даху (частка)", _csRoof = Num(0.3m, 1, 0.70m, 2, 0.02m));
        AddRow(g, "Лінія плечей (частка H)", _csBelt = Num(0.2m, 0.9m, 0.55m, 2, 0.05m));
        AddRow(g, "Округлість перерізу", _csRound = Num(2, 12, 4, 1, 0.5m));
        _csSide = Btn("Вид збоку…", S(100));
        _csTop = Btn("Вид зверху…", S(100));
        _csFront = Btn("Вид спереду…", S(100));
        AddFull(g, Buttons(_csSide, _csTop, _csFront));
        _csReset = Btn("Скинути види", S(150));
        _csPreview = Btn("3D-перегляд", S(150));
        AddFull(g, Buttons(_csReset, _csPreview));
        _csWheels = new ThemedCheck { Text = "Колеса", AutoSize = true, Checked = true };
        AddFull(g, _csWheels);
        AddRow(g, "Діаметр колеса, м", _csWheelD = Num(0.2m, 2, 0.66m, 3, 0.01m));
        AddRow(g, "Ширина шини, м", _csWheelW = Num(0.05m, 1, 0.245m, 3, 0.005m));
        AddRow(g, "Передня вісь (частка L)", _csFrontAxle = Num(0.05m, 0.5m, 0.17m, 3, 0.01m));
        AddRow(g, "Задня вісь (частка L)", _csRearAxle = Num(0.5m, 0.95m, 0.79m, 3, 0.01m));
        _csWing = new ThemedCheck { Text = "Антикрило (NACA 6412, перевернутий)", AutoSize = true };
        AddFull(g, _csWing);
        AddRow(g, "Хорда антикрила, м", _csWingChord = Num(0.05m, 1.5m, 0.30m, 3, 0.01m));
        AddRow(g, "Висота над кузовом, м", _csWingH = Num(0.02m, 1.5m, 0.25m, 3, 0.01m));
        AddRow(g, "Кут атаки (притиск), °", _csWingAngle = Num(-5, 25, 8, 1, 1));
        AddRow(g, "Розмах (частка ширини)", _csWingSpan = Num(0.3m, 1.1m, 0.85m, 2, 0.05m));
        AddFull(g, _csInfo = InfoLabel("Вид збоку — силует кузова; без файлів видів зверху/спереду форма параметрична. " +
                                       "Файли — контури «x y» (.dat/.csv/.txt), масштабуються до L × W × H."));

        _csSide.Click += (_, _) => SafeRun(() => LoadCarView(0));
        _csTop.Click += (_, _) => SafeRun(() => LoadCarView(1));
        _csFront.Click += (_, _) => SafeRun(() => LoadCarView(2));
        _csReset.Click += (_, _) => SafeRun(() =>
        {
            _carSidePath = _carTopPath = _carFrontPath = null;
            _carTopPts = _carFrontPts = null;
            UpdateCarViewsInfo();
            ApplyGeometry();
        });
        _csPreview.Click += (_, _) => SafeRun(Preview3D);
    }

    private void LoadCarView(int which)
    {
        using var dlg = new OpenFileDialog
        {
            Title = which switch { 0 => "Вид збоку (силует)", 1 => "Вид зверху (контур у плані)", _ => "Вид спереду (контур перерізу)" },
            Filter = "Контури (*.dat;*.csv;*.txt)|*.dat;*.csv;*.txt|Усі файли|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var pts = ShapeFactory.ReadPoints(dlg.FileName);
        switch (which)
        {
            case 0: _carSidePath = dlg.FileName; break;
            case 1: _carTopPath = dlg.FileName; _carTopPts = pts; break;
            default: _carFrontPath = dlg.FileName; _carFrontPts = pts; break;
        }
        UpdateCarViewsInfo();
        ApplyGeometry();
    }

    private void RestoreCarViews(string? side, string? top, string? front)
    {
        _carSidePath = side != null && File.Exists(side) ? side : null;
        _carTopPath = top != null && File.Exists(top) ? top : null;
        _carFrontPath = front != null && File.Exists(front) ? front : null;
        _carTopPts = _carTopPath != null ? ShapeFactory.ReadPoints(_carTopPath) : null;
        _carFrontPts = _carFrontPath != null ? ShapeFactory.ReadPoints(_carFrontPath) : null;
        UpdateCarViewsInfo();
    }

    private void UpdateCarViewsInfo()
    {
        static string N(string? p) => p == null ? "параметричний" : Path.GetFileName(p);
        _csInfo.Text = $"Збоку: {N(_carSidePath)}; зверху: {N(_carTopPath)}; спереду: {N(_carFrontPath)}.";
    }

    private CarShapeOptions ReadCarShape() => new()
    {
        Width = (double)_numSpan.Value * (double)_numScale.Value,
        NoseWidth = D(_csNose), TailWidth = D(_csTail), RoofWidth = D(_csRoof), Beltline = D(_csBelt), Roundness = D(_csRound),
        TopView = _carTopPts, FrontView = _carFrontPts,
        Wheels = _csWheels.Checked, WheelDiameter = D(_csWheelD), WheelWidth = D(_csWheelW),
        FrontAxle = D(_csFrontAxle), RearAxle = D(_csRearAxle), Clearance = (double)_numClearance.Value,
        RearWing = _csWing.Checked, WingChord = D(_csWingChord), WingHeight = D(_csWingH), WingAngle = D(_csWingAngle),
        WingSpanFraction = D(_csWingSpan),
    };

    /// <summary>Попередній перегляд тіла (кузов або імпортована модель) в осях труби, зі стрілкою напрямку потоку.</summary>
    private void Preview3D()
    {
        var (mesh, _, name) = BuildTunnelMesh();
        var scene = new Scene3D();
        var (min, max) = mesh.Bounds();
        double size = (max - min).Length;
        int col = Color.FromArgb(196, 202, 214).ToArgb();
        for (int t = 0; t < mesh.TriangleCount; t++)
            scene.Triangles.Add(new Tri3
            {
                A = mesh.Vertices[mesh.Indices[3 * t]], B = mesh.Vertices[mesh.Indices[3 * t + 1]], C = mesh.Vertices[mesh.Indices[3 * t + 2]],
                Color = col, Lit = true,
            });
        double floor = min.Y;
        int grid = Color.FromArgb(70, 76, 90).ToArgb();
        for (int k = -6; k <= 6; k++)
        {
            double d = k * size / 10;
            var c = (min + max) * 0.5;
            scene.Lines.Add(new Line3(new[] { new Vec3(c.X + d, floor, c.Z - 0.6 * size), new Vec3(c.X + d, floor, c.Z + 0.6 * size) }, new[] { grid }));
            scene.Lines.Add(new Line3(new[] { new Vec3(c.X - 0.6 * size, floor, c.Z + d), new Vec3(c.X + 0.6 * size, floor, c.Z + d) }, new[] { grid }));
        }
        // стрілка потоку перед носом (+X): ніс моделі має дивитися їй назустріч
        double len = Math.Max(max.X - min.X, 1e-9);
        var mid = new Vec3(0, (min.Y + max.Y) * 0.5, (min.Z + max.Z) * 0.5);
        var tip = new Vec3(min.X - 0.06 * len, mid.Y, mid.Z);
        var tail = new Vec3(min.X - 0.42 * len, mid.Y, mid.Z);
        double head = 0.07 * len;
        int arrow = Color.FromArgb(70, 150, 255).ToArgb();
        foreach (var dz in new[] { -1.0, 0, 1.0 })
            scene.Lines.Add(new Line3(new[] { tail + new Vec3(0, 0, dz * 0.01 * len), tip + new Vec3(0, 0, dz * 0.01 * len) }, new[] { arrow }));
        scene.Lines.Add(new Line3(new[] { tip, tip + new Vec3(-head, head * 0.6, 0) }, new[] { arrow }));
        scene.Lines.Add(new Line3(new[] { tip, tip + new Vec3(-head, -head * 0.6, 0) }, new[] { arrow }));
        scene.Lines.Add(new Line3(new[] { tip, tip + new Vec3(-head, 0, head * 0.6) }, new[] { arrow }));
        scene.Lines.Add(new Line3(new[] { tip, tip + new Vec3(-head, 0, -head * 0.6) }, new[] { arrow }));
        scene.Min = Vec3.Min(min, tail);
        scene.Max = max;
        _view3D.Caption = $"Попередній перегляд: {name} · {mesh.TriangleCount:N0} трикутників, частин: {mesh.PartStarts.Count + 1} · " +
                          "синя стрілка — напрямок потоку";
        _view3D.SetScene(scene, true);
        _tabs.SelectedTab = _tab3D;
        if (_csWing.Checked && Kind == ShapeKind.CarBody)
        {
            var o = ReadCarShape();
            var (cl, cd, area) = CarLoft.RearWingAero(o, ReadFlow());
            double q = ReadFlow().DynamicPressure;
            _status.Text = $"Антикрило: S = {area:0.00} м², CL = {cl:0.00}, CD = {cd:0.000}; при V = {ReadFlow().Velocity:G3} м/с притиск {-cl * q * area:0} Н";
        }
    }
}
