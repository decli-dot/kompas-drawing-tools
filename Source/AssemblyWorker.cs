using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

// One STA owns the API5/API7 pair for the lifetime of the assembly workspace.
// An instance started via Automation may never enter the running object table.
// Neither a raw COM pointer nor a live document crosses the thread boundary.
internal sealed class AssemblyWorker : IDisposable
{
    private readonly BlockingCollection<Action> commands = new();
    private Thread? thread;
    private KompasAssembly? session, saved;
    private bool disposed;

    // Posting and shutdown are serialized by the WinForms thread.
    internal void Post(Action work)
    {
        if (disposed) throw new ObjectDisposedException(nameof(AssemblyWorker));
        if (thread == null)
        {
            thread = new Thread(Dispatch) { Name = "КОМПАС — состав изделия", IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        commands.Add(work);
    }

    internal Task<T> InvokeAsync<T>(Func<T> work, [System.Runtime.CompilerServices.CallerMemberName] string stage = "")
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            using var trace = SessionDiagnostics.Begin(stage);
            try { result.SetResult(work()); }
            catch (OperationCanceledException) { result.SetCanceled(); }
            catch (Exception ex) { result.SetException(ex); }
        });
        return result.Task;
    }

    private void Dispatch()
    {
        try
        {
            foreach (var work in commands.GetConsumingEnumerable()) work();
        }
        finally
        {
            try { saved?.Dispose(); }
            finally
            {
                session?.Dispose();
                commands.Dispose();
            }
        }
    }

    internal AssemblyComposition ReadSaved(string file,CancellationToken token)
    {
        if (Thread.CurrentThread != thread) throw new InvalidOperationException("Неверный поток КОМПАСа.");
        var next=KompasAssembly.OpenSaved(file,token);
        var previous=saved;
        saved=next.Session;
        previous?.Dispose();
        return next.Data;
    }

    internal void LeaveSaved()
    {
        if (Thread.CurrentThread != thread) throw new InvalidOperationException("Неверный поток КОМПАСа.");
        var previous=saved;
        saved=null;
        previous?.Dispose();
    }

    // File-only jobs sometimes need an invisible editor. Do not keep it in
    // the worker after the job, including a failed or cancelled open.
    internal T WithEditor<T>(Func<KompasAssembly,T> action)
    {
        if (Thread.CurrentThread != thread) throw new InvalidOperationException("Неверный поток КОМПАСа.");
        try { return action(ConnectToEditor(launch:true, refresh:true)); }
        finally
        {
            if (session?.Temporary == true)
            {
                var temporary = session;
                session = null;
                temporary.Dispose();
            }
        }
    }

    internal KompasAssembly Connect(bool refresh = false) => ConnectToEditor(false,refresh);

    private KompasAssembly ConnectToEditor(bool launch, bool refresh)
    {
        if (Thread.CurrentThread != thread) throw new InvalidOperationException("Неверный поток КОМПАСа.");
        if (saved!=null) return saved;
        // Never switch instances during a measurement or an export.
        if (session != null && !session.Connected())
        {
            if (!refresh)
                throw new AssemblyUnavailableException("Окно КОМПАСа недоступно. Откройте сборку и обновите состав.");
            SessionDiagnostics.Note("COM · прежнее соединение потеряно, повторное подключение");
            session.Dispose();
            session = null;
        }
        if (session == null)
        {
            SessionDiagnostics.Note(launch ? "COM · подключение с разрешением запуска" : "COM · подключение к запущенному КОМПАСу");
            session = new KompasAssembly(launch);
            SessionDiagnostics.Note("COM · API 7 подключён");
        }
        return session;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        // Never join here. A pending operation may be invoking the UI thread.
        if (thread == null) commands.Dispose();
        else
        {
            // WinForms can exit before a background STA reaches its finally.
            // Let the STA drain the queue and close its own session off the UI.
            thread.IsBackground = false;
            commands.CompleteAdding();
        }
    }
}

internal sealed class AssemblyUnavailableException : UserInputException
{
    internal AssemblyUnavailableException(string message) : base(message) { }

    internal static bool Disconnected(Exception error) => (uint)error.HResult is
        0x80010108 or 0x80010007 or 0x80010012 or 0x800401FD or 0x800401E3 or 0x800706BA or 0x800706BE;

    internal static bool Shared(Exception error) => error is AssemblyUnavailableException ||
        Disconnected(error) || (uint)error.HResult is 0x80010001 or 0x8001010A;

    internal static string Explain(Exception error) => error is AssemblyUnavailableException ? error.Message :
        Disconnected(error) ? "Связь с КОМПАСом прервана. Откройте сборку и нажмите «Обновить состав»." :
        "КОМПАС занят. Завершите команду в КОМПАСе и нажмите «Обновить состав».";
}
