using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private sealed class ReleaseServer : HttpMessageHandler
    {
        internal string Json = "";
        internal byte[] File = Array.Empty<byte>();
        internal string? Redirect;
        internal int Calls;
        internal bool Block;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (Block) await Task.Delay(Timeout.Infinite, token);
            Check(request.Headers.Authorization == null && request.Headers.UserAgent.Count>0, "Anonymous GitHub requests");
            if (request.RequestUri.AbsoluteUri == GitHubRelease.Latest)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json, Encoding.UTF8, "application/json") };
            if (Redirect != null && request.RequestUri.Host=="github.com")
                return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Redirect) } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File) };
        }
    }

    // A small managed EXE with a higher assembly version. It is never executed.
    private static byte[] TestReleaseFile(string folder, Version version)
    {
        string file = "candidate.exe";
        var name = new AssemblyName("KompasDrawingTools") { Version = version };
        var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(name,AssemblyBuilderAccess.Save,folder);
        var module = assembly.DefineDynamicModule("candidate",file);
        var type = module.DefineType("Stub",TypeAttributes.Public);
        var method = type.DefineMethod("Main",MethodAttributes.Public | MethodAttributes.Static,typeof(void),Type.EmptyTypes);
        method.GetILGenerator().Emit(OpCodes.Ret);
        type.CreateType();
        assembly.SetEntryPoint(method,PEFileKinds.WindowApplication);
        assembly.Save(file);
        return File.ReadAllBytes(Path.Combine(folder,file));
    }

    private static void CheckGitHubUpdates(string folder)
    {
        var v = new Version(ReleaseUpdates.Installed.Major+1,2,3,0);
        var tag = "v"+v.ToString(3);
        string target = Path.Combine(folder,"Моя копия.exe");
        File.Copy(UpdateInstaller.Executable,target);
        byte[] original = File.ReadAllBytes(target);
        var file = TestReleaseFile(folder,v);
        using var sha = SHA256.Create();
        string Hash(byte[] b) => BitConverter.ToString(sha.ComputeHash(b)).Replace("-","").ToLowerInvariant();
        var digest = Hash(file);
        string url=ReleaseUpdates.ReleasesUrl+"/download/"+tag+"/"+ReleaseUpdates.FileName;
        string json="{\"draft\":false,\"prerelease\":false,\"tag_name\":\""+tag+"\",\"assets\":[{\"name\":\""+
            ReleaseUpdates.FileName+"\",\"state\":\"uploaded\",\"size\":"+file.Length+",\"digest\":\"sha256:"+digest+
            "\",\"browser_download_url\":\""+url+"\"}]}";
        var server=new ReleaseServer { Json=json, File=file };
        using var client=new HttpClient(server);
        GitHubRelease? Read(string value)
        {
            server.Json=value;
            return GitHubRelease.CheckAsync(client,default).GetAwaiter().GetResult();
        }
        void Invalid(Action run)
        {
            try { run(); }
            catch(InvalidDataException) { return; }
            throw new InvalidOperationException("Unsafe update accepted");
        }
        Check(Read(json.Replace(tag,"v0.0.1"))==null && Read(json.Replace(tag,"v"+SupportMail.Version))==null,
            "Old and installed versions must not trigger downloads");
        Invalid(()=>Read(json.Replace("false","true")));
        Invalid(()=>Read(json.Replace("\"prerelease\":false","\"prerelease\":true")));
        Invalid(()=>Read(json.Replace(tag,tag+"-rc1")));
        Invalid(()=>Read(json.Replace("github.com/","github.com.example.org/")));
        Invalid(()=>Read(json.Replace(digest,"abc")));
        Invalid(()=>Read(json.Replace("uploaded","open")));
        Invalid(()=>Read(json.Replace("\"size\":"+file.Length,"\"size\":20000000")));
        var release=Read(json)!;
        Check(release.Version==v && release.Digest==digest,"Version and digest from the stable asset");
        byte[] Download()=>release.DownloadAsync(client,null,default).GetAwaiter().GetResult();
        server.Redirect="https://release-assets.githubusercontent.com.example.org/file";
        Invalid(()=>Download());
        server.Redirect="http://release-assets.githubusercontent.com/file";
        Invalid(()=>Download());
        server.Redirect="https://release-assets.githubusercontent.com/file";
        server.File=file.Skip(1).ToArray();
        Invalid(()=>Download());
        server.File=file;
        Check(Download().SequenceEqual(file),"GitHub asset redirect");
        Invalid(()=>UpdateInstaller.Stage(target,v,Hash(original),file));
        Invalid(()=>UpdateInstaller.Stage(target,v,digest,original));
        Invalid(()=>UpdateInstaller.Stage(target,v,Hash(original),original));
        Invalid(()=>UpdateInstaller.Stage(target,ReleaseUpdates.Installed,digest,file));

        string backup=target+".bak";
        using (var staged=UpdateInstaller.Stage(target,v,digest,file))
        {
            string dir=Directory.GetDirectories(folder,".kdt-update-*").Single();
            File.WriteAllBytes(Path.Combine(dir,"package.tmp"),original);
            Invalid(()=>staged.Replace(backup,()=>true));
            Check(File.ReadAllBytes(target).SequenceEqual(original),"Recheck staging after download");
        }
        using (var staged=UpdateInstaller.Stage(target,v,digest,file))
        {
            bool tried=false;
            try { staged.Replace(backup,()=>{tried=true;return false;}); }
            catch(IOException) when (tried) { }
            Check(tried && File.ReadAllBytes(target).SequenceEqual(original) && !File.Exists(backup),"Failed startup rollback");
        }
        void Wait(Task check)
        {
            var timer=Stopwatch.StartNew();
            while (!check.IsCompleted && timer.ElapsedMilliseconds<8000) { Application.DoEvents();Thread.Sleep(5); }
            Check(check.IsCompleted,"Update session timeout");
            check.GetAwaiter().GetResult();
        }
        var previousContext=SynchronizationContext.Current;
        try
        {
            using var session=new UpdateSession(client,target);
            using var about=new AboutDialog(SupportPage.Drawing,updates:session) { Opacity=0, ShowInTaskbar=false };
            about.Show();
            // Tests pump messages without Application.Run. Keep async UI changes
            // on the same thread and DPI as the dialog, as in the main program.
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            var commands=Descendants(about).OfType<CommandButton>().ToArray();
            var button=commands.Single(b=>b.Name=="updates");
            void CheckCard(Symbol icon)
            {
                var grid=button.Parent!;
                Check(button.Icon==icon && button.Width>=button.PreferredSize.Width &&
                    button.Height>=button.PreferredSize.Height && grid.ClientRectangle.Contains(button.Bounds) &&
                    grid.Controls.OfType<System.Windows.Forms.Label>().All(l=>!l.Bounds.IntersectsWith(button.Bounds)),
                    "About action clipped or overlapping the status: "+button.Text);
            }
            Check(button.Text=="Проверить обновления" &&
                commands.Single(b=>b.Name=="copyAddress").Icon==Symbol.Copy &&
                commands.Single(b=>b.Name=="reportIssue").Icon==Symbol.Bug &&
                about.CancelButton?.DialogResult==DialogResult.Cancel,"About commands and keyboard dismissal");
            CheckCard(Symbol.Refresh);
            int before=server.Calls;
            session.SetSource(folder);
            Wait(session.CheckAsync());
            Check(server.Calls==before && !session.Busy,"Local mode never polls a network source automatically");
            CheckCard(Symbol.Refresh);
            session.SetSource(null);
            server.Block=true;
            var pending=session.CheckAsync();
            var meter=Descendants(about).OfType<OperationMeter>().Single();
            Check(button.Text=="Отменить" && meter.Visible && meter.Running,"Check progress and cancellation");
            CheckCard(Symbol.Stop);
            button.PerformClick();
            Wait(pending);
            Check(!session.Ready && !session.Busy && !session.Error && !meter.Visible,"User cancellation");
            server.Block=false;
            server.Json=json.Replace(tag,"v"+SupportMail.Version);
            Wait(session.CheckAsync());
            Check(session.UpToDate && !session.Ready,"About shows the current version");
            CheckCard(Symbol.Refresh);
            server.Json=json.Replace(digest,"abc");
            Wait(session.CheckAsync());
            Check(session.Error && !session.UpToDate && !meter.Visible,"A failed check clears the success state");
            CheckCard(Symbol.Refresh);
            server.Json=json;
            Wait(session.CheckAsync());
            CheckCard(Symbol.Restart);
            Check(session.Ready && session.Available==v && button.Text=="Установить и перезапустить" &&
                button.Parent!.ClientRectangle.Contains(button.Bounds),"Verified restart command inside About");
            about.Close();
            Check(session.Ready && File.ReadAllBytes(target).SequenceEqual(original),"Closing About must not install");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
        Check(!Directory.EnumerateDirectories(folder,".kdt-update-*").Any(),"Temporary files left behind");
        using (var staged=UpdateInstaller.Stage(target,v,digest,file))
            staged.Replace(backup,()=>true);
        Check(File.ReadAllBytes(backup).SequenceEqual(original) && File.ReadAllBytes(target).SequenceEqual(file),
            "Only the portable executable should be replaced");
        Console.WriteLine("PASS: GitHub stable updates, redirect policy, digest, cancellation, About, restart and rollback.");
    }
}
