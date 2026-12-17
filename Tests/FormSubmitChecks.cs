using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KompasDrawingTools;

internal static partial class Program
{
    // Synthetic HTTP responses only. No network traffic in the standard test suite.
    private sealed class FormTransport : HttpMessageHandler
    {
        internal WebExceptionStatus Failure = WebExceptionStatus.NameResolutionFailure;
        internal string Address = "104.21.1.2";
        internal int Attempts, Queries, Probes, Deliveries;
        internal bool Multipart, FailAfterPost, SlowFirstAddress, ProbeCancelled;
        internal string Domain = "formsubmit.co.";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Check(uri.Scheme == "https" && uri.IsDefaultPort, "HTTPS endpoint");
            if (request.Method == HttpMethod.Get)
            {
                Queries++;
                Check(uri.Host == "dns.google" && uri.Query == "?name=formsubmit.co&type=A&edns_client_subnet=0.0.0.0/0" &&
                    request.Content == null && request.Headers.Referrer == null, "Only the DNS query may leave for Google");
                string first = SlowFirstAddress ? "{\"name\":\"formsubmit.co.\",\"type\":1,\"data\":\"104.21.1.3\"}," : "";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "{\"Status\":0,\"Answer\":[" + first + "{\"name\":\"" + Domain + "\",\"type\":1,\"data\":\"" + Address + "\"}]}") };
            }
            if (request.Method == HttpMethod.Head)
            {
                Probes++;
                Check(request.Content == null && request.Headers.Host == "formsubmit.co" &&
                    uri.PathAndQuery == "/" && request.Headers.Referrer == null, "Public probes have no user content");
                if (SlowFirstAddress && uri.Host == "104.21.1.3")
                {
                    var stalled = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var registration = token.Register(() =>
                    {
                        ProbeCancelled = true;
                        stalled.TrySetCanceled();
                    });
                    return await stalled.Task.ConfigureAwait(false);
                }
                Check(uri.Host == Address, "Probe destination");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            Attempts++;
            if (uri.Host == "formsubmit.co")
                throw new HttpRequestException("Test", new WebException("Test", Failure));
            Deliveries++;
            Check(uri.Host == Address && request.Headers.Host == "formsubmit.co" && request.Method == HttpMethod.Post &&
                uri.PathAndQuery == (Multipart ? "/" : "/ajax/") + SupportMail.Address &&
                request.Headers.Referrer!.AbsoluteUri == ReleaseUpdates.ProjectUrl, "FormSubmit HTTPS destination");
            Check((await request.Content!.ReadAsStringAsync().ConfigureAwait(false)).Contains("SYNTHETIC"), "Request body recreated");
            if (FailAfterPost) throw new HttpRequestException("Timeout", new WebException("Test", WebExceptionStatus.Timeout));
            return Multipart
                ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(ReleaseUpdates.ProjectUrl) } }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"success\":true}") };
        }
    }

    private static void CheckFormSubmitFallback()
    {
        Check(SupportDelivery.DeliveryTimeout == TimeSpan.FromSeconds(90), "Uniform 90 second delivery timeout");
        ReportStatus Run(FormTransport transport, IWebProxy? proxy = null)
        {
            using var client = new HttpClient(transport);
            var files = transport.Multipart
                ? ReportAttachment.WithAnalysis(Array.Empty<ReportAttachment>(), "Example")
                : Array.Empty<ReportAttachment>();
            return SupportDelivery.SubmitAsync(client, "Другое", "SYNTHETIC", files, default, proxy).GetAwaiter().GetResult();
        }
        foreach (bool files in new[] { false, true })
        {
            var transport = new FormTransport { Multipart = files };
            Check(Run(transport) == ReportStatus.Accepted && transport.Deliveries == 1 &&
                transport.Queries == 1 && transport.Probes == 1, "Only one delivery after DNS failure");
        }
        var slow = new FormTransport { SlowFirstAddress = true };
        Check(Run(slow) == ReportStatus.Accepted && slow.Probes == 2 && slow.ProbeCancelled &&
            slow.Deliveries == 1, "A slow connection must not delay or duplicate the report");
        foreach (string ip in new[] { "0.0.0.0", "127.0.0.1", "10.1.1.1", "169.254.169.254", "192.168.1.2",
            "172.16.0.1", "100.64.0.1", "::1", "example.com", "224.0.0.1", "1.2.3.4:443" })
        {
            var blocked = new FormTransport { Address = ip };
            Check(Run(blocked) == ReportStatus.DnsFailure && blocked.Probes == 0 && blocked.Deliveries == 0,
                "Invalid resolver answer rejected");
        }
        var wrong = new FormTransport { Domain = "example.com." };
        Check(Run(wrong) == ReportStatus.DnsFailure && wrong.Probes == 0, "Unrelated DNS answer");
        var proxy = new FormTransport();
        Check(Run(proxy, new WebProxy("http://proxy.invalid:8080")) == ReportStatus.DnsFailure &&
            proxy.Queries == 0, "No fallback for proxied request");
        foreach (var failure in new[] { WebExceptionStatus.Timeout, WebExceptionStatus.TrustFailure,
            WebExceptionStatus.ConnectionClosed, WebExceptionStatus.ProxyNameResolutionFailure })
        {
            var failed = new FormTransport { Failure = failure };
            try { Run(failed); throw new InvalidOperationException("Failed request unexpectedly accepted"); }
            catch (HttpRequestException) { }
            Check(failed.Attempts == 1 && failed.Queries == 0, "Do not replay a failed POST or bypass a proxy");
        }
        var timeout = new FormTransport { FailAfterPost = true };
        try { Run(timeout); throw new InvalidOperationException("Timeout not reported"); }
        catch (HttpRequestException) { }
        Check(timeout.Deliveries == 1, "Never resend after a timeout");
        Console.WriteLine("PASS: DNS fallback, proxy handling, TLS host, one submission and 90 second timeout.");
    }
}
