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
    internal static string Subject(string area) => $"Ошибка в {Program.ProductName} {Version} — {area}";
    internal static string BodyText(string area, string description) =>
        $"{Program.ProductName} {Version} · КОМПАС-3D v23 · Windows x64\r\n{area}\r\n\r\n" +
        description.Trim().Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    // Keep the destination fixed. The user's text is only ever part of the
    // escaped body, never an address, an additional header or a shell command.
    internal static string Draft(string area, string? body)
    {
        return "mailto:" + Address + "?subject=" + Uri.EscapeDataString(Subject(area)) +
            (body == null ? "" : "&body=" + Uri.EscapeDataString(body));
    }

    internal static CommandButton CopyAddress(Action<string>? write = null)
    {
        const string label = "Копировать адрес";
        var button = new CommandButton(label) { Icon = Symbol.Copy, IconColor = Blue, Name = "copyAddress" };
        var feedback = new System.Windows.Forms.Timer { Interval = 2200 };
        void ShowResult(string text)
        {
            button.Icon = text == label ? Symbol.Copy : Symbol.None;
            button.Text = text;
            button.Invalidate();
        }
        feedback.Tick += (_, _) => { feedback.Stop(); ShowResult(label); };
        button.Disposed += (_, _) => feedback.Dispose();
        button.Click += (_, _) =>
        {
            feedback.Stop();
            try
            {
                (write ?? Clipboard.SetText)(Address);
                ShowResult("Скопировано");
            }
            catch (System.Runtime.InteropServices.ExternalException) { ShowResult("Повторите попытку"); }
            feedback.Start();
        };
        return button;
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

internal enum SupportPage { Drawing, Technology, Package }

internal sealed class AboutDialog : Form
{
    internal AboutDialog(SupportPage context, Func<AssemblyAnalysis>? analysis=null, UpdateSession? updates=null)
    {
        bool owner = System.IO.File.Exists(SupportOwner.LocalKey);
        Configure(this, "О программе", new Size(612, owner ? 422 : 376), new Size(510, 354));
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        var body = Grid(1, 5);
        Rows(body, 0, 112, 94, owner ? 46 : 0, 58);
        body.RowStyles[3] = new RowStyle(SizeType.Absolute, owner ? 46 : 0);
        Controls.Add(body);
        body.Controls.Add(AboutArtwork.Header(), 0, 0);

        if (updates == null)
        {
            updates = new UpdateSession();
            Disposed += (_, _) => updates.Dispose();
        }
        body.Controls.Add(UpdatePanel(updates), 0, 1);
        body.Controls.Add(ContactPanel(), 0, 2);

        var footer = Grid(3, 1);
        footer.Padding = new Padding(14, 0, 22, 4);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        FixedLastColumn(footer, 98);
        var report = new CommandButton("Сообщить об ошибке…", style: CommandStyle.Quiet)
        {
            Icon = Symbol.Bug, IconColor = Blue, Anchor = AnchorStyles.Left, Name = "reportIssue"
        };
        report.Click += (_, _) =>
        {
            using var dialog = new IssueDialog(context, analysis: analysis);
            dialog.ShowDialog(this);
        };
        var history = new CommandButton("Мои обращения", style: CommandStyle.Quiet)
        {
            Icon = Symbol.List, IconColor = Blue, Anchor = AnchorStyles.Left, Name = "myReports"
        };
        var store = TicketStore.Current;
        void ShowCount()
        {
            history.Text = store.Unread == 0 ? "Мои обращения" : $"Мои обращения ({store.Unread})";
            history.Highlight = store.Unread > 0;
        }
        ShowCount();
        store.Changed += ShowCount;
        Disposed += (_, _) => store.Changed -= ShowCount;
        history.Click += (_, _) =>
        {
            using var dialog = new TicketDialog(context, analysis, updates);
            if (dialog.ShowDialog(this) == DialogResult.OK && updates.Ready) DialogResult = DialogResult.OK;
        };
        var close = new CommandButton("Закрыть")
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, DialogResult = DialogResult.Cancel
        };
        footer.Controls.Add(report, 0, 0);
        footer.Controls.Add(history, 1, 0);
        footer.Controls.Add(close, 2, 0);
        void Recover()
        {
            using var dialog = new SupportRecoveryDialog();
            dialog.ShowDialog(this);
        }
        if (owner)
        {
            var recover = new CommandButton("Восстановить имена моделей…", style: CommandStyle.Quiet)
                { Icon = Symbol.Layers, Anchor = AnchorStyles.Left, Margin = new Padding(14, 0, 0, 0) };
            recover.Click += (_, _) => Recover();
            body.Controls.Add(recover, 0, 3);
        }
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyData != (Keys.Control | Keys.Shift | Keys.R)) return;
            e.SuppressKeyPress = true;
            Recover();
        };
        body.Controls.Add(footer, 0, 4);
        CancelButton = close;
    }

    private Control ContactPanel()
    {
        var card = new InfoCard(SupportMail.CopyAddress(), 10);
        card.SetIcon(Symbol.Person, Violet);
        card.Heading.Text = "Автор  ·  " + SupportMail.Author;
        card.Detail.Text = SupportMail.Address;
        return card.Panel;
    }

    private Control UpdatePanel(UpdateSession updates)
    {
        var action = new CommandButton("Проверить обновления") { Name = "updates" };
        var card = new InfoCard(action, 16);
        var meter = new OperationMeter { PercentOnly = true };
        card.Detail.Controls.Add(meter);

        void RefreshPanel()
        {
            bool ready = updates.Ready, busy = updates.Busy, error = updates.Error;
            bool verified = ready || updates.UpToDate;
            var icon = error ? Symbol.Warning : ready ? Symbol.Download : updates.Local ? Symbol.Folder :
                updates.Percent >= 0 ? Symbol.Download : busy ? Symbol.Refresh : Symbol.Cloud;
            card.SetIcon(icon, error ? Error : verified ? Positive : Blue);
            card.Heading.Text = ready ? "Готова версия " + updates.Available!.ToString(3) :
                updates.Local ? "Обновления организации" : "Обновления с GitHub";
            card.Heading.ForeColor = verified ? Positive : Ink;
            card.WideDetail(busy || error);
            action.Icon = busy ? Symbol.Stop : ready ? Symbol.Restart : Symbol.Refresh;
            action.Style = busy ? CommandStyle.Standard : CommandStyle.Accent;
            action.Text = busy ? "Отменить" : ready ? "Установить и перезапустить" : "Проверить обновления";
            card.Detail.ForeColor = error ? Error : Muted;
            SetLiveText(card.Detail, busy ? "" : ready ? "КОМПАС останется открыт." : updates.Status, error);
            if (!busy) meter.Stop();
            else
            {
                if (!meter.Running) meter.Start(updates.Status);
                meter.Report(updates.Status, Math.Max(0, updates.Percent), updates.Percent >= 0 ? 100 : 0);
            }
        }

        action.Click += async (_, _) =>
        {
            if (updates.Busy) updates.Cancel();
            else if (updates.Ready) DialogResult = DialogResult.OK;
            else await updates.CheckAsync(this);
        };
        updates.Changed += RefreshPanel;
        Disposed += (_, _) => updates.Changed -= RefreshPanel;
        RefreshPanel();
        return card.Panel;
    }

    private sealed class InfoCard
    {
        internal readonly SurfacePanel Panel = new(Surface, 10)
        {
            Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 8)
        };
        internal readonly Label Heading = Caption("", Strong);
        internal readonly Label Detail = Caption("", Body, Muted);
        private readonly TableLayoutPanel grid = Grid(3, 2);
        private readonly CommandButton action;
        private readonly Panel badge = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 12, 0) };
        private Symbol symbol;

        internal InfoCard(CommandButton button, int top)
        {
            Panel.Margin = new Padding(22, top, 22, 0);
            Panel.Controls.Add(grid);
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            badge.Paint += (_, e) => AboutArtwork.Badge(e.Graphics, badge, symbol);
            grid.Controls.Add(badge, 0, 0);
            grid.SetRowSpan(badge, 2);
            Heading.TextAlign = ContentAlignment.BottomLeft;
            Heading.Padding = new Padding(0, 0, 0, 2);
            Detail.TextAlign = ContentAlignment.TopLeft;
            Detail.Padding = new Padding(0, 2, 0, 0);
            grid.Controls.Add(Heading, 1, 0);
            grid.Controls.Add(Detail, 1, 1);
            action = button;
            action.Anchor = AnchorStyles.Right;
            action.Margin = new Padding(8, 0, 0, 0);
            grid.Controls.Add(action, 2, 0);
            grid.SetRowSpan(action, 2);
        }

        internal void SetIcon(Symbol icon, Color color)
        {
            if (symbol == icon && badge.ForeColor == color) return;
            symbol = icon;
            badge.ForeColor = color;
            badge.Invalidate();
        }

        internal void WideDetail(bool wide)
        {
            if (wide == (grid.GetColumnSpan(Detail) == 2)) return;
            grid.SuspendLayout();
            grid.SetRowSpan(action, wide ? 1 : 2);
            grid.SetColumnSpan(Detail, wide ? 2 : 1);
            Heading.TextAlign = wide ? ContentAlignment.MiddleLeft : ContentAlignment.BottomLeft;
            grid.ResumeLayout(true);
        }
    }

    internal static Control Actions(params CommandButton[] buttons)
    {
        var strip = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill,
            BackColor = Subtle, Padding = new Padding(12, 15, 20, 10), Margin = Padding.Empty, WrapContents = false };
        // Place buttons right to left, but keep the visual order and tab order of the arguments.
        for (int index = buttons.Length - 1; index >= 0; index--)
        {
            var button = buttons[index];
            button.TabIndex = index;
            button.Margin = new Padding(8, 0, 0, 0);
            strip.Controls.Add(button);
        }
        return strip;
    }
}

internal sealed partial class IssueDialog : Form
{
    private readonly ComboBox area = Choice();
    private readonly TextBox subject = new() { MaxLength = 90, Name = "reportSubject" };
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
    private bool confirmationPending;
    private readonly SupportTicket? parentTicket;
    private SupportTicket? ticket;
    private string? lastReport;
    private string eventId = "";
    private ReportAttachment[]? sentFiles;
    internal string? TicketHash => ticket?.Hash;

    internal IssueDialog(SupportPage context, Action<string>? compose = null,
        Func<string, string, ReportAttachment[], CancellationToken, Task<ReportStatus>>? deliver = null,
        Func<AssemblyAnalysis>? analysis=null, bool showAnalysis=false, SupportTicket? parentTicket=null)
    {
        this.parentTicket = parentTicket;
        launch = compose ?? (uri => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose());
        submit = deliver ?? SupportDelivery.SendAsync;
        Configure(this, "Сообщить об ошибке", new Size(810, 654), new Size(690, 590));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        BackColor = Surface;
        var root = Grid(1, 2);
        Rows(root, 0, 64);
        Controls.Add(root);
        var body = Grid(2, 9);
        body.Padding = new Padding(22, 14, 22, 6);
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Rows(body, 39, 29, 36, 46, 36, 0, 124, 46, 44);
        root.Controls.Add(body, 0, 0);
        void Wide(Control c, int row) { body.Controls.Add(c, 0, row); body.SetColumnSpan(c, 2); }
        body.Controls.Add(Caption("Кому    " + SupportMail.Address, Strong), 0, 0);
        body.Controls.Add(SupportMail.CopyAddress(), 1, 0);
        var names = Grid(2, 1);
        var fields = Grid(2, 1);
        foreach (var pair in new[] { names, fields })
        {
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        }
        names.Controls.Add(Caption("Раздел программы", Body), 0, 0);
        names.Controls.Add(Caption("Кратко о проблеме", Body), 1, 0);
        Wide(names, 1);
        area.Items.AddRange(new object[] { "Заполнение чертежа", AssemblyPage.PageTitle, "Конструктор ТТ",
            "Предпросмотр", "Раскрой", "Выгрузка DXF и IGES", "Отчёты", "Сборка и КД", "Другое" });
        var section = context switch
        {
            SupportPage.Technology => AssemblyPage.PageTitle,
            SupportPage.Package => "Сборка и КД",
            _ => "Заполнение чертежа"
        };
        // A supplement must keep even a section name used in an earlier version.
        if (!string.IsNullOrWhiteSpace(parentTicket?.Area)) section = parentTicket!.Area;
        if (!area.Items.Contains(section)) area.Items.Add(section);
        area.SelectedItem = section;
        fields.Controls.Add(new InputField(area, "Раздел программы") { Margin = new Padding(0,0,10,0) }, 0, 0);
        fields.Controls.Add(new InputField(subject, "Кратко о проблеме", "Можно оставить пустым"), 1, 0);
        Wide(fields, 2);
        if (parentTicket != null)
        {
            Text = "Дополнить обращение · " + parentTicket.Caption;
            subject.Text = parentTicket.Subject;
            send.Text = "Дополнить";
        }
        var tools=Grid(3,1);
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        if (analysis==null) analyze.Text="Диагностика…";
        analyze.Icon=Symbol.Report;
        analyze.Anchor=transfer.Anchor=components.Anchor=AnchorStyles.Left;
        transfer.Margin=components.Margin=new Padding(8,0,0,0);
        tools.Controls.Add(analyze,0,0);
        tools.Controls.Add(transfer,1,0);
        tools.Controls.Add(components,2,0);
        tools.SizeChanged += (_,_) =>
        {
            bool small = tools.Width < tools.Dp(735);
            transfer.Text = small ? "Всю сборку…" : "Передать всю сборку…";
            components.Text = small ? "Компоненты с ошибками…" : "Только компоненты с ошибками…";
        };
        Wide(tools,3);
        analyze.Click+=async (_,_)=>await ChooseAnalysis(analysis?.Invoke() ?? new AssemblyAnalysis(), analysis==null);
        transfer.Click+=(_,_)=>TransferAssembly(analysis?.Invoke() ?? new AssemblyAnalysis());
        components.Click+=(_,_)=>TransferComponents(analysis?.Invoke() ?? new AssemblyAnalysis());
        if (showAnalysis) Shown+=(_,_)=>analyze.PerformClick();
        Wide(Caption("Что вы сделали, чего ожидали и что произошло?", Body), 4);
        Wide(message, 5);
        Wide(AttachmentPanel(), 6);
        Wide(Caption("Отчёт и вложения получит FormSubmit. История хранится на этом ПК.\r\n" +
            "Google проверяет статус по ключу и при сбое DNS ищет адрес formsubmit.co.", Small, Muted), 7);
        Wide(hint, 8);
        var close = new CommandButton("Закрыть") { DialogResult = DialogResult.Cancel };
        root.Controls.Add(AboutDialog.Actions(send, open, copy, close), 0, 1);
        CancelButton = close;
        copy.Click += (_, _) =>
        {
            if (Prepare(Awaiting ? SupportTicket.Waiting : acceptedReport == Report ? "Ждёт регистрации" : "Текст скопирован") &&
                SupportMail.Copy(this, MailBody))
                Notice("Текст скопирован. Сохраните строки KDT в письме для получения номера.");
        };
        open.Click += (_, _) => Compose();
        send.Click += async (_, _) => await SendReportAsync();
        FormClosed += (_, _) => pending?.Cancel();
        Disposed += (_, _) => pending?.Cancel();
        area.SelectedIndexChanged += (_, _) => RefreshActions();
        subject.TextChanged += (_, _) => RefreshActions();
        message.TextChanged += (_, _) => RefreshActions();
        Shown += (_, _) => message.Focus();
        RefreshActions();
    }

    private string Report => subject.Text + "\r\n" + SupportMail.BodyText(area.Text, message.Text);
    private string Payload => ticket!.Envelope(eventId, message.Text, parentTicket != null);
    private string MailBody => SupportMail.BodyText(area.Text, Payload);
    private bool Awaiting => confirmationPending && lastReport == Report && sentFiles == files;
    private bool ConfirmRepeat() => !Awaiting || ContentDialog.Ask(this, "Возможна повторная отправка",
        "Письмо могло дойти. Сначала проверьте номер в «Моих обращениях». Отправить этот отчёт ещё раз?",
        "Отправить повторно");

    private bool Prepare(string delivery)
    {
        RedactReport();
        if (ticket == null || lastReport != Report || sentFiles != files)
        {
            confirmationPending = false;
            ticket = parentTicket ?? SupportTicket.Create(area.Text, subject.Text, message.Text);
            lastReport = Report;
            sentFiles = files;
            eventId = Guid.NewGuid().ToString("N");
        }
        try
        {
            TicketStore.Current.Record(ticket, eventId, message.Text, delivery, parentTicket != null);
            return true;
        }
        catch (Exception ex)
        {
            SessionDiagnostics.Note($"История обращений · {ex.GetType().Name} · 0x{ex.HResult:X8}");
            Notice($"Не удалось сохранить ключ обращения (0x{ex.HResult:X8}). Проверьте доступ к папке приложения.", true);
            return false;
        }
    }

    private void Notice(string text, bool error = false)
    {
        hint.ForeColor = error ? Error : Muted;
        SetLiveText(hint, text, error);
    }

    private void RefreshActions()
    {
        bool busy = pending != null || readingFiles;
        bool accepted = acceptedReport == Report;
        area.Enabled = !busy && parentTicket == null;
        subject.ReadOnly = busy || parentTicket != null;
        message.ReadOnly = pending != null;
        transfer.Enabled = components.Enabled = !busy && !message.Text.Contains("https://filebin.net/");
        analyze.Enabled = attach.Enabled = fileList.Enabled = !busy;
        remove.Enabled = !busy && fileList.SelectedIndices.Count > 0;
        copy.Enabled = !busy && !string.IsNullOrWhiteSpace(message.Text);
        send.Enabled = open.Enabled = copy.Enabled && !busy && !accepted;
        Notice(readingFiles ? "Проверяем вложения и готовим копии моделей…" : busy ? SupportTicket.Waiting + "… До 90 секунд." :
            accepted ? "Сервис принял отчёт. Статус и номер после регистрации — в «Моих обращениях»." :
            Awaiting ? SupportTicket.Waiting + ". Проверьте «Мои обращения» перед повторной отправкой." :
            ReportAttachment.NeedsZip(files) ? $"Чтобы сохранить имена, «Отправить» соберёт все файлы в {ReportAttachment.BundleName}." :
            files.Length > 0 ? "«Отправить» передаст все файлы из списка. В почтовом приложении прикрепите их вручную." :
            "«Отправить» работает прямо здесь. «Через почту…» открывает письмо в вашем приложении.");
    }

    private async Task SendReportAsync()
    {
        if (pending != null || !send.Enabled || !ConfirmRepeat()) return;
        if (!Prepare(SupportTicket.Waiting)) return;
        string report = Report;
        using var operation = new CancellationTokenSource();
        pending = operation;
        RefreshActions();
        var timer = Stopwatch.StartNew();
        ReportStatus status;
        try
        {
            status = await submit(area.Text, Payload, files, operation.Token);
        }
        catch (OperationCanceledException) when (!operation.IsCancellationRequested)
        {
            SessionDiagnostics.Note($"FormSubmit · время ожидания истекло · {timer.ElapsedMilliseconds} мс");
            status = ReportStatus.Unconfirmed;
        }
        catch (Exception ex)
        {
            // A timeout can happen after acceptance. Never retry silently or launch another application.
            SessionDiagnostics.Finish("Отправка отчёта",timer.Elapsed,ex);
            status = SupportDelivery.DnsFailure(ex) ? ReportStatus.DnsFailure : ReportStatus.Unconfirmed;
        }
        finally { pending = null; }
        SessionDiagnostics.Note($"FormSubmit · {status} · {timer.ElapsedMilliseconds} мс");
        if (operation.IsCancellationRequested || IsDisposed || Disposing) return;
        confirmationPending = status is ReportStatus.Unconfirmed or ReportStatus.NeedsActivation;
        if (status == ReportStatus.Accepted) acceptedReport = report;
        RefreshActions();
        if (status == ReportStatus.Accepted)
        {
            if (!Prepare("Ждёт регистрации"))
                Notice("Сервис принял отчёт. Не удалось обновить локальный статус. Повторно отправлять не нужно.", true);
            return;
        }
        if (status == ReportStatus.DnsFailure || status == ReportStatus.TooLarge || status == ReportStatus.RateLimited)
            Prepare("Не отправлено");
        Notice(status switch
        {
            ReportStatus.NeedsActivation => "Автору нужно подтвердить форму. Отчёт может прийти после активации.",
            ReportStatus.RateLimited => "Слишком много запросов. Повторите позже или отправьте через почту.",
            ReportStatus.TooLarge => "Размер ZIP превышает 10 МБ. Уберите часть вложений и повторите отправку.",
            ReportStatus.DnsFailure => "Не удалось подключиться к FormSubmit или прокси. Письмо не отправлено. Проверьте сеть.",
            _ => SupportTicket.Waiting + ". Письмо могло дойти. Проверьте «Мои обращения» перед повторной отправкой."
        }, status != ReportStatus.Unconfirmed);
    }

    private void Compose()
    {
        if (!ConfirmRepeat()) return;
        if (files.Length != 0 && !ContentDialog.Ask(this, "Вложения в почтовом приложении",
            "В черновик попадёт только текст. Прикрепите файлы вручную перед отправкой. Для отправки с вложениями из программы нажмите «Отмена», затем «Отправить».",
            "Открыть черновик")) return;
        try
        {
            if (!Prepare("Черновик в почте")) return;
            string uri = SupportMail.Draft(area.Text, MailBody);
            // Some Windows mail handlers silently truncate long links.
            bool paste = uri.Length > 1900;
            if (paste)
            {
                if (!ContentDialog.Ask(this, "Длинный отчёт",
                    "Скопировать текст в буфер обмена и открыть письмо? Вставьте текст в письмо сочетанием Ctrl + V.",
                    "Скопировать и открыть") || !SupportMail.Copy(this, MailBody)) return;
                uri = SupportMail.Draft(area.Text, null);
            }
            launch(uri);
            Notice(paste ? "Вставьте текст отчёта в письмо сочетанием Ctrl + V." :
                "Завершите отправку в почте. Номер появится в «Моих обращениях» после регистрации.");
        }
        catch (Exception)
        {
            Notice("Не удалось открыть почту. Скопируйте адрес и текст отчёта в письмо вручную.", true);
        }
    }
}
