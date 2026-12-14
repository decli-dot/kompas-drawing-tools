using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class IssueDialog
{
    private ReportAttachment[] files = Array.Empty<ReportAttachment>();
    private bool readingFiles;
    private readonly CommandButton attach = new("Прикрепить файлы…", "\uE723");
    private readonly CommandButton remove = new("Убрать", style: CommandStyle.Quiet);
    private readonly Label total = Caption("До 10 МБ", Small, Muted);
    private readonly Label empty = Caption("Перетащите файлы сюда", Small, Muted);
    private readonly ListView fileList = new()
    {
        AccessibleName = "Вложения", View = View.Details, HeaderStyle = ColumnHeaderStyle.None,
        FullRowSelect = true, MultiSelect = true, HideSelection = false, ShowItemToolTips = true,
        BackColor = Input, ForeColor = Ink, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill
    };

    private Control AttachmentPanel()
    {
        var group = Grid(3, 2);
        Rows(group, 46, 0);
        group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        attach.Anchor = AnchorStyles.Left;
        remove.Anchor = AnchorStyles.Right;
        total.Margin = new Padding(12, 0, 0, 0);
        group.Controls.Add(attach, 0, 0);
        group.Controls.Add(total, 1, 0);
        group.Controls.Add(remove, 2, 0);
        var box = new Panel { Padding = new Padding(1), BackColor = Border, Margin = Padding.Empty, Dock = DockStyle.Fill };
        group.Controls.Add(box, 0, 1);
        group.SetColumnSpan(box, 3);
        empty.BackColor = Input;
        empty.TextAlign = ContentAlignment.MiddleCenter;
        fileList.Columns.Add("Имя файла");
        fileList.Columns.Add("Размер", 100, HorizontalAlignment.Right);
        fileList.Resize += (_, _) =>
        {
            int width = fileList.Dp(100);
            fileList.Columns[1].Width = width;
            fileList.Columns[0].Width = Math.Max(1, fileList.ClientSize.Width - width - SystemInformation.VerticalScrollBarWidth - 2);
        };
        fileList.Visible = false;
        box.Controls.Add(fileList);
        box.Controls.Add(empty);
        fileList.SelectedIndexChanged += (_, _) =>
            remove.Enabled = fileList.Enabled && fileList.SelectedIndices.Count > 0;
        remove.Click += (_, _) => RemoveSelected();
        fileList.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) { e.SuppressKeyPress = true; RemoveSelected(); }
        };
        attach.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Title = "Вложения к отчёту", Filter = "Все файлы (*.*)|*.*", CheckFileExists = true,
                Multiselect = true, RestoreDirectory = true, AutoUpgradeEnabled = true
            };
            if (picker.ShowDialog(this) == DialogResult.OK) await AddAttachmentsAsync(picker.FileNames);
        };
        AllowDrop = true;
        DragEnter += (_, e) => e.Effect = attach.Enabled && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? e.AllowedEffect & DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await AddAttachmentsAsync(paths);
        };
        return group;
    }

    internal Task AddAttachmentsAsync(string[] paths) => paths.Length==0 ? Task.CompletedTask :
        AddFilesAsync(current=>ReportAttachment.Add(current,paths));

    private async Task<bool> AddFilesAsync(Func<ReportAttachment[],ReportAttachment[]> read)
    {
        if (pending != null || readingFiles) return false;
        readingFiles = true;
        RefreshActions();
        string? error = null;
        var current = files;
        try
        {
            var next = await Task.Run(() => read(current));
            if (!IsDisposed && !Disposing) SetAttachments(next);
        }
        catch (UserInputException ex) { error = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException)
        {
            error = "Не удалось прочитать файл. Проверьте доступ и выберите обычные файлы без папок.";
        }
        finally { readingFiles = false; }
        if (IsDisposed || Disposing) return false;
        RefreshActions();
        if (error != null) Notice("Файлы не добавлены. " + error, true);
        return error==null;
    }

    private void RemoveSelected()
    {
        if (!remove.Enabled) return;
        SetAttachments(files.Where((_, i) => !fileList.Items[i].Selected).ToArray());
        RefreshActions();
    }

    private void SetAttachments(ReportAttachment[] next)
    {
        files = next;
        acceptedReport = null;
        fileList.BeginUpdate();
        try
        {
            fileList.Items.Clear();
            foreach (var f in files)
                fileList.Items.Add(new ListViewItem(new[] { f.Name, FileSize(f.Bytes.Length) }) { ToolTipText = f.Name });
        }
        finally { fileList.EndUpdate(); }
        empty.Visible = files.Length == 0;
        fileList.Visible = files.Length > 0;
        total.Text = files.Length == 0 ? "До 10 МБ" :
            $"Вложений {files.Length}   ·   {FileSize(files.Sum(f => f.Bytes.Length))} из 10 МБ";
        if (files.Length > 0) fileList.EnsureVisible(files.Length - 1);
    }

    private static string FileSize(int bytes) => bytes < 1000 ? $"{bytes} Б" :
        bytes < 1_000_000 ? $"{bytes / 1000d:0.#} КБ" : $"{bytes / 1_000_000d:0.##} МБ";
}
