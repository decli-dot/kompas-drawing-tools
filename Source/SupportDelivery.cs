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

internal enum ReportStatus { Accepted, NeedsActivation, RateLimited, TooLarge, Unconfirmed }

internal static class SupportDelivery
{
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
        => SubmitAsync(Client, area, description, files, token);

    internal static async Task<ReportStatus> SubmitAsync(HttpClient client, string area,
        string description, ReportAttachment[] files, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(description)) return ReportStatus.Unconfirmed;
        if (files.Sum(f => (long)f.Bytes.Length) > ReportAttachment.Limit) return ReportStatus.TooLarge;
        if (ReportAttachment.NeedsZip(files))
        {
            var bundle = await Task.Run(() => ReportAttachment.Bundle(files, token), token).ConfigureAwait(false);
            if (bundle.Bytes.Length > ReportAttachment.Limit) return ReportStatus.TooLarge;
            files = new[] { bundle };
        }
        // The AJAX endpoint acknowledges the text even when it drops all attachments.
        bool upload = files.Length != 0;
        string endpoint = upload ? "https://formsubmit.co/" : "https://formsubmit.co/ajax/";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint + SupportMail.Address);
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(upload ? 90 : 20));
        using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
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
