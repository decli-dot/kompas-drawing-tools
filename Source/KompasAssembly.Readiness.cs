using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // Poll read-only properties. Never repeat an Open/Save/Set operation: it
    // might already have succeeded, or the user may have cancelled a dialog.
    internal static T? WaitForModel<T>(Func<T?> read, CancellationToken token, string property = "модели") where T : class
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
            SessionDiagnostics.Note($"КОМПАС · ожидание {property} · повтор {attempt + 1}");
            if (token.WaitHandle.WaitOne(125 << attempt)) token.ThrowIfCancellationRequested();
        }
    }

    private ComDispatch ActiveAssembly(CancellationToken token, AssemblyComposition? expected = null, bool allowPart = false) =>
        WaitForAssembly(application, token, expected, allowPart);

    // Retry the getter only. Once it returns a document, keep that exact object
    // or stop. Never wait for a different tab to replace a part or another A3D.
    internal static ComDispatch WaitForAssembly(ComDispatch app, CancellationToken token, AssemblyComposition? expected,
        bool allowPart = false)
    {
        var doc = WaitForModel(() => app.GetObject("ActiveDocument"), token, "ActiveDocument") ??
            throw new AssemblyUnavailableException("КОМПАС не вернул активный документ после нескольких попыток. " +
                "Дождитесь загрузки документа в КОМПАСе и повторите чтение.");
        try
        {
            token.ThrowIfCancellationRequested();
            int type = doc.GetInt("DocumentType");
            bool acceptPart = expected?.StandalonePart ?? allowPart;
            if (type == PartType && !acceptPart)
                throw new AssemblyUnavailableException("Открыта деталь. Для этой операции сделайте активной исходную сборку (.a3d).");
            if (type != AssemblyType && type != PartType)
                throw new AssemblyUnavailableException(acceptPart ?
                    "Активен другой тип документа. Выберите сборку (.a3d) или деталь (.m3d) в КОМПАСе." :
                    "Активен другой тип документа. Выберите сборку (.a3d) в КОМПАСе.");
            if (!doc.GetBool("Active") || expected != null &&
                (expected.StandalonePart != (type == PartType) || !expected.MatchesDocument(doc)))
            {
                expected?.ForgetGeometry();
                if (expected?.StandalonePart == true)
                    throw new AssemblyUnavailableException("Активный документ сменился. Вернитесь к исходной детали и обновите состав.");
                throw new AssemblyUnavailableException("Активная сборка сменилась. Вернитесь к исходной сборке и нажмите «Обновить состав».");
            }
            return doc;
        }
        catch { doc.Dispose(); throw; }
    }

    // During publication the error invalidates the whole batch. It must not
    // be recorded as a conversion failure for just one part.
    internal static void RequireAssemblyMode(ComDispatch doc, ComDispatch model, AssemblyComposition? output = null)
    {
        string issue;
        if (!doc.GetBool("Active") || output != null && !output.MatchesDocument(doc))
            issue = "Активная сборка сменилась. Обновите состав.";
        else
        {
            using var editing = model.GetObject("EditObject");
            if (editing == null) return;
            issue = "Идёт редактирование компонента в сборке. Завершите его в КОМПАСе и нажмите «Обновить состав».";
        }
        if (output != null) throw new AssemblySourceException(issue);
        throw new AssemblyUnavailableException(issue);
    }

    internal static bool MatchingRoot(string documentPath, string partPath, bool detail, bool local, bool editing) =>
        !editing && !detail && !local && !string.IsNullOrWhiteSpace(documentPath) &&
        documentPath.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) &&
        Path.IsPathRooted(documentPath) && documentPath.Equals(partPath, StringComparison.OrdinalIgnoreCase);

    private ComDispatch ReadAssemblyRoot(ComDispatch doc, CancellationToken token)
    {
        using var model = As(doc, "IKompasDocument3D1");
        if (doc.GetInt("DocumentType") == PartType)
        {
            // In a standalone M3D the active TopPart is the actual part, with
            // its own embodiment and solids. Never take an in-place A3D edit.
            RequireAssemblyMode(doc, model);
            using var detail = As(doc, "IKompasDocument3D");
            using var top = WaitForModel(() => detail.GetObject("TopPart"), token, "TopPart") ??
                throw new AssemblyUnavailableException("КОМПАС не вернул деталь. Дождитесь полной загрузки документа.");
            using var part = As(top, "IPart7");
            string path = doc.Get<string>("PathName");
            if (!part.GetBool("Detail") || path.Length != 0 &&
                !path.Equals(part.Get<string>("FileName"), StringComparison.OrdinalIgnoreCase))
                throw new AssemblyUnavailableException("КОМПАС вернул другую модель. Обновите деталь.");
            RequireAssemblyMode(doc, model);
            return top.Retain();
        }
        var root = WaitForModel(() =>
        {
            RequireAssemblyMode(doc, model);
            return model.GetObject("MainTopPart");
        }, token, "MainTopPart");
        if (root != null) return root;

        // TopPart can refer to a component being edited in context. Never take
        // that component for the product or switch the user's editing mode.
        try
        {
            token.ThrowIfCancellationRequested();
            RequireAssemblyMode(doc, model);
            using var original = As(doc, "IKompasDocument3D");
            using var candidate = original.GetObject("TopPart");
            if (candidate != null)
            {
                using var part = As(candidate, "IPart7");
                if (MatchingRoot(doc.Get<string>("PathName"), part.Get<string>("FileName"),
                    part.GetBool("Detail"), part.GetBool("IsLocal"), editing: false) && doc.GetBool("Active"))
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
        throw new AssemblyUnavailableException("КОМПАС не вернул корень сборки (MainTopPart). Дождитесь полной загрузки и нажмите «Обновить состав».");
    }
}
