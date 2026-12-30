using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// The stock format lives in the material. The last field of the structural
// body's compound name gives the finished dimensions, in authoring order.
internal sealed class PlateBlank
{
    internal readonly double Length, Width, Thickness;
    private PlateBlank(double l, double w, double t) => (Length, Width, Thickness) = (l, w, t);
    internal string Size => ProductMaterial.Mm(Length) + " × " + ProductMaterial.Mm(Width);
    internal string Description => Size + " мм, S = " + ProductMaterial.Mm(Thickness) + " мм";

    internal static PlateBlank? Parse(string name)
    {
        const string number = @"([0-9]+(?:[.,][0-9]+)?)";
        int start = name.LastIndexOf("@/", StringComparison.Ordinal);
        var field = start < 0 ? name : name.Substring(start + 2);
        var m = Regex.Match(field,
            (start < 0 ? @"(?:^|(?<![\dх×x.,]))" : @"^\s*") + number + @"\s*[xх×]\s*" + number + @"\s*[SЅ]\s*=\s*" + number + @"\s*(?:мм)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        var v = new double[3];
        for (int i = 0; i < v.Length; i++)
            if (!double.TryParse(m.Groups[i+1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out v[i]) || !(v[i] > 0 && v[i] < double.PositiveInfinity)) return null;
        return new PlateBlank(v[0], v[1], v[2]);
    }

    internal bool Fits(double x, double y, double depth) =>
        Math.Abs(Thickness - depth) <= .0001 &&
        (Math.Abs(x - Length) < .001 && Math.Abs(y - Width) < .001 ||
         Math.Abs(y - Length) < .001 && Math.Abs(x - Width) < .001);

    internal CuttingDxf Outline()
    {
        var flat = new CuttingDxf();
        flat.Line(0, 0, Length, 0);
        flat.Line(Length, 0, Length, Width);
        flat.Line(Length, Width, 0, Width);
        flat.Line(0, Width, 0, 0);
        if (!flat.Closed) throw new UserInputException("Контур пластины не замкнут.");
        return flat;
    }

    internal readonly struct Plane
    {
        internal readonly double Area;
        private readonly double[]? matrix;
        private readonly Lazy<double[]>? placement;
        private readonly (double X, double Y, double Z) normal;
        private double[] Matrix => matrix ?? placement!.Value;
        internal Plane(double area, double[] matrix) =>
            (Area, this.matrix, placement, normal) = (area, matrix, null, (matrix[8], matrix[9], matrix[10]));
        internal Plane(double area, (double X,double Y,double Z) normal, Func<double[]> placement) =>
            (Area, matrix, this.placement, this.normal) = (area, null, new Lazy<double[]>(placement, false), normal);
        internal (double X,double Y,double Z) Project(double x, double y, double z)
        {
            var m = Matrix;
            x -= m[12]; y -= m[13]; z -= m[14];
            return (x*m[0]+y*m[1]+z*m[2], x*m[4]+y*m[5]+z*m[6], x*m[8]+y*m[9]+z*m[10]);
        }
        internal double Alignment(Plane p) => Math.Abs(normal.X*p.normal.X + normal.Y*p.normal.Y + normal.Z*p.normal.Z);
        internal double Distance(Plane p) => Math.Abs(Offset(p));
        internal double Offset(Plane p)
        {
            var m = Matrix;
            var other = p.Matrix;
            return m[8]*(other[12]-m[12]) + m[9]*(other[13]-m[13]) + m[10]*(other[14]-m[14]);
        }
    }

    // Six mutually orthogonal planes in opposite pairs, with matching areas
    // and volume. A slot, drilled hole, bevel or extra face invalidates this
    // shortcut even when its bounding box still matches the caption.
    internal bool Matches(IReadOnlyList<Plane> planes, int faces, double? m3)
    {
        if (faces != 6 || planes.Count != 6 || m3 == null) return false;
        double volume = Length * Width * Thickness;
        if (!(Math.Abs(m3.Value * 1e9 - volume) < volume * 1e-8)) return false;
        var dimensions = new List<double>();
        for (int i = 0; i < planes.Count; i++)
        {
            int opposite = -1;
            for (int j = 0; j < planes.Count; j++)
            {
                if (i == j) continue;
                double dot = planes[i].Alignment(planes[j]);
                if (dot < 1e-8) continue;
                if (Math.Abs(1 - dot) > 1e-8 || opposite >= 0) return false;
                opposite = j;
            }
            if (opposite < 0) return false;
            double d = planes[i].Distance(planes[opposite]);
            if (!(Math.Abs(planes[i].Area * d - volume) < volume * 1e-8)) return false;
            if (opposite > i) dimensions.Add(d);
        }
        var expected = new[] { Length, Width, Thickness }.OrderBy(x => x);
        return dimensions.Count == 3 && dimensions.OrderBy(x => x)
            .Zip(expected, (a,b) => Math.Abs(a-b) < .001).All(ok => ok);
    }
}

internal sealed partial class KompasAssembly
{
    private static double[] FacePlacement(ComDispatch face)
    {
        using var surface = face.RequireObject("MathSurface");
        return Matrix(surface);
    }

    // IFace parameters are relative to the trimmed face. A plane has
    // one normal everywhere. Non-unit or absent vectors need the full frame.
    private static (double X,double Y,double Z)? PlaneNormal(ComDispatch face)
    {
        try
        {
            using var x=new ComDispatch.OutDouble();
            using var y=new ComDispatch.OutDouble();
            using var z=new ComDispatch.OutDouble();
            if (Convert.ToBoolean(face.Call("GetNormal", .5, .5, x, y, z)))
            {
                double a=x.Value,b=y.Value,c=z.Value;
                if (Math.Abs(a*a+b*b+c*c-1)<1e-10) return (a,b,c);
            }
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { }
        catch (InvalidCastException) { }
        return null;
    }

    private CuttingDxf? InspectFlatBody(ComDispatch part, ComDispatch body, ComponentRow row, double? m3,
        double? singlePartM3 = null, TubeStock? inherited = null)
    {
        bool candidate=row.Spec.FlatCandidate || inherited!=null;
        if (!row.IsItem || row.Problem!="" ||
            !candidate && (!row.Spec.Sheet || row.Sheet && !row.Spec.MeasuredSheet && !row.FlangePart)) return null;
        row.ProfileKey = null;
        row.Blank = null;
        row.Flange = null;
        row.Rectangle = false;
        var planes = new List<PlateBlank.Plane>();
        var caps = new List<ComDispatch>();
        var walls = new List<ComDispatch>();
        CuttingDxf? Reject(string reason)
        {
            // A generic material does not itself imply a manufacturing defect.
            if (!candidate) row.FlatIssue = reason;
            else row.StockReason = reason;
            return null;
        }
        try
        {
            using var solid = As(body, "IFeature7", "ModelObjects");
            int faces = 0;
            bool cone = false, other = false;
            foreach (var item in solid.GetObjects("ModelObjects", 6))
            {
                using var face = As(item, "IFace");
                faces++;
                if (face.GetBool("IsPlanar"))
                {
                    // Side walls normally only need an alignment check. Keep
                    // the cap alive until all offsets and projections are done.
                    var cap = face.Retain();
                    caps.Add(cap);
                    double area=Convert.ToDouble(face.Call("GetArea", 1));
                    planes.Add(PlaneNormal(face) is { } normal
                        ? new PlateBlank.Plane(area, normal, () => FacePlacement(cap))
                        : new PlateBlank.Plane(area, FacePlacement(face)));
                }
                else if (face.GetBool("IsCone")) cone = true;
                // ksExtrusionSurface. A trimmed extrusion is returned as a
                // curve-bounded surface, so inspect the underlying type.
                else if (face.GetBool("IsCylinder") || face.GetInt("BaseSurface3DType") == 8)
                    walls.Add(face.RequireObject("MathSurface"));
                else other = true;
            }
            if (planes.Count < 2) return Reject("Нет двух плоских граней для контура реза");
            int a = Enumerable.Range(0, planes.Count).OrderByDescending(i => planes[i].Area).First();
            var main = planes[a];
            var parallel = Enumerable.Range(0, planes.Count).Where(i => i != a &&
                main.Alignment(planes[i]) > 1 - 1e-8).ToArray();
            if (parallel.Length == 0) return Reject("Не найдена пара параллельных граней");
            if (candidate && row.CreatedByEasySteel && row.Kind==ComponentKind.Body &&
                faces==4 && planes.Count==2 && walls.Count==2 && parallel.Length==1)
            {
                int end=parallel[0];
                double length=main.Distance(planes[end]);
                if (walls.All(w=>ThroughWall(w,main,length)) &&
                    StockChecks.MeasureTube(ReadProfile(caps[a],main),ReadProfile(caps[end],main),
                        main.Area,planes[end].Area,length) is { } tube)
                {
                    row.MissingTubeStock=StockChecks.MissingTubeStock(tube,length);
                    if (inherited!=null && inherited.Matches(tube.Diameter,tube.Wall))
                        inherited.Confirm(row,length);
                }
                return null;
            }
            if (inherited!=null) return null;
            if (row.FlangePart)
            {
                if (other) return Reject("Фланец содержит неподдерживаемые поверхности. Проверьте заготовку");
                var flange=ReadFlange(part,solid,main,planes,caps,m3);
                row.ModelThickness=flange.Depth;
                if (row.Spec.Thickness is not double stockDepth || Math.Abs(stockDepth-flange.Depth)>.0001)
                    return Reject($"Проверьте толщину листа для фланца. По модели {ProductMaterial.Mm(flange.Depth)} мм");
                row.Flange=flange;
                row.ProfileKey=flange.Key;
                row.FlatIssue="";
                row.Dimensions=flange.Dimensions(true);
                return flange.Build(false);
            }
            if (!candidate && !row.Spec.MeasuredSheet && (cone || parallel.Length>1) && !other && row.Plate==null &&
                ReadRoundBlank(solid,main,planes,m3) is RoundBlank blank)
            {
                row.ModelThickness=blank.Depth;
                if (row.Spec.Thickness is not double thickness)
                    return Reject("Не задана толщина листа в материале");
                if (Math.Abs(thickness-blank.Depth)>.0001)
                    return Reject($"Материал {ProductMaterial.Mm(thickness)} мм, модель {ProductMaterial.Mm(blank.Depth)} мм");
                row.Blank=blank;
                row.FlatIssue="";
                return blank.Profile.Flat;
            }
            // A turned envelope validates dimensions, but cannot tell a round
            // bar from a thick-walled tube. Never use it to enable sheet DXF.
            void MeasureTurned(bool plain=false)
            {
                if (candidate && !other && faces<=128 && BendRules.IdentifiedMetal(row.Material) &&
                    ReadRoundBlank(solid,main,planes,m3,allowPlain:plain) is { } turned &&
                    turned.Openings==(turned.Bore>0 ? 1 : 0)) row.Turned=turned;
            }
            if (cone || parallel.Length>1) MeasureTurned();
            if (parallel.Length > 1)
                return Reject("Несколько уровней поверхности. Проверьте ступень или несквозную выборку" +
                    (cone ? " и конические грани" : ""));
            if (cone) return Reject("Коническая поверхность. Проверьте фаску или зенковку");
            if (other) return Reject("Криволинейная поверхность без подтверждённого направления выдавливания");

            int b = parallel[0];
            var opposite = planes[b];
            double depth = Math.Round(main.Distance(opposite), 6);
            if (!(depth > 0)) return Reject("Не определена толщина тела");
            bool inclined = planes.Any(p => main.Alignment(p) > 1e-8 && main.Alignment(p) <= 1 - 1e-8);
            if (inclined && (candidate || row.Kind!=ComponentKind.Part || walls.Count!=0 ||
                !OneSidedChamfers(part,main,planes,caps,m3)))
                return Reject("Наклонная боковая грань. Проверьте скос или фаску");
            if (walls.Any(s => !ThroughWall(s, main, depth)))
                return Reject("Боковая поверхность не проходит перпендикулярно через всю толщину");
            if (!inclined && Math.Abs(main.Area - opposite.Area) > main.Area * 1e-7)
                return Reject("Различаются площади противоположных граней. Проверьте вырезы");
            if (!candidate)
            {
                row.ModelThickness = depth;
                if (row.Spec.Thickness is not double stock)
                    return Reject("Не задана толщина листа в материале");
                if (Math.Abs(depth - stock) > .0001)
                    return Reject($"Материал {ProductMaterial.Mm(stock)} мм, модель {ProductMaterial.Mm(depth)} мм");
            }
            if (row.Plate != null && Math.Abs(row.Plate.Thickness - depth) <= .0001 &&
                row.Plate.Matches(planes, faces, m3))
            {
                row.FlatIssue = "";
                row.Rectangle = true;
                row.Dimensions = row.Plate.Size;
                return row.Plate.Outline();
            }
            var front = ReadProfile(caps[a], main);
            if (!inclined)
            {
                var back = ReadProfile(caps[b], main);
                string issue = front.Check(back, main.Area, opposite.Area, depth, m3, singlePartM3);
                if (issue==SolidProfile.VolumeMismatch && m3 is >0 and <double.PositiveInfinity && inherited==null)
                {
                    // Even with a generic material both caps now prove a flat
                    // outline. Never substitute a different standalone execution.
                    string size=new SheetLayout(front.Flat).Dimensions;
                    row.FlatIssue=$"{issue}. Контур {size} мм, толщина {ProductMaterial.Mm(depth)} мм. "+
                        $"По граням {ProductMaterial.Mm(main.Area*depth)} мм³, в модели {ProductMaterial.Mm(m3.Value*1e9)} мм³. "+
                        "Сверьте исполнение и параметры детали в сборке и исходной модели";
                    return null;
                }
                if (issue != "") return Reject(issue);
            }
            var layout = new SheetLayout(front.Flat);
            row.CaptionIssue = StockChecks.PlateIssue(row, layout);
            if (candidate || row.Spec.MeasuredSheet)
            {
                if (depth>=Math.Min(layout.Width,layout.Height)-.0001)
                {
                    MeasureTurned(plain:true);
                    return Reject("Толщина не меньше поперечного габарита детали");
                }
                row.ConfirmFlatMaterial(depth);
            }
            row.Dimensions = row.CaptionIssue == "" ? row.Plate?.Size ?? layout.Dimensions : layout.Dimensions;
            row.ProfileKey = (inclined ? "Chamfer/" : "") + front.Key;
            row.FlatIssue = "";
            return front.Flat;
        }
        catch (UserInputException ex) { return Reject(ex.Message); }
        catch (Exception ex) when (ex is COMException or InvalidCastException or OverflowException)
        {
            return Reject("КОМПАС не вернул корректные данные для проверки контура");
        }
        finally
        {
            foreach (var cap in caps) cap.Dispose();
            foreach (var wall in walls) wall.Dispose();
        }
    }

    // A one-sided edge chamfer can leave the whole blank on the larger cap.
    // Require straight edges, explicit chamfer operations and the complete
    // planar shell volume. A drafted extrusion never qualifies.
    private bool OneSidedChamfers(ComDispatch part, PlateBlank.Plane main,
        List<PlateBlank.Plane> planes, List<ComDispatch> faces, double? m3)
    {
        if (m3==null || faces.Count>256) return false;
        var operations=ActiveChamfers(part);
        if (operations.Count==0) return false;
        var vertices=new List<(double X,double Y)>();
        var outline=new CuttingDxf();
        double signed=0;
        for (int i=0; i<faces.Count; i++)
        {
            var face=faces[i];
            var plane=planes[i];
            double dot=main.Alignment(plane);
            bool front=dot>1-1e-8 && main.Distance(plane)<1e-6;
            if (dot>1e-8 && dot<=1-1e-8)
            {
                using var owner=face.GetObject("Owner");
                if (owner==null) return false;
                using var operation=As(owner,"IModelObject");
                if (!operations.Contains(operation.GetInt("Reference"))) return false;
            }
            // Signed pyramids from the same point to all oriented faces.
            signed+=plane.Area*plane.Offset(main)*(face.GetBool("NormalOrientation") ? -1 : 1)/3;
            foreach (var obj in face.GetObjects("LimitingEdges"))
            {
                using var edge=As(obj,"IEdge");
                if (!edge.GetBool("IsStraight")) return false;
                var a=ProjectEndpoint(edge,main,true);
                var b=ProjectEndpoint(edge,main,false);
                vertices.Add(a);
                vertices.Add(b);
                if (front) outline.Line(a.X,a.Y,b.X,b.Y);
            }
        }
        return Math.Abs(signed-m3.Value*1e9)<=Math.Max(.0001,m3.Value*100) &&
            CoversChamferedBody(outline,main.Area,vertices);
    }

    internal static bool CoversChamferedBody(CuttingDxf outline,double faceArea,
        IReadOnlyList<(double X,double Y)> vertices)
    {
        var loops=new List<FlatArea.Loop>();
        if (vertices.Count==0 || FlatArea.Measure(outline,loops) is not double area || loops.Count!=1 ||
            Math.Abs(area*1e6-faceArea)>faceArea*1e-7) return false;
        // Every vertex of this polyhedron must project into the same convex
        // polygon. Reject two-sided bevels, overhangs and nested contours.
        foreach (var edge in outline.Geometry)
        {
            if (edge.Kind!="LINE") return false;
            var p=edge.Points;
            double dx=p[2]-p[0], dy=p[3]-p[1];
            double tolerance=1e-6*Math.Sqrt(dx*dx+dy*dy);
            double Side((double X,double Y) v) => dx*(v.Y-p[1])-dy*(v.X-p[0]);
            if (vertices.Any(v=>Side(v)>tolerance) && vertices.Any(v=>Side(v)<-tolerance)) return false;
        }
        return true;
    }

    // Cylinder placement can be the identity even on a rotated part. Use
    // the actual endpoints of a generator in the face's trimmed UV domain.
    private static bool ThroughWall(ComDispatch surface, PlateBlank.Plane plane, double depth)
    {
        double u = (surface.Get<double>("ParamUMin") + surface.Get<double>("ParamUMax")) / 2;
        var a = ProjectPoint(surface, plane, "GetPoint", u, surface.Get<double>("ParamVMin"));
        var b = ProjectPoint(surface, plane, "GetPoint", u, surface.Get<double>("ParamVMax"));
        return Math.Abs(a.X-b.X) < .00001 && Math.Abs(a.Y-b.Y) < .00001 &&
            Math.Abs(Math.Abs(a.Z-b.Z) - depth) < .00001 && Math.Min(Math.Abs(a.Z),Math.Abs(b.Z)) < .00001;
    }

    private static (double X,double Y,double Z) ProjectPoint(ComDispatch geometry, PlateBlank.Plane plane,
        string method, double? u = null, double? v = null)
    {
        using var x = new ComDispatch.OutDouble();
        using var y = new ComDispatch.OutDouble();
        using var z = new ComDispatch.OutDouble();
        object? ok = v.HasValue ? geometry.Call(method, u, v, x, y, z) :
            u.HasValue ? geometry.Call(method, u, x, y, z) : geometry.Call(method, x, y, z);
        if (!Convert.ToBoolean(ok)) throw new UserInputException("Не удалось определить точку контура");
        return plane.Project(x.Value, y.Value, z.Value);
    }

    // For a straight segment use its two actual vertices. No need to
    // fetch the underlying curve or evaluate its parameter range.
    private static (double X,double Y) ProjectEndpoint(ComDispatch edge,PlateBlank.Plane plane,bool start)
    {
        var point=EdgePoint(edge,start);
        var projected=plane.Project(point[0],point[1],point[2]);
        return (projected.X,projected.Y);
    }

    private SolidProfile ReadProfile(ComDispatch face, PlateBlank.Plane plane, bool rimOnly=false, bool conical=false)
    {
        var profile = new SolidProfile();
        foreach (var item in face.GetObjects("LimitingEdges"))
        {
            using var edge = As(item, "IEdge");
            if (edge.GetBool("IsStraight"))
            {
                profile.Line(ProjectEndpoint(edge,plane,true),ProjectEndpoint(edge,plane,false));
                continue;
            }
            using var curve = edge.RequireObject("MathCurve");
            bool circle = edge.GetBool("IsCircle"), arc = !circle && edge.GetBool("IsArc");
            if (conical && !circle && !arc && ReadNurbs(curve,plane,out _,out var xy,out var weights,out var knots))
            {
                profile.Seam(xy,weights,knots);
                continue;
            }
            if (!circle && !arc && !(edge.GetBool("IsEllipse") && curve.GetBool("Closed")))
                throw new UserInputException("Контур содержит неподдерживаемую кривую. Проверьте профиль заготовки");
            var c = ProjectPoint(curve, plane, "GetCentre");
            var center = (c.X,c.Y);
            if (circle)
            {
                if (!rimOnly) profile.Circle(center, curve.Get<double>("Radius"));
                continue;
            }
            double lo = curve.Get<double>("ParamMin"), hi = curve.Get<double>("ParamMax");
            (double X,double Y) Point(double t)
            {
                var p = ProjectPoint(curve, plane, "GetPoint", lo + (hi-lo)*t);
                return (p.X, p.Y);
            }
            if (arc) profile.Arc(center, curve.Get<double>("Radius"), Point(0), Point(.5), Point(1));
            else
            {
                using var first = new ComDispatch.OutDouble();
                using var second = new ComDispatch.OutDouble();
                using var angle = new ComDispatch.OutDouble();
                if (!Convert.ToBoolean(curve.Call("GetEllipseParam", first, second, angle)) ||
                    !(Math.Abs(Math.Abs(angle.Value)-360) < .00001))
                    throw new UserInputException("Не удалось определить размеры эллипса");
                profile.Ellipse(center, Point(0), Point(.25), first.Value, second.Value);
            }
        }
        return profile;
    }
}
