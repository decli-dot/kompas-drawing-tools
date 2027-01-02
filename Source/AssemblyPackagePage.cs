using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class AssemblyPackagePage : TabPage
{
    private readonly AssemblyWorker worker = new();
    private readonly ComboBox modes = Choice(), patterns = Choice(), output = Choice();
    private readonly TextBox basis = new() { MaxLength = 80 };
    private readonly CommandButton source = new("Открыть сборку…", style: CommandStyle.Quiet) { Icon = Symbol.Folder, IconColor = Blue };
    private readonly CommandButton docs = new("Связи с КД", style: CommandStyle.Quiet) { Icon = Symbol.Link };
    private readonly CommandButton settings = new("Изменить шаблон…")
        { Icon = Symbol.Pen, AccessibleName = "Изменить шаблон обозначений" };
    private readonly CommandButton borrowed = new("", style: CommandStyle.Quiet) { Icon = Symbol.Link, IconColor = Positive };
    private readonly CommandButton excluded = new("", style: CommandStyle.Quiet) { Icon = Symbol.Exclude, IconColor = Warning };
    private readonly CommandButton[] scopes = { new("Все компоненты"), new("Только выбранные"), new("Только БЧ") };
    private readonly CommandButton directory = new("Выбрать папку…") { Icon = Symbol.Folder, IconColor = Blue };
    private readonly CommandButton run = new("Создать копию…", style: CommandStyle.Accent) { Icon = Symbol.Copy };
    private readonly AssemblySourcePicker picker = new();
    private readonly Label caption = Caption("Основа обозначения", Small, Muted);
    private readonly Label label = Caption("Шаблон", Small, Muted);
    private readonly Label scope = Caption("Новые обозначения", Small, Muted);
    private readonly Label folder = Caption("Папка копии", Small, Muted);
    private readonly Label status = Caption("", Small, Muted);
    private readonly Label hint = Caption("", Body, Muted);
    private readonly InputField modeField, templateField, baseField, outputField;
    private readonly ContextMenuStrip menu = new WorkshopMenu();
    private readonly ToolTip tips = new();
    private readonly DesignationTree tree = new();
    private readonly Label emptyDocuments = Caption("", Body, Muted);
    private readonly ListBox files = new() { BorderStyle = BorderStyle.None, IntegralHeight = false,
        BackColor = Surface, ForeColor = Ink, HorizontalScrollbar = true, AccessibleName = "Файлы комплекта" };
    private readonly List<PackageDocument> documents = new();
    private readonly Action<List<DesignationTemplate>> save;
    private List<DesignationTemplate> templates;
    private CancellationTokenSource? operation;
    private string parent = "", sourceFolder = "";
    private bool loading,linksEdited;
    private DesignationPlan? copy, replace;
    private PackageMode Mode { get; set; } = PackageMode.Copy;
    private bool EmptyDocuments => !ModelMode && !PackageDocument.HasInput(Mode,Plan,documents);
    private int PendingLinks => Mode==PackageMode.Replace ? 0 : documents.Count(d=>d.Pending && PackageDocument.Included(Mode,d.Path));
    private bool CopyMode => Mode == PackageMode.Copy;
    private bool ModelMode => CopyMode || Mode == PackageMode.Replace;
    private DesignationPlan? Plan => Mode == PackageMode.Replace ? replace : copy;
    internal bool Busy => operation != null;
    internal void ShowStatus() => ContentDialog.Inform(this, "Сборка и КД",
        status.Text.Length>0 ? status.Text : "Сообщений о текущей операции нет.");
    internal AssemblyAnalysis Analyze() => new(Plan?.Data, worker);
    internal void Cancel()
    {
        if (operation==null) return;
        operation.Cancel();
        if (IsDisposed || Disposing) return;
        run.Enabled=false;
        run.Text="Остановка…";
    }
    private string Leaf => Mode switch
    {
        PackageMode.Copy => copy?.Root.Stem ?? "",
        PackageMode.Pdf => "Комплект КД",
        PackageMode.Previous => "КОМПАС-3D v" + (22 - output.SelectedIndex),
        _ => ""
    };
    private string Destination => parent.Length == 0 ? "" : Path.Combine(parent, ExportFiles.SafeName(Leaf));

    internal AssemblyPackagePage(List<DesignationTemplate>? saved, Action<List<DesignationTemplate>> saveSettings)
    {
        Text = "Сборка и КД";
        BackColor = Surface;
        Font = Body;
        save = saveSettings;
        templates = saved is { Count: > 0 } ? saved : new List<DesignationTemplate> { new() };
        modes.Items.AddRange(new[]
        {
            new IconChoice(Symbol.Copy, "Копия сборки"),
            new IconChoice(Symbol.Pen, "Обозначения и наименования", "Переименование"),
            new IconChoice(Symbol.Clock, "Ранние версии"),
            new IconChoice(Symbol.Download, "КД в PDF")
        });
        modes.SelectedIndex = 0;
        modeField = new InputField(modes, "Операция");
        templateField = new InputField(patterns, "Шаблон обозначений");
        baseField = new InputField(basis, "Основа обозначения", "УЧ.240");
        outputField = new InputField(output, "Вариант выгрузки");
        patterns.Items.AddRange(templates.ToArray());
        patterns.SelectedIndex = 0;
        Controls.AddRange(new Control[] { modeField, source, docs, caption, baseField, label, templateField, settings,
            scope, borrowed, excluded, folder, directory, run, picker, tree, status, hint, files, emptyDocuments, outputField });
        Controls.AddRange(scopes);
        status.Cursor=Cursors.Hand;
        status.AccessibleDescription="Открыть сообщение полностью. Ctrl+Shift+D";
        status.Click+=(_,_)=>ShowStatus();
        foreach (Control c in Controls) c.Dock = DockStyle.None;
        docs.CompactGlyph = settings.CompactGlyph = "";
        tips.SetToolTip(docs, "Связи с КД");
        tips.SetToolTip(directory, "Выбрать родительскую папку");
        tips.SetToolTip(settings, "Изменить шаблон обозначений, переименовать или сохранить копию");
        emptyDocuments.TextAlign = ContentAlignment.MiddleCenter;
        emptyDocuments.BackColor = Surface;
        tips.SetToolTip(scopes[1], "Щёлкните по наименованиям нужных компонентов в дереве");
        tips.SetToolTip(scopes[2], "Только тела, созданные в сборке через «Металлоконструкции». БЧ переносятся вместе со сборкой.");
        tips.SetToolTip(excluded, "Показать исключённые позиции и вернуть в состав");
        for (int n = 0; n < scopes.Length; n++)
        {
            int index = n;
            scopes[n].Click += (_, _) =>
            {
                if (copy == null) return;
                tree.EndEdit();
                if (copy.Scope != (DesignationScope)index)
                    foreach (var i in copy.Items) i.RequiredParent = false;
                copy.Scope = (DesignationScope)index;
                UpdatePlan();
            };
        }
        // Arrow keys preview a choice. Do not rebuild the workspace until
        // the user confirms it, or lose the current settings on Escape.
        void SelectMode()
        {
            if (modes.SelectedIndex < 0 || modes.SelectedIndex == (int)Mode) return;
            Mode = (PackageMode)modes.SelectedIndex;
            ShowMode();
        }
        modes.SelectedIndexChanged += (_, _) => { if (!modes.DroppedDown) SelectMode(); };
        modes.SelectionChangeCommitted += (_, _) => SelectMode();
        modes.DropDownClosed += (_, _) => modes.SelectedIndex = (int)Mode;
        output.SelectedIndexChanged += (_, _) => { if (!loading) UpdateFooter(); };
        patterns.SelectedIndexChanged += (_, _) => { if (!loading) UpdatePlan(); };
        basis.TextChanged += (_, _) => { if (!loading) UpdatePlan(); };
        settings.Click += (_, _) => ConfigureTemplate();
        tree.Changed += UpdateFooter;
        source.Click += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add("Прочитать активную сборку", null, (_, _) => LoadModel(null));
            menu.Items.Add("Открыть сборку…", null, (_, _) => Browse()).Tag = Symbol.Folder;
            if (!ModelMode) menu.Items.Add("Папка с документами…", null, (_, _) => ReadFolder());
            menu.Show(source, 0, source.Height);
        };
        picker.Browse.Click += (_, _) => { if (ModelMode) Browse(); else ReadFolder(); };
        picker.Active.Click += (_, _) => LoadModel(null);
        docs.Click += (_, _) => EditDocuments();
        borrowed.Click += (_, _) => ShowLoans();
        excluded.Click += (_, _) =>
        {
            if (copy == null) return;
            menu.Items.Clear();
            foreach (var item in copy.Exclusions)
                menu.Items.Add(item.Source.Description + "    Вернуть в состав", null,
                    (_, _) => { copy.ToggleExclusion(item); UpdatePlan(); });
            menu.Show(excluded, 0, excluded.Height);
        };
        directory.Click += (_, _) => PickDirectory();
        run.Click += (_, _) => { if (Busy) Cancel(); else Execute(); };
        Layout += (_, _) => LayoutPage();
        DpiChangedAfterParent += (_, _) => LayoutPage();
        Disposed += (_, _) => { Cancel(); worker.Dispose(); menu.Dispose(); tips.Dispose(); };
        ShowMode();
    }

    private void LayoutPage()
    {
        int d(int n) => this.Dp(n);
        int margin = d(12), w = ClientSize.Width - 2 * margin, h = ClientSize.Height;
        if (w < d(260) || h < d(200)) return;
        bool hasExclusions = CopyMode && copy?.Exclusions.Any() == true;
        bool narrow = w < d(hasExclusions ? 930 : 765), small = w < d(540);
        int x = margin, right = x+w, y = d(10), row = d(34), pad = d(8);
        void Place(Control c, int left, int top, int width, int height = 0) =>
            c.SetBounds(left, top, Math.Max(1,width), Math.Max(1, height == 0 ? row : height));
        int link = d(small ? 38 : 140);
        int op = Math.Min(d(292), Math.Max(d(164), w - link - pad * 2 - d(156)));
        Place(modeField, x, y, op);
        Place(source, x+op+pad, y, w-op-link-pad*2);
        Place(docs, right-link, y, link);
        y += row + d(14);
        if (CopyMode)
        {
            int nameWidth = d(small ? 0 : 145), start = x + nameWidth, b = d(small ? 106 : 137);
            Place(caption, x, y, nameWidth);
            Place(baseField, start, y, b);
            int config = d(narrow ? 41 : 200);
            int t = start+b+pad*2;
            Place(label, t, y, d(62));
            t += d(small ? 0 : 62);
            Place(templateField, t, y, right-t-config-pad);
            Place(settings, right-config, y, config);
            y += row + pad;
            Place(scope, x, y, nameWidth);
            int actions = Math.Min(d(445), right-start-(narrow ? 0 : d(hasExclusions ? 340 : 182)));
            int a = actions*34/100, b2 = actions*39/100;
            Place(scopes[0], start, y, a);
            Place(scopes[1], start+a, y, b2);
            Place(scopes[2], start+a+b2, y, actions-a-b2);
            if (narrow) y += row + d(2);
            int choices = narrow ? w : d(hasExclusions ? 340 : 181);
            int omitted = hasExclusions ? (narrow ? choices / 2 : d(159)) : 0;
            Place(borrowed, right-choices, y, choices-omitted);
            Place(excluded, right-omitted, y, omitted);
            y += row + d(10);
        }
        else
        {
            if (ModelMode)
            {
                int lines = TextRenderer.MeasureText(hint.Text, hint.Font, new Size(w, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                int heightHint = Math.Max(row, lines + d(4));
                Place(hint, x, y, w, heightHint);
                y += heightHint - row;
            }
            else
            {
                Place(hint, x, y, d(115));
                Place(outputField, x+d(115), y, Math.Min(w-d(115),d(358)));
            }
            y += row + pad;
        }
        int bottom = h-row-d(12);
        int foot = d(small || Mode == PackageMode.Replace ? 0 : 104);
        int primary = d(small ? 170 : 185);
        Place(run, right-primary, bottom, primary);
        Place(folder, x, bottom, foot);
        Place(directory, x+foot, bottom, w-foot-primary-pad);
        if (Mode == PackageMode.Replace || Busy) Place(status, x, bottom, w-primary-pad);
        else Place(status, x, bottom-d(29), w, d(27));
        int height = bottom-y-d(12) - (Mode!=PackageMode.Replace && status.Text.Length != 0 && !Busy ? d(28) : 0);
        Place(tree, x, y, w, height);
        Place(files, x, y, w, height);
        Place(emptyDocuments, x, y, w, height);
        Place(picker, x, y, w, height);
    }

    private void ShowMode() => RefreshMode(keepRows:false);

    private void RefreshMode(bool keepRows)
    {
        SuspendLayout();
        loading = true;
        bool model = Plan != null, data = ModelMode ? model : model || sourceFolder.Length != 0;
        source.Text = !data ? "Источник ▾" : model ? Path.GetFileName(Plan!.Data.Product.FileName) : sourceFolder;
        source.AccessibleName = data ? source.Text : "Выбрать источник";
        tips.SetToolTip(source, data ? source.Text : "Прочитать активную сборку или открыть файл");
        tree.Visible = ModelMode && model;
        files.Visible = !ModelMode && data && !EmptyDocuments;
        emptyDocuments.Visible = data && EmptyDocuments;
        emptyDocuments.Text = Mode==PackageMode.Previous ?
            "Нет моделей, чертежей или спецификаций.\nВыберите другую папку с документами." :
            model ? "Для PDF нет чертежей или спецификаций.\nДобавьте их через «Связи с КД»." :
            "В папке нет чертежей или спецификаций.\nВыберите другую папку с документами.";
        picker.Visible = !data;
        picker.OfferFolder(!ModelMode);
        docs.Enabled = data && model;
        caption.Visible = baseField.Visible = label.Visible = templateField.Visible = settings.Visible =
            scope.Visible = borrowed.Visible = CopyMode;
        foreach (var b in scopes) { b.Visible = CopyMode; b.Enabled = model; }
        outputField.Visible = !ModelMode;
        hint.Visible = !CopyMode;
        hint.Text = Mode == PackageMode.Replace ?
            "Правки действуют на все вхождения.\nИзменить ячейку — F2 или двойной щелчок." :
            Mode == PackageMode.Pdf ? "Выгрузить" : "Версия";
        output.Items.Clear();
        if (!ModelMode)
        {
            output.Items.AddRange(Mode == PackageMode.Pdf ? new[] { "Отдельные PDF", "Один PDF-альбом", "Отдельные PDF и альбом" } :
                new[] { "КОМПАС-3D v22", "КОМПАС-3D v21", "КОМПАС-3D v20", "КОМПАС-3D v19" });
            output.SelectedIndex = 0;
        }
        if (!keepRows) tree.ShowPlan(ModelMode ? Plan : null,tree.CurrentNode);
        files.Items.Clear();
        if (Mode == PackageMode.Previous && model)
            foreach (var i in copy!.Items.Where(i => !i.Library && !i.Local)) files.Items.Add(i.Source.FileName);
        if (!ModelMode) foreach (var item in documents.Where(d=>PackageDocument.Included(Mode,d.Path)))
            files.Items.Add(item.Pending ? item.ReviewReason+" · "+item.Path : item.Path);
        folder.Text = CopyMode ? "Папка копии" : "Сохранить в";
        run.Icon = CopyMode ? Symbol.Copy : ModelMode ? Symbol.Pen : Symbol.Download;
        run.Text = Mode switch { PackageMode.Copy => "Создать копию…", PackageMode.Replace => "Заменить…",
            PackageMode.Pdf => "Выгрузить PDF…", _ => "Сохранить…"};
        loading = false;
        if (keepRows) UpdateFooter(); else UpdatePlan();
        ResumeLayout(true);
    }

    private void UpdatePlan()
    {
        if (copy != null && CopyMode && patterns.SelectedItem is DesignationTemplate selected)
        {
            copy.Prefix = basis.Text.Trim();
            copy.Template = selected;
            copy.Calculate();
            tree.RefreshValues();
        }
        UpdateFooter();
    }

    private void UpdateFooter()
    {
        if (Busy) return;
        foreach (var b in scopes)
        {
            b.CurrentTab = Array.IndexOf(scopes, b) == (int)(copy?.Scope ?? DesignationScope.All);
            b.Invalidate();
        }
        bool select = copy?.Scope == DesignationScope.Selected;
        int count = copy?.Items.Count(i => i.Selected && i.Target) ?? 0;
        borrowed.Text = "Заимствовано · " + (copy?.Loans.Count() ?? 0);
        borrowed.Enabled = copy != null && copy.Loans.Any();
        int skipped = copy?.Exclusions.Count() ?? 0;
        excluded.Text = "Исключено · " + skipped;
        excluded.Visible = CopyMode && skipped > 0;
        directory.Visible = folder.Visible = Mode != PackageMode.Replace;
        directory.Text = Destination.Length > 0 ? Destination : "Выбрать папку…";
        tips.SetToolTip(directory, Destination.Length == 0 ? "Выбрать родительскую папку" : Destination);
        int pending=PendingLinks;
        var error = pending!=0 ? $"Проверьте «Связи с КД» · документов без подтверждения {pending}" :
            ModelMode ? Plan?.Error ?? "" : "";
        run.Enabled=(Plan!=null || !ModelMode && sourceFolder.Length>0) && !EmptyDocuments && pending==0;
        tips.SetToolTip(run,pending!=0 ? error : EmptyDocuments ? emptyDocuments.Text : run.Text);
        status.ForeColor = error.Length != 0 ? Warning : Muted;
        status.Text = error.Length != 0 ? error : CopyMode && select ?
            "Выбрано · " + count + "     Щёлкните по наименованию для выбора" :
            Mode == PackageMode.Replace && Plan != null ? "Изменено · " + Plan.Items.Count(i => i.Changed) : "";
        status.Visible = status.Text.Length != 0;
        tips.SetToolTip(status, status.Text);
        LayoutPage();
    }

    private void ConfigureTemplate()
    {
        tree.EndEdit();
        using var dialog = new DesignationDialog(templates, patterns.SelectedIndex, basis.Text, copy, save);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        loading = true;
        templates = dialog.Result;
        patterns.Items.Clear();
        patterns.Items.AddRange(templates.ToArray());
        patterns.SelectedIndex = dialog.Index;
        if (!dialog.Deleted)
        {
            basis.Text = dialog.Prefix;
            if (dialog.Preview != null && copy != null)
                foreach (var item in copy.Items)
                {
                    var edited = dialog.Preview[item.Owner];
                    item.Owner = edited.Owner;
                    item.Digit = edited.Digit;
                }
        }
        loading = false;
        UpdatePlan();
    }

    private void ShowLoans()
    {
        if (copy == null) return;
        menu.Items.Clear();
        foreach (var item in copy.Loans)
            menu.Items.Add(item.Name + "  ·  " + item.Original + "    Вернуть в копию", null,
                (_, _) => { copy.ToggleLoan(item); UpdatePlan(); });
        menu.Show(borrowed, 0, borrowed.Height);
    }

    private void PickDirectory()
    {
        try
        {
            string? path = FolderPicker.Show(this, parent, Leaf);
            if (path != null) parent = path;
            UpdateFooter();
        }
        catch (Exception ex) { ContentDialog.Fail(this, "Папка результата", ex); }
    }

    private void Browse()
    {
        using var dialog = new OpenFileDialog { Filter = "Сборка КОМПАС-3D (*.a3d)|*.a3d", CheckFileExists = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) LoadModel(dialog.FileName);
    }

    private bool CanReload() => copy == null || !linksEdited && !copy.Items.Concat(replace!.Items).Any(i =>
        i.Loan || i.Omit || i.Selected || i.Manual != null || i.Renamed != null) ||
        ContentDialog.Ask(this, "Прочитать новый состав", "После чтения нового состава правки строк, связи с КД, заимствования и исключения будут сброшены.", "Продолжить");

    private async void LoadModel(string? file)
    {
        if (!CanReload()) return;
        await Run("Чтение сборки…", async token =>
        {
            bool readOnly = Mode != PackageMode.Replace;
            var data = await worker.InvokeAsync(() => file == null ? worker.Connect(refresh:true).ReadPackage(token) :
                worker.WithEditor(cad=>cad.OpenAssembly(file, token, readOnly, forPackage:true)));
            string path = Path.GetDirectoryName(data.Product.FileName) ?? "";
            token.ThrowIfCancellationRequested();
            SetLiveText(status,"Поиск документов…");
            var template=(DesignationTemplate)patterns.SelectedItem;
            var next=await Task.Run(()=>ReadAssembly(data,path,template,token),token);
            token.ThrowIfCancellationRequested();
            InstallAssembly(path,next.Copy,next.Replace,next.Documents);
        },reading:true);
    }

    // No page state changes until the complete scan has succeeded.
    internal static (DesignationPlan Copy,DesignationPlan Replace,List<PackageDocument> Documents) ReadAssembly(
        AssemblyComposition data,string path,DesignationTemplate template,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var draft=new DesignationPlan(data,template);
        var found=PackageDocument.Find(path,draft,token);
        token.ThrowIfCancellationRequested();
        return (draft,new DesignationPlan(data,template,true),found);
    }

    internal void SetAssembly(AssemblyComposition data, string path)
    {
        var template=(DesignationTemplate)patterns.SelectedItem;
        InstallAssembly(path,new DesignationPlan(data,template),new DesignationPlan(data,template,true),Array.Empty<PackageDocument>());
    }

    private void InstallAssembly(string path,DesignationPlan draft,DesignationPlan changes,IEnumerable<PackageDocument> found)
    {
        documents.Clear();
        documents.AddRange(found);
        linksEdited=false;
        sourceFolder = "";
        parent = path;
        copy = draft;
        replace = changes;
        basis.Text = copy.Prefix;
        if (!Busy) ShowMode();
    }

    private async void ReadFolder()
    {
        if (!CanReload()) return;
        try
        {
            var folderPath = FolderPicker.Show(this, parent, "Комплект КД");
            if (folderPath == null) return;
            await Run("Поиск документов…", async token =>
            {
                var result = await Task.Run(() => PackageDocument.Find(folderPath, null, token),token);
                token.ThrowIfCancellationRequested();
                var archived=result.Where(d=>d.Pending).ToArray();
                if (archived.Length>0)
                {
                    using var review=new ContentDialog("Документы в архиве",
                        $"Найдено архивных документов · {archived.Length}. Включить их в список для обработки?",
                        "Включить","Пропустить",details:string.Join("\n",archived.Select(d=>d.Path)));
                    var choice=review.ShowDialog(this);
                    if (choice==DialogResult.No) result.RemoveAll(d=>d.Pending);
                    else if (choice==DialogResult.OK) result=result.Select(d=>new PackageDocument(d.Path,null)).ToList();
                    else return;
                }
                token.ThrowIfCancellationRequested();
                copy = replace = null;
                linksEdited=false;
                parent = sourceFolder = folderPath;
                documents.Clear();
                documents.AddRange(result);
            },reading:true);
        }
        catch (Exception ex) { ContentDialog.Fail(this, "Папка КД", ex); }
    }

    private void EditDocuments()
    {
        if (copy == null) return;
        using var dialog = new PackageDocumentsDialog(copy, documents);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        linksEdited|=!documents.Select(d=>(d.Path,d.Owner)).SequenceEqual(dialog.Documents.Select(d=>(d.Path,d.Owner)));
        documents.Clear();
        documents.AddRange(dialog.Documents);
        if (!ModelMode)
        {
            int option = output.SelectedIndex;
            ShowMode();
            output.SelectedIndex = option;
        }
        else UpdateFooter();
    }

    private async Task Run(string message, Func<CancellationToken, Task> action,bool reading=false,
        Func<bool>? keepRows=null)
    {
        if (Busy) return;
        using var cancel = operation = new CancellationTokenSource();
        var focus = keepRows==null ? null : FindForm()?.ActiveControl;
        int option = output.SelectedIndex;
        foreach (Control control in Controls) if (control != run && control != status) control.Enabled = false;
        run.Enabled = status.Visible = true;
        run.Text = "Остановить";
        tips.SetToolTip(run,run.Text);
        run.Icon = Symbol.Stop;
        status.ForeColor = Blue;
        SetLiveText(status,message);
        directory.Visible = folder.Visible = false;
        LayoutPage();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var pulse = new System.Windows.Forms.Timer { Interval = 250 };
        pulse.Tick += (_, _) =>
        {
            if (IsDisposed || !Busy ||
                worker.ClosingText(System.Diagnostics.Stopwatch.GetTimestamp()) is not string closing) return;
            string text = cancel.IsCancellationRequested ? "Остановка · " + closing : closing;
            if (status.Text != text) SetLiveText(status, text);
        };
        pulse.Start();
        SessionDiagnostics.Note("Сборка и КД · " + message);
        bool completed=false, cancelled=false;
        try { await action(cancel.Token); completed=true; SessionDiagnostics.Finish(message, timer.Elapsed); }
        catch (OperationCanceledException ex)
        {
            cancelled=cancel.IsCancellationRequested;
            SessionDiagnostics.Finish(message, timer.Elapsed, ex);
        }
        catch (Exception ex) { SessionDiagnostics.Finish(message, timer.Elapsed, ex); ContentDialog.Fail(this, "Сборка и КД", ex); }
        finally
        {
            pulse.Stop();
            operation = null;
            if (!IsDisposed)
            {
                foreach (Control control in Controls) control.Enabled = true;
                bool preserve=(completed || cancelled) && keepRows?.Invoke()==true;
                RefreshMode(preserve);
                if (preserve && focus?.CanFocus==true && Contains(focus) && FindForm()?.ContainsFocus==true)
                    focus.Focus();
                if (option >= 0 && option < output.Items.Count) output.SelectedIndex = option;
                if (reading && !completed && (copy!=null || sourceFolder.Length>0))
                {
                    status.Visible=true;
                    status.ForeColor=Warning;
                    SetLiveText(status,copy!=null ? "Оставлены прежние состав и связи с КД." : "Оставлен прежний список файлов.",true);
                    tips.SetToolTip(status,status.Text+" Повторите чтение через выбор источника.");
                    LayoutPage();
                }
                if (worker.TakeShutdownWarning() is string warning)
                {
                    status.Visible = true;
                    status.ForeColor = Warning;
                    SetLiveText(status, status.Text.Length > 0 ? warning + " " + status.Text : warning, true);
                    tips.SetToolTip(status, status.Text);
                    LayoutPage();
                }
            }
        }
    }

    private async void Execute()
    {
        if (Busy || EmptyDocuments || PendingLinks!=0) return;
        tree.EndEdit();
        try
        {
            if (Plan?.Data.Reference == 0)
            {
                ContentDialog.Inform(this, "Тестовая сборка", "В примере можно проверить таблицу, заимствования, исключения и шаблоны. Для работы с файлами выберите сборку КОМПАСа в верхней строке.");
                return;
            }
            if (CopyMode && copy!.Needed.Count != 0)
            {
                if (!ContentDialog.Ask(this, "Копировать родительские узлы", "Чтобы сохранить связи оригинала, включите родительские узлы в копию.",
                    "Включить в копию",new DialogSubject("Родительские узлы",$"К копированию · {copy.Needed.Count}",Symbol.Assembly),
                    string.Join("\n",copy.Needed.Select(i=>i.Name)))) return;
                copy.IncludeParents();
                UpdatePlan();
            }
            if (Mode != PackageMode.Replace && parent.Length == 0) PickDirectory();
            if (Mode != PackageMode.Replace && parent.Length == 0) return;
            var mode=Mode;
            var plan=Plan;
            // Preparing a detached draft leaves the original rows unchanged.
            // A new source or an actual write still requires a full refresh.
            bool started=false;
            bool SameDraft() => !started && mode==Mode && ModelMode && plan!=null && plan==Plan;
            string destination=Destination,title=modes.Text,action=run.Text.TrimEnd('…');
            int option=output.SelectedIndex;
            await Run("Подготовка и проверка комплекта…", async token =>
            {
                var (job,review)=await Task.Run(()=>
                {
                    var draft=AssemblyPackage.Prepare(mode,plan,documents,destination,22-option,(PdfMode)option,token);
                    return (draft,draft.Review(token));
                },token);
                token.ThrowIfCancellationRequested();
                if (!ContentDialog.Ask(this,title,review,action)) return;
                token.ThrowIfCancellationRequested();
                started=true;
                SetLiveText(status,mode==PackageMode.Replace ? "Замена · остановка между сборками" : "Обработка файлов…");
                string summary = await worker.InvokeAsync(() => job.Plan == null
                    ? worker.WithEditor(cad=>cad.ProcessPackage(job, token))
                    : worker.Connect().ProcessPackage(job, token));
                ContentDialog.Inform(this, "Сборка и КД", summary);
                if (job.Mode == PackageMode.Replace)
                {
                    documents.Clear();
                    copy = replace = null;
                }
            },keepRows:SameDraft);
        }
        catch (Exception ex) { ContentDialog.Fail(this, "Проверка комплекта", ex); }
    }
}
