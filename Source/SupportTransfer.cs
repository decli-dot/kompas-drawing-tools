using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

internal static class SupportTransfer
{
    private const string Name = "assembly.zip";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromMinutes(15),
        MaxResponseContentBufferSize = 16384
    };

    [DataContract] private sealed class Receipt
    {
        [DataMember(Name = "bin")] public Bin? Folder { get; set; }
        [DataMember(Name = "file")] public Uploaded? File { get; set; }
    }
    [DataContract] private sealed class Bin
    {
        [DataMember(Name = "id")] public string? Id { get; set; }
        [DataMember(Name = "expired_at")] public string? Expires { get; set; }
    }
    [DataContract] private sealed class Uploaded
    {
        [DataMember(Name = "filename")] public string? Filename { get; set; }
        [DataMember(Name = "bytes")] public long Size { get; set; }
        [DataMember(Name = "sha256")] public string? Digest { get; set; }
    }

    internal static Task<string> SendAsync(SupportPrivacy prepared, IProgress<int>? progress, CancellationToken token)
        => SendAsync(Client, prepared.Files, progress, token);

    internal static Task<string> SendAsync(HttpClient client, SupportModels.Model[] models,
        IProgress<int>? progress, CancellationToken token) => Task.Run(async () =>
    {
        // Only ciphertext ever reaches disk. The short-lived password is
        // returned to the local report editor, never to the storage provider.
        using var archive = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        string password = SupportArchive.Write(archive, models, progress, token);
        archive.Position = 0;
        using var sha = SHA256.Create();
        string digest = BitConverter.ToString(sha.ComputeHash(archive)).Replace("-", "").ToLowerInvariant();
        archive.Position = 0;
        string id = Guid.NewGuid().ToString("N");
        string link = "https://filebin.net/" + id;
        using var request = new HttpRequestMessage(HttpMethod.Post, link + "/" + Name);
        request.Headers.Add("Content-SHA256", digest);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("KompasDrawingTools/" + SupportMail.Version);
        request.Content = new Upload(archive, progress, token);
        token.ThrowIfCancellationRequested();
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Created)
            throw new UserInputException($"Filebin отклонил загрузку (HTTP {(int)response.StatusCode}). Попробуйте позже.");
        using var json = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var receipt = new DataContractJsonSerializer(typeof(Receipt)).ReadObject(json) as Receipt;
        if (receipt?.Folder?.Id != id || receipt.File?.Filename != Name || receipt.File.Size != archive.Length ||
            !digest.Equals(receipt.File.Digest, StringComparison.OrdinalIgnoreCase) ||
            !DateTimeOffset.TryParse(receipt.Folder.Expires, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expiry) ||
            expiry <= DateTimeOffset.UtcNow)
            throw new UserInputException("Не удалось проверить срок действия или целостность архива на Filebin.");
        token.ThrowIfCancellationRequested();
        progress?.Report(100);
        return $"Сборка для анализа · файлов {models.Length} · Filebin до {expiry.UtcDateTime:dd.MM.yyyy HH:mm} UTC\r\n" +
            $"{link}\r\nПароль ZIP (AES-256)  {password}\r\nОткройте архив в 7-Zip и распакуйте вложенный Assembly.zip.\r\nSHA-256  {digest}";
    }, token);

    private sealed class Upload : HttpContent
    {
        private readonly Stream stream;
        private readonly CancellationToken token;
        private readonly IProgress<int>? progress;
        internal Upload(Stream source, IProgress<int>? progress, CancellationToken token)
        {
            (stream, this.progress, this.token) = (source, progress, token);
            Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }
        protected override bool TryComputeLength(out long length) { length = stream.Length; return true; }
        protected override async Task SerializeToStreamAsync(Stream target, TransportContext context)
        {
            var buffer = new byte[81920];
            int n, prior = 40;
            while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer, 0, n, token).ConfigureAwait(false);
                int value = 40 + (int)(stream.Position * 59 / stream.Length);
                if (value != prior) progress?.Report(prior = value);
            }
        }
    }
}
