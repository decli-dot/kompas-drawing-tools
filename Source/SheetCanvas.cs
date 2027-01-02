using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class SheetCanvas : Control
{
    // Paths use millimetres from the lower left of the usable area, with
    // negative Y for GDI+. Apply the view transform only when drawing.
    private sealed class Drawing : IDisposable
    {
        internal readonly GraphicsPath Outline;
        internal readonly GraphicsPath Folds=new(),Marks=new();
        internal Drawing(SheetNester.Placed p)
        {
            Outline=StockDiagrams.Outline(p,0,0,1);
            var shape=p.Shape;
            foreach (var curve in shape.Item.Layout!.Preview!.Geometry)
            {
                if (curve.Style==CuttingDxf.Cut) continue;
                var moved=curve.Transform(shape.Angle,p.X-shape.OriginX,p.Y-shape.OriginY);
                var points=SheetLayout.Sample(moved).Select(v=>new PointF((float)v.X,(float)-v.Y)).ToArray();
                if (points.Length<2) continue;
                var lines=curve.Style==CuttingDxf.Fold ? Folds : Marks;
                lines.StartFigure();
                lines.AddLines(points);
            }
        }
        public void Dispose() { Outline.Dispose(); Folds.Dispose(); Marks.Dispose(); }
    }

    private readonly List<Drawing> drawings=new();
    private SheetNester.Board? board;
    private double length=1,width=1,zoom=1,cx,cy;
    private int[] selection=Array.Empty<int>();
    private int hot=-1;
    private Point? drag,moveFrom,placement;
    private readonly HashSet<int> moving=new();
    private bool rotating,invalid;
    private double dx,dy,angle;
    private (double X,double Y) pivot;
    private bool Placing => board!=null && drawings.Count>board.Parts.Count;
    internal bool Editable;
    internal bool Moving => moveFrom!=null;
    internal event Func<double,double,double,bool,bool>? MovePart;
    internal event Action<int,bool>? Picked;
    internal event Action? Cancelled;
    private List<BoardLabels.Tag>? labels;
    private int Radius => this.Dp(11);
    private double FitScale => Math.Max(.000001,Math.Min(
        Math.Max(1,Width-this.Dp(48))/length,Math.Max(1,Height-this.Dp(48))/width));
    private double ScaleMm => FitScale*zoom;

    internal SheetCanvas()
    {
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        DoubleBuffered=true;
        ResizeRedraw=true;
        BackColor=Blend(Canvas,Muted,.06f);
        AccessibleName="Раскладка заготовок";
        TabStop=true;
        SetStyle(ControlStyles.Selectable|ControlStyles.StandardDoubleClick,true);
    }

    private void ClearDrawings()
    {
        foreach (var drawing in drawings) drawing.Dispose();
        drawings.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ClearDrawings();
        base.Dispose(disposing);
    }

    internal void SetBoard(StockGroup group,SheetNester.Board sheet,bool fit=true)
    {
        CancelMove(false);
        Capture=false;
        ClearDrawings();
        board=sheet;
        length=group.Length;
        width=group.Width;
        selection=Array.Empty<int>();
        labels=null;
        foreach (var part in sheet.Parts) drawings.Add(new Drawing(part));
        if (fit) Fit();
        else { Hover(-1); Invalidate(); }
    }

    internal void Highlight(int[] indices)
    {
        selection=indices;
        if (selection.Length==1 && board!=null && zoom>1)
        {
            var p=board.Parts[selection[0]];
            if (Project(p.X,p.Y).X>Width || Project(p.Right,p.Top).X<0 ||
                Project(p.X,p.Y).Y<0 || Project(p.Right,p.Top).Y>Height)
                FocusPart();
        }
        Invalidate();
    }

    internal void BeginTransfer(SheetNester.Placed[] parts)
    {
        pivot=((parts.Min(p=>p.X)+parts.Max(p=>p.Right))/2,(parts.Min(p=>p.Y)+parts.Max(p=>p.Top))/2);
        foreach (var p in parts)
        {
            moving.Add(drawings.Count);
            drawings.Add(new Drawing(p));
        }
        Hover(-1);
        TransferKey(Keys.Home);
    }

    // Keep the trial transform in millimetres. A tenth of a millimetre can
    // be much less than one screen pixel at the current scale.
    internal void TransferKey(Keys keys)
    {
        if (!Placing || drag.HasValue) return;
        bool fine=(keys&Keys.Control)!=0, shift=(keys&Keys.Shift)!=0;
        double step=fine ? shift ? .1 : 1 : shift ? 100 : 10;
        switch (keys&Keys.KeyCode)
        {
            case Keys.Left: dx-=step; break;
            case Keys.Right: dx+=step; break;
            case Keys.Down: dy-=step; break;
            case Keys.Up: dy+=step; break;
            case Keys.Home:
                dx=length/2-Edge-pivot.X;
                dy=width/2-Edge-pivot.Y;
                break;
            case Keys.Enter when keys==Keys.Enter: break;
            default: return;
        }
        dx=Math.Round(dx,1);
        dy=Math.Round(dy,1);
        placement=Point.Round(Project(pivot.X+dx,pivot.Y+dy));
        invalid=MovePart?.Invoke(dx,dy,0,keys==Keys.Enter)==false;
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        labels=null;
        base.OnSizeChanged(e);
    }

    private const double Edge=StockPlan.Edge;
    internal void Fit()
    {
        zoom=1;
        Center(length/2-Edge,width/2-Edge);
    }

    internal void FocusPart()
    {
        if (board==null || selection.Length==0) return;
        var all=selection.Select(i=>board.Parts[i]).ToArray();
        double x=all.Min(p=>p.X),y=all.Min(p=>p.Y),w=all.Max(p=>p.Right)-x,h=all.Max(p=>p.Top)-y;
        zoom=Math.Min(128,Math.Max(1,.78*Math.Min(Width/w,Height/h)/FitScale));
        Center(x+w/2,y+h/2);
    }

    private void Center(double x,double y)
    {
        labels=null;
        if (Placing) placement=null;
        cx=Math.Max(-Edge,Math.Min(length-Edge,x));
        cy=Math.Max(-Edge,Math.Min(width-Edge,y));
        Hover(-1);
        Invalidate();
    }

    internal PointF Project(double x,double y) =>
        new((float)(Width*.5+(x-cx)*ScaleMm),(float)(Height*.5-(y-cy)*ScaleMm));

    internal List<BoardLabels.Tag> Labels
    {
        get
        {
            if (labels!=null) return labels;
            var origin=Project(0,0);
            using var layout=new BoardLabels(ClientRectangle,Radius);
            using var transform=new Matrix((float)ScaleMm,0,0,(float)ScaleMm,origin.X,origin.Y);
            for (int i=0;i<(board?.Parts.Count??0);i++)
            {
                using var outline=(GraphicsPath)drawings[i].Outline.Clone();
                outline.Transform(transform);
                layout.Add(i,outline);
            }
            return labels=layout.Place();
        }
    }

    internal int Hit(Point point)
    {
        if (board==null) return -1;
        foreach (var tag in Labels)
        {
            double x=point.X-tag.Center.X,y=point.Y-tag.Center.Y;
            if (x*x+y*y<=Radius*Radius) return tag.Index;
        }
        return board.Hit(cx+(point.X-Width*.5)/ScaleMm,cy-(point.Y-Height*.5)/ScaleMm);
    }

    internal void ZoomBy(double factor,Point? anchor=null)
    {
        double old=ScaleMm;
        zoom=Math.Max(1,Math.Min(128,zoom*factor));
        if (zoom==1) { Fit();return; }
        double delta=1/old-1/ScaleMm;
        if (anchor is Point p) Center(cx+(p.X-Width*.5)*delta,cy-(p.Y-Height*.5)*delta);
        else Center(cx,cy);
    }

    private void Hover(int index)
    {
        Cursor=Placing && drag==null ? Cursors.Cross : drag!=null || Moving || Editable && index>=0 ? Cursors.SizeAll : index<0 ? Cursors.Default : Cursors.Hand;
        if (hot==index) return;
        hot=index;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        StartGesture(e,(ModifierKeys&Keys.Control)!=0);
    }

    internal void StartGesture(MouseEventArgs e,bool control)
    {
        Focus();
        if (Moving || Placing && e.Button==MouseButtons.Right)
        {
            if (e.Button==MouseButtons.Right) CancelMove();
            return;
        }
        if (drag!=null || board==null) return;
        if (e.Button==MouseButtons.Middle)
        {
            drag=e.Location;
            Capture=true;
            Hover(-1);
            return;
        }
        if (Placing)
        {
            if (e.Button==MouseButtons.Left) Locate(e.Location,true);
            return;
        }
        bool right=e.Button==MouseButtons.Right;
        if (right ? !Editable || selection.Length>1 : e.Button!=MouseButtons.Left) return;
        int index=Hit(e.Location);
        bool toggle=control && Editable && !right;
        Picked?.Invoke(index,toggle);
        if (toggle) return;
        if (!right && e.Clicks==2) { if (index<0) Fit(); else FocusPart(); }
        else if (Editable && index>=0 && selection.Length>0)
        {
            pivot=board.Parts[index].Pivot;
            rotating=right;
            moving.UnionWith(SheetEdits.Expand(board,selection));
            moveFrom=e.Location;
            Capture=true;
            Hover(-1);
        }
    }

    private void EndGesture()
    {
        moveFrom=placement=null;
        moving.Clear();
        dx=dy=angle=0;
        rotating=invalid=false;
        Capture=false;
        Hover(-1);
        Invalidate();
    }

    internal void CancelMove(bool notify=true)
    {
        if (!Moving && !Placing) return;
        EndGesture();
        if (notify) Cancelled?.Invoke();
    }

    private void Locate(Point point,bool commit)
    {
        if (Placing)
        {
            placement=point;
            dx=Math.Round(cx+(point.X-Width*.5)/ScaleMm-pivot.X,1);
            dy=Math.Round(cy-(point.Y-Height*.5)/ScaleMm-pivot.Y,1);
            invalid=MovePart?.Invoke(dx,dy,0,commit)==false;
        }
        else if (moveFrom is Point start)
        {
            if (rotating)
            {
                var center=Project(pivot.X,pivot.Y);
                double Bearing(Point p)=>Math.Atan2(center.Y-p.Y,p.X-center.X);
                double rotation=(Bearing(point)-Bearing(start))*180/Math.PI;
                angle=Math.Round(Math.IEEERemainder(rotation,360),1);
            }
            else
            {
                dx=Math.Round((point.X-start.X)/ScaleMm,1);
                dy=Math.Round((start.Y-point.Y)/ScaleMm,1);
            }
            if (commit)
            {
                double x=dx,y=dy,a=angle;
                EndGesture();
                MovePart?.Invoke(x,y,a,true);
            }
            else invalid=MovePart?.Invoke(dx,dy,angle,false)==false;
        }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (Moving && e.Button==(rotating ? MouseButtons.Right : MouseButtons.Left)) Locate(e.Location,true);
        if (e.Button==MouseButtons.Middle && drag!=null) { drag=null; Capture=false; Hover(-1); }
        base.OnMouseUp(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag is Point p)
        {
            drag=e.Location;
            Center(cx-(e.X-p.X)/ScaleMm,cy+(e.Y-p.Y)/ScaleMm);
        }
        else if (Moving || Placing) Locate(e.Location,false);
        else Hover(Hit(e.Location));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (Placing) { placement=null;Invalidate(); }
        Hover(-1);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && Moving) CancelMove();
        if (!Capture && drag!=null) { drag=null; Hover(-1); }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Moving) return;
        ZoomBy(Math.Pow(1.22,e.Delta/120d),e.Location);
        if (Placing) Locate(e.Location,false);
        else Hover(Hit(e.Location));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (board==null || Width<=0 || Height<=0) return;
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        float scale=(float)ScaleMm,px=this.Dp(96)/96f/scale;
        var origin=Project(0,0);
        var saved=g.Save();
        g.TranslateTransform(origin.X,origin.Y);
        g.ScaleTransform(scale,scale);
        float edge=(float)Edge,w=(float)length,h=(float)width;
        using var shadow=new SolidBrush(Blend(BackColor,Muted,.16f));
        using var paper=new SolidBrush(Input);
        using var rim=new Pen(Muted,px);
        using var margin=new Pen(InputBorder,px) { DashStyle=DashStyle.Dash };
        g.FillRectangle(shadow,-edge+2*px,edge-h+3*px,w,h);
        g.FillRectangle(paper,-edge,edge-h,w,h);
        g.DrawRectangle(rim,-edge,edge-h,w,h);
        g.DrawRectangle(margin,0,2*edge-h,w-2*edge,h-2*edge);

        using var contour=new Pen(Blend(Ink,Accent,.32f),px) { LineJoin=LineJoin.Round };
        using var strong=new Pen(Accent,px*2) { LineJoin=LineJoin.Round };
        using var conflict=new Pen(Error,px*2.5f) { LineJoin=LineJoin.Round };
        using var fold=new Pen(Blend(Ink,Accent,.5f),px) { DashPattern=new float[]{8,3,1,3,1,3} };
        using var engraving=new Pen(Ink,.9f*px);
        using var tint=new SolidBrush(Input);
        var order=Enumerable.Range(0,drawings.Count);
        if (Moving) order=order.OrderBy(moving.Contains);
        foreach (int i in order)
        {
            bool active=moving.Contains(i);
            if (active && Placing && placement==null) continue;
            if (!active)
            {
                var p=board.Parts[i];
                var a=Project(p.X,p.Top);
                var b=Project(p.Right,p.Y);
                if (b.X<0 || b.Y<0 || a.X>Width || a.Y>Height) continue;
            }
            var drawing=drawings[i];
            bool chosen=selection.Contains(i);
            tint.Color=active ? Color.FromArgb(170,invalid ? Error : Accent) :
                chosen ? Blend(Input,Accent,.68f) : i==hot ? Blend(Input,Accent,.36f) :
                Blend(Input,StockDiagrams.PartColor(i),.68f);
            var original=active ? g.Save() : null;
            if (active)
            {
                if (rotating)
                {
                    g.TranslateTransform((float)pivot.X,(float)-pivot.Y);
                    g.RotateTransform((float)-angle);
                    g.TranslateTransform((float)-pivot.X,(float)pivot.Y);
                }
                else g.TranslateTransform((float)dx,(float)-dy);
            }
            g.FillPath(tint,drawing.Outline);
            g.DrawPath(active && invalid ? conflict : chosen || i==hot || active ? strong : contour,drawing.Outline);
            if (drawing.Folds.PointCount>0) g.DrawPath(fold,drawing.Folds);
            if (drawing.Marks.PointCount>0) g.DrawPath(engraving,drawing.Marks);
            if (original!=null) g.Restore(original);
        }
        g.Restore(saved);
        if (rotating)
        {
            var point=Project(pivot.X,pivot.Y);
            float r=this.Dp(4);
            tint.Color=invalid ? Error : Accent;
            g.FillEllipse(tint,point.X-r,point.Y-r,2*r,2*r);
            g.DrawEllipse(Pens.White,point.X-r,point.Y-r,2*r,2*r);
        }
        if (!Moving && placement==null)
            BoardLabels.Draw(g,Labels,Radius,i=>selection.Contains(i) || i==hot);
    }
}
