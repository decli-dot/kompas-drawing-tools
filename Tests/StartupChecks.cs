using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;
using Issue = KompasDrawingTools.ComponentReport.Problem;
using Server = KompasDrawingTools.ComponentReport.Server;

internal static partial class Program
{
    private static void CheckStartup(string folder, string target, string json, byte[] file, Version version)
    {
        const string path = @"C:\Program Files\CAD\KOMPAS.exe";
        var cad = new Server(path, 23);
        var other = new Server(@"D:\CAD\KOMPAS.exe", 23);
        var old = new Server(path, 22);
        var ready = new ComponentReport(true, 528040, cad, cad, true);
        var pdf = new ComponentReport(true, 533320, cad, cad, false);
        var missing = new ComponentReport(true, 528040, default, default, null);
        Check(!FrameworkCheck.Supported(null) && !FrameworkCheck.Supported(0) &&
            !FrameworkCheck.Supported(528039) && FrameworkCheck.Supported(528040) &&
            FrameworkCheck.Supported(533320) && FrameworkCheck.Supported(600000), "Framework thresholds");
        Check(ComponentReport.ServerPath("\""+path+"\" /Automation")==path &&
            ComponentReport.ServerPath(path+" /Embedding")==path &&
            ComponentReport.ServerPath("KOMPAS.exe")==null &&
            ComponentReport.ServerPath(path+".old")==null &&
            ComponentReport.ServerPath(@"\\server\share\KOMPAS.exe")==null &&
            ComponentReport.ServerPath("\""+path)==null, "Local COM server path, arguments and malformed paths");
        Check(ready.Ready && !ready.Required && pdf.Issue==Issue.Pdf && !pdf.Required &&
            missing.Issue==Issue.Editor && new ComponentReport(true, null, cad, cad, true).Issue==Issue.Registry &&
            new ComponentReport(true, 528040, old, old, true).Issue==Issue.Version &&
            new ComponentReport(true, 528040, cad, other, true).Issue==Issue.Api &&
            new ComponentReport(true, 528040, default, default, true, cad).Issue==Issue.Api &&
            new ComponentReport(true, 528040, old, old, true, cad).Issue==Issue.Api &&
            new ComponentReport(true, 528040, old, cad, true).Issue==Issue.Api &&
            new ComponentReport(true, 528040, cad, cad, null).PdfUnknown &&
            new ComponentReport(true, 528040, default, cad, true).Issue==Issue.Api &&
            new ComponentReport(true, 528040, cad, default, true).Issue==Issue.Api &&
            new ComponentReport(true, 0, cad, cad, false).Issue==Issue.Runtime &&
            new ComponentReport(false, 0, cad, cad, true).Issue==Issue.Windows,
            "Component issue prioritization, API mismatch and optional PDF");

        void Pump(Func<bool> done)
        {
            var watch=Stopwatch.StartNew();
            while (!done() && watch.ElapsedMilliseconds<8000) { Application.DoEvents(); Thread.Sleep(5); }
            Check(done(),"Startup UI timeout");
        }
        CommandButton Button(Control form, string id) => Descendants(form).OfType<CommandButton>().Single(b=>b.Name==id);
        void VisibleActions(Control panel)
        {
            var actions=panel.Controls.OfType<CommandButton>().Where(b=>b.Visible).ToArray();
            foreach(var action in actions)
                Check(action.Width>=action.PreferredSize.Width && panel.ClientRectangle.Contains(action.Bounds) &&
                    !actions.Any(other=>other!=action && other.Bounds.IntersectsWith(action.Bounds)),
                    "Clipped or overlapping startup command "+action.Name);
        }
        // Application.DoEvents alone can remove the WinForms synchronization
        // context between clicks. Keep a real message loop for the whole flow.
        using var host=TestWindow(200,120);
        var previous=SynchronizationContext.Current;
        bool strict=Control.CheckForIllegalCrossThreadCalls;
        try
        {
            Control.CheckForIllegalCrossThreadCalls=true;
            Exception? error=null;
            host.Shown+=(_,_) =>
            {
                try { ExerciseWindows(); }
                catch (Exception ex) { error=ex; }
                finally { host.Close(); }
            };
            Application.Run(host);
            if (error!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
        finally
        {
            Control.CheckForIllegalCrossThreadCalls=strict;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        Console.WriteLine("PASS: first-run checks, remediation, optional PDF, startup download, cancellation, retry, busy state, F1 and deferral.");

        void ExerciseWindows()
        {
            using(var dialog=new PrerequisiteDialog(missing,()=>ready) { Opacity=0, ShowInTaskbar=false })
            {
                dialog.Show();
                var more=Button(dialog,"componentDetails");
                var help=Button(dialog,"componentHelp");
                Pump(()=>more.Visible && more.AccessibleName=="Все компоненты");
                Check(help.Visible && more.AccessibleName=="Все компоненты","First-run advice");
                dialog.Size=dialog.MinimumSize;
                VisibleActions(more.Parent!);
                more.PerformClick();
                Check(!help.Visible && Descendants(dialog).Count(c=>c.Visible &&
                    c.Name.StartsWith("componentValue",StringComparison.Ordinal))==5, "Show all component statuses");
                more.PerformClick();
                help.PerformClick();
                Check(more.Visible && more.AccessibleName=="Назад" && !help.Visible, "Recovery steps");
                typeof(PrerequisiteDialog).GetMethod("ProcessDialogKey",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .Invoke(dialog,new object[] { Keys.Escape });
                Check(help.Visible,"Escape navigates back");
                Button(dialog,"componentRetry").PerformClick();
                Pump(()=>Button(dialog,"componentClose").Text=="Открыть программу");
                Check(!more.Visible && !Button(dialog,"componentRetry").Visible,"Recheck completed");
                Button(dialog,"componentClose").PerformClick();
            }

            var server = new ReleaseServer { File=file, HoldDownload=true,
                Json="{\"body\":\"## Изменения\\n**Предпросмотр**\","+json.Substring(1) };
            using var client = new HttpClient(server);
            var store = new PreferencesStore(Path.Combine(folder,"startup.json"));
            var catalog = new CatalogStore(Path.Combine(folder,"startup.catalog.json"));
            int runs=0;
            ComponentReport Inspect() { Interlocked.Increment(ref runs); return ready; }
            using (var updates = new UpdateSession(client,target))
            using (var form = new MainForm(store,catalog,updates) { Opacity=0, ShowInTaskbar=false })
            {
                form.Show();
                Application.DoEvents();
                var view=Descendants(form).Single(c=>c.Name=="startupNotice");
                var about=Button(form,"about");
                var tabs=Descendants(form).OfType<WorkspaceTabs>().First();
                var previousBounds=tabs.Bounds;
                var task=form.StartChecksAsync(Inspect);
                Pump(()=>view.Visible && server.Calls==2);
                Check(!view.ContainsFocus && Button(view,"cancelDownload").Visible &&
                    !Button(view,"installUpdate").Visible && tabs.Bounds==previousBounds && view.Top>about.Bottom &&
                    updates.Notes=="Изменения\r\nПредпросмотр", "Anchored startup download, no shift or focus change");
                VisibleActions(view);
                Button(view,"cancelDownload").PerformClick();
                Pump(()=>task.IsCompleted);
                task.GetAwaiter().GetResult();
                Check(updates.DownloadCancelled && !updates.Ready && !updates.Busy && Button(view,"noticeAction").Visible,
                    "Cancelled download has a retry action");
                string stable=server.Json;
                server.Json="{}";
                Button(view,"noticeAction").PerformClick();
                Pump(()=>!updates.Busy);
                Check(updates.Error && updates.Available==version && updates.Notes.Length!=0 &&
                    Button(view,"noticeAction").Visible && !Button(view,"installUpdate").Visible,
                    "Metadata failure on retry must leave a recoverable notice without an install action");
                server.Json=stable;
                server.HoldDownload=false;
                Button(view,"noticeAction").PerformClick();
                Pump(()=>!updates.Busy);
                Check(updates.Available==version && updates.Ready && !updates.DownloadCancelled &&
                    Button(view,"installUpdate").Visible && !Button(view,"cancelDownload").Visible,
                    "Verified download replaces cancellation with a separate install command: " + updates.Status +
                    " | "+updates.Available+" | visible="+view.Visible+" | "+
                    string.Join(", ",view.Controls.Cast<Control>().Where(c=>c.Visible).Select(c=>c.Name)));
                form.Size=form.MinimumSize;
                Application.DoEvents();
                Check(view.Parent!.ClientRectangle.Contains(view.Bounds) && view.Right<=about.Right+form.Dp(8),
                    "Anchored startup notice fits narrow window");
                VisibleActions(view);
                var page=(AssemblyPage)tabs.TabPages[1];
                var operation=typeof(AssemblyPage).GetField("operation",BindingFlags.Instance|BindingFlags.NonPublic)!;
                using var busy=new CancellationTokenSource();
                operation.SetValue(page,busy);
                try { Pump(()=>!Button(view,"installUpdate").Visible); }
                finally { operation.SetValue(page,null); }
                Pump(()=>Button(view,"installUpdate").Visible);
                Button(view,"noticeLater").PerformClick();
                Check(!view.Visible && about.Highlight && updates.Ready && about.Text.Contains(version.ToString(3)),
                    "Deferring hides only the card and keeps the F1 badge");
                using var aboutDialog=new AboutDialog(SupportPage.Drawing,updates:updates) { Opacity=0, ShowInTaskbar=false };
                aboutDialog.Show(form);
                Application.DoEvents();
                aboutDialog.Size=aboutDialog.MinimumSize;
                Application.DoEvents();
                var components=Button(aboutDialog,"components");
                var location=aboutDialog.PointToClient(components.PointToScreen(Point.Empty));
                Check(aboutDialog.ClientRectangle.Contains(new Rectangle(location,components.Size)) &&
                    components.Width>=components.PreferredSize.Width && components.Height>=components.PreferredSize.Height,
                    "Component check button fits the shortest About window: "+location+" "+
                    components.Size+" / "+components.PreferredSize+" in "+aboutDialog.ClientRectangle);
                Check(Button(aboutDialog,"releaseNotes").Visible && Button(aboutDialog,"components").Visible &&
                    Button(aboutDialog,"updates").Icon==Symbol.Restart, "Notes, components and deferred installation in About");
                aboutDialog.Close();
            }
            Check(runs==1 && store.Load().ComponentsChecked, "Remember first-run inspection");
            server.Calls=0;
            server.Json=json.Replace("v"+version.ToString(3),"v"+SupportMail.Version);
            using (var updates = new UpdateSession(client,target))
            using (var form = new MainForm(store,catalog,updates) { Opacity=0, ShowInTaskbar=false })
            {
                form.Show();
                var task=form.StartChecksAsync(Inspect);
                Pump(()=>task.IsCompleted);
                task.GetAwaiter().GetResult();
                Check(runs==1 && server.Calls==1 && updates.UpToDate &&
                    !Descendants(form).Single(c=>c.Name=="startupNotice").Visible, "No repeated setup and silent current version");
            }
            using (var updates = new UpdateSession(client,target))
            using (var form = new MainForm(store,catalog,updates) { Opacity=0, ShowInTaskbar=false, JustUpdated=true })
            {
                updates.SetSource(folder);
                form.Show();
                var task=form.StartChecksAsync(Inspect);
                Pump(()=>task.IsCompleted);
                task.GetAwaiter().GetResult();
                var view=Descendants(form).Single(c=>c.Name=="startupNotice");
                Check(view.Visible && Button(view,"noticeLater").Text=="Закрыть" &&
                    !Button(view,"installUpdate").Visible && server.Calls==1 && !updates.Busy,
                    "Successful restart without polling GitHub in organization mode");
                Button(view,"closeNotice").PerformClick();
                Check(!view.Visible,"Close post-update confirmation");
            }
            server.Json=json;
            var fresh=new PreferencesStore(Path.Combine(folder,"startup-pdf.json"));
            using (var updates = new UpdateSession(client,target))
            using (var form = new MainForm(fresh,catalog,updates) { Opacity=0, ShowInTaskbar=false })
            {
                form.Show();
                var task=form.StartChecksAsync(()=>pdf);
                Pump(()=>task.IsCompleted);
                task.GetAwaiter().GetResult();
                var view=Descendants(form).Single(c=>c.Name=="startupNotice");
                Check(view.Visible && Button(view,"noticeAction").Text=="Все компоненты" &&
                    !Button(view,"installUpdate").Visible && updates.Ready && !fresh.Load().ComponentsChecked,
                    "Optional PDF advisory precedes ready update without blocking");
                VisibleActions(view);
                Button(view,"noticeLater").PerformClick();
                Check(fresh.Load().ComponentsChecked && view.Visible && Button(view,"installUpdate").Visible,
                    "Acknowledging the PDF advisory reveals the update");
            }
            server.HoldDownload=true;
            server.Calls=0;
            using (var updates = new UpdateSession(client,target))
            using (var form = new MainForm(store,catalog,updates) { Opacity=0, ShowInTaskbar=false })
            {
                form.Show();
                var pending=form.StartChecksAsync(Inspect);
                Pump(()=>server.Calls==2 && Button(form,"cancelDownload").Visible);
                form.StartChecksAsync(Inspect).GetAwaiter().GetResult();
                Button(form,"noticeLater").PerformClick();
                Check(updates.Busy && !Button(form,"cancelDownload").Visible && server.Calls==2,
                    "Hide keeps a single background transfer");
                form.Close();
                Pump(()=>pending.IsCompleted);
                pending.GetAwaiter().GetResult();
                Check(!updates.Ready && !updates.Busy && !Directory.EnumerateDirectories(folder,".kdt-update-*").Any(),
                    "Close during download leaves no staged file or UI callback");
            }
        }
    }
}
