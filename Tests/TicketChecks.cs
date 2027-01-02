using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    // Explicit smoke test only. No email, real ticket keys, or production history.
    // The operator controls a temporary row outside the native Google table.
    private static void CheckLiveTicket()
    {
        var store = TicketStore.Current;
        var client = TicketClient.Shared;
        Check(client.Configured && store.All().Count == 0, "Expected a configured service and isolated store");
        var probe = SupportTicket.Create("Тест", "Проверка синхронизации", "Локальный текст");
        store.Record(probe, Guid.NewGuid().ToString("N"), probe.Description, "Ждёт регистрации", false);
        void Pause(string message)
        {
            Console.WriteLine(message + " Press Enter to continue.");
            Check(Console.ReadLine() != null, "Interactive input required");
        }
        Check(client.ReadAsync(new[] { probe }, default).GetAwaiter().GetResult().Length == 0, "Unknown key");
        Console.WriteLine("PASS: unknown key. Test hash: " + probe.Hash);
        Pause("Set A=KDT-0000, E=В работе, G=Проверка №1 and K=test hash.");
        var copy = new SupportTicket { Key = probe.Hash };
        var rows = client.ReadAsync(new[] { probe, copy }, default).GetAwaiter().GetResult();
        Check(rows.Length == 1 && rows[0].Hash == probe.Hash && rows[0].Number == "KDT-0000" &&
            rows[0].State == "В работе" && rows[0].Answer == "Проверка №1" && rows[0].Version == "",
            "Expected a single result for the real key, none for the verifier");
        Console.WriteLine("PASS: number, status, UTF-8 answer and access isolation.");
        using var session = new UpdateSession();
        using var view = new TicketDialog(SupportPage.Technology, null, session) { Opacity = 0, ShowInTaskbar = false };
        view.Show();
        var refresh = Descendants(view).OfType<CommandButton>().Single(b => b.Name == "checkTickets");
        var reply = Descendants(view).OfType<TextBox>().Single(t => t.AccessibleName == "Ответ разработчика");
        void WaitForReply(string state, string answer)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            do { Application.DoEvents(); Thread.Sleep(20); }
            while (!refresh.Enabled && watch.Elapsed < TimeSpan.FromSeconds(45));
            var saved = store.All().Single();
            Check(refresh.Enabled && reply.Text == answer && saved.Answer == answer && saved.Number == "KDT-0000" &&
                saved.Status == state && saved.Description == probe.Description, "UI and encrypted history must agree");
        }
        Check(refresh.Enabled && store.All().Single().Answer.Length == 0,
            "Opening My Reports keeps the saved answer until the user requests a refresh");
        Console.WriteLine("PASS: local history only on opening My Reports.");
        Pause("Set E=Выпущено, F=999.0.1 and G=Проверка №2.");
        refresh.PerformClick();
        WaitForReply("Выпущено", "Проверка №2");
        Check(store.All().Single().NeedsUpdate && Descendants(view).OfType<CommandButton>()
            .Any(b => b.Visible && b.Text == "Проверить обновления"), "Update action missing");
        Console.WriteLine("PASS: manual refresh, persisted version and update button.");
        Pause("Clear the temporary test values.");
        var result = client.ReadAsync(new[] { probe }, default).GetAwaiter().GetResult();
        Check(result.Length == 0 && store.All().Single().Release == "999.0.1", "Removal or cache failed");
        Console.WriteLine("PASS: removed key not found, latest response still cached.");
    }

    private sealed class TicketServer : HttpMessageHandler
    {
        internal string Answer = "", Body = "", Target = "https://script.googleusercontent.com/macros/echo?test";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken token)
        {
            if (r.Method == HttpMethod.Post)
            {
                Check(r.RequestUri!.Host == "script.google.com" && r.RequestUri.Query == "", "Secrets only inside POST");
                Body = await r.Content!.ReadAsStringAsync();
                return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(Target) } };
            }
            Check(r.Method == HttpMethod.Get && r.Content == null && r.RequestUri!.Host == "script.googleusercontent.com",
                "Single-use Google redirect must not replay the key");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer, Encoding.UTF8, "application/json") };
        }
    }

    private static void CheckTicketHistory(string directory)
    {
        var store = TicketStore.Current;
        var ticket = SupportTicket.Create("Раскрой", "Не виден лист", "Описание\r\nСборка для анализа · тест\r\nhttps://filebin.net/hidden\r\nПароль ZIP (AES-256)  secret");
        Check(ticket.Description.Contains("Описание") && !ticket.Description.Contains("secret") && !ticket.Description.Contains("filebin"), "No transfer receipts stored");
        var id = Guid.NewGuid().ToString("N");
        string payload = ticket.Envelope(id, ticket.Description, false);
        Check(payload.Contains("KDT-KEY: " + ticket.Hash) && !payload.Contains(ticket.Key), "Do not send tracking key in mail");
        store.Record(ticket, id, ticket.Description, "Ждёт регистрации", false);
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, ticket.Hash + ".ticket"))).Contains(ticket.Key), "History must be encrypted");
        var server = new TicketServer();
        using var client = new HttpClient(server);
        var service = new TicketClient(client, "test");
        int Refresh()
        {
            var task = store.RefreshAsync(service, default);
            for (int i = 0; !task.IsCompleted && i < 1000; ++i) { Application.DoEvents(); Thread.Sleep(5); }
            Check(task.IsCompleted, "History refresh timeout");
            return task.GetAwaiter().GetResult();
        }
        void Denied()
        {
            try { Refresh(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unexpected ticket response was accepted");
        }
        server.Answer = "{\"ok\":true,\"items\":[]}";
        Check(Refresh() == 0, "Missing ticket remains pending");
        var valid = "{\"ok\":true,\"items\":[{\"hash\":\"" + ticket.Hash +
            "\",\"number\":\"KDT-0111\",\"state\":\"Выпущено\",\"version\":\"999.1.0\",\"answer\":\"Готово\"}]}";
        server.Answer = valid;
        Check(Refresh() == 1 && Refresh() == 0 && server.Body.Contains(ticket.Key) && !server.Body.Contains("Описание"), "Status retrieval and deduplication");
        var saved = store.All().Single(i => i.Hash == ticket.Hash);
        Check(saved.Number == "KDT-0111" && saved.Unread && saved.NeedsUpdate, "Persistent released state and notification");
        // A reader without delete sharing can hold an otherwise valid
        // ticket briefly. It must remain readable and be replaced intact.
        using (var reader=File.Open(Path.Combine(directory,ticket.Hash+".ticket"),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var release=new Thread(()=>{ Thread.Sleep(55); reader.Dispose(); });
            release.Start();
            try { store.MarkRead(saved); }
            finally { release.Join(); }
        }
        Check(!store.All().Single(i=>i.Hash==ticket.Hash).Unread,"Retry ticket replacement after a temporary lock");
        var more = Guid.NewGuid().ToString("N");
        store.Record(ticket, more, "Новые данные", "Черновик", true);
        store.Record(ticket, more, "Новые данные", "Ждёт регистрации", true);
        saved = store.All().Single(i => i.Hash == ticket.Hash);
        Check(!saved.Unread && saved.Number == "KDT-0111" && saved.Description.Split(new[] { "Новые данные" }, StringSplitOptions.None).Length == 2,
            "Supplement preserves server response and does not duplicate content");
        server.Answer = valid.Replace(ticket.Hash, new string('a', 64)); Denied();
        server.Answer = valid.Replace("KDT-0111", "KDT-0001"); Denied();
        server.Answer = valid.Replace("999.1.0", "https://example.org"); Denied();
        server.Answer = valid.Replace("Выпущено", "invalid"); Denied();
        server.Target = "https://script.googleusercontent.com.example.org/"; Denied();
        Check(store.All().Single(i => i.Hash == ticket.Hash).Answer == "Готово", "Keep cached answer on corrupt response");
        using var session = new UpdateSession();
        using var view = new TicketDialog(SupportPage.Technology, null, session, new TicketClient(client, "")) { Opacity = 0, ShowInTaskbar = false };
        view.Show();
        view.Size = view.MinimumSize;
        Application.DoEvents();
        Check(Descendants(view).OfType<ListBox>().Single().Items.Count >= 1 &&
            Descendants(view).OfType<CommandButton>().Where(b => b.Visible).All(b => b.Parent!.ClientRectangle.Contains(b.Bounds)),
            "Ticket details and commands fit at minimum size");
        view.Close();
        using (SessionDiagnostics.Begin("Проверка вызовов"))
        {
            SessionDiagnostics.Com("SampleRead", System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency, null, true);
            Check(SessionDiagnostics.Snapshot().Contains("Выполняется · #"), "Active operations in diagnostics");
        }
        var report = SessionDiagnostics.Snapshot();
        Check(report.Contains("Проверка вызовов") && report.Contains("дольше всего SampleRead") && report.Contains("Медленные вызовы") &&
            !report.Contains(ticket.Key), "Correlate COM and operation without secrets");
        Console.WriteLine("PASS: private ticket history, Google responses, supplements, update state, errors, UI and diagnostics.");
    }
}
