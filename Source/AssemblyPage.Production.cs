using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private readonly CommandButton inspect = new("Проверить изделие");
    private readonly CommandButton showLayout = new("Предпросмотр раскроя");
    private StockPlan? lastLayout;
    private readonly List<SheetEdits> corrections=new();
    private readonly CommandButton productionMenu = new("Производство ▾");
    private readonly OptionCheck onlyIssues = new("Только с замечаниями");
    private readonly ProductionOptions production = new() { FullWorkbook = true };
    private readonly Dictionary<ComponentRow,List<string>> review = new();

    private void AddProductionCommands(TableLayoutPanel path)
    {
        foreach (Control command in new Control[]{ onlyIssues, inspect, showLayout, productionMenu })
        {
            path.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            command.Margin = new Padding(8, 2, 0, 0);
            command.Dock = DockStyle.None;
            command.Anchor = AnchorStyles.Right;
            path.Controls.Add(command, path.ColumnStyles.Count - 1, 0);
        }
        onlyIssues.Font = Small;
        onlyIssues.Size = new Size(this.Dp(176), this.Dp(30));
        path.SizeChanged += (_,_) =>
        {
            onlyIssues.Visible = path.Width >= this.Dp(1010);
            inspect.Visible = path.Width >= this.Dp(750);
            showLayout.Visible = path.Width >= this.Dp(1140);
            productionMenu.Text = path.Width < this.Dp(585) ? "Ещё ▾" : "Производство ▾";
            productionMenu.Size = productionMenu.GetPreferredSize(Size.Empty);
        };
        onlyIssues.CheckedChanged += (_,_) => { if (!filling) UpdateTree(); };
        inspect.Click += (_,_) => Review();
        showLayout.Click += (_,_) => PreviewLayout();
        productionMenu.Click += (_,_) =>
        {
            var menu = PrepareMenu();
            void ActionItem(string text, Action action, bool active = false)
            {
                var command = new ToolStripMenuItem(text) { Checked = active };
                command.Click += (_,_) => action();
                menu.Items.Add(command);
            }
            ActionItem("Проверить изделие", () => Review());
            ActionItem("Проверить и сообщить об ошибке…",()=>Review(offerReport:true));
            ActionItem("Только с замечаниями", () => onlyIssues.Checked = !onlyIssues.Checked, onlyIssues.Checked);
            ActionItem("Отчёт о проверке · PDF", () => Review(new ProductionOptions { Report = true }));
            menu.Items.Add(new ToolStripSeparator());
            string scope = selected.Count == 0 ? "вся сборка" : "выбрано " + selected.Count;
            ActionItem("Восстановить связи…", FindLinks);
            ActionItem("Сверить спецификации A3D и CDW…", CompareSpecifications);
            ActionItem("Замены по спецификации…",ChooseAlternatives,composition?.Omitted.Length>0);
            if (composition is { Omitted.Length: >0 } variant)
                ActionItem("Вернуть полный состав",()=>ApplyVariant(variant.Complete));
            ActionItem("Подготовка заготовок…",ConfigureBlanks);
            ActionItem("Габариты листа…", ConfigureFormats,production.Formats.Length!=0);
            ActionItem("Предпросмотр раскроя · " + scope, PreviewLayout);
            ActionItem("Открыть раскрой…", () =>
            {
                if (composition!=null && SheetLayoutPreview.ChooseFile(this,composition.Product,folder.Text,
                    lastLayout?.Edits?.FileName) is string path) OpenLayout(path);
            });
            if (composition!=null && RecoveryFolder(composition.Product) is string recovery && Directory.Exists(recovery))
                ActionItem("Восстановить раскрой…", () => RestoreLayout(recovery,false));
            if (lastLayout is { } previous)
                ActionItem("Последний раскрой · " + (previous.Subset ? "по выбору" : "вся сборка") +
                    " · листов " + previous.Sheets + (previous.Edits?.Changed==true ? " · ручная правка" : ""),
                    () => ShowLayout(previous));
            ActionItem("Отчёт ПДО · Excel · всё изделие", () => Review(new ProductionOptions { Workbook = true }));
            if (table.CurrentRow?.Tag is ComponentNode current && current.Item.Section == SpecificationSection.Materials)
                ActionItem("Ведомость текущего материала · Excel", () =>
                    Review(new ProductionOptions { Workbook = true, Subset = true }, material: current.Item));
            if (selected.Count>0)
                ActionItem("Ведомость заготовок · Excel · " + scope,
                    () => Review(new ProductionOptions { Workbook = true, Subset = true }));
            ActionItem("Раскрой листов · DXF · " + scope,
                () => Review(new ProductionOptions { SheetDxf = true, Subset = selected.Count>0 }));
            ActionItem("Карты гибов · PDF · " + scope, () => Review(new ProductionOptions { Cards = true, A3 = production.A3 }));
            menu.Items.Add(new ToolStripSeparator());
            ActionItem("Сохранить версию", () => VersionAction(true));
            ActionItem("Сравнить с последней версией…", () => VersionAction(false));
            ActionItem("Сравнить с файлом версии…", ChooseVersion);
            menu.Items.Add(new ToolStripSeparator());
            ActionItem("Настроить выгрузку и папки…", ConfigureProduction);
            menu.Show(productionMenu, new Point(productionMenu.Width,0),ToolStripDropDownDirection.AboveLeft);
        };
    }

    private void CompareSpecifications()
    {
        var data = composition;
        if (data == null || Busy) return;
        Run("Чтение спецификаций…", token =>
        {
            using var session = new KompasAssembly();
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

    private bool HasIssue(ComponentRow item) => review.ContainsKey(item) || item.ReportProblem ||
        item.PurchaseIssue != "" || item.IsItem && item.Warning != "" ||
        item.PreviewProblem != "" || item.IsItem && (item.Material.Length == 0 ||
        item.ExportMarking.Length == 0 || item.Spec.Sheet && !item.CanDxf) ||
        results.TryGetValue(item,out var r) && (r.Errors.Count > 0 || r.Warnings.Count > 0);

    private Dictionary<ComponentRow,ExportOptions> CurrentOptions(AssemblyComposition data) =>
        data.Rows.Skip(1).ToDictionary(i => i,OptionsFor);

    private string? Target(AssemblyComposition tree)
    {
        if (string.IsNullOrWhiteSpace(folder.Text)) ChooseFolder();
        if (string.IsNullOrWhiteSpace(folder.Text)) return null;
        try { return folder.Text = ExportFiles.ProductFolder(Path.GetFullPath(folder.Text.Trim()),tree.Product); }
        catch (Exception ex) { Message(ex.Message,true); return null; }
    }

    private void CompleteFiles(ExportResult output, int count = 0)
    {
        if (output.StockDetails.Length > 0) log.Insert(0,output.StockDetails);
        if (output.Files.Count + output.Errors.Count > 0) log.Add(output.Details);
        if (composition != null)
            foreach (string text in output.Errors) errors.Add((composition.Product,text));
        int versions = output.Files.Count(f=>f.EndsWith(".kdt.json",StringComparison.OrdinalIgnoreCase));
        int made = count + output.Files.Count - versions;
        Message((output.StockSummary.Length>0 ? output.StockSummary+" · " : "")+
            (made == 0 && versions != 0 ? "Версия сохранена" : $"Создано файлов {made}" +
            (versions == 0 ? "" : " · Версия сохранена")) + $" · Ошибок {errors.Count}",errors.Count > 0);
    }

    private void ConfigureFormats()
    {
        if (composition==null || Busy) return;
        using var dialog=ProductionDialog.Formats(composition.Rows,production);
        var previous=production.Formats;
        if (dialog.ShowDialog(this)!=DialogResult.OK || SheetFormat.Same(previous,production.Formats)) return;
        lastLayout=null;
        review.Clear();
        ClearIssues();
        log.Clear();
        results.Clear();
        foreach (var row in RowsInTable)
        {
            var item=Node(row).Item;
            row.Cells["result"].Value=InitialStatus(item);
            row.Cells["result"].ToolTipText=item.Status;
            row.Cells["result"].Style.ForeColor=HasIssue(item) ? Warning : item.CanDxf || item.CanIges ? Accent : Ink;
        }
        UpdateTree();
        Message("Габариты листа обновлены. Откройте предпросмотр раскроя для пересчёта.");
    }

    private void PreviewLayout() => Review(new ProductionOptions { Subset=selected.Count>0 },previewLayout:true);

    private void Remember(StockPlan plan)
    {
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
        Run("Сверка сохранённого раскроя со сборкой…",token=>
        {
            var file=SheetLayoutFile.Read(path);
            var choices=file.Resolve(data);
            var settings=new ProductionOptions { Formats=file.Formats ?? Array.Empty<SheetFormat>(), SheetGap=file.Gap,UseCutouts=file.AutomaticCutouts,Subset=file.Subset };
            using var session=new KompasAssembly();
            var batch=session.InspectProduct(data,choices,false,true,token,s=>Post(()=>Message(s)));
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
                    "Заменить")) return;
            production.Formats=plan.Formats;
            production.SheetGap=file.Gap;
            production.UseCutouts=file.AutomaticCutouts;
            selected.Clear();
            foreach (var pair in choices.Where(p=>p.Key.CanDxf))
            {
                if (file.Subset) selected.Add(pair.Key);
                SetCheck(pair.Key,"angles",(pair.Value&ExportOptions.BendAngles)!=0);
                SetCheck(pair.Key,"rightAngles",(pair.Value&ExportOptions.RightAngles)!=0);
                if (pair.Key.Flange!=null) SetCheck(pair.Key,"allowance",pair.Value.HasFlag(ExportOptions.Allowance));
                SetCheck(pair.Key,"marking",(pair.Value&ExportOptions.Mark)!=0);
            }
            SyncChecks("select");
            SyncChecks("angles");
            SyncChecks("marking");
            SyncChecks("allowance");
            foreach (var item in batch.Items.Where(i=>i.Layout!=null)) SetDimensions(item.Row,item.Size,"");
            Remember(plan);
            Message(recovery ? $"Раскрой восстановлен · листов {plan.Sheets} · сохраните проект через Ctrl + S" :
                $"Раскрой проверен · листов {plan.Sheets} · "+Path.GetFileName(path));
            Post(()=>{ if (composition==data) ShowLayout(plan); });
        });
    }

    private void ShowLayout(StockPlan plan)
    {
        var data=composition;
        if (data==null || Busy || closeAfter || IsDisposed) return;
        using var window=new SheetLayoutPreview(plan,data.Product,folder.Text,
            production.LayoutAutosave ? RecoveryFolder(data.Product) : null,corrections);
        window.LeavingPlan+=Remember;
        var decision=window.ShowDialog(this);
        if (window.ActivePlan!=plan)
        {
            plan=window.ActivePlan;
            production.SheetGap=plan.Gap;
            production.UseCutouts=plan.UseCutouts;
        }
        Remember(plan);
        if (window.RequestedFile is string path) { OpenLayout(path);return; }
        if (plan.Edits?.IsSaved==true) Message("Раскрой сохранён · "+plan.Edits.FileName);
        else if (plan.Edits?.Unsaved==true)
            Message($"Раскрой · {plan.Sheets} лист. · "+(window.Autosaved ? "создана автокопия" : "правки только в памяти"));
        if (decision!=DialogResult.OK || Target(data) is not string target) return;
        Run("Сверка состава перед выгрузкой раскроя…",token=>
        {
            using var session=new KompasAssembly();
            data.CheckCurrent(session.Read(token));
            session.CheckLayoutSources(plan,token);
            Post(()=>Message($"Выгрузка раскроя в DXF · листов {plan.Sheets}…"));
            var result=new ProductionBatch(data.Product);
            result.WritePreview(target,plan,token);
            return result.Output;
        },result=>{ log.Clear(); ClearIssues(); CompleteFiles(result); });
    }

    private void Review(ProductionOptions? output = null, bool previewLayout=false, ComponentRow? material=null, bool offerReport=false)
    {
        var data = composition;
        if (data == null || Busy) return;
        table.EndEdit();
        bool write = output != null && !previewLayout;
        string? target = write ? Target(data) : null;
        if (write && target == null) return;
        bool check = output == null || output.Report;
        var options = CurrentOptions(data);
        var parameters = output ?? new ProductionOptions();
        parameters.Formats=production.Formats;
        parameters.SheetGap=production.SheetGap;
        parameters.UseCutouts=production.UseCutouts;
        parameters.Kerf=production.Kerf;
        parameters.Volume=Volume;
        if (material != null)
            options = options.Where(p => p.Key.SameSupply(material)).ToDictionary(p => p.Key, p => p.Value);
        else if (!check && (!parameters.Workbook || parameters.Subset))
        {
            // Include unavailable leaf sheets in a full preview so that
            // the user can see which blanks could not be placed.
            options = options.Where(p => (selected.Count == 0 || selected.Contains(p.Key)) &&
                (p.Key.CanDxf || parameters.Workbook && p.Key.CanIges ||
                 previewLayout && !parameters.Subset && p.Key.IsItem && p.Key.Spec.Sheet))
                .ToDictionary(p=>p.Key,p=>p.Value);
            if (options.Count == 0) { Message(previewLayout ? "Нет листовых деталей для предпросмотра." :
                "В выборе нет подходящих заготовок.", true); return; }
        }
        parameters.Edits=corrections.FirstOrDefault(e=>e.Matches(options.Keys,parameters));
        Run(check ? "Проверка изделия…" : previewLayout ? "Подготовка развёрток…" : "Подготовка документов…", token =>
        {
            using var session = new KompasAssembly();
            var batch = session.InspectProduct(data,options,check,true,token,s=>Post(()=>Message(s)),cards:parameters.Cards);
            Post(()=>Message(previewLayout ? "Размещение заготовок на листах…" :
                parameters.Cards && !parameters.Workbook && !parameters.Report && !parameters.SheetDxf ?
                "Создание карт гибов…" : "Расчёт раскроя листов и труб…"));
            if (write) batch.WriteDocuments(target!,parameters,token);
            else batch.PlanStock(parameters,token);
            token.ThrowIfCancellationRequested();
            return batch;
        }, batch =>
        {
            if (batch.Plan is { Sheets: >0 }) Remember(batch.Plan);
            if (previewLayout)
            {
                // Previewing must not replace the previous export report.
                var plan=batch.Plan!;
                foreach (var item in batch.Items.Where(i=>i.Layout!=null))
                    SetDimensions(item.Row,item.Size,"");
                if (plan.Sheets==0)
                {
                    Message("Нет размещённых заготовок. " + plan.Notes.FirstOrDefault().Note,true);
                    if (!closeAfter) ContentDialog.Inform(this,"Предпросмотр раскроя",plan.Details);
                    return;
                }
                Message($"Раскрой · листов {plan.Sheets} · заготовок {plan.SheetLayouts().Sum(s=>s.Board.Parts.Count)}");
                Post(()=>{ if (composition==data) ShowLayout(plan); });
                return;
            }
            log.Clear();
            ClearIssues();
            if (check)
            {
                review.Clear();
                results.Clear();
                coverage=$"Проверка изделия · {DateTime.Now:HH:mm:ss} · позиций {batch.Items.Count} · " +
                    $"контуров {batch.Items.Count(i=>i.Layout!=null)} · вне раскроя {batch.Plan?.Missed}";
            }
            if (batch.Plan!=null)
                foreach (var note in batch.Plan.Notes.Where(n=>!n.Omitted)) warnings.Add((note.Item.Row,note.Note));
            foreach (var entry in batch.Items)
            {
                var row = entry.Row;
                if (entry.Layout != null) SetDimensions(row,entry.Size,"");
                var list = entry.Issues.Distinct().ToList();
                if (list.Count == 0) continue;
                if (check) review[row] = list;
                log.Add(row.Description + "\r\n" + string.Join("\r\n",list));
                foreach (string issue in list) warnings.Add((row,issue));
            }
            if (check)
            {
                foreach (var row in RowsInTable)
                {
                    var item = Node(row).Item;
                    var cell = row.Cells["result"];
                    cell.Value = InitialStatus(item);
                    cell.ToolTipText = review.TryGetValue(item,out var notes) ? string.Join("\r\n",notes) : (string)cell.Value;
                    cell.Style.ForeColor = HasIssue(item) ? Warning : item.CanDxf || item.CanIges ? Accent : Ink;
                }
                UpdateTree();
                log.Insert(0,$"Проверено позиций {batch.Items.Count} · С замечаниями {review.Count}");
            }
            if (output == null)
            {
                log.Insert(0,batch.Output.StockDetails);
                Message(batch.Output.StockSummary+" · С замечаниями "+review.Count);
            }
            else if (output.Cards && batch.Output.Files.Count == 0 && batch.Output.Errors.Count == 0)
                Message("В выбранных деталях нет гибов.");
            else CompleteFiles(batch.Output);
        }, after:offerReport ? ShowAnalysisReport : null);
    }

    private void ChooseVersion()
    {
        using var dialog = new OpenFileDialog { Title = "Версия для сравнения", Filter = "Версии изделия|*.kdt.json" };
        if (composition != null && Directory.Exists(AssemblyVersion.DirectoryName(folder.Text)))
            dialog.InitialDirectory = AssemblyVersion.DirectoryName(folder.Text);
        if (dialog.ShowDialog(this) == DialogResult.OK) VersionAction(false,dialog.FileName);
    }

    private void VersionAction(bool save, string? file = null)
    {
        var data = composition;
        if (data == null || Busy || Target(data) is not string target) return;
        table.EndEdit();
        var options = CurrentOptions(data);
        Run(save ? "Сохранение версии…" : "Сравнение версий…",token =>
        {
            using var session = new KompasAssembly();
            var output = new ExportResult();
            var before = save ? null : AssemblyVersion.Open(file ?? AssemblyVersion.Latest(target)
                ?? throw new UserInputException("В папке нет версии. Выберите файл версии или сохраните текущий состав."));
            var now = session.Snapshot(data,options,token,s=>Post(()=>Message(s)));
            if (save) now.Save(target,output);
            return (before, changes:before == null ? null : now.Compare(before), output);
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
