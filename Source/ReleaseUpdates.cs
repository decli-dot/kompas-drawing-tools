using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

internal static class ReleaseUpdates
{
    internal const string Releases = "https://github.com/decli-dot/kompas-drawing-tools/releases";
    private const string Latest = "https://api.github.com/repos/decli-dot/kompas-drawing-tools/releases/latest";
    internal static readonly Version Installed = typeof(ReleaseUpdates).Assembly.GetName().Version!;
    private static readonly HttpClient Client = CreateClient();

    [DataContract]
    private sealed class Response
    {
        [DataMember(Name = "tag_name")] public string? Tag { get; set; }
        [DataMember(Name = "draft")] public bool Draft { get; set; }
        [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
    }

    internal sealed class Release
    {
        internal Release(string tag, Version version, string? folder = null) { Tag = tag; Version = version; Folder = folder; }
        internal string? Folder { get; }
        internal string Tag { get; }
        internal Version Version { get; }
        internal string Page => Folder ?? Releases + "/tag/" + Uri.EscapeDataString(Tag);
        internal bool NewerThan(Version installed) => Version.CompareTo(Normalize(installed)) > 0;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KompasDrawingTools/" + Installed.ToString(3));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
    internal static Release Parse(Stream json)
    {
        var data = (Response?)new DataContractJsonSerializer(typeof(Response)).ReadObject(json);
        string tag = data?.Tag?.Trim() ?? "";
        string numeric = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag.Substring(1) : tag;
        if (data == null || data.Draft || data.Prerelease || !Version.TryParse(numeric.Split('+')[0], out var version))
            throw new InvalidDataException("GitHub не вернул версию стабильного релиза.");
        return new Release(tag, Normalize(version));
    }

    internal static async Task<Release> CheckAsync(string? folder, CancellationToken cancellation)
    {
        if (!string.IsNullOrWhiteSpace(folder))
        {
            return await Task.Run(() =>
            {
                var name = AssemblyName.GetAssemblyName(Path.Combine(folder, "KompasDrawingTools.exe"));
                if (name.Name != "KompasDrawingTools" || name.Version == null)
                    throw new InvalidDataException("В папке обновлений находится другое приложение.");
                return new Release("v" + name.Version.ToString(3), Normalize(name.Version), folder);
            }, cancellation).ConfigureAwait(false);
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        string? token = Environment.GetEnvironmentVariable("KOMPAS_DRAWING_TOOLS_GITHUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token.Trim());
        using var response = await Client.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new IOException("GitHub не предоставил релиз. Для закрытого репозитория нужен доступ на чтение или папка обновлений, заданная администратором.");
        if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
            throw new IOException("GitHub ограничил доступ к проверке. Попробуйте позже.");
        response.EnsureSuccessStatusCode();
        using var content = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return Parse(content);
    }
}
