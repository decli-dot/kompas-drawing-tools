using System;
using System.Diagnostics;
using System.Threading;

namespace KompasDrawingTools;

// One observer per operation. Only the worker writes. The UI samples a name
// and a timestamp, never COM objects, method arguments or document paths.
internal sealed class CadActivity
{
    [ThreadStatic] private static CadActivity? current;
    private string? name;
    private long started;
    private readonly long queued = Stopwatch.GetTimestamp();
    private volatile bool entered;
    internal AssemblyWorker? Worker { get; set; }

    internal readonly struct Scope : IDisposable
    {
        private readonly CadActivity? previous;
        internal Scope(CadActivity owner)
        {
            previous = current;
            current = owner;
            owner.entered = true;
        }
        public void Dispose() => current = previous;
    }

    internal Scope Observe() => new(this);

    internal readonly struct Call : IDisposable
    {
        private readonly CadActivity? owner;
        private readonly string? previous;
        private readonly long time;

        internal Call(CadActivity activity, string member, long stamp)
        {
            owner = activity;
            previous = activity.name;
            time = activity.started;
            activity.Set(member, stamp);
        }

        public void Dispose() => owner?.Set(previous, time);
    }

    internal static Call Begin(string member, long stamp, object?[] arguments)
    {
        if (current == null) return default;
        if (member == "Open" && arguments.Length >= 3)
        {
            if (arguments[1] is false) member = arguments[2] is true ? "OpenPart" : "OpenCopy";
            else if (arguments[0] is string file && file.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase))
                member = "OpenAssembly";
        }
        return new Call(current, member, stamp);
    }

    private void Set(string? member, long stamp)
    {
        Volatile.Write(ref started, 0);
        Volatile.Write(ref name, member);
        Volatile.Write(ref started, stamp);
    }

    internal readonly struct Notice
    {
        internal readonly string Title;
        internal readonly string? Detail;
        internal readonly string Text;

        internal Notice(string title, string? detail)
        {
            Title = title;
            Detail = detail;
            Text = detail == null ? title : title + " · " + detail;
        }
    }

    internal Notice? Describe(bool cancelling, long now)
    {
        if (Worker?.ClosingText(now) is string stage)
            return cancelling ? new Notice("Остановка",stage) : new Notice(stage,null);
        long start = Volatile.Read(ref started);
        string? member = Volatile.Read(ref name);
        if (!entered) { member = "Queued"; start = queued; }
        else if (member == null || start == 0 || start != Volatile.Read(ref started)) return null;
        if (now - start < 1.5 * Stopwatch.Frequency) return null;

        string action = member switch
        {
            "Queued" => "Ожидание КОМПАСа",
            "SourceStamp" => "Проверка файла модели",
            "OpenAssembly" => "Открытие сборки",
            "OpenPart" => "Загрузка компонента",
            "OpenCopy" => "Открытие копии детали",
            "Open" or "OpenDocument" => "Открытие документа",
            "Close" => "Закрытие документа",
            "GetPropertyValue" or "GetProperty" => "Чтение свойств",
            "ResultBodies" => "Чтение тел модели",
            "GetGabarit" or "GetGabaritRect" => "Измерение габаритов",
            "GetMesh" or "GetTessellation" => "Расчёт геометрии",
            "Save" or "SaveAs" => "Сохранение документа",
            "SaveAsToAdditionFormat" => "Выгрузка геометрии",
            "RebuildDocument" => "Перестроение модели",
            "SetCurrentEmbodiment" => "Выбор исполнения",
            "Update" => "Обновление объекта",
            _ => "КОМПАС · " + member
        };
        long seconds = (now - start) / Stopwatch.Frequency;
        string label = action + " · " + seconds + " с";
        if (cancelling) return new Notice("Остановка", label);
        string? hint = seconds >= 5 && member.StartsWith("Open", StringComparison.Ordinal)
            ? "Проверьте сетевые ссылки" : null;
        return new Notice(label, hint);
    }
}
