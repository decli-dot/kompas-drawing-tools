using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Coordinates match StockWorkbook.Boards and Bars. The paths are also the hit
// targets, so a part inside an opening can be selected independently.
internal sealed class ReportDiagram : Control
{
    private ReportLayout? layout;
    private double kerf;
    private readonly List<GraphicsPath> targets=new();
    private readonly HashSet<int> highlighted=new();
    internal event Action<int>? Pick;
    internal ReportDiagram()
    {
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        BackColor=Subtle;
        DoubleBuffered=ResizeRedraw=true;
        AccessibleName="Расположение на заготовке";
        TabStop=false;
    }

    internal void Set(ReportLayout? next,double gap,IEnumerable<int> selected)
    {
        layout=next;
        kerf=gap;
        highlighted.Clear();
        highlighted.UnionWith(selected);
        ClearPaths();
        Invalidate();
    }

    private void ClearPaths()
    {
        foreach (var path in targets) path.Dispose();
        targets.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ClearPaths();
        base.Dispose(disposing);
    }

    private int Hit(Point location)=>targets.FindLastIndex(p=>p.IsVisible(location));
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor=Hit(e.Location)>=0 ? Cursors.Hand : Cursors.Default;
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int index=Hit(e.Location);
        if (e.Button==MouseButtons.Left && index>=0) Pick?.Invoke(index);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        ClearPaths();
        var g=e.Graphics;
        int pad=Math.Min(this.Dp(12),Math.Min(Width,Height)/10);
        if (Width<=pad*2 || Height<=pad*2 || layout==null) return;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var line=new Pen(Blend(Muted,Blue,.38f),Math.Max(1,this.Dp(1)));
        using var regular=new SolidBrush(Blend(Surface,Blue,.33f));
        using var active=new SolidBrush(Primary);
        void Part(GraphicsPath path)
        {
            int i=targets.Count;
            targets.Add(path);
            g.FillPath(highlighted.Contains(i)?active:regular,path);
            g.DrawPath(line,path);
        }
        if (layout.Board is { } board)
        {
            var group=layout.Group;
            double zoom=Math.Min((Width-2*pad)/group.Length,(Height-2*pad)/group.Width);
            float w=(float)(group.Length*zoom),h=(float)(group.Width*zoom);
            var frame=new RectangleF((Width-w)/2,(Height-h)/2,w,h);
            using var paper=new SolidBrush(Surface);
            g.FillRectangle(paper,frame);
            g.DrawRectangle(line,frame.Left,frame.Top,w,h);
            double x=frame.Left+StockPlan.Edge*zoom,y=frame.Bottom-StockPlan.Edge*zoom;
            using var axis=new Pen(Muted){DashStyle=DashStyle.Dash};
            foreach (var cut in board.Parts)
            {
                axis.Color=highlighted.Contains(targets.Count)?OnPrimary:Muted;
                Part(StockDiagrams.Outline(cut,x,y,zoom));
                var shape=cut.Shape;
                foreach (var curve in shape.Item.Layout!.Preview!.Geometry)
                {
                    if (curve.Style!=CuttingDxf.Fold || curve.Kind!="LINE") continue;
                    var p=curve.Transform(shape.Angle).Points;
                    float X(double u)=>(float)(x+(cut.X+u-shape.OriginX)*zoom);
                    float Y(double v)=>(float)(y-(cut.Y+v-shape.OriginY)*zoom);
                    g.DrawLine(axis,X(p[0]),Y(p[1]),X(p[2]),Y(p[3]));
                }
            }
        }
        else if (layout.Bar is { } bar)
        {
            float h=Math.Min(Height-2*pad,this.Dp(42)),top=(Height-h)/2;
            int w=Width-2*pad;
            double zoom=(double)w/bar.Length;
            using var rest=new HatchBrush(HatchStyle.ForwardDiagonal,InputBorder,Surface);
            g.FillRectangle(rest,pad,top,w,h);
            g.DrawRectangle(line,pad,top,w,h);
            var labelFont=this.UiFont(Small);
            double start=0;
            foreach (var cut in bar.Cuts)
            {
                var length=cut.Millimeters!.Value;
                var box=new RectangleF(pad+(float)(start*zoom),top,(float)(length*zoom),h);
                var path=new GraphicsPath();
                path.AddRectangle(box);
                bool selected=highlighted.Contains(targets.Count);
                Part(path);
                string value=ProductMaterial.Mm(length);
                if (box.Width>TextRenderer.MeasureText(value,labelFont).Width+4 && h>labelFont.Height)
                    TextRenderer.DrawText(g,value,labelFont,Rectangle.Round(box),selected?OnPrimary:Ink,
                        TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                start+=length+kerf;
            }
        }
    }
}
