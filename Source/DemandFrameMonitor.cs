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
    private readonly Dictionary<string, DemandFrame> files = new Dictionary<string, DemandFrame>(StringComparer.OrdinalIgnoreCase);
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
        drawing = document.Retain();
        frame = fitted;
        Remember();
        source = drawing.EventSource;
        // DISPIDs from ksDocumentFileNotify in the installed SDK.
        ComEventsHelper.Combine(source, FileNotify, 2, new Notification(OnClose));
        ComEventsHelper.Combine(source, FileNotify, 3, new BeforeSave(OnSave));
        ComEventsHelper.Combine(source, FileNotify, 4, new Notification(OnSaved));
        ComEventsHelper.Combine(source, FileNotify, 5, new Notification(OnActivate));
        timer.Start();
    }

    private void Remember()
    {
        string? name = drawing?.PathName;
        if (!string.IsNullOrEmpty(name) && frame != null) files[name!] = frame;
    }

    private bool OnActivate() { pending = true; return true; }
    private bool OnClose() { closed = true; return true; }
    private bool OnSaved() { saved = true; return true; }
    private bool OnSave(string name)
    {
        if (pending) CheckFrame(source);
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
        catch (Exception e) when (e is COMException || e is UserInputException)
        { Interlocked.Exchange(ref message, "Размещение ТТ: " + e.Message); }
        finally { Volatile.Write(ref checking, 0); }
    }

    private void Tick()
    {
        if (Volatile.Read(ref checking) != 0) return;
        var error = Interlocked.Exchange(ref message, null);
        if (error != null) reportError(error);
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
            if (files.TryGetValue(active.PathName, out var known))
            {
                Watch(active, known);
                CheckFrame();
            }
        }
        catch (UserInputException) { } // No active drawing in the text editor.
        catch (COMException) { Detach(); } // Document or KOMPAS has closed.
    }

    private void Detach()
    {
        if (source != null)
        {
            try
            {
                ComEventsHelper.Remove(source, FileNotify, 2, new Notification(OnClose));
                ComEventsHelper.Remove(source, FileNotify, 3, new BeforeSave(OnSave));
                ComEventsHelper.Remove(source, FileNotify, 4, new Notification(OnSaved));
                ComEventsHelper.Remove(source, FileNotify, 5, new Notification(OnActivate));
            }
            catch (COMException) { }
            Marshal.ReleaseComObject(source);
            source = null;
        }
        drawing?.Dispose();
        drawing = null;
        frame = null;
        closed = pending = saved = false;
    }

    public void Dispose()
    {
        timer.Dispose();
        Detach();
    }
}
