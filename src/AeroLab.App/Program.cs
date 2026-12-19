using System.Globalization;

namespace AeroLab.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        ApplicationConfiguration.Initialize();
        Ui.Theme.Load();
        Ui.Lang.Init();
        Application.Run(new MainForm());
    }
}
