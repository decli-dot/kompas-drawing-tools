using System;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("KompasDrawingTools.Checks")]

namespace KompasDrawingTools;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (Array.Exists(args, arg => string.Equals(arg, "--admin", StringComparison.OrdinalIgnoreCase)))
        {
            AdminWindows.Open(null, new CatalogStore(CatalogStore.DefaultPath),
                () => CatalogData.FromLegacy(new PreferencesStore(PreferencesStore.DefaultPath).Load()), true);
            return;
        }
        using var instance = new Mutex(true, @"Local\KompasDrawingTools", out bool firstInstance);
        if (!firstInstance)
        {
            ContentDialog.Inform(null, "Инструменты для КОМПАС-3D", "Приложение уже открыто.");
            return;
        }
        Application.Run(new MainForm());
    }
}
