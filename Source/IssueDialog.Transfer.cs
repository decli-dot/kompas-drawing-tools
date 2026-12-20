using System;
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
        if (analysis.Worker == null || analysis.Scope is not { Rows.Count: > 0 })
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
    private readonly CommandButton cancel = new("Отмена");
    private readonly Label count = Caption("", Strong);
    private readonly Label warning = Caption("", Small, Muted);
    private readonly OperationMeter meter = new() { PercentOnly = true };
    private readonly SquareListView list = new()
    {
        View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill,
        BackColor = Input, ForeColor = Ink, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        AccessibleName = "Файлы сборки для передачи", Margin = Padding.Empty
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
        Rows(body, 50, 44, 0, 54, 76, 42);
        root.Controls.Add(body, 0, 0);
        body.Controls.Add(Caption(subset == null ?
            "Проверьте выбранные файлы с диска. В копиях заменим имена файлов, обозначения и наименования. Для БЧ сохраним наименование." :
            "Тела БЧ находятся внутри своих моделей. В копиях заменим имена файлов, обозначения и наименования. Для БЧ сохраним наименование.", Body), 0, 0);
        var toolbar = Grid(2, 1);
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.Controls.Add(choose, 0, 0);
        count.TextAlign = ContentAlignment.MiddleRight;
        toolbar.Controls.Add(count, 1, 0);
        body.Controls.Add(toolbar, 0, 1);
        list.Columns.Add("Модель");
        list.Columns.Add("Размер", 96, HorizontalAlignment.Right);
        list.Columns.Add("Расположение", 170);
        list.SizeChanged += (_, _) =>
        {
            list.Columns[1].Width = list.Dp(100);
            list.Columns[2].Width = list.Dp(180);
            list.Columns[0].Width = Math.Max(1, list.ClientSize.Width - list.Dp(280) - SystemInformation.VerticalScrollBarWidth - 3);
        };
        list.ItemCheck += (_, e) =>
        {
            if (list.Items[e.Index].Tag == null) e.NewValue = CheckState.Unchecked;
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
        upload.Click += async (_, _) => await UploadAsync();
        FormClosing += (_, e) =>
        {
            if (pending == null) return;
            e.Cancel = true;
            meter.CancelPending();
            pending.Cancel();
        };
        Disposed += (_, _) => pending?.Cancel();
        upload.Enabled = choose.Enabled = false;
        if (subset == null) Shown += async (_, _) => await LoadModels(report);
        else
        {
            models = subset.Models;
            choose.Visible = list.CheckBoxes = false;
            cancel.Text = "Назад";
            Shown += (_, _) => Populate();
        }
    }

    private async Task LoadModels(AssemblyAnalysis report)
    {
        using var job = pending = new CancellationTokenSource();
        meter.Start("Получение списка моделей");
        try { models = await SupportModels.CollectAsync(report, job.Token); }
        catch (OperationCanceledException) { }
        catch (Exception) { models.Warning = "Не удалось получить состав. Выберите файлы вручную."; }
        finally { pending = null; }
        if (IsDisposed) return;
        if (job.IsCancellationRequested) { Close(); return; }
        meter.Stop();
        choose.Enabled = true;
        Populate();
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
                list.Items.Add(new ListViewItem(new[] { f.Entry, SizeLabel(f.Size), location })
                {
                    Tag = f, ToolTipText = f.Source,
                    Checked = selected?.Contains(f.Source, StringComparer.OrdinalIgnoreCase) ?? !f.Outside
                });
            }
            foreach (string missing in models.Missing)
                list.Items.Add(new ListViewItem(new[] { missing, "—", "Недоступно" }) { ForeColor = Error });
        }
        finally { list.EndUpdate(); filling = false; }
        RefreshSelection();
    }

    private SupportModels.Model[] Selected() => subset != null ? models.Files.ToArray() : list.CheckedItems.Cast<ListViewItem>()
        .Select(i => i.Tag).OfType<SupportModels.Model>().ToArray();

    private static string SizeLabel(long bytes) => bytes < 1000 ? $"{bytes} Б" :
        bytes < 1_000_000 ? $"{bytes / 1000d:0.#} КБ" : $"{bytes / 1e6:0.###} МБ";

    private void RefreshSelection()
    {
        var files = Selected();
        long bytes = files.Sum(f => f.Size);
        bool over = bytes > SupportModels.Limit;
        bool ready = models.Root != null && files.Any(f => f.Source == models.Root);
        count.Text = $"Выбрано {files.Length} из {models.Files.Count}   ·   {SizeLabel(bytes)} из 100 МБ";
        count.ForeColor = over ? Error : Ink;
        upload.Enabled = pending == null && ready && !over;
        warning.ForeColor = over || models.Missing.Count > 0 ? Error : Muted;
        warning.Text = over ? $"Превышен предел на {bytes - SupportModels.Limit:N0} байт. Снимите отметки с части файлов." :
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
        upload.Enabled = choose.Enabled = list.Enabled = false;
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
        upload.Enabled = choose.Enabled = list.Enabled = true;
        warning.ForeColor = Error;
        warning.Text = error;
    }
}
