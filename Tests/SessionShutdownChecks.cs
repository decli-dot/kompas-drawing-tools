using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckLateExitConfirmation()
    {
        int calls = 0, probes = 0;
        bool Gone() { probes++; return true; }
        bool Wait(int ms) => ++calls == 1 && ms == 10000;
        Check(PrivateKompas.WaitForShutdown(Wait, Gone) && calls == 1 && probes == 0,
            "An ordinary exit must not incur a second check or extra delay");
        calls = probes = 0;
        Check(!PrivateKompas.WaitForShutdown(ms => { calls++; return false; }, () => { probes++; return false; })
            && calls == 1 && probes == 1, "Do not extend the wait with the editor window still present");

        using var worker = new AssemblyWorker();
        var activity = new CadActivity { Worker = worker };
        using var late = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool finished = false;
        int waitTotal = 0;
        bool LateExit(int ms)
        {
            waitTotal += ms;
            if (waitTotal == 10000) return false;
            late.Set();
            return ms == 5000 && release.Wait(5000);
        }
        worker.QueueClose(() => AssemblyWorker.CloseOwned(
            () => finished = PrivateKompas.WaitForShutdown(LateExit, Gone),
            () => (finished, "Unexpected timeout")));
        var queued = worker.InvokeAsync(() => finished && !worker.Closing);
        try
        {
            Check(late.Wait(3000) && !queued.IsCompleted && worker.Closing,
                "A new read must wait for the retired editor process");
            long now = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 11;
            Check(activity.Describe(false, now)?.Title.StartsWith(AssemblyWorker.ProcessExitStage) == true &&
                activity.Describe(true, now)?.Detail?.Contains(AssemblyWorker.ProcessExitStage) == true,
                "The final process wait must be visible during a read and during cancellation");
        }
        finally { release.Set(); }
        Check(queued.Wait(3000) && queued.Result && waitTotal == 15000 && worker.TakeShutdownWarning() == null,
            "A confirmed late exit must not leave a warning or block a later read");
        calls = waitTotal = 0;
        bool Expired(int ms) { calls++; waitTotal += ms; return false; }
        const string timeout = "Не удалось подтвердить выход отдельного КОМПАСа.";
        worker.QueueClose(() => AssemblyWorker.CloseOwned(
            () => finished = PrivateKompas.WaitForShutdown(Expired, Gone), () => (finished, timeout)));
        var afterwards = worker.InvokeAsync(() => !worker.Closing);
        Check(afterwards.Wait(3000) && afterwards.Result && !finished && calls == 2 && waitTotal == 15000 &&
            worker.TakeShutdownWarning() == timeout && worker.TakeShutdownWarning() == null,
            "An unconfirmed exit must be bounded and must report exactly once");
        string? nextStage = null;
        worker.QueueClose(() => nextStage = worker.ClosingText(Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency));
        Check(worker.InvokeAsync(() => nextStage).GetAwaiter().GetResult()?.StartsWith(AssemblyWorker.ClosingStage) == true,
            "A new close inherited the previous process-wait stage");
        Console.WriteLine("PASS: bounded exit wait, window guard, queued read, progress and late confirmation.");
    }

    private static void CheckSessionShutdown()
    {
        CheckLateExitConfirmation();

        // Polling has no private process to close. It must never hold the application
        // alive on exit. A worker owning a session must still drain its own commands.
        foreach (bool drain in new[] { false, true })
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var worker = new AssemblyWorker("Проверка завершения", drainOnExit: drain);
            Thread? owner = null;
            bool drained = false;
            worker.Post(() =>
            {
                owner = Thread.CurrentThread;
                entered.Set();
                release.Wait(5000);
            });
            worker.Post(() => drained = true);
            try
            {
                Check(entered.Wait(3000) && owner!.IsBackground, "A new queue must start in the background");
                worker.Dispose();
                Check(owner!.IsAlive && owner.IsBackground != drain, "Unexpected process lifetime for a blocked STA");
            }
            finally { release.Set(); }
            Check(owner!.Join(3000) && drained, "Shutdown dropped a previously queued command");
        }

        using var cad = new AssemblyWorker();
        var activity = new CadActivity { Worker = cad };
        using var first = new ManualResetEventSlim();
        using var open = new ManualResetEventSlim();
        using var closing = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        int threadId = 0;
        bool closed = false, completed = false;
        const string timeout = "Не удалось подтвердить выход отдельного КОМПАСа.";
        cad.Post(() =>
        {
            threadId = Thread.CurrentThread.ManagedThreadId;
            first.Set();
            open.Wait(5000);
        });
        cad.QueueClose(() => AssemblyWorker.CloseOwned(() =>
        {
            closing.Set();
            finish.Wait(5000);
            closed = Thread.CurrentThread.ManagedThreadId == threadId &&
                Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;
        }, () => (false, timeout)), () => completed = !cad.Closing);
        var read = cad.InvokeAsync(() => closed && completed && !cad.Closing &&
            Thread.CurrentThread.ManagedThreadId == threadId);
        try
        {
            Check(first.Wait(3000) && cad.Closing && !closing.IsSet &&
                activity.Describe(false, Stopwatch.GetTimestamp())?.Title.Contains(AssemblyWorker.QueuedCloseStage) == true,
                "A queued close was reported as an executing COM call");
            open.Set();
            Check(closing.Wait(3000) && !read.IsCompleted &&
                activity.Describe(false, Stopwatch.GetTimestamp())?.Title.Contains(AssemblyWorker.ClosingStage) == true,
                "The next read bypassed the previous session");
            var stop = activity.Describe(true, Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency);
            Check(stop?.Title == "Остановка" && stop?.Detail?.Contains(AssemblyWorker.ClosingStage + " · ") == true,
                "Cancellation lost the actual shutdown stage or elapsed time");
        }
        finally { open.Set(); finish.Set(); }
        Check(read.Wait(3000) && read.Result && cad.TakeShutdownWarning() == timeout && cad.TakeShutdownWarning() == null,
            "A following read lost or repeated an unconfirmed shutdown");
        const string handed = "Отдельный КОМПАС передан пользователю.";
        foreach (var status in new[] { handed, timeout, handed })
            cad.QueueClose(() => AssemblyWorker.CloseOwned(() => { }, () => (false, status)));
        Check(cad.InvokeAsync(() => !cad.Closing).GetAwaiter().GetResult() &&
            cad.TakeShutdownWarning() == handed + " " + timeout, "Consecutive closures lost a distinct warning");

        const string privatePath = @"C:\TestOnly\UnlistedDocument.a3d";
        foreach (bool cancel in new[] { false, true })
        {
            bool observed = false;
            var operation = cad.InvokeAsync<int>(() =>
            {
                try
                {
                    if (cancel) throw new OperationCanceledException();
                    throw new InvalidDataException("Synthetic read failure");
                }
                finally
                {
                    AssemblyWorker.CloseOwned(() =>
                    {
                        observed = cad.Closing && cad.ClosingText(Stopwatch.GetTimestamp()) == AssemblyWorker.ClosingStage + "…";
                        if (cancel) throw new IOException(privatePath);
                    }, () => (true, "Закрыто."));
                }
            });
            try { operation.GetAwaiter().GetResult(); throw new InvalidOperationException("Read failure hidden"); }
            catch (OperationCanceledException) when (cancel) { }
            catch (InvalidDataException) when (!cancel) { }
            string? warning = cad.TakeShutdownWarning();
            Check(observed && !cad.Closing && (cancel ? warning != null && !warning.Contains(privatePath) : warning == null),
                "Error or cancellation lost the closing stage or exposed a document");
        }
        cad.QueueClose(() => throw new IOException(privatePath));
        Check(cad.InvokeAsync(() => !cad.Closing).GetAwaiter().GetResult() && cad.TakeShutdownWarning() != null,
            "A failed queued close must release its stage and keep the next command runnable");
        string diagnostics = SessionDiagnostics.Snapshot();
        Check(diagnostics.Contains(AssemblyWorker.QueuedCloseStage + " · очередь · ") &&
            diagnostics.Contains(AssemblyWorker.ClosingStage + " · ") && !diagnostics.Contains(privatePath),
            "Queue and close timings must be separate and free of document paths");
        Console.WriteLine("PASS: session lifetime, close queue, cancellation, shutdown status and sanitized timings.");
    }
}
