using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    internal const string MissingModel = "Файл модели не найден. Выберите «Сборка → Восстановить связи…».";

    internal static string ComponentFile(ComponentNode node)
    {
        var source = node.ModelOwner.Item;
        if (source.MissingLink || string.IsNullOrWhiteSpace(source.FileName)) throw new UserInputException(MissingModel);
        string expected = source.Kind == ComponentKind.Part ? ".m3d" : ".a3d";
        if (source.FileName.Contains("|") || !Path.IsPathRooted(source.FileName) ||
            !string.Equals(Path.GetExtension(source.FileName), expected, StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("У позиции нет отдельной модели КОМПАСа (.m3d или .a3d).");
        return Path.GetFullPath(source.FileName);
    }

    // An inspection changes the active CAD tab, but must not replace the
    // composition, clear its selections or use a temporary export copy.
    internal (bool Away, string Message, string Warning, int Frame) OpenComponent(
        AssemblyComposition data, ComponentNode node, CancellationToken token, bool rebuild=false,Func<bool>? confirmChanged=null)
    {
        token.ThrowIfCancellationRequested();
        var owner = node.ModelOwner;
        var row = owner.Item;
        bool product = owner == data.Root;
        string path = product ? data.Product.FileName : ComponentFile(node);
        using var docs = application.RequireObject("Documents");
        using var root = LoadedProduct(docs, data);
        if (rebuild)
        {
            if (node!=owner || !data.AllowsRebuild(node) || !root.GetBool("Active") ||
                !File.Exists(path) || File.GetLastWriteTimeUtc(path)!=row.FileTime)
                throw new UserInputException("Сборка изменилась. Обновите состав перед перестроением.");
            WithCurrentPart(root,data,row,token,null);
        }

        using var existing = product ? root.Retain() : docs.GetObject("Item", path);
        bool alreadyOpen = existing != null && existing.GetBool("Visible");
        token.ThrowIfCancellationRequested();
        using var doc = alreadyOpen ? existing!.Retain() : OpenModelFile(docs, path, !rebuild, token);
        if (doc.GetInt("DocumentType") != (row.Kind == ComponentKind.Part ? PartType : AssemblyType) ||
            !doc.GetBool("Visible") || !product && !path.Equals(doc.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("КОМПАС вернул другой документ. Обновите состав.");
        if (!doc.GetBool("Active")) doc.Set("Active", true);
        if (!doc.GetBool("Active")) throw new UserInputException("Не удалось активировать модель в КОМПАСе.");

        string warning = "";
        if (rebuild)
        {
            try
            {
                using var model=As(doc,"IKompasDocument3D");
                using var part=model.RequireObject("TopPart");
                using var versions=As(part,"IEmbodimentsManager");
                using var feature=As(part,"IFeature7");
                long stamp=Convert.ToInt64(feature.Get<object>("UpdateStamp"));
                int reference=doc.GetInt("Reference");
                bool changed=doc.GetBool("Changed");
                if (doc.GetBool("ReadOnly"))
                    warning="Сборка открыта только для чтения. Откройте копию комплекта для редактирования и обновите состав.";
                else if (versions.GetInt("CurrentEmbodimentIndex")!=row.Embodiment)
                    warning="В файле другое исполнение. Выберите нужное исполнение в КОМПАСе и обновите состав.";
                else if (changed && confirmChanged?.Invoke()!=true)
                    warning="Перестроение отменено. В документе есть несохранённые изменения.";
                else
                {
                    // The user can change tabs or edit the CAD model while
                    // confirming. Consent applies only to the exact state shown.
                    token.ThrowIfCancellationRequested();
                    using var active=application.RequireObject("ActiveDocument");
                    using var now=model.RequireObject("TopPart");
                    using var state=As(now,"IFeature7");
                    using var execution=As(now,"IEmbodimentsManager");
                    if (!active.IsSameObject(doc) || !doc.GetBool("Visible") || doc.GetBool("ReadOnly") ||
                        !path.Equals(doc.Get<string>("PathName"),StringComparison.OrdinalIgnoreCase) ||
                        doc.GetInt("Reference")!=reference || changed!=doc.GetBool("Changed") ||
                        File.GetLastWriteTimeUtc(path)!=row.FileTime || !part.IsSameObject(now) ||
                        Convert.ToInt64(state.Get<object>("UpdateStamp"))!=stamp ||
                        execution.GetInt("CurrentEmbodimentIndex")!=row.Embodiment)
                        throw new UserInputException("Документ изменился. Перестроение отменено. Обновите состав.");
                    bool ok=Convert.ToBoolean(model.Call("RebuildDocument"));
                    using var current=model.RequireObject("TopPart");
                    using var check=As(current,"IFeature7");
                    using var selected=As(current,"IEmbodimentsManager");
                    if (!ok || !check.GetBool("Valid") || check.GetInt("ObjectError")!=0 ||
                        selected.GetInt("CurrentEmbodimentIndex")!=row.Embodiment)
                        warning="После перестроения остались ошибки. Проверьте дерево модели в КОМПАСе.";
                }
            }
            catch (Exception ex) when (ex is COMException or UserInputException && !AssemblyUnavailableException.Shared(ex))
            {
                warning="Проверьте результат перестроения в КОМПАСе. "+ex.Message;
            }
            string next=product ? "Проверьте и сохраните результат в КОМПАСе, затем обновите состав." :
                "Проверьте и сохраните подсборку. Вернитесь к головной сборке, перестройте её и обновите состав.";
            return (!product,warning.Length==0 ? next : warning,warning,ActiveFrame(doc));
        }
        if (!product || node.Item.Kind == ComponentKind.Body)
        {
            try
            {
                using var model = As(doc, "IKompasDocument3D");
                using var part = model.RequireObject("TopPart");
                using var versions = As(part, "IEmbodimentsManager");
                if (versions.GetInt("CurrentEmbodimentIndex") != row.Embodiment)
                {
                    // Even a read-only document becomes Changed on switching.
                    warning = $"В файле выбрано другое исполнение. Для просмотра «{row.ExportMarking}» переключите его в КОМПАСе.";
                }
                if (warning.Length == 0 && node.Item.Kind == ComponentKind.Body && owner == node.Parent)
                {
                    using var top = model.RequireObject("TopPart");
                    using var feature = As(top, "IFeature7");
                    using var body = FindBody(doc, feature, node.Item);
                    using var selection = model.RequireObject("SelectionManager");
                    if (!Convert.ToBoolean(selection.Call("Select", body)))
                        warning = "Не удалось выделить тело. Найдите его в дереве модели.";
                }
            }
            catch (Exception ex) when (ex is COMException or UserInputException)
            {
                warning = "Модель открыта. Проверьте исполнение и выбранный объект в КОМПАСе. " + ex.Message;
            }
        }
        string message = owner == node ? "В КОМПАСе открыто · " + row.Description :
            "Позиция входит в модель · " + row.Description;
        return (!product, message, warning, ActiveFrame(doc));
    }

    // The original assembly can be unsaved and no longer the active tab.
    private static ComDispatch LoadedProduct(ComDispatch docs, AssemblyComposition data)
    {
        int count = docs.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var doc = docs.GetObject("Item", i);
            if (doc == null || doc.GetInt("Reference") != data.Reference ||
                doc.GetInt("DocumentType") != (data.StandalonePart ? PartType : AssemblyType) || !doc.GetBool("Visible")) continue;
            if (Path.IsPathRooted(data.Product.FileName) &&
                !data.Product.FileName.Equals(doc.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase)) continue;
            return doc.Retain();
        }
        throw new UserInputException("Исходный документ закрыт или открыт заново. Откройте его и обновите состав.");
    }

    private static ComDispatch OpenModelFile(ComDispatch docs, string path, bool readOnly, CancellationToken token)
    {
        if (!File.Exists(path)) throw new UserInputException(MissingModel);
        token.ThrowIfCancellationRequested();
        // OpenDocument with ApplyingIndex marks even an unchanged M3D dirty in v23.
        if (docs.Call("Open", path, true, readOnly) is ComDispatch opened) return opened;
        SessionDiagnostics.Note("Documents.Open вернул пустой ответ · проверка открытых документов");
        return WaitForModel(() =>
        {
            using var found = docs.GetObject("Item", path);
            return found != null && found.GetBool("Visible") &&
                path.Equals(found.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase) ? found.Retain() : null;
        }, token) ?? throw new UserInputException("КОМПАС не подтвердил открытие «" + Path.GetFileName(path) +
            "». Откройте файл вручную, проверьте сообщения о загрузке и нажмите «Обновить состав».");
    }

    private static int ActiveFrame(ComDispatch doc)
    {
        try
        {
            using var frames = doc.RequireObject("DocumentFrames");
            int count = frames.GetInt("Count");
            for (int i = 0; i < count; i++)
            {
                using var frame = frames.RequireObject("Item", i);
                if (frame.GetBool("Active")) return Convert.ToInt32(frame.Call("GetHWND"));
            }
        }
        catch (COMException) { } // The document is active even if its window is unavailable.
        return 0;
    }
}
