using System;
using System.Drawing;
using System.IO;
using System.Security;
using System.Text;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal static class DisplayScale
{
    // The manifest sets Windows' awareness before the first HWND. Framework 4.8
    // also needs this opt-in before WinForms initializes its own DPI handling.
    // The updater distributes only the EXE, and its directory may be read-only.
    private const string Configuration =
        "<configuration><System.Windows.Forms.ApplicationConfigurationSection>" +
        "<add key=\"DpiAwareness\" value=\"PerMonitorV2\"/>" +
        "</System.Windows.Forms.ApplicationConfigurationSection></configuration>";

    internal static IDisposable? ConfigureWinForms()
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".config");
            var bytes = Encoding.UTF8.GetBytes(Configuration);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(bytes, 0, bytes.Length);
            var config = new TemporaryConfig(path);
            AppDomain.CurrentDomain.SetData("APP_CONFIG_FILE", path);
            return config;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // A restricted temp directory should not stop the application starting.
            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            fallbackDpi = (int)Math.Round(screen.DpiX);
            return null;
        }
    }

    private sealed class TemporaryConfig : IDisposable
    {
        private readonly string path;
        internal TemporaryConfig(string path) => this.path = path;
        public void Dispose()
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
        }
    }

    private static int fallbackDpi;
    // Newly added controls and inactive tabs can still have their previous
    // DeviceDpi during a monitor change. Layout follows their owning window.
    internal static int Dpi(Control control) => fallbackDpi > 0 ? fallbackDpi :
        (control.TopLevelControl ?? control).DeviceDpi;
    internal static int Pixels(int value, int dpi) => (int)Math.Round(value * (double)dpi / 96);
}
