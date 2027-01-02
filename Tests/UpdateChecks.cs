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
        internal bool HoldDownload;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (Block) await Task.Delay(Timeout.Infinite, token);
            Check(request.Headers.Authorization == null && request.Headers.UserAgent.Count>0, "Anonymous GitHub requests");
            if (request.RequestUri.AbsoluteUri == GitHubRelease.Latest)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json, Encoding.UTF8, "application/json") };
            if (HoldDownload) await Task.Delay(Timeout.Infinite, token);
            if (Redirect != null && request.RequestUri.Host=="github.com")
                return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Redirect) } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File) };
        }
    }

    // A small managed EXE with a chosen assembly version. It is never executed.
    private static byte[] TestReleaseFile(string folder, Version version, string file = "candidate.exe")
    {
        var name = new AssemblyName("KompasDrawingTools") { Version = version };
        var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(name,AssemblyBuilderAccess.Save,folder);
        var module = assembly.DefineDynamicModule("candidate",file);
        var type = module.DefineType("Stub",TypeAttributes.Public);
        var method = type.DefineMethod("Main",MethodAttributes.Public | MethodAttributes.Static,typeof(void),Type.EmptyTypes);
        method.GetILGenerator().Emit(OpCodes.Ret);
        type.CreateType();
        assembly.SetEntryPoint(method,PEFileKinds.WindowApplication);
        if (file == ReleaseUpdates.FileName) assembly.DefineVersionInfoResource();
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
        CheckStartup(folder, target, json, file, v);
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

        string[] Contents() => Directory.GetFileSystemEntries(folder).OrderBy(p=>p).ToArray();
        string personalBackup=target+".bak";
        File.WriteAllBytes(personalBackup,original);
        var beforeUpdate=Contents();
        using (var staged=UpdateInstaller.Stage(target,v,digest,file))
        {
            string dir=Directory.GetDirectories(folder,".kdt-update-*").Single();
            Check((File.GetAttributes(dir) & FileAttributes.Hidden)!=0,"Pending update visible in Explorer");
            File.WriteAllBytes(Path.Combine(dir,"package.tmp"),original);
            Invalid(()=>staged.Replace(()=>true));
            Check(File.ReadAllBytes(target).SequenceEqual(original),"Recheck staging after download");
        }
        using (var staged=UpdateInstaller.Stage(target,v,digest,file))
        {
            bool tried=false;
            try { staged.Replace(()=>{tried=true;return false;}); }
            catch(IOException) when (tried) { }
            Check(tried && File.ReadAllBytes(target).SequenceEqual(original),"Failed startup rollback");
        }
        Check(Contents().SequenceEqual(beforeUpdate),"Rollback left update files behind");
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
            var transfer=session.CheckAsync();
            var down=new MouseEventArgs(MouseButtons.Left,1,4,4,0);
            var binding=BindingFlags.Instance|BindingFlags.NonPublic;
            typeof(CommandButton).GetMethod("OnMouseDown",binding)!.Invoke(button,new object[]{ down });
            Wait(transfer);
            CheckCard(Symbol.Restart);
            button.PerformClick();
            typeof(CommandButton).GetMethod("OnMouseUp",binding)!.Invoke(button,new object[]{ down });
            Check(about.DialogResult!=DialogResult.OK,"An in-flight cancellation gesture must not install the release");
            Check(session.Ready && session.Available==v && button.Text=="Установить и перезапустить" &&
                button.Parent!.ClientRectangle.Contains(button.Bounds),"Verified restart command inside About");
            about.Close();
            Check(session.Ready && File.ReadAllBytes(target).SequenceEqual(original),"Closing About must not install");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
        Check(Contents().SequenceEqual(beforeUpdate),"Closing without installation left update files behind");
        using (var staged=UpdateInstaller.Stage(target,v,digest,file))
            staged.Replace(()=>
            {
                string dir=Directory.GetDirectories(folder,".kdt-update-*").Single();
                Check(File.ReadAllBytes(Directory.GetFiles(dir).Single()).SequenceEqual(original) &&
                    File.ReadAllBytes(target).SequenceEqual(file),"Rollback image must survive until startup");
                return true;
            });
        Check(Contents().SequenceEqual(beforeUpdate) && File.ReadAllBytes(target).SequenceEqual(file) &&
            File.ReadAllBytes(personalBackup).SequenceEqual(original),"Replace only the current EXE without adding files");

        var next=new Version(v.Major,v.Minor,v.Build+1,0);
        byte[] newer=TestReleaseFile(folder,next,"next.exe");
        var beforeNext=Contents();
        using (var staged=UpdateInstaller.Stage(target,next,Hash(newer),newer))
        {
            string dir=Directory.GetDirectories(folder,".kdt-update-*").Single();
            string ticket=Path.GetFileName(dir).Substring(".kdt-update-".Length);
            File.Copy(target,Path.Combine(dir,Path.GetFileName(target)));
            staged.Replace(()=>null);
            Check(File.ReadAllBytes(Path.Combine(dir,"previous.tmp")).SequenceEqual(file),
                "Slow startup must not discard the rollback image or overwrite a running app");
            ShowAndCloseUpdatedWindow(target,ticket,delayed:true,expectUpdate:true);
            Check(Contents().SequenceEqual(beforeNext) && File.ReadAllBytes(target).SequenceEqual(newer),
                "A second update with a slow launch and immediate close left files behind");
        }
        CheckLegacyUpdateCleanup(target);
        Console.WriteLine("PASS: GitHub stable updates, redirect policy, digest, cancellation, About, in-place restart, legacy EXE backup cleanup and rollback.");
    }

    private static void ShowAndCloseUpdatedWindow(string target, string ticket, bool delayed=false, bool expectUpdate=false)
    {
        using var signal=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\KompasDrawingTools.Started."+ticket);
        using var form=TestWindow(240,150);
        bool newVersion=UpdateInstaller.TrackStartup(form,ticket,target);
        Check(newVersion==expectUpdate,"Only a verified first start should announce an installed update");
        if (delayed) signal.Dispose(); // The helper timed out before the window opened.
        form.Shown+=(_,_)=>form.Close();
        form.ShowDialog();
        if (!delayed) Check(signal.WaitOne(0),"Update helper did not receive the startup signal");
    }

    private static void CheckLegacyUpdateCleanup(string target)
    {
        string folder=Path.GetDirectoryName(target)!;
        string name=Path.GetFileName(target);
        string StageDir(string ticket) => Directory.CreateDirectory(Path.Combine(folder,".kdt-update-"+ticket)).FullName;
        string ticket=Guid.NewGuid().ToString("N");
        string dir=StageDir(ticket);
        byte[] previous=TestReleaseFile(dir,new Version(0,11,1,0),name);
        byte[] older=TestReleaseFile(folder,new Version(0,8,0,0),ReleaseUpdates.FileName);
        string recent=target+".0.11.1."+ticket.Substring(0,8)+".bak";
        string first=target+".0.8.0.0123abcd.bak";
        string second=target+".0.8.0.89abcdef.bak";
        File.WriteAllBytes(recent,previous);
        File.WriteAllBytes(first,older);
        File.WriteAllBytes(second,older);

        string rollback=Guid.NewGuid().ToString("N");
        File.Copy(UpdateInstaller.Executable,Path.Combine(StageDir(rollback),name));
        ShowAndCloseUpdatedWindow(target,rollback);
        Check(File.Exists(first) && File.Exists(second) && File.Exists(recent),
            "Restoring the installed version must not prune previous backups");

        byte[] changed=(byte[])previous.Clone();
        changed[changed.Length-1]^=1;
        string locked=target+".0.8.0.00000001.bak";
        string readOnly=target+".0.8.0.00000002.bak";
        string child=Directory.CreateDirectory(Path.Combine(folder,"older")).FullName;
        string nested=Path.Combine(child,Path.GetFileName(first));
        var keep=new (string Path,byte[] Contents)[]
        {
            (locked,older), (readOnly,older), (nested,older),
            (target+".0.8.0.00000003.bak",new byte[]{1,2,3}),
            (target+".0.8.0.00000004.bak",File.ReadAllBytes(typeof(Program).Assembly.Location)),
            (target+".0.11.1.aaaaaaaa.bak",changed),
            (target+".0.9.0.00000005.bak",older),
            (target+".0.8.0.1234567.bak",older),
            (target+".0.8.0.1234567z.bak",older),
            (target+".0.8.0.12345678.mine.bak",older),
            (target+".0.8.0.bak",older),
            (target+".00.8.0.11111111.bak",older),
            (Path.Combine(folder,"Другая.exe.0.8.0.0123abcd.bak"),older)
        };
        foreach (var backup in keep)
            if (backup.Path != locked) File.WriteAllBytes(backup.Path,backup.Contents);
        try
        {
            File.SetAttributes(readOnly,FileAttributes.ReadOnly);
            // Keep the fixture locked from its creation. Closing and immediately
            // reopening the file exclusively races other readers on Windows.
            using (var hold = File.Open(locked,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                hold.Write(older,0,older.Length);
                hold.Flush();
                ShowAndCloseUpdatedWindow(target,ticket);
            }
            Check(!Directory.Exists(dir) && !File.Exists(recent) && !File.Exists(first) && !File.Exists(second),
                "Remove this and earlier update backups after successful startup");
            foreach (var backup in keep)
                Check(File.ReadAllBytes(backup.Path).SequenceEqual(backup.Contents),"Unrelated or unavailable backup changed: "+backup.Path);
            Check(File.ReadAllBytes(target+".bak").SequenceEqual(File.ReadAllBytes(UpdateInstaller.Executable)),
                "A personal backup of the application was changed");
        }
        finally
        {
            if (File.Exists(readOnly)) File.SetAttributes(readOnly,FileAttributes.Normal);
            File.Delete(nested);
            Directory.Delete(child);
        }
    }
}
