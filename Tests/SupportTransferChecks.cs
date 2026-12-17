using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private sealed class FilebinTransport : HttpMessageHandler
    {
        internal int Calls;
        internal bool Mismatch;
        internal HttpStatusCode Status = HttpStatusCode.Created;
        internal string Link = "";
        internal string Digest = "";
        internal byte[] Payload = Array.Empty<byte>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            var uri = request.RequestUri;
            Check(uri.Scheme=="https" && uri.Host=="filebin.net" && uri.Segments.Length==3 &&
                uri.Segments[2]=="assembly.zip" && uri.Query=="" && request.Method==HttpMethod.Post, "Fixed Filebin API");
            string id=uri.Segments[1].Trim('/');
            Check(Guid.TryParseExact(id,"N",out _), "Unique transfer bin");
            Link="https://filebin.net/"+id;
            var content=await request.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            Payload=content;
            using var sha=SHA256.Create();
            Digest=BitConverter.ToString(sha.ComputeHash(content)).Replace("-","").ToLowerInvariant();
            Check(content.Length==request.Content.Headers.ContentLength &&
                Digest==request.Headers.GetValues("Content-SHA256").Single(),"Upload checksum");
            Check(!Encoding.UTF8.GetString(content).Contains("Крышка") && BitConverter.ToUInt16(content,8)==99 &&
                (BitConverter.ToUInt16(content,6)&1)==1,"WinZip AES and private model names");
            using var zip=new ZipArchive(new MemoryStream(content),ZipArchiveMode.Read);
            Check(zip.Entries.Single().FullName=="Assembly.zip","A single opaque payload");
            string receipt="{\"bin\":{\"id\":\""+id+"\",\"expired_at\":\"2099-01-01T00:00:00Z\"},"+
                "\"file\":{\"filename\":\"assembly.zip\",\"bytes\":"+content.Length+
                ",\"sha256\":\""+(Mismatch ? "bad" : Digest)+"\"}}";
            return new HttpResponseMessage(Status){ Content=new StringContent(receipt) };
        }
    }

    private static void CheckSupportTransfer(string dir)
    {
        CheckSupportSelection(dir);
        var folder=Directory.CreateDirectory(Path.Combine(dir,"Support")).FullName;
        string root=Path.Combine(folder,"Бак.a3d"), part=Path.Combine(folder,"Крышка.m3d");
        string ext=Path.Combine(dir,"Крышка.m3d");
        File.WriteAllText(root,"root");
        File.WriteAllText(part,"body");
        File.WriteAllText(ext,"external");
        File.WriteAllText(Path.Combine(folder,"Другая.m3d"),"unrelated");
        var data=new AssemblyComposition();
        var product=data.Add(new ComponentRow{Kind=ComponentKind.Product,FileName=root});
        data.Add(new ComponentRow{Kind=ComponentKind.Part,FileName=part},product);
        var analysis=new AssemblyAnalysis(data);
        var plan=SupportModels.CollectAsync(analysis,CancellationToken.None).GetAwaiter().GetResult();
        plan.Add(part.ToUpperInvariant());
        plan.Add(ext);
        plan.Add(Path.Combine(folder,"файл.cdw"));
        plan.Add(root+"|локальная.m3d");
        plan.Add(Path.Combine(folder,"нет.m3d"));
        plan.Add(@"\\server\share\ignore.m3d");
        Check(plan.Files.Count==3 && plan.Missing.Count==2 && plan.Files.Count(f=>f.Outside)==1 &&
              plan.Files.Select(f=>f.Entry).Distinct().Count()==3 && plan.Files.All(f=>!f.Entry.Contains(dir)),
              "Transfer must deduplicate references, protect paths and avoid scanning neighbours");
        Reject(()=>SupportModels.Validate(plan.Files.Skip(1).ToArray()));
        using var transport=new FilebinTransport();
        using var client=new HttpClient(transport);
        string Send(SupportModels p,CancellationToken token=default) =>
            SupportTransfer.SendAsync(client,p.Files.ToArray(),null,token).GetAwaiter().GetResult();
        string answer=Send(plan);
        Check(answer.Contains(transport.Link) && answer.Contains(transport.Digest) && answer.Contains("Пароль ZIP"), "Verified receipt");
        string password=answer.Split(new[]{"\r\n"},StringSplitOptions.None).Single(line=>line.StartsWith("Пароль ZIP")).Split(' ').Last();
        using(var outer=new ICSharpCode.SharpZipLib.Zip.ZipFile(new MemoryStream(transport.Payload)) {Password=password})
        using(var inner=new MemoryStream())
        {
            Check(outer[0].AESKeySize==256,"AES-256 required");
            using(var source=outer.GetInputStream(0)) source.CopyTo(inner);
            inner.Position=0;
            using var zip=new ZipArchive(inner,ZipArchiveMode.Read);
            Check(zip.Entries.Count==plan.Files.Count,"Archive directory must be readable");
            foreach(var file in plan.Files)
            {
                using var original=zip.GetEntry(file.Entry)!.Open();
                using var stored=new MemoryStream();
                original.CopyTo(stored);
                Check(stored.ToArray().SequenceEqual(File.ReadAllBytes(file.Source)), "Restored model differs");
            }
        }
        transport.Mismatch=true;
        Reject(()=>Send(plan));
        transport.Status=HttpStatusCode.Redirect;
        Reject(()=>Send(plan));
        try { Send(plan,new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
        catch(OperationCanceledException) { }
        File.AppendAllText(part,"!");
        Reject(()=>Send(plan));
        Check(transport.Calls==3,"No upload after changes or cancellation");
        transport.Mismatch=false;
        transport.Status=HttpStatusCode.Created;
        var large=Path.Combine(folder,"Лимит.a3d");
        using (var file=File.Create(large)) file.SetLength(SupportModels.Limit);
        var exact=new SupportModels();
        exact.Add(large,true);
        Check(Send(exact).Contains(transport.Link), "Exactly 100 MB allowed");
        using (var file=File.OpenWrite(large)) file.SetLength(SupportModels.Limit+1);
        var over=new SupportModels();
        over.Add(large,true);
        Reject(()=>Send(over));
        Check(transport.Calls==4,"Over the limit must fail before upload");
        File.Delete(large);

        int tries=0;
        Check(KompasAssembly.WaitForModel(()=>++tries==1 ? null : "ok",default)=="ok" && tries==2,
            "Wait for the root after a transient null");
        tries=0;
        Check(KompasAssembly.WaitForModel(()=>++tries==1 ? throw new COMException("busy",unchecked((int)0x8001010A)) : "ok",default)=="ok",
            "Wait for a busy model");
        Check(KompasAssembly.MatchingRoot(root,root,false,false,false) &&
            !KompasAssembly.MatchingRoot(root,part,false,false,false) && !KompasAssembly.MatchingRoot(root,root,false,false,true) &&
            !KompasAssembly.MatchingRoot(root,root,false,true,false) && !KompasAssembly.MatchingRoot(root,root,true,false,false),
            "Do not read a subassembly or local part as the product");
        var error=new COMException("Private text "+dir,unchecked((int)0x80004005));
        Check(SupportDelivery.DnsFailure(new HttpRequestException("DNS",new WebException("dns",WebExceptionStatus.NameResolutionFailure))) &&
              !SupportDelivery.DnsFailure(new WebException("timeout",WebExceptionStatus.Timeout)), "DNS failure differs from an unconfirmed timeout");
        SessionDiagnostics.Com("MainTopPart",Stopwatch.GetTimestamp(),null,true);
        SessionDiagnostics.Finish("Чтение корня",TimeSpan.FromMilliseconds(234),error);
        string report=SessionDiagnostics.Snapshot();
        Check(report.Contains("MainTopPart") && report.Contains("0x80004005") && report.Contains("234 мс") &&
              !report.Contains("Private text") && !report.Contains(dir), "Bounded diagnostics omit exception text and paths");

        int uploads=0;
        using var form=new SupportTransferDialog(analysis,(files,progress,token)=>
        {
            uploads++;
            Check(files.Length==2,"Only selected CAD references");
            return Task.FromResult("Fake receipt");
        }) {Opacity=0,ShowInTaskbar=false};
        form.Show();
        var upload=Descendants(form).OfType<Button>().Single(b=>b.Text=="Загрузить на Filebin");
        var watch=Stopwatch.StartNew();
        while(!upload.Enabled && watch.Elapsed.TotalSeconds<5) { Application.DoEvents(); Thread.Sleep(5); }
        Check(upload.Enabled && uploads==0 && Descendants(form).OfType<ListView>().Single().CheckedItems.Count==2,
            "Listing a transfer does not send customer files");
        upload.PerformClick();
        Check(uploads==1 && form.Details=="Fake receipt","Explicit upload returned the receipt");
        form.Close();
        File.Delete(part);
        File.Delete(root);
        File.Delete(Path.Combine(folder,"Другая.m3d"));
        Directory.Delete(folder);
        Console.WriteLine("PASS: COM diagnostics, assembly recovery, encrypted Filebin transport, cancellation, selection and 100 MB boundary.");
    }
}
