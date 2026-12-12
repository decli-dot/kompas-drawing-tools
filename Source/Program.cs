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
            var local = new PreferencesStore(PreferencesStore.DefaultPath);
            var catalog = new CatalogStore(CatalogStore.DefaultPath);
            try
            {
                var prefs = local.Load(catalog);
                _ = local.ReadCatalog(catalog);
                AdminWindows.Open(null, catalog, () => CatalogData.FromLegacy(prefs), true);
                _ = local.ReadCatalog(catalog);
            }
            catch (Exception ex) { ContentDialog.Inform(null, "Каталог администратора", ex.Message); }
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
