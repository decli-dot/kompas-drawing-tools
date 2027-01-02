using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckSupportFlow()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KdtFlow-" + Guid.NewGuid().ToString("N"))).FullName;
        var original = TicketStore.Current;
        TicketStore.Current = new TicketStore(dir);
        try
        {
            // A real WinForms message loop keeps both asynchronous refreshes on
            // the UI thread without disposing the runner's shared dispatcher.
            using var host = TestWindow(1, 1);
            Exception? failure = null;
            host.Shown += (_, _) =>
            {
                try
                {
                    CheckPrivateDraft(dir);
                    CheckLocalTicketCopy(dir);
                    CheckMailDraft(dir);
                    CheckTransferAvailability(dir);
                    CheckSupportLabelsAndHelp();
                }
                catch (Exception ex) { failure = ex; }
                finally { host.Close(); }
            };
            host.ShowDialog();
            if (failure != null) throw new InvalidOperationException("Support flow failed", failure);
        }
        finally
        {
            TicketStore.Current = original;
            foreach (var file in Directory.GetFiles(dir)) File.Delete(file);
            Directory.Delete(dir);
        }
        Console.WriteLine("PASS: private diagnostics, local copy and history, attachment previews, draft, transfer, recovery and F1.");
    }

    private static void WaitForSupport(Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed < TimeSpan.FromSeconds(8)) { Application.DoEvents(); Thread.Sleep(5); }
        Check(done(), "Support UI timeout");
    }

    private static Button SupportButton(Control form, string name) =>
        Descendants(form).OfType<Button>().Single(b => b.Name == name || b.Text == name);

    private static void CheckPrivateDraft(string dir)
    {
        var tree = new AssemblyComposition();
        var root = tree.Add(new ComponentRow { Kind = ComponentKind.Product, Name = "Тестовый   узел",
            Marking = "ZXX.000", FileName = Path.Combine(dir, "Проект777.a3d") });
        var part = tree.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "Фланец777",
            Marking = "ZXX.001", FileName = Path.Combine(dir, "Деталь777.m3d"), NoDrawing = true,
            FileTime = DateTime.UtcNow, Problem = "Сбой в Фланец777, ZXX.001" }, root);
        const string identities = "Тестовый узел, ZXX.000, ZXX.001, Фланец777, Проект777.a3d и Деталь777";
        const string variants = "Тестовый  узел, Тестовый\tузел, Тестовый\u00a0узел";
        string local=Path.Combine(dir,"Каталог777","Фланец777.dxf");
        var recovery=new ExportResult();
        recovery.RequireRecovery(local,null,new UserInputException("Проверьте файл "+local));
        Check(recovery.Recovery.Single().Location==local && recovery.Details.Contains(local),
            "Local recovery retains the destination");
        SessionDiagnostics.Finish("Выгрузка",TimeSpan.Zero,new IOException("Локальная ошибка "+local));
        void NoNames(string text) => Check(!new[] { "ZXX", "Тестовый", "Фланец777", "Проект777", "Деталь777", "Каталог777", dir }
            .Any(s => text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0), "A previous product identity escaped redaction");
        AssemblyAnalysis Failed(AssemblyComposition? data) => new(data, new[] { identities },
            new[] { (part.Item, identities) }, Array.Empty<(ComponentRow, ReviewIssue)>(),
            new Dictionary<ComponentRow,ReviewIssue[]>(), new Dictionary<ComponentRow,ExportResult>{{part.Item,recovery}},
            _ => ExportOptions.None, identities, previousOnly: true);
        var previous = Failed(tree);
        NoNames(previous.Text);
        NoNames(Failed(null).Text);
        Check(previous.Text.Contains("предыдущий состав") && previous.Text.Contains("[поз.") &&
            previous.Assembly == null && previous.Scope == null && !previous.CanSelectComponents &&
            previous.Models.Count == 0 && previous.Issues.Count == 0, "Previous models disabled, sanitized evidence retained");
        var cleaner = new SupportText();
        cleaner.Include(previous);
        string edited = cleaner.Clean(previous.Text + "\r\n" + identities + "\r\n" + variants);
        NoNames(edited);
        var earlier=SupportTicket.Create("Тест","Прежняя тема · "+variants,identities);
        var supplement=earlier.Envelope(Guid.NewGuid().ToString("N"),edited,true,cleaner.Clean(earlier.Subject));
        NoNames(supplement);
        Check(supplement.Contains("Прежняя тема") && supplement.Contains(earlier.Hash) &&
            earlier.Subject.Contains("Тестовый"),"Supplement uses the reviewed title and preserves the original ticket");
        string pdf = Path.Combine(dir, "example.pdf");
        File.WriteAllText(pdf, "Selected version");
        var files = ReportAttachment.WithAnalysis(ReportAttachment.Add(Array.Empty<ReportAttachment>(), new[] { pdf }), edited);
        NoNames(Encoding.UTF8.GetString(files[1].Bytes));
        Check(files[0].Handling == "Исходник" && files[1].Handling == "Текст после очистки", "Attachment provenance");
        string sameName = Path.Combine(dir, files[1].Name);
        File.WriteAllText(sameName, "Unprocessed");
        Check(ReportAttachment.Add(Array.Empty<ReportAttachment>(), new[] { sameName })[0].Handling == "Исходник",
            "A matching filename cannot impersonate cleaned text");
        foreach (bool mail in new[] { false, true })
        {
            using var preview = IssueDialog.AttachmentPreview(files, mail);
            var text = string.Join("\n", Descendants(preview).OfType<TextBox>().Select(c => c.Text));
            Check(files.All(f => text.Contains(f.Description)) && text.Contains("вручную") && text.Contains(SupportMail.Address) &&
                preview.AcceptButton == preview.CancelButton, "Local review, recipient, safe default and manual ZIP");
        }
        File.WriteAllText(pdf, "Second version");
        string path = Path.Combine(dir, ReportAttachment.BundleName);
        ReportAttachment.SaveBundle(path, files);
        using (var zip = new ZipArchive(File.OpenRead(path)))
        {
            Check(zip.Entries.Select(e => e.FullName).SequenceEqual(files.Select(f => f.Name)), "The mail ZIP matches the preview");
            using var reader = new StreamReader(zip.Entries[0].Open());
            Check(reader.ReadToEnd() == "Selected version", "Mail cannot pick up a modified original");
        }
        Reject(() => ReportAttachment.SaveBundle(path, files));
        string raw = Path.Combine(dir, "raw.a3d");
        File.WriteAllText(raw, "Synthetic model");
        Reject(() => ReportAttachment.SaveBundle(Path.Combine(dir,"unsafe.zip"),
            ReportAttachment.Add(Array.Empty<ReportAttachment>(), new[] { raw })));
        foreach (string suffix in new[]{" ","."," . "})
            Reject(() => ReportAttachment.Add(Array.Empty<ReportAttachment>(),new[]{raw+suffix}));
        Check(!File.Exists(Path.Combine(dir,"unsafe.zip")), "Raw models must never enter a mail archive");
        var entries = new[] { "A-0001.a3d", "KDT-0001.kdtmap" }.Select(name =>
            new SupportModels.Model(new FileInfo(raw), "Assembly/" + name, false)).ToArray();
        using (var preview = SupportTransferDialog.ReviewPackage(entries))
        {
            var text = string.Join("\n", Descendants(preview).OfType<TextBox>().Select(c => c.Text));
            Check(text.Contains(ReportAttachment.Reversible) && text.Contains("A-0001.a3d · " + ReportAttachment.ModelCopy) &&
                text.Contains("KDT-0001.kdtmap · " + ReportAttachment.RecoveryMap) && !text.Contains(raw) &&
                preview.AcceptButton == preview.CancelButton, "Review of the final package before transfer");
        }

        string copied = "";
        using var issue = new IssueDialog(SupportPage.Drawing, analysis: () => previous, canNavigate: true,
            copyText: value => { copied = value; return true; }) { Opacity = 0, ShowInTaskbar = false };
        issue.Show();
        var area = Descendants(issue).OfType<ComboBox>().Single();
        area.SelectedItem = AssemblyPage.PageTitle;
        Check(!SupportButton(issue, "transferProblems").Enabled && SupportButton(issue, "openTechnology").Visible &&
            Descendants(issue).Any(c => c.Visible && c.Text.Contains("нужен состав")), "Area selection cannot unlock stale components");
        Descendants(issue).OfType<TextBox>().Single(t => t.Multiline).Text = "Описание " + identities + "\r\n" + variants;
        Descendants(issue).OfType<TextBox>().Single(t => t.Name == "reportSubject").Text = "Заголовок ZXX.000";
        var adding = issue.AddAttachmentsAsync(new[] { pdf });
        WaitForSupport(() => adding.IsCompleted);
        adding.GetAwaiter().GetResult();
        SupportButton(issue, "Копировать текст").PerformClick();
        NoNames(copied);
        Check(copied.Contains("Заголовок") && copied.Contains("Описание") && !copied.Contains("KDT-") &&
            issue.TicketHash == null && TicketStore.Current.All().Count == 0 && Directory.GetFiles(dir, "*.ticket").Length == 0 &&
            Descendants(issue).OfType<ListView>().Single().Items.Count == 1, "Pure copy without tracking or losing files");
        SupportButton(issue, "openTechnology").PerformClick();
        Check(issue.Suspended != null && issue.DialogResult == DialogResult.Retry, "Suspend the edited draft");
        issue.Close();
        File.WriteAllText(pdf, "Replaced after leaving the page");
        using var worker = new AssemblyWorker();
        var current = new AssemblyAnalysis(tree, worker);
        using var resumed = new IssueDialog(SupportPage.Technology, analysis: () => current, draft: issue.Suspended,
            copyText: value => { copied = value; return true; }) { Opacity = 0, ShowInTaskbar = false };
        resumed.Show();
        var list = Descendants(resumed).OfType<ListView>().Single();
        Check(SupportButton(resumed, "transferProblems").Enabled &&
            Descendants(resumed).OfType<TextBox>().Any(t => t.Text.Contains("Описание")) &&
            Descendants(resumed).OfType<TextBox>().Any(t => t.Text.Contains("Заголовок")) &&
            Descendants(resumed).OfType<ComboBox>().Single().Text == AssemblyPage.PageTitle &&
            list.Items.Count == 1 && list.Items[0].SubItems[1].Text == "Исходник",
            "Resume the draft, attachment and component selection with a new analysis");
        Descendants(resumed).OfType<TextBox>().Single(t => t.Multiline).AppendText(" " + identities);
        SupportButton(resumed, "Копировать текст").PerformClick();
        NoNames(copied);
        Check(TicketStore.Current.All().Count == 0, "Draft transitions and local copy do not register a ticket");
        using var selection = new SupportSelectionDialog(current) { Opacity = 0, ShowInTaskbar = false };
        selection.Show();
        Application.DoEvents();
        Check(Descendants(selection).OfType<ListView>().Single().Items.Count > 0, "New analysis yields selectable positions");
    }

    private static void CheckLocalTicketCopy(string dir)
    {
        var server = new TicketServer { Answer = "{\"ok\":true,\"items\":[]}" };
        using var http = new HttpClient(server);
        var fake = new TicketClient(http, "test");
        using var updates = new UpdateSession();
        TicketStore.Current = new TicketStore(dir);
        using (var empty = new TicketDialog(SupportPage.Drawing, null, updates, fake) { Opacity = 0, ShowInTaskbar = false })
        {
            empty.Show();
            Application.DoEvents();
            Check(!SupportButton(empty, "checkTickets").Enabled && server.Body == "", "No tracked copies after a restart");
        }
        var ticket = SupportTicket.Create("Тест", "Заголовок", "Текст123");
        TicketStore.Current.Record(ticket, Guid.NewGuid().ToString("N"), ticket.Description, "Ждёт регистрации", false);
        var second = SupportTicket.Create("Тест", "Ещё одно", "Текст456");
        TicketStore.Current.Record(second, Guid.NewGuid().ToString("N"), second.Description, "Ждёт регистрации", false);
        TicketStore.Current = new TicketStore(dir);
        using var history = new TicketDialog(SupportPage.Drawing, null, updates, fake) { Opacity = 0, ShowInTaskbar = false };
        history.Show();
        history.Size = history.MinimumSize;
        Application.DoEvents();
        var refresh = SupportButton(history, "checkTickets");
        Check(refresh.Enabled && refresh.Text == "Обновить все" && server.Body == "" &&
            Descendants(history).Any(c => c.Visible && c.Text.Contains("проверяются вручную") && c.Text.Contains("ключи всех обращений")),
            "History is local until explicit refresh");
        refresh.PerformClick();
        WaitForSupport(() => refresh.Enabled);
        Check(server.Body.Contains(ticket.Key) && server.Body.Contains(second.Key) && !server.Body.Contains(ticket.Description) &&
            !server.Body.Contains(second.Description) && TicketStore.Current.All().Count == 2,
            "Manual check with a simulated handler only reads tracked records");
    }

    private static void CheckMailDraft(string dir)
    {
        var store = TicketStore.Current;
        var other = SupportTicket.Create("Тест", "Отдельная заявка", "Исходный текст");
        other.Number = "KDT-91821";
        other.Status = "В работе";
        other.Unread = true;
        store.Save(other);
        int initial = store.All().Count;
        string blocked = Path.Combine(dir, "blocked-history.tmp");
        File.WriteAllText(blocked, "Not a directory");

        bool consent = false, copyWorks = false, mailWorks = false;
        int copies = 0, opens = 0;
        string copied = "", target = "", delivered = "";
        using var form = new IssueDialog(SupportPage.Drawing, compose: uri =>
        {
            opens++;
            target = uri;
            if (!mailWorks) throw new InvalidOperationException("No mail handler");
        }, deliver: (_, payload, _, _) =>
        {
            delivered = payload;
            return System.Threading.Tasks.Task.FromResult(ReportStatus.Accepted);
        }, copyText: value => { copies++; copied = value; return copyWorks; },
            confirmLongMail: () => consent) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        var text = Descendants(form).OfType<TextBox>().Single(t => t.Multiline);
        var open = SupportButton(form, "Через почту…");
        string longText = new string('Я', 2400);
        string description = longText;
        text.Text = description;
        void Unregistered()
        {
            Check(text.Text == description && form.TicketHash == null && store.All().Count == initial,
                "A cancelled or failed mail draft must keep text without entering history");
        }
        open.PerformClick();
        Unregistered();
        Check(copies == 0 && opens == 0, "No clipboard or launch without confirmation");
        consent = true;
        open.PerformClick();
        Unregistered();
        Check(copies == 1 && opens == 0, "No mail handler after failed copy");
        copyWorks = true;
        open.PerformClick();
        Unregistered();
        Check(opens == 1 && copied.EndsWith(description, StringComparison.Ordinal) &&
            Descendants(form).Any(c => c.Text.Contains("Не удалось открыть почту")), "Mail failure explained");
        string retry = copied;
        form.Size = form.MinimumSize;
        mailWorks = true;
        try
        {
            TicketStore.Current = new TicketStore(blocked);
            open.PerformClick();
            Unregistered();
            Check(opens == 2 && copied == retry && Descendants(form).Any(c =>
                c.Text.Contains("Письмо открыто") && c.Text.Contains("История не сохранена") && c.Text.Contains("Ctrl + V")),
                "The opened draft needs paste instructions even when history cannot be saved");
        }
        finally { TicketStore.Current = store; }
        open.PerformClick();
        var saved = store.All().Single(t => t.Hash == form.TicketHash);
        Check(opens == 3 && target == SupportMail.Draft(saved.Area, null) && copied == retry &&
            copied.Contains("KDT-KEY: " + saved.Hash) && copied.Contains("KDT-MSG: " + saved.LastEvent) &&
            saved.LastEvent.Length == 32 && saved.Delivery == "Черновик в почте" && saved.Description == description &&
            store.All().Count == initial + 1, "A retry must save exactly the identifiers in the prepared message");
        description = "Новая краткая заявка";
        text.Text = description;
        mailWorks = false;
        open.PerformClick();
        Check(form.TicketHash == null && text.Text == description && store.All().Count == initial + 1,
            "A failed short draft must not select the previous report");
        string attempt = Uri.UnescapeDataString(target.Split('&')[1]);
        SupportButton(form, "Отправить").PerformClick();
        var sent = store.All().Single(t => t.Hash == form.TicketHash);
        Check(sent.Hash != saved.Hash && attempt.EndsWith(delivered, StringComparison.Ordinal) &&
            delivered.Contains("KDT-KEY: " + sent.Hash) && delivered.Contains("KDT-MSG: " + sent.LastEvent) &&
            sent.Delivery == "Ждёт регистрации", "Switching from mail to direct delivery retains the prepared identifiers");
        form.Close();

        string shortMail = "";
        using var supplement = new IssueDialog(SupportPage.Drawing, parentTicket: other, compose: uri => shortMail = uri,
            copyText: _ => throw new InvalidOperationException(), confirmLongMail: () => false)
            { Opacity = 0, ShowInTaskbar = false };
        supplement.Show();
        var extra = Descendants(supplement).OfType<TextBox>().Single(t => t.Multiline);
        extra.Text = longText;
        SupportButton(supplement, "Через почту…").PerformClick();
        var untouched = store.All().Single(t => t.Hash == other.Hash);
        Check(shortMail.Length == 0 && supplement.TicketHash == null && untouched.Unread && untouched.LastEvent == "" &&
            untouched.Description == other.Description && untouched.Number == other.Number, "Cancellation must not edit a supplement");
        extra.Text = "Дополнительные сведения";
        SupportButton(supplement, "Через почту…").PerformClick();
        var updated = store.All().Single(t => t.Hash == other.Hash);
        var body = Uri.UnescapeDataString(shortMail.Split('&')[1]);
        Check(supplement.TicketHash == other.Hash && store.All().Count == initial + 2 && updated.Unread &&
            updated.Number == other.Number && updated.Description.EndsWith(extra.Text, StringComparison.Ordinal) &&
            body.Contains("KDT-KEY: " + other.Hash) && body.Contains("KDT-MSG: " + updated.LastEvent) &&
            body.Contains(other.Number), "Short mail must keep the original ticket and prepared event");
    }

    private static void CheckTransferAvailability(string dir)
    {
        string main = Path.Combine(dir, "Assembly.a3d"), part = Path.Combine(dir, "Part.m3d");
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind = ComponentKind.Product, FileName = main });
        data.Add(new ComponentRow { Kind = ComponentKind.Part, FileName = part }, root);
        using var form = new SupportTransferDialog(new AssemblyAnalysis(data)) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        form.Size = form.MinimumSize;
        var retry = SupportButton(form, "Обновить");
        var upload = SupportButton(form, "Загрузить на Filebin");
        var list = Descendants(form).OfType<SquareListView>().Single();
        void CheckState(int available, int selected)
        {
            WaitForSupport(() => retry.Enabled);
            Application.DoEvents();
            string summary = $"Найдено 2 · доступно {available} · выбрано {selected}";
            Check(Descendants(form).Any(c => c.Visible && c.Text.StartsWith(summary, StringComparison.Ordinal)) &&
                list.Items.Count == 2 && list.CheckedItems.Count == selected &&
                list.Items.Cast<ListViewItem>().Count(i => list.CanCheck!(i)) == available,
                $"Expected {summary}. Rows {list.Items.Count}, checked {list.CheckedItems.Count}. " +
                string.Join(" · ", Descendants(form).OfType<Label>().Select(l => l.Text)));
            foreach (var item in list.Items.Cast<ListViewItem>().Where(i => !list.CanCheck!(i)))
            {
                item.Selected = item.Focused = true;
                item.Checked = true;
                Check(item.Selected && item.Focused && !item.Checked && item.SubItems[2].Text.Length > 0 &&
                    item.SubItems[3].Text == "Недоступно", "Unavailable file readable but cannot be checked");
            }
        }
        CheckState(0, 0);
        Check(!upload.Enabled, "No upload when all files are missing");
        File.WriteAllText(main, "test");
        retry.PerformClick();
        CheckState(1, 0);
        list.Items[0].Checked = true;
        CheckState(1, 1);
        File.WriteAllText(part, "test");
        retry.PerformClick();
        CheckState(2, 1);
        list.Items[1].Checked = true;
        CheckState(2, 2);
        Check(upload.Enabled && form.Details == "", "Reviewing a full selection does not upload it");
    }

    private static void CheckSupportLabelsAndHelp()
    {
        foreach (var local in new[] { true, false })
        {
            using var form = new SupportRecoveryDialog(local) { Opacity = 0, ShowInTaskbar = false };
            form.Show();
            form.Size = form.MinimumSize;
            var inputs = Descendants(form).OfType<TextBox>().ToArray();
            var password = inputs.Single(t => t.UseSystemPasswordChar);
            var key = inputs.Single(t => t.AccessibleName == "Закрытый ключ");
            var map = inputs.Single(t => t.AccessibleName == "Зашифрованная таблица имён");
            var restore = SupportButton(form, "Восстановить копии");
            void LabelFor(bool export)
            {
                var label = Descendants(form).OfType<Label>().Single(t => t.Text == password.AccessibleName);
                Check(label.Visible && label.Width >= label.PreferredWidth && label.Height >= label.PreferredHeight &&
                    label.Text.Contains(export ? "для экспорта" : "обязателен для восстановления") &&
                    SupportButton(form, "Экспорт ключа…").Visible == export, "Visible, accessible password purpose by mode");
            }
            LabelFor(local);
            map.Text = "sample.kdtmap";
            Check(restore.Enabled == local, "The current user can restore without an export password");
            password.Text = "sample";
            key.Text = "sample.kdtkey";
            LabelFor(false);
            Check(!restore.Enabled && password.TextLength == 0, "Selecting a file clears the export password");
            password.Text = "sample";
            Check(restore.Enabled, "A file needs its own password");
            if (!local) continue;
            SupportButton(form, "Текущий ключ").PerformClick();
            LabelFor(true);
            Check(password.TextLength == 0 && restore.Enabled, "Return to local key without retaining the old password");
        }
        foreach (var (page, source, command, result) in new[] {
            (SupportPage.Drawing, "CDW", "Обновить", "Применить к чертежу"),
            (SupportPage.Technology, "M3D", "Из открытого документа", "Проверка детали"),
            (SupportPage.Package, "A3D", "Из активной сборки", "выбранной папке") })
        {
            using var about = new AboutDialog(page) { Opacity = 0, ShowInTaskbar = false };
            about.Show();
            Application.DoEvents();
            var card = Descendants(about).Single(c => c.Name == "quickStart");
            var steps = Descendants(card).OfType<Label>().ToArray();
            Check(steps.Length == 4 && steps.Any(l => l.Text.Contains("Как начать")) &&
                new[] { source, command, result }.All(s => steps.Any(l => l.Text.Contains(s))) &&
                SupportButton(about, "reportIssue").Visible && SupportButton(about, "myReports").Visible &&
                SupportButton(about, "updates").Visible, "F1 context and existing support commands");
            foreach (var step in steps)
                Check(step.Visible && step.Width >= step.PreferredWidth && step.Height >= step.PreferredHeight,
                    $"Clipped F1 step {step.Text} · actual {step.Size}, preferred {step.PreferredSize}");
        }
    }
}
