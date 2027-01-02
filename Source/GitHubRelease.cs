using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

// Only the public, stable release of this project is an update source.
// Never use the URL or a checksum from the release's free-form description.
internal sealed class GitHubRelease
{
    internal const string Latest = "https://api.github.com/repos/" + ReleaseUpdates.Repository + "/releases/latest";
    internal static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    [DataContract]
    private sealed class Metadata
    {
        [DataMember(Name="tag_name", IsRequired=true)] public string? Tag { get; set; }
        [DataMember(Name="draft", IsRequired=true)] public bool Draft { get; set; }
        [DataMember(Name="prerelease", IsRequired=true)] public bool Preview { get; set; }
        [DataMember(Name="assets")] public Asset[]? Assets { get; set; }
        [DataMember(Name="body")] public string? Body { get; set; }
    }

    [DataContract]
    private sealed class Asset
    {
        [DataMember(Name="name")] public string? Name { get; set; }
        [DataMember(Name="state")] public string? State { get; set; }
        [DataMember(Name="size")] public int Size { get; set; }
        [DataMember(Name="digest")] public string? Digest { get; set; }
        [DataMember(Name="browser_download_url")] public string? Url { get; set; }
    }

    internal readonly Version Version;
    internal readonly string Digest;
    internal readonly string Notes;
    internal readonly int Size;
    private readonly string url;

    private GitHubRelease(Version version, string url, string digest, int size, string? notes)
    {
        (Version, this.url, Digest, Size) = (version, url, digest, size);
        // Display only. Never resolve links, assets or checksums from release notes.
        string text = (notes ?? "").Trim().Replace("\0", "").Replace("**", "");
        if (text.Length > 6000) text = text.Substring(0, char.IsHighSurrogate(text[5999]) ? 5999 : 6000) + "…";
        Notes = string.Join("\r\n", text.Replace("\r\n", "\n").Split('\n').Select(line => line.TrimStart('#', ' ')));
    }

    internal static async Task<GitHubRelease?> CheckAsync(HttpClient client, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        byte[] bytes = await ReadAsync(client, Latest, 0, null, timeout.Token).ConfigureAwait(false);
        using var stream = new MemoryStream(bytes, false);
        var data = (Metadata?)new DataContractJsonSerializer(typeof(Metadata)).ReadObject(stream);
        if (data == null || data.Draft || data.Preview || data.Tag == null ||
            !Regex.IsMatch(data.Tag, @"\Av?[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z"))
            throw new InvalidDataException("В GitHub нет подходящей стабильной версии.");
        var version = new Version(data.Tag.TrimStart('v') + ".0");
        if (version <= ReleaseUpdates.Installed) return null;

        string expected = ReleaseUpdates.ReleasesUrl + "/download/" + data.Tag + "/" + ReleaseUpdates.FileName;
        var assets = data.Assets?.Where(a => a?.Name == ReleaseUpdates.FileName).ToArray();
        if (assets == null || assets.Length != 1 || assets[0].State != "uploaded" || assets[0].Url != expected)
            throw new InvalidDataException("В выпуске " + data.Tag + " нет готового файла " + ReleaseUpdates.FileName + ".");
        var asset = assets[0];
        if (asset.Size <= 0 || asset.Size > ReleaseUpdates.MaxPackageBytes ||
            asset.Digest == null || !Regex.IsMatch(asset.Digest, @"\Asha256:[A-Fa-f0-9]{64}\z"))
            throw new InvalidDataException("Не удалось подтвердить размер или SHA-256 файла на GitHub.");
        return new GitHubRelease(version, expected, asset.Digest.Substring(7), asset.Size, data.Body);
    }

    internal async Task<byte[]> DownloadAsync(HttpClient client, IProgress<int>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        return await ReadAsync(client, url, Size, progress, timeout.Token).ConfigureAwait(false);
    }

    // The metadata must come directly from the API. Only the binary download
    // may follow GitHub's short-lived HTTPS redirect to its asset storage.
    private static async Task<byte[]> ReadAsync(HttpClient client, string url, int expected,
        IProgress<int>? progress, CancellationToken token)
    {
        bool metadata = expected == 0;
        int limit = metadata ? 1024 * 1024 : expected;
        for (int hop=0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(Program.UserAgent);
            request.Headers.Accept.ParseAdd(metadata ? "application/vnd.github+json" : "application/octet-stream");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!metadata && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var to = response.Headers.Location;
                if (hop >= 3 || to == null || !to.IsAbsoluteUri || to.Scheme != Uri.UriSchemeHttps ||
                    !to.IsDefaultPort || to.UserInfo != "" ||
                    to.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                    throw new InvalidDataException("GitHub перенаправил загрузку на неподдерживаемый адрес.");
                url = to.AbsoluteUri;
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new InvalidDataException("Выпуск недоступен. Проверьте, опубликован ли он на GitHub.");
            if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                throw new InvalidDataException("GitHub временно ограничил доступ. Повторите проверку позже.");
            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException("GitHub HTTP " + (int)response.StatusCode);
            if (response.Content.Headers.ContentLength is long length &&
                (length <= 0 || length > limit || !metadata && length != expected))
                throw new InvalidDataException("Размер ответа GitHub не соответствует ожидаемому.");
            // .NET Framework does not always honour cancellation after HTTP headers.
            using var cancel = token.Register(response.Dispose);
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var output = new MemoryStream(expected);
            var buffer = new byte[65536];
            int previous = -1;
            while (true)
            {
                int n = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                if (n == 0) break;
                if (output.Length + n > limit) throw new InvalidDataException("Превышен допустимый размер ответа.");
                output.Write(buffer, 0, n);
                if (progress == null) continue;
                int percent = (int)(100 * output.Length / expected);
                if (percent != previous) progress.Report(previous = percent);
            }
            token.ThrowIfCancellationRequested();
            if (!metadata && output.Length != expected)
                throw new InvalidDataException("Загрузка прервалась. Повторите проверку.");
            return output.ToArray();
        }
    }
}
