using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace KompasDrawingTools;

// Process-local, bounded and opt-in at the report boundary. Never retain COM
// arguments/results, document contents, paths, HTTP bodies or exception messages.
internal static class SessionDiagnostics
{
    private sealed class Metric
    {
        internal int Calls, Failures, Empty;
        internal long Ticks, Max;
        internal int HResult;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Metric> Calls = new(StringComparer.Ordinal);
    private static readonly Queue<string> Events = new();
    private static readonly Queue<string> Exceptions = new();
    private static readonly Queue<string> Operations = new();
    private static readonly Queue<string> SlowCalls = new();
    private static readonly HashSet<Scope> Active = new();
    [ThreadStatic] private static Scope? current;
    private static int sequence;
    private static long failed, emptyResults, slow;
    private static readonly Stopwatch Age = Stopwatch.StartNew();
    private static long total;
    private static string Ms(long ticks) => (ticks * 1000d / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture);

    // Synchronous scopes on the actual STA (never across await). No new CAD queries or model changes.
    internal static IDisposable Begin(string stage) => new Scope(AssemblyAnalysis.Clean(stage.TrimEnd('…')));

    private sealed class Scope : IDisposable
    {
        private readonly Scope? parent = current;
        internal readonly string Label;
        private readonly long start = Stopwatch.GetTimestamp();
        private int count, errors, blanks;
        private long ticks, max;
        private string longest = "", lastError = "";
        internal Scope(string name)
        {
            Label = $"#{Interlocked.Increment(ref sequence)} {name} · поток {Thread.CurrentThread.ManagedThreadId} {Thread.CurrentThread.GetApartmentState()}";
            lock (Gate) Active.Add(this);
            current = this;
        }
        internal void Track(string method, long duration, Exception? error, bool empty)
        {
            count++;
            ticks += duration;
            if (empty) blanks++;
            if (duration > max) { max = duration; longest = method; }
            if (error != null)
            {
                errors++;
                if (errors <= 3) lastError += $" · {method} 0x{error.HResult:X8}";
            }
        }
        public override string ToString() => $"{Label} · {Ms(Stopwatch.GetTimestamp()-start)} мс · COM {count} за {Ms(ticks)} мс" +
            $" · пустых {blanks} · исключений {errors}" + (max == 0 ? "" : $" · дольше всего {longest} {Ms(max)} мс") + lastError;
        public void Dispose()
        {
            current = parent;
            lock (Gate)
            {
                Active.Remove(this);
                Add(Operations, ToString(), 60);
            }
        }
    }

    internal static void Com(string member, long start, Exception? error, bool empty)
    {
        long elapsed = Stopwatch.GetTimestamp() - start;
        lock (Gate)
        {
            total++;
            if (error != null) failed++;
            if (empty) emptyResults++;
            current?.Track(member, elapsed, error, empty);
            if (elapsed >= Stopwatch.Frequency / 4)
            {
                slow++;
                Add(SlowCalls, $"{current?.Label ?? "Вне операции"} · {member} · {Ms(elapsed)} мс" +
                    (error != null ? $" · 0x{error.HResult:X8}" : empty ? " · пустой ответ" : ""), 35);
            }
            if (!Calls.TryGetValue(member, out var m))
            {
                if (Calls.Count >= 512) return;
                Calls.Add(member, m = new Metric());
            }
            ++m.Calls;
            m.Ticks += elapsed;
            m.Max = Math.Max(elapsed, m.Max);
            if (empty) m.Empty++;
            if (error != null)
            {
                m.Failures++;
                m.HResult = error.HResult;
            }
            // Missing optional members are common. Do not flood the history.
            if (elapsed >= Stopwatch.Frequency || error != null && m.Failures <= 2 ||
                empty && member is ("MainTopPart" or "Open" or "ActiveDocument") && m.Empty <= 3)
                Add(Events, $"{current?.Label} · COM · {member} · {Ms(elapsed)} мс" +
                    (error != null ? $" · 0x{error.HResult:X8}" : empty ? " · пустой ответ" : ""), 120);
        }
    }

    private static void Add(Queue<string> lines, string text, int limit)
    {
        if (lines.Count >= limit) lines.Dequeue();
        lines.Enqueue($"{DateTime.Now:HH:mm:ss.fff} · поток {Thread.CurrentThread.ManagedThreadId} · {text}");
    }

    // Callers pass fixed stage names and counts only.
    internal static void Note(string text)
    {
        lock (Gate) Add(Events, (current == null ? "" : current.Label + " · ") + text, 120);
    }

    internal static void Finish(string stage, TimeSpan elapsed, Exception? error = null)
    {
        string status = error == null ? "готово" : error is OperationCanceledException ? "отмена" :
            $"{error.GetType().Name} · 0x{error.HResult:X8}";
        Note($"{stage.TrimEnd('…')} · {elapsed.TotalMilliseconds:0} мс · {status}");
        if (error == null || error is OperationCanceledException) return;
        var trace = new StringBuilder(stage.TrimEnd('…'));
        for (Exception? e = error; e != null; e = e.InnerException)
        {
            trace.Append($" · {e.GetType().Name} 0x{e.HResult:X8}");
            var frames = new StackTrace(e, false).GetFrames();
            if (frames == null) continue;
            foreach (var method in frames.Select(f => f.GetMethod())
                .Where(m => m?.DeclaringType?.Assembly == typeof(SessionDiagnostics).Assembly).Take(7))
                trace.Append(" ← ").Append(method!.DeclaringType!.Name).Append('.').Append(method.Name);
        }
        lock (Gate) Add(Exceptions, trace.ToString(), 20);
    }

    internal static string Snapshot()
    {
        var text = new StringBuilder();
        text.AppendLine($"Диагностика сеанса · {DateTime.Now:dd.MM.yyyy HH:mm:ss zzz} · приложение {SupportMail.Version}");
        text.AppendLine($"Идентификатор сборки EXE {typeof(SessionDiagnostics).Module.ModuleVersionId:D}");
        text.AppendLine($"Windows {Environment.OSVersion.Version} · CLR {Environment.Version} · {IntPtr.Size * 8} бит · {CultureInfo.CurrentCulture.Name} · логических процессоров {Environment.ProcessorCount}");
        try
        {
            using var self = Process.GetCurrentProcess();
            text.AppendLine($"Процессорное время приложения {self.TotalProcessorTime.TotalSeconds:0.0} с · частная память {self.PrivateMemorySize64/1048576} МиБ · управляемая память {GC.GetTotalMemory(false)/1048576} МиБ · сборок мусора {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            text.AppendLine($"Наблюдение {Age.Elapsed:hh\\:mm\\:ss} · память {self.WorkingSet64 / 1048576} МиБ · пик {self.PeakWorkingSet64 / 1048576} МиБ · потоков {self.Threads.Count} · дескрипторов {self.HandleCount}");
            var processes = Process.GetProcessesByName("KOMPAS");
            text.AppendLine($"КОМПАС · процессов {processes.Length}");
            foreach (var process in processes)
            {
                using (process)
                {
                    try
                    {
                        text.AppendLine($"  Версия {process.MainModule.FileVersionInfo.FileVersion} · память {process.WorkingSet64 / 1048576} МиБ · пик {process.PeakWorkingSet64/1048576} МиБ · потоков {process.Threads.Count} · дескрипторов {process.HandleCount} · процессорное время {process.TotalProcessorTime.TotalSeconds:0.0} с");
                    }
                    catch (Exception) { text.AppendLine("  Сведения о процессе недоступны."); }
                }
            }
        }
        catch (Exception) { text.AppendLine("Статистика процессов недоступна."); }

        lock (Gate)
        {
            text.AppendLine($"Вызовов COM {total} · исключений {failed} (включая необязательные свойства API) · пустых ответов {emptyResults} · от 250 мс {slow}");
            foreach (var op in Active) text.AppendLine("Выполняется · " + op);
            if (Operations.Count != 0) text.AppendLine("Операции и вызовы КОМПАСа по этапам");
            foreach (string line in Operations) text.AppendLine("  " + line);
            if (SlowCalls.Count != 0) text.AppendLine("Медленные вызовы КОМПАСа от 250 мс");
            foreach (string line in SlowCalls) text.AppendLine("  " + line);
            text.AppendLine("Метод · вызовов · пустых ответов · исключений · всего мс · максимум мс · последний HRESULT");
            foreach (var pair in Calls.OrderByDescending(p => p.Value.Ticks))
            {
                var m = pair.Value;
                text.AppendLine($"  {pair.Key} · {m.Calls} · {m.Empty} · {m.Failures} · {Ms(m.Ticks)} · {Ms(m.Max)}" +
                    (m.Failures > 0 ? $" · 0x{m.HResult:X8}" : ""));
            }
            if (Exceptions.Count > 0) text.AppendLine("Ошибки операций и место вызова");
            foreach (string line in Exceptions) text.AppendLine("  " + line);
            text.AppendLine("Последние события приложения и API КОМПАСа");
            foreach (string line in Events) text.AppendLine("  " + line);
        }
        return text.ToString();
    }
}
