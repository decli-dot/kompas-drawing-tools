using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private readonly CommandButton inspect = new("Проверить ▾", style:CommandStyle.Quiet);
    private readonly CommandButton reportsMenu = new("Отчёты", style:CommandStyle.Quiet) { AccessibleName="Отчёты" };
    private StockPlan? lastLayout;
    private readonly List<SheetEdits> corrections=new();
    private readonly CommandButton productionMenu = new("Раскрой ▾", style:CommandStyle.Quiet);
    private readonly OptionCheck onlyIssues = new("С замечаниями") { AccessibleName = "Только с замечаниями" };
    private ProductionOptions production = new();
    private readonly Dictionary<ComponentRow,ReviewIssue[]> review = new();
    private readonly HashSet<ComponentRow> verified = new();

    private void CompareSpecifications()
    {
        var data = composition;
        if (data == null || Busy) return;
        Run("Чтение спецификаций…", token =>
        {
            var session = preview.Worker.Connect();
            string? Choose(string code, string[] paths) => (string?)Invoke(new Func<string?>(() =>
                closeAfter || token.IsCancellationRequested ? null : ProductionDialog.ChooseDrawing(this, code, paths)));
            return session.CompareSpecifications(data, token, s => Post(() => Message(s)), Choose);
        }, text =>
        {
            if (closeAfter || data != composition) return;
            Message(text.Split('\r')[0]);
            ContentDialog.Inform(this, "Сверка спецификаций", text);
        });
    }

    private Dictionary<ComponentRow,ExportOptions> CurrentOptions(AssemblyComposition data) =>
        data.Positions.ToDictionary(i => i,OptionsFor);

    private const string IgnoredChangesNotice =
        "Выгрузка по открытому составу. Изменения указанных моделей игнорируются до обновления состава.";

    private void UpdateSourceTitle()
    {
        var data = composition;
        var source = data?.Complete;
        bool ignoring = source?.IgnoringAssemblyChanges == true;
        bool blocked = !ignoring && source?.SourceNotice.Length > 0;
        sourceState.ForeColor = blocked ? Error : ignoring ? Warning : Muted;
        bool localized = FromDisk && source?.LocalizedReferences > 0;
        SetLiveText(sourceState, blocked ? "Выгрузка заблокирована" : ignoring ? "Изменения игнорируются" :
            localized ? $"Временная копия · исправлено ссылок {source!.LocalizedReferences}" :
            FromDisk ? "Сохранённая версия с диска" : "Открытая модель", blocked);
        sourceAction.Text = ignoring ? "Отменить разрешение" : blocked ?
            source!.CanIgnoreAssemblyChanges ? "Выбрать источник…" : "Подробнее…" : "";
        sourceAction.Visible = sourceAction.Text.Length > 0;
        sourceAction.Parent?.PerformLayout();
        hints.SetToolTip(sourceState, ignoring ? IgnoredChangesNotice : blocked ? source!.SourceNotice :
            localized ? "Сетевые ссылки на сборки заменены локальными только во временной копии. Исходники не изменены." : "");
        title.Text = data?.Product.Description ?? "";
        if (FromDisk) title.Text = "Сохранённая версия · " + title.Text;
        if (data?.Complete.IgnoringAssemblyChanges == true)
            title.Text = "Изменения игнорируются · " + title.Text;
        else if (data?.Complete.SourceNotice.Length > 0) title.Text += " · Выгрузка остановлена";
        if (data?.Omitted.Length > 0) title.Text += " · Замены · исключено позиций " + data.Omitted.Length;
    }

    private const string SourceChoiceReminder =
        "Выгрузка остановлена. Нажмите здесь, чтобы выбрать открытый состав или версию с диска.";

    private void ChooseAssemblySource(AssemblyComposition source)
    {
        if (Busy || closeAfter || source != composition?.Complete || !source.CanIgnoreAssemblyChanges) return;
        if (source.IgnoringAssemblyChanges)
        {
            source.SetIgnoreAssemblyChanges(false);
            measuring?.Cancel();
            InvalidateReports();
            RefreshChecks();
            UpdateSourceTitle();
            Message(source.SourceNotice,true);
            return;
        }
        using var dialog=SourceChoiceDialog(source);
        var answer = dialog.ShowDialog(this);
        if (Busy || closeAfter || source != composition?.Complete) return;
        if (answer == DialogResult.No) LoadSavedVersion(source);
        if (answer != DialogResult.OK) return;
        source.SetIgnoreAssemblyChanges(true);
        InvalidateReports();
        RefreshChecks();
        UpdateSourceTitle();
        SessionDiagnostics.Note(IgnoredChangesNotice);
        Message(IgnoredChangesNotice);
        if (InReports) CalculateReports();
        else MeasureMissingSheets();
    }

    private string? Target(AssemblyComposition tree, bool write = true,string? directory=null)
    {
        var source = tree.Complete;
        if (write && source.SourceNotice.Length != 0 && !source.IgnoringAssemblyChanges)
        {
            Message(source.CanIgnoreAssemblyChanges ? SourceChoiceReminder : source.SourceNotice, true);
            return null;
        }
        if (string.IsNullOrWhiteSpace(directory ?? ExportFolder)) ChooseFolder();
        if (string.IsNullOrWhiteSpace(directory)) directory=ExportFolder;
        if (string.IsNullOrWhiteSpace(directory)) return null;
        try { return ExportDestination.Resolve(directory!,tree.Product); }
        catch (Exception ex) { Message(ex.Message,true); return null; }
    }

    private void CompleteFiles(ExportResult output, int count = 0)
    {
        if (output.StockDetails.Length > 0) log.Insert(0,output.StockDetails);
        if (output.Files.Count + output.Errors.Count + output.SkippedCards.Count > 0) log.Add(output.Details);
        if (composition?.Complete.IgnoringAssemblyChanges == true) log.Insert(0,IgnoredChangesNotice);
        if (composition != null)
            foreach (string text in output.Errors) errors.Add((composition.Product,text));
        int versions = output.Files.Count(f=>f.EndsWith(".kdt.json",StringComparison.OrdinalIgnoreCase));
        int made = count + output.Files.Count - versions;
        Message((output.StockSummary.Length>0 ? output.StockSummary+" · " : "")+
            (made == 0 && versions != 0 ? "Версия сохранена" : $"Создано файлов {made}" +
            (versions == 0 ? "" : " · Версия сохранена")) +
            (output.SkippedCards.Count==0 ? "" : $" · Пропущено карт {output.SkippedCards.Count}") +
            $" · Ошибок записи {errors.Count}",errors.Count > 0);
    }

    private void ConfigureFormats()
    {
        if (composition==null || Busy) return;
        using var dialog=ProductionDialog.Formats(composition.Rows,production);
        var previous=production.Formats;
        if (dialog.ShowDialog(this)!=DialogResult.OK || SheetFormat.Same(previous,production.Formats)) return;
        lastLayout=null;
        InvalidateReports();
        review.Clear();
        verified.Clear();
        ClearIssues();
        log.Clear();
        results.Clear();
        RefreshChecks();
        if (!FilteringIssues) UpdateTree();
        if (InReports) CalculateReports();
        else Message("Габариты листа обновлены. Откройте предпросмотр раскроя для пересчёта.");
    }

    private void PreviewLayout() => Review(new ProductionOptions { Subset=selected.Count>0 },previewLayout:true);

    private void Remember(StockPlan plan)
    {
        if (plan!=lastLayout && !plan.Subset) InvalidateReports();
        lastLayout=plan;
        if (plan.Edits is not SheetEdits edits) return;
        corrections.RemoveAll(e=>e.SameJob(edits));
        if (edits.Unsaved || edits.FileName!=null) corrections.Add(edits);
    }

    internal void OpenLayout(string path,bool recovery=false)
    {
        var data=composition;
        if (data==null || Busy || closeAfter || IsDisposed) return;
        table.EndEdit();
        Run("Сверка сохранённого раскроя с моделью…",token=>
        {
            var file=SheetLayoutFile.Read(path);
            SheetFormat[]? AskFormats(ComponentRow[] rows) => (SheetFormat[]?)Invoke(new Func<SheetFormat[]?>(() =>
            {
                if (closeAfter || token.IsCancellationRequested || composition!=data) return null;
                var draft=new ProductionOptions();
                using var dialog=ProductionDialog.Formats(rows,draft,prompt:true,legacy:true);
                return dialog.ShowDialog(this)==DialogResult.OK ? draft.Formats : null;
            }));
            var choices=file.Resolve(data,AskFormats);
            token.ThrowIfCancellationRequested();
            var settings=new ProductionOptions { Formats=file.Formats ?? Array.Empty<SheetFormat>(), SheetGap=file.Gap,UseCutouts=file.AutomaticCutouts,Subset=file.Subset };
            var session = preview.Worker.Connect();
            var batch=session.InspectProduct(data,choices,false,true,token,s=>Post(()=>Message(s)),progress:InspectProgress);
            Post(()=>Message("Проверка развёрток и восстановление правок…"));
            batch.PlanStock(settings,token);
            SheetEdits.Open(batch.Plan!,file,path,token,recovery);
            token.ThrowIfCancellationRequested();
            return (file,choices,batch);
        }, result=>
        {
            if (data!=composition || closeAfter) return;
            var (file,choices,batch)=result;
            var plan=batch.Plan!;
            if (corrections.Any(e=>e.Unsaved && e.SameJob(plan.Edits!)) &&
                !ContentDialog.Ask(this,"Открыть раскрой","Для этого набора деталей есть несохранённые правки. Заменить их раскроем из файла?",
                    "Заменить",DialogSubject.File(path),path)) return;
            production.Formats=plan.Formats;
            production.SheetGap=file.Gap;
            production.UseCutouts=file.AutomaticCutouts;
            selected.Clear();
            foreach (var pair in choices.Where(p=>p.Key.CanDxf))
            {
                if (file.Subset) selected.Add(pair.Key);
                SetMode(pair.Key,"angles",pair.Value);
                if (Eligible(pair.Key,"chamferLines")) SetMode(pair.Key,"chamferLines",pair.Value);
                if (pair.Key.Flange!=null) SetCheck(pair.Key,"allowance",pair.Value.HasFlag(ExportOptions.Allowance));
                SetCheck(pair.Key,"marking",(pair.Value&ExportOptions.Mark)!=0);
            }
            SyncChecks("select");
            SyncChecks("angles");
            SyncChecks("chamferLines");
            SyncChecks("marking");
            SyncChecks("allowance");
            foreach (var item in batch.Items.Where(i=>i.Layout!=null))
                SetLayoutDimensions(item.Row,item.Size,item.Layout!);
            Remember(plan);
            Message(recovery || file.FormatsChanged ? $"Раскрой восстановлен · листов {plan.Sheets} · сохраните проект через Ctrl + S" :
                $"Раскрой проверен · листов {plan.Sheets} · "+Path.GetFileName(path));
            Post(()=>{ if (composition==data) ShowLayout(plan); });
        },cancelled:"Открытие отменено. Текущий раскрой сохранён в памяти.");
    }

    private void ShowLayout(StockPlan plan)
    {
        var data=composition;
        if (data==null || Busy || closeAfter || IsDisposed) return;
        var previous=reports?.Plan==plan ? reports : null;
        using var window=new SheetLayoutPreview(plan,data.Product,ExportFolder,
            production.LayoutAutosave ? RecoveryFolder(data.Product) : null,corrections);
        window.LeavingPlan+=Remember;
        var decision=window.ShowDialog(this);
        if (window.ActivePlan!=plan)
        {
            plan=window.ActivePlan;
            production.SheetGap=plan.Gap;
            production.UseCutouts=plan.UseCutouts;
            if (previous==null) InvalidateReports();
        }
        Remember(plan);
        if (previous!=null)
        {
            reports=previous.WithLayout(plan);
            reportView?.RefreshLayout(reports);
            if (InReports && reportView==null) PresentReports();
            UpdateReportTabs(ClientSize.Width);
            Message(plan.Summary,plan.Missed!=0);
        }
        else if (!plan.Subset) InvalidateReports();
        if (window.RequestedFile is string path) { OpenLayout(path);return; }
        if (plan.Edits?.IsSaved==true) Message("Раскрой сохранён · "+plan.Edits.FileName);
        else if (plan.Edits?.Unsaved==true)
            Message($"Раскрой · {plan.Sheets} лист. · "+(window.Autosaved ? "создана автокопия" : "правки только в памяти"));
        if (decision!=DialogResult.OK || Target(data) is not string target) return;
        int? sheetNumber=window.RequestedSheet;
        var naming=production.Naming;
        Run("Сверка состава перед выгрузкой раскроя…",token=>
        {
            var session = preview.Worker.Connect();
            data.CheckCurrent(session.Read(token, data));
            session.CheckLayoutSources(plan,token,sheetNumber);
            session.CheckOutputSources(data,token);
            Post(()=>Message(sheetNumber is int n ? $"Выгрузка листа № {n} в DXF…" :
                $"Выгрузка раскроя в DXF · листов {plan.Sheets}…"));
            var result=new ProductionBatch(data.Product);
            result.WritePreview(target,plan,token,sheetNumber,()=>session.CheckOutputSources(data,token),naming);
            return result.Output;
        },result=>{ log.Clear(); ClearIssues(); CompleteFiles(result); });
    }

    private void AcceptReview(ProductionBatch batch, bool check)
    {
        log.Clear();
        ClearIssues();
        if (check)
        {
            review.Clear();
            verified.Clear();
            results.Clear();
            foreach (var warning in batch.Output.Warnings) log.Add(warning);
            coverage=$"Проверка изделия · {DateTime.Now:HH:mm:ss} · позиций {batch.Items.Count} · " +
                $"контуров {batch.Items.Count(i=>i.Layout!=null)} · вне раскроя {batch.Plan?.Missed}";
        }
        foreach (var (entry,issues) in batch.Review())
        {
            var row = entry.Row;
            UpdatePositionKind(row,entry.StockKind);
            if (entry.Layout != null) SetLayoutDimensions(row,entry.Size,entry.Layout);
            if (issues.Length == 0)
            {
                if (check) verified.Add(row);
                continue;
            }
            if (check) review[row] = issues;
            else foreach (var issue in issues) notices.Add((row,issue));
            log.Add(row.Description + "\r\n" + string.Join("\r\n",issues.Select(i=>i.Description)));
        }
        if (check)
        {
            var counts = new ReviewCounts(review.Values.SelectMany(list=>list));
            log.Insert(0,$"Проверено позиций {batch.Items.Count} · С замечаниями {review.Count}\r\n"+counts.Summary);
        }
    }

    private void Review(ProductionOptions? output = null, bool previewLayout=false, bool offerReport=false)
    {
        var data = composition;
        if (data == null || Busy) return;
        table.EndEdit();
        bool write = output != null && !previewLayout;
        string? target = write ? Target(data) : null;
        if (write && target == null) return;
        bool check = output == null;
        var options = CurrentOptions(data);
        var parameters = output ?? new ProductionOptions();
        parameters.Naming=production.Naming;
        parameters.Formats=production.Formats;
        parameters.SheetGap=production.SheetGap;
        parameters.UseCutouts=production.UseCutouts;
        parameters.Kerf=production.Kerf;
        parameters.Volume=Volume;
        if (!check)
        {
            // The preview and direct DXF must account for exactly the same request.
            options = options.Where(p => (selected.Count == 0 || selected.Contains(p.Key)) && LayoutPosition(p.Key))
                .ToDictionary(p=>p.Key,p=>p.Value);
            if (options.Count == 0) { Message(previewLayout ? "Нет листовых деталей для предпросмотра." :
                "В выборе нет подходящих заготовок.", true); return; }
        }
        parameters.Corrections=corrections.ToArray();
        Run(check ? "Проверка изделия…" : previewLayout ? "Подготовка развёрток…" : "Подготовка документов…", token =>
        {
            var session = preview.Worker.Connect();
            if (write) session.CheckOutputSources(data,token);
            var batch = session.InspectProduct(data,options,check,true,token,s=>Post(()=>Message(s)),
                progress:InspectProgress);
            Post(()=>Message(previewLayout ? "Размещение заготовок на листах…" :
                "Расчёт раскроя листов и хлыстов…"));
            if (write)
            {
                session.CheckOutputSources(data,token,batch.Items);
                batch.WriteDocuments(target!,parameters,token,beforePublish:()=>session.CheckOutputSources(data,token,batch.Items));
            }
            else batch.PlanStock(parameters,token);
            token.ThrowIfCancellationRequested();
            return batch;
        }, batch =>
        {
            if (batch.Plan is { Sheets: >0 }) Remember(batch.Plan);
            if (batch.Reports!=null) AcceptReports(batch.Reports);
            if (previewLayout)
            {
                // Previewing must not replace the previous export report.
                var plan=batch.Plan!;
                foreach (var item in batch.Items.Where(i=>i.Layout!=null))
                    SetLayoutDimensions(item.Row,item.Size,item.Layout!);
                if (plan.Sheets==0)
                {
                    Message("Нет размещённых заготовок. " + plan.Notes.FirstOrDefault().Note,true);
                    if (!closeAfter) ContentDialog.Warn(this,"Нет размещённых заготовок",
                        plan.Notes.FirstOrDefault().Note ?? "Проверьте размеры заготовок и формат листа.",plan.Details);
                    return;
                }
                Message(plan.SheetSummary,plan.SkippedSheets>0);
                Post(()=>{ if (composition==data) ShowLayout(plan); });
                return;
            }
            AcceptReview(batch, check);
            if (output == null)
            {
                log.Insert(1,batch.Output.StockDetails);
                Message(batch.Output.StockSummary);
            }
            else
            {
                if (batch.Plan is { } layout) batch.Output.StockSummary=layout.SheetSummary;
                CompleteFiles(batch.Output);
                if (!closeAfter && batch.Plan is { SkippedSheets: >0 } partial)
                    ContentDialog.Warn(this,"Часть заготовок вне раскроя",
                        partial.SheetSummary+"\r\nПеред изготовлением проверьте пропуски.",partial.Details);
            }
        }, after:offerReport ? ShowAnalysisReport : null);
    }

    private void ChooseVersion()
    {
        using var dialog = new OpenFileDialog { Title = "Версия для сравнения", Filter = "Версии изделия|*.kdt.json" };
        if (composition != null && Directory.Exists(AssemblyVersion.DirectoryName(ExportFolder)))
            dialog.InitialDirectory = AssemblyVersion.DirectoryName(ExportFolder);
        if (dialog.ShowDialog(this) == DialogResult.OK) VersionAction(false,dialog.FileName);
    }

    private void VersionAction(bool save, string? file = null)
    {
        var data = composition;
        if (data == null || Busy || Target(data,save) is not string target) return;
        table.EndEdit();
        var options = CurrentOptions(data);
        Run(save ? "Сохранение версии…" : "Сравнение версий…",token =>
        {
            var session = preview.Worker.Connect();
            var output = new ExportResult();
            var before = save ? null : AssemblyVersion.Open(file ?? AssemblyVersion.Latest(target)
                ?? throw new UserInputException("В папке нет версии. Выберите файл версии или сохраните текущий состав."));
            var now = session.Snapshot(data,options,token,s=>Post(()=>Message(s)));
            if (save)
            {
                session.CheckOutputSources(data,token);
                now.Save(target,output,()=>session.CheckOutputSources(data,token));
            }
            return (before, changes:before == null ? null : now.Compare(before,token), output);
        },result =>
        {
            if (save) { log.Clear(); ClearIssues(); CompleteFiles(result.output); return; }
            var changes = result.changes!;
            Message($"Изменений {changes.Count} · версия от {result.before!.Created}");
            Post(() =>
            {
                if (IsDisposed || data != composition || Busy) return;
                var items = new HashSet<ComponentRow>(changes.Where(c=>c.Entry.Current != null && c.Entry.Cutting)
                    .Select(c=>c.Entry.Current!));
                var decision = ProductionDialog.Compare(this,result.before!,changes,items.Count);
                if (decision == DialogResult.Yes && items.Count > 0) Export(false, items, true);
                else if (decision == DialogResult.OK) Export(true,null,true);
            });
        });
    }
}
