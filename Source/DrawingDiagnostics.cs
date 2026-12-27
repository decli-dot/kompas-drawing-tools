using System;

namespace KompasDrawingTools;

// Deliberately allow-list data. Exception messages and COM text may contain personal information.
internal static class DrawingDiagnostics
{
    internal static string Report(string details) => Program.ProductName + " " + ReleaseUpdates.Installed.ToString(3) +
        " · " + (Environment.Is64BitProcess ? "x64" : "x86") + " · Windows " + Environment.OSVersion.Version +
        Environment.NewLine + details;

    internal static string Failure(string operation, Exception exception) =>
        operation + " · " + exception.GetType().Name + " · HRESULT 0x" + exception.HResult.ToString("X8");

    internal static string Summary(DrawingResult result) =>
        $"Применение · выполнено {result.Completed.Count} · ошибок {result.Errors.Count} · восстановлено {result.Restored.Count}" +
        Environment.NewLine + "Восстановление требует проверки — " + (result.RecoveryUncertain ? "да" : "нет") +
        ". Группа отмены — " + (result.UndoGrouped ? "да" : "нет") + "." +
        (result.Diagnostics.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, result.Diagnostics));
}
