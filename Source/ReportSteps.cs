using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Report preparation starts with no table. Keep its three stages visible
// while the status bar shows the worker's current position and elapsed time.
internal sealed class ReportSteps : Control
{
    private static readonly (Symbol Icon,string Title)[] Steps=
    {
        (Symbol.Assembly,"Состав"),(Symbol.Layers,"Заготовки"),(Symbol.Cut,"Раскрой")
    };
    private int active=-1;
    internal ReportSteps()
    {
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        TabStop=false;
        DoubleBuffered=ResizeRedraw=true;
        AccessibleRole=AccessibleRole.StaticText;
        Text="Для расчёта откройте сборку.";
    }

    internal void SetStep(int step)
    {
        if (active==step) return;
        active=step;
        AccessibleName=active<0 ? null : "Расчёт отчётов · "+Steps[step].Title;
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Canvas);
        const TextFormatFlags flags=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix;
        if (active<0 || Height<this.Dp(150) || Width<this.Dp(325))
        {
            TextRenderer.DrawText(g,Text,this.UiFont(Body),ClientRectangle,Muted,flags|TextFormatFlags.WordBreak);
            return;
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int span=Math.Min(this.Dp(170),(Width-this.Dp(28))/3);
        int d=this.Dp(54),cy=Height/2+this.Dp(3);
        var head=new Rectangle(0,cy-this.Dp(72),Width,this.Dp(34));
        TextRenderer.DrawText(g,"Расчёт на всё изделие",Section,head,Ink,flags);
        for (int i=0;i<Steps.Length;i++)
        {
            int x=Width/2+(i-1)*span;
            var stroke=i==active ? Blue : i<active ? Positive : Muted;
            var circle=new Rectangle(x-d/2,cy-d/2,d,d);
            if(i<2)
            {
                using var line=new Pen(i<active ? Positive : InputBorder,Math.Max(1,this.Dp(1)));
                g.DrawLine(line,circle.Right+this.Dp(7),cy,circle.Left+span-this.Dp(7),cy);
            }
            using var fill=new SolidBrush(i<=active ? Blend(Surface,stroke,.13f) : Surface);
            using var border=new Pen(i<=active ? stroke : InputBorder,this.Dp(i==active?2:1));
            g.FillEllipse(fill,circle);
            g.DrawEllipse(border,circle);
            var icon=Rectangle.Inflate(circle,-this.Dp(13),-this.Dp(13));
            if (i < active) TextRenderer.DrawText(g,"Готово",this.UiFont(Small),circle,stroke,flags | TextFormatFlags.NoPadding);
            else WorkshopIcons.Draw(g,Steps[i].Icon,icon,stroke);
            var label=new Rectangle(x-span/2,circle.Bottom+this.Dp(6),span,this.Dp(24));
            TextRenderer.DrawText(g,Steps[i].Title,this.UiFont(i==active?Strong:Body),label,stroke,flags);
        }
    }
}
