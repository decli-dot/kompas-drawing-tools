using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class TicketDialog : Form
{
    private readonly TicketStore store = TicketStore.Current;
    private readonly TicketClient client;
    private readonly UpdateSession updates;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ListBox list = new()
    {
        Name = "ticketList", AccessibleName = "Мои обращения", Dock = DockStyle.Fill, Margin = Padding.Empty,
        BorderStyle = BorderStyle.None, BackColor = Canvas, ForeColor = Ink, IntegralHeight = false,
        DrawMode = DrawMode.OwnerDrawFixed
    };
    private readonly Label title = Caption("", Section);
    private readonly Label details = Caption("", Small, Muted);
    private readonly Label phase = Caption("", Strong);
    private readonly Label next = Caption("", Body);
    private readonly Label footer = Caption("", Small, Muted);
    private readonly Panel timeline = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "Этапы обращения" };
    private readonly TextBox text = Readable("Исходный отчёт", Surface);
    private readonly TextBox reply = Readable("Ответ разработчика", Canvas);
    private readonly CommandButton refresh = new("Обновить все") { Icon = Symbol.Refresh, IconColor = Blue, Name = "checkTickets" };
    private readonly CommandButton update = new("Обновить программу", style: CommandStyle.Accent) { Icon = Symbol.Download };
    private readonly CommandButton follow = new("Дополнить отчёт") { Icon = Symbol.Pen, Name = "addToReport" };
    private readonly ToolTip tips = new();
    private SupportTicket? Selected => list.SelectedItem as SupportTicket;

    private static TextBox Readable(string name, Color back) => new()
    {
        AccessibleName = name, BackColor = back, ForeColor = Ink, Font = Body, ReadOnly = true,
        Multiline = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 6), TabStop = true
    };

    internal IssueDialog.Draft? PendingDraft { get; private set; }

    internal TicketDialog(SupportPage context, Func<AssemblyAnalysis>? analyze, UpdateSession updates,
        TicketClient? service = null, bool canNavigate = false)
    {
        this.updates = updates;
        client = service ?? TicketClient.Shared;
        Configure(this, "Мои обращения", new Size(960, 603), new Size(792, 532));
        ShowInTaskbar = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        var grid = Grid(1, 4);
        Rows(grid, 56, 32, 0, 56);
        Controls.Add(grid);
        var header = Grid(3, 1);
        header.Padding = new Padding(18, 0, 18, 0);
        header.BackColor = Surface;
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var add = new CommandButton("Сообщить об ошибке…", style: CommandStyle.Accent)
            { Icon = Symbol.Bug, Name = "newTicket", Margin = new Padding(12,0,0,0) };
        header.Controls.Add(Caption("Мои обращения", Section), 0, 0);
        header.Controls.Add(refresh, 1, 0);
        header.Controls.Add(add, 2, 0);
        grid.Controls.Add(header, 0, 0);
        var disclosure = Caption("Ответы проверяются вручную. Google получает ключи всех обращений без текста и вложений.", Small, Muted);
        tips.SetToolTip(refresh, "Запросить ответы через Google по ключам всех обращений на этом компьютере.");
        disclosure.BackColor = Surface;
        disclosure.Padding = new Padding(18, 0, 18, 4);
        grid.Controls.Add(disclosure, 0, 1);
        var body = Grid(2, 1);
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 67));
        body.BackColor = Border;
        body.Padding = new Padding(0, 1, 0, 1);
        list.Margin = new Padding(0, 0, 1, 0);
        list.DrawItem += DrawTicket;
        list.SelectedIndexChanged += (_, _) => ShowTicket();
        list.DpiChangedAfterParent += (_, _) => list.ItemHeight = Math.Min(255, list.Dp(92));
        body.Controls.Add(list, 0, 0);
        var panel = Grid(1, 9);
        panel.BackColor = Surface;
        panel.Padding = new Padding(19, 10, 19, 12);
        foreach (int h in new[] { 26, 38, 26, -54, 59, 26, -46, 44, 41 })
            panel.RowStyles.Add(new RowStyle(h < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(h)));
        panel.Controls.Add(phase, 0, 0);
        panel.Controls.Add(title, 0, 1);
        panel.Controls.Add(details, 0, 2);
        panel.Controls.Add(text, 0, 3);
        timeline.Paint += DrawSteps;
        panel.Controls.Add(timeline, 0, 4);
        var answer = Caption("Ответ разработчика", Strong);
        answer.BackColor = Canvas;
        var box = new Panel { Padding = new Padding(10, 4, 8, 5), BackColor = Canvas, Dock = DockStyle.Fill, Margin = Padding.Empty };
        answer.Padding = new Padding(10, 2, 0, 0);
        box.Controls.Add(reply);
        panel.Controls.Add(answer, 0, 5);
        panel.Controls.Add(box, 0, 6);
        panel.Controls.Add(next, 0, 7);
        var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill,
            Margin = Padding.Empty, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        update.Margin = new Padding(10, 0, 0, 0);
        actions.Controls.Add(update);
        actions.Controls.Add(follow);
        panel.Controls.Add(actions, 0, 8);
        body.Controls.Add(panel, 1, 0);
        grid.Controls.Add(body, 0, 2);
        var bottom = Grid(2, 1);
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Padding = new Padding(16, 0, 16, 0);
        var close = new CommandButton("Закрыть") { DialogResult = DialogResult.Cancel };
        bottom.Controls.Add(footer, 0, 0);
        bottom.Controls.Add(close, 1, 0);
        grid.Controls.Add(bottom, 0, 3);
        CancelButton = close;

        void Compose(SupportTicket? old)
        {
            using var form = new IssueDialog(context, analysis: analyze, parentTicket: old, canNavigate: canNavigate);
            form.ShowDialog(this);
            if (form.Suspended != null)
            {
                PendingDraft = form.Suspended;
                DialogResult = DialogResult.Retry;
                return;
            }
            Reload(form.TicketHash ?? Selected?.Hash);
        }
        add.Click += (_, _) => Compose(null);
        follow.Click += (_, _) => { if (Selected != null) Compose(Selected); };
        update.Click += async (_, _) =>
        {
            if (updates.Ready)
            {
                if (updates.RefreshSource()) DialogResult = DialogResult.OK;
            }
            else if (!updates.Busy) await updates.CheckAsync(this);
        };
        refresh.Click += async (_, _) => await RefreshTickets();
        updates.Changed += ShowUpdate;
        Shown += (_, _) =>
        {
            list.ItemHeight = Math.Min(255, list.Dp(92));
            Reload(null);
        };
        Disposed += Release;
        void Release(object? sender, EventArgs args)
        {
            Disposed -= Release;
            lifetime.Cancel();
            lifetime.Dispose();
            tips.Dispose();
            updates.Changed -= ShowUpdate;
        }
    }

    private void Reload(string? hash)
    {
        var rows = store.All();
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var item in rows) list.Items.Add(item);
            if (rows.Count > 0)
            {
                int index = rows.FindIndex(i => i.Hash == hash);
                if (index < 0) index = rows.FindIndex(i => i.Unread);
                list.SelectedIndex = Math.Max(0, index);
            }
        }
        finally { list.EndUpdate(); }
        ShowTicket();
        refresh.Enabled = rows.Count != 0 && client.Configured && !checking;
        Notice(store.Unavailable > 0 ? $"Не удалось прочитать записей — {store.Unavailable}. Сохранённые файлы оставлены на месте." :
            !client.Configured ? "История на этом компьютере. Сервис статусов пока не подключён." :
            "Только обращения этого пользователя Windows на этом компьютере.", store.Unavailable > 0);
    }

    private bool checking;
    private void Notice(string value, bool error = false)
    {
        footer.ForeColor = error ? Error : Muted;
        SetLiveText(footer, value, error);
    }
    private async Task RefreshTickets()
    {
        if (checking) return;
        refresh.Enabled = false;
        checking = true;
        Notice("Проверяем статусы обращений…");
        try
        {
            await store.RefreshAsync(client, lifetime.Token);
            if (IsDisposed || Disposing) return;
            Reload(Selected?.Hash);
            if (store.Unavailable == 0) Notice($"Проверено в {DateTime.Now:HH:mm}. Письма регистрируются при разборе почты.");
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            SessionDiagnostics.Note($"Статусы обращений · {ex.GetType().Name} · 0x{ex.HResult:X8}");
            Notice("Не удалось проверить статусы. Показаны сохранённые данные. Повторите позже.", true);
        }
        finally
        {
            checking = false;
            if (!IsDisposed) refresh.Enabled = client.Configured && list.Items.Count > 0;
        }
    }

    private static Color ToneFor(string stage) => stage switch
    {
        "Выпущено" => Positive, "Исправлено" => Violet, "В работе" => Blue,
        "Нужны данные" or SupportTicket.Waiting => Warning, "Не отправлено" => Error, _ => Muted
    };

    private void ShowTicket()
    {
        var row = Selected;
        if (row?.Unread == true)
        {
            try { store.MarkRead(row); }
            catch (Exception) { Notice("Не удалось отметить ответ прочитанным.", true); }
            list.Invalidate();
        }
        title.Text = row?.Subject ?? "Здесь появятся ваши отчёты";
        tips.SetToolTip(title, title.Text);
        phase.Text = row == null ? "" : row.Caption + "   ·   " + row.Stage;
        phase.ForeColor = ToneFor(row?.Stage ?? "");
        details.Text = row == null ? "" : $"{row.Area}   ·   {row.Created.ToLocalTime():dd.MM.yyyy HH:mm}   ·   v{row.Source}";
        text.Text = row?.Description ?? "Нажмите «Сообщить об ошибке…», чтобы описать проблему и приложить диагностику.";
        reply.Text = !string.IsNullOrEmpty(row?.Answer) ? row!.Answer : "Ответов пока нет.";
        reply.ForeColor = string.IsNullOrEmpty(row?.Answer) ? Muted : Ink;
        timeline.Invalidate();
        follow.Visible = row != null;
        follow.Text = row?.Status == "Нужны данные" ? "Ответить разработчику" :
            row?.Status == "Выпущено" && !row.NeedsUpdate ? "Проблема осталась" : "Дополнить отчёт";
        follow.Style = row?.Status == "Нужны данные" ? CommandStyle.Accent : CommandStyle.Standard;
        ShowUpdate();
    }

    private void ShowUpdate()
    {
        var row = Selected;
        update.Visible = row?.NeedsUpdate == true;
        bool ready = row != null && updates.Ready && updates.Available >= Version.Parse(row.Release == "" ? "0.0.0" : row.Release);
        update.Enabled = !updates.Busy && (!updates.Ready || ready);
        update.Text = ready ? "Установить " + updates.Available!.ToString(3) : "Проверить обновления";
        next.ForeColor = row?.Status == "Выпущено" ? Positive : Muted;
        next.Text = row == null ? "" : row.Status switch
        {
            "Выпущено" when !row.NeedsUpdate => "Исправление установлено с версией " + row.Release + " или новее.",
            "Выпущено" when updates.Busy || updates.Error => updates.Status,
            "Выпущено" => "Исправлено в версии " + row.Release + ". Установлена " + SupportMail.Version + ".",
            "Исправлено" => "Исправление готово и ждёт выпуска.",
            "Нужны данные" => "Для проверки нужны дополнительные сведения.",
            "" when row.Delivery == "Черновик в почте" || row.Delivery == "Текст скопирован" => "Завершите отправку письма. Сохраните строки KDT в тексте.",
            "" when row.Delivery == "Не отправлено" => "Отправьте описание повторно через «Дополнить отчёт».",
            "" when row.Delivery == "Ждёт регистрации" => "Сервис принял отчёт. Номер появится после регистрации письма.",
            "" when row.Stage == SupportTicket.Waiting => "Письмо могло дойти. Дождитесь регистрации, прежде чем отправлять его повторно.",
            "" => "Номер присвоят после получения и регистрации письма.",
            _ => "При изменении статуса здесь появится новая информация."
        };
    }

    private void DrawTicket(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= list.Items.Count) return;
        var item = (SupportTicket)list.Items[e.Index];
        bool active = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(active ? SelectedRow : Canvas);
        using var line = new SolidBrush(active ? Blue : Border);
        var r = e.Bounds;
        e.Graphics.FillRectangle(fill, r);
        e.Graphics.FillRectangle(line, r.Left, r.Bottom - 1, r.Width, 1);
        if (active) e.Graphics.FillRectangle(line, r.Left, r.Top, this.Dp(3), r.Height);
        void Draw(string s, int offset, Font f, Color color) =>
            TextRenderer.DrawText(e.Graphics, s, this.UiFont(f), new Rectangle(r.Left + this.Dp(15), r.Top + this.Dp(offset),
                r.Width - this.Dp(23), this.Dp(23)), active && SystemInformation.HighContrast ? SelectedInk : color,
                TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        Draw((item.Unread ? "●  " : "") + item.Caption + "     " + item.Created.ToLocalTime().ToString("dd.MM"), 8, Small, active ? Blue : Muted);
        Draw(item.Subject, 33, Strong, active ? SelectedInk : Ink);
        Draw(item.Stage, 59, Small, ToneFor(item.Stage));
        e.DrawFocusRectangle();
    }

    private void DrawSteps(object? sender, PaintEventArgs e)
    {
        var row = Selected;
        if (row == null) return;
        bool need = row.Status == "Нужны данные";
        string[] names = { "Получено", need ? "Нужны данные" : "В работе", "Исправлено", "Выпущено" };
        int position = Array.IndexOf(names, row.Status);
        var color = ToneFor(row.Status);
        int width = timeline.ClientSize.Width / 4, y = this.Dp(15), radius = this.Dp(9);
        using var on = new SolidBrush(color);
        using var off = new SolidBrush(Subtle);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        for (int i = 0; i < 4; i++)
        {
            int x = width * i + width / 2;
            if (i != 3) e.Graphics.FillRectangle(i < position ? on : off, x + radius, y - 1, width - radius * 2, this.Dp(2));
            var ball = new Rectangle(x - radius, y - radius, radius * 2, radius * 2);
            e.Graphics.FillEllipse(i <= position ? on : off, ball);
            TextRenderer.DrawText(e.Graphics, (i + 1).ToString(), this.UiFont(Small), ball, i <= position ? Surface : Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(e.Graphics, names[i], this.UiFont(Small), new Rectangle(i * width, y + radius + 3, width, this.Dp(30)),
                i == position ? color : Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }
    }
}
