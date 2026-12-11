using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

internal static class ReleaseUpdates
{
    private const int MaxPackageBytes = 16 * 1024 * 1024;
    internal static readonly Version Installed = typeof(ReleaseUpdates).Assembly.GetName().Version!;
    private static readonly HttpClient Client = CreateClient();

    [DataContract]
    private sealed class Response
    {
        [DataMember(Name = "tag_name")] public string? Tag { get; set; }
        [DataMember(Name = "draft")] public bool Draft { get; set; }
        [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
        [DataMember(Name = "sha256")] public string? Sha256 { get; set; }
        [DataMember(Name = "size")] public int Size { get; set; }
    }

    internal sealed class Release
    {
        internal Release(string tag, Version version, string? folder = null, string? sha256 = null, int size = 0)
        {
            Tag = tag; Version = version; Folder = folder; Sha256 = sha256; Size = size;
        }
        internal string? Folder { get; }
        internal string Tag { get; }
        internal Version Version { get; }
        internal string? Sha256 { get; }
        internal int Size { get; }
        internal bool NewerThan(Version installed) => Version.CompareTo(Normalize(installed)) > 0;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = 4L * ((MaxPackageBytes + 2) / 3) + 2 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KompasDrawingTools/" + Installed.ToString(3));
        return client;
    }

    private static Uri ChannelFile(string name)
    {
        using var stream = typeof(ReleaseUpdates).Assembly.GetManifestResourceStream("KompasDrawingTools.UpdateChannel.txt")
            ?? throw new InvalidDataException("В сборке отсутствует ключ канала обновлений.");
        using var reader = new StreamReader(stream);
        string id = reader.ReadToEnd().Trim();
        if (!Regex.IsMatch(id, @"\A[0-9a-f]{32}\z"))
            throw new InvalidDataException("В сборке указан неверный канал обновлений.");
        return new Uri("https://gist.githubusercontent.com/decli-dot/" + id + "/raw/" + name);
    }

    private static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
    internal static Release Parse(Stream json)
    {
        var data = (Response?)new DataContractJsonSerializer(typeof(Response)).ReadObject(json);
        string tag = data?.Tag?.Trim() ?? "";
        string numeric = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag.Substring(1) : tag;
        if (data == null || data.Draft || data.Prerelease || !Version.TryParse(numeric.Split('+')[0], out var version))
            throw new InvalidDataException("Канал обновлений не вернул стабильную версию.");
        if (data.Size <= 0 || data.Size > MaxPackageBytes || data.Sha256 == null || !Regex.IsMatch(data.Sha256, @"\A[0-9a-f]{64}\z"))
            throw new InvalidDataException("В описании обновления неверно указаны размер или SHA-256 файла.");
        return new Release(tag, Normalize(version), sha256: data.Sha256, size: data.Size);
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
        using var response = await Client.GetAsync(ChannelFile("release.json"), cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new IOException("Опубликованная версия пока недоступна в канале обновлений.");
        if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
            throw new IOException("GitHub ограничил доступ к проверке. Попробуйте позже.");
        response.EnsureSuccessStatusCode();
        using var content = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return Parse(content);
    }

    internal static async Task DownloadAsync(Release release, string destination, CancellationToken cancellation)
    {
        if (release.Sha256 == null) throw new InvalidOperationException("Обновление доступно в локальной папке.");
        using var response = await Client.GetAsync(ChannelFile(release.Sha256 + ".b64"), cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string encoded = (await response.Content.ReadAsStringAsync().ConfigureAwait(false)).TrimEnd('\r', '\n');
        if (encoded.Length != 4 * ((release.Size + 2) / 3))
            throw new InvalidDataException("Длина загруженного пакета отличается от указанной в релизе.");
        byte[] bytes = Convert.FromBase64String(encoded);
        cancellation.ThrowIfCancellationRequested();
        SaveVerified(release, bytes, destination);
    }

    internal static void SaveVerified(Release release, byte[] bytes, string destination)
    {
        using var sha = SHA256.Create();
        string digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        if (bytes.Length != release.Size || digest != release.Sha256)
            throw new InvalidDataException("Проверка размера или SHA-256 обновления не прошла.");
        string path = Path.GetFullPath(destination);
        if (string.Equals(path, typeof(ReleaseUpdates).Assembly.Location, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите другое имя или папку. Этот EXE сейчас запущен.");
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            var assembly = AssemblyName.GetAssemblyName(temp);
            if (assembly.Name != "KompasDrawingTools" || assembly.Version == null || Normalize(assembly.Version) != release.Version)
                throw new InvalidDataException("Имя или версия приложения в загруженном файле не совпадает с релизом.");
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
