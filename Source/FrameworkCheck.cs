using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KompasDrawingTools;

// Keep the entry point compatible with CLR 4, including PCs that still
// have an older v4 runtime. Don't initialize the main UI or its DPI helpers here.
internal static class FrameworkCheck
{
    private const string Key = @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full";
    internal const int Minimum = 528040;
    internal const string DownloadPage = "https://dotnet.microsoft.com/ru-ru/download/dotnet-framework/net48";

    // null means we could not read the installation, 0 means no Full release.
    internal static int? Read()
    {
        int? release = Read(RegistryView.Registry32);
        if (release > 0) return release;
        int? alternate = Read(RegistryView.Registry64);
        if (alternate > 0) return alternate;
        return release == 0 && alternate == 0 ? 0 : (int?)null;
    }

    private static int? Read(RegistryView view)
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = machine.OpenSubKey(Key);
            var value = key?.GetValue("Release", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) return 0;
            if (value is int number && number > 0) return number;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { }
        return null;
    }

    internal static bool Supported(int? release) => release >= Minimum;
    internal static string Describe(int? release) => release switch
    {
        null => "Не удалось прочитать версию",
        >= 533320 => "4.8.1 или новее",
        >= Minimum => "4.8",
        >= 461808 => "4.7.2",
        >= 461308 => "4.7.1",
        >= 460798 => "4.7",
        > 0 => "Ниже 4.7",
        _ => "Версия 4.8 не найдена"
    };

    [STAThread]
    private static void Main(string[] args)
    {
        var release = Read();
        if (release.HasValue && !Supported(release))
        {
            Environment.ExitCode = 1;
            if (args.Length > 0 && (args[0] == UpdateInstaller.Apply || args[0] == UpdateInstaller.Updated)) return;
            const string title = "KOMPAS Engineering Tools";
            // InterfaceStyle and the application dialogs require the newer framework.
            const string message = "Для запуска нужен Microsoft .NET Framework 4.8 или новее.\r\n\r\n" +
                "Установите версию Runtime и снова откройте программу.\r\nОткрыть страницу Microsoft?";
            if (MessageBox.Show(message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo(DownloadPage) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or SecurityException or IOException)
                {
                    MessageBox.Show("Откройте в браузере\r\n" + DownloadPage, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            return;
        }
        Program.Launch(args);
    }
}
