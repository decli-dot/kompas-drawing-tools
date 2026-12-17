using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace KompasDrawingTools;

// KOMPAS paginates a fixed frame after a native edit. Refit the existing text when the
// editor returns to a drawing formatted in this session, including an immediate save.
internal sealed class DemandFrameMonitor : IDisposable
{
    private static readonly Guid FileNotify = new Guid("324C1A45-67AD-41FB-BE57-624F930646F1");
    private readonly DemandFrameHistory files = new();
    private string? saveTarget;
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 700 };
    private readonly Action<string> reportError;
    private KompasDrawing? drawing;
    private DemandFrame? frame;
    private object? source;
    private volatile bool pending, closed, saved;
    private int checking;
    private string? message;

    private delegate bool Notification();
    private delegate bool BeforeSave(string name);

    internal DemandFrameMonitor(Action<string> reportError)
    {
        this.reportError = reportError;
        timer.Tick += (_, _) => Tick();
    }

    internal void Watch(KompasDrawing document, DemandFrame fitted)
    {
        Detach();
        try
        {
            drawing = document.Retain();
            frame = fitted.Copy();
            source = drawing.EventSource;
            // DISPIDs from ksDocumentFileNotify in the installed SDK.
            ComEventsHelper.Combine(source, FileNotify, 2, new Notification(OnClose));
            ComEventsHelper.Combine(source, FileNotify, 3, new BeforeSave(OnSave));
            ComEventsHelper.Combine(source, FileNotify, 4, new Notification(OnSaved));
            ComEventsHelper.Combine(source, FileNotify, 5, new Notification(OnActivate));
            Remember();
            timer.Start();
        }
        catch
        {
            // Subscription may have failed halfway through. The drawing itself
            // has already been verified and must not be written a second time.
            timer.Stop();
            Detach();
            throw;
        }
    }

    private void Remember()
    {
        if (frame != null && drawing != null) files.Remember(drawing.PathName, frame);
    }

    private bool OnActivate() { pending = true; return true; }
    private bool OnClose() { closed = true; return true; }
    private bool OnSaved()
    {
        // Save As can be followed by Close before the next UI tick.
        // Cache the confirmed target now, without calling across apartments.
        string? name = Interlocked.Exchange(ref saveTarget, null);
        var fitted = frame;
        if (fitted != null && name != null && name.EndsWith(".cdw", StringComparison.OrdinalIgnoreCase))
            files.Remember(name, fitted);
        saved = true;
        return true;
    }
    private bool OnSave(string name)
    {
        Interlocked.Exchange(ref saveTarget, name);
        // An edit can go straight to Save without reactivating the document.
        // Check the tracked CDW synchronously, before KOMPAS serializes its pages.
        if (pending || name?.EndsWith(".cdw", StringComparison.OrdinalIgnoreCase) == true)
            CheckFrame(source);
        return true;
    }

    private void CheckFrame(object? eventSource = null)
    {
        if (Interlocked.CompareExchange(ref checking, 1, 0) != 0) return;
        try
        {
            if (closed || drawing == null || frame == null) return;
            pending = false;
            using var proxy = eventSource == null ? null : KompasDrawing.FromEventSource(eventSource);
            (proxy ?? drawing).RefitEditedDemand(frame);
        }
        catch (Exception e)
        { Interlocked.Exchange(ref message, "Размещение ТТ: " + e.Message); }
        finally { Volatile.Write(ref checking, 0); }
    }

    private void Tick()
    {
        if (Volatile.Read(ref checking) != 0) return;
        var notice = Interlocked.Exchange(ref message, null);
        if (notice != null) reportError(notice);
        try
        {
            if (closed) Detach();
            if (saved) { saved = false; Remember(); }
            if (drawing != null && drawing.Active)
            {
                if (pending) CheckFrame();
                return;
            }
            // Rebind a reopened copy without applying the template or changing other drawings.
            using var active = KompasDrawing.Connect();
            var known = files.Find(active.PathName);
            if (known != null)
            {
                Watch(active, known);
                CheckFrame();
            }
        }
        catch (UserInputException) { } // No active drawing in the text editor.
        catch (COMException) { Detach(); } // Document or KOMPAS has closed.
        catch (Exception error)
        {
            timer.Stop();
            Detach();
            reportError("Автоматическая подстройка рамки остановлена. " + error.Message);
        }
    }

    private void Detach()
    {
        var current = source;
        source = null;
        if (current != null)
        {
            void Remove(int id, Delegate handler)
            {
                try { ComEventsHelper.Remove(current, FileNotify, id, handler); }
                catch (Exception ex) when (ex is COMException or InvalidComObjectException or ArgumentException)
                { /* A closed document can have disconnected individual handlers. */ }
            }
            Remove(2, new Notification(OnClose));
            Remove(3, new BeforeSave(OnSave));
            Remove(4, new Notification(OnSaved));
            Remove(5, new Notification(OnActivate));
            try { Marshal.ReleaseComObject(current); }
            catch (InvalidComObjectException) { }
        }
        drawing?.Dispose();
        drawing = null;
        frame = null;
        saveTarget = null;
        closed = pending = saved = false;
    }

    public void Dispose()
    {
        timer.Dispose();
        Detach();
    }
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
