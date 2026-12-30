using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Shared symbols. The cutout marks a drawing, not a feature of the actual part.
internal static class BlankIcons
{
    internal static string Caption(BlankKind kind) => kind switch
    {
        BlankKind.PlainPlate=>"Пластина БЧ без гибов",
        BlankKind.Plate=>"Пластина без гибов",
        BlankKind.BentSheet=>"Гнутый лист",
        BlankKind.ProfileTube=>"Профильная труба",
        BlankKind.RoundTube=>"Круглая труба",
        BlankKind.Beam=>"Двутавр",
        BlankKind.Angle=>"Уголок",
        BlankKind.Channel=>"Швеллер",
        BlankKind.RoundBar=>"Круг",
        BlankKind.Shell=>"Обечайка",
        BlankKind.Billet=>"Изделие-заготовка",
        BlankKind.Part=>"Деталь без выгрузки DXF и IGES",
        BlankKind.SealProfile=>"Уплотнительный профиль",
        BlankKind.Print3D=>"3D-печать по ТТ",
        BlankKind.ReadyPart=>"Готовая деталь",
        BlankKind.Hose=>"Рукав / шланг",
        BlankKind.Insulation=>"Утеплитель",
        BlankKind.Bolt=>"Болт / винт",
        BlankKind.Rivet=>"Заклёпка",
        BlankKind.Washer=>"Шайба",
        BlankKind.Nut=>"Гайка",
        BlankKind.Elbow=>"Отвод",
        BlankKind.Tee=>"Тройник",
        BlankKind.Coupling=>"Муфта",
        BlankKind.Motor=>"Мотор",
        BlankKind.Engine=>"Двигатель",
        BlankKind.Pump=>"Насос",
        BlankKind.Camlock=>"Камлок",
        _=>"Тип заготовки не определён"
    };

    internal static void Draw(Graphics g,BlankKind kind,Rectangle area,Color background,bool selected)
    {
        if (kind==BlankKind.Unknown || area.Width<6 || area.Height<6) return;
        Color ink=SystemInformation.HighContrast ? (selected ? SelectedInk : Ink) : kind switch
        {
            BlankKind.BentSheet or BlankKind.Insulation => Warning,
            BlankKind.ProfileTube or BlankKind.Hose or BlankKind.Beam or BlankKind.Angle or BlankKind.Channel => Positive,
            BlankKind.RoundTube or BlankKind.Elbow or BlankKind.Tee or BlankKind.Coupling
                or BlankKind.Pump or BlankKind.Camlock => Tube,
            BlankKind.RoundBar or BlankKind.Bolt or BlankKind.Rivet or BlankKind.Washer or BlankKind.Nut => Violet,
            BlankKind.Shell => Shell,
            _ => Blue
        };
        if (kind==BlankKind.Billet)
        {
            WorkshopIcons.Draw(g,Symbol.Assembly,area,ink);
            return;
        }
        var state=g.Save();
        try
        {
            float side=Math.Min(area.Width,area.Height);
            g.TranslateTransform(area.X+(area.Width-side)/2f,area.Y+(area.Height-side)/2f);
            g.ScaleTransform(side/32f,side/32f);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var edge=new Pen(ink,1.75f) {LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
            using var face=new SolidBrush(Blend(background,ink,.55f));
            using var wall=new SolidBrush(Blend(background,ink,.22f));
            using var bore=new SolidBrush(background);
            void Facet(Brush fill,params Point[] points)
            {
                g.FillPolygon(fill,points);
                g.DrawPolygon(edge,points);
            }
            void Oval(Brush fill,float x,float y,float w,float h)
            {
                g.FillEllipse(fill,x,y,w,h);
                g.DrawEllipse(edge,x,y,w,h);
            }
            void Pipe(GraphicsPath path,float diameter)
            {
                using var outer=new Pen(ink,diameter+edge.Width) { LineJoin=LineJoin.Round };
                using var inner=new Pen(wall,diameter-edge.Width) { LineJoin=LineJoin.Round };
                g.DrawPath(outer,path);
                g.DrawPath(inner,path);
            }
            switch (kind)
            {
                case BlankKind.Print3D:
                    Facet(face,new(10,3),new(22,3),new(22,10),new(16,15),new(10,10));
                    g.DrawLine(edge,16,15,16,18);
                    for (int y=20;y<=26;y+=3) g.DrawLine(edge,7,y,25,y);
                    g.DrawLine(edge,3,29,29,29);
                    break;
                case BlankKind.SealProfile:
                    Oval(wall,2,7,28,19);
                    Oval(bore,7,11,18,10);
                    g.DrawArc(edge,2,5,28,18,12,156);
                    break;
                case BlankKind.ReadyPart:
                    Facet(wall,new(4,10),new(16,16),new(16,29),new(4,23));
                    Facet(wall,new(16,16),new(28,10),new(28,23),new(16,29));
                    Facet(face,new(4,10),new(16,4),new(28,10),new(16,16));
                    g.DrawLines(edge,new Point[]{new(10,7),new(22,13),new(22,18)});
                    break;
                case BlankKind.Part:
                    // A single step with a bore. All exposed edges use the same 2:1 slope.
                    Facet(wall,new(2,9),new(12,14),new(12,20),new(18,23),new(18,29),new(2,21));
                    Facet(wall,new(18,23),new(30,17),new(30,23),new(18,29));
                    Facet(face,new(12,20),new(24,14),new(30,17),new(18,23));
                    Facet(wall,new(12,14),new(24,8),new(24,14),new(12,20));
                    Facet(face,new(2,9),new(14,3),new(24,8),new(12,14));
                    Oval(bore,9,6.3f,8,4.4f);
                    break;
                case BlankKind.Hose:
                    using (var hose=new GraphicsPath())
                    {
                        hose.AddLine(24,5.5f,10,5.5f);
                        hose.AddArc(4.75f,5.5f,10.5f,10.5f,-90,-180);
                        hose.AddLine(10,16,22,16);
                        hose.AddArc(16.75f,16,10.5f,10.5f,-90,180);
                        hose.AddLine(22,26.5f,8,26.5f);
                        Pipe(hose,5.5f);
                    }
                    Facet(face,new(19,2),new(26,2),new(26,9),new(19,9));
                    Oval(bore,23.5f,2,5,7);
                    Facet(face,new(6,23),new(13,23),new(13,30),new(6,30));
                    Oval(bore,3.5f,23,5,7);
                    break;
                case BlankKind.Insulation:
                    Facet(wall,new(10,23),new(30,22),new(30,25),new(20,30),new(10,26));
                    Facet(face,new(10,23),new(20,18),new(30,22),new(20,27));
                    using (var roll=new GraphicsPath())
                    {
                        // Tangent to the two rims, offset by (10, -5).
                        roll.AddArc(12,3,16,16,243.435f,180);
                        roll.AddArc(2,8,16,16,63.435f,180);
                        roll.CloseFigure();
                        g.FillPath(wall,roll);
                        g.DrawPath(edge,roll);
                    }
                    Oval(face,2,8,16,16);
                    using (var spiral=new GraphicsPath())
                    {
                        spiral.AddBezier(10,21,7,21,5,19,5,16);
                        spiral.AddBezier(5,16,5,9.5f,14.5f,9.5f,14.5f,16);
                        spiral.AddBezier(14.5f,16,14.5f,19.5f,9.5f,19.5f,9.5f,16);
                        g.DrawPath(edge,spiral);
                    }
                    break;
                case BlankKind.Bolt:
                    g.TranslateTransform(16,16);
                    g.RotateTransform(42);
                    Facet(wall,new(-4,-5),new(4,-5),new(4,14),new(2,16),new(-2,16),new(-4,14));
                    for (int y=5;y<=13;y+=4) g.DrawLine(edge,-4,y,4,y-2);
                    Facet(wall,new(-9,-12),new(9,-12),new(9,-6),new(4,-3),new(-4,-3),new(-9,-6));
                    Facet(face,new(-9,-12),new(-4,-15),new(4,-15),new(9,-12),new(4,-9),new(-4,-9));
                    g.DrawLine(edge,-4,-9,-4,-3);
                    g.DrawLine(edge,4,-9,4,-3);
                    break;
                case BlankKind.Rivet:
                    g.TranslateTransform(16,16);
                    g.RotateTransform(42);
                    using (var pin=new Pen(ink,2.5f) {EndCap=LineCap.Round})
                        g.DrawLine(pin,0,4,0,16.5f);
                    Oval(wall,-9.5f,1,19,8);
                    using (var shank=new GraphicsPath())
                    {
                        shank.AddArc(-4.5f,-16,9,6,180,180);
                        shank.AddArc(-4.5f,0,9,5,0,180);
                        shank.CloseFigure();
                        g.FillPath(face,shank);
                        g.DrawPath(edge,shank);
                    }
                    g.DrawArc(edge,-4.5f,-14,9,5,0,180);
                    break;
                case BlankKind.Washer:
                    using (var ring=new GraphicsPath())
                    {
                        ring.AddArc(2,6,28,16,180,180);
                        ring.AddArc(2,10,28,16,0,180);
                        ring.CloseFigure();
                        g.FillPath(wall,ring);
                        g.DrawPath(edge,ring);
                    }
                    Oval(face,2,6,28,16);
                    Oval(bore,9,10,14,8);
                    break;
                case BlankKind.Nut:
                    Facet(wall,new(2,12),new(30,12),new(30,21),new(23,28),new(9,28),new(2,21));
                    Facet(face,new(2,12),new(9,5),new(23,5),new(30,12),new(23,19),new(9,19));
                    Oval(bore,10,8.5f,12,7);
                    g.DrawLine(edge,9,19,9,28);
                    g.DrawLine(edge,23,19,23,28);
                    break;
                case BlankKind.Elbow:
                    using (var elbow=new GraphicsPath())
                    {
                        elbow.AddLine(3,25,3,21);
                        elbow.AddArc(3,3,36,36,180,90);
                        elbow.AddLine(21,3,26,3);
                        elbow.AddLine(26,3,26,13);
                        elbow.AddArc(13,13,16,16,270,-90);
                        elbow.AddLine(13,21,13,25);
                        elbow.CloseFigure();
                        g.FillPath(wall,elbow);
                        g.DrawPath(edge,elbow);
                    }
                    g.DrawArc(edge,7,7,28,28,194,62);
                    Oval(face,3,22,10,6);
                    Oval(bore,23,3,6,10);
                    break;
                case BlankKind.Tee:
                    using (var tee=new GraphicsPath())
                    {
                        tee.AddLines(new Point[]{new(5,5),new(27,5),new(27,15),new(23,15)});
                        tee.AddArc(21,15,4,4,-90,-90);
                        tee.AddLine(21,26,11,26);
                        tee.AddArc(7,15,4,4,0,-90);
                        tee.AddLine(9,15,5,15);
                        tee.CloseFigure();
                        g.FillPath(wall,tee);
                        g.DrawPath(edge,tee);
                    }
                    Oval(face,24,5,6,10);
                    Oval(bore,2,5,6,10);
                    g.DrawLine(edge,11,19,21,19);
                    Oval(bore,11,23,10,6);
                    break;
                case BlankKind.Coupling:
                    g.TranslateTransform(16,16);
                    g.RotateTransform(-35);
                    using (var sleeve=new GraphicsPath())
                    {
                        sleeve.AddArc(3,-10,12,20,270,180);
                        sleeve.AddArc(-15,-10,12,20,90,180);
                        sleeve.CloseFigure();
                        g.FillPath(wall,sleeve);
                        g.DrawPath(edge,sleeve);
                    }
                    g.DrawArc(edge,-2,-10,12,20,270,180);
                    g.DrawArc(edge,-10,-10,12,20,270,180);
                    Oval(face,-15,-10,12,20);
                    Oval(bore,-12,-6,6,12);
                    break;
                case BlankKind.Motor:
                    Facet(face,new(11,25),new(24,25),new(26,28),new(9,28));
                    Facet(face,new(13,4),new(22,4),new(22,9),new(13,9));
                    using (var motor=new GraphicsPath())
                    {
                        motor.AddArc(20,8,10,17,-90,180);
                        motor.AddArc(5,8,10,17,90,180);
                        motor.CloseFigure();
                        g.FillPath(wall,motor);
                        g.DrawPath(edge,motor);
                    }
                    Oval(face,5,8,10,17);
                    Facet(bore,new(2,14),new(10,14),new(10,19),new(2,19));
                    g.DrawLine(edge,18,14,25,14);
                    g.DrawLine(edge,18,19,25,19);
                    break;
                case BlankKind.Engine:
                    // Two cylinder banks and a common crankshaft.
                    Facet(wall,new(4,11),new(12,7),new(16,15),new(20,7),new(28,11),new(21,25),new(11,25));
                    Facet(face,new(2,8),new(11,3),new(13,7),new(4,12));
                    Facet(face,new(19,7),new(21,3),new(30,8),new(28,12));
                    g.DrawLine(edge,6,16,14,12);
                    g.DrawLine(edge,18,12,26,16);
                    Oval(face,10,16,12,12);
                    Oval(bore,13.5f,19.5f,5,5);
                    break;
                case BlankKind.Pump:
                    Facet(face,new(9,22),new(18,22),new(22,28),new(5,28));
                    using (var pump=new GraphicsPath())
                    {
                        pump.AddLines(new Point[]{new(13,5),new(27,5),new(27,12)});
                        pump.AddArc(3,5,20,20,-17.5f,287.5f);
                        pump.CloseFigure();
                        g.FillPath(wall,pump);
                        g.DrawPath(edge,pump);
                    }
                    Facet(face,new(26,3),new(30,3),new(30,14),new(26,14));
                    Oval(face,7.5f,9.5f,11,11);
                    Oval(bore,10.5f,12.5f,5,5);
                    break;
                case BlankKind.Camlock:
                    // The two locking arms distinguish a camlock from a sleeve.
                    using (var socket=new GraphicsPath())
                    {
                        socket.AddLine(11,19,21,19);
                        socket.AddArc(11,24,10,5,0,180);
                        socket.CloseFigure();
                        g.FillPath(face,socket);
                        g.DrawPath(edge,socket);
                    }
                    using (var collar=new GraphicsPath())
                    {
                        collar.AddLine(8,7,24,7);
                        collar.AddArc(8,16,16,7,0,180);
                        collar.CloseFigure();
                        g.FillPath(wall,collar);
                        g.DrawPath(edge,collar);
                    }
                    Oval(face,8,3,16,8);
                    Oval(bore,11.5f,5,9,4);
                    g.DrawLine(edge,8,13,4,24);
                    g.DrawLine(edge,24,13,28,24);
                    Oval(face,5.5f,11,5,5);
                    Oval(face,21.5f,11,5,5);
                    Oval(bore,2,22,4,5);
                    Oval(bore,26,22,4,5);
                    break;
                case BlankKind.PlainPlate:
                case BlankKind.Plate:
                    Facet(wall,new(2,16),new(15,23),new(30,15),new(30,18),new(15,26),new(2,19));
                    Facet(face,new(2,16),new(17,8),new(30,15),new(15,23));
                    g.DrawLine(edge,15,23,15,26);
                    if (kind==BlankKind.Plate)
                    {
                        g.FillEllipse(bore,10.5f,12.4f,11,6.2f);
                        g.DrawEllipse(edge,10.5f,12.4f,11,6.2f);
                    }
                    break;
                case BlankKind.BentSheet:
                    // The two ends of the bend are offset by (10,-6). Keep
                    // the inside radius visible even in the small table icon.
                    Facet(face,new(2,8),new(12,2),new(15,3),new(5,9));
                    using (var inside=new GraphicsPath())
                    {
                        inside.AddLines(new Point[]{new(5,16),new(5,9),new(15,3),new(15,10)});
                        inside.AddBezier(15,10,15,12,16,13,19,14);
                        inside.AddLine(19,14,9,20);
                        inside.AddBezier(9,20,6,19,5,18,5,16);
                        g.FillPath(wall,inside);
                        g.DrawPath(edge,inside);
                    }
                    Facet(face,new(9,20),new(19,14),new(30,20),new(20,26));
                    Facet(wall,new(20,26),new(30,20),new(30,23),new(20,29));
                    using (var end=new GraphicsPath())
                    {
                        end.AddLines(new Point[]{new(2,8),new(5,9),new(5,16)});
                        end.AddBezier(5,16,5,18,6,19,9,20);
                        end.AddLines(new Point[]{new(9,20),new(20,26),new(20,29),new(8,23)});
                        end.AddBezier(8,23,4,21,2,19,2,15);
                        end.CloseFigure();
                        g.FillPath(face,end);
                        g.DrawPath(edge,end);
                    }
                    break;
                case BlankKind.Angle:
                case BlankKind.Channel:
                    Facet(wall,new(2,9),new(12,3),new(16,3),new(16,18),new(30,18),new(30,22),new(20,28),new(2,28));
                    g.DrawLine(edge,6,9,16,3);
                    g.DrawLine(edge,6,24,16,18);
                    g.DrawLine(edge,20,24,30,18);
                    if (kind==BlankKind.Channel)
                    {
                        Facet(wall,new(2,9),new(12,3),new(30,3),new(30,7),new(20,13),new(2,13));
                        g.DrawLine(edge,20,9,30,3);
                        Facet(face,new(2,9),new(20,9),new(20,13),new(6,13),new(6,24),new(20,24),new(20,28),new(2,28));
                    }
                    else Facet(face,new(2,9),new(6,9),new(6,24),new(20,24),new(20,28),new(2,28));
                    break;
                case BlankKind.Beam:
                    Facet(wall,new(2,9),new(12,3),new(30,3),new(30,7),new(23,7),new(23,18),new(30,18),
                        new(30,22),new(20,28),new(2,28),new(2,24),new(9,20),new(9,13),new(2,13));
                    Facet(face,new(2,9),new(20,9),new(20,13),new(13,13),new(13,24),new(20,24),new(20,28),
                        new(2,28),new(2,24),new(9,24),new(9,13),new(2,13));
                    g.DrawLine(edge,20,9,30,3);
                    g.DrawLine(edge,20,13,30,7);
                    g.DrawLine(edge,20,24,30,18);
                    g.DrawLine(edge,13,24,23,18);
                    break;
                case BlankKind.ProfileTube:
                    using (var tube=new GraphicsPath())
                    using (var rim=Rounded(new RectangleF(2,11,17,17),3.5f))
                    using (var opening=Rounded(new RectangleF(5.5f,14.5f,10,10),2))
                    {
                        tube.AddArc(13,3,7,7,234,36);
                        tube.AddArc(23,3,7,7,270,90);
                        tube.AddArc(23,13,7,7,0,54);
                        tube.AddArc(12,21,7,7,54,36);
                        tube.AddArc(2,21,7,7,90,90);
                        tube.AddArc(2,11,7,7,180,54);
                        tube.CloseFigure();
                        g.FillPath(wall,tube);
                        g.DrawPath(edge,tube);
                        g.DrawLine(edge,18,12,29,4);
                        g.FillPath(face,rim);
                        g.DrawPath(edge,rim);
                        g.FillPath(bore,opening);
                        g.DrawPath(edge,opening);
                    }
                    break;
                case BlankKind.RoundTube:
                case BlankKind.RoundBar:
                    using (var body=new GraphicsPath())
                    {
                        body.AddArc(14,3,16,16,236,180);
                        body.AddArc(2,12,16,16,56,180);
                        body.CloseFigure();
                        g.FillPath(wall,body);
                        g.DrawPath(edge,body);
                    }
                    g.FillEllipse(face,2,12,16,16);
                    g.DrawEllipse(edge,2,12,16,16);
                    if (kind==BlankKind.RoundTube)
                    {
                        g.FillEllipse(bore,5.5f,15.5f,9,9);
                        g.DrawEllipse(edge,5.5f,15.5f,9,9);
                    }
                    else g.DrawLine(edge,6,19,9,16);
                    break;
                case BlankKind.Shell:
                    using (var band=new GraphicsPath())
                    {
                        band.AddArc(4,3,24,10,180,180);
                        band.AddArc(4,19,24,10,0,180);
                        band.CloseFigure();
                        g.FillPath(wall,band);
                        g.DrawPath(edge,band);
                    }
                    g.FillEllipse(bore,4,3,24,10);
                    g.DrawEllipse(edge,4,3,24,10);
                    g.DrawLine(edge,20,13,20,28);
                    g.DrawLine(edge,23,12,23,27);
                    break;
            }
        }
        finally { g.Restore(state); }
    }
}
