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
    private ReportAttachment[] files = Array.Empty<ReportAttachment>();
    private bool readingFiles;
    private readonly CommandButton attach = new("Прикрепить файлы…", "\uE723");
    private readonly CommandButton inspect = new("Просмотр…") {Icon=Symbol.Preview,Enabled=false,AccessibleName="Проверить состав вложений"};
    private readonly CommandButton remove = new("Убрать", style: CommandStyle.Quiet) { Icon = Symbol.Exclude };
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
        var group = Grid(4, 2);
        Rows(group, 46, 0);
        group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        attach.Anchor = AnchorStyles.Left;
        remove.Anchor = AnchorStyles.Right;
        total.Margin = new Padding(12, 0, 0, 0);
        group.Controls.Add(attach, 0, 0);
        group.Controls.Add(total, 1, 0);
        inspect.Margin=new Padding(0,0,8,0);
        group.Controls.Add(inspect, 2, 0);
        group.Controls.Add(remove, 3, 0);
        var box = new Panel { Padding = new Padding(1), BackColor = Border, Margin = Padding.Empty, Dock = DockStyle.Fill };
        group.Controls.Add(box, 0, 1);
        group.SetColumnSpan(box, 4);
        empty.BackColor = Input;
        empty.TextAlign = ContentAlignment.MiddleCenter;
        fileList.Columns.Add("Имя файла");
        fileList.Columns.Add("Подготовка");
        fileList.Columns.Add("Размер", 100, HorizontalAlignment.Right);
        fileList.Resize += (_, _) =>
        {
            fileList.Columns[1].Width = fileList.Dp(215);
            fileList.Columns[2].Width = fileList.Dp(88);
            fileList.Columns[0].Width = Math.Max(1, fileList.ClientSize.Width - fileList.Dp(303) - SystemInformation.VerticalScrollBarWidth - 2);
        };
        fileList.Visible = false;
        box.Controls.Add(fileList);
        box.Controls.Add(empty);
        fileList.SelectedIndexChanged += (_, _) =>
            remove.Enabled = fileList.Enabled && fileList.SelectedIndices.Count > 0;
        remove.Click += (_, _) => RemoveSelected();
        inspect.Click += (_,_)=>ReviewAttachments(false);
        fileList.DoubleClick+=(_,_)=>ReviewAttachments(false);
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

    internal static ContentDialog AttachmentPreview(ReportAttachment[] files, bool mail)
    {
        string introduction=mail
            ? "Сохраните ZIP и вручную прикрепите именно его к письму для "+SupportMail.Address+". В черновике будет только текст."
            : "Локальный просмотр. «Отправить» передаст эти вложения через FormSubmit на "+SupportMail.Address+
              ". Для своей почты сохраните ZIP и прикрепите его вручную.";
        string disclosure="Файлы с пометкой «Исходник» передаются без изменений. ZIP для почты не защищён паролем.";
        if (files.Any(f=>f.ModelGroup!=null)) disclosure+=" "+ReportAttachment.Reversible;
        return new ContentDialog("Проверка вложений",introduction+"\r\n\r\n"+disclosure,
            mail ? "Сохранить ZIP и продолжить…" : "Сохранить ZIP…",closeText:mail ? "Отмена" : "Закрыть",
            kind:NoticeKind.Information,details:string.Join("\r\n",files.Select(f=>f.Description+" · "+FileSize(f.Bytes.Length))));
    }

    // Mail handlers accept text only. Offer the exact captured bytes in one
    // new archive so the user need not locate (or attach) the source models.
    private string? ReviewAttachments(bool mail)
    {
        if (files.Length==0 || pending!=null || readingFiles) return null;
        using var review = AttachmentPreview(files,mail);
        if (review.ShowDialog(this)!=DialogResult.OK) return null;
        using var picker=new SaveFileDialog {Title="Сохранить вложения для письма",FileName=ReportAttachment.BundleName,
            Filter="Архив ZIP|*.zip",DefaultExt="zip",RestoreDirectory=true,OverwritePrompt=false};
        if (picker.ShowDialog(this)!=DialogResult.OK) return null;
        try
        {
            ReportAttachment.SaveBundle(picker.FileName,files);
            string name=Path.GetFileName(picker.FileName);
            Notice("Сохранён "+name+". Прикрепите его к письму вручную.");
            return name;
        }
        catch (Exception ex) when (ex is UserInputException or IOException or UnauthorizedAccessException)
        {
            Notice(ex is UserInputException ? ex.Message : "ZIP не сохранён. Проверьте имя и доступ к папке.",true);
            return null;
        }
    }

    internal Task AddAttachmentsAsync(string[] paths) => paths.Length==0 ? Task.CompletedTask : AddPrivateFiles(paths);

    private async Task<bool> AddPrivateFiles(string[] paths, string? analysis = null, AssemblyAnalysis.Model[]? inspected = null)
    {
        var models = paths.Where(SupportModels.IsModel).ToArray();
        var other = paths.Where(p => !SupportModels.IsModel(p)).ToArray();
        var names = new SupportText();
        names.Include(privateNames);
        bool added = await AddFilesAsync(current =>
        {
            if (other.Any(p => Path.GetExtension(p).ToLowerInvariant() is ".kdtkey" or ".kdtmap" or ".dpapi" or ".zip" or ".rar" or ".7z" or ".bak"))
                throw new UserInputException("Добавьте сами A3D и M3D. Архивы, резервные копии и ключи прикреплять нельзя.");
            var next = ReportAttachment.Add(current, other);
            if (models.Length != 0)
            {
                if (inspected != null) AssemblyAnalysis.VerifyModels(inspected);
                var plan = new SupportModels();
                foreach (string file in models) plan.Add(file);
                if (plan.Files.Count != models.Length || plan.Files.Sum(m => m.Size) > ReportAttachment.Limit ||
                    inspected != null && !plan.Files.Select(m => m.Time).SequenceEqual(inspected.Select(i => i.Time)))
                    throw new UserInputException("Проверьте доступ, актуальность и общий размер моделей до 10 МБ.");
                using var worker = new AssemblyWorker();
                using var job = worker.InvokeAsync(() => SupportPrivacy.Prepare(plan.Files.ToArray(), null, CancellationToken.None))
                    .GetAwaiter().GetResult();
                names.Include(job);
                if (inspected != null) AssemblyAnalysis.VerifyModels(inspected);
                next = ReportAttachment.AddPrivate(next, job);
            }
            return analysis == null ? next : ReportAttachment.WithAnalysis(next, names.Clean(analysis));
        });
        if (added)
        {
            privateNames.Include(names);
            RedactReport();
        }
        return added;
    }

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
        catch (Exception ex)
        {
            SessionDiagnostics.Note($"Проверка вложений · {ex.GetType().Name} 0x{ex.HResult:X8}");
            error = "Не удалось проверить копии. Проверьте файлы, размер и доступность КОМПАСа.";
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
        var groups = files.Where((f, i) => f.ModelGroup != null && fileList.Items[i].Selected)
            .Select(f => f.ModelGroup).ToArray();
        SetAttachments(files.Where((f, i) => !fileList.Items[i].Selected && !groups.Contains(f.ModelGroup)).ToArray());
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
                fileList.Items.Add(new ListViewItem(new[] { f.Name, f.Handling, FileSize(f.Bytes.Length) }) { ToolTipText = f.Description });
        }
        finally { fileList.EndUpdate(); }
        empty.Visible = files.Length == 0;
        fileList.Visible = files.Length > 0;
        total.Text = files.Length == 0 ? "До 10 МБ" :
            $"{files.Length} · {FileSize(files.Sum(f => f.Bytes.Length))} из 10 МБ";
        if (files.Length > 0) fileList.EnsureVisible(files.Length - 1);
    }

    private static string FileSize(int bytes) => bytes < 1000 ? $"{bytes} Б" :
        bytes < 1_000_000 ? $"{bytes / 1000d:0.#} КБ" : $"{bytes / 1_000_000d:0.##} МБ";
}
