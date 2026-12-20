using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KompasDrawingTools;

// Only an initially empty, hidden process created by this call may be shut down.
// Hold the process handle until all COM references have been released.
internal sealed class PrivateKompas : IDisposable
{
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint WindowProcess(IntPtr window, out uint process);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private readonly Process process;
    private bool disposed;
    internal ComDispatch Legacy { get; }
    internal ComDispatch Application { get; }
    internal bool Exited { get; private set; }
    internal string ShutdownStatus { get; private set; } = "Отдельный КОМПАС передан пользователю.";
    internal int ProcessId => process.Id;

    private PrivateKompas(Process process, ComDispatch legacy, ComDispatch app)
    {
        this.process = process;
        Legacy = legacy;
        Application = app;
    }

    private static int HiddenOwner(IntPtr window) =>
        WindowProcess(window, out uint pid) != 0 && !IsWindowVisible(window) ? (int)pid : 0;

    private static IntPtr MainWindow(ComDispatch app) => new(app.GetInt("MainWindowHandle"));

    internal static bool CanOwn(int pid, bool existed, bool visible, int documents) =>
        pid > 0 && !existed && !visible && documents == 0;

    internal static PrivateKompas Start()
    {
        var existing = new HashSet<int>();
        foreach (var item in Process.GetProcessesByName("KOMPAS"))
            using (item) existing.Add(item.Id);
        var type = Type.GetTypeFromProgID("KOMPAS.Application.5") ??
            throw new UserInputException("Для работы с моделями нужен КОМПАС-3D v23.");
        var raw = Activator.CreateInstance(type)!;
        ComDispatch? legacy = null, app = null;
        Process? process = null;
        try
        {
            legacy = ComDispatch.FromRuntimeObject(raw);
            app = legacy.Call("ksGetApplication7") as ComDispatch ??
                throw new UserInputException("Недоступен API 7 КОМПАСа.");
            int pid = HiddenOwner(MainWindow(app));
            using var docs = app.RequireObject("Documents");
            if (!CanOwn(pid, existing.Contains(pid), app.GetBool("Visible"), docs.GetInt("Count")))
                throw new UserInputException("Не удалось запустить отдельный пустой экземпляр КОМПАСа.");
            process = Process.GetProcessById(pid);
            if (process.Handle == IntPtr.Zero || process.HasExited || HiddenOwner(MainWindow(app)) != pid ||
                !process.ProcessName.Equals("KOMPAS", StringComparison.OrdinalIgnoreCase))
                throw new UserInputException("Не удалось проверить новый процесс КОМПАСа.");
            return new PrivateKompas(process, legacy, app);
        }
        catch
        {
            process?.Dispose();
            app?.Dispose();
            legacy?.Dispose();
            throw;
        }
        finally { Marshal.ReleaseComObject(raw); }
    }

    internal bool StillPrivate => !disposed && !process.HasExited &&
        HiddenOwner(MainWindow(Application)) == process.Id && !Application.GetBool("Visible");

    // Once shown to the user, this instance belongs to the editor even if
    // its window is subsequently hidden. Never send Quit to it.
    internal void HandOver()
    {
        if (disposed) return;
        Release();
        process.Dispose();
    }

    private void Release()
    {
        disposed = true;
        Legacy.Dispose();
        Application.Dispose();
    }

    // In v23 Count includes empty slots left by closed 3D documents.
    // Require both the active document and every indexed item to be absent.
    internal static bool HasOpenDocuments(ComDispatch app)
    {
        using var active = app.GetObject("ActiveDocument");
        if (active != null) return true;
        using var docs = app.RequireObject("Documents");
        int count = docs.GetInt("Count");
        for (int index = 0; index < count; index++)
        {
            using var doc = docs.GetObject("Item", index);
            if (doc != null) return true;
        }
        return count < 0 || docs.GetInt("Count") != count;
    }

    private void RequestExit()
    {
        try { Application.Call("Quit"); }
        catch (COMException ex) { SessionDiagnostics.Note($"КОМПАС · Quit · 0x{ex.HResult:X8}"); }
        // Some v23 sessions still accept requests after Quit. If the COM
        // connection is gone, release it and let the server finish instead.
        if (process.WaitForExit(2000) || !StillPrivate || HasOpenDocuments(Application)) return;
        var frame = MainWindow(Application);
        const uint close = 0x0010; // WM_CLOSE, subject to the editor's normal checks
        if (!Application.GetBool("Visible") && !process.HasExited && HiddenOwner(frame) == process.Id)
            PostMessage(frame,close,IntPtr.Zero,IntPtr.Zero);
    }

    public void Dispose()
    {
        if (disposed) return;
        bool requested = false;
        try
        {
            if (!StillPrivate) return;
            if (HasOpenDocuments(Application))
            {
                ShutdownStatus = "Завершение КОМПАСа пропущено · остались открытые документы.";
                return;
            }
            if (!StillPrivate) return;
            requested = true;
            RequestExit();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UserInputException)
        {
            ShutdownStatus = $"Завершение отдельного КОМПАСа · 0x{ex.HResult:X8}";
        }
        finally
        {
            Release();
            using (process)
            {
                Exited = process.HasExited || requested && process.WaitForExit(10000);
                if (requested) ShutdownStatus = Exited ? "Отдельный КОМПАС завершён." :
                    "Отдельный КОМПАС не завершился за 10 секунд.";
                SessionDiagnostics.Note(ShutdownStatus);
            }
        }
    }
}
