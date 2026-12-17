using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace KompasDrawingTools;

// A secondary lookup for the support form only. Never change the computer's resolver,
// attach a report to a DNS query, override a proxy, or relax HTTPS certificate checks.
internal static class FormSubmitDns
{
    internal const string Host = "formsubmit.co";
    private const string Query = "https://dns.google/resolve?name=" + Host + "&type=A&edns_client_subnet=0.0.0.0/0";
    private static readonly Uri Site = new("https://" + Host + "/");

    [DataContract]
    private sealed class Answer
    {
        [DataMember(Name = "Status", IsRequired = true)] internal int Status { get; set; }
        [DataMember(Name = "TC")] internal bool Truncated { get; set; }
        [DataMember(Name = "Answer")] internal Entry[]? Entries { get; set; }
    }

    [DataContract]
    private sealed class Entry
    {
        [DataMember(Name = "name")] internal string? Name { get; set; }
        [DataMember(Name = "type")] internal int Type { get; set; }
        [DataMember(Name = "data")] internal string? Data { get; set; }
    }

    internal static bool Direct(IWebProxy? proxy, Uri? uri = null)
    {
        try { return proxy == null || proxy.IsBypassed(uri ?? Site); }
        catch (Exception) { return false; }
    }

    private static bool PublicAddress(string? text)
    {
        if (text == null || !IPAddress.TryParse(text, out var address) || address.ToString() != text) return false;
        byte[] b = address.GetAddressBytes();
        if (b.Length != 4 || b[0] is 0 or 10 or 127 || b[0] >= 224) return false;
        return !(b[0] == 100 && b[1] >= 64 && b[1] <= 127 ||
                 b[0] == 169 && b[1] == 254 ||
                 b[0] == 172 && b[1] >= 16 && b[1] <= 31 ||
                 b[0] == 192 && (b[1] is 0 or 168 || b[1] == 88 && b[2] == 99) ||
                 b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100) ||
                 b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    internal static async Task<string?> ResolveAsync(HttpClient client, IWebProxy? proxy, CancellationToken token)
    {
        // Use the same deadline for DNS, the initial HTTPS handshake and delivery.
        // A cold connection can take longer than the lookup itself.
        try
        {
            using var response = await client.GetAsync(Query, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content == null) return null;
            using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var answer = new DataContractJsonSerializer(typeof(Answer)).ReadObject(body) as Answer;
            if (answer == null || answer.Status != 0 || answer.Truncated || answer.Entries == null) return null;
            // Only HEAD is raced. The first working address gets the one and only report POST.
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
            var probes = answer.Entries.Where(e => e?.Type == 1 &&
                    string.Equals(e.Name?.TrimEnd('.'), Host, StringComparison.OrdinalIgnoreCase) && PublicAddress(e.Data))
                .Select(e => e.Data!).Distinct().Take(3)
                .Select(ip => ProbeAsync(ip, client, proxy, lookup.Token)).ToList();
            SessionDiagnostics.Note($"FormSubmit · адресов для проверки по HTTPS: {probes.Count}");
            while (probes.Count > 0)
            {
                var completed = await Task.WhenAny(probes).ConfigureAwait(false);
                probes.Remove(completed);
                string? address = await completed.ConfigureAwait(false);
                if (address == null) continue;
                lookup.Cancel();
                return address;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
            or SerializationException or XmlException)
        {
            SessionDiagnostics.Note($"FormSubmit · резервный DNS · {ex.GetType().Name}");
        }
        token.ThrowIfCancellationRequested();
        return null;
    }

    private static async Task<string?> ProbeAsync(string ip, HttpClient client, IWebProxy? proxy, CancellationToken token)
    {
        var target = new UriBuilder(Site) { Host = ip }.Uri;
        if (!Direct(proxy, target)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Head, target);
        request.Headers.Host = Host;
        try
        {
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? ip : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return null; }
    }
}
