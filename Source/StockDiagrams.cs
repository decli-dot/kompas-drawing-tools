using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

// Print-friendly diagrams embedded in the workbook. Shape numbers correspond
// to the following rows; the numerical report never depends on pixels.
internal static class StockDiagrams
{
    private static readonly Color[] Colors={
        Color.FromArgb(146,205,222),Color.FromArgb(161,217,197),Color.FromArgb(255,204,128),
        Color.FromArgb(172,192,230),Color.FromArgb(214,196,231),Color.FromArgb(235,179,160)
    };
    private static readonly Color Navy=Color.FromArgb(21,54,75);
    internal static Color PartColor(int index) => Colors[index%Colors.Length];
    private const int Width=1680;

    private static byte[] Image(int height,Action<Graphics> draw)
    {
        using var bitmap=new Bitmap(Width,height,PixelFormat.Format24bppRgb);
        using (var g=Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            draw(g);
        }
        using var memory=new MemoryStream();
        bitmap.Save(memory,ImageFormat.Png);
        return memory.ToArray();
    }

    private static void Text(Graphics g,string value,float x,float y,float size,Color color)
    {
        using var font=new Font("Segoe UI",size,FontStyle.Bold,GraphicsUnit.Pixel);
        using var brush=new SolidBrush(color);
        using var format=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center };
        g.DrawString(value,font,brush,new PointF(x,y),format);
    }

    internal static byte[] Board(StockGroup group,SheetNester.Board board) => Image(770,g=>
    {
        double scale=Math.Min(1550/group.Length,692/group.Width);
        float w=(float)(group.Length*scale),h=(float)(group.Width*scale);
        var frame=new RectangleF((Width-w)/2+14,16,w,h);
        float edge=(float)(StockPlan.Edge*scale);
        using var outline=new Pen(Navy,1.7f);
        using var dashed=new Pen(Color.FromArgb(111,143,157),1.2f){DashStyle=DashStyle.Dash};
        using var paper=new SolidBrush(Color.FromArgb(244,248,250));
        g.FillRectangle(paper,frame);
        g.DrawRectangle(outline,frame.X,frame.Y,w,h);
        g.DrawRectangle(dashed,frame.X+edge,frame.Y+edge,w-edge*2,h-edge*2);
        Text(g,ProductMaterial.Mm(group.Length)+" мм",frame.X+w/2,frame.Bottom+27,21,Navy);
        var state=g.Save();
        g.TranslateTransform(frame.X-27,frame.Y+h/2);
        g.RotateTransform(-90);
        Text(g,ProductMaterial.Mm(group.Width)+" мм",0,0,21,Navy);
        g.Restore(state);
        DrawParts(g,board,frame.Left+edge,frame.Bottom-edge,scale,new RectangleF(0,0,Width,764));
    });

    internal static IEnumerable<byte[]> CutoutViews(SheetNester.Board board)
    {
        var groups=board.Parts.Where(p=>p.Host!=null).GroupBy(p=>(Host:p.Host!,Hole:p.Opening!)).ToArray();
        for (int i=0;i<groups.Length;i+=3)
        {
            int count=Math.Min(3,groups.Length-i);
            yield return Image(560,g=>
            {
                for (int j=0;j<count;j++)
                {
                    var (host,hole)=groups[i+j].Key;
                    int size=Width/count;
                    float cx=j*size+size/2f;
                    double w=hole.Right-hole.Left,h=hole.Top-hole.Bottom;
                    double scale=Math.Min((size-100)/w,380/h);
                    var clip=new RectangleF(j*size+12,58,size-24,490);
                    string title=$"Вырез детали № {board.Parts.IndexOf(host)+1}    ·    {hole.Size} мм";
                    Text(g,title,cx,27,22,Navy);
                    var state=g.Save();
                    g.SetClip(clip);
                    DrawParts(g,board,cx-(host.X+hole.Left+w/2)*scale,303+(host.Y+hole.Bottom+h/2)*scale,
                        scale,clip,host,hole);
                    g.Restore(state);
                }
            });
        }
    }

    // The interactive viewer and printed report use the same origin,
    // orientation and even-odd contour fill.
    internal static GraphicsPath Outline(SheetNester.Placed cut,double originX,double originY,double scale)
    {
        var shape=cut.Shape;
        double angle=shape.Angle*Math.PI/180;
        double c=Math.Cos(angle),s=Math.Sin(angle);
        PointF Map((double X,double Y) p) => new(
            (float)(originX+(cut.X+c*p.X-s*p.Y-shape.OriginX)*scale),
            (float)(originY-(cut.Y+s*p.X+c*p.Y-shape.OriginY)*scale));
        var path=new GraphicsPath(FillMode.Alternate);
        foreach (var ring in shape.Item.Contours)
            if (ring.Points.Count>=3) path.AddPolygon(ring.Points.Select(Map).ToArray());
        return path;
    }

    private static void DrawParts(Graphics g,SheetNester.Board board,double originX,double originY,
        double scale,RectangleF clip,SheetNester.Placed? focus=null,SheetNester.Boundary? opening=null)
    {
        using var outline=new Pen(Navy,1.7f);
        using var labels=new BoardLabels(clip,16);
        for (int index=0;index<board.Parts.Count;index++)
        {
            var cut=board.Parts[index];
            if (focus!=null && cut!=focus && (cut.Host!=focus || cut.Opening!=opening)) continue;
            using var path=Outline(cut,originX,originY,scale);
            using var tint=new SolidBrush(PartColor(index));
            g.FillPath(tint,path);
            g.DrawPath(outline,path);
            if (cut!=focus) labels.Add(index,path);
        }
        BoardLabels.Draw(g,labels.Place(),16);
    }

    internal static byte[] Bar(PipeNester.Bar bar,double kerf) => Image(154,g=>
    {
        const int x=24,y=54,w=1632,h=70;
        double scale=(double)w/bar.Length;
        using var outline=new Pen(Navy,2);
        using var offcut=new HatchBrush(HatchStyle.ForwardDiagonal,Color.FromArgb(194,211,217),Color.FromArgb(240,246,249));
        g.FillRectangle(offcut,x,y,w,h);
        double start=0;
        for (int j=0;j<bar.Cuts.Count;j++)
        {
            float left=x+(float)(start*scale);
            double length=bar.Cuts[j].Millimeters!.Value;
            float width=(float)(length*scale);
            using var tint=new SolidBrush(Colors[j%Colors.Length]);
            g.FillRectangle(tint,left,y,width,h);
            g.DrawRectangle(outline,left,y,width,h);
            if (width>22) Text(g,(j+1).ToString(),left+width/2,y+h/2,19,Navy);
            else if (bar.Cuts.Count<15) Text(g,(j+1).ToString(),left+width/2,y-19,18,Navy);
            start+=length+kerf;
        }
        g.DrawRectangle(outline,x,y,w,h);
        string label="Остаток "+ProductMaterial.Mm((double)bar.Remaining)+" мм";
        if (scale*(double)bar.Remaining>260) Text(g,label,x+w-(float)(scale*(double)bar.Remaining/2),y+h/2,20,Navy);
        else Text(g,label,x+w-135,y-22,20,Navy);
    });
}
