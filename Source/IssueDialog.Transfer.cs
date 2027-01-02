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

internal sealed partial class IssueDialog
{
    private readonly SupportText privateNames = new();
    private void RedactReport()
    {
        message.Text = privateNames.Clean(message.Text);
        subject.Text = privateNames.Clean(subject.Text);
    }
    private readonly CommandButton transfer = new("Передать всю сборку…")
        { Icon = Symbol.Cloud, AccessibleName = "Передать всю сборку для анализа" };
    private readonly CommandButton components = new("Только компоненты с ошибками…")
        { Icon = Symbol.Filter, Name = "transferProblems", AccessibleName = "Передать только компоненты с ошибками" };

    private void TransferComponents(AssemblyAnalysis analysis)
    {
        if (pending != null || readingFiles) return;
        if (!analysis.CanSelectComponents)
        {
            Notice("Откройте вкладку «"+AssemblyPage.PageTitle+"», обновите состав и вызовите отчёт об ошибке из этой вкладки.", true);
            return;
        }
        using var dialog = new SupportSelectionDialog(analysis);
        if (dialog.ShowDialog(this) == DialogResult.OK) AppendTransfer(dialog.Details, dialog.Names, analysis);
    }

    private void TransferAssembly(AssemblyAnalysis analysis)
    {
        if (pending != null || readingFiles) return;
        using var dialog = new SupportTransferDialog(analysis);
        if (dialog.ShowDialog(this) == DialogResult.OK) AppendTransfer(dialog.Details, dialog.Names, analysis);
    }

    private void AppendTransfer(string details, SupportText names, AssemblyAnalysis analysis)
    {
        privateNames.Include(names);
        privateNames.Include(analysis);
        RedactReport();
        message.MaxLength = Math.Max(message.MaxLength, message.TextLength + details.Length + 4);
        message.AppendText((message.TextLength == 0 ? "" : "\r\n\r\n") + details);
        message.SelectionStart = message.TextLength;
        message.ScrollToCaret();
        Notice("Архив загружен. Проверьте ссылку и пароль в тексте. Чтобы передать их автору, нажмите «Отправить».");
    }
}

internal sealed class SupportTransferDialog : Form
{
    private readonly CommandButton upload = new("Загрузить на Filebin", style:CommandStyle.Accent) { Icon = Symbol.Cloud };
    private readonly CommandButton choose = new("Добавить модели…") { Icon = Symbol.Folder, Anchor = AnchorStyles.Left };
    private readonly CommandButton refresh = new("Обновить") { Icon=Symbol.Refresh, Margin=new Padding(8,0,0,0) };
    private readonly HashSet<string> manual = new(StringComparer.OrdinalIgnoreCase);
    private readonly CommandButton cancel = new("Отмена");
    private readonly Label count = Caption("", Strong);
    private readonly Label warning = Caption("", Small, Muted);
    private readonly OperationMeter meter = new() { PercentOnly = true };
    private readonly SquareListView list = new()
    {
        View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill,
        BackColor = Input, ForeColor = Ink, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        AccessibleName = "Файлы сборки для передачи", Margin = Padding.Empty, CanCheck=item=>item.Tag is SupportModels.Model
    };
    private readonly Func<SupportModels.Model[], IProgress<int>?, CancellationToken, Task<string>>? testTransport;
    internal SupportText Names { get; } = new();
    private readonly SupportSubset? subset;
    private SupportModels models = new();
    private CancellationTokenSource? pending;
    private bool filling;
    internal string Details { get; private set; } = "";

    internal SupportTransferDialog(AssemblyAnalysis report,
        Func<SupportModels.Model[], IProgress<int>?, CancellationToken, Task<string>>? send = null,
        SupportSubset? subset = null)
    {
        testTransport = send;
        this.subset = subset;
        Configure(this, subset == null ? "Передать всю сборку для анализа" : "Проверить выборочный комплект",
            new Size(850, 620), new Size(710, 555));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        var root = Grid(1, 2);
        Rows(root, 0, 64);
        Controls.Add(root);
        var body = Grid(1, 6);
        body.Padding = new Padding(20, 10, 20, 4);
        Rows(body, 50, 74, 0, 54, 76, 42);
        root.Controls.Add(body, 0, 0);
        body.Controls.Add(Caption(subset == null ?
            "Проверьте выбор файлов с диска. Перед загрузкой вы увидите список копий с заменой имён. Названия БЧ сохраняются." :
            "Тела БЧ находятся внутри своих моделей. Перед загрузкой вы увидите список копий с заменой имён. Названия БЧ сохраняются.", Body), 0, 0);
        var toolbar = Grid(3, 2);
        Rows(toolbar,42,0);
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.Controls.Add(choose, 0, 0);
        toolbar.Controls.Add(refresh, 1, 0);
        toolbar.Controls.Add(count, 0, 1);
        toolbar.SetColumnSpan(count,3);
        body.Controls.Add(toolbar, 0, 1);
        list.Columns.Add("Модель");
        list.Columns.Add("Размер", 96, HorizontalAlignment.Right);
        list.Columns.Add("Расположение", 170);
        list.Columns.Add("При передаче");
        list.SizeChanged += (_, _) =>
        {
            list.Columns[1].Width = list.Dp(92);
            list.Columns[2].Width = list.Dp(162);
            list.Columns[3].Width = list.Dp(198);
            // ListView.ClientSize already excludes the native vertical scrollbar.
            int reserved = list.Columns[1].Width + list.Columns[2].Width + list.Columns[3].Width;
            list.Columns[0].Width = Math.Max(list.Dp(204), list.ClientSize.Width - reserved);
        };
        list.ItemChecked += (_, _) => { if (!filling && pending == null) RefreshSelection(); };
        body.Controls.Add(list, 0, 2);
        body.Controls.Add(warning, 0, 3);
        body.Controls.Add(Caption("Только автор с ключом сможет вернуть названия по таблице в архиве. Геометрия, история M3D и сведения об авторе могут раскрыть проект. Filebin получит зашифрованный ZIP и ваш IP. FormSubmit и автор получат ссылку и пароль. Хранение — закрытая папка Google Диска.", Small, Muted), 0, 4);
        body.Controls.Add(meter, 0, 5);
        root.Controls.Add(AboutDialog.Actions(upload, cancel), 0, 1);
        cancel.Click += (_, _) => Close();
        CancelButton = cancel;
        choose.Click += (_, _) => Choose();
        refresh.Click += async (_,_)=>await LoadModels(report,Selected().Select(f=>f.Source).ToArray());
        upload.Click += async (_, _) => await UploadAsync();
        FormClosing += (_, e) =>
        {
            if (pending == null) return;
            e.Cancel = true;
            meter.CancelPending();
            pending.Cancel();
        };
        Disposed += (_, _) => pending?.Cancel();
        upload.Enabled = choose.Enabled = refresh.Enabled = false;
        if (subset == null) Shown += async (_, _) => await LoadModels(report);
        else
        {
            models = subset.Models;
            choose.Visible = refresh.Visible = list.CheckBoxes = false;
            toolbar.RowStyles[0].Height=0;
            body.RowStyles[1].Height=body.Dp(32);
            cancel.Text = "Назад";
            Shown += (_, _) => Populate();
        }
    }

    private async Task LoadModels(AssemblyAnalysis report,string[]? selected=null)
    {
        if (pending!=null) return;
        upload.Enabled=choose.Enabled=refresh.Enabled=list.Enabled=false;
        using var job = pending = new CancellationTokenSource();
        meter.Start("Получение списка моделей");
        try
        {
            var next=await SupportModels.CollectAsync(report,job.Token);
            foreach (var path in manual.OrderBy(Path.GetExtension,StringComparer.OrdinalIgnoreCase))
                next.Add(path,next.Root==null && path.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase));
            models=next;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { models.Warning = "Не удалось получить состав. Выберите файлы вручную."; }
        finally { pending = null; }
        if (IsDisposed) return;
        if (job.IsCancellationRequested) { Close(); return; }
        meter.Stop();
        Populate(selected);
        choose.Enabled = refresh.Enabled = list.Enabled = true;
    }

    private void Choose()
    {
        using var picker = new OpenFileDialog
        {
            Filter = "Модели КОМПАСа (*.a3d, *.m3d)|*.a3d;*.m3d", Multiselect = true,
            Title = "Выберите сохранённую сборку и связанные модели", RestoreDirectory = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        var selected = Selected().Select(f => f.Source).Concat(picker.FileNames).ToArray();
        manual.UnionWith(picker.FileNames);
        foreach (string name in picker.FileNames.OrderBy(Path.GetExtension, StringComparer.OrdinalIgnoreCase))
            models.Add(name, models.Root == null && name.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase));
        Populate(selected);
    }

    private void Populate(string[]? selected = null)
    {
        filling = true;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var f in models.Files)
            {
                string location = f.Source == models.Root ? "Главная сборка" : f.Outside ? "Вне папки сборки" : "В папке сборки";
                list.Items.Add(new ListViewItem(new[] { f.Entry, SizeLabel(f.Size), location,ReportAttachment.ModelCopy })
                {
                    Tag = f, ToolTipText = f.Source,
                    Checked = selected?.Contains(f.Source, StringComparer.OrdinalIgnoreCase) ?? !f.Outside
                });
            }
            foreach (var (missing,reason) in models.Missing)
                list.Items.Add(new ListViewItem(new[] { missing, "—", reason, "Недоступно" })
                    { ForeColor=SystemInformation.HighContrast ? Ink : Error, ToolTipText=missing+" · "+reason });
        }
        finally { list.EndUpdate(); filling = false; }
        RefreshSelection();
    }

    private SupportModels.Model[] Selected() => subset != null ? models.Files.ToArray() : list.CheckedItems.Cast<ListViewItem>()
        .Select(i => i.Tag).OfType<SupportModels.Model>().ToArray();

    private static string SizeLabel(long bytes) => bytes < 1000 ? $"{bytes} Б" :
        bytes < 1_000_000 ? $"{bytes / 1000d:0.#} КБ" : $"{bytes / 1e6:0.###} МБ";

    internal static ContentDialog ReviewPackage(SupportModels.Model[] files) => new("Проверка комплекта",
        $"В архиве файлов — {files.Length}. Список доступен в подробностях. " + ReportAttachment.Reversible +
        "\r\n\r\nFilebin получит зашифрованный архив и ваш IP. Для передачи ссылки и пароля автору отправьте обращение отдельно.",
        "Загрузить на Filebin", details: string.Join("\r\n", files.Select(f =>
            Path.GetFileName(f.Entry) + " · " + ReportAttachment.PreparedLabel(f.Entry) + " · " + SizeLabel(f.Size))));

    private void RefreshSelection()
    {
        var files = Selected();
        long bytes = files.Sum(f => f.Size);
        bool over = bytes > SupportModels.Limit;
        bool ready = models.Root != null && files.Any(f => f.Source == models.Root);
        SetLiveText(count,$"Найдено {models.Files.Count+models.Missing.Count} · доступно {models.Files.Count} · выбрано {files.Length} · {SizeLabel(bytes)} из 100 МБ");
        count.ForeColor = over ? Error : Ink;
        upload.Enabled = pending == null && ready && !over;
        warning.ForeColor = over || models.Missing.Count > 0 ? Error : Muted;
        warning.Text = over ? $"Превышен предел на {bytes - SupportModels.Limit:N0} байт. Снимите отметки с части файлов." :
            !ready && models.Missing.Count>0 ? "Проверьте доступ к файлам и нажмите «Обновить». Затем отметьте главный файл A3D и связанные модели." :
            !ready ? "Выберите главный файл A3D и связанные с ним модели. При ручном выборе добавьте все нужные файлы." :
            subset != null ? $"Позиций выбрано {subset.Selection.Selected.Count}. Все уровни сборки проверены в КОМПАСе. Загружается только этот список." :
            (models.Missing.Count > 0 || files.Length < models.Files.Count ?
                $"Неполный комплект. Недоступно {models.Missing.Count}, не отмечено {models.Files.Count - files.Length}. " : "") +
            (models.Warning != "" ? models.Warning : "Файлы за пределами папки нужно отметить отдельно.");
    }

    private async Task UploadAsync()
    {
        if (pending != null || !upload.Enabled) return;
        var files = Selected();
        using var job = pending = new CancellationTokenSource();
        upload.Enabled = choose.Enabled = refresh.Enabled = list.Enabled = false;
        meter.Start("Подготовка обезличенных копий");
        var progress = new Progress<int>(value =>
        {
            if (pending == job && !IsDisposed)
                meter.Report(value <= 40 ? "Упаковка и шифрование" : "Загрузка на Filebin", value, 100);
        });
        string? error = null;
        try
        {
            if (subset != null)
            {
                var worker = subset.Selection.Report.Worker!;
                await worker.InvokeAsync(() =>
                {
                    worker.Connect().CheckSupportSources(subset.Selection, job.Token);
                    subset.CheckInputs();
                    return true;
                });
                job.Token.ThrowIfCancellationRequested();
            }
            if (testTransport != null) Details = await testTransport(files, progress, job.Token);
            else
            {
                using var worker = new AssemblyWorker();
                var stages = new Progress<string>(s => { if (!IsDisposed && pending == job) meter.Report(s); });
                using var safe = await worker.InvokeAsync(() => SupportPrivacy.Prepare(files, stages, job.Token));
                job.Token.ThrowIfCancellationRequested();
                using var review = ReviewPackage(safe.Files);
                if (review.ShowDialog(this) != DialogResult.OK)
                {
                    meter.Stop();
                    upload.Enabled = choose.Enabled = refresh.Enabled = list.Enabled = true;
                    warning.ForeColor = Muted;
                    warning.Text = "Загрузка отменена. Выбор файлов сохранён.";
                    return;
                }
                if (subset != null)
                {
                    var source = subset.Selection.Report.Worker!;
                    await source.InvokeAsync(() =>
                    {
                        source.Connect().CheckSupportSources(subset.Selection, job.Token);
                        subset.CheckInputs();
                        return true;
                    });
                }
                job.Token.ThrowIfCancellationRequested();
                Names.Include(safe);
                Details = await SupportTransfer.SendAsync(safe, progress, job.Token);
            }
            if (subset != null)
                Details = $"Выборочный комплект · позиций {subset.Selection.Selected.Count}. Сборки и тела переданы без истории построения.\r\n" + Details;
            if (models.Missing.Count > 0 || files.Length < models.Files.Count)
                Details += $"\r\nНеполный комплект. Недоступно {models.Missing.Count}, пропущено {models.Files.Count - files.Length}.";
        }
        catch (UserInputException ex) { error = ex.Message; }
        catch (Exception ex)
        {
            SessionDiagnostics.Note($"Передача архива · {ex.GetType().Name} 0x{ex.HResult:X8}");
            error = ex is IOException or UnauthorizedAccessException ? "Не удалось прочитать модели или записать временный архив. Проверьте доступ и место на диске." :
                "Загрузка не подтверждена. Проверьте доступ к Filebin и повторите позже.";
        }
        finally { pending = null; }
        if (IsDisposed) return;
        if (job.IsCancellationRequested) { Close(); return; }
        meter.Stop();
        if (error == null) { DialogResult = DialogResult.OK; return; }
        upload.Enabled = choose.Enabled = refresh.Enabled = list.Enabled = true;
        warning.ForeColor = Error;
        warning.Text = error;
    }
}
