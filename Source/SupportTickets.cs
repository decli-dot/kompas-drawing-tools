using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

[DataContract]
internal sealed class SupportTicket
{
    internal const string Waiting = "Ожидаем подтверждения доставки";
    internal static readonly string[] States = { "Получено", "Нужны данные", "В работе", "Исправлено", "Выпущено" };
    [DataMember] internal string Key = "";
    [DataMember] internal string Number = "";
    [DataMember] internal string Area = "";
    [DataMember] internal string Subject = "";
    [DataMember] internal string Description = "";
    [DataMember] internal string Source = "";
    [DataMember] internal string Status = "";
    [DataMember] internal string Answer = "";
    [DataMember] internal string Release = "";
    [DataMember] internal string LastEvent = "";
    [DataMember] internal string Delivery = "";
    [DataMember] internal DateTime Created;
    [DataMember] internal DateTime Updated;
    [DataMember] internal bool Unread;

    internal string Hash => Digest(Key);
    internal string Caption => Number.Length > 0 ? Number : "Отчёт " + Hash.Substring(0, 8).ToUpperInvariant();
    internal string Stage => Number.Length > 0 ? Status :
        Delivery is "Отправка не подтверждена" or "Ждёт регистрации" ? Waiting : Delivery;
    public override string ToString() => Caption + " · " + Subject + " · " + Stage;
    internal bool NeedsUpdate => Status == "Выпущено" && Version.TryParse(Release, out var version) &&
                                 version > ReleaseUpdates.Installed;
    internal static string Hex(byte[] data) => BitConverter.ToString(data).Replace("-", "").ToLowerInvariant();
    internal static string Digest(string value)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }

    internal static SupportTicket Create(string area, string title, string description)
    {
        var bytes = new byte[32];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        var safe = Redact(description);
        string first = safe.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? area;
        string subject = string.IsNullOrWhiteSpace(title) ? first : Redact(title);
        return new SupportTicket { Key = Hex(bytes), Area = area, Source = SupportMail.Version,
            Created = DateTime.UtcNow, Updated = DateTime.UtcNow, Description = safe,
            Subject = subject.Length > 90 ? subject.Substring(0, 89) + "…" : subject };
    }

    // A Filebin password is part of the mail body only. Never keep it in the history or title.
    internal static string Redact(string text)
    {
        int receipt = text.IndexOf("Сборка для анализа ·", StringComparison.OrdinalIgnoreCase);
        if (receipt >= 0) text = text.Substring(0, receipt).TrimEnd() + "\r\n[Сборка приложена]";
        return Regex.Replace(text, @"(?im)^.*(?:filebin\.net/|Пароль ZIP|KDT-KEY:).*$", "[Данные передачи скрыты]").Trim();
    }

    internal string Envelope(string id, string description, bool supplement, string? reviewedSubject = null)
    {
        // Only a one-way verifier goes into mail. Possession of the email or a ticket number
        // must not grant access to the status endpoint.
        // An older stored title can predate the current assembly's redactions.
        string title = supplement && reviewedSubject != null ? Redact(reviewedSubject) : Subject;
        return $"KDT-KEY: {Hash}\r\nKDT-MSG: {id}\r\n" +
            (supplement ? $"Дополнение · {Caption}\r\n" : "") + $"Тема · {title}\r\n\r\n" + description.Trim();
    }

    internal bool Merge(TicketReply reply)
    {
        if (Hash != reply.Hash || !Regex.IsMatch(reply.Number ?? "", @"\AKDT-[0-9]{4,9}\z") ||
            (Number != "" && Number != reply.Number) || !States.Contains(reply.State) ||
            reply.Answer == null || reply.Answer.Length > 2000 ||
            (reply.State == "Выпущено" ? !Regex.IsMatch(reply.Version ?? "", @"\A[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z") :
                reply.Version != "")) throw new InvalidDataException();
        if (Number == reply.Number && Status == reply.State && Release == reply.Version && Answer == reply.Answer)
            return false;
        Number = reply.Number!;
        Status = reply.State;
        Release = reply.Version!;
        Answer = reply.Answer;
        Updated = DateTime.UtcNow;
        Unread = true;
        return true;
    }
}

// One DPAPI-protected file per report. The history is separate from portable preferences,
// logs and diagnostic attachments. Replace atomically and never discard the last known status.
internal sealed class TicketStore
{
    internal static TicketStore Current { get; set; } = new(Path.Combine(
        Path.GetDirectoryName(PreferencesStore.DefaultPath)!, "Reports"));
    private readonly string folder;
    private readonly object gate = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("KDT/support-history/v1");
    internal TicketStore(string directory) => folder = directory;
    internal int Unread { get; private set; }
    internal int Unavailable { get; private set; }
    internal event Action? Changed;
    private string PathOf(string hash) => Path.Combine(folder, hash + ".ticket");

    private static byte[] ReadTicket(string file)
    {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if (stream.Length>1024*1024) throw new InvalidDataException();
        using var reader=new BinaryReader(stream);
        return reader.ReadBytes((int)stream.Length);
    }

    private static SupportTicket Load(string file)
    {
        using var data = new MemoryStream(ProtectedData.Unprotect(ReadTicket(file), Entropy, DataProtectionScope.CurrentUser));
        var value = (SupportTicket)new DataContractJsonSerializer(typeof(SupportTicket)).ReadObject(data)!;
        if (value == null || !Regex.IsMatch(value.Key ?? "", @"\A[0-9a-f]{64}\z") ||
            value.Hash != Path.GetFileNameWithoutExtension(file)) throw new InvalidDataException();
        return value;
    }

    internal List<SupportTicket> All()
    {
        lock (gate)
        {
            var items = new List<SupportTicket>();
            Unavailable = 0;
            try
            {
                if (Directory.Exists(folder))
                    foreach (var file in Directory.GetFiles(folder, "*.ticket"))
                        try { items.Add(Load(file)); }
                        catch (Exception) { Unavailable++; }
            }
            catch (Exception) { Unavailable++; }
            Unread = items.Count(i => i.Unread);
            return items.OrderByDescending(i => i.Updated).ToList();
        }
    }

    internal void Save(SupportTicket ticket)
    {
        lock (gate)
        {
            Directory.CreateDirectory(folder);
            using var data = new MemoryStream();
            new DataContractJsonSerializer(typeof(SupportTicket)).WriteObject(data, ticket);
            byte[] encrypted = ProtectedData.Protect(data.ToArray(), Entropy, DataProtectionScope.CurrentUser);
            if (encrypted.Length > 1024 * 1024) throw new InvalidDataException();
            string path = PathOf(ticket.Hash), temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(encrypted, 0, encrypted.Length);
                if (!File.Exists(path)) File.Move(temp,path);
                else
                {
                    var original=ReadTicket(path);
                    PreferencesStore.RetryReplacement(attempt=>
                    {
                        if (attempt>0 && !original.SequenceEqual(ReadTicket(path)))
                            throw new IOException("Обращение изменилось. Обновите историю и повторите действие.");
                        File.Replace(temp,path,null);
                    },"Файл истории обращений занят. Повторите действие позже.");
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal void MarkRead(SupportTicket ticket)
    {
        lock (gate)
        {
            if (!ticket.Unread) return;
            var fresh = Load(PathOf(ticket.Hash));
            if (fresh.Updated != ticket.Updated) return;
            fresh.Unread = false;
            Save(fresh);
            ticket.Unread = false;
            Unread = Math.Max(0, Unread - 1);
        }
        Changed?.Invoke();
    }

    internal void Record(SupportTicket ticket, string id, string text, string delivery, bool supplement)
    {
        lock (gate)
        {
            var fresh = File.Exists(PathOf(ticket.Hash)) ? Load(PathOf(ticket.Hash)) : ticket;
            if (fresh.LastEvent != id && supplement)
            {
                fresh.Description += $"\r\n\r\nДополнение от {DateTime.Now:dd.MM.yyyy HH:mm}\r\n" + SupportTicket.Redact(text);
                if (fresh.Description.Length > 80000)
                    fresh.Description = fresh.Description.Substring(0, 6500) + "\r\n…\r\n" +
                                        fresh.Description.Substring(fresh.Description.Length - 65000);
            }
            fresh.LastEvent = id;
            fresh.Delivery = delivery;
            fresh.Updated = DateTime.UtcNow;
            Save(fresh);
        }
    }

    private readonly SemaphoreSlim refresh = new(1, 1);
    internal async Task<int> RefreshAsync(TicketClient service, CancellationToken token)
    {
        await refresh.WaitAsync(token);
        int updates = 0;
        try
        {
            var tickets = await Task.Run(All, token);
            for (int start = 0; start < tickets.Count; start += 20)
            {
                var batch = tickets.Skip(start).Take(20).ToArray();
                var changes = await service.ReadAsync(batch, token);
                token.ThrowIfCancellationRequested();
                lock (gate)
                {
                    foreach (var change in changes)
                    {
                        // The user could have sent a supplement while the HTTP call was in flight.
                        var current = Load(PathOf(change.Hash));
                        if (!current.Merge(change)) continue;
                        Save(current);
                        updates++;
                    }
                }
            }
            return updates;
        }
        finally
        {
            refresh.Release();
            if (updates > 0) { All(); Changed?.Invoke(); }
        }
    }
}

[DataContract]
internal sealed class TicketReply
{
    [DataMember(Name = "hash")] internal string Hash = "";
    [DataMember(Name = "number")] internal string Number = "";
    [DataMember(Name = "state")] internal string State = "";
    [DataMember(Name = "answer")] internal string Answer = "";
    [DataMember(Name = "version")] internal string Version = "";
}

internal sealed class TicketClient
{
    // A deployment ID is public. No spreadsheet ID, OAuth credential or shared secret in the EXE.
    private const string Deployment = "AKfycbwpKeFudcJEFr0fiQ9KcbibHdns0p-bPssiWUMd-S2QAMIzG5KV5qjnRA0wPrXWLyLw";
    internal static readonly TicketClient Shared = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 300000 }, Deployment);
    private readonly HttpClient client;
    private readonly string id;
    internal TicketClient(HttpClient http, string deployment) => (client, id) = (http, deployment);
    internal bool Configured => id.Length > 0;
    [DataContract]
    private sealed class Response
    {
        [DataMember(Name = "ok")] internal bool Ok { get; set; }
        [DataMember(Name = "items")] internal TicketReply[]? Items { get; set; }
    }

    internal async Task<TicketReply[]> ReadAsync(SupportTicket[] tickets, CancellationToken token)
    {
        if (!Configured || tickets.Length == 0 || tickets.Length > 20 ||
            tickets.Any(t => !Regex.IsMatch(t.Key, @"\A[a-f0-9]{64}\z"))) throw new InvalidOperationException();
        string json = "{\"keys\":[\"" + string.Join("\",\"", tickets.Select(t => t.Key)) + "\"]}";
        using var post = new StringContent(json, Encoding.UTF8, "application/json");
        using var first = await client.PostAsync("https://script.google.com/macros/s/" + id + "/exec", post, token)
            .ConfigureAwait(false);
        // ContentService redirects to a single-use download. Never replay the POST on a redirect.
        HttpResponseMessage? follow = null;
        if (first.StatusCode == HttpStatusCode.Found || first.StatusCode == HttpStatusCode.SeeOther)
        {
            var target = first.Headers.Location;
            if (target == null || !target.IsAbsoluteUri || target.Scheme != "https" || !target.IsDefaultPort ||
                target.Host != "script.googleusercontent.com" || target.UserInfo != "") throw new InvalidDataException();
            follow = await client.GetAsync(target, token).ConfigureAwait(false);
        }
        using (follow)
        {
            var response = follow ?? first;
            if (response.StatusCode != HttpStatusCode.OK || response.Content?.Headers.ContentType?.MediaType != "application/json")
                throw new InvalidDataException();
            using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var answer = new DataContractJsonSerializer(typeof(Response)).ReadObject(body) as Response;
            if (answer?.Ok != true || answer.Items == null || answer.Items.Length > tickets.Length)
                throw new InvalidDataException();
            var allowed = tickets.ToDictionary(t => t.Hash);
            foreach (var reply in answer.Items)
            {
                if (reply == null || !allowed.TryGetValue(reply.Hash, out var record)) throw new InvalidDataException();
                record.Merge(reply);
                allowed.Remove(reply.Hash);
            }
            return answer.Items;
        }
    }
}
