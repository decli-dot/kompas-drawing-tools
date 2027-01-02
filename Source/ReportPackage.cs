using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

// Snapshot the composition, not the visible grid. A collapsed branch, filtering or a
// repeated occurrence must not change the scope or multiply the number of bend cards.
internal sealed class ReportScope
{
    internal readonly AssemblyComposition Data;
    internal readonly ComponentRow[] Selected,Cards,Material;
    internal readonly HashSet<ComponentRow> MissingRadii=new();
    internal readonly ComponentRow? CurrentMaterial;
    internal readonly Dictionary<ComponentRow,ExportOptions> Options;
    internal readonly bool Volume;
    internal readonly ReportFile[] Files;
    internal readonly bool HasSelection;
    internal readonly int Count;

    internal ReportScope(AssemblyComposition data,ISet<ComponentRow> marks,ComponentRow? current,
        Dictionary<ComponentRow,ExportOptions> options,bool volume,Func<ComponentRow,bool>? hasBends=null)
    {
        Data=data;
        Options=options;
        Volume=volume;
        var rows=options.Keys.ToArray();
        HasSelection=marks.Count!=0;
        var parts=rows.Where(marks.Contains).ToArray();
        Count=parts.Length;
        Selected=parts.Where(r=>r.CanDxf || r.CanIges || r.CuttingTube!=null || r.Spec.Structural || r.Manual!=null).ToArray();
        CurrentMaterial=current?.Section==SpecificationSection.Materials && options.ContainsKey(current) ? current : null;
        Material=CurrentMaterial==null ? Array.Empty<ComponentRow>() : rows.Where(r=>r.SameSupply(CurrentMaterial)).ToArray();
        Cards=(HasSelection ? parts : rows).Where(r=>r.CanDxf && !r.FromSolid &&
            (hasBends?.Invoke(r) ?? (r.Sheet && r.HasBends))).ToArray();
        // A previous live projection can warn before writing. Only the fresh
        // inspection below decides which cards can actually be published.
        foreach(var row in Cards)
        {
            var flags=options[row] | row.Preparation;
            var flat=data.Flats.Find(row,flags,true) ?? data.Flats.Find(row,flags,false);
            if(!row.SourceChanged && flat is { FromPreviewStore:false, SourceUnfolded:false } &&
                ProductionBatch.MissingBendRadius(flat)) MissingRadii.Add(row);
        }
        var files=new List<ReportFile>();
        if(rows.Length>0)
            foreach(var kind in new[]{ReportKind.Pdo,ReportKind.Blanks,ReportKind.Detailed,ReportKind.Inspection})
                files.Add(new ReportFile(kind));
        if(Selected.Length>0) files.Add(new ReportFile(ReportKind.Selected));
        if(Material.Length>0) files.Add(new ReportFile(ReportKind.Material));
        files.AddRange(Cards.Select(row=>new ReportFile(ReportKind.Cards,row)));
        Files=files.ToArray();
    }

    internal static string FileCount(int count) => count+" "+(count%100 is >=11 and <=14 ? "файлов" :
        (count%10) switch { 1=>"файл", 2 or 3 or 4=>"файла", _=>"файлов" });

    internal string? Unavailable(ReportKind kind) => kind switch
    {
        ReportKind.Cards when Cards.Length==0 => HasSelection ? "В выборе нет деталей с гибами" : "В изделии нет деталей с гибами",
        ReportKind.Selected when Selected.Length==0 => "Нет отмеченных заготовок",
        ReportKind.Material when Material.Length==0 => "Выберите строку материала в составе",
        _ when Options.Count==0 => "В составе нет позиций",
        _ => null
    };
}

internal sealed class ReportTarget
{
    internal readonly ReportFile File;
    internal readonly string Path;
    internal ReportTarget(ReportFile file,string path) => (File,Path)=(file,path);

    internal static ReportTarget[] Plan(string folder,ComponentRow product,IEnumerable<ReportFile> files,
        CancellationToken token,bool checkDisk=true)
    {
        var taken=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool exists=checkDisk && Directory.Exists(folder);
        bool? cardsExist=null;
        return files.Select(file=>
        {
            token.ThrowIfCancellationRequested();
            bool check=exists && (file.Part==null ||
                (cardsExist??=Directory.Exists(System.IO.Path.Combine(folder,ReportFile.Caption(ReportKind.Cards)))));
            return new ReportTarget(file,file.PathFor(folder,product,taken,check,token));
        }).ToArray();
    }
}

// One inspection feeds the whole package. Nested plans use the original inspected
// geometry, but have independent stock quantities, placements and review notes.
internal sealed class ReportPackage
{
    internal readonly ReportScope Scope;
    internal readonly ReportFile[] Files;
    internal readonly ProductionOptions Settings;
    internal readonly ExportResult Output=new();
    internal readonly List<ReportTarget> Saved=new();
    internal readonly Dictionary<ComponentRow,ExportOptions> Choices;
    internal readonly bool Check,WithCards,MeasureStock;
    internal ProductionBatch Batch { get; private set; }=null!;
    private readonly bool fullPlan;
    private ProductionBatch? selection,material;
    private readonly Dictionary<ComponentRow,ProductionItem> cards=new();

    internal ReportPackage(ReportScope scope,ReportFile[] files,ProductionOptions options)
    {
        Scope=scope;
        Files=files;
        Settings=options.Copy();
        Settings.Volume=scope.Volume;
        Settings.Subset=false;
        bool Has(ReportKind kind)=>files.Any(f=>f.Kind==kind);
        Check=Has(ReportKind.Inspection);
        WithCards=Has(ReportKind.Cards);
        MeasureStock=Has(ReportKind.Pdo) || Has(ReportKind.Blanks);
        fullPlan=Has(ReportKind.Pdo) || Has(ReportKind.Detailed) || Check;
        if(fullPlan) Choices=new Dictionary<ComponentRow,ExportOptions>(scope.Options);
        else
        {
            var needed=new HashSet<ComponentRow>();
            if(Has(ReportKind.Blanks))
                needed.UnionWith(scope.Options.Keys.Where(r=>r.IsItem || options.Sections.Includes(r.Section)));
            if(Has(ReportKind.Selected)) needed.UnionWith(scope.Selected);
            if(Has(ReportKind.Material)) needed.UnionWith(scope.Material);
            if(WithCards) needed.UnionWith(files.Select(f=>f.Part).OfType<ComponentRow>());
            bool blanksOnly=files.Length==1 && Has(ReportKind.Blanks);
            Choices=scope.Options.Where(p=>needed.Contains(p.Key))
                .ToDictionary(p=>p.Key,p=>blanksOnly ? p.Value & ExportOptions.Allowance : p.Value);
        }
    }

    internal void Prepare(ProductionBatch inspected,CancellationToken token)
    {
        Batch=inspected;
        Output.Warnings.AddRange(inspected.Output.Warnings.Distinct());
        var byRow=Batch.Items.ToDictionary(i=>i.Row);
        ProductionBatch Subset(ComponentRow[] rows)
        {
            var slice=new ProductionBatch(Batch.Product,Scope.Data.Rows);
            slice.Items.AddRange(rows.Select(r=>byRow[r].ForReport()));
            var parameters=Settings.Copy();
            parameters.Subset=true;
            slice.PlanStock(parameters,token);
            return slice;
        }
        token.ThrowIfCancellationRequested();
        if(Files.Any(f=>f.Kind==ReportKind.Selected)) selection=Subset(Scope.Selected);
        if(Files.Any(f=>f.Kind==ReportKind.Material)) material=Subset(Scope.Material);
        foreach(var file in Files)
            if(file.Part is { } part) cards[part]=byRow[part];
        if(fullPlan)
        {
            Batch.PlanStock(Settings,token);
            if(Files.Any(f=>f.Kind==ReportKind.Pdo)) Batch.Reports=new ProductionReports(Batch,token);
            Output.StockSummary=Batch.Output.StockSummary;
            Output.StockDetails=Batch.Output.StockDetails;
        }
    }

    internal IReportDocument Document(ReportFile file,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch(file.Kind)
        {
            case ReportKind.Pdo: return StockWorkbook.Pdo(Batch.Reports!,token);
            case ReportKind.Detailed: return StockWorkbook.Detailed(Batch,token);
            case ReportKind.Selected: return StockWorkbook.Detailed(selection!,token);
            case ReportKind.Material: return StockWorkbook.Detailed(material!,token);
            case ReportKind.Blanks: return Batch.BlankDocument(Settings,token);
            case ReportKind.Inspection: return ShopPdf.ReportPages(Batch);
            case ReportKind.Cards:
                var item=cards[file.Part!];
                if(ProductionBatch.CardIssue(item) is string reason)
                    throw new UserInputException(reason);
                return ShopPdf.CardPages(item,Batch.Product,Settings.A3);
            default: throw new ArgumentOutOfRangeException(nameof(file));
        }
    }

    internal void Write(string folder,CancellationToken token,Action checkSources,Action<string,int,int> progress)
    {
        var targets=ReportTarget.Plan(folder,Batch.Product,Files,token);
        for(int index=0;index<targets.Length;index++)
        {
            token.ThrowIfCancellationRequested();
            var target=targets[index];
            var file=target.File;
            string label=file.Part?.Description ?? file.Title;
            progress(label,index,targets.Length);
            if(file.Part is { } part && ProductionBatch.CardIssue(cards[part]) is string reason)
            {
                Output.SkippedCards.Add("Карта пропущена · "+label+" · "+reason);
                continue;
            }
            int errors=Output.Errors.Count;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target.Path)!);
                int before=Output.Files.Count;
                ExportFiles.Write(Output,target.Path,temp=>Document(file,token).Save(temp,token),()=>
                {
                    token.ThrowIfCancellationRequested();
                    // Losing the shared source invalidates every remaining document.
                    // A local file failure still belongs to just that document.
                    try { checkSources(); }
                    catch (Exception ex) when (ex is not (OperationCanceledException or AssemblySourceException))
                    {
                        throw new AssemblySourceException("Не удалось повторно проверить источник. Формирование остановлено. "+
                            "Обновите состав и повторите проверку. "+ex.Message);
                    }
                    token.ThrowIfCancellationRequested();
                });
                if(Output.Files.Count>before)
                {
                    Saved.Add(target);
                    if(!fullPlan && file.Kind==ReportKind.Blanks) Output.StockSummary=Batch.Output.StockSummary;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Output.Errors.Add(ex.Message);
            }
            for(int i=errors;i<Output.Errors.Count;i++) Output.Errors[i]=label+" · "+Output.Errors[i];
        }
    }
}
