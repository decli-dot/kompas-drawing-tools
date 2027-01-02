using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

// One STA owns the API5/API7 pair for the lifetime of the assembly workspace.
// An instance started via Automation may never enter the running object table.
// Neither a raw COM pointer nor a live document crosses the thread boundary.
internal sealed class AssemblyWorker : IDisposable
{
    [ThreadStatic] private static AssemblyWorker? current;
    private readonly BlockingCollection<Action> commands = new();
    private Thread? thread;
    private KompasAssembly? session, saved;
    private bool disposed;
    private readonly string threadName;
    private readonly bool drainOnExit;
    private int closing;
    private long closeStarted;
    private volatile bool waitingForExit;
    private readonly List<string> shutdownWarnings = new();
    internal bool Closing => Volatile.Read(ref closing)!=0;
    internal const string ClosingStage="Закрытие отдельного КОМПАСа";
    internal const string QueuedCloseStage="Ожидание закрытия отдельного КОМПАСа";
    internal const string ProcessExitStage="Ожидание выхода КОМПАСа";
    internal AssemblyWorker() : this("КОМПАС — состав изделия") { }
    internal AssemblyWorker(string name, bool drainOnExit = true) =>
        (threadName, this.drainOnExit) = (name, drainOnExit);

    internal string? ClosingText(long now)
    {
        if (!Closing) return null;
        long started = Volatile.Read(ref closeStarted);
        if (started == 0) return QueuedCloseStage + "…";
        long seconds = Math.Max(0, now - started) / Stopwatch.Frequency;
        if (seconds == 0) return ClosingStage + "…";
        return (waitingForExit ? ProcessExitStage : ClosingStage) + " · " + seconds + " с";
    }

    // The owning STA has released the API. The UI needs only the phase,
    // never the editor handle or any COM objects.
    internal static void WaitingForProcessExit()
    {
        var worker = current;
        if (worker != null && worker.closeStarted != 0) worker.waitingForExit = true;
    }

    // A new read can be queued before the previous session has closed. Its
    // success must not hide an earlier, unconfirmed shutdown.
    private void RememberShutdownWarning(string text)
    {
        lock (shutdownWarnings)
            if (!shutdownWarnings.Contains(text)) shutdownWarnings.Add(text);
    }

    internal string? TakeShutdownWarning()
    {
        lock (shutdownWarnings)
        {
            if (shutdownWarnings.Count == 0) return null;
            string text = string.Join(" ", shutdownWarnings);
            shutdownWarnings.Clear();
            return text;
        }
    }

    // Posting and shutdown are serialized by the WinForms thread.
    internal void Post(Action work) => Post(work, closingSession: false);

    private void Post(Action work, bool closingSession)
    {
        if (disposed) throw new ObjectDisposedException(nameof(AssemblyWorker));
        if (thread == null)
        {
            thread = new Thread(Dispatch) { Name = threadName, IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        long queued=Stopwatch.GetTimestamp();
        commands.Add(() =>
        {
            long waited=(Stopwatch.GetTimestamp()-queued)*1000/Stopwatch.Frequency;
            if (closingSession) SessionDiagnostics.Note($"{QueuedCloseStage} · очередь · {waited} мс");
            else if (waited>=100) SessionDiagnostics.Note($"{threadName} · очередь · {waited} мс");
            work();
        });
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
        current = this;
        try
        {
            foreach (var work in commands.GetConsumingEnumerable()) work();
        }
        finally
        {
            try { saved?.Dispose(); }
            finally
            {
                try { session?.Dispose(); }
                finally { current = null; commands.Dispose(); }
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

    // Mark the wait before posting, so an immediate read already explains the
    // queue. Shutdown and all COM releases stay serialized on the owning STA.
    internal void QueueClose(Action release, Action? completed = null)
    {
        Interlocked.Increment(ref closing);
        try
        {
            Post(() =>
            {
                CloseSession(release, queued: true);
                try { completed?.Invoke(); }
                catch (InvalidOperationException ex)
                {
                    // The form may already have released its handle.
                    SessionDiagnostics.Note($"Сообщение о закрытии · 0x{ex.HResult:X8}");
                }
            }, closingSession: true);
        }
        catch { Interlocked.Decrement(ref closing); throw; }
    }

    // Called at the owner boundary, including constructor failures and cancelled
    // opens. The worker and the COM references never leave the creating STA.
    internal static void CloseOwned(Action release, Func<(bool Exited, string Status)> readOutcome)
    {
        var worker = current;
        if (worker == null) { release(); return; }
        void Close()
        {
            release();
            var result = readOutcome();
            if (!result.Exited) worker.RememberShutdownWarning(result.Status);
        }
        // A queued LeaveSaved operation already owns the visible closing stage.
        if (worker.closeStarted != 0) Close();
        else worker.CloseSession(Close);
    }

    private void CloseSession(Action release,bool queued=false)
    {
        if (!queued) Interlocked.Increment(ref closing);
        Volatile.Write(ref closeStarted, Stopwatch.GetTimestamp());
        var watch=Stopwatch.StartNew();
        try
        {
            using var scope = SessionDiagnostics.Begin(ClosingStage);
            release();
        }
        catch (Exception ex)
        {
            // Preserve the original read/cancellation result and keep the queue alive.
            // Raw exception messages can include paths to a model.
            string warning = $"Не удалось подтвердить завершение отдельного КОМПАСа · 0x{ex.HResult:X8}.";
            RememberShutdownWarning(warning);
            SessionDiagnostics.Note(warning);
        }
        finally
        {
            waitingForExit = false;
            Volatile.Write(ref closeStarted, 0);
            Interlocked.Decrement(ref closing);
            SessionDiagnostics.Note($"{ClosingStage} · {watch.ElapsedMilliseconds} мс");
        }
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
            // An owned session must close on its STA. A passive observer must
            // never keep the process alive while waiting for a busy editor.
            if (drainOnExit) thread.IsBackground = false;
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
