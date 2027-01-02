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

    internal bool StillPrivate => CheckPrivate(out _);

    private bool CheckPrivate(out IntPtr window)
    {
        window = IntPtr.Zero;
        if (disposed || process.HasExited) return false;
        window = MainWindow(Application);
        return HiddenOwner(window) == process.Id && !Application.GetBool("Visible");
    }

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

    internal static void RequestExit(Action quit,Action fallback)
    {
        // Once Quit has been accepted, the server may be waiting for our
        // references. Do not call it again while its COM apartment shuts down.
        var wait=Stopwatch.StartNew();
        try { quit(); return; }
        catch (COMException ex)
        {
            SessionDiagnostics.Note($"КОМПАС · Quit · 0x{ex.HResult:X8}");
            if (AssemblyUnavailableException.Disconnected(ex)) return;
        }
        finally { SessionDiagnostics.Note($"КОМПАС · Quit · {wait.ElapsedMilliseconds} мс"); }
        fallback();
    }

    private void RequestWindowClose()
    {
        // A failed call can still initiate shutdown. Only a live, empty,
        // verified private editor may receive a normal window-close request.
        var wait=Stopwatch.StartNew();
        bool finished=process.WaitForExit(2000);
        SessionDiagnostics.Note($"КОМПАС · ожидание после отказа Quit · {wait.ElapsedMilliseconds} мс");
        if (finished || !StillPrivate || HasOpenDocuments(Application)) return;
        var frame = MainWindow(Application);
        const uint close = 0x0010; // WM_CLOSE, subject to the editor's normal checks
        if (!Application.GetBool("Visible") && !process.HasExited && HiddenOwner(frame) == process.Id)
            PostMessage(frame,close,IntPtr.Zero,IntPtr.Zero);
    }

    // A private v23 editor may spend several seconds finishing background
    // file checks after its window has gone. Wait only on our process handle.
    // Never re-enter COM or send another close to try to speed it up.
    internal static bool WaitForShutdown(Func<int, bool> waitForExit, Func<bool> windowGone)
    {
        AssemblyWorker.WaitingForProcessExit();
        if (waitForExit(10000)) return true;
        if (!windowGone()) return false;
        SessionDiagnostics.Note("КОМПАС · окно уже закрыто · ожидание процесса продлено на 5 с");
        return waitForExit(5000);
    }

    public void Dispose()
    {
        if (disposed) return;
        bool requested = false;
        IntPtr window = IntPtr.Zero;
        try
        {
            if (!StillPrivate) return;
            if (HasOpenDocuments(Application))
            {
                ShutdownStatus = "Завершение КОМПАСа пропущено · остались открытые документы.";
                return;
            }
            if (!CheckPrivate(out window)) return;
            requested = true;
            RequestExit(()=>Application.Call("Quit"),RequestWindowClose);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UserInputException)
        {
            ShutdownStatus = $"Завершение отдельного КОМПАСа · 0x{ex.HResult:X8}";
        }
        finally
        {
            using (process)
            {
                var wait=Stopwatch.StartNew();
                try { Release(); }
                finally { SessionDiagnostics.Note($"КОМПАС · освобождение API · {wait.ElapsedMilliseconds} мс"); }
                wait.Restart();
                Exited = process.HasExited;
                if (requested && !Exited)
                {
                    Exited = WaitForShutdown(process.WaitForExit,
                        () => WindowProcess(window, out uint pid) == 0 || pid != process.Id) || process.HasExited;
                }
                if (requested) SessionDiagnostics.Note($"КОМПАС · ожидание после освобождения API · {wait.ElapsedMilliseconds} мс");
                if (Exited) ShutdownStatus = "Отдельный КОМПАС завершён.";
                else if (requested) ShutdownStatus = "Не удалось подтвердить выход отдельного КОМПАСа.";
                SessionDiagnostics.Note(ShutdownStatus);
            }
        }
    }
}
