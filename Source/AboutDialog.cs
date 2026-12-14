using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static class SupportMail
{
    internal const string Author = "Павел П.";
    internal const string Address = "varlocksremkoy@gmail.com";
    internal static string Version => ReleaseUpdates.Installed.ToString(3);
    internal static string Subject(string area) => $"Ошибка в KOMPAS Drawing Tools {Version} — {area}";
    internal static string BodyText(string area, string description) =>
        $"Инструменты для КОМПАС-3D v23 · {Version} · Windows x64\r\n{area}\r\n\r\n" +
        description.Trim().Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    // Keep the destination fixed. The user's text is only ever part of the
    // escaped body, never an address, an additional header or a shell command.
    internal static string Draft(string area, string? body)
    {
        return "mailto:" + Address + "?subject=" + Uri.EscapeDataString(Subject(area)) +
            (body == null ? "" : "&body=" + Uri.EscapeDataString(body));
    }

    internal static bool Copy(IWin32Window owner, string text)
    {
        try { Clipboard.SetText(text); return true; }
        catch (Exception ex)
        {
            ContentDialog.Inform(owner, "Не удалось скопировать", ex.Message);
            return false;
        }
    }
}

internal sealed class AboutDialog : Form
{
    internal AboutDialog(bool assembly, Func<AssemblyAnalysis>? analysis=null)
    {
        Configure(this, "О программе", new Size(522, 260), new Size(380, 230));
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        BackColor = Surface;
        var body = Grid(1, 3);
        Rows(body, 101, 0, 64);
        Controls.Add(body);
        var top = Grid(2, 2);
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.Padding = new Padding(24, 18, 20, 14);
        Rows(top, 37, 0);
        var icon = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.CenterImage,
            Margin = new Padding(0, 0, 16, 0) };
        if (AppIcon != null)
        {
            using var image = new Icon(AppIcon, 48, 48);
            icon.Image = image.ToBitmap();
            icon.Disposed += (_, _) => icon.Image?.Dispose();
        }
        top.Controls.Add(icon, 0, 0);
        top.SetRowSpan(icon, 2);
        top.Controls.Add(Caption("Инструменты для КОМПАС-3D v23", Section), 1, 0);
        top.Controls.Add(Caption("Версия " + SupportMail.Version + "    ·    Windows x64", Body, Muted), 1, 1);
        body.Controls.Add(top, 0, 0);

        var contact = Grid(2, 2);
        contact.Padding = new Padding(24, 6, 20, 12);
        contact.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        contact.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Rows(contact, 32, 0);
        contact.Controls.Add(Caption("Автор   ·   " + SupportMail.Author, Strong), 0, 0);
        contact.Controls.Add(Caption(SupportMail.Address, Body), 0, 1);
        var copy = new CommandButton("Копировать адрес", style: CommandStyle.Quiet) { Anchor = AnchorStyles.Right };
        copy.Click += (_, _) => { if (SupportMail.Copy(this, SupportMail.Address)) copy.Text = "Скопировано"; };
        contact.Controls.Add(copy, 1, 1);
        body.Controls.Add(contact, 0, 1);

        var close = new CommandButton("Закрыть") { DialogResult = DialogResult.Cancel };
        var report = new CommandButton("Сообщить об ошибке…", style: CommandStyle.Accent);
        report.Click += (_, _) =>
        {
            using var dialog = new IssueDialog(assembly,analysis:analysis);
            dialog.ShowDialog(this);
        };
        body.Controls.Add(Actions(close, report), 0, 2);
        CancelButton = close;
    }

    internal static Control Actions(params CommandButton[] buttons)
    {
        var strip = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill,
            BackColor = Subtle, Padding = new Padding(12, 15, 20, 10), Margin = Padding.Empty, WrapContents = false };
        foreach (var button in buttons)
        {
            button.Margin = new Padding(8, 0, 0, 0);
            strip.Controls.Add(button);
        }
        return strip;
    }
}

internal sealed partial class IssueDialog : Form
{
    private readonly ComboBox area = Choice();
    private readonly TextBox message = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Font = Body,
        AccessibleName = "Описание ошибки", MaxLength = 6000, AcceptsReturn = true,
        BackColor = Input, ForeColor = Ink, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 6) };
    private readonly Label hint = Caption("", Small, Muted);
    private readonly CommandButton copy = new("Копировать текст");
    private readonly CommandButton open = new("Через почту…", style: CommandStyle.Quiet);
    private readonly CommandButton send = new("Отправить", style: CommandStyle.Accent);
    private readonly Action<string> launch;
    private readonly Func<string, string, ReportAttachment[], CancellationToken, Task<ReportStatus>> submit;
    private CancellationTokenSource? pending;
    private string? acceptedReport;

    internal IssueDialog(bool assembly, Action<string>? compose = null,
        Func<string, string, ReportAttachment[], CancellationToken, Task<ReportStatus>>? deliver = null,
        Func<AssemblyAnalysis>? analysis=null, bool showAnalysis=false)
    {
        launch = compose ?? (uri => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose());
        submit = deliver ?? SupportDelivery.SendAsync;
        Configure(this, "Сообщить об ошибке", new Size(644, 610), new Size(568, 550));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        BackColor = Surface;
        var root = Grid(1, 2);
        Rows(root, 0, 64);
        Controls.Add(root);
        var body = Grid(2, 8);
        body.Padding = new Padding(22, 14, 22, 6);
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Rows(body, 39, 29, 36, 36, 0, 124, 46, 44);
        root.Controls.Add(body, 0, 0);
        void Wide(Control c, int row) { body.Controls.Add(c, 0, row); body.SetColumnSpan(c, 2); }
        body.Controls.Add(Caption("Кому    " + SupportMail.Address, Strong), 0, 0);
        var address = new CommandButton("Копировать адрес", style: CommandStyle.Quiet);
        address.Click += (_, _) => { if (SupportMail.Copy(this, SupportMail.Address)) Notice("Адрес скопирован."); };
        body.Controls.Add(address, 1, 0);
        Wide(Caption("Раздел программы", Body), 1);
        area.Items.AddRange(new object[] { "Заполнение чертежа", "Состав изделия", "Конструктор ТТ",
            "Предпросмотр", "Раскрой", "Выгрузка DXF и IGES", "Отчёты", "Другое" });
        area.SelectedIndex = assembly ? 1 : 0;
        var section=new InputField(area,"Раздел программы");
        if (analysis==null) Wide(section,2);
        else
        {
            body.Controls.Add(section,0,2);
            analyze.Anchor=AnchorStyles.Right;
            body.Controls.Add(analyze,1,2);
            analyze.Click+=async (_,_)=>await ChooseAnalysis(analysis());
            if (showAnalysis) Shown+=(_,_)=>analyze.PerformClick();
        }
        Wide(Caption("Что вы сделали, чего ожидали и что произошло?", Body), 3);
        Wide(message, 4);
        Wide(AttachmentPanel(), 5);
        Wide(Caption("FormSubmit получит текст, раздел, версию программы и выбранные файлы.\r\n" +
            "Текст хранится до 30 дней. Не отправляйте конфиденциальные данные.", Small, Muted), 6);
        Wide(hint, 7);
        var close = new CommandButton("Закрыть") { DialogResult = DialogResult.Cancel };
        root.Controls.Add(AboutDialog.Actions(send, open, copy, close), 0, 1);
        CancelButton = close;
        copy.Click += (_, _) => { if (SupportMail.Copy(this, Report)) Notice("Текст отчёта скопирован."); };
        open.Click += (_, _) => Compose();
        send.Click += async (_, _) => await SendReportAsync();
        FormClosed += (_, _) => pending?.Cancel();
        Disposed += (_, _) => pending?.Cancel();
        area.SelectedIndexChanged += (_, _) => RefreshActions();
        message.TextChanged += (_, _) => RefreshActions();
        Shown += (_, _) => message.Focus();
        RefreshActions();
    }

    private string Report => SupportMail.BodyText(area.Text, message.Text);

    private void Notice(string text, bool error = false)
    {
        hint.ForeColor = error ? Error : Muted;
        SetLiveText(hint, text, error);
    }

    private void RefreshActions()
    {
        bool busy = pending != null || readingFiles;
        bool accepted = acceptedReport == Report;
        area.Enabled = !busy;
        message.ReadOnly = pending != null;
        analyze.Enabled = attach.Enabled = fileList.Enabled = !busy;
        remove.Enabled = !busy && fileList.SelectedIndices.Count > 0;
        copy.Enabled = !string.IsNullOrWhiteSpace(message.Text);
        send.Enabled = open.Enabled = copy.Enabled && !busy && !accepted;
        Notice(readingFiles ? "Добавляем файлы…" : busy ? "Отправляем отчёт…" :
            accepted ? "Спасибо! Сервис принял отчёт для отправки автору." :
            ReportAttachment.NeedsZip(files) ? $"Чтобы сохранить имена, «Отправить» соберёт все файлы в {ReportAttachment.BundleName}." :
            files.Length > 0 ? "«Отправить» передаст все файлы из списка. В почтовом приложении прикрепите их вручную." :
            "«Отправить» работает прямо здесь. «Через почту…» открывает письмо в вашем приложении.");
    }

    private async Task SendReportAsync()
    {
        if (pending != null || !send.Enabled) return;
        string report = Report;
        using var operation = new CancellationTokenSource();
        pending = operation;
        RefreshActions();
        ReportStatus status;
        try
        {
            status = await submit(area.Text, message.Text, files, operation.Token);
        }
        catch (Exception)
        {
            // A timeout can happen after acceptance. Never retry silently or launch another application.
            status = ReportStatus.Unconfirmed;
        }
        finally { pending = null; }
        if (operation.IsCancellationRequested || IsDisposed || Disposing) return;
        if (status == ReportStatus.Accepted) acceptedReport = report;
        RefreshActions();
        if (status == ReportStatus.Accepted) return;
        Notice(status switch
        {
            ReportStatus.NeedsActivation => "Автору нужно подтвердить форму. Отчёт может прийти после активации.",
            ReportStatus.RateLimited => "Слишком много запросов. Повторите позже или отправьте через почту.",
            ReportStatus.TooLarge => "Размер ZIP превышает 10 МБ. Уберите часть вложений и повторите отправку.",
            _ => "Сервис не подтвердил отправку. Текст остался в окне. Проверьте подключение или выберите «Через почту…»."
        }, true);
    }

    private void Compose()
    {
        if (files.Length != 0 && !ContentDialog.Ask(this, "Вложения в почтовом приложении",
            "В черновик попадёт только текст. Прикрепите файлы вручную перед отправкой. Для отправки с вложениями из программы нажмите «Отмена», затем «Отправить».",
            "Открыть черновик")) return;
        try
        {
            string uri = SupportMail.Draft(area.Text, Report);
            // Some Windows mail handlers silently truncate long links.
            bool paste = uri.Length > 1900;
            if (paste)
            {
                if (!ContentDialog.Ask(this, "Длинный отчёт",
                    "Скопировать текст в буфер обмена и открыть письмо? Вставьте текст в письмо сочетанием Ctrl + V.",
                    "Скопировать и открыть") || !SupportMail.Copy(this, Report)) return;
                uri = SupportMail.Draft(area.Text, null);
            }
            launch(uri);
            if (paste) Notice("Вставьте текст отчёта в письмо сочетанием Ctrl + V.");
        }
        catch (Exception)
        {
            Notice("Не удалось открыть почту. Скопируйте адрес и текст отчёта в письмо вручную.", true);
        }
    }
}
