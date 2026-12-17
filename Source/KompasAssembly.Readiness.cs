using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // Poll read-only properties. Never repeat an Open/Save/Set operation: it
    // might already have succeeded, or the user may have cancelled a dialog.
    internal static T? WaitForModel<T>(Func<T?> read, CancellationToken token) where T : class
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var value = read();
                if (value != null || attempt == 4) return value;
            }
            catch (COMException ex) when (attempt < 4 && (uint)ex.HResult is 0x80010001 or 0x8001010A) { }
            SessionDiagnostics.Note($"КОМПАС · ожидание модели · повтор {attempt + 1}");
            if (token.WaitHandle.WaitOne(125 << attempt)) token.ThrowIfCancellationRequested();
        }
    }

    internal static bool MatchingRoot(string documentPath, string partPath, bool detail, bool local, bool editing) =>
        !editing && !detail && !local && !string.IsNullOrWhiteSpace(documentPath) &&
        documentPath.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) &&
        Path.IsPathRooted(documentPath) && documentPath.Equals(partPath, StringComparison.OrdinalIgnoreCase);

    private ComDispatch ReadAssemblyRoot(ComDispatch doc, CancellationToken token)
    {
        using var model = As(doc, "IKompasDocument3D1");
        var root = WaitForModel(() =>
        {
            if (!doc.GetBool("Active")) throw new AssemblyUnavailableException("Активная сборка сменилась. Обновите состав.");
            return model.GetObject("MainTopPart");
        }, token);
        if (root != null) return root;

        // TopPart can refer to a component being edited in context. Never take
        // that component for the product or switch the user's editing mode.
        try
        {
            using var editing = model.GetObject("EditObject");
            using var original = As(doc, "IKompasDocument3D");
            using var candidate = original.GetObject("TopPart");
            if (candidate != null)
            {
                using var part = As(candidate, "IPart7");
                if (MatchingRoot(doc.Get<string>("PathName"), part.Get<string>("FileName"),
                    part.GetBool("Detail"), part.GetBool("IsLocal"), editing != null) && doc.GetBool("Active"))
                {
                    SessionDiagnostics.Note("MainTopPart пуст · корень подтверждён через TopPart и путь A3D");
                    return candidate.Retain();
                }
            }
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex))
        {
            SessionDiagnostics.Note($"Проверка TopPart · 0x{ex.HResult:X8}");
        }
        throw new AssemblyUnavailableException("КОМПАС не вернул корень сборки (MainTopPart). Дождитесь полной загрузки, завершите редактирование компонента и нажмите «Обновить состав».");
    }
}
