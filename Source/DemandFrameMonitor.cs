using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Diagnostics;

namespace KompasDrawingTools;

// KOMPAS paginates a fixed frame after a native edit. Refit the existing text when the
// editor returns to a drawing formatted in this session, including an immediate save.
internal sealed class DemandFrameMonitor : IDisposable
{
    private readonly DemandFrameHistory files = new();
    private readonly FrameQueue queue;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 700 };
    private readonly Action<string> reportError;
    private readonly Action<string> reportDeferred;
    private readonly FrameSaveNotices deferred = new();
    private readonly object gate = new();
    private readonly FrameSubscriptions<Registration> registrations = new();
    private readonly Func<KompasDrawing> connect;
    private Registration? current;
    private long version;
    private bool disposed, paused, reporting;
    private string? message;

    internal DemandFrameMonitor(Action<string> reportError,Action<string>? reportDeferred=null,
        Func<KompasDrawing>? connect=null)
    {
        this.reportError=reportError;
        this.reportDeferred=reportDeferred ?? reportError;
        this.connect=connect ?? KompasDrawing.Connect;
        queue=new FrameQueue(ex=>
        {
            lock (gate)
            {
                paused=true;
                message="Автоматическая подстройка рамки остановлена. "+ex.Message;
            }
        });
        timer.Tick+=(_,_) => Tick();
    }

    internal void Watch(KompasDrawing document,DemandFrame fitted)
    {
        // BeforeSave must be attached before the editor regains control. Switching
        // the polled document must not disconnect any of the other open drawings.
        string path=document.PathName;
        if (Subscribe(document,path,fitted)==null) return;
        files.Remember(path,fitted);
        ReleaseClosed();
        timer.Start();
        ReportDeferred();
    }

    // Only the polling STA supplies a version. A late lookup cannot supersede
    // a newer Watch or Activate, even if the active drawing changed twice.
    private Registration? Subscribe(KompasDrawing document,string path,DemandFrame frame,long? expected=null)
    {
        var candidate=new Registration(this,document,frame,path);
        bool installed=false;
        bool Stale() => disposed || candidate.Closed || expected.HasValue && version!=expected;
        Registration Select(Registration entry)
        {
            if (!expected.HasValue)
            {
                message=null;
                if (entry!=candidate) entry.Update(frame,path);
            }
            Activate(entry);
            return entry;
        }
        try
        {
            lock (gate)
            {
                if (Stale()) return null;
                if (registrations.Find(candidate.Source) is { } found) return Select(found);
            }
            candidate.Attach();
            if (expected.HasValue && !document.Active) return null;
            lock (gate)
            {
                if (Stale()) return null;
                var entry=registrations.Add(candidate.Source,candidate);
                installed=entry==candidate;
                return Select(entry);
            }
        }
        finally { if (!installed) candidate.Dispose(); }
    }

    // Called under gate. No COM operations, UI callbacks or waits are allowed here.
    private void Activate(Registration? entry)
    {
        if (current!=entry) message=null;
        current=entry;
        paused=false;
        version++;
    }

    private bool Live(Registration entry)
    {
        lock (gate) return !disposed && registrations.Contains(entry);
    }

    private void ReleaseClosed()
    {
        Registration[] retired;
        lock (gate) retired=registrations.Drain();
        foreach (var entry in retired) queue.Release(entry);
    }

    // A veto belongs to the drawing that raised BeforeSave. Deliver it on
    // the UI thread, outside the editor callback and outside the monitor lock.
    internal void ReportDeferred()
    {
        if (reporting) return;
        string? notice;
        lock (gate) notice=deferred.Take();
        if (notice==null) return;
        reporting=true;
        try { reportDeferred(notice); }
        finally { reporting=false; }
    }

    private void Tick()
    {
        if (reporting) return;
        ReleaseClosed();
        string? notice;
        lock (gate)
        {
            if (disposed) return;
            notice=message;
            message=null;
        }
        if (notice!=null) reportError(notice);
        ReportDeferred();
        lock (gate) if (disposed || paused) return;
        // No Active, PathName, connection, release or refit on the UI timer.
        queue.Poll(Poll);
    }

    private void Poll()
    {
        Registration? prior;
        long expected;
        lock (gate)
        {
            if (disposed || paused) return;
            prior=current;
            expected=version;
        }
        try
        {
            if (prior!=null)
            {
                try { if (prior.Poll()) return; }
                catch (Exception ex) when (ex is InvalidComObjectException ||
                    ex is COMException && AssemblyUnavailableException.Disconnected(ex))
                {
                    prior.Close();
                    lock (gate)
                    {
                        if (disposed || current!=null) return;
                        expected=version;
                    }
                }
            }
            lock (gate) if (disposed || version!=expected) return;
            using var active=connect();
            string path=active.PathName;
            var known=files.Find(path);
            if (known==null || !active.Active) return;
            Subscribe(active,path,known,expected)?.Refit();
        }
        catch (UserInputException) { } // No active drawing in the text editor.
        // A busy editor may reject a query. Keep all existing BeforeSave handlers.
        catch (COMException) { }
        catch (InvalidComObjectException) { }
        catch (Exception ex)
        {
            lock (gate)
            {
                if (disposed || version!=expected) return;
                paused=true;
                message="Автоматическая подстройка рамки остановлена. "+ex.Message;
            }
        }
    }

    public void Dispose()
    {
        Registration[] all;
        lock (gate)
        {
            if (disposed) return;
            disposed=true;
            current=null;
            all=registrations.Drain(includeLive:true);
        }
        timer.Dispose();
        foreach (var entry in all) queue.Release(entry);
        queue.Dispose();
        ReportDeferred();
    }

    private sealed class Registration : IDisposable
    {
        private static readonly Guid FileNotify = new("324C1A45-67AD-41FB-BE57-624F930646F1");
        private delegate bool Notification();
        private delegate bool BeforeSave(string name);
        private readonly DemandFrameMonitor owner;
        private DemandFrame frame;
        private readonly object source;
        // Constructed, queried and released only by the polling STA.
        private KompasDrawing? view;
        private string drawing;
        private string? saveTarget;
        private volatile bool pending,closed,saved;
        private int checking;
        internal bool Closed => closed;

        internal Registration(DemandFrameMonitor owner,KompasDrawing document,DemandFrame fitted,string path)
        {
            this.owner=owner;
            frame=fitted.Copy();
            drawing=string.IsNullOrWhiteSpace(path) ? document.Name : path;
            source=document.EventSource;
        }

        internal object Source => source;
        private bool attached;
        internal void Attach()
        {
            attached=true;
            ComEventsHelper.Combine(source,FileNotify,2,new Notification(OnClose));
            ComEventsHelper.Combine(source,FileNotify,3,new BeforeSave(OnSave));
            ComEventsHelper.Combine(source,FileNotify,4,new Notification(OnSaved));
            ComEventsHelper.Combine(source,FileNotify,5,new Notification(OnActivate));
        }

        internal void Update(DemandFrame fitted,string path)
        {
            Volatile.Write(ref frame,fitted.Copy());
            if (!string.IsNullOrWhiteSpace(path)) Volatile.Write(ref drawing,path);
        }

        private bool OnActivate()
        {
            lock (owner.gate)
            {
                if (!closed && owner.registrations.Contains(this))
                {
                    pending=true;
                    owner.Activate(this);
                }
            }
            return true;
        }

        private bool OnClose() { Close(); return true; }

        internal void Close()
        {
            lock (owner.gate)
            {
                closed=true;
                owner.registrations.Retire(this);
                if (owner.current==this) owner.Activate(null);
            }
        }

        private bool OnSaved()
        {
            // Save As followed by Close may arrive before another poll.
            var name=Interlocked.Exchange(ref saveTarget,null);
            if (name!=null)
            {
                lock (owner.gate) owner.deferred.Saved(this);
                if (name.EndsWith(".cdw",StringComparison.OrdinalIgnoreCase) && owner.Live(this))
                {
                    if (name.Contains("\\") || name.Contains("/")) Volatile.Write(ref drawing,name);
                    owner.files.Remember(name,frame);
                }
            }
            saved=true;
            return true;
        }

        private bool OnSave(string name)
        {
            // The editor can call back while another fit is still in COM.
            // Waiting here would deadlock the editor. Only defer a concurrent
            // save of this drawing, never an unrelated file or an old watch.
            if (closed || !owner.Live(this)) return true;
            bool native=string.IsNullOrWhiteSpace(name) || name.EndsWith(".cdw",StringComparison.OrdinalIgnoreCase);
            if ((pending || native) && !Refit(callback:true) && native)
            {
                lock (owner.gate)
                {
                    if (closed || owner.disposed || !owner.registrations.Contains(this)) return true;
                    Interlocked.Exchange(ref saveTarget,null);
                    owner.deferred.Defer(this,Volatile.Read(ref drawing));
                    return false;
                }
            }
            Interlocked.Exchange(ref saveTarget,native ? name ?? "" : null);
            return true;
        }

        internal bool Poll()
        {
            if (Volatile.Read(ref checking)!=0) return true;
            view??=KompasDrawing.FromEventSource(source);
            if (saved)
            {
                saved=false;
                string name=view.PathName;
                if (!string.IsNullOrWhiteSpace(name)) Volatile.Write(ref drawing,name);
                if (owner.Live(this)) owner.files.Remember(name,frame);
            }
            if (!view.Active) return false;
            if (pending) Refit();
            return true;
        }

        internal bool Refit(bool callback=false)
        {
            if (Interlocked.CompareExchange(ref checking,1,0)!=0)
            {
                if (!callback) pending=true;
                return false;
            }
            var fitted=Volatile.Read(ref frame);
            try
            {
                if (closed || !owner.Live(this)) return true;
                pending=false;
                using var proxy=callback ? KompasDrawing.FromEventSource(source) : null;
                var target=proxy ?? (view??=KompasDrawing.FromEventSource(source));
                if (!callback && !target.Active) { pending=true; return true; }
                lock (owner.gate)
                    if (closed || owner.disposed || !owner.registrations.Contains(this) ||
                        !callback && owner.current!=this || !ReferenceEquals(frame,fitted)) return true;
                target.RefitEditedDemand(fitted);
            }
            catch (COMException ex) when (!callback && AssemblyUnavailableException.Shared(ex))
            {
                pending=true;
            }
            catch (Exception ex)
            {
                string text="Размещение ТТ: "+ex.Message;
                // Watch can replace the frame without replacing this subscription.
                lock (owner.gate)
                    if (owner.current==this && ReferenceEquals(frame,fitted)) owner.message=text;
            }
            finally { Volatile.Write(ref checking,0); }
            return true;
        }

        public void Dispose()
        {
            closed=true;
            void Remove(int id,Delegate handler)
            {
                try { ComEventsHelper.Remove(source,FileNotify,id,handler); }
                catch (Exception ex) when (ex is COMException or InvalidComObjectException or ArgumentException) { }
            }
            if (attached)
            {
                Remove(2,new Notification(OnClose));
                Remove(3,new BeforeSave(OnSave));
                Remove(4,new Notification(OnSaved));
                Remove(5,new Notification(OnActivate));
            }
            try { Marshal.ReleaseComObject(source); }
            catch (InvalidComObjectException) { }
            view?.Dispose();
        }
    }
}

// All operations run under the monitor lock. Match the editor's RCW by
// reference, never by a label or path. Unsubscribe on the polling STA after
// Close has returned. A stale Close cannot remove a new registration.
internal sealed class FrameSubscriptions<T> where T:class
{
    private readonly List<(object Source,T Entry)> live=new();
    private readonly List<T> retired=new();

    internal T? Find(object source)
    {
        foreach (var item in live) if (ReferenceEquals(item.Source,source)) return item.Entry;
        return null;
    }

    internal T Add(object source,T entry)
    {
        if (Find(source) is { } previous) return previous;
        live.Add((source,entry));
        return entry;
    }

    internal bool Contains(T entry) => live.Exists(item=>ReferenceEquals(item.Entry,entry));

    internal void Retire(T entry)
    {
        int index=live.FindIndex(item=>ReferenceEquals(item.Entry,entry));
        if (index<0) return;
        live.RemoveAt(index);
        retired.Add(entry);
    }

    internal T[] Drain(bool includeLive=false)
    {
        if (includeLive)
        {
            foreach (var item in live) retired.Add(item.Entry);
            live.Clear();
        }
        var entries=retired.ToArray();
        retired.Clear();
        return entries;
    }
}

// Access under the monitor lock. Independent registrations can have the
// same file name. A completed retry only cancels its own outstanding warning.
internal sealed class FrameSaveNotices
{
    private readonly Dictionary<object,string> pending=new();
    internal void Defer(object registration,string drawing) => pending[registration]=drawing;
    internal void Saved(object registration) => pending.Remove(registration);
    internal string? Take()
    {
        if (pending.Count==0) return null;
        string title=pending.Count==1 ? "Чертёж не сохранён." : "Чертежи не сохранены.";
        string drawings=string.Join(Environment.NewLine,pending.Values);
        pending.Clear();
        return title+" Во время сохранения выполнялась подстройка рамки ТТ.\r\n\r\n"+
            drawings+"\r\n\r\nПовторите сохранение в КОМПАСе.";
    }
}

// Independent apartment, unrelated to the assembly queue: a slow CAD query
// neither blocks drawing inputs nor accumulates missed timer intervals.
internal sealed class FrameQueue : IDisposable
{
    // This queue subscribes to documents owned by the user. Unlike the
    // assembly worker it never starts an editor and must not hold up exit.
    private readonly AssemblyWorker worker=new("КОМПАС — рамка ТТ",drainOnExit:false);
    private int outstanding;
    private readonly Action<Exception> onError;
    internal FrameQueue(Action<Exception> onError) => this.onError=onError;

    internal bool Poll(Action read)
    {
        if (Interlocked.Exchange(ref outstanding,1)!=0) return false;
        worker.Post(() =>
        {
            var watch=Stopwatch.StartNew();
            try { read(); }
            catch (Exception ex) { onError(ex); }
            finally
            {
                if (watch.ElapsedMilliseconds>=250)
                    SessionDiagnostics.Note($"Рамка ТТ · опрос · {watch.ElapsedMilliseconds} мс");
                Volatile.Write(ref outstanding,0);
            }
        });
        return true;
    }

    internal void Release(IDisposable subscription) => worker.Post(() =>
    {
        try { subscription.Dispose(); }
        catch (Exception e) { SessionDiagnostics.Note($"Рамка ТТ · отключение · 0x{e.HResult:X8}"); }
    });

    public void Dispose() => worker.Dispose();
}

// A tracked drawing is mutable. Each path owns a separate snapshot of
// the last saved placement, even after a series of Save As commands.
internal sealed class DemandFrameHistory
{
    private readonly Dictionary<string, DemandFrame> entries = new(StringComparer.OrdinalIgnoreCase);

    internal void Remember(string path, DemandFrame frame)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (entries) entries[path] = frame.Copy();
    }

    internal DemandFrame? Find(string path)
    {
        lock (entries) return entries.TryGetValue(path, out var saved) ? saved.Copy() : null;
    }
}
