using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// UI thread only. The running clock is independent of COM callbacks. A moving
// band means the duration is unknown, the solid bar counts completed items.
internal sealed class OperationMeter : Control
{
    private readonly Stopwatch clock=new();
    private readonly Timer pulse=new() { Interval=50 };
    private readonly bool compact;
    private string stage="";
    private CadActivity? observed;
    private CadActivity.Notice? slowCall;
    private string series = "";
    private string announcedRemaining = "";
    private long firstTick, lastTick;
    private int initial;

    // The first row may use a larger font. Use one line if the full
    // notice fits, or there is not enough height above the progress bar.
    internal static int DetailTop(Size room, int fullWidth, int titleHeight, int detailHeight) =>
        fullWidth > room.Width && room.Height >= titleHeight + detailHeight
            ? (room.Height + titleHeight - detailHeight) / 2 : 0;

    internal static string Estimate(int completed, int count, long elapsedMs, long sinceLastMs)
    {
        if (completed < 2 || completed >= count || elapsedMs < 1500 || sinceLastMs < 0) return "";
        double mean = (double)elapsedMs / completed;
        if (sinceLastMs > Math.Max(3000, mean * 2)) return "";
        long seconds = (long)Math.Ceiling((mean * (count - completed) - sinceLastMs) / 1000);
        if (seconds < 2) return "";
        if (seconds < 60) return $"≈ {seconds} с";
        if (seconds < 3600) return $"≈ {(seconds + 30) / 60} мин";
        return $"≈ {seconds / 3600} ч {seconds % 3600 / 60} мин";
    }
    internal string Remaining => Running && !Cancelling && slowCall == null && !PercentOnly
        ? Estimate(done - initial, total - initial, lastTick - firstTick, clock.ElapsedMilliseconds - lastTick) : "";
    private int done,total;
    internal bool Running => clock.IsRunning;
    internal bool PercentOnly { get; set; }
    internal bool Cancelling { get; private set; }
    internal int? Percent => total>0 && !Cancelling ? (int)(100L*done/total) : null;
    internal string Counter => total>0 && !Cancelling ? $"{done} / {total}" : "";

    internal OperationMeter(bool compact=false)
    {
        this.compact=compact;
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        TabStop=false;
        AccessibleRole=AccessibleRole.ProgressBar;
        DoubleBuffered=ResizeRedraw=true;
        Visible=false;
        pulse.Tick+=(_,_) =>
        {
            var call = observed?.Describe(Cancelling, Stopwatch.GetTimestamp());
            if (call?.Text != slowCall?.Text)
            {
                slowCall = call;
                AccessibleName = call?.Text ?? stage;
            }
            var remaining = Remaining;
            if (remaining != announcedRemaining) DescribeProgress(remaining);
            Invalidate();
        };
    }

    internal void Start(string label,int count=0, CadActivity? observer=null)
    {
        observed = observer;
        slowCall = null;
        total = done = 0;
        Cancelling=false;
        clock.Restart();
        Report(label,0,count);
        Visible=true;
        if (Visible) pulse.Start();
    }

    internal void Report(string label,int completed=0,int count=0,string batch="")
    {
        if (!Running || Cancelling) return;
        if (total != count || completed < done || count <= 0 || batch != series)
        {
            initial = Math.Min(Math.Max(0, count), Math.Max(0, completed));
            firstTick = lastTick = clock.ElapsedMilliseconds;
            series = batch;
        }
        else if (completed != done) lastTick = clock.ElapsedMilliseconds;
        stage=label;
        total=Math.Max(0,count);
        done=Math.Min(total,Math.Max(0,completed));
        AccessibleName=slowCall?.Text ?? label;
        DescribeProgress(Remaining);
        Invalidate();
    }

    private void DescribeProgress(string remaining)
    {
        announcedRemaining = remaining;
        AccessibleDescription = total > 0 ? $"Выполнено {done} из {total}" +
            (remaining.Length == 0 ? "" : " · Осталось " + remaining) : "Выполняется";
    }

    internal void CancelPending()
    {
        if (!Running) return;
        Report("Остановка · ждём завершения текущей операции…");
        Cancelling=true;
    }

    internal void Stop()
    {
        pulse.Stop();
        observed = null;
        slowCall = null;
        clock.Reset();
        Cancelling=false;
        done=total=0;
        Visible=false;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && Running) pulse.Start();
        else pulse.Stop();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { clock.Stop(); pulse.Dispose(); }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        var bg=Behind(this);
        g.Clear(bg);
        if (!Running || Height<8 || Width<this.Dp(compact?132:80)) return;
        var elapsed=clock.Elapsed;
        string remaining = Remaining;
        int margin=this.Dp(10),right=Width-margin;
        int compactWidth = slowCall != null ? 480 : remaining.Length != 0 ? 320 : 245;
        int left=compact?Math.Max(margin,right-this.Dp(compactWidth)):margin;
        int thickness=Math.Max(2,this.Dp(compact?3:5));
        int y=Height-this.Dp(compact?4:8)-thickness;
        int barWidth=right-left;
        if (barWidth<=0 || y<1) return;
        Color color=Cancelling?Warning:Blue;
        const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|
            TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
        void Value(string text,Color ink)
        {
            int width=TextRenderer.MeasureText(g,text,this.UiFont(Small),Size.Empty,flags).Width;
            TextRenderer.DrawText(g,text,this.UiFont(Small),new Rectangle(right-width,0,width,y),ink,flags|TextFormatFlags.Right);
            right-=width+this.Dp(12);
        }
        // The wait itself already gives the duration. On narrow progress
        // bars reserve space for the completed count and the actionable hint.
        bool countedWait = slowCall != null && Percent.HasValue && barWidth < this.Dp(480);
        if (!compact && !countedWait)
        {
            Value(elapsed.ToString(elapsed.TotalHours>=1?@"h\:mm\:ss":@"mm\:ss"),Muted);
            if (barWidth>this.Dp(400))
            {
                int s=this.Dp(15);
                WorkshopIcons.Draw(g,Symbol.Clock,new Rectangle(right-s+this.Dp(6),(y-s)/2,s,s),Muted);
                right-=s;
            }
        }
        if (Percent is int percent)
        {
            string count = !compact && !countedWait && barWidth>this.Dp(350) ? $"{Counter}    {percent}%" : Counter;
            Value(PercentOnly ? $"{percent}%" : count, color);
        }
        if (remaining.Length != 0 && right - left > this.Dp(compact ? 170 : 315))
            Value(compact ? remaining : "Осталось " + remaining, Muted);
        if (right>left)
        {
            var area = new Rectangle(left,0,right-left,y);
            var font = this.UiFont(compact ? Small : Strong);
            var small = this.UiFont(Small);
            string label = slowCall?.Text ?? stage;
            int WidthOf(string text) => TextRenderer.MeasureText(g,text,font,Size.Empty,flags).Width;
            if (!compact && slowCall is { } notice)
            {
                int width = WidthOf(label);
                int split = DetailTop(area.Size,width,font.Height,small.Height);
                if (split > 0 && notice.Detail is string detail)
                {
                    TextRenderer.DrawText(g,detail,small,new Rectangle(left,split,area.Width,area.Height-split),
                        Muted,flags|TextFormatFlags.EndEllipsis);
                    label = notice.Title;
                    area.Height = split;
                    width = WidthOf(label);
                }
                if (width > area.Width) font = small;
            }
            TextRenderer.DrawText(g,label,font,area,compact?Muted:Ink,flags|TextFormatFlags.EndEllipsis);
        }
        using var track=new SolidBrush(SystemInformation.HighContrast?SystemColors.GrayText:Blend(bg,Muted,.24f));
        using var active=new SolidBrush(color);
        int x=left;
        g.FillRectangle(track,x,y,barWidth,thickness);
        double phase=clock.Elapsed.TotalMilliseconds/1700.0;
        if (Percent.HasValue)
        {
            int fill=(int)((long)barWidth*done/total);
            if (fill>0) g.FillRectangle(active,x,y,fill,thickness);
            // Pulse the leading edge while a single long item is in progress.
            if (done<total)
            {
                int size=Math.Min(barWidth-fill,thickness);
                using var dot=new SolidBrush(Blend(bg,color,(float)(.68+.32*Math.Sin(phase*Math.PI*2))));
                g.FillRectangle(dot,x+fill,y,size,thickness);
            }
        }
        else
        {
            int span=Math.Max(1,barWidth/5);
            int offset=(int)((barWidth-span)*(.5-.5*Math.Cos(phase*Math.PI*2)));
            g.FillRectangle(active,x+offset,y,span,thickness);
        }
    }
}
