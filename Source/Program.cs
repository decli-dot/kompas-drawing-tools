using System;
using System.Threading;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var instance = new Mutex(true, @"Local\KompasDrawingTools", out bool firstInstance);
        if (!firstInstance)
        {
            ContentDialog.Inform(null, "Инструменты для КОМПАС-3D", "Приложение уже открыто.");
            return;
        }
        Application.Run(new MainForm());
    }
}
