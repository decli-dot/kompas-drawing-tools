using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class NetworkLinksDialog : Form
{
    private readonly CommandButton files = new("Файлы…") { Icon = Symbol.Folder };
    private readonly CommandButton folder = new("Папка…") { Icon = Symbol.Folder };
    private readonly CommandButton current = new("Из состава") { Icon = Symbol.Assembly };
    private readonly CommandButton copy = new("Копировать строку") { Icon = Symbol.Copy };
    private readonly CommandButton read = new("Прочитать с диска") { Visible = false };
    private readonly CommandButton close = new("Закрыть");
    private readonly string? activeModel;
    internal string? RequestedModel { get; private set; }
    private readonly Label summary = Caption("", Strong), hint = Caption("", Small, Muted);
    private readonly TextBox query = new() { AccessibleName = "Поиск по документу, типу и пути" };
    private readonly OperationMeter meter = new();
    private readonly WorkshopGrid grid = new()
    {
        AccessibleName = "Сетевые ссылки", Dock = DockStyle.Fill, BackgroundColor = Surface, GridColor = Border,
        BorderStyle = BorderStyle.None, RowHeadersVisible = false, ReadOnly = true, VirtualMode = true,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = Ink,
            SelectionBackColor = SelectedRow, SelectionForeColor = SelectedInk }
    };
    private CancellationTokenSource? pending;
    private NetworkLinks? last;
    private NetworkLinks.Finding[] visible = Array.Empty<NetworkLinks.Finding>();
    private NetworkLinks.Finding? Selected => grid.CurrentCell is { RowIndex: int n } && n >= 0 && n < visible.Length ? visible[n] : null;
    private const string Intro = "Проверка ищет сохранённые пути на локальном диске. Она не меняет файлы и не подключается к серверам.";

    internal NetworkLinksDialog(AssemblyComposition? data)
    {
        activeModel = data?.Complete.Product.FileName;
        Configure(this, "Сетевые ссылки", new Size(900, 592), new Size(540, 452));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        var root = Grid(1, 2);
        Rows(root, 0, 64);
        Controls.Add(root);
        var body = Grid(1, 5);
        body.Padding = new Padding(16, 10, 16, 0);
        Rows(body, 44, 44, 44, 0, 62);
        root.Controls.Add(body, 0, 0);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        bar.Controls.AddRange(new Control[] { files, folder, current });
        current.Visible = data != null;
        body.Controls.Add(bar, 0, 0);
        body.Controls.Add(new InputField(query, "Поиск", "Документ, тип или часть пути")
            { Margin = new Padding(0, 0, 0, 4) }, 0, 1);
        var status = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        status.Controls.AddRange(new Control[] { meter, summary });
        body.Controls.Add(status, 0, 2);
        body.Controls.Add(grid, 0, 3);
        body.Controls.Add(hint, 0, 4);
        root.Controls.Add(AboutDialog.Actions(read, copy, close), 0, 1);

        void Column(string key, string caption, float weight)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = key, HeaderText = caption,
                FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        }
        Column("document", "Документ", 32);
        Column("category", "Тип", 23);
        Column("target", "Сетевой путь или причина пропуска", 45);
        Shown += (_, _) =>
        {
            grid.ColumnHeadersHeight = grid.Dp(48);
            grid.RowTemplate.Height = grid.Dp(32);
        };
        grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= visible.Length) return;
            var row = visible[e.RowIndex];
            e.Value = e.ColumnIndex switch { 0 => Path.GetFileName(row.Document), 1 => row.Category, _ => row.Target };
        };
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= visible.Length || e.ColumnIndex is not (0 or 2) ||
                e.ColumnIndex == 2 && visible[e.RowIndex].Type == NetworkLinks.Kind.Skipped ||
                e.Value is not string path || path.Length == 0) return;
            int width = grid.Columns[e.ColumnIndex].Width - grid.Dp(10) - e.CellStyle.Padding.Horizontal;
            e.Value = FitPath(path, e.CellStyle.Font ?? grid.Font, width);
            e.FormattingApplied = true;
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < visible.Length)
                e.ToolTipText = e.ColumnIndex == 0 ? visible[e.RowIndex].Document : visible[e.RowIndex].Target;
        };
        grid.SelectionChanged += (_, _) => Describe();
        query.TextChanged += (_, _) => Filter();
        files.Click += async (_, _) =>
        {
            using var pick = new OpenFileDialog { Title = "Проверить сетевые ссылки в файлах",
                Filter = "Документы КОМПАС-3D|*.a3d;*.m3d;*.cdw;*.spw", Multiselect = true, RestoreDirectory = true };
            if (pick.ShowDialog(this) == DialogResult.OK) await CheckAsync(pick.FileNames, false);
        };
        folder.Click += async (_, _) =>
        {
            try
            {
                var dir = FolderPicker.Show(this, "", "Сетевые ссылки");
                if (dir != null) await CheckAsync(new[] { dir }, true);
            }
            catch (Exception ex) { SetLiveText(summary, ex.Message, true); }
        };
        current.Click += async (_, _) =>
        {
            if (data != null) await CheckAsync(data.Complete.Rows.Select(x => x.FileName)
                .Where(x => !string.IsNullOrEmpty(x) && !x.Contains("|")).ToArray(), false);
        };
        copy.Click += (_, _) =>
        {
            if (Selected is { } row && SupportMail.Copy(this, row.Document + "\r\n" + row.Category + " · " + row.Target))
                SetLiveText(summary, "Скопировано");
        };
        read.Click += (_, _) =>
        {
            if (pending != null || Selected is not { } row || !CanRead(row)) return;
            try
            {
                // The selected *local document*, never the path in the link.
                RequestedModel = NetworkLinks.LocalPath(row.Document);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is UserInputException or IOException or UnauthorizedAccessException)
            {
                SetLiveText(summary, "Локальная сборка недоступна. Проверьте файлы ещё раз.", true);
            }
        };
        close.Click += (_, _) => Close();
        FormClosing += (_, e) =>
        {
            if (pending == null) return;
            e.Cancel = true;
            meter.CancelPending();
            pending.Cancel();
        };
        Filter();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.C) && grid.ContainsFocus && copy.Enabled)
        {
            copy.PerformClick();
            return true;
        }
        if (keyData == Keys.Escape)
        {
            if (query.Enabled && query.TextLength != 0) query.Clear();
            else Close();
            return true;
        }
        if (keyData == (Keys.Control | Keys.F) && query.Enabled) { query.Focus(); query.SelectAll(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal async Task CheckAsync(string[] paths, bool directory)
    {
        if (pending != null) return;
        using var request = pending = new CancellationTokenSource();
        SetLiveText(hint, Intro);
        close.Text = "Остановить";
        read.Visible = false;
        files.Enabled = folder.Enabled = current.Enabled = grid.Enabled = query.Enabled = copy.Enabled = false;
        summary.Visible = false;
        meter.Start("Поиск документов…");
        var clock = Stopwatch.StartNew();
        IProgress<(int Done, int Total)> progress = new Progress<(int Done, int Total)>(step =>
        {
            if (request == pending) meter.Report("Проверка ссылок…", step.Done, step.Total);
        });
        try
        {
            var result = await Task.Run(() => NetworkLinks.Scan(paths, directory, request.Token, (i, n) =>
            {
                if (i != 0 && i != n && clock.ElapsedMilliseconds < 100) return;
                clock.Restart();
                progress.Report((i, n));
            }));
            request.Token.ThrowIfCancellationRequested();
            last = result;
            if (query.TextLength > 0) query.Clear();
            else Filter();
        }
        catch (OperationCanceledException) { SetLiveText(summary, "Проверка остановлена"); }
        catch (Exception ex) { SetLiveText(summary, ex.Message, true); }
        finally
        {
            pending = null;
            meter.Stop();
            summary.Visible = true;
            close.Text = "Закрыть";
            files.Enabled = folder.Enabled = current.Enabled = grid.Enabled = true;
            query.Enabled = last?.Rows.Count > 0;
            Describe();
        }
    }

    // Only shorten the displayed cell. Filtering, tooltips and copying use the full paths.
    internal static string FitPath(string path, Font font, int width)
    {
        bool Fits(string text) => TextRenderer.MeasureText(text, font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width <= width;
        if (Fits(path)) return path;
        int slash = path.LastIndexOf('\\');
        string name = path.Substring(slash + 1);
        if (slash >= 0 && Fits(@"…\" + name)) return @"…\" + name;

        return WorkshopGrid.ShortenCell(name,Fits);
    }

    private void Filter()
    {
        string term = query.Text.Trim();
        bool Found(string text) => text.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0;
        visible = last?.Rows.Where(x => term.Length == 0 || Found(x.Document) || Found(x.Category) || Found(x.Target))
            .OrderBy(x => x.ToAssembly ? -1 : (int)x.Type).ToArray() ?? Array.Empty<NetworkLinks.Finding>();
        grid.RowCount = visible.Length;
        if (visible.Length != 0) grid.CurrentCell = grid[0, 0];
        grid.Invalidate();
        query.Enabled = pending == null && last?.Rows.Count > 0;
        SetLiveText(summary, last == null ? "Выберите файлы или папку с подпапками" :
            last.Checked + last.Skipped == 0 ? "Документы КОМПАСа не найдены" :
            (last.Limited ? "Частичная проверка · " : "") + $"Проверено {last.Checked} · со ссылками {last.WithLinks}" +
            (last.OnlyHistory == 0 ? "" : $" · только прежний путь {last.OnlyHistory}") +
            (last.Skipped == 0 ? "" : $" · пропущено {last.Skipped}") +
            (term.Length == 0 ? "" : $" · строк {visible.Length}"));
        Describe();
    }

    private bool CanRead(NetworkLinks.Finding? row) => row?.PossibleAssemblyContext == true &&
        (activeModel == null || string.Equals(activeModel, row.Document, StringComparison.OrdinalIgnoreCase));

    private void Describe()
    {
        if (pending != null) return;
        copy.Enabled = Selected != null;
        read.Visible = CanRead(Selected);
        SetLiveText(hint, Selected?.Type switch
        {
            NetworkLinks.Kind.Layout => "Проверьте библиотеку оформления спецификации в КОМПАСе. Недоступный сетевой путь может замедлить открытие.",
            NetworkLinks.Kind.Image => "Проверьте ссылку на изображение. Если файл доступен, в КОМПАСе можно указать его новое расположение или встроить изображение в документ.",
            NetworkLinks.Kind.External or NetworkLinks.Kind.FormerLocation when Selected?.PossibleAssemblyContext == true =>
                CanRead(Selected) ? "При чтении с диска программа проверит контекст сборки и исправит подтверждённую ссылку во временной копии." :
                "Проверьте контекст сборки в «Внешних ссылках» КОМПАСа. Этот путь может быть неактивен.",
            NetworkLinks.Kind.External when Selected?.ToAssembly == true =>
                "Деталь ссылается на сборку. В КОМПАСе откройте «Файл → Информация о документе → Внешние ссылки». Сверьте сборку и исполнение на копии.",
            NetworkLinks.Kind.External => "В КОМПАСе откройте «Файл → Информация о документе → Внешние ссылки». Проверьте, используется ли этот путь. Доступность сервера не проверялась.",
            NetworkLinks.Kind.FormerLocation => "Документ раньше хранился по этому адресу. Одна эта запись не подтверждает, что КОМПАС обращается к серверу.",
            NetworkLinks.Kind.Skipped => "Проверьте доступ к локальной копии. Проверка поддерживает форматы КОМПАС-3D v21–23.",
            _ => last?.Limited == true ? "Достигнут предел проверки. Выберите папку с меньшим числом файлов." :
                last?.Rows.Count > 0 ? "Совпадений нет. Очистите поиск." : Intro
        });
    }
}
