using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckCadQueues()
    {
        // Deliberately equal labels with different object identities, just as
        // two different open documents can both be named "Стенд.cdw".
        var sourceA=new string("Стенд.cdw".ToCharArray());
        var sourceB=new string("Стенд.cdw".ToCharArray());
        var subscriptions=new FrameSubscriptions<object>();
        var watchA=subscriptions.Add(sourceA,new object());
        var watchB=subscriptions.Add(sourceB,new object());
        Check(watchA!=watchB && subscriptions.Contains(watchA) && subscriptions.Contains(watchB) &&
            subscriptions.Add(sourceA,new object())==watchA && subscriptions.Find(sourceB)==watchB,
            "Switching drawings discarded or duplicated a BeforeSave registration");
        subscriptions.Retire(watchA);
        var reopened=subscriptions.Add(sourceA,new object());
        subscriptions.Retire(watchA);
        var retired=subscriptions.Drain();
        Check(reopened!=watchA && subscriptions.Find(sourceA)==reopened && subscriptions.Contains(watchB) &&
            !subscriptions.Contains(watchA) && retired.Length==1 && retired[0]==watchA,
            "A late Close removed a different registration");
        subscriptions.Retire(watchB);
        var remaining=subscriptions.Drain(includeLive:true);
        Check(remaining.Length==2 && Array.IndexOf(remaining,reopened)>=0 && Array.IndexOf(remaining,watchB)>=0 &&
            subscriptions.Drain(includeLive:true).Length==0 && subscriptions.Find(sourceA)==null,
            "A watcher was leaked or released twice at shutdown");

        var notices=new FrameSaveNotices();
        var first=new object();
        var second=new object();
        const string a=@"C:\Образцы\А\Стенд.cdw", b=@"C:\Образцы\Б\Стенд.cdw";
        notices.Defer(first,a);
        notices.Saved(second);
        var warning=notices.Take();
        Check(warning!=null && warning.Contains(a) && !warning.Contains(b) && warning.Contains("Повторите сохранение") &&
            notices.Take()==null,"A different drawing cleared or inherited the deferred-save warning");
        notices.Defer(first,a);
        notices.Defer(first,a);
        notices.Saved(first);
        Check(notices.Take()==null,"An immediate successful retry still requested another save");
        notices.Defer(first,a);
        notices.Defer(second,b);
        warning=notices.Take();
        Check(warning!=null && warning.Contains(a) && warning.Contains(b) && notices.Take()==null,
            "Closing or switching drawings lost a deferred save");

        using var entered=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        using var drained=new ManualResetEventSlim();
        using var error=new ManualResetEventSlim();
        using var control=new Control();
        var handle=control.Handle;
        using var frames=new FrameQueue(_=>error.Set());
        int ui=Thread.CurrentThread.ManagedThreadId;
        int calls=0;
        bool responsive=false,sta=false;
        try
        {
            Check(frames.Poll(() =>
            {
                Interlocked.Increment(ref calls);
                sta=Thread.CurrentThread.ManagedThreadId!=ui &&
                    Thread.CurrentThread.GetApartmentState()==ApartmentState.STA;
                entered.Set();
                if (!release.Wait(5000)) throw new TimeoutException();
                drained.Set();
            }),"Frame poll not started");
            Check(entered.Wait(3000) && sta,"Timer polled through the UI apartment");
            for (int n=0;n<25;n++) Check(!frames.Poll(()=>calls++),"Repeated poll while CAD is busy");
            control.BeginInvoke(new Action(()=>responsive=true));
            Application.DoEvents();
            Check(responsive && !drained.IsSet && !error.IsSet,"Blocked UI while polling the active document");
        }
        finally { release.Set(); }
        Check(drained.Wait(3000) && calls==1,"Lost frame check or unbounded queue");
        Check(SpinWait.SpinUntil(()=>frames.Poll(()=>throw new InvalidOperationException()),3000) &&
            error.Wait(3000),"Failed frame poll was not isolated");

        using (var polling=new FrameQueue(_=>error.Set()))
        {
            using var active=new ManualResetEventSlim();
            using var leave=new ManualResetEventSlim();
            using var finished=new ManualResetEventSlim();
            bool staysBackground=false;
            polling.Poll(()=>
            {
                active.Set();
                leave.Wait(5000);
                staysBackground=Thread.CurrentThread.IsBackground;
                finished.Set();
            });
            try
            {
                Check(active.Wait(3000),"No monitor thread");
                polling.Dispose();
            }
            finally { leave.Set(); }
            Check(finished.Wait(3000) && staysBackground,"A slow user document must not prevent process exit");
        }

        using var worker=new AssemblyWorker();
        using var closeStarted=new ManualResetEventSlim();
        using var finishClose=new ManualResetEventSlim();
        using var complete=new ManualResetEventSlim();
        var activity=new CadActivity { Worker=worker };
        int closer=0,reader=0;
        bool cleared=false;
        var now=Stopwatch.GetTimestamp();
        try
        {
            worker.QueueClose(() =>
            {
                closer=Thread.CurrentThread.ManagedThreadId;
                closeStarted.Set();
                finishClose.Wait(5000);
            });
            worker.Post(() =>
            {
                using var scope=activity.Observe();
                reader=Thread.CurrentThread.ManagedThreadId;
                cleared=!worker.Closing && activity.Describe(false,Stopwatch.GetTimestamp())==null;
                complete.Set();
            });
            Check(closeStarted.Wait(3000) && worker.Closing &&
                activity.Describe(false,now)?.Text.Contains(AssemblyWorker.ClosingStage)==true &&
                activity.Describe(true,now+3*Stopwatch.Frequency)?.Title=="Остановка" && !complete.IsSet,
                "Next operation hides the close stage or overtakes session shutdown");
            // Keep an outstanding request long enough to appear separately in diagnostics.
            Check(!complete.Wait(135),"Read started before shutdown");
        }
        finally { finishClose.Set(); }
        Check(complete.Wait(3000) && cleared && closer!=ui && reader==closer,"Delayed closure leaked onto next job");
        string details=SessionDiagnostics.Snapshot();
        Check(details.Contains("состав изделия · очередь") && details.Contains(AssemblyWorker.ClosingStage),
            "Missing queue or shutdown timing");
        Console.WriteLine("PASS: responsive UI on a stalled frame poll, skipped ticks, shutdown and queued read on separate STA.");
    }
}
