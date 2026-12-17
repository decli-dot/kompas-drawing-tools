using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace KompasDrawingTools;

internal enum ReportStatus { Accepted, NeedsActivation, RateLimited, TooLarge, Unconfirmed, DnsFailure }

internal static class SupportDelivery
{
    internal static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(90);

    private static WebExceptionStatus? Failure(Exception? error)
    {
        for (; error != null; error = error.InnerException)
        {
            if (error is WebException web) return web.Status;
            if (error is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound })
                return WebExceptionStatus.NameResolutionFailure;
        }
        return null;
    }

    internal static bool DnsFailure(Exception? error) => Failure(error) is
        WebExceptionStatus.NameResolutionFailure or WebExceptionStatus.ProxyNameResolutionFailure;

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 16384
    };

    [DataContract]
    private sealed class Reply
    {
        [DataMember(Name = "success")] public object? Success { get; set; }
        [DataMember(Name = "message")] public string? Message { get; set; }
    }

    internal static Task<ReportStatus> SendAsync(string area, string description, ReportAttachment[] files, CancellationToken token)
        => SubmitAsync(Client, area, description, files, token, WebRequest.DefaultWebProxy);

    internal static async Task<ReportStatus> SubmitAsync(HttpClient client, string area,
        string description, ReportAttachment[] files, CancellationToken token, IWebProxy? proxy = null)
    {
        if (string.IsNullOrWhiteSpace(description)) return ReportStatus.Unconfirmed;
        ReportAttachment.CheckModels(files);
        if (files.Sum(f => (long)f.Bytes.Length) > ReportAttachment.Limit) return ReportStatus.TooLarge;
        if (ReportAttachment.NeedsZip(files))
        {
            var bundle = await Task.Run(() => ReportAttachment.Bundle(files, token), token).ConfigureAwait(false);
            if (bundle.Bytes.Length > ReportAttachment.Limit) return ReportStatus.TooLarge;
            files = new[] { bundle };
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(DeliveryTimeout);
        HttpResponseMessage response;
        try
        {
            using var request = CreateRequest(area, description, files);
            response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (Failure(ex) == WebExceptionStatus.NameResolutionFailure)
        {
            // DNS failed before any bytes could reach FormSubmit. Never replay an ambiguous POST.
            token.ThrowIfCancellationRequested();
            if (!FormSubmitDns.Direct(proxy)) return ReportStatus.DnsFailure;
            SessionDiagnostics.Note("FormSubmit · основной DNS не ответил, проверяем адрес через Google DNS");
            string? address;
            try { address = await FormSubmitDns.ResolveAsync(client, proxy, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // The deadline ran out before a connection was available. Nothing was submitted.
                return ReportStatus.DnsFailure;
            }
            token.ThrowIfCancellationRequested();
            if (address == null || timeout.IsCancellationRequested) return ReportStatus.DnsFailure;
            using var request = CreateRequest(area, description, files);
            request.Headers.Host = FormSubmitDns.Host;
            request.RequestUri = new UriBuilder(request.RequestUri!) { Host = address }.Uri;
            if (!FormSubmitDns.Direct(proxy, request.RequestUri)) return ReportStatus.DnsFailure;
            SessionDiagnostics.Note("FormSubmit · резервный адрес проверен по HTTPS");
            response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        using (response) return await ReadReply(response, files.Length != 0).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateRequest(string area, string description, ReportAttachment[] files)
    {
        // The AJAX endpoint acknowledges the text even when it drops all attachments.
        bool upload = files.Length != 0;
        string endpoint = "https://" + FormSubmitDns.Host + (upload ? "/" : "/ajax/");
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint + SupportMail.Address);
        // The application has a single activated form, identified by the project's page.
        request.Headers.Referrer = new Uri(ReleaseUpdates.ProjectUrl);
        var fields = new Dictionary<string, string>
        {
            ["_url"] = ReleaseUpdates.ProjectUrl,
            ["_subject"] = SupportMail.Subject(area),
            ["name"] = "KOMPAS Drawing Tools",
            ["message"] = SupportMail.BodyText(area, description)
        };
        if (!upload)
        {
            request.Headers.Accept.ParseAdd("application/json");
            request.Content = new FormUrlEncodedContent(fields);
        }
        else
        {
            fields["_captcha"] = "false";
            fields["_next"] = ReleaseUpdates.ProjectUrl;
            var form = new MultipartFormDataContent();
            request.Content = form;
            foreach (var field in fields) form.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);
            for (int i = 0; i < files.Length; i++)
            {
                var part = new ByteArrayContent(files[i].Bytes);
                part.Headers.ContentType = new MediaTypeHeaderValue(System.IO.Path.GetExtension(files[i].Name).ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".txt" or ".log" => "text/plain",
                    ".pdf" => "application/pdf",
                    ".zip" => "application/zip",
                    _ => "application/octet-stream"
                });
                string key = i == 0 ? "attachment" : "attachment" + (i + 1);
                part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                    { Name = $"\"{key}\"", FileName = $"\"{files[i].Name}\"" };
                form.Add(part);
            }
        }
        return request;
    }

    private static async Task<ReportStatus> ReadReply(HttpResponseMessage response, bool upload)
    {
        if ((int)response.StatusCode == 429) return ReportStatus.RateLimited;
        // Do not navigate to the success URL or follow arbitrary redirects.
        if (upload)
            return response.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther &&
                response.Headers.Location?.OriginalString == ReleaseUpdates.ProjectUrl
                ? ReportStatus.Accepted : ReportStatus.Unconfirmed;
        if (response.StatusCode != HttpStatusCode.OK || response.Content == null) return ReportStatus.Unconfirmed;

        // FormSubmit also returns HTTP 200 for rejected requests and labels JSON as text/html.
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        try
        {
            var result = new DataContractJsonSerializer(typeof(Reply)).ReadObject(stream) as Reply;
            if (result?.Success is true or "true") return ReportStatus.Accepted;
            if (result?.Message?.IndexOf("needs Activation", StringComparison.OrdinalIgnoreCase) >= 0)
                return ReportStatus.NeedsActivation;
        }
        catch (SerializationException) { }
        catch (XmlException) { }
        return ReportStatus.Unconfirmed;
    }
}
