using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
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
            ContentDialog.Fail(owner, "Не удалось скопировать", ex);
            return false;
        }
    }
}

internal enum SupportPage { Drawing, Technology, Package }

internal sealed class AboutDialog : Form
{
    internal IssueDialog.Draft? PendingDraft { get; private set; }

    internal AboutDialog(SupportPage context, Func<AssemblyAnalysis>? analysis=null, UpdateSession? updates=null,
        bool canNavigate=false, IssueDialog.Draft? draft=null)
    {
        PendingDraft = draft;
        bool owner = System.IO.File.Exists(SupportOwner.LocalKey);
        int height=owner ? 578 : 532;
        Configure(this, "О программе", new Size(612, height), new Size(618, 510));
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        // On short desktops the header contains an action. Scroll the cards
        // instead of collapsing the only row with a relative height.
        var viewport=new Panel { Dock=DockStyle.Fill, AutoScroll=true, Margin=Padding.Empty };
        ThemeScrollBar(viewport);
        var body = Grid(1, 5);
        body.Dock=DockStyle.Top;
        body.Height=height-58;
        Rows(body, 0, 132, 136, 94, owner ? 46 : 0);
        body.RowStyles[4] = new RowStyle(SizeType.Absolute, owner ? 46 : 0);
        viewport.Controls.Add(body);
        Controls.Add(viewport);
        body.Controls.Add(AboutArtwork.Header(), 0, 0);
        body.Controls.Add(QuickStart(context), 0, 1);

        if (updates == null)
        {
            updates = new UpdateSession();
            Disposed += (_, _) => updates.Dispose();
        }
        body.Controls.Add(UpdatePanel(updates), 0, 2);
        body.Controls.Add(ContactPanel(), 0, 3);

        var footer = Grid(3, 1);
        footer.Padding = new Padding(14, 0, 22, 4);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        FixedLastColumn(footer, 98);
        const string newReport = "Сообщить об ошибке…";
        var report = new CommandButton(draft == null ? newReport : "Продолжить обращение…", style: CommandStyle.Quiet)
        {
            Icon = Symbol.Bug, IconColor = Blue, Anchor = AnchorStyles.Left, Name = "reportIssue"
        };
        report.Click += (_, _) =>
        {
            using var dialog = new IssueDialog(context, analysis: analysis, canNavigate: canNavigate, draft: PendingDraft);
            dialog.ShowDialog(this);
            PendingDraft = dialog.Suspended;
            if (PendingDraft != null) DialogResult = DialogResult.Retry;
            else report.Text = newReport;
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
            using var dialog = new TicketDialog(context, analysis, updates, canNavigate: canNavigate && PendingDraft == null);
            if (dialog.ShowDialog(this) == DialogResult.OK && updates.Ready) DialogResult = DialogResult.OK;
            if (dialog.PendingDraft != null)
            {
                PendingDraft = dialog.PendingDraft;
                DialogResult = DialogResult.Retry;
            }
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
            body.Controls.Add(recover, 0, 4);
        }
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyData != (Keys.Control | Keys.Shift | Keys.R)) return;
            e.SuppressKeyPress = true;
            Recover();
        };
        footer.Dock=DockStyle.Bottom;
        footer.Height=58;
        footer.TabIndex=1;
        Controls.Add(footer);
        CancelButton = close;
    }

    private static Control QuickStart(SupportPage context)
    {
        var (section, source, command, result) = context switch
        {
            SupportPage.Technology => (AssemblyPage.PageTitle,
                "Откройте в КОМПАСе сборку A3D или деталь M3D.",
                "«Из открытого документа», затем «Проверить» → «Проверить изделие».",
                "Смотрите столбец «Проверка детали» в таблице состава."),
            SupportPage.Package => ("Сборка и КД",
                "Откройте сборку A3D в КОМПАСе.",
                "Нажмите «Из активной сборки» и укажите папку для копии.",
                "Нажмите «Создать копию…». Проверьте файлы в выбранной папке."),
            _ => ("Заполнение чертежа",
                "Откройте чертёж CDW в КОМПАСе.",
                "Нажмите «Обновить» и выберите поля для заполнения.",
                "Нажмите «Применить к чертежу». Проверьте и сохраните его в КОМПАСе.")
        };
        var card = new SurfacePanel(Surface, 10)
        {
            Dock = DockStyle.Fill, Margin = new Padding(22, 10, 22, 0), Padding = new Padding(16, 6, 16, 6),
            Name = "quickStart"
        };
        var grid = Grid(1, 4);
        Rows(grid, 32, 26, 26, 0);
        grid.Controls.Add(DialogLayout.Heading("Как начать · " + section, Symbol.Info, Blue), 0, 0);
        grid.Controls.Add(Caption("1. " + source, Body), 0, 1);
        grid.Controls.Add(Caption("2. " + command, Body), 0, 2);
        grid.Controls.Add(Caption("3. " + result, Body), 0, 3);
        card.Controls.Add(grid);
        return card;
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
        var notes = new CommandButton("Что нового",style:CommandStyle.Quiet)
        {
            Icon=Symbol.List, IconColor=Blue, Name="releaseNotes", Visible=false
        };
        notes.Click+=(_,_)=>ShowNotes(this,updates);
        var source = card.AddSource(notes);
        var meter = new OperationMeter { PercentOnly = true };
        card.Detail.Controls.Add(meter);

        void RefreshPanel()
        {
            bool ready = updates.Ready, busy = updates.Busy, error = updates.Error;
            notes.Visible = updates.Available!=null && updates.Notes.Length!=0;
            bool verified = ready || updates.UpToDate;
            var icon = error ? Symbol.Warning : ready ? Symbol.Download : updates.Local ? Symbol.Folder :
                updates.Percent >= 0 ? Symbol.Download : busy ? Symbol.Refresh : Symbol.Cloud;
            card.SetIcon(icon, error ? Error : verified ? Positive : Blue);
            card.Heading.Text = !updates.SourceAvailable ? "Источник недоступен" :
                ready ? "Готова версия " + updates.Available!.ToString(3) :
                updates.Local ? "Обновления организации" : "Обновления с GitHub";
            SetLiveText(source, updates.SourceDescription, !updates.SourceAvailable);
            source.AccessibleName = updates.SourceDescription;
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

        // Finishing verification while cancelling must never reinterpret
        // the same press as permission to restart.
        bool? pressedReady=null;
        action.MouseDown+=(_,e)=>{ if (e.Button==MouseButtons.Left) pressedReady=updates.Ready; };
        action.MouseUp+=(_,_)=>pressedReady=null;
        action.KeyDown+=(_,e)=>{ if (e.KeyCode==Keys.Space) pressedReady ??= updates.Ready; };
        action.KeyUp+=(_,_)=>pressedReady=null;
        action.Leave+=(_,_)=>pressedReady=null;
        action.Click += async (_, _) =>
        {
            if (pressedReady==false && updates.Ready) return;
            if (updates.Busy) updates.Cancel();
            else if (updates.Ready)
            {
                if (updates.RefreshSource()) DialogResult = DialogResult.OK;
            }
            else await updates.CheckAsync(this);
        };
        updates.Changed += RefreshPanel;
        Disposed += (_, _) => updates.Changed -= RefreshPanel;
        RefreshPanel();
        return card.Panel;
    }

    internal static void ShowNotes(Form owner,UpdateSession updates)
    {
        if (updates.Available==null) return;
        using var dialog=new ContentDialog("Что нового в версии "+updates.Available.ToString(3),
            string.IsNullOrWhiteSpace(updates.Notes) ? "К выпуску не добавлено описание." : updates.Notes,
            null,kind:NoticeKind.Information,closeText:"Назад",dialogWidth:612);
        dialog.ShowDialog(owner);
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

        internal Label AddSource(CommandButton notes)
        {
            var label = Caption("", Small, Muted);
            label.Name = "updateSource";
            grid.RowCount = 3;
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            var line=Grid(2,1);
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            line.Controls.Add(label,0,0);
            notes.Anchor=AnchorStyles.Right;
            line.Controls.Add(notes,1,0);
            grid.Controls.Add(line, 1, 2);
            grid.SetColumnSpan(line, 2);
            return label;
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
    internal string? TicketHash { get; private set; }

    internal IssueDialog(SupportPage context, Action<string>? compose = null,
        Func<string, string, ReportAttachment[], CancellationToken, Task<ReportStatus>>? deliver = null,
        Func<AssemblyAnalysis>? analysis=null, bool showAnalysis=false, SupportTicket? parentTicket=null,
        Func<string, bool>? copyText=null, bool canNavigate=false, Draft? draft=null, Func<bool>? confirmLongMail=null)
    {
        parentTicket = draft?.Parent ?? parentTicket;
        this.parentTicket = parentTicket;
        var session = analysis?.Invoke();
        canSelect = session?.CanSelectComponents == true;
        if (session?.PreviousNames != null) privateNames.Include(session);
        launch = compose ?? (uri => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose());
        submit = deliver ?? SupportDelivery.SendAsync;
        int extra = canSelect ? 0 : 48;
        Configure(this, "Сообщить об ошибке", new Size(810, 664 + extra), new Size(690, 600 + extra));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        BackColor = Surface;
        var root = Grid(1, 2);
        Rows(root, 0, 64);
        Controls.Add(root);
        var body = Grid(2, 10);
        body.Padding = new Padding(22, 14, 22, 6);
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Rows(body, 39, 29, 36, 46, extra, 36, 0, 124, 56, 44);
        body.RowStyles[4] = new RowStyle(SizeType.Absolute, extra);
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
        if (session==null) analyze.Text="Диагностика…";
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
        if (!canSelect) Wide(ComponentHint(canNavigate), 4);
        analyze.Click+=async (_,_)=>await ChooseAnalysis(session ?? new AssemblyAnalysis(), session==null);
        transfer.Click+=(_,_)=>TransferAssembly(session ?? new AssemblyAnalysis());
        components.Click+=(_,_)=>TransferComponents(session ?? new AssemblyAnalysis());
        if (showAnalysis) Shown+=(_,_)=>analyze.PerformClick();
        Wide(Caption("Что вы сделали, чего ожидали и что произошло?", Body), 5);
        Wide(message, 6);
        Wide(AttachmentPanel(), 7);
        Wide(Caption("«Отправить» передаёт отчёт и файлы FormSubmit. При сбое DNS адрес formsubmit.co ищет Google.\r\n" +
            "История на этом ПК. «Мои обращения» → «Обновить все» передаёт Google только ключи обращений.", Small, Muted), 8);
        Wide(hint, 9);
        var close = new CommandButton("Закрыть") { DialogResult = DialogResult.Cancel };
        root.Controls.Add(AboutDialog.Actions(send, open, copy, close), 0, 1);
        CancelButton = close;
        copy.Click += (_, _) =>
        {
            RedactReport();
            string local = SupportMail.BodyText(area.Text,
                (subject.TextLength == 0 ? "" : "Тема · " + subject.Text + "\r\n\r\n") + message.Text);
            if (copyText?.Invoke(local) ?? SupportMail.Copy(this, local))
                Notice("Текст скопирован без регистрации и отправки." +
                    (files.Length == 0 ? "" : " Вложения остались в списке. ZIP для почты доступен в «Просмотр…»."));
        };
        open.Click += (_, _) => Compose(confirmLongMail, copyText);
        send.Click += async (_, _) => await SendReportAsync();
        FormClosed += (_, _) => pending?.Cancel();
        Disposed += (_, _) => pending?.Cancel();
        draft?.Restore(this);
        area.SelectedIndexChanged += (_, _) => RefreshActions();
        subject.TextChanged += (_, _) => RefreshActions();
        message.TextChanged += (_, _) => RefreshActions();
        Shown += (_, _) => message.Focus();
        RefreshActions();
    }

    private string Report => subject.Text + "\r\n" + SupportMail.BodyText(area.Text, message.Text);
    private bool Awaiting => confirmationPending && lastReport == Report && sentFiles == files;
    private bool ConfirmRepeat() => !Awaiting || ContentDialog.Ask(this, "Возможна повторная отправка",
        "Письмо могло дойти. Сначала проверьте номер в «Моих обращениях». Отправить этот отчёт ещё раз?",
        "Отправить повторно");

    private (SupportTicket Ticket, string Id, string Text, string Payload) Prepare()
    {
        RedactReport();
        if (ticket == null || lastReport != Report || sentFiles != files)
        {
            confirmationPending = false;
            TicketHash = null;
            ticket = parentTicket ?? SupportTicket.Create(area.Text, subject.Text, message.Text);
            lastReport = Report;
            sentFiles = files;
            eventId = Guid.NewGuid().ToString("N");
        }
        // Keep the exact identifiers and text used in the outgoing message
        // across the mail handler, an asynchronous submit or a retry.
        return (ticket, eventId, message.Text, ticket.Envelope(eventId, message.Text, parentTicket != null, subject.Text));
    }

    private bool Record((SupportTicket Ticket, string Id, string Text, string Payload) entry,
        string delivery, string? warning = null)
    {
        try
        {
            TicketStore.Current.Record(entry.Ticket, entry.Id, entry.Text, delivery, parentTicket != null);
            // History must never select an unrelated unread reply on return
            // if a mail draft was cancelled or could not be saved.
            TicketHash = entry.Ticket.Hash;
            return true;
        }
        catch (Exception ex)
        {
            SessionDiagnostics.Note($"История обращений · {ex.GetType().Name} · 0x{ex.HResult:X8}");
            Notice(warning ?? $"Не удалось сохранить ключ обращения (0x{ex.HResult:X8}). Проверьте доступ к папке приложения.", true);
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
        transfer.Enabled = !busy && !message.Text.Contains("https://filebin.net/");
        components.Enabled = transfer.Enabled && canSelect;
        if (navigate != null) navigate.Enabled = !busy;
        analyze.Enabled = attach.Enabled = fileList.Enabled = !busy;
        inspect.Enabled = !busy && files.Length!=0;
        remove.Enabled = !busy && fileList.SelectedIndices.Count > 0;
        copy.Enabled = !busy && !string.IsNullOrWhiteSpace(message.Text);
        send.Enabled = open.Enabled = copy.Enabled && !busy && !accepted;
        Notice(readingFiles ? "Проверяем вложения и готовим копии моделей…" : busy ? SupportTicket.Waiting + "… До 90 секунд." :
            accepted ? "Сервис принял отчёт. Статус и номер после регистрации — в «Моих обращениях»." :
            Awaiting ? SupportTicket.Waiting + ". Проверьте «Мои обращения» перед повторной отправкой." :
            files.Any(f => f.ModelGroup != null) ? ReportAttachment.Reversible + " ZIP для почты прикрепите вручную." :
            ReportAttachment.NeedsZip(files) ? $"«Отправить» соберёт файлы в {ReportAttachment.BundleName}. «Исходник» передаётся без изменений." :
            files.Length > 0 ? "«Исходник» передаётся без изменений. Для почты сохраните ZIP и прикрепите его вручную." :
            "«Отправить» работает прямо здесь. «Через почту…» открывает письмо в вашем приложении.");
    }

    private async Task SendReportAsync()
    {
        if (pending != null || !send.Enabled || !ConfirmRepeat()) return;
        var entry = Prepare();
        if (!Record(entry, SupportTicket.Waiting)) return;
        string report = Report;
        using var operation = new CancellationTokenSource();
        pending = operation;
        RefreshActions();
        var timer = Stopwatch.StartNew();
        ReportStatus status;
        try
        {
            status = await submit(area.Text, entry.Payload, files, operation.Token);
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
            if (!Record(entry, "Ждёт регистрации"))
                Notice("Сервис принял отчёт. Не удалось обновить локальный статус. Повторно отправлять не нужно.", true);
            return;
        }
        if (status == ReportStatus.DnsFailure || status == ReportStatus.TooLarge || status == ReportStatus.RateLimited)
            Record(entry, "Не отправлено");
        Notice(status switch
        {
            ReportStatus.NeedsActivation => "Автору нужно подтвердить форму. Отчёт может прийти после активации.",
            ReportStatus.RateLimited => "Слишком много запросов. Повторите позже или отправьте через почту.",
            ReportStatus.TooLarge => "Размер ZIP превышает 10 МБ. Уберите часть вложений и повторите отправку.",
            ReportStatus.DnsFailure => "Не удалось подключиться к FormSubmit или прокси. Письмо не отправлено. Проверьте сеть.",
            _ => SupportTicket.Waiting + ". Письмо могло дойти. Проверьте «Мои обращения» перед повторной отправкой."
        }, status != ReportStatus.Unconfirmed);
    }

    private void Compose(Func<bool>? confirmLongMail, Func<string, bool>? copyText)
    {
        if (!ConfirmRepeat()) return;
        string? bundle = files.Length == 0 ? "" : ReviewAttachments(true);
        if (bundle == null) return;

        var entry = Prepare();
        string body = SupportMail.BodyText(area.Text, entry.Payload);
        // Skip encoding very long text. Some Windows handlers truncate links
        // and .NET Framework also limits the length of EscapeDataString input.
        string? uri = body.Length > 1900 ? null : SupportMail.Draft(area.Text, body);
        bool paste = uri == null || uri.Length > 1900;
        if (paste)
        {
            if (!(confirmLongMail?.Invoke() ?? ContentDialog.Ask(this, "Длинный отчёт",
                "Скопировать текст в буфер обмена и открыть письмо? Вставьте текст в письмо сочетанием Ctrl + V.",
                "Скопировать и открыть"))) return;
            if (!(copyText?.Invoke(body) ?? SupportMail.Copy(this, body))) return;
            uri = SupportMail.Draft(area.Text, null);
        }
        try { launch(uri!); }
        catch (Exception)
        {
            Notice("Не удалось открыть почту. Текст остался в форме. Проверьте почтовое приложение и повторите попытку.", true);
            return;
        }
        string insert = paste ? "Вставьте текст через Ctrl + V. " : "";
        string warning = "Письмо открыто. История не сохранена, статус может быть недоступен. " +
            insert + (bundle != "" ? "Прикрепите ZIP вручную." : "");
        if (!Record(entry, "Черновик в почте", warning)) return;
        Notice(insert + (bundle != "" ? "Прикрепите " + bundle + " вручную и отправьте письмо." :
            "Завершите отправку в почте. Номер появится в «Моих обращениях» после регистрации."));
    }
}
