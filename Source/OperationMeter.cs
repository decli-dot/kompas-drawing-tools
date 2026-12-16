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
        pulse.Tick+=(_,_)=>Invalidate();
    }

    internal void Start(string label,int count=0)
    {
        Cancelling=false;
        clock.Restart();
        Report(label,0,count);
        Visible=true;
        if (Visible) pulse.Start();
    }

    internal void Report(string label,int completed=0,int count=0)
    {
        if (!Running || Cancelling) return;
        stage=label;
        total=Math.Max(0,count);
        done=Math.Min(total,Math.Max(0,completed));
        AccessibleName=label;
        AccessibleDescription=total>0 ? $"Выполнено {done} из {total}" : "Выполняется";
        Invalidate();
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
        int margin=this.Dp(10),right=Width-margin,left=compact?Math.Max(margin,right-this.Dp(245)):margin;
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
        if (!compact)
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
            string count = !compact && barWidth>this.Dp(350) ? $"{Counter}    {percent}%" : Counter;
            Value(PercentOnly ? $"{percent}%" : count, color);
        }
        if (right>left)
            TextRenderer.DrawText(g,stage,this.UiFont(compact?Small:Strong),new Rectangle(left,0,right-left,y),compact?Muted:Ink,
                flags|TextFormatFlags.EndEllipsis);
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
