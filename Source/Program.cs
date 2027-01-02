using System;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("KompasDrawingTools.Checks")]

namespace KompasDrawingTools;

internal static class Program
{
    internal static readonly string ProductName = typeof(Program).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    internal static string UserAgent => ProductName.Replace(" ", "") + "/" + ReleaseUpdates.Installed.ToString(3);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static void Launch(string[] args)
    {
        using var config = DisplayScale.ConfigureWinForms();
        Run(args);
    }

    private static void Run(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 1 && args[0] == "--restore-names")
        {
            using var restore = new SupportRecoveryDialog();
            Application.Run(restore);
            return;
        }
        if (args.Length == 1 && args[0] == UpdateInstaller.Apply)
        {
            UpdateInstaller.RunHelper();
            return;
        }
        if (Array.Exists(args, arg => string.Equals(arg, "--admin", StringComparison.OrdinalIgnoreCase)))
        {
            var local = new PreferencesStore(PreferencesStore.DefaultPath);
            var catalog = new CatalogStore(CatalogStore.DefaultPath);
            try
            {
                var prefs = local.Load(catalog, ProfileDialog.ConfirmRecovery);
                _ = local.ReadCatalog(catalog);
                AdminWindows.Open(null, catalog, () => CatalogData.FromLegacy(prefs), true);
                _ = local.ReadCatalog(catalog);
            }
            catch (Exception ex) { ContentDialog.Fail(null, "Каталог администратора", ex); }
            return;
        }
        using var instance = new Mutex(true, @"Local\KompasDrawingTools", out bool firstInstance);
        if (!firstInstance)
        {
            ContentDialog.Inform(null, ProductName, "Приложение уже открыто.");
            return;
        }
        string ticket = args.Length == 2 && args[0] == UpdateInstaller.Updated ? args[1] : "";
        if (!UpdateInstaller.ReviewStartup(ref ticket)) return;
        using var form = new MainForm();
        if (ticket != "") form.JustUpdated = UpdateInstaller.TrackStartup(form, ticket);
        Application.Run(form);
    }
}
