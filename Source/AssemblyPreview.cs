using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview : Control
{
    private readonly System.Windows.Forms.Timer delay = new() { Interval = 130 };
    private readonly System.Windows.Forms.Timer settle = new() { Interval = 125 };
    private readonly CommandButton expand = new("Расширить", style: CommandStyle.Quiet);
    private readonly CommandButton fit = new("Вписать модель", style: CommandStyle.Quiet) { CompactGlyph = "" };
    private readonly ToolTip fitHint = new();
    // A hidden drawing can momentarily be KOMPAS's ActiveDocument.
    // Serialize CAD operations and give the selected row the next slot.
    internal readonly AssemblyWorker Worker = new();
    private TaskCompletionSource<bool>? waiting;
    internal Task? PendingPreview => waiting?.Task;

    private void ReleasePreview()
    {
        var pending = waiting;
        waiting = null;
        pending?.TrySetResult(true);
    }
    private readonly Dictionary<ComponentRow, PreviewMesh> cache = new();
    private readonly LinkedList<ComponentRow> recent = new();
    private int cachedTriangles;
    private AssemblyComposition? tree;
    private ComponentRow? item;
    private CancellationTokenSource? request;
    private Bitmap? frame;
    private PreviewMesh? frameSource;
    private FrameJob? rendering;
    private bool frameNeeded=true, renderingMotion;
    private PreviewMesh? mesh;
    private string note = "";
    private bool paused, attempted, moving, expanded;
    private Quaternion orientation;
    private Matrix4x4 Rotation => Matrix4x4.CreateFromQuaternion(orientation);
    private Vector3 pivot;
    private Vector2 span, pan;
    private float zoom;
    private Point last;
    private MouseButtons drag;
    private float PreviewScale => this.Dp(96) / 96f;
    private int Px(int value) => this.Dp(value);
    private bool captionBelow;
    internal bool CaptionBelow
    {
        set
        {
            if (captionBelow == value) return;
            captionBelow = value;
            LocateButtons();
            Redraw();
        }
    }
    private bool ShowTitle => !captionBelow && Height>=Px(205);
    private int PreviewHead => (ShowTitle ? Px(68) : Px(6)) +
        (item?.CanDxf==true || item?.CanIges==true ? Px(36) : 0);
    private Rectangle Area
    {
        get
        {
            if (Flat) return sheetArea;
            int margin=Px(6), head=PreviewHead;
            int foot=Px(39)+(Height<Px(260) ? 0 : TubeTextHeight);
            return new Rectangle(margin,head,Width-margin*2,Height-head-foot);
        }
    }

    internal event EventHandler? ExpandRequested;
    internal void ToggleExpand() => ExpandRequested?.Invoke(this, EventArgs.Empty);
    internal bool Ready => Flat ? sheet != null : mesh != null;
    internal bool WaitingForAssembly { get; set; }
    private int buildingSheets;
    internal bool BuildingSheet => buildingSheets > 0;
    internal event Action? SheetClosed;
    internal event Action? BendNoticeChanged;
    internal bool ShowsBendNotice { get; private set; }
    internal bool Interactive => Ready;
    internal bool Expanded
    {
        get => expanded;
        set
        {
            expanded = value;
            expand.Text = value ? "К дереву" : "Расширить";
            LocateButtons();
            Fit();
        }
    }

    internal bool Paused
    {
        set
        {
            if (paused == value) return;
            paused = value;
            if (paused) Cancel();
            Schedule();
        }
    }

    internal AssemblyPreview()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        AccessibleName = "Предпросмотр компонента";
        DoubleBuffered = ResizeRedraw = true;
        BackColor = Subtle;
        Controls.Add(expand);
        Controls.Add(fit);
        ConfigureSheet();
        expand.Click += (_, _) => ToggleExpand();
        fit.Click += (_, _) => { Fit(); if (Flat) Focus(); };
        delay.Tick += (_, _) => { delay.Stop(); Start(); };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            moving = false;
            if (!Capture) KeepInView();
            Redraw();
        };
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
            {
                Cancel();
                CancelFrame();
            }
            Schedule();
        };
        LocateButtons();
    }

    internal void SetItem(AssemblyComposition? source, ComponentRow? component, ExportOptions options = ExportOptions.None)
    {
        options &= SheetGeometryCache.ProjectionFlags | ExportOptions.Tube;
        if (item == component && source == tree && !(component?.NeedsPreparation==true && sheetOptions!=options))
        {
            if (sheetOptions != options)
            {
                var previous=PreviewOptions;
                sheetOptions = options;
                previewOverride = null;
                if (ApplyChamferVisibility(previous)) return;
                sheet = null;
                tubePicture = null;
                if (TubeMode != 0) SelectTube(TubeMode == 2 && options == 0 ? 1 : TubeMode);
                if (Flat) { SetTool(Instrument.None); SwitchPreview(); }
            }
            return;
        }
        Cancel();
        if (tree != source)
        {
            cache.Clear();
            recent.Clear();
            cachedTriangles = 0;
        }
        tree = source;
        item = component;
        sheetOptions = options;
        sheet = null;
        tubePicture = null;
        tubeMode = 0;
        ResetSheetTools();
        LocateButtons();
        AccessibleDescription = item?.Description ?? "";
        attempted = false;
        note = "";
        mesh = null;
        if (component != null && cache.TryGetValue(component, out mesh))
        {
            recent.Remove(component);
            recent.AddLast(component);
        }
        ResetView();
        Schedule();
    }

    private void Remember(ComponentRow row, PreviewMesh data)
    {
        int count = data.Indices.Count / 3;
        while (recent.First != null && (cachedTriangles + count > 2_200_000 || recent.Count >= 50))
        {
            var first = recent.First.Value;
            recent.RemoveFirst();
            cachedTriangles -= cache[first].Indices.Count / 3;
            cache.Remove(first);
        }
        recent.AddLast(row);
        cache.Add(row, data);
        cachedTriangles += count;
    }

    private void Schedule()
    {
        if (IsDisposed || Disposing) return;
        fit.Enabled = Ready;
        LocateButtons();
        Cursor = Ready ? Flat && tool != Instrument.None ? Cursors.Cross : Cursors.Hand : Cursors.Default;
        if (!paused && Visible && item != null && !Ready && !attempted && request == null)
        {
            // A sample tree has no live document. A COM lookup here could block
            // the next read on the shared STA behind an unrelated editor.
            if (tree == null || tree.Reference == 0) note = "Откройте модель в КОМПАСе.";
            else
            {
                waiting ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                // A 3D lookup can be cancelled during traversal. Leave a
                // longer pause before starting a private DXF or IGES copy.
                delay.Interval=Flat || TubeMode!=0 ? 130 : 85;
                delay.Start();
            }
        }
        Invalidate();
    }

    private void Cancel()
    {
        delay.Stop();
        request?.Cancel();
        request?.Dispose();
        request = null;
        ReleasePreview();
    }

    private void Start()
    {
        var row = item;
        var snapshot = tree;
        if (!Visible || paused || row == null || snapshot == null || request != null || Ready) return;
        var job = request = new CancellationTokenSource();
        var token = job.Token;
        bool unfold = Flat;
        var currentModel = unfold ? mesh : null;
        int tube = TubeMode;
        var flags = PreviewOptions;
        int turn=turns;
        var selectedEdge=rememberedDatum;
        if (unfold || tube != 0) buildingSheets++;
        note = unfold ? "Построение развёртки…" : tube != 0 ? "Подготовка IGES…" : "Загрузка 3D…";
        Invalidate();
        Worker.Post(() =>
        {
            using var trace = SessionDiagnostics.Begin(unfold ? "Предпросмотр развёртки" : tube != 0 ? "Предпросмотр IGES" : "Предпросмотр 3D");
            PreviewMesh? data = null;
            SheetPicture? picture = null;
            ExportResult? tubeResult = null;
            string error = "";
            bool sessionError = false;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Exception? failure = null;
            try
            {
                token.ThrowIfCancellationRequested();
                var session = Worker.Connect();
                if (unfold)
                    // The viewer always owns the full drawing. The exporter
                    // still applies the file option on its separate snapshot.
                    picture = new SheetPicture(session.PreviewSheet(snapshot, row, flags & ~ExportOptions.HideChamferLines, interactive: true,
                        currentModel: currentModel, token: token), row, turn, selectedEdge);
                else if (tube != 0)
                {
                    tubeResult = session.PreviewTube(snapshot, row, flags, token);
                    data = tube == 2 ? tubeResult.Changes : tubeResult.Solid;
                }
                else data = session.ReadPreview(snapshot, row, token);
            }
            catch (OperationCanceledException ex) { failure = ex; return; }
            catch (Exception ex) when (AssemblyUnavailableException.Shared(ex))
            {
                failure = ex;
                sessionError = true;
                error = AssemblyUnavailableException.Explain(ex);
            }
            catch (Exception ex)
            {
                failure = ex;
                error = ex is UserInputException ? ex.Message : unfold ? "Развёртка недоступна. " + ex.Message :
                    "3D недоступно. Проверьте активную сборку.";
            }
            finally
            {
                SessionDiagnostics.Finish(unfold ? "Предпросмотр DXF" : tube != 0 ? "Предпросмотр IGES" : "Предпросмотр 3D", timer.Elapsed, failure);
                if (unfold || tube != 0)
                {
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (--buildingSheets == 0) SheetClosed?.Invoke();
                        }));
                    }
                    catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
                }
            }
            try
            {
                if (!token.IsCancellationRequested) BeginInvoke(new Action(() =>
                {
                    if (job != request || IsDisposed) return;
                    request = null;
                    ReleasePreview();
                    job.Dispose();
                    attempted = true;
                    if (unfold)
                    {
                        sheet=picture;
                        ApplySheetTools();
                        if (picture!=null) SheetLayersReady?.Invoke(row,picture.HasChamfers);
                    }
                    else mesh = data;
                    if (tube != 0) tubePicture = tubeResult;
                    else if (data != null) Remember(row, data);
                    note = error;
                    if (!unfold) ResetView();
                    Schedule();
                    if (unfold && !sessionError && flags == sheetOptions)
                        SheetStatus?.Invoke(row,ReviewIssue.InspectionFailure(picture?.Warning ?? error,failure));
                }));
            }
            catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
        });
    }

    private void ResetView()
    {
        orientation = mesh == null ? Quaternion.Identity : Quaternion.CreateFromRotationMatrix(MeshRenderer.InitialView(mesh));
        Fit();
    }

    private void Fit()
    {
        if (mesh != null) (pivot, span) = MeshRenderer.Fit(mesh, Rotation);
        zoom = 1;
        pan = Vector2.Zero;
        moving = false;
        settle.Stop();
        Redraw();
    }

    // Keep the pivot and scale fixed while dragging. Once released, only
    // correct actual clipping and respect any deliberate zoom or pan.
    private void KeepInView()
    {
        var area = Area;
        if (Flat || mesh == null || zoom != 1 || pan != Vector2.Zero || area.Width <= 0 || area.Height <= 0) return;
        var (center, extent) = MeshRenderer.Fit(mesh, Rotation);
        var offset = Vector3.Abs(Vector3.Transform(center - pivot, Rotation));
        float scale = Math.Min(area.Width / span.X, area.Height / span.Y);
        if ((extent.X + 2 * offset.X) * scale <= area.Width &&
            (extent.Y + 2 * offset.Y) * scale <= area.Height) return;
        pivot = center;
        span = Vector2.Max(extent, new Vector2(area.Width / scale, area.Height / scale));
    }

    private void Redraw(bool fast = false)
    {
        if (Flat && Visible && tool!=Instrument.Base && fit.Visible!=ViewMoved) LocateButtons();
        if (fast)
        {
            moving = true;
            settle.Stop();
            settle.Start();
        }
        frameNeeded=true;
        // Keep one moving frame in flight. Replacing it for every mouse
        // event would starve the viewer until the user stopped dragging.
        if (!fast || !renderingMotion || frameSource!=mesh || Flat) CancelFrame();
        if (frameSource!=mesh || Flat)
        {
            frame?.Dispose();
            frame=null;
            frameSource=null;
        }
        Invalidate();
    }

    // The worker owns only the new bitmap. The displayed frame and the
    // pending job are both owned by the control's thread.
    private sealed class FrameJob
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Task<Bitmap> Result;

        internal FrameJob(Func<CancellationToken,Bitmap> draw)
        {
            var token = Stop.Token;
            Result = Task.Run(() => draw(token), token);
        }
    }

    private void CancelFrame()
    {
        if (rendering == null) return;
        rendering.Stop.Cancel();
        frameNeeded = true;
    }

    private void RenderFrame(PreviewMesh source, Size size)
    {
        if (!Visible || !IsHandleCreated || IsDisposed || Disposing) return;
        frameNeeded = false;
        frameSource = source;
        var rotation = Rotation;
        var center = pivot;
        var extent = span;
        var offset = pan;
        float factor = zoom;
        var paper = Subtle;
        bool motion = renderingMotion = moving;
        var job = rendering = new FrameJob(token => MeshRenderer.ScreenFrame(
            source, size, rotation, center, extent, offset, factor, paper, motion, token));

        // Painting can also run without a WinForms SynchronizationContext.
        // Do not rely on await to return to the owner of the GDI+ image.
        _ = job.Result.ContinueWith(_ =>
        {
            try { BeginInvoke(new Action(() => PresentFrame(job))); }
            catch (InvalidOperationException)
            {
                // The handle was destroyed. AbandonFrame owns the result.
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void PresentFrame(FrameJob job)
    {
        if (job != rendering) return;
        rendering = null;
        using var stop = job.Stop;
        try
        {
            var next = job.Result.GetAwaiter().GetResult(); // Already complete.
            if (stop.IsCancellationRequested || IsDisposed || Disposing || Flat || frameSource != mesh)
            {
                next.Dispose();
                return;
            }
            frame?.Dispose();
            frame = next;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is OutOfMemoryException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            if (!stop.IsCancellationRequested)
            {
                frame?.Dispose();
                frame = null;
            }
        }
        finally
        {
            if (!IsDisposed && !Disposing && Visible) Invalidate();
        }
    }

    private void AbandonFrame()
    {
        if (rendering is not { } job) return;
        rendering = null;
        frameNeeded = true;
        job.Stop.Cancel();
        // A queued BeginInvoke can be lost with the handle. Reclaim only the
        // unpublished result and never wait for the worker on the UI thread.
        _ = job.Result.ContinueWith(done =>
        {
            using var stop = job.Stop;
            if (done.Status == TaskStatus.RanToCompletion) done.Result.Dispose();
            else _ = done.Exception;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        AbandonFrame();
        base.OnHandleDestroyed(e);
    }

    private void LocateButtons()
    {
        string caption = Flat ? "Вписать лист" : "Вписать модель";
        if (fit.AccessibleName != caption)
        {
            fit.Text = fit.AccessibleName = caption;
            fitHint.SetToolTip(fit,caption);
        }
        LocateSheetButtons();
        if (!Flat)
        {
            expand.Font = fit.Font = this.UiFont(Width < Px(245) ? Small : Body);
            int y = Height - Px(37), available = Math.Max(2, Width - Px(4));
            int requested = TextRenderer.MeasureText(caption,fit.Font,Size.Empty,TextFormatFlags.NoPadding).Width + Px(18);
            int reserve = expand.GetPreferredSize(Size.Empty).Width;
            bool compact = requested + reserve > available;
            fit.Icon = compact ? Symbol.Fit : Symbol.None;
            int left = Math.Min(available-1, compact ? Math.Min(Px(40),available/2) : Math.Max(requested,available/2));
            fit.SetBounds(Px(2), y, left, Px(34));
            expand.SetBounds(fit.Right, y, available - left, Px(34));
        }
        bool notice = Flat && sheet?.CurrentIssue != null && noticeHeight > 0;
        if (notice != ShowsBendNotice)
        {
            ShowsBendNotice = notice;
            BendNoticeChanged?.Invoke();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LocateButtons();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LocateButtons();
        Redraw();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LocateButtons();
        Redraw();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (HandleSheetClick(e)) return;
        if (!Area.Contains(e.Location) || !Ready ||
            (e.Button != MouseButtons.Middle && e.Button != (Flat ? MouseButtons.Left : MouseButtons.Right))) return;
        last = e.Location;
        drag = e.Button;
        Capture = true;
        Focus();
        Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Flat && sheet != null && !Capture && sheet.Hover(e.Location, Area, tool))
        {
            ShowBendNotice();
            Invalidate();
        }
        if (!Capture || drag == MouseButtons.None || !Ready) return;
        var delta = new Vector2(e.X - last.X, e.Y - last.Y);
        if (drag == MouseButtons.Right)
        {
            var turn = Quaternion.CreateFromYawPitchRoll(delta.X * .011f, delta.Y * .011f, 0);
            orientation = Quaternion.Normalize(Quaternion.Concatenate(orientation, turn));
        }
        else pan += delta;
        last = e.Location;
        Redraw(true);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        drag = MouseButtons.None;
        Cursor = Ready ? Flat && tool != Instrument.None ? Cursors.Cross : Cursors.Hand : Cursors.Default;
        if (!moving) { KeepInView(); Redraw(); }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var area = Area;
        if (!Ready || !area.Contains(e.Location)) return;
        float next = Math.Max(.12f, Math.Min(Flat ? 500f : 30f, zoom * (float)Math.Pow(1.16, e.Delta / 120d)));
        var cursor = new Vector2(e.X - area.X - area.Width / 2f, e.Y - area.Y - area.Height / 2f);
        pan = cursor + (pan - cursor) * (next / zoom);
        zoom = next;
        Redraw(true);
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        ResetView();
        if (!Ready) { attempted = false; Schedule(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Flat ? Surface : Subtle);
        if (Width < 12 || Height < 12) return;
        using var line = new Pen(InterfaceStyle.Border);
        g.DrawRectangle(line, 0, 0, Width - 1, Height - 1);
        int pad = Px(6);
        void CaptionAt(string text, Font font, Color ink, int y, int h)
        {
            if (h <= 0) return;
            TextRenderer.DrawText(g, text, this.UiFont(font), new Rectangle(pad, y, Width - 2 * pad, h), ink,
                TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        }
        var area = Area;
        if (area.Width <= 0 || area.Height <= 0) return;
        if (item == null) { CaptionAt("Выберите компонент", Small, Muted, area.Y, area.Height); return; }
        if (Flat) DrawSheetChrome(g);
        else if (ShowTitle)
        {
            CaptionAt(item.DisplayName, Strong, Ink, pad, Px(37));
            CaptionAt(item.Marking, Small, Muted, Px(43), Px(24));
        }
        if (Flat && sheet != null)
        {
            sheet.Draw(g, area, zoom, pan, PreviewScale, DimensionsVisible);
            DrawSheetCaption(g);
        }
        else if (!Flat && mesh != null)
        {
            if (frameNeeded && rendering==null) RenderFrame(mesh,area.Size);
            if (frame!=null)
            {
                if (frame.Size==area.Size) g.DrawImageUnscaled(frame,area.Location);
                else
                {
                    // Preserve the aspect ratio while the window is being resized.
                    float fitScale=Math.Min((float)area.Width/frame.Width,(float)area.Height/frame.Height);
                    float w=frame.Width*fitScale,h=frame.Height*fitScale;
                    g.DrawImage(frame,area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
                }
            }
            else CaptionAt(rendering!=null ? "Отрисовка 3D…" : "Не удалось отобразить модель. Повторите попытку двойным щелчком.",
                Small,Muted,area.Y,area.Height);
            if (Height >= Px(260))
                CaptionAt(TubeCaption, Small, TubeMode == 2 || HasTubeSizes && tubePicture!.Warnings.Count>0 ?
                    Warning : Muted, area.Bottom, TubeTextHeight);
        }
        else CaptionAt(WaitingForAssembly ? "Для предпросмотра нажмите «К сборке»." :
            note.Length > 0 ? note : "Загрузка…", Small, Muted, area.Y, area.Height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cancel();
            AbandonFrame();
            Worker.Dispose();
            fitHint.Dispose();
            delay.Dispose();
            settle.Dispose();
            frame?.Dispose();
            frame=null;
            frameSource=null;
            cache.Clear();
            recent.Clear();
        }
        base.Dispose(disposing);
    }
}
