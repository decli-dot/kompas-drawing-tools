using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// The two drawings describe output formats, not the geometry of the open model.
internal sealed class ExportSummary : Control
{
    private int sheets, pipes;
    internal ExportSummary()
    {
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        TabStop=false;
        AccessibleRole=AccessibleRole.StaticText;
        DoubleBuffered=ResizeRedraw=true;
    }

    internal void SetCounts(int dxf,int iges)
    {
        sheets=dxf; pipes=iges;
        AccessibleName=$"Листовые детали · DXF {sheets}. Трубы · IGES {pipes}.";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        int d(int value)=>this.Dp(value);
        g.Clear(Surface);
        if(Width<d(180) || Height<d(32)) return;
        using var line=new Pen(Border);
        g.DrawLine(line,Width/2,Height/5,Width/2,Height*4/5);
        g.DrawLine(line,0,Height-1,Width,Height-1);
        void Draw(int left,int count,string format,string label,Color ink,bool tube)
        {
            int width=Width/2;
            var color=count>0 ? ink : Disabled;
            var font=this.UiFont(Strong);
            var number=this.UiFont(Title);
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine;
            int Measure(string s,Font f)=>TextRenderer.MeasureText(s,f,Size.Empty,flags).Width;
            string text=count.ToString();
            int num=Measure(text,number);
            int need=Math.Max(num+Measure(format,font)+d(8),Measure(label,this.UiFont(Small)));
            int art=Math.Min(d(112),Math.Min(width-need-d(30),Height*132/96-d(10)));
            if(art<d(54)) art=0;
            int x=left+(width-need-art)/2;
            if(art>0)
            {
                DrawBlank(g,new Rectangle(x-d(5),Height/2-art*48/132,art,art*96/132),color,tube);
                x+=art+d(6);
            }
            int middle=Height/2+d(7);
            TextRenderer.DrawText(g,text,number,new Rectangle(x,0,num+d(2),middle),count>0?Ink:Disabled,flags|TextFormatFlags.Bottom);
            TextRenderer.DrawText(g,format,font,new Rectangle(x+num+d(6),0,need-num,middle-d(3)),color,flags|TextFormatFlags.Bottom);
            TextRenderer.DrawText(g,label,this.UiFont(Small),new Rectangle(x,middle,need+d(2),Height-middle),Muted,flags);
        }
        Draw(0,sheets,"DXF","Листовые детали",Blue,false);
        Draw(Width/2,pipes,"IGES","Трубы",Tube,true);
    }

    private static void DrawBlank(Graphics g,Rectangle box,Color ink,bool tube)
    {
        var state=g.Save();
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(box.Left,box.Top);
        g.ScaleTransform(box.Width/132f,box.Height/96f);
        using var outline=new Pen(ink,1.9f) { LineJoin=LineJoin.Round };
        using var hidden=new Pen(ink,1f) { DashPattern=new[]{5f,3f} };
        using var dimension=new Pen(SystemInformation.HighContrast ? ink : Blend(Surface,ink,.58f),1f);
        using var axis=new Pen(dimension.Color,1f) { DashPattern=new[]{8f,3f,2f,3f} };
        using var wash=new SolidBrush(SystemInformation.HighContrast ? Surface : Blend(Surface,ink,.11f));
        using var profile=new GraphicsPath(FillMode.Alternate);
        if(!tube)
        {
            profile.AddPolygon(new[]{new Point(19,31),new Point(26,24),new Point(77,24),new Point(87,34),
                new Point(114,34),new Point(114,77),new Point(26,77),new Point(19,70)});
            profile.AddEllipse(30,35,8,8);
            profile.AddEllipse(30,58,8,8);
            profile.AddEllipse(53,38,26,26);
            profile.AddArc(94,43,8,8,180,180);
            profile.AddArc(94,59,8,8,0,180);
            profile.CloseFigure();
            g.FillPath(wash,profile);
            g.DrawPath(outline,profile);
            g.DrawLine(hidden,45,24,45,77);g.DrawLine(hidden,87,34,87,77);
            g.DrawLine(axis,66,15,66,84);g.DrawLine(axis,46,51,86,51);
            g.DrawLine(axis,34,18,34,82);g.DrawLine(axis,98,38,98,73);
            foreach(int y in new[]{39,62}) g.DrawLine(axis,26,y,42,y);
            g.DrawLine(dimension,19,24,19,6);g.DrawLine(dimension,114,31,114,6);
            g.DrawLine(dimension,19,10,114,10);g.DrawLine(dimension,8,24,8,77);
            foreach(int x in new[]{19,114}) g.DrawLine(dimension,x-3,13,x+3,7);
            foreach(int y in new[]{24,77})
            {
                g.DrawLine(dimension,4,y,23,y);g.DrawLine(dimension,5,y+3,11,y-3);
            }
        }
        else
        {
            g.TranslateTransform(66,48);
            g.RotateTransform(-26);
            profile.AddArc(29,-21,22,42,-90,180);
            profile.AddArc(-51,-21,22,42,90,-180);
            profile.CloseFigure();
            g.FillPath(wash,profile);
            g.DrawArc(hidden,29,-21,22,42,90,180);
            g.DrawEllipse(hidden,32,-16,16,32);
            foreach(int y in new[]{-16,16})g.DrawLine(hidden,-32,y,40,y);
            g.DrawPath(outline,profile);
            g.DrawEllipse(outline,-51,-21,22,42);
            g.DrawEllipse(outline,-48,-16,16,32);
            g.DrawLine(axis,-64,0,64,0);g.DrawLine(axis,-40,-28,-40,27);
            foreach(int x in new[]{-11,19})
            {
                g.DrawEllipse(outline,x-7,-13,14,12);
                g.DrawArc(dimension,x-6,-10,12,9,195,150);
            }
            g.DrawLine(dimension,-40,31,40,31);
            foreach(int x in new[]{-40,40})
            {
                g.DrawLine(dimension,x,24,x,35);
                g.DrawLine(dimension,x-3,34,x+3,28);
            }
        }
        g.Restore(state);
    }
}
