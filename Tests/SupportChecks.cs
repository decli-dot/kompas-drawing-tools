using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckSupportAndTemplates()
    {
        using var about = new AboutDialog(SupportPage.Drawing) { Opacity = 0, ShowInTaskbar = false };
        about.Show();
        var title = Descendants(about).OfType<Label>().Single(c => c.Text == ExpectedProduct);
        Check(title.Visible && title.Width >= title.PreferredWidth && title.Height >= title.PreferredHeight,
            "Full product name in About");
        about.Hide();
        Check(SupportMail.Subject("Раскрой") == $"Ошибка в {ExpectedProduct} {SupportMail.Version} — Раскрой" &&
            SupportMail.BodyText("Раскрой", "Тест").StartsWith(ExpectedProduct + " " + SupportMail.Version, StringComparison.Ordinal) &&
            DrawingDiagnostics.Report("Тест").StartsWith(ExpectedProduct + " " + SupportMail.Version, StringComparison.Ordinal),
            "Product and version in support messages and diagnostics");
        Check(Descendants(about).Any(c=>c.Text.Contains("Павел П.")) &&
            Descendants(about).Any(c=>c.Text == "varlocksremkoy@gmail.com") &&
            Descendants(about).Any(c=>c.Text.Contains(ReleaseUpdates.Installed.ToString(3))), "Author, contact and version");
        string? uri = null;
        int calls = 0;
        var outcome = ReportStatus.Accepted;
        using var report = new IssueDialog(SupportPage.Technology, target => uri = target, (area, text, files, token) =>
        {
            calls++;
            return Task.FromResult(outcome);
        });
        report.ShowInTaskbar = false;
        report.Opacity = 0;
        report.Show();
        var input = Descendants(report).OfType<TextBox>().Single(t => t.Multiline);
        var send = Descendants(report).OfType<Button>().Single(b => b.Text == "Отправить");
        var draft = Descendants(report).OfType<Button>().Single(b => b.Text == "Через почту…");
        input.Text = "   ";
        Check(!send.Enabled && !draft.Enabled && uri == null && calls == 0, "No blank or automatic reports");
        const string message = "Ошибка № 1 — размер 50% &bcc=x@y #DXF\r\nСтрока 2? Тест + / =";
        input.Text = message;
        Check(calls == 0 && uri == null, "No sending while typing");
        send.PerformClick();
        send.PerformClick();
        Check(!send.Enabled && !draft.Enabled && calls == 1 && uri == null &&
            Descendants(report).Any(c => c.Text.Contains("принял отчёт")), "Single direct submission");
        Check(TicketStore.Current.All().Single(t => t.Hash == report.TicketHash).Stage == SupportTicket.Waiting,
            "Form acceptance alone is not a registered ticket");
        outcome = ReportStatus.Unconfirmed;
        input.Text = message + "2";
        send.PerformClick();
        Check(send.Enabled && draft.Enabled && calls == 2 && input.Text == message + "2" && uri == null &&
            Descendants(report).Any(c => c.Text.Contains(SupportTicket.Waiting)), "Unconfirmed without opening mail");
        var waiting = TicketStore.Current.All().Single(t => t.Hash == report.TicketHash);
        Check(waiting.Stage == SupportTicket.Waiting && waiting.Number == "", "Waiting for delivery is persisted");
        using (var dismiss = new System.Windows.Forms.Timer { Interval = 80 })
        {
            bool warned = false;
            dismiss.Tick += (_, _) =>
            {
                var prompt = Application.OpenForms.OfType<ContentDialog>().FirstOrDefault();
                if (prompt == null) return;
                warned = prompt.AccessibleName == "Возможна повторная отправка" && Descendants(prompt).OfType<Label>().Any(c=>c.Visible && c.Text==prompt.AccessibleName);
                prompt.Close();
            };
            dismiss.Start();
            send.PerformClick();
            Check(warned && calls == 2 && uri == null, "No accidental duplicate after an ambiguous result");
        }
        input.Text = message + "3";
        draft.PerformClick();
        Check(uri != null && uri.StartsWith("mailto:varlocksremkoy@gmail.com?subject=", StringComparison.Ordinal) &&
            uri.Count(c => c == '&') == 1 && !uri.Contains("#") && !uri.Contains("\r") &&
            Uri.UnescapeDataString(uri.Split('&')[1]).EndsWith(input.Text, StringComparison.Ordinal) &&
            Uri.UnescapeDataString(uri.Split('&')[1]).Contains("KDT-KEY: " + report.TicketHash) &&
            calls == 2, "Escaping, recipient and report content");
        Check(!SupportMail.Draft("Раскрой", null).Contains("&body="), "Long draft must not truncate the text");
        // These transport checks synchronously wait for simulated HTTP replies.
        // Keep them off the WinForms context used by the dialog tests.
        Task.Run(() =>
        {
            CheckDelivery(message);
            CheckFormSubmitFallback();
        }).GetAwaiter().GetResult();
        CheckPendingReport();

        foreach (var name in new[] { "BendIn.frw", "BendOut.frw" })
        {
            using var stream = typeof(KompasAssembly).Assembly.GetManifestResourceStream(name)!;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            using var xml = zip.GetEntry("MetaProductInfo")!.Open();
            var properties = XDocument.Load(xml).Descendants().Where(x => x.Name.LocalName == "property");
            string? Value(string id) => (string?)properties.Single(x=>(string?)x.Attribute("id")==id).Attribute("value");
            string? path = Value("fullFileName");
            Check(Value("author") == "" && !string.IsNullOrEmpty(path) && path == Path.GetFileName(path),
                "FRW author or directory in " + name);
            using var preview = zip.GetEntry("Preview")!.Open();
            using var buffer = new MemoryStream();
            preview.CopyTo(buffer);
            Check(buffer.Length > 8 && BitConverter.ToInt64(buffer.ToArray(), (int)buffer.Length-8) == 0,
                "FRW preview author in " + name);
        }
        Console.WriteLine("PASS: author, direct reports, cancellation, mail fallback, Unicode and FRW metadata.");
    }

    private sealed class ReportHandler : HttpMessageHandler
    {
        internal string Result = "";
        internal int Code = 200;
        internal string Body = "";
        internal Uri? Redirect;
        internal readonly Dictionary<string, byte[]> Attachments = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var form = request.Content as MultipartFormDataContent;
            Check(request.Method == HttpMethod.Post && request.RequestUri.AbsoluteUri ==
                (form == null ? "https://formsubmit.co/ajax/varlocksremkoy@gmail.com" : "https://formsubmit.co/varlocksremkoy@gmail.com") &&
                request.Headers.Referrer.AbsoluteUri == "https://github.com/decli-dot/kompas-drawing-tools",
                "Fixed form and destination");
            Body = await request.Content.ReadAsStringAsync().ConfigureAwait(false);
            Attachments.Clear();
            if (form != null)
            {
                var keys = new HashSet<string>();
                foreach (var part in form)
                {
                    var header = part.Headers.ContentDisposition;
                    Check(keys.Add(header.Name.Trim('"')), "Duplicate attachment field");
                    if (header.FileName != null)
                        Attachments.Add(header.FileName.Trim('"'), await part.ReadAsByteArrayAsync().ConfigureAwait(false));
                }
                Check(keys.Contains("_next") && keys.Contains("message") && keys.Contains("attachment"),
                    "Missing multipart fields");
            }
            var response = new HttpResponseMessage((HttpStatusCode)Code) { Content = new StringContent(Result) };
            if (Redirect != null) response.Headers.Location = Redirect;
            return response;
        }
    }

    private static void CheckReportAttachments(string dir)
    {
        string first = Path.Combine(dir, "report 1.bin"), second = Path.Combine(dir, "report-2.log");
        string russian = Path.Combine(dir, "Чертёж с ошибкой.txt"), large = Path.Combine(dir, "report-size.bin");
        byte[] original = { 0, 13, 10, 34, 128, 255 };
        File.WriteAllBytes(first, original);
        File.WriteAllText(second, "Проверка");
        File.WriteAllText(russian, "Описание");
        var none = Array.Empty<ReportAttachment>();
        var selected = ReportAttachment.Add(none, new[] { first, second });
        File.WriteAllText(first, "Replaced");
        Reject(() => ReportAttachment.Add(selected, new[] { first }));
        using (File.Create(large)) { }
        Reject(() => ReportAttachment.Add(none, new[] { large }));
        using (var stream = File.OpenWrite(large)) stream.SetLength(ReportAttachment.Limit);
        Reject(() => ReportAttachment.Add(selected, new[] { large }));
        Check(ReportAttachment.Add(none, new[] { large }).Single().Bytes.Length == ReportAttachment.Limit,
            "Exact file size limit");
        var handler = new ReportHandler { Code = 302, Redirect = new Uri(ReleaseUpdates.ProjectUrl) };
        using var client = new HttpClient(handler);
        ReportStatus Submit(ReportAttachment[] files) => SupportDelivery.SubmitAsync(client, "Выгрузка DXF и IGES",
            "Проверка вложений", files, CancellationToken.None).GetAwaiter().GetResult();
        Check(Submit(selected) == ReportStatus.Accepted && handler.Attachments.Count == 2 &&
            handler.Attachments["report 1.bin"].SequenceEqual(original) &&
            handler.Attachments["report-2.log"].SequenceEqual(File.ReadAllBytes(second)) &&
            !handler.Body.Contains(dir), "Multipart data, original bytes, basename only");
        handler.Redirect = new Uri("https://example.invalid/");
        Check(Submit(selected) == ReportStatus.Unconfirmed, "Unexpected redirect");
        handler.Code = 200;
        handler.Result = "{\"success\":\"true\"}";
        Check(Submit(selected) == ReportStatus.Unconfirmed, "No text-only acknowledgement for uploads");
        handler.Redirect = new Uri(ReleaseUpdates.ProjectUrl);
        handler.Code = 302;
        var mixed = ReportAttachment.Add(selected, new[] { russian });
        Check(Submit(mixed) == ReportStatus.Accepted && handler.Attachments.Count == 1,
            "Mixed scripts require one archive");
        using var archive = new ZipArchive(new MemoryStream(handler.Attachments["KOMPAS-Report.zip"]));
        Check(archive.Entries.Select(entry => entry.FullName).SequenceEqual(mixed.Select(f => f.Name)),
            "Exact UTF-8 filenames in ZIP without directories");
        foreach (var file in mixed)
        {
            using var stream = archive.GetEntry(file.Name)!.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            Check(buffer.ToArray().SequenceEqual(file.Bytes), "Lost content inside ZIP");
        }
        CheckAttachmentDialog(first, russian);
        Console.WriteLine("PASS: attachment selection, removal, size limit, snapshots, multipart transport and UTF-8 ZIP.");
    }

    private static void CheckAttachmentDialog(string first, string russian)
    {
        ReportAttachment[]? captured = null;
        using var form = new IssueDialog(SupportPage.Drawing, deliver: (_, _, files, _) =>
        {
            captured = files;
            return Task.FromResult(ReportStatus.Accepted);
        });
        form.ShowInTaskbar = false;
        form.Opacity = 0;
        Exception? failure = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                var input = Descendants(form).OfType<TextBox>().Single(t => t.Multiline);
                var list = Descendants(form).OfType<ListView>().Single();
                Button Button(string text) => Descendants(form).OfType<Button>().Single(b => b.Text == text);
                input.Text = "Тест";
                var adding = form.AddAttachmentsAsync(new[] { first, russian });
                Check(!Button("Отправить").Enabled || adding.IsCompleted, "Submit blocked while attaching files");
                await adding;
                Check(captured == null && list.Items.Count == 2 &&
                    Descendants(form).Any(c => c.Text.Contains(ReportAttachment.BundleName)), "Attachment list and ZIP notice");
                await form.AddAttachmentsAsync(new[] { first });
                Check(list.Items.Count == 2 && Descendants(form).Any(c => c.Text.Contains("уже есть")), "Duplicate handling");
                list.Items[0].Selected = true;
                Button("Убрать").PerformClick();
                Button("Отправить").PerformClick();
                Check(captured?.Length == 1 && captured[0].Name == Path.GetFileName(russian) &&
                    !Button("Отправить").Enabled, "Removed files cannot be sent");
                list.Items[0].Selected = true;
                Button("Убрать").PerformClick();
                Check(Button("Отправить").Enabled && list.Items.Count == 0, "Changed attachment list can be sent");
            }
            catch (Exception ex) { failure = ex; }
            finally { form.Close(); }
        };
        form.ShowDialog();
        if (failure != null) throw new InvalidOperationException("Attachment dialog failed", failure);
    }

    private static void CheckDelivery(string message)
    {
        var handler = new ReportHandler();
        using var client = new HttpClient(handler);
        ReportStatus Response(string json, int code = 200)
        {
            handler.Code = code;
            handler.Result = json;
            return SupportDelivery.SubmitAsync(client, "Раскрой", message, Array.Empty<ReportAttachment>(), CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        Check(Response("{\"success\":\"true\"}") == ReportStatus.Accepted, "FormSubmit string success");
        var fields = handler.Body.Split('&').Select(pair => pair.Split('='))
            .ToDictionary(parts => parts[0], parts => WebUtility.UrlDecode(parts[1]));
        Check(fields.Count == 4 && fields["message"] == SupportMail.BodyText("Раскрой", message) &&
            fields["_url"] == ReleaseUpdates.ProjectUrl && fields["name"] == ExpectedProduct &&
            fields["_subject"] == SupportMail.Subject("Раскрой"), "Report field allowlist, Unicode and escaping");
        Check(Response("{\"success\":true}") == ReportStatus.Accepted &&
            Response("{\"success\":\"false\",\"message\":\"This form needs Activation.\"}") == ReportStatus.NeedsActivation &&
            Response("{\"success\":false}") == ReportStatus.Unconfirmed &&
            Response("<html>Error</html>") == ReportStatus.Unconfirmed &&
            Response("{}", 429) == ReportStatus.RateLimited &&
            Response("{\"success\":true}", 302) == ReportStatus.Unconfirmed &&
            Response("{\"success\":true}", 503) == ReportStatus.Unconfirmed, "Explicit server acknowledgement required");
    }

    private static void CheckPendingReport()
    {
        var completion = new TaskCompletionSource<ReportStatus>();
        CancellationToken cancellation = default;
        int calls = 0;
        using var form = new IssueDialog(SupportPage.Drawing, deliver: (_, _, _, token) =>
        {
            calls++;
            cancellation = token;
            return completion.Task;
        });
        form.ShowInTaskbar = false;
        form.Opacity = 0;
        form.Show();
        var input = Descendants(form).OfType<TextBox>().Single(t => t.Multiline);
        input.Text = "Тест";
        var send = Descendants(form).OfType<Button>().Single(b => b.Text == "Отправить");
        send.PerformClick();
        send.PerformClick();
        Check(calls == 1 && input.ReadOnly && !send.Enabled && !cancellation.IsCancellationRequested, "Busy report");
        Check(Descendants(form).Any(t => t.Text.Contains(SupportTicket.Waiting)) &&
            TicketStore.Current.All().Single(t => t.Hash == form.TicketHash).Stage == SupportTicket.Waiting,
            "Pending status visible while the request is active");
        form.Close();
        Check(cancellation.IsCancellationRequested, "Cancel request on close");
        completion.SetCanceled();
        Application.DoEvents();
    }
}
