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
            MessageBox.Show("Приложение уже открыто.", "Инструменты для КОМПАС‑3D",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.Run(new MainForm());
    }
}
