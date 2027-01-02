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
    internal const string ChamferLayer = "CHAMFER";
    internal const string EngravingLayer = "ENGRAVING";
    internal enum Detail { None, Marking, Centre, Chamfer, Engraving }
    internal sealed class Curve
    {
        internal readonly string Kind;
        internal readonly int Style;
        internal readonly Detail Role;
        internal bool Marking => Role == Detail.Marking;
        internal bool Centre => Role == Detail.Centre;
        internal bool Chamfer => Role == Detail.Chamfer;
        internal bool Engraving => Role == Detail.Engraving;
        internal string Layer => Style == Cut ? "0" : Style == Fold ? "BEND" :
            Engraving ? EngravingLayer : Chamfer ? ChamferLayer : Centre ? "HOLE_CENTERS" : Marking ? "MARKING" : "BEND_ANGLES";
        // Signed area between an elliptic arc and its chord, or the area of a full ellipse.
        internal readonly double? EllipseArea;
        internal readonly double[] Points, Weights, Knots;
        internal Curve(string kind, int style, double[] points, double[]? weights = null, double[]? knots = null,
            Detail role = Detail.None, double? ellipseArea = null)
        {
            EllipseArea = ellipseArea;
            Kind = kind;
            Style = style;
            Role = role;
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
            return new Curve(Kind,Style,p,Weights,Knots,Role,EllipseArea);
        }
    }

    // One snapshot supplies the DXF and its optional native diagnostic fragment.
    internal bool DiagonalMark { get; set; }
    internal CutSelection? Selection;
    // Remember their presence even if the user hides them in the finished file.
    internal bool HasChamferLines { get; private set; }
    private readonly List<Curve> geometry = new();
    internal IReadOnlyList<Curve> Geometry => geometry;
    private readonly List<(int Code, string Value)> entities = new();
    private readonly Dictionary<(long X, long Y), int> endpoints = new();
    private readonly HashSet<string> curves = new(StringComparer.Ordinal);
    private int handle = 0x100;
    private int cutCount;
    internal bool HasFreeformSplines { get; private set; }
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
        if (!curves.Add(curve.Kind + curve.Layer + key)) throw new UserInputException("В развёртке есть повторяющиеся линии.");
        if (curve.Style == Cut) { cutCount++; cutIssue=null; ApprovedIslands=null; }
        if (curve.Chamfer) HasChamferLines = true;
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
        entities.Add((8, curve.Layer));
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

    internal void Line(double x1, double y1, double x2, double y2, bool chamfer = false)
    {
        // A seam on the stock may end on a cut or have a free end of its own.
        var a = Endpoint(x1, y1, !chamfer);
        var b = Endpoint(x2, y2, !chamfer);
        if (a == b) throw new UserInputException("Нулевая длина отрезка в развёртке.");
        Add(new Curve("LINE", chamfer ? Thin : Cut, new[] { x1, y1, x2, y2 },
            role: chamfer ? Detail.Chamfer : Detail.None), a.CompareTo(b) < 0 ? $"{a}/{b}" : $"{b}/{a}");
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
        void Axis(double dx,double dy) => Add(new Curve("LINE",Thin,new[]{x-dx,y-dy,x+dx,y+dy},role:Detail.Centre),
            $"centre/{Number(x)}/{Number(y)}/{Number(dx)}");
        Axis(arm,0);
        Axis(0,arm);
    }

    internal void Circle(double x, double y, double radius, bool chamfer=false)
    {
        if (!(radius > 0)) throw new UserInputException("Некорректный радиус окружности.");
        Add(new Curve("CIRCLE", chamfer ? Thin : Cut, new[] { x, y, radius },
            role:chamfer ? Detail.Chamfer : Detail.None), $"{Number(x)}/{Number(y)}/{Number(radius)}");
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

    // IEllipseArc gives the axis rotation in degrees, but T1 and T2 are
    // ellipse parameters in radians. They differ from the polar angles.
    internal void EllipseArc(double x, double y, double a, double b, double angle,
        double start, double end, bool increasing)
    {
        const double turn = 2 * Math.PI;
        double sweep = end - start;
        if (!(a > 0 && b > 0 && a*b < double.PositiveInfinity &&
            Math.Abs(x) < double.PositiveInfinity && Math.Abs(y) < double.PositiveInfinity && Math.Abs(angle) < double.PositiveInfinity &&
            Math.Abs(sweep) > 0 && Math.Abs(sweep) < turn))
            throw new UserInputException("Некорректные параметры эллиптической дуги.");
        if (increasing && sweep < 0) sweep += turn;
        if (!increasing && sweep > 0) sweep -= turn;
        double phi = (angle % 360) * Math.PI / 180, c = Math.Cos(phi), s = Math.Sin(phi);

        // Each span of at most a quarter turn is a rational quadratic
        // Bezier. The middle pole is the intersection of the two tangents.
        int spans = (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2));
        double step = sweep / spans, w = Math.Cos(step / 2);
        int count = 2 * spans + 1;
        var xy = new double[2 * count];
        var weights = new double[count];
        var knots = new double[count + 3];
        for (int i = 0; i < count; i++)
        {
            double t = i == count - 1 ? end : start + step * i / 2;
            double weight = weights[i] = i % 2 == 0 ? 1 : w;
            double u = a * Math.Cos(t) / weight, v = b * Math.Sin(t) / weight;
            xy[2*i] = x + c*u - s*v;
            xy[2*i+1] = y + s*u + c*v;
            knots[i+1] = i / 2;
        }
        knots[count+1] = knots[count+2] = spans;
        double area = .5 * a * b * (sweep - Math.Sin(sweep));
        Spline(xy, weights, knots, ellipseArea: area);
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
            if (ellipseArea == null) HasFreeformSplines = true;
            Endpoint(xy[0], xy[1]);
            Endpoint(xy[xy.Length - 2], xy[xy.Length - 1]);
        }
        Add(new Curve("SPLINE", label || marking ? Thin : Cut, xy, weights, knots,
            marking ? Detail.Marking : Detail.None, ellipseArea),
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

    internal void Arc(double x, double y, double radius, double start, double end, bool clockwise, bool chamfer = false)
    {
        if (clockwise) (start, end) = (end, start);
        if (!(radius > 0) || (end - start) % 360 == 0) throw new UserInputException("Некорректная дуга.");
        foreach (double angle in new[] { start, end })
        {
            double radians = Math.PI / 180 * angle;
            if (!chamfer) Endpoint(x + radius * Math.Cos(radians), y + radius * Math.Sin(radians));
        }
        Add(new Curve("ARC", chamfer ? Thin : Cut, new[] { x, y, radius, start, end },
            role: chamfer ? Detail.Chamfer : Detail.None),
            $"{Number(x)}/{Number(y)}/{Number(radius)}/{Number(start)}/{Number(end)}");
    }

    internal bool HasBranches => endpoints.Values.Any(n => n > 2);
    internal int GapCount => HasBranches ? 0 : endpoints.Values.Count(n => n == 1) / 2;

    // Match the complete set before changing connectivity. Two candidates
    // sharing a vertex or a bend end cannot disambiguate one another.
    internal void RestoreBendEdges(IReadOnlyList<(Curve Edge, (double X,double Y) BendEnd)> candidates)
    {
        if (candidates.Count == 0 || candidates.Count != GapCount)
            throw new UserInputException("Не удалось однозначно сопоставить разрывы с кромками развёрнутого тела.");
        var vertices = new HashSet<(long,long)>();
        var anchors = new HashSet<(long,long)>();
        foreach (var (edge, bendEnd) in candidates)
        {
            var p = edge.Points;
            bool Free(int i) => OpenEnd(p[i],p[i+1]) && vertices.Add(Connection((p[i],p[i+1])));
            if (!Free(0) || !Free(p.Length-2) || !anchors.Add(Connection(bendEnd)))
                throw new UserInputException("У кромок развёртки совпадают концы разрывов или осей гиба.");
        }
        foreach (var (edge, _) in candidates) Spline(edge.Points,edge.Weights,edge.Knots);
        if (!Closed) throw new UserInputException("Контур по рёбрам развёрнутого тела не замкнут.");
    }

    // A projected chamfer can meet a longer line at a T junction. Only split
    // at an actual free endpoint on the line. Never extend a cutting edge.
    internal CuttingDxf FilterChamfers(Func<double,double,double,double,bool> inside)
    {
        if (!HasBranches) return this;
        // Follow connected straight and circular edges only. A separate
        // closed slot must not disappear, even if it is narrower than the probe.
        var edges = geometry.Where(c => c.Style == Cut && (c.Kind == "LINE" || c.Kind == "ARC")).ToArray();
        (double X,double Y) Point(Curve edge,int i)
        {
            var p = edge.Points;
            if (edge.Kind == "LINE") return (p[2*i],p[2*i+1]);
            double angle = p[3+i] * Math.PI / 180;
            return (p[0]+p[2]*Math.Cos(angle),p[1]+p[2]*Math.Sin(angle));
        }
        var ends = edges.SelectMany(c => new[] { (P:Point(c,0), Edge:c), (P:Point(c,1), Edge:c) }).ToArray();
        var links = ends.ToLookup(e => Connection(e.P), e => e.Edge);
        var pending = new Stack<(long,long)>(endpoints.Where(e => e.Value > 2).Select(e => e.Key));
        var affected = new HashSet<Curve>();
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            foreach (var edge in links[node])
                if (affected.Add(edge))
                    pending.Push(Connection(Point(edge,0)) == node ? Connection(Point(edge,1)) : Connection(Point(edge,0)));
        }
        var open = ends.Select(e => e.P).Where(p => OpenEnd(p.X,p.Y)).ToArray();

        var result = new CuttingDxf();
        bool transferred = false;
        foreach (var curve in geometry)
        {
            var p = curve.Points;
            if (curve.Style == Fold) result.Bend(p[0],p[1],p[2],p[3]);
            else if (curve.Kind == "ARC")
            {
                // Probe radially on the exact arc. A chord can be further
                // from the boundary than the offset on either side.
                double sweep = ((p[4]-p[3])%360+360)%360 * Math.PI/180;
                double offset = Math.Min(.001,p[2]*Math.Min(1,sweep)/100);
                bool Internal(double fraction)
                {
                    double angle = p[3]*Math.PI/180 + sweep*fraction;
                    double c = Math.Cos(angle), s = Math.Sin(angle);
                    double x = p[0]+p[2]*c, y = p[1]+p[2]*s;
                    return inside(x-offset*c,y-offset*s,x+offset*c,y+offset*s);
                }
                bool chamfer=affected.Contains(curve) && Internal(.5) && Internal(.25) && Internal(.75);
                transferred |= chamfer;
                result.Arc(p[0],p[1],p[2],p[3],p[4],false,chamfer);
            }
            else if (curve.Kind == "CIRCLE") result.Circle(p[0],p[1],p[2]);
            else if (curve.Kind == "SPLINE") result.Spline(p,curve.Weights,curve.Knots,ellipseArea:curve.EllipseArea);
            else if (curve.Kind == "LINE" && curve.Style == Cut && !affected.Contains(curve))
                result.Line(p[0],p[1],p[2],p[3]);
            else if (curve.Kind == "LINE" && curve.Style == Cut)
            {
                double dx=p[2]-p[0], dy=p[3]-p[1], length=Math.Sqrt(dx*dx+dy*dy);
                double ux=dx/length, uy=dy/length;
                var stops = new List<double> { length };
                foreach (var point in open)
                {
                    double x=point.X-p[0], y=point.Y-p[1], t=x*ux+y*uy;
                    if (t>1e-5 && t<length-1e-5 && Math.Abs(x*uy-y*ux)<1e-7) stops.Add(t);
                }
                stops.Sort();
                double start=0;
                foreach (double end in stops)
                {
                    bool Internal(double fraction)
                    {
                        double t=start+(end-start)*fraction;
                        double x=p[0]+t*ux, y=p[1]+t*uy;
                        double offset=Math.Min(.001,(end-start)/100);
                        return inside(x-uy*offset,y+ux*offset,x+uy*offset,y-ux*offset);
                    }
                    bool chamfer=Internal(.5) && Internal(.25) && Internal(.75);
                    transferred |= chamfer;
                    result.Line(p[0]+start*ux,p[1]+start*uy,
                        end==length ? p[2] : p[0]+end*ux, end==length ? p[3] : p[1]+end*uy,chamfer);
                    start=end;
                }
            }
            else throw new UserInputException("Неизвестная кривая при проверке фасок.");
        }
        return transferred ? result : this;
    }

    // These strokes never contribute to the cutting endpoints or cut count.
    internal void HideChamferLines() => geometry.RemoveAll(c => c.Chamfer);

    private string? cutIssue;
    internal HashSet<string>? ApprovedIslands;
    internal void RecordContours(IReadOnlyList<FlatArea.Loop> rings) => cutIssue=CutReview.Problem(rings,ApprovedIslands);
    internal string CutIssue
    {
        get
        {
            if (cutIssue==null && Closed) FlatArea.Measure(this);
            return cutIssue ?? "Не удалось восстановить замкнутые контуры реза";
        }
    }

    internal CuttingDxf Route(IEnumerable<Curve> marking,IEnumerable<Curve> omit,ISet<Curve>? seams=null)
    {
        var engraving=new HashSet<Curve>(marking);
        var removed=new HashSet<Curve>(omit);
        var result=new CuttingDxf { DiagonalMark=DiagonalMark,HasChamferLines=HasChamferLines };
        foreach (var curve in geometry)
        {
            if (removed.Contains(curve)) continue;
            var p=curve.Points;
            bool chamfer=seams?.Contains(curve)==true;
            if (engraving.Contains(curve))
                result.geometry.Add(new Curve(curve.Kind,Thin,p,curve.Weights,curve.Knots,Detail.Engraving,curve.EllipseArea));
            else if (curve.Style!=Cut) result.geometry.Add(curve);
            else if (curve.Kind=="LINE") result.Line(p[0],p[1],p[2],p[3],chamfer);
            else if (curve.Kind=="CIRCLE") result.Circle(p[0],p[1],p[2],chamfer);
            else if (curve.Kind=="ARC") result.Arc(p[0],p[1],p[2],p[3],p[4],false,chamfer);
            else if (curve.Kind=="SPLINE") result.Spline(p,curve.Weights,curve.Knots,ellipseArea:curve.EllipseArea);
            else throw new UserInputException("Неизвестная кривая развёртки.");
        }
        return result;
    }

    private void CheckContours()
    {
        if (cutCount == 0) throw new UserInputException("КОМПАС не вернул контуры развёртки.");
        if (!Closed)
            throw new UserInputException("Контур разомкнут или имеет ответвления. Проверьте развёртку.");
        if (CutIssue.Length!=0) throw new UserInputException(CutIssue);
    }

    internal void Save(string path) => WriteFile(path,default,null,(this,0,0,0));

    internal static void SaveSheet(string path,StockGroup group,SheetNester.Board board,CancellationToken token)
    {
        if (board.Parts.Count==0) throw new UserInputException("Нет заготовок на листе.");
        var instances=board.Parts.Select(part=>
        {
            var shape=part.Shape;
            var flat=shape.Item.Layout!.Preview!;
            if (flat.Selection!=shape.Item.Row.CutChoice) throw new UserInputException(CutSelection.Stale);
            return (flat,shape.Angle,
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
        var details=new HashSet<string>(instances.SelectMany(p=>p.Flat.geometry)
            .Where(c=>c.Style==Thin).Select(c=>c.Layer));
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
        Table("LTYPE", "2", details.Count!=0 ? "6" : "5");
        foreach (var entry in new[] { ("3", "ByBlock"), ("4", "ByLayer"), ("5", "Continuous"), ("10", Basic) })
        {
            Record("LTYPE", entry.Item1, "2", "AcDbLinetypeTableRecord", entry.Item2);
            Pair(70, "0"); Pair(3, ""); Pair(72, "65"); Pair(73, "0"); Pair(40, "0");
        }
        if (details.Count!=0)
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
        Table("LAYER", "1", (2 + details.Count).ToString(CultureInfo.InvariantCulture));
        Record("LAYER", "6", "1", "AcDbLayerTableRecord", "0");
        Pair(70, "0"); Pair(62, "7"); Pair(6, Basic); Pair(370, CutWeight);
        Record("LAYER", "7", "1", "AcDbLayerTableRecord", "BEND");
        Pair(70, "0"); Pair(62, "7"); Pair(6, DashTwoDots); Pair(370, DetailWeight);
        foreach (var (id,name) in new[] { ("8","BEND_ANGLES"), ("14","HOLE_CENTERS"),
                     ("13","MARKING"), ("15",ChamferLayer), ("16",EngravingLayer) })
        {
            if (!details.Contains(name)) continue;
            Record("LAYER", id, "1", "AcDbLayerTableRecord", name);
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
