using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace KompasDrawingTools;

// Model space only. Coordinates are already in millimetres in the 1:1 view.
// Keep native arcs and circles instead of tessellating them for the cutter.
internal sealed class CuttingDxf
{
    internal const int Cut = 1, Thin = 2, Fold = 8;
    internal sealed class Curve
    {
        internal readonly string Kind;
        internal readonly int Style;
        internal readonly bool Marking, Centre;
        internal readonly double? EllipseArea;
        internal readonly double[] Points, Weights, Knots;
        internal Curve(string kind, int style, double[] points, double[]? weights = null, double[]? knots = null,
            bool marking = false, double? ellipseArea = null, bool centre = false)
        {
            EllipseArea = ellipseArea;
            Kind = kind;
            Style = style;
            Marking = marking;
            Centre = centre;
            Points = points;
            Weights = weights ?? Array.Empty<double>();
            Knots = knots ?? Array.Empty<double>();
        }

        // Rotate the native curve, then translate it. For an arc or circle
        // only the centre is an XY pair. Spline weights and knots are invariant.
        internal Curve Transform(double degrees,double dx=0,double dy=0)
        {
            double angle=degrees*Math.PI/180, c=Math.Cos(angle), s=Math.Sin(angle);
            var p=(double[])Points.Clone();
            int end=Kind is "ARC" or "CIRCLE" ? 2 : p.Length;
            for (int j=0;j<end;j+=2)
                (p[j],p[j+1])=(c*p[j]-s*p[j+1]+dx,s*p[j]+c*p[j+1]+dy);
            if (Kind=="ARC")
            {
                p[3]=((p[3]+degrees)%360+360)%360;
                p[4]=((p[4]+degrees)%360+360)%360;
            }
            return new Curve(Kind,Style,p,Weights,Knots,Marking,EllipseArea,Centre);
        }
    }

    // One snapshot supplies the DXF and its optional native diagnostic fragment.
    internal bool DiagonalMark { get; set; }
    private readonly List<Curve> geometry = new();
    internal IReadOnlyList<Curve> Geometry => geometry;
    private readonly List<(int Code, string Value)> entities = new();
    private readonly Dictionary<(long X, long Y), int> endpoints = new();
    private readonly HashSet<string> curves = new(StringComparer.Ordinal);
    private int handle = 0x100;
    private int cutCount;
    internal bool HasSplines { get; private set; }
    internal bool Closed => endpoints.Values.All(count => count == 2);
    // KOMPAS v23 dwgdxfExp maps styles 1 and 8 to these exact DXF linetypes.
    // DXF group 370 is in hundredths of a millimetre. The production
    // specification applies to entities and their layers, not the local CAD profile.
    private const string CutWeight = "70", DetailWeight = "35";
    private const string Basic = "K5LT_BASIC", ThinLine = "K5LT_THIN", DashTwoDots = "K5LT_CHAIN_LINE_WITH_2_POINTS";

    private static string Number(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            throw new UserInputException("В развёртке есть некорректные координаты.");
        return value.ToString("0.#########", CultureInfo.InvariantCulture);
    }

    private void Add(Curve curve, string key)
    {
        if (!curves.Add(curve.Kind + curve.Style + key)) throw new UserInputException("В развёртке есть повторяющиеся линии.");
        if (curve.Style == Cut) cutCount++;
        geometry.Add(curve);
    }

    private void Entity(Curve curve)
    {
        string name = curve.Kind;
        int style = curve.Style;
        entities.Add((0, name));
        entities.Add((5, (handle++).ToString("X")));
        entities.Add((330, "A")); // *Model_Space
        entities.Add((100, "AcDbEntity"));
        entities.Add((8, style == Fold ? "BEND" : curve.Centre ? "HOLE_CENTERS" : curve.Marking ? "MARKING" : style == Thin ? "BEND_ANGLES" : "0"));
        entities.Add((6, style == Fold ? DashTwoDots : style == Thin ? ThinLine : Basic));
        entities.Add((62, style == Cut ? "150" : "7"));
        if (style == Cut) entities.Add((420, "33023")); // KOMPAS basic line, RGB 0,128,255
        entities.Add((370, style == Cut ? CutWeight : DetailWeight));
        entities.Add((100, name switch { "LINE" => "AcDbLine", "SPLINE" => "AcDbSpline", _ => "AcDbCircle" }));
        var p = curve.Points;
        if (name == "SPLINE") { WriteSpline(p, curve.Weights, curve.Knots); return; }
        Point(0, p[0], p[1]);
        if (name == "LINE") { Point(1, p[2], p[3]); return; }
        entities.Add((40, Number(p[2])));
        if (name != "ARC") return;
        entities.Add((100, "AcDbArc"));
        entities.Add((50, Number(p[3])));
        entities.Add((51, Number(p[4])));
    }

    private void Point(int index, double x, double y)
    {
        entities.Add((10 + index, Number(x)));
        entities.Add((20 + index, Number(y)));
        entities.Add((30 + index, "0"));
    }

    // Neighbouring projection edges can differ in the last decimal places.
    // Use a 0.00001 mm tolerance for connectivity only, never for coordinates.
    internal bool OpenEnd(double x, double y) =>
        endpoints.TryGetValue(Endpoint(x, y, false), out int count) && count == 1;

    internal (long,long) Connection((double X,double Y) p) => Endpoint(p.X, p.Y, false);

    private (long X, long Y) Endpoint(double x, double y, bool add = true)
    {
        long ix = checked((long)Math.Round(x * 100000)), iy = checked((long)Math.Round(y * 100000));
        for (long i = ix - 1; i <= ix + 1; i++)
        for (long j = iy - 1; j <= iy + 1; j++)
            if (endpoints.TryGetValue((i, j), out int count))
            {
                if (add) endpoints[(i, j)] = count + 1;
                return (i, j);
            }
        if (add) endpoints.Add((ix, iy), 1);
        return (ix, iy);
    }

    internal void Line(double x1, double y1, double x2, double y2)
    {
        var a = Endpoint(x1, y1);
        var b = Endpoint(x2, y2);
        if (a == b) throw new UserInputException("Нулевая длина отрезка в развёртке.");
        Add(new Curve("LINE", Cut, new[] { x1, y1, x2, y2 }), a.CompareTo(b) < 0 ? $"{a}/{b}" : $"{b}/{a}");
    }

    // Fold axes are open by design. Never count them as edges of the cut.
    internal void Bend(double x1, double y1, double x2, double y2, bool arrow = false)
    {
        var a = (Number(x1), Number(y1));
        var b = (Number(x2), Number(y2));
        if (a == b) throw new UserInputException("Нулевая длина линии гиба.");
        Add(new Curve("LINE", arrow ? Thin : Fold, new[] { x1, y1, x2, y2 }),
            a.CompareTo(b) < 0 ? $"{a}/{b}" : $"{b}/{a}");
    }

    internal void HoleCentre(double x,double y,double arm)
    {
        void Axis(double dx,double dy) => Add(new Curve("LINE",Thin,new[]{x-dx,y-dy,x+dx,y+dy},centre:true),
            $"centre/{Number(x)}/{Number(y)}/{Number(dx)}");
        Axis(arm,0);
        Axis(0,arm);
    }

    internal void Circle(double x, double y, double radius)
    {
        if (!(radius > 0)) throw new UserInputException("Некорректный радиус окружности.");
        Add(new Curve("CIRCLE", Cut, new[] { x, y, radius }), $"{Number(x)}/{Number(y)}/{Number(radius)}");
    }

    // Four rational quadratic arcs are an exact affine image of a unit
    // circle. DXF, FRW, the nester and the viewer share the same NURBS.
    internal void Ellipse(double x, double y, double ux, double uy, double vx, double vy)
    {
        double area = Math.PI * Math.Abs(ux * vy - uy * vx);
        if (!(area > 0)) throw new UserInputException("Вырожденный эллипс.");
        double w = Math.Sqrt(.5);
        var points = new[] { x+ux,y+uy, x+ux+vx,y+uy+vy, x+vx,y+vy, x-ux+vx,y-uy+vy,
            x-ux,y-uy, x-ux-vx,y-uy-vy, x-vx,y-vy, x+ux-vx,y+uy-vy, x+ux,y+uy };
        Spline(points, new[] { 1,w,1,w,1,w,1,w,1 }, new[] { 0d,0,0,1,1,2,2,3,3,4,4,4 }, ellipseArea: area);
    }

    internal void Spline(double[] xy, double[] weights, double[] knots, bool label = false, bool marking = false,
        double? ellipseArea = null)
    {
        // KOMPAS exposes the order. DXF needs the degree. A clamped spline
        // meets its first and last control points, so both are cut vertices.
        int count = xy.Length / 2, degree = knots.Length - count - 1;
        if (xy.Length % 2 != 0 || degree < 1 || degree >= count || weights.Length != count ||
            weights.Any(w => !(w > 0)) || knots[degree] != knots[0] || knots[count] != knots.Last() ||
            knots[0] >= knots.Last() || !knots.SequenceEqual(knots.OrderBy(k => k)))
            throw new UserInputException("Неподдерживаемые параметры сплайна.");
        if (!label && !marking)
        {
            HasSplines = true;
            Endpoint(xy[0], xy[1]);
            Endpoint(xy[xy.Length - 2], xy[xy.Length - 1]);
        }
        Add(new Curve("SPLINE", label || marking ? Thin : Cut, xy, weights, knots, marking, ellipseArea),
            string.Join("/", xy.Concat(weights).Concat(knots).Select(Number)));
    }

    private void WriteSpline(double[] xy, double[] weights, double[] knots)
    {
        int count = xy.Length / 2, degree = knots.Length - count - 1;
        entities.Add((210, "0")); entities.Add((220, "0")); entities.Add((230, "1"));
        bool rational = weights.Any(w => w != 1);
        entities.Add((70, rational ? "12" : "8"));
        entities.Add((71, degree.ToString(CultureInfo.InvariantCulture)));
        entities.Add((72, knots.Length.ToString(CultureInfo.InvariantCulture)));
        entities.Add((73, count.ToString(CultureInfo.InvariantCulture)));
        entities.Add((74, "0"));
        foreach (double k in knots) entities.Add((40, Number(k)));
        if (rational) foreach (double w in weights) entities.Add((41, Number(w)));
        for (int i = 0; i < count; i++) Point(0, xy[2 * i], xy[2 * i + 1]);
    }

    internal void Arc(double x, double y, double radius, double start, double end, bool clockwise)
    {
        if (clockwise) (start, end) = (end, start);
        if (!(radius > 0) || (end - start) % 360 == 0) throw new UserInputException("Некорректная дуга.");
        foreach (double angle in new[] { start, end })
        {
            double radians = Math.PI / 180 * angle;
            Endpoint(x + radius * Math.Cos(radians), y + radius * Math.Sin(radians));
        }
        Add(new Curve("ARC", Cut, new[] { x, y, radius, start, end }),
            $"{Number(x)}/{Number(y)}/{Number(radius)}/{Number(start)}/{Number(end)}");
    }

    private void CheckContours()
    {
        if (cutCount == 0) throw new UserInputException("КОМПАС не вернул контуры развёртки.");
        if (!Closed)
            throw new UserInputException("Контур разомкнут или имеет ответвления. Проверьте развёртку.");
    }

    internal void Save(string path) => WriteFile(path,default,null,(this,0,0,0));

    internal static void SaveSheet(string path,StockGroup group,SheetNester.Board board,CancellationToken token)
    {
        if (board.Parts.Count==0) throw new UserInputException("Нет заготовок на листе.");
        var instances=board.Parts.Select(part=>
        {
            var shape=part.Shape;
            return (shape.Item.Layout!.Preview!,shape.Angle,
                StockPlan.Edge+part.X-shape.OriginX,StockPlan.Edge+part.Y-shape.OriginY);
        }).ToArray();
        new CuttingDxf().WriteFile(path,token,group,instances);
    }

    private void WriteFile(string path,CancellationToken token,StockGroup? sheet,
        params (CuttingDxf Flat,double Angle,double X,double Y)[] instances)
    {
        handle = 0x100;
        // Validate each part separately. With zero clearance multiple
        // independent contours can have endpoints at the same position.
        foreach (var flat in instances.Select(p=>p.Flat).Distinct())
        {
            token.ThrowIfCancellationRequested();
            flat.CheckContours();
        }
        int next=checked(handle+instances.Sum(p=>p.Flat.geometry.Count));
        bool angles=instances.Any(p=>p.Flat.geometry.Any(c=>c.Style==Thin && !c.Marking && !c.Centre));
        bool centres=instances.Any(p=>p.Flat.geometry.Any(c=>c.Centre));
        bool marking=instances.Any(p=>p.Flat.geometry.Any(c=>c.Marking));
        using var output = new StreamWriter(path, false, Encoding.ASCII);
        void Pair(int code, string value)
        {
            output.WriteLine(code.ToString(CultureInfo.InvariantCulture));
            output.WriteLine(value);
        }
        Pair(0, "SECTION"); Pair(2, "HEADER");
        Pair(9, "$ACADVER"); Pair(1, "AC1018");
        Pair(9, "$HANDSEED"); Pair(5, next.ToString("X"));
        Pair(9, "$INSUNITS"); Pair(70, "4");
        Pair(9, "$MEASUREMENT"); Pair(70, "1");
        if (sheet!=null)
        {
            // Stock bounds are metadata, never an extra machine cut.
            Pair(9,"$INSBASE"); Pair(10,"0"); Pair(20,"0"); Pair(30,"0");
            Pair(9,"$EXTMIN"); Pair(10,"0"); Pair(20,"0"); Pair(30,"0");
            Pair(9,"$EXTMAX"); Pair(10,Number(sheet.Length)); Pair(20,Number(sheet.Width)); Pair(30,"0");
            Pair(9,"$LIMMIN"); Pair(10,"0"); Pair(20,"0");
            Pair(9,"$LIMMAX"); Pair(10,Number(sheet.Length)); Pair(20,Number(sheet.Width));
        }
        Pair(0, "ENDSEC");
        // KOMPAS v23's DWG/DXF importer requires the symbol tables.
        void Table(string name, string id, string count)
        {
            Pair(0, "TABLE"); Pair(2, name); Pair(5, id); Pair(330, "0");
            Pair(100, "AcDbSymbolTable"); Pair(70, count);
        }
        void Record(string type, string id, string owner, string subclass, string name)
        {
            Pair(0, type); Pair(5, id); Pair(330, owner);
            Pair(100, "AcDbSymbolTableRecord"); Pair(100, subclass); Pair(2, name);
        }
        void Space(string name, string id, string first, string last)
        {
            Pair(0, "BLOCK"); Pair(5, first); Pair(330, id); Pair(100, "AcDbEntity"); Pair(8, "0");
            Pair(100, "AcDbBlockBegin"); Pair(2, name); Pair(70, "0");
            Pair(10, "0"); Pair(20, "0"); Pair(30, "0"); Pair(3, name); Pair(1, "");
            Pair(0, "ENDBLK"); Pair(5, last); Pair(330, id); Pair(100, "AcDbEntity"); Pair(8, "0");
            Pair(100, "AcDbBlockEnd");
        }
        Pair(0, "SECTION"); Pair(2, "TABLES");
        Table("LTYPE", "2", angles || marking || centres ? "6" : "5");
        foreach (var entry in new[] { ("3", "ByBlock"), ("4", "ByLayer"), ("5", "Continuous"), ("10", Basic) })
        {
            Record("LTYPE", entry.Item1, "2", "AcDbLinetypeTableRecord", entry.Item2);
            Pair(70, "0"); Pair(3, ""); Pair(72, "65"); Pair(73, "0"); Pair(40, "0");
        }
        if (angles || marking || centres)
        {
            Record("LTYPE", "12", "2", "AcDbLinetypeTableRecord", ThinLine);
            Pair(70, "0"); Pair(3, ""); Pair(72, "65"); Pair(73, "0"); Pair(40, "0");
        }
        Record("LTYPE", "11", "2", "AcDbLinetypeTableRecord", DashTwoDots);
        Pair(70, "0"); Pair(3, "Dash double dot"); Pair(72, "65"); Pair(73, "6"); Pair(40, "12");
        foreach (string segment in new[] { "4", "-2", "1", "-2", "1", "-2" })
        {
            Pair(49, segment); Pair(74, "0");
        }
        Pair(0, "ENDTAB");
        Table("LAYER", "1", (2 + (centres ? 1 : 0) + (angles ? 1 : 0) + (marking ? 1 : 0)).ToString(CultureInfo.InvariantCulture));
        Record("LAYER", "6", "1", "AcDbLayerTableRecord", "0");
        Pair(70, "0"); Pair(62, "7"); Pair(6, Basic); Pair(370, CutWeight);
        Record("LAYER", "7", "1", "AcDbLayerTableRecord", "BEND");
        Pair(70, "0"); Pair(62, "7"); Pair(6, DashTwoDots); Pair(370, DetailWeight);
        if (angles)
        {
            Record("LAYER", "8", "1", "AcDbLayerTableRecord", "BEND_ANGLES");
            Pair(70, "0"); Pair(62, "7"); Pair(6, ThinLine); Pair(370, DetailWeight);
        }
        if (centres)
        {
            Record("LAYER", "14", "1", "AcDbLayerTableRecord", "HOLE_CENTERS");
            Pair(70, "0"); Pair(62, "7"); Pair(6, ThinLine); Pair(370, DetailWeight);
        }
        if (marking)
        {
            Record("LAYER", "13", "1", "AcDbLayerTableRecord", "MARKING");
            Pair(70, "0"); Pair(62, "7"); Pair(6, ThinLine); Pair(370, DetailWeight);
        }
        Pair(0, "ENDTAB");
        Table("BLOCK_RECORD", "9", "2");
        Record("BLOCK_RECORD", "A", "9", "AcDbBlockTableRecord", "*Model_Space");
        Record("BLOCK_RECORD", "B", "9", "AcDbBlockTableRecord", "*Paper_Space");
        Pair(0, "ENDTAB"); Pair(0, "ENDSEC");
        Pair(0, "SECTION"); Pair(2, "BLOCKS");
        Space("*Model_Space", "A", "C", "D");
        Space("*Paper_Space", "B", "E", "F");
        Pair(0, "ENDSEC");
        Pair(0, "SECTION"); Pair(2, "ENTITIES");
        // Buffer at most one entity even when the sheet has many copies of
        // a marked blank with hundreds of splines.
        foreach (var (flat,angle,x,y) in instances)
        foreach (var curve in flat.Geometry)
        {
            token.ThrowIfCancellationRequested();
            entities.Clear();
            Entity(sheet==null ? curve : curve.Transform(angle,x,y));
            foreach (var entry in entities) Pair(entry.Code,entry.Value);
        }
        entities.Clear();
        Pair(0, "ENDSEC"); Pair(0, "EOF");
    }
}
