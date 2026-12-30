using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    internal static void RequireSingleSheet(ComponentRow row, int solids)
    {
        if (row.Spec.Billet) throw new UserInputException("Для изделия-заготовки DXF не формируется.");
        if (solids != 1 || row.HasBodies)
            throw new UserInputException("Для отдельного DXF нужна деталь с одним твёрдым телом.");
        if (!row.CanDxf)
            throw new UserInputException("Не удалось подтвердить листовую заготовку для DXF. " +
                (row.NeedsPreparation && !row.PrepareBlank ? row.BlankHint : row.SheetIssue));
    }

    // Keep the live document on this STA. Only the proposed name and the user's
    // destination cross the UI boundary. The converter works on its own copy.
    internal ExportResult? ExportActivePart(CancellationToken token,
        Func<ComponentRow,(ExportTargets.Target Target, ExportOptions Options)?> choose)
    {
        token.ThrowIfCancellationRequested();
        using var doc = application.GetObject("ActiveDocument");
        if (doc == null || doc.GetInt("DocumentType") != PartType)
            throw new UserInputException("Сделайте деталь (.m3d) активной в КОМПАСе.");
        string path = doc.Get<string>("PathName");
        if (!path.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase) || !File.Exists(path) || doc.GetBool("Changed"))
            throw new UserInputException("Сохраните деталь в КОМПАСе перед выгрузкой DXF.");
        var time = File.GetLastWriteTimeUtc(path);
        using var model = As(doc, "IKompasDocument3D");
        using var editor = As(doc, "IKompasDocument3D1");
        using var top = model.RequireObject("TopPart");
        using var part = As(top, "IPart7");
        using var feature = As(part, "IFeature7");
        using var versions = As(part, "IEmbodimentsManager");
        if (!part.GetBool("Detail") || part.GetInt("LoadState") != 0)
            throw new UserInputException("Загрузите деталь полностью и проверьте операции и внешние ссылки.");
        if (!feature.GetBool("Valid") || feature.GetInt("ObjectError") != 0)
        {
            var fault=InvalidOperation(feature,token);
            throw new UserInputException(ComponentRow.OperationProblem(fault.Name,fault.Code,true));
        }
        var amount=ReadAmount(part);
        var row = new ComponentRow
        {
            Kind = ComponentKind.Part, FileName = path, FileTime = time, Quantity = 1,
            Name = part.Get<string>("Name").Trim(), Marking = part.Get<string>("Marking"),
            Embodiment = versions.GetInt("CurrentEmbodimentIndex"),
            Stamp = Convert.ToInt64(feature.Get<object>("UpdateStamp")),
            Standard = part.GetBool("Standard"), SourceDigest = ComponentInspections.HashFile(path, time)
        };
        void Verify()
        {
            token.ThrowIfCancellationRequested();
            using var active = application.GetObject("ActiveDocument");
            using var edit = editor.GetObject("EditObject");
            using var current = model.GetObject("TopPart");
            if (active == null || !active.IsSameObject(doc) || edit != null || current == null ||
                !current.IsSameObject(top) || !path.Equals(doc.Get<string>("PathName"),StringComparison.OrdinalIgnoreCase) ||
                !path.Equals(part.Get<string>("FileName"),StringComparison.OrdinalIgnoreCase) ||
                versions.GetInt("CurrentEmbodimentIndex") != row.Embodiment ||
                Convert.ToInt64(feature.Get<object>("UpdateStamp")) != row.Stamp || doc.GetBool("Changed") ||
                !File.Exists(path) || File.GetLastWriteTimeUtc(path) != time ||
                row.SourceDigest != null && ComponentInspections.HashFile(path,time) != row.SourceDigest)
                throw new UserInputException("Деталь изменилась или редактируется. Проверьте текущее исполнение и повторите выгрузку.");
        }
        Verify();
        if (row.Name.Length == 0) row.Name = Path.GetFileNameWithoutExtension(path);
        row.ModelNumber = ModelNumber(versions,row.Marking,out _);
        using var manager = As(application, "IPropertyMng");
        using var material = Property(manager,doc,9d);
        using var section = Property(manager,doc,20d);
        using var format = Property(manager,doc,1d);
        var fields = new[] { material,section,format };
        using var optional = new StockFields();
        ReadStockFields(manager,doc,optional);
        ReadFields(part,row,fields);
        if (!row.IsItem) throw new UserInputException("Для DXF нужна изготавливаемая деталь.");
        ReadPartStock(part,row,optional.Billet,token);
        var bodies = new List<ComponentRow>();
        if (!row.Spec.Billet) ReadStockGeometry(part,feature,row,bodies,true,fields,optional,token,amount);
        RequireSingleSheet(row,bodies.Count);
        token.ThrowIfCancellationRequested();
        if (choose(row) is not { } output) return null;
        Verify();
        using var docs = application.RequireObject("Documents");
        var choice = new ExportChoice(row,false,true,output.Options);
        var result = new ExportResult();
        output.Target.Publish(result,token,stem=>ExportComponent(docs,doc,choice,stem,result),Verify);
        result.Warnings.AddRange(StockChecks.Issues(row));
        return result;
    }
}
