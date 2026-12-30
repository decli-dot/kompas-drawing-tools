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
    private readonly CommandButton inspect = new("Проверить ▾", style:CommandStyle.Quiet);
    private readonly CommandButton reportsMenu = new("Отчёты ▾", style:CommandStyle.Quiet);
    private StockPlan? lastLayout;
    private readonly List<SheetEdits> corrections=new();
    private readonly CommandButton productionMenu = new("Раскрой ▾", style:CommandStyle.Quiet);
    private readonly OptionCheck onlyIssues = new("С замечаниями") { AccessibleName = "Только с замечаниями" };
    private readonly ProductionOptions production = new() { FullWorkbook = true };
    private readonly Dictionary<ComponentRow,ReviewIssue[]> review = new();
    private readonly HashSet<ComponentRow> verified = new();

    private void ShowExportReport() =>
        ContentDialog.Inform(this, "Отчёт о выгрузке", string.Join("\r\n\r\n", log));

    private void ShowCommands(CommandButton source)
    {
        if (Busy) return;
        table.EndEdit();
        var menu = PrepareMenu();
        void ActionItem(string text, Action action, bool active = false, bool enabled = true, Symbol icon = Symbol.None, string shortcut = "")
        {
            var command = new ToolStripMenuItem(text) { Checked = active, Enabled = enabled, Tag = icon,
                ShortcutKeyDisplayString = shortcut };
            command.Click += (_,_) => { if (!Busy) action(); };
            menu.Items.Add(command);
        }
        void CheckNetworkLinks()
        {
            using var dialog = new NetworkLinksDialog(composition);
            dialog.ShowDialog(this);
        }
        string scope = selected.Count == 0 ? (composition?.StandalonePart == true ? "деталь" : "вся сборка") : "выбрано " + selected.Count;
        if (source == open)
        {
            ActionItem("Открыть документ…", ChooseDocument, icon: Symbol.Folder);
            if (FromDisk)
            {
                ActionItem("Вернуться к открытому документу", () => { if (LeaveSavedVersion()) RefreshComposition(); });
                ActionItem("Заново прочитать с диска", ReadSavedVersion);
                ActionItem("Закрыть сохранённую версию", () => LeaveSavedVersion());
            }
            else
            {
                if (composition?.StandalonePart != true || composition.Product.CanDxf)
                    ActionItem("DXF из открытой детали…", ExportPart);
                ActionItem(composition == null ? "Из открытого документа" : "Обновить состав", RefreshComposition);
                if (composition?.Complete is { SourceDetails.Length: > 0 } blocked)
                {
                    if (blocked.CanIgnoreAssemblyChanges)
                        ActionItem(blocked.IgnoringAssemblyChanges ? "Игнорировать изменения" : "Игнорировать изменения…",
                            () => ChooseAssemblySource(blocked), blocked.IgnoringAssemblyChanges);
                    if (!blocked.IgnoringAssemblyChanges)
                        ActionItem("Почему остановлена выгрузка…", () =>
                            ContentDialog.Inform(this, "Почему остановлена выгрузка", blocked.SourceDetails));
                }
                if (composition!=null && (!composition.StandalonePart || composition.Product.FileTime!=default))
                    ActionItem("Прочитать сохранённую версию…",ReadSavedVersion);
            }
            menu.Items.Add(new ToolStripSeparator());
            ActionItem("Проверить сетевые ссылки…", CheckNetworkLinks, icon: Symbol.Link);
            if (composition is { StandalonePart: false })
            {
                if (!FromDisk) ActionItem("Восстановить связи…", FindLinks);
                ActionItem("Сверить спецификации A3D и CDW…", CompareSpecifications);
                ActionItem("Замены по спецификации…",ChooseAlternatives,composition?.Omitted.Length>0);
                if (composition is { Omitted.Length: >0 } variant)
                    ActionItem("Вернуть полный состав",()=>ApplyVariant(variant.Complete));
            }
            if (composition != null)
            {
                menu.Items.Add(new ToolStripSeparator());
                ActionItem("Сохранить версию", () => VersionAction(true));
                ActionItem("Сравнить с последней версией…", () => VersionAction(false));
                ActionItem("Сравнить с файлом версии…", ChooseVersion);
            }
        }
        else if (source == inspect)
        {
            ActionItem("Проверить изделие", () => Review());
            ActionItem("Проверить сетевые ссылки…", CheckNetworkLinks, icon: Symbol.Link);
            if (!FromDisk && composition is { } data)
                foreach (var node in data.UniqueComponents.Append(data.Root).Where(data.AllowsRebuild))
                    ActionItem("Перестроить сборку "+node.Item.ExportMarking+"…",()=>OfferRebuild(data,node));
            ActionItem("Проверить и сообщить об ошибке…",()=>Review(offerReport:true));
            ActionItem("Только с замечаниями", () => onlyIssues.Checked = !onlyIssues.Checked, onlyIssues.Checked);
            ActionItem("Следующая позиция с замечаниями",()=>MoveToIssue(false),enabled:partIssues.Count>0,shortcut:"F8");
            ActionItem("Предыдущая позиция с замечаниями",()=>MoveToIssue(true),enabled:partIssues.Count>0,shortcut:"Shift+F8");
            ActionItem("Отчёт о проверке · PDF", () => Review(new ProductionOptions { Report = true }));
        }
        else if (source == productionMenu)
        {
            ActionItem("Предпросмотр раскроя · " + scope, PreviewLayout);
            ActionItem("Открыть раскрой…", () =>
            {
                if (composition!=null && SheetLayoutPreview.ChooseFile(this,composition.Product,folder.Text,
                    lastLayout?.Edits?.FileName) is string path) OpenLayout(path);
            }, icon: Symbol.Folder);
            if (composition!=null && RecoveryFolder(composition.Product) is string recovery && Directory.Exists(recovery))
                ActionItem("Восстановить раскрой…", () => RestoreLayout(recovery,false));
            if (lastLayout is { } previous)
                ActionItem("Последний раскрой · " + (previous.Subset ? "по выбору" : composition?.StandalonePart == true ? "деталь" : "вся сборка") +
                    " · листов " + previous.Sheets + (previous.Edits?.Changed==true ? " · ручная правка" : ""),
                    () => ShowLayout(previous));
            menu.Items.Add(new ToolStripSeparator());
            ActionItem("Выбрать заготовку…",ChooseStock);
            ActionItem("Подготовка заготовок…",ConfigureBlanks);
            if (table.CurrentRow?.Tag is ComponentNode cut && cut.Item.CanDxf)
                ActionItem("Контуры реза…",()=>ReviewCut(cut.Item),cut.Item.CutChoice!=null);
            ActionItem("Габариты листа…", ConfigureFormats,production.Formats.Length!=0);
            ActionItem("Раскрой листов · DXF · " + scope,
                () => Review(new ProductionOptions { SheetDxf = true, Subset = selected.Count>0 }));
        }
        else if (source == reportsMenu)
        {
            ActionItem("Отчёт ПДО · Excel · всё изделие", () => Review(new ProductionOptions { Workbook = true }));
            ActionItem("Отчёт по заготовкам · Excel · всё изделие", () => Review(new ProductionOptions { BlankReport = true }));
            ActionItem("Подробная ведомость с раскроем · Excel", () => Review(new ProductionOptions { Workbook = true, DetailedWorkbook = true }));
            if (table.CurrentRow?.Tag is ComponentNode current && current.Item.Section == SpecificationSection.Materials)
                ActionItem("Ведомость текущего материала · Excel", () =>
                    Review(new ProductionOptions { Workbook = true, Subset = true }, material: current.Item));
            if (selected.Count>0)
                ActionItem("Ведомость заготовок · Excel · " + scope,
                    () => Review(new ProductionOptions { Workbook = true, Subset = true }));
            ActionItem("Карты гибов · PDF · " + scope, () => Review(new ProductionOptions { Cards = true, A3 = production.A3 }));
            ActionItem("Отчёт о проверке · PDF", () => Review(new ProductionOptions { Report = true }));
            ActionItem("Отчёт о выгрузке", ShowExportReport, enabled:log.Count > 0);
        }
        else if (source == markMenu)
        {
            ActionItem("Выбрать все", () => SetColumn("select", true));
            ActionItem("Все листы", () => SelectParts(true));
            ActionItem("Все трубы", () => SelectParts(false));
            if (filtering)
            {
                int count = FoundItems().Count(r => Eligible(r, "select"));
                ActionItem($"Выбрать найденные ({count})", () => SetColumn("select", true, true), enabled:count>0);
                ActionItem("Снять у найденных", () => SetColumn("select", false, true), enabled:count>0);
            }
            ActionItem("Снять все", () => SetColumn("select", false));
            if (!Summary && !filtering)
            {
                menu.Items.Add(new ToolStripSeparator());
                ActionItem(collapsed.Count == 0 ? "Свернуть" : "Развернуть", ToggleAll);
            }
        }
        else if (source == exportMenu)
        {
            if (!InReports && !ReviewOnly)
            {
                ActionItem("Выгрузить выбранное (" + selected.Count + ")", () => Export(false), enabled:selected.Count>0);
                ActionItem(exportAll.Text, () => Export(true), enabled:exportAll.Enabled);
                menu.Items.Add(new ToolStripSeparator());
            }
            ActionItem("Папка выгрузки…", EditDestination, editFolder);
            menu.Items[menu.Items.Count - 1].ToolTipText = folder.Text;
            UpdateOpenFolder();
            ActionItem("Открыть папку в Проводнике",OpenOutputFolder,enabled:openFolder.Enabled,icon:Symbol.OpenFolder);
            ActionItem("Настройки выгрузки…", ConfigureProduction);
            ActionItem("Отчёт о выгрузке", ShowExportReport, enabled:log.Count>0);
        }
        if (source == exportMenu)
            menu.Show(source, new Point(source.Width,0), ToolStripDropDownDirection.AboveLeft);
        else if (source == markMenu)
            menu.Show(source, new Point(0,0), ToolStripDropDownDirection.AboveRight);
        else menu.Show(source,0,source.Height);
    }
    private void EditDestination()
    {
        editFolder = true;
        resizeTools();
        folder.Focus();
        folder.SelectAll();
    }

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
        SetLiveText(sourceState, blocked ? "Выгрузка заблокирована" : ignoring ? "Изменения игнорируются" :
            FromDisk ? "Сохранённая версия с диска" : "Открытая модель", blocked);
        sourceAction.Text = ignoring ? "Отменить разрешение" : blocked ?
            source!.CanIgnoreAssemblyChanges ? "Выбрать источник…" : "Подробнее…" : "";
        sourceAction.Visible = sourceAction.Text.Length > 0;
        sourceAction.Parent?.PerformLayout();
        hints.SetToolTip(sourceState, ignoring ? IgnoredChangesNotice : blocked ? source!.SourceNotice : "");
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
        using var dialog = new ContentDialog("Несохранённые изменения в моделях", source.SourceChoiceText(),
            "Игнорировать изменения", "Прочитать с диска", dialogWidth: 700);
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

    private string? Target(AssemblyComposition tree, bool write = true)
    {
        var source = tree.Complete;
        if (write && source.SourceNotice.Length != 0 && !source.IgnoringAssemblyChanges)
        {
            Message(source.CanIgnoreAssemblyChanges ? SourceChoiceReminder : source.SourceNotice, true);
            return null;
        }
        if (string.IsNullOrWhiteSpace(folder.Text)) ChooseFolder();
        if (string.IsNullOrWhiteSpace(folder.Text)) return null;
        try { return folder.Text = ExportFiles.ProductFolder(Path.GetFullPath(folder.Text.Trim()),tree.Product); }
        catch (Exception ex) { Message(ex.Message,true); return null; }
    }

    private void CompleteFiles(ExportResult output, int count = 0)
    {
        if (output.StockDetails.Length > 0) log.Insert(0,output.StockDetails);
        if (output.Files.Count + output.Errors.Count > 0) log.Add(output.Details);
        if (composition?.Complete.IgnoringAssemblyChanges == true) log.Insert(0,IgnoredChangesNotice);
        if (composition != null)
            foreach (string text in output.Errors) errors.Add((composition.Product,text));
        int versions = output.Files.Count(f=>f.EndsWith(".kdt.json",StringComparison.OrdinalIgnoreCase));
        int made = count + output.Files.Count - versions;
        Message((output.StockSummary.Length>0 ? output.StockSummary+" · " : "")+
            (made == 0 && versions != 0 ? "Версия сохранена" : $"Создано файлов {made}" +
            (versions == 0 ? "" : " · Версия сохранена")) + $" · Ошибок записи {errors.Count}",errors.Count > 0);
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
            var choices=file.Resolve(data);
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
                    "Заменить")) return;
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
            Message(recovery ? $"Раскрой восстановлен · листов {plan.Sheets} · сохраните проект через Ctrl + S" :
                $"Раскрой проверен · листов {plan.Sheets} · "+Path.GetFileName(path));
            Post(()=>{ if (composition==data) ShowLayout(plan); });
        });
    }

    private void ShowLayout(StockPlan plan)
    {
        var data=composition;
        if (data==null || Busy || closeAfter || IsDisposed) return;
        var previous=reports?.Plan==plan ? reports : null;
        using var window=new SheetLayoutPreview(plan,data.Product,folder.Text,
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
        parameters.Naming=production.Naming;
        parameters.Formats=production.Formats;
        parameters.SheetGap=production.SheetGap;
        parameters.UseCutouts=production.UseCutouts;
        parameters.Kerf=production.Kerf;
        parameters.Volume=Volume;
        if (parameters.BlankReport)
        {
            var sections=ProductionDialog.ChooseSections(this,production.Sections,options.Keys,Volume);
            if (sections==null) return;
            production.Sections=parameters.Sections=sections;
            reportView?.ApplySections(sections);
            options = options.Where(p=>p.Key.IsItem || sections.Includes(p.Key.Section))
                .ToDictionary(p=>p.Key,p=>p.Value & ExportOptions.Allowance);
        }
        else if (material != null)
            options = options.Where(p => p.Key.SameSupply(material)).ToDictionary(p => p.Key, p => p.Value);
        else if (!check && (!parameters.Workbook || parameters.Subset))
        {
            // Include unavailable leaf sheets in a full preview so that
            // the user can see which blanks could not be placed.
            options = options.Where(p => (selected.Count == 0 || selected.Contains(p.Key)) &&
                (p.Key.CanDxf || parameters.Workbook && (p.Key.CanIges || p.Key.CuttingTube!=null || p.Key.Spec.Structural || p.Key.Manual!=null) ||
                 previewLayout && !parameters.Subset && p.Key.IsItem && p.Key.Spec.Sheet))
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
                cards:parameters.Cards,blankReport:parameters.BlankReport || parameters.Pdo,progress:InspectProgress);
            Post(()=>Message(previewLayout ? "Размещение заготовок на листах…" :
                parameters.BlankReport ? "Расчёт массы заготовок…" :
                parameters.Cards && !parameters.Workbook && !parameters.Report && !parameters.SheetDxf ?
                "Создание карт гибов…" : "Расчёт раскроя листов и хлыстов…"));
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
                    if (!closeAfter) ContentDialog.Inform(this,"Предпросмотр раскроя",plan.Details);
                    return;
                }
                Message($"Раскрой · листов {plan.Sheets} · заготовок {plan.SheetLayouts().Sum(s=>s.Board.Parts.Count)}");
                Post(()=>{ if (composition==data) ShowLayout(plan); });
                return;
            }
            AcceptReview(batch, check);
            if (output == null)
            {
                log.Insert(1,batch.Output.StockDetails);
                Message(batch.Output.StockSummary);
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
