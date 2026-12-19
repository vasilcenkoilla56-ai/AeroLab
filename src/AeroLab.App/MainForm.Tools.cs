using AeroLab.App.Controls;

namespace AeroLab.App;

/// <summary>Спільні будівельні блоки для інструментальних вкладок (крило, траєкторія, характеристики, гвинт, оптимізація).</summary>
public sealed partial class MainForm
{
    /// <summary>Вкладка з панеллю параметрів ліворуч і робочою областю праворуч.</summary>
    private (TabPage Tab, FlowLayoutPanel Side, Panel Main) ToolTab(string title)
    {
        var tab = new TabPage(title);
        var side = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, Width = S(376), AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(S(12), S(12), S(4), S(12)),
        };
        var main = new Panel { Dock = DockStyle.Fill };
        tab.Controls.Add(main);
        tab.Controls.Add(side);
        return (tab, side, main);
    }

    /// <summary>Графік із перемикачем режимів над ним.</summary>
    private (LineChart Chart, ComboBox Mode, Panel Host) ChartWithModes(params string[] modes)
    {
        var host = new Panel { Dock = DockStyle.Fill };
        var chart = new LineChart { Dock = DockStyle.Fill };
        var mode = Combo(S(330), modes);
        host.Controls.Add(chart);
        host.Controls.Add(Strip(Lbl("Графік:"), mode));
        return (chart, mode, host);
    }

    /// <summary>Розділювач «3D-вигляд зверху, графік знизу».</summary>
    private SplitContainer ViewAndChart(Control top, Control bottom, double topFraction = 0.5)
    {
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = S(6) };
        split.Panel1.Controls.Add(top);
        split.Panel2.Controls.Add(bottom);
        split.HandleCreated += (_, _) =>
            BeginInvoke(() => split.SplitterDistance = Math.Max(S(60), (int)(split.Height * topFraction)));
        return split;
    }

    private static double D(NumericUpDown n) => (double)n.Value;

    /// <summary>Усі графічні елементи вкладки, які можна зберегти як зображення.</summary>
    private static List<Control> Exportables(Control root)
    {
        var list = new List<Control>();
        void Walk(Control c)
        {
            if (c is LineChart or FieldView or Viewport3D) { if (c.Visible) list.Add(c); return; }
            foreach (Control ch in c.Controls) Walk(ch);
        }
        Walk(root);
        return list;
    }

    private static Bitmap RenderExportable(Control c, int w, int h) => c switch
    {
        LineChart lc => lc.RenderToBitmap(w, h),
        FieldView fv => fv.RenderToBitmap(w, h),
        Viewport3D vp => vp.RenderToBitmap(w, h),
        _ => throw new InvalidOperationException(),
    };
}
