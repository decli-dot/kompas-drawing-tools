using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace KompasDrawingTools;

internal enum Symbol
{
    None, Assembly, Drawing, Details, List, Sheets, Pipe, Round, Bolt, Layers,
    Search, Cut, Report, Excel, Arrow, Back, Folder, Download, Stop, Pen, Filter, Clock, Down,
    Info, Cloud, Refresh, Restart, Warning, Person, Copy, Bug, Windows, Link, Exclude,
    Stamp, Roughness, Requirements, Company, Bookmark, Sliders, Preview, Fit, OpenFolder,
    ReportChart, ReportTable, ReportLayout, ReportLines, InspectionFile, BendCard, Error, Ruler, Rotate, SelectAll, ClearSelection, Previous, Next,
    Weld, Structure, Vessel, Add, PreviewOff, Dimension, FoldOffset, BendAngle, Marking, Chamfer, Datum, Target
}

// All command and section symbols share the same 24-unit drawing grid. No
// extra font or image files are needed when the EXE is copied to another PC.
internal static class WorkshopIcons
{
    internal static void Draw(Graphics g,Symbol symbol,Rectangle bounds,Color color)
    {
        if (symbol==Symbol.None || bounds.Width<4 || bounds.Height<4) return;
        var state=g.Save();
        try
        {
            float size=Math.Min(bounds.Width,bounds.Height);
            g.TranslateTransform(bounds.X+(bounds.Width-size)/2f,bounds.Y+(bounds.Height-size)/2f);
            g.ScaleTransform(size/24f,size/24f);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var pen=new Pen(color,1.75f) { LineJoin=LineJoin.Round, StartCap=LineCap.Round, EndCap=LineCap.Round };
            void Line(float a,float b,float c,float d)=>g.DrawLine(pen,a,b,c,d);
            void Circle(float x,float y,float r)=>g.DrawEllipse(pen,x-r,y-r,r*2,r*2);
            void Path(params Point[] vertices)=>g.DrawLines(pen,vertices);
            switch (symbol)
            {
                case Symbol.Add:
                    Line(4,12,20,12); Line(12,4,12,20); break;
                case Symbol.Weld:
                    Line(2,20,22,20); Path(new(6,20),new(6,10),new(16,20));
                    Line(13,11,18,6); Line(9,8,9,4); Line(16,14,21,14); break;
                case Symbol.Structure:
                    Path(new(2,21),new(2,4),new(22,4),new(22,21));
                    Path(new(2,18),new(7,4),new(12,18),new(17,4),new(22,18)); Line(2,18,22,18); break;
                case Symbol.Vessel:
                    g.DrawEllipse(pen,5,3,14,5); Line(5,5.5f,5,17); Line(19,5.5f,19,17);
                    g.DrawArc(pen,5,14,14,6,0,180); g.DrawArc(pen,5,8,14,6,0,180);
                    Line(8,20,8,22); Line(16,20,16,22); break;
                case Symbol.Fit:
                    Path(new(3,9),new(3,4),new(8,4)); Path(new(16,4),new(21,4),new(21,9));
                    Path(new(3,15),new(3,20),new(8,20)); Path(new(16,20),new(21,20),new(21,15));
                    g.DrawRectangle(pen,8,9,8,6); break;
                case Symbol.Exclude:
                    Circle(12,12,8.5f); Line(8,12,16,12);
                    break;
                case Symbol.Link:
                    g.TranslateTransform(12,12);
                    g.RotateTransform(-45);
                    g.DrawArc(pen,-10,-4,8,8,90,180);
                    g.DrawArc(pen,2,-4,8,8,-90,180);
                    Line(-6,-4,-1,-4); Line(-6,4,-1,4);
                    Line(1,-4,6,-4); Line(1,4,6,4); Line(-4,0,4,0);
                    break;
                case Symbol.Assembly:
                    Path(new(3,7),new(12,2),new(21,7),new(21,17),new(12,22),new(3,17),new(3,7),new(12,12),new(21,7));
                    Line(12,12,12,22); Line(7.5f,4.5f,16.5f,9.5f); break;
                case Symbol.Drawing:
                    Path(new(5,3),new(15,3),new(20,8),new(20,21),new(5,21),new(5,3));
                    Path(new(15,3),new(15,8),new(20,8));
                    Path(new(8,17),new(15,10),new(15,17),new(8,17)); break;
                case Symbol.Details:
                    g.DrawRectangle(pen,3,3,7,5); Path(new(6,8),new(6,18),new(13,18));
                    Line(6,12,13,12); Line(13,12,21,12); Line(13,18,21,18); break;
                case Symbol.List:
                    g.DrawRectangle(pen,4,3,16,18); Line(4,8,20,8); Line(4,14,20,14); Line(10,8,10,21); break;
                case Symbol.Sheets:
                    g.DrawRectangle(pen,2,4,20,16); Line(10,4,10,20); Line(10,11,22,11); Line(2,15,10,15); break;
                case Symbol.Pipe:
                    g.DrawEllipse(pen,2,5,7,14); g.DrawEllipse(pen,4.7f,9,1.6f,6);
                    Line(5.5f,5,18,5); Line(5.5f,19,18,19); g.DrawArc(pen,14,5,8,14,-90,180); break;
                case Symbol.Round:
                    Circle(12,12,9); Circle(12,12,4.5f);break;
                case Symbol.Bolt:
                    Path(new(6,6),new(9,2),new(15,2),new(18,6),new(15,10),new(9,10),new(6,6));
                    Path(new(9,10),new(9,20),new(12,22),new(15,20),new(15,10));
                    Line(9,15,15,13); Line(9,19,15,17); break;
                case Symbol.Layers:
                    Path(new(2,8),new(12,3),new(22,8),new(12,13),new(2,8));
                    Path(new(2,12),new(12,17),new(22,12)); Path(new(2,16),new(12,21),new(22,16));break;
                case Symbol.Search:
                    Circle(10,10,7); Line(15,15,21,21); break;
                case Symbol.Stamp:
                    g.DrawRectangle(pen,2,4,20,16);
                    Line(2,11,22,11); Line(2,15,22,15); Line(9,11,9,20); Line(16,11,16,20);
                    Line(5,8,12,8); break;
                case Symbol.Roughness:
                    Path(new(2,12),new(5,8),new(8,14),new(11,4),new(14,16),new(17,9),new(20,13),new(22,10));
                    Line(2,20,22,20); break;
                case Symbol.Requirements:
                    using (var sheet=InterfaceStyle.Rounded(new RectangleF(4,3,16,18),2)) g.DrawPath(pen,sheet);
                    foreach (int y in new[] {7,12,17}) { Line(7,y,8,y); Line(11,y,17,y); }
                    break;
                case Symbol.Company:
                    Path(new(4,21),new(4,3),new(15,3),new(15,21)); Path(new(15,9),new(20,9),new(20,21));
                    Line(2,21,22,21); Line(8,21,8,17); Line(11,21,11,17);
                    for (int y=7; y<=13; y+=3) { Line(7,y,8,y); Line(11,y,12,y); }
                    break;
                case Symbol.Bookmark:
                    Path(new(5,3),new(19,3),new(19,21),new(12,16),new(5,21),new(5,3)); break;
                case Symbol.Previous:
                case Symbol.Next:
                    if (symbol==Symbol.Next) { g.TranslateTransform(24,24);g.RotateTransform(180); }
                    Line(12,4,12,20); Path(new(5,11),new(12,4),new(19,11)); break;
                case Symbol.SelectAll:
                case Symbol.ClearSelection:
                    g.DrawRectangle(pen,4,4,16,16);
                    if (symbol==Symbol.SelectAll)
                    {
                        using var square=new SolidBrush(color);
                        g.FillRectangle(square,8,8,8,8);
                    }
                    break;
                case Symbol.Ruler:
                    Path(new(2,16),new(16,2),new(22,8),new(8,22),new(2,16));
                    Line(6,12,9,15); Line(9,9,11,11); Line(12,6,15,9); break;
                case Symbol.Rotate:
                    g.DrawRectangle(pen,3,11,10,10);
                    g.DrawArc(pen,4,3,17,17,250,130);
                    Path(new(16,11),new(20,15),new(23,10)); break;
                case Symbol.Sliders:
                    Line(3,6,6,6); Circle(8,6,2); Line(10,6,21,6);
                    Line(3,12,14,12); Circle(16,12,2); Line(18,12,21,12);
                    Line(3,18,7,18); Circle(9,18,2); Line(11,18,21,18); break;
                case Symbol.Preview:
                case Symbol.PreviewOff:
                    g.DrawBezier(pen,2,12,7,3,17,3,22,12);
                    g.DrawBezier(pen,2,12,7,21,17,21,22,12); Circle(12,12,3);
                    if (symbol==Symbol.PreviewOff) Line(3,3,21,21);
                    break;
                case Symbol.Dimension:
                case Symbol.FoldOffset:
                    Line(3,5,3,19); Line(21,5,21,19);
                    int end=symbol==Symbol.Dimension ? 21 : 12;
                    Line(3,12,end,12); Path(new(6,9),new(3,12),new(6,15));
                    if (symbol==Symbol.FoldOffset)
                    {
                        Line(12,4,12,7); Line(12,10,12,14); Line(12,17,12,20);
                    }
                    else Path(new(18,9),new(21,12),new(18,15));
                    break;
                case Symbol.BendAngle:
                    Path(new(3,4),new(3,20),new(21,20)); Line(3,20,18,5);
                    Path(new(12,5),new(18,5),new(18,11)); g.DrawArc(pen,-6,11,18,18,-45,45); break;
                case Symbol.Marking:
                    Path(new(4,8),new(4,4),new(20,4),new(20,8)); Line(12,4,12,20); Line(8,20,16,20); break;
                case Symbol.Chamfer:
                    Path(new(3,5),new(7,5),new(10,10),new(10,19),new(3,19),new(3,5));
                    Path(new(21,5),new(17,5),new(14,10),new(14,19),new(21,19),new(21,5)); break;
                case Symbol.Datum:
                    Path(new(4,3),new(4,20),new(21,20)); Path(new(9,16),new(9,8),new(20,8));
                    Path(new(16,5),new(20,8),new(16,11)); Path(new(6,13),new(9,16),new(12,13)); break;
                case Symbol.Target:
                    Circle(12,12,8); Circle(12,12,2);
                    Line(12,2,12,7); Line(12,17,12,22); Line(2,12,7,12); Line(17,12,22,12); break;
                case Symbol.Cut:
                    Circle(6,6,3); Circle(6,18,3); Line(8,8,20,20); Line(8,16,20,4);break;
                case Symbol.Report:
                    Path(new(4,3),new(4,21),new(21,21)); Line(9,11,9,16); Line(14,5,14,16); Line(19,8,19,16);break;
                case Symbol.ReportChart:
                case Symbol.ReportTable:
                case Symbol.ReportLayout:
                case Symbol.ReportLines:
                case Symbol.InspectionFile:
                case Symbol.BendCard:
                    pen.Width=1.4f;
                    Path(new(4,22),new(4,2),new(14,2),new(20,8),new(20,22),new(4,22));
                    Path(new(14,2),new(14,8),new(20,8));
                    Line(7,6,10,6);
                    switch(symbol)
                    {
                        case Symbol.ReportChart:
                            Line(7,18,17,18);Line(8,15,8,12);Line(12,15,12,9);Line(16,15,16,11);break;
                        case Symbol.ReportTable:
                            g.DrawRectangle(pen,7,10,10,8);Line(7,14,17,14);Line(12,10,12,18);break;
                        case Symbol.ReportLayout:
                            Path(new(7,18),new(7,10),new(13,10),new(13,14),new(10,14),new(10,18),new(7,18));
                            Path(new(17,10),new(17,18),new(14,18));break;
                        case Symbol.ReportLines:
                            for(int y=10;y<=18;y+=4) { Line(7,y,8,y);Line(11,y,17,y); }
                            break;
                        case Symbol.InspectionFile:
                            Circle(11,13,3.6f);Line(14,16,17,19);break;
                        case Symbol.BendCard:
                            Path(new(7,11),new(12,9),new(17,11),new(17,17),new(12,15),new(7,17),new(7,11));
                            Line(12,9,12,15);break;
                    }
                    break;
                case Symbol.Excel:
                    Path(new(7,9),new(7,2),new(16,2),new(21,7),new(21,22),new(7,22),new(7,19));
                    Path(new(16,2),new(16,7),new(21,7));
                    g.DrawRectangle(pen,2,9,11,10); Line(5.5f,12,9.5f,16); Line(5.5f,16,9.5f,12);
                    Line(16,11,18,11);Line(16,15,18,15);break;
                case Symbol.Back:
                case Symbol.Arrow:
                    int tip=symbol==Symbol.Arrow?20:4;
                    Line(4,12,20,12);Path(new(12,4),new(tip,12),new(12,20));break;
                case Symbol.OpenFolder:
                    Path(new(13,8),new(11,8),new(9,5),new(2,5),new(2,20),new(21,20),new(21,14));
                    Line(2,11,10,11); Line(13,13,21,5); Path(new(15,5),new(21,5),new(21,11)); break;
                case Symbol.Folder:
                    Path(new(2,5),new(9,5),new(12,8),new(22,8),new(22,20),new(2,20),new(2,5));Line(2,11,22,11);break;
                case Symbol.Download:
                    Path(new(3,15),new(3,21),new(21,21),new(21,15));
                    Line(12,3,12,16); Path(new(6,10),new(12,16),new(18,10));break;
                case Symbol.Stop:
                    g.DrawRectangle(pen,5,5,14,14); break;
                case Symbol.Pen:
                    Path(new(3,21),new(4,16),new(17,3),new(21,7),new(8,20),new(3,21));Line(14,6,18,10);break;
                case Symbol.Filter:
                    Path(new(2,4),new(22,4),new(14,13),new(14,19),new(10,21),new(10,13),new(2,4));break;
                case Symbol.Clock:
                    Circle(12,12,9); Path(new(12,6),new(12,12),new(16,14));break;
                case Symbol.Down:
                    Path(new(6,9),new(12,15),new(18,9));break;
                case Symbol.Info:
                    Circle(12,12,9.5f); Line(12,7,12,7.4f); Line(12,11,12,17); break;
                case Symbol.Cloud:
                    g.DrawArc(pen,2,10,9,9,90,175);
                    g.DrawArc(pen,6,5,12,12,184,180);
                    g.DrawArc(pen,14,11,8,8,270,180);
                    Line(6.5f,19,18,19); break;
                case Symbol.Refresh:
                    g.DrawArc(pen,3,3,18,18,202,134); Path(new(20,3),new(20,9),new(14,9));
                    g.DrawArc(pen,3,3,18,18,22,134); Path(new(4,21),new(4,15),new(10,15)); break;
                case Symbol.Restart:
                    g.DrawArc(pen,3,3,18,18,180,320); Path(new(2,5),new(3,12),new(9,9)); break;
                case Symbol.Error:
                    Circle(12,12,9.5f); Line(9,9,15,15); Line(9,15,15,9); break;
                case Symbol.Warning:
                    Path(new(12,3),new(22,20),new(2,20),new(12,3));
                    Line(12,9,12,13); Line(12,16.5f,12,16.6f); break;
                case Symbol.Person:
                    Circle(12,7.5f,4); g.DrawArc(pen,4,14,16,12,180,180); break;
                case Symbol.Copy:
                    using (var sheet=InterfaceStyle.Rounded(new RectangleF(8,8,13,13),2)) g.DrawPath(pen,sheet);
                    Path(new(5,16),new(3,16),new(3,3),new(16,3),new(16,5)); break;
                case Symbol.Bug:
                    g.DrawArc(pen,8,4,8,8,180,180); Line(9,5,7,2); Line(15,5,17,2);
                    using (var bug=InterfaceStyle.Rounded(new RectangleF(6,8,12,13),5)) g.DrawPath(pen,bug);
                    Line(12,14,12,20); Line(2,14,6,14); Line(18,14,22,14);
                    Line(3,7,7,10); Line(17,10,21,7); Line(3,21,7,18); Line(17,18,21,21); break;
                case Symbol.Windows:
                    using (var fill=new SolidBrush(color))
                        foreach (int x in new[] {2,13})
                            foreach (int y in new[] {2,13}) g.FillRectangle(fill,x,y,9,9);
                    break;
            }
        }
        finally { g.Restore(state); }
    }
}
