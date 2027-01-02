using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private CuttingDxf BuildUnfold(ComDispatch docs, ComDispatch doc, ComDispatch part, string source, ComDispatch? body,
        ExportOptions options, ExportResult result, ComponentRow row, bool details, CancellationToken token,
        bool proveSymmetry)
    {
        using var feature = As(part, "IFeature7");
        int? bodyId = body?.GetInt("BodyId");
        if (body == null && Objects(feature.GetById(2010, "ResultBodies")).Count() != 1)
            throw new UserInputException("Для развёртки требуется одно листовое тело.");
        using var sheet = As(part, "ISheetMetalContainer");
        using var parameters = sheet.RequireObject("SheetMetalBendUnfoldParameters");
        bool angles = options.HasFlag(ExportOptions.BendAngles);
        result.SourceUnfolded = parameters.GetBool("Unfold");
        if (result.SourceUnfolded)
        {
            using var model = As(doc, "IKompasDocument3D");
            parameters.Set("Unfold", false);
            if (!Convert.ToBoolean(model.Call("RebuildDocument")) || parameters.GetBool("Unfold"))
                throw new UserInputException("Не удалось прочитать углы согнутой модели.");
        }
        if (Objects(parameters.GetById(4503, "ExcludedBendObjects")).Any())
            throw new UserInputException("В развёртке есть исключённые сгибы.");

        if (details)
        {
            try { result.Solid = SolidMesh(part, row, token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { result.Warnings.Add("Без изометрии · " + ex.Message); }
        }
        token.ThrowIfCancellationRequested();
        if (row.HasLouvers || ActiveLouvers(sheet))
        {
            if (!row.HasLouvers || !row.PrepareBlank || !options.HasFlag(ExportOptions.BeforeLouvers) ||
                row.RolledShell || row.HasBends || bodyId.HasValue || row.Kind!=ComponentKind.Part)
                throw new UserInputException("Жалюзи требуют отдельной подготовки. Для DXF до формовки нужна плоская деталь с одним телом. Обновите состав.");
            return BeforeLouvers(doc,part,sheet,row,result,token);
        }
        if (row.RollHoles>0)
        {
            if (!row.RolledShell || !row.PrepareBlank || !options.HasFlag(ExportOptions.BeforeDrilling) ||
                bodyId.HasValue || row.Kind!=ComponentKind.Part) throw new UserInputException(DrillingIssue);
            return BeforeDrilling(doc,part,row,result,token);
        }
        if (row.RolledShell)
            return UnrollShell(doc, parameters, bodyId, row);
        bool created=parameters.GetBool("IsCreated");
        var savedMatrix=created ? UnfoldMatrix(doc) : null;
        // UpdateParam can persist a fixed face without creating ksVPUnfold.
        // Only recover a single flat solid with a unique pair of sheet skins.
        bool missingView=created && savedMatrix==null;
        if (missingView && (row.HasBends || bodyId!=null || row.ModelThickness is not (>0 and <double.PositiveInfinity)))
            throw new UserInputException("В модели нет ориентации «Развёртка». Задайте её в КОМПАСе.");
        double[] matrix;
        if (savedMatrix!=null && (row.HasBends || !(row.ModelThickness>0)))
            matrix=savedMatrix;
        else
        {
            matrix=CreateUnfold(doc,feature,parameters,bodyId,row,token,savedMatrix,requireSkin:missingView);
            if (matrix!=savedMatrix) SaveCopy(doc,source);
            if (missingView) result.Notes.Add("Ориентация развёртки восстановлена по плоскостям листа.");
        }

        using var versions = As(part, "IEmbodimentsManager");
        int index = versions.GetInt("CurrentEmbodimentIndex");
        var bends = result.Bends;
        var splines = new List<CuttingDxf.Curve>();
        var dxf=Project();
        // A saved view tilted to the sheet can project both skins, omit the
        // bend axes and turn round holes into ellipses. Reorient only the copy.
        bool MissingAxes() => !dxf.Geometry.Any(c=>c.Style==CuttingDxf.Fold);
        int count=row.HasBends && MissingAxes() ? FoldCount(feature,bodyId) : 0;
        if (count>0)
        {
            if (savedMatrix!=null)
            {
                matrix=CreateUnfold(doc,feature,parameters,bodyId,row,token);
                SaveCopy(doc,source);
                splines.Clear();
                dxf=Project();
            }
            if (MissingAxes())
            {
                // A closed end view is just as unsafe as an open projection.
                // An alternative must prove the area and every expected axis.
                if (bodyId!=null || row.ModelThickness is not double thickness || !(thickness>0))
                    throw new UserInputException(PlaneIssue);
                CreateUnfold(doc,feature,parameters,bodyId,row,token,matrix);
                var plane=RebuiltSheetPlane(doc,parameters,thickness,token);
                matrix=plane.Matrix;
                SaveCopy(doc,source);
                splines.Clear();
                dxf=Project();
                if (!dxf.Closed || dxf.Geometry.Count(c=>c.Style==CuttingDxf.Fold)!=count ||
                    FlatArea.Measure(dxf) is not double area || !SameSheetArea(area*1e6,plane.Area))
                    throw new UserInputException(PlaneIssue);
            }
            result.Notes.Add("Ориентация развёртки уточнена по неподвижной грани.");
        }
        int gaps = dxf.GapCount;
        bool missingBendEdge = splines.Count == 0 && gaps > 0 && bends.Count > 0 &&
            bends.Count == dxf.Geometry.Count(c => c.Style == CuttingDxf.Fold);
        if (splines.Count > 0 || missingBendEdge)
        {
            using var embodiment = versions.RequireObject("CurrentEmbodiment");
            bool mirrored=embodiment.GetBool("LeftHandedCS");
            if (mirrored) MirrorViewY(matrix);
            bool verifyFace=missingBendEdge && gaps>2*bends.Count;
            // After the projection closes there is no face picking. Count
            // openings on the folded solid before rebuilding the copy. Never
            // guess which of the recovered edges belongs to a closed forming.
            bool forming=ClosedFormingFaces(sheet)!=null;
            int? openings=forming ? (result.Solid ?? SolidMesh(part,row,token)).ThroughOpenings() : null;
            dxf=ReadFlatEdges(doc, parameters, matrix, dxf, splines, bodyId, verifyFace,
                mirrored, row.ModelThickness, result, token);
            if (forming) dxf=CheckFormingContours(dxf,openings,(_,_,_,_)=>false);
            if (verifyFace) result.Notes.Add("Контур подтверждён по рёбрам и площади лицевой стороны развёрнутого тела.");
            else if (missingBendEdge) result.Notes.Add(gaps == 1
                ? "Кромка у оси гиба подтверждена по развёрнутому телу."
                : $"Кромки у осей гибов подтверждены по развёрнутому телу ({gaps}).");
        }
        if (proveSymmetry)
        {
            if (!FlatComparison.SymmetricBlank(dxf,bends))
                throw new UnresolvedMirrorException("Зеркальная вставка без отдельного исполнения. Проверьте контур и гибы в M3D.");
            result.Notes.Add("Зеркальная вставка · симметрия контура, осей, радиусов и направлений гибов подтверждена.");
        }
        dxf = PreferInward(dxf,result);
        if (angles)
            foreach (var bend in bends)
                AddBendLabel(docs, doc, bend, dxf, result,options.HasFlag(ExportOptions.RightAngles));
        return dxf;

        CuttingDxf Project()
        {
            token.ThrowIfCancellationRequested();
            // Only the curves in this temporary view are exported. Saving the
            // drawing itself would also include the frame, stamp and annotations.
            using var drawing = docs.Call("Add", 1, false) as ComDispatch ??
                throw new UserInputException("Не удалось создать чертёж для развёртки.");
            return WithCleanup(() =>
            {
                using var doc2D = As(drawing, "IKompasDocument2D");
                using var manager = doc2D.RequireObject("ViewsAndLayersManager");
                using var views = manager.RequireObject("Views");
                using var view = views.Call("Add", 2) as ComDispatch ?? // vt_Arbitrary
                    throw new UserInputException("Не удалось создать вид развёртки.");
                using var projection = As(view, "IAssociationView");
                projection.Set("SourceFileName", source);
                using var viewVersions = As(projection, "IEmbodimentsManager");
                if (index != viewVersions.GetInt("CurrentEmbodimentIndex"))
                    viewVersions.Call("SetCurrentEmbodiment", index);
                if (body != null && !Convert.ToBoolean(projection.Call("SetProjectionObjects", body)))
                    throw new UserInputException("КОМПАС не выбрал тело для развёртки.");
                projection.Set("Unfold", true);
                view.Set("Scale", 1d);
                projection.Set("ProjectionMatrix", matrix);
                projection.Set("VisibleLinesStyle", 1);
                projection.SetById(2021, "CenterLinesVisible", false);
                projection.Set("BendLinesVisible", true);
                projection.Set("BendLinesStyle", 8); // ksCSDash2Dots
                foreach (string flag in new[] { "BreakLinesVisible", "HiddenLines",
                             "HiddenLinesVisible", "UseOcclusion" })
                    projection.Set(flag, false);
                using var elements = As(view, "IAssociationViewElements");
                foreach (string flag in new[] { "CreateAxis", "CreateCentresMarkers", "CreateCircularCentres",
                             "CreateLinearCentres", "ProjectAllDesignations", "ProjectAllObjects", "ProjectSketches",
                             "ProjectCurves", "ProjectPoints", "ProjectSurfaces", "ProjectThreads" })
                    elements.Set(flag, false);
                elements.Set("ProjectBodies", true);

                if (!Convert.ToBoolean(view.Call("Update")) || !view.GetBool("Valid") || !projection.GetBool("Unfold") ||
                    !projection.GetBool("BendLinesVisible") || projection.GetInt("BendLinesStyle") != 8 ||
                    viewVersions.GetInt("CurrentEmbodimentIndex") != index ||
                    view.Get<double>("Scale") != 1 ||
                    !string.Equals(projection.Get<string>("SourceFileName"), source, StringComparison.OrdinalIgnoreCase) ||
                    !SameMatrix(projection.Get<double[]>("ProjectionMatrix"), matrix))
                    throw new UserInputException("КОМПАС не подтвердил ориентацию и масштаб развёртки.");

                if (body != null)
                {
                    using var model = As(doc, "IKompasDocument3D");
                    var ids = Objects(projection.Call("GetProjectionObjects", model)).Select(obj =>
                    {
                        using var solid = As(obj, "IBody7");
                        return solid.GetInt("BodyId");
                    }).ToArray();
                    if (ids.Length != 1 || ids[0] != bodyId)
                        throw new UserInputException("Вид развёртки не соответствует выбранному телу.");
                }
                using var geometry = As(view, "IDrawingContainer");
                var dxf = ReadCurves(geometry, token:token);
                if (!dxf.Closed && dxf.HasFreeformSplines)
                    dxf = ReadCurves(geometry, splines, token);
                // Pick the same side for the viewer, DXF, FRW and stock layouts, even without annotations.
                {
                    using var model = As(doc, "IKompasDocument3D");
                    if (splines.Count==0 && (dxf.Closed || dxf.HasBranches))
                    {
                        var faces=ClosedFormingFaces(sheet);
                        if (body==null && (dxf.HasBranches || row.HasSheetChamfers))
                            dxf=CheckChamferLines(projection,model,part,dxf,row,result,token,faces!=null);
                        if (dxf.Closed && faces!=null)
                            dxf=CheckClosedFormings(faces,part,projection,model,row,dxf,result);
                    }
                    foreach (var line in dxf.Geometry.Where(c => c.Style == CuttingDxf.Fold))
                    {
                        try { bends.Add(LocateBend(projection, model, line.Points, row.ModelThickness)); }
                        catch (Exception ex) when (!angles) { result.Warnings.Add(ex.Message); }
                    }
                }
                return dxf;
            }, () => CloseHidden(drawing, doc));
        }
    }

    // A left-handed view reverses the projected Y coordinates relative to
    // the part origin. Its saved placement can be far from that origin.
    internal static void MirrorViewY(double[] m)
    {
        double offset=m[12]*m[4]+m[13]*m[5]+m[14]*m[6];
        for (int i=0;i<3;i++)
        {
            m[12+i]-=2*offset*m[4+i];
            m[4+i]=-m[4+i];
        }
    }

    private static bool SameMatrix(double[] actual, double[] expected) =>
        actual.Length == expected.Length && actual.Zip(expected, (a, b) => Math.Abs(a - b) < 1e-8).All(equal => equal);

    private double[]? UnfoldMatrix(ComDispatch doc)
    {
        // In v23 setting ProjectionName alone can silently select the front
        // view. Use the transform saved for ksVPUnfold, in any UI language.
        using var model = As(doc, "IKompasDocument3D1");
        using var views = model.RequireObject("ViewProjectionManager");
        int count = views.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var view = views.RequireObject("ViewProjection", i);
            if (view.GetInt("ViewProjectonType") == 9) return Matrix(view);
        }
        return null;
    }

    private static double[] Matrix(ComDispatch obj)
    {
        using var placement = obj.RequireObject("Placement");
        if (placement.Call("GetMatrix3D") is double[] matrix && matrix.Length == 16) return matrix;
        throw new UserInputException("Не удалось определить плоскость развёртки.");
    }

    private static bool MatchesBody(ComDispatch face, int? id)
    {
        if (id == null) return true;
        using var owner = face.RequireObject("Body");
        return owner.GetInt("BodyId") == id;
    }

    private CuttingDxf ReadCurves(ComDispatch geometry, List<CuttingDxf.Curve>? deferred = null, CancellationToken token = default)
    {
        var dxf = new CuttingDxf();
        foreach (string collection in new[] { "Beziers", "NurbsesByPoints",
                     "PolyLines2D", "DrawingContours", "ConicCurves", "MacroObjects", "Rectangles", "RegularPolygons" })
        {
            using var curves = geometry.RequireObject(collection);
            if (curves.GetInt("Count") != 0)
                throw new UserInputException("На развёртке есть неподдерживаемые кривые (" + collection + ").");
        }

        foreach (string collection in new[] { "LineSegments", "Arcs", "Circles", "Ellipses", "EllipseArcs", "Nurbses" })
        {
            using var source = geometry.RequireObject(collection);
            using var curves = As(source, "I" + collection);
            int count = curves.GetInt("Count");
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                using var curve = curves.RequireObject("Item", i);
                curves.BindDrawingItem(curve);
                int style = curve.GetInt("Style");
                if (style != 1 && !(style == 8 && collection == "LineSegments"))
                    throw new UserInputException($"Неожиданный стиль линии на развёртке ({style}).");
                double Value(string key) => curve.Get<double>(key);
                if (style == 8) dxf.Bend(Value("X1"), Value("Y1"), Value("X2"), Value("Y2"));
                else if (collection == "LineSegments") dxf.Line(Value("X1"), Value("Y1"), Value("X2"), Value("Y2"));
                else if (collection == "Arcs")
                    dxf.Arc(Value("Xc"), Value("Yc"), Value("Radius"), Value("Angle1"), Value("Angle2"), curve.GetBool("Direction"));
                else if (collection == "Ellipses")
                {
                    double a=Value("SemiAxisA"), b=Value("SemiAxisB"), angle=Value("Angle")*Math.PI/180;
                    double c=Math.Cos(angle), s=Math.Sin(angle);
                    dxf.Ellipse((double)curve.GetById(1,"Xc")!,Value("Yc"),a*c,a*s,-b*s,b*c);
                }
                else if (collection == "EllipseArcs")
                    dxf.EllipseArc((double)curve.GetById(1, "Xc")!, Value("Yc"), Value("SemiAxisA"), Value("SemiAxisB"),
                        Value("Angle"), Value("T1"), Value("T2"), curve.GetBool("Direction"));
                else if (collection == "Nurbses")
                {
                    using var points = new ComDispatch.OutValue();
                    using var weights = new ComDispatch.OutValue();
                    using var knots = new ComDispatch.OutValue();
                    if (!Convert.ToBoolean(curve.Call("GetNurbsParams", points, weights, knots)) ||
                        points.Variant is not double[] xy || weights.Variant is not double[] w ||
                        knots.Variant is not double[] u || curve.GetBool("Periodic"))
                        throw new UserInputException("КОМПАС не вернул параметры открытого сплайна.");
                    if (deferred == null) dxf.Spline(xy, w, u);
                    else deferred.Add(new CuttingDxf.Curve("SPLINE",CuttingDxf.Cut,xy,w,u));
                }
                else
                    // ICircle and IEllipseArc use a Cyrillic 'с' in Xc in the v23 dispatch table.
                    dxf.Circle((double)curve.GetById(1, "Xc")!, Value("Yc"), Value("Radius"));
            }
        }
        return dxf;
    }

    // FindFace works on the original associative view. A visible chamfer
    // still bounds the blank when one side of its projected line is empty.
    private HashSet<int> ActiveChamfers(ComDispatch part)
    {
        using var container = As(part,"IModelContainer","Chamfers");
        using var operations = container.RequireObject("Chamfers");
        var chamfers = new HashSet<int>();
        int count=operations.GetInt("Count");
        for (int i=0; i<count; i++)
        {
            using var operation = operations.RequireObject("Item",i);
            using var feature = As(operation,"IFeature7","Excluded","IsRollBacked","Valid");
            if (!feature.GetBool("Excluded") && !feature.GetBool("IsRollBacked") && feature.GetBool("Valid"))
                chamfers.Add(operation.GetInt("Reference"));
        }
        return chamfers;
    }

    private CuttingDxf CheckChamferLines(ComDispatch projection, ComDispatch model, ComDispatch part,
        CuttingDxf flat,ComponentRow row,ExportResult result,CancellationToken token,bool checkFormingsNext)
    {
        var chamfers = ActiveChamfers(part);
        if (chamfers.Count == 0) return flat;

        bool Chamfer(ComDispatch item)
        {
            using var face = As(item,"IFace");
            using var owner = face.GetObject("Owner");
            if (owner == null) return false;
            using var operation = As(owner,"IModelObject");
            return chamfers.Contains(operation.GetInt("Reference"));
        }
        bool Inside(double x1,double y1,double x2,double y2)
        {
            token.ThrowIfCancellationRequested();
            using var left = projection.Call("FindFace",x1,y1,model) as ComDispatch;
            if (left == null) return false;
            using var right = projection.Call("FindFace",x2,y2,model) as ComDispatch;
            return right!=null && !left.IsSameObject(right) && (Chamfer(left) || Chamfer(right));
        }
        var joined=flat.FilterChamfers(Inside);
        return CheckClosedChamfers(joined,Inside,()=>(result.Solid ?? SolidMesh(part,row,token)).ThroughOpenings(),
            checkFormingsNext);
    }

    // Work in model coordinates on the actual trimmed edge, not the preview
    // polyline. The first pole supplies the depth in the unfold plane.
    private static (double X,double Y) BendEndOn(CuttingDxf flat, ComDispatch curve,
        double[] matrix, double[] xyz, double[] xy)
    {
        var view = new PlateBlank.Plane(0,matrix);
        (double X,double Y)? match = null;
        foreach (var axis in flat.Geometry.Where(c => c.Style == CuttingDxf.Fold))
        for (int i=0;i<4;i+=2)
        {
            double x=axis.Points[i], y=axis.Points[i+1];
            bool Near(double a,double b) => Math.Abs(x-a)<1e-5 && Math.Abs(y-b)<1e-5;
            if (Near(xy[0],xy[1]) || Near(xy[xy.Length-2],xy.Last())) continue;
            double Coordinate(int j) => xyz[j]+(x-xy[0])*matrix[j]+(y-xy[1])*matrix[4+j];
            using var t = new ComDispatch.OutDouble();
            if (!Convert.ToBoolean(curve.Call("NearPointProjection", Coordinate(0), Coordinate(1), Coordinate(2), t, false)) ||
                t.Value <= curve.Get<double>("ParamMin") || t.Value >= curve.Get<double>("ParamMax")) continue;
            using var a = new ComDispatch.OutDouble();
            using var b = new ComDispatch.OutDouble();
            using var c = new ComDispatch.OutDouble();
            if (!Convert.ToBoolean(curve.Call("GetPoint",t.Value,a,b,c))) continue;
            var p = view.Project(a.Value,b.Value,c.Value);
            if (!Near(p.X,p.Y)) continue;
            if (match != null)
                throw new UserInputException("Кромке развёртки соответствуют несколько концов осей гиба.");
            match = (x,y);
        }
        return match ?? throw new UserInputException("Ось гиба не совпадает с кромкой развёрнутого тела.");
    }

    // At a bend relief v23 sometimes projects splines from both skins, or
    // a spline from one skin and its adjacent line from the other. Recover
    // only real edges on the front plane of the unfolded solid, never bridge
    // a gap with a straight segment. This operates on the private M3D copy.
    private CuttingDxf ReadFlatEdges(ComDispatch doc, ComDispatch parameters, double[] matrix, CuttingDxf dxf,
        List<CuttingDxf.Curve> deferred, int? bodyId, bool verifyFace, bool mirrored, double? thickness,
        ExportResult result, CancellationToken token)
    {
        using var model = As(doc, "IKompasDocument3D");
        parameters.Set("Unfold", true);
        if (!Convert.ToBoolean(model.Call("RebuildDocument")) || !parameters.GetBool("Unfold"))
            throw new UserInputException("Не удалось проверить рёбра развёртки.");
        using var top = model.RequireObject("TopPart");
        using var feature = As(top, "IFeature7");
        bool missing = deferred.Count == 0;
        var boundary = verifyFace ? new UnfoldBoundary() : null;
        var candidates = new List<(CuttingDxf.Curve Edge, (double X,double Y) BendEnd)>();
        // The view placement includes an origin as well as direction axes.
        // Apply translation to points only, never to a face normal.
        var view = new PlateBlank.Plane(0,matrix);
        foreach (var item in Objects(feature.Get<object>("ModelObjects", 6)))
        {
            using var face = As(item, "IFace");
            if (!face.GetBool("IsPlanar") || !MatchesBody(face, bodyId)) continue;
            using var surface = face.RequireObject("MathSurface");
            var plane = Matrix(surface);
            double normal = (plane[8]*matrix[8]+plane[9]*matrix[9]+plane[10]*matrix[10]) *
                (face.GetBool("NormalOrientation") ? 1 : -1);
            if (boundary!=null && normal<=-1+1e-9)
                foreach (var obj in Objects(face.Get<object>("LimitingEdges")))
                {
                    using var edge=As(obj,"IEdge");
                    if (edge.GetBool("IsStraight")) ReadBoundaryEdge(edge,view,boundary,true);
                }
            if (normal < 1 - 1e-9) continue;
            boundary?.BeginFace(Convert.ToDouble(face.Call("GetArea",1)),view.Offset(new PlateBlank.Plane(0,plane)));
            foreach (var obj in Objects(face.Get<object>("LimitingEdges")))
            {
                using var edge = As(obj, "IEdge");
                if (edge.GetBool("IsStraight") || edge.GetBool("IsArc") || edge.GetBool("IsCircle"))
                {
                    if (boundary!=null) ReadBoundaryEdge(edge,view,boundary);
                    continue;
                }
                using var curve = edge.RequireObject("MathCurve");
                if (!ReadNurbs(curve,view,out var xyz,out var xy,out var w,out var u)) continue;
                if (!dxf.OpenEnd(xy[0], xy[1]) || !dxf.OpenEnd(xy[xy.Length - 2], xy.Last())) continue;
                if (missing)
                {
                    if (dxf.Connection((xy[0],xy[1])) == dxf.Connection((xy[xy.Length-2],xy.Last()))) continue;
                    var bendEnd = BendEndOn(dxf,curve,matrix,xyz,xy);
                    candidates.Add((new CuttingDxf.Curve("SPLINE",CuttingDxf.Cut,xy,w,u),bendEnd));
                }
                else
                {
                    dxf.Spline(xy, w, u);
                    deferred.RemoveAll(other => SharedEnd(xy, other.Points));
                }
            }
        }
        if (boundary==null && candidates.Count==0 && !dxf.HasFreeformSplines &&
            dxf.GapCount>0 && thickness is >0)
        {
            RestoreSplitEdges(feature,bodyId,view,dxf,deferred,thickness.Value,mirrored,token);
            result.Notes.Add("Составные кромки проверены по обеим сторонам развёрнутого листа.");
            return dxf;
        }
        if (boundary!=null) dxf=boundary.Outline(dxf);
        if (missing) dxf.RestoreBendEdges(candidates);
        if (deferred.Count != 0 || !dxf.HasFreeformSplines)
            throw new UserInputException("Не удалось сопоставить сплайны с рёбрами развёртки.");
        boundary?.Verify(dxf);
        return dxf;
    }

    private void RestoreSplitEdges(ComDispatch feature,int? bodyId,PlateBlank.Plane view,
        CuttingDxf dxf,List<CuttingDxf.Curve> deferred,double thickness,bool mirrored,CancellationToken token)
    {
        // Face orientation flags can differ across adjacent bends. Group by
        // signed plane offset instead, and require the measured sheet thickness.
        var sides=new[] { new UnfoldBoundary(),new UnfoldBoundary() };
        double? first=null;
        foreach (var obj in Objects(feature.Get<object>("ModelObjects",6)))
        {
            token.ThrowIfCancellationRequested();
            using var face=As(obj,"IFace");
            if (!face.GetBool("IsPlanar") || !MatchesBody(face,bodyId)) continue;
            using var surface=face.RequireObject("MathSurface");
            var plane=new PlateBlank.Plane(0,Matrix(surface));
            if (view.Alignment(plane)<1-1e-9) continue;
            double z=view.Offset(plane);
            first ??= z;
            var side=sides[Math.Abs(z-first.Value)<1e-5 ? 0 : 1];
            side.BeginFace(Convert.ToDouble(face.Call("GetArea",1)),z);
            foreach (var item in Objects(face.Get<object>("LimitingEdges")))
            {
                token.ThrowIfCancellationRequested();
                using var edge=As(item,"IEdge");
                if (edge.GetBool("IsStraight") || edge.GetBool("IsArc") || edge.GetBool("IsCircle"))
                    ReadBoundaryEdge(edge,view,side);
                else
                {
                    using var curve=edge.RequireObject("MathCurve");
                    if (!ReadNurbs(curve,view,out _,out var xy,out var w,out var u))
                        throw new UserInputException("Не удалось проверить кривую на грани развёртки.");
                    side.Profile.Flat.Spline(xy,w,u);
                }
            }
        }
        UnfoldBoundary.RestoreChains(dxf,sides[0],sides[1],thickness,deferred,mirrored,token);
    }

    private static bool ReadNurbs(ComDispatch curve, PlateBlank.Plane view,
        out double[] xyz,out double[] xy,out double[] w,out double[] u)
    {
        xyz=xy=w=u=Array.Empty<double>();
        using var degree = new ComDispatch.OutValue(VarEnum.VT_I4);
        using var min = new ComDispatch.OutDouble();
        using var max = new ComDispatch.OutDouble();
        using var points = new ComDispatch.OutValue();
        using var weights = new ComDispatch.OutValue();
        using var knots = new ComDispatch.OutValue();
        if (!Convert.ToBoolean(curve.Call("GetNurbs3DParams", false, degree, min, max, points, weights, knots)) ||
            points.Variant is not double[] vertices || weights.Variant is not double[] values ||
            knots.Variant is not double[] parameters || vertices.Length < 6 || vertices.Length % 3 != 0) return false;
        xyz=vertices;
        w=values;
        u=parameters;
        xy=new double[xyz.Length / 3 * 2];
        for (int i=0;i<xyz.Length/3;i++)
        {
            var p=view.Project(xyz[3*i],xyz[3*i+1],xyz[3*i+2]);
            xy[2*i]=p.X;
            xy[2*i+1]=p.Y;
        }
        return true;
    }

    private static void ReadBoundaryEdge(ComDispatch edge,PlateBlank.Plane view,UnfoldBoundary boundary,bool rear=false)
    {
        using var curve=edge.RequireObject("MathCurve");
        double a=curve.Get<double>("ParamMin"), b=curve.Get<double>("ParamMax");
        (double X,double Y) Point(double t)
        {
            var p=ProjectPoint(curve,view,"GetPoint",t);
            return (p.X,p.Y);
        }
        if (rear) boundary.RearLine(Point(a),Point(b));
        else if (edge.GetBool("IsStraight")) boundary.Line(Point(a),Point(b));
        else
        {
            var c=ProjectPoint(curve,view,"GetCentre");
            double r=curve.Get<double>("Radius");
            if (edge.GetBool("IsCircle")) boundary.Profile.Circle((c.X,c.Y),r);
            else boundary.Profile.Arc((c.X,c.Y),r,Point(a),Point((a+b)/2),Point(b));
        }
    }

    private static bool SharedEnd(double[] a, double[] b) =>
        new[] { 0, a.Length - 2 }.Any(i => new[] { 0, b.Length - 2 }.Any(j =>
            Math.Abs(a[i] - b[j]) < 1e-5 && Math.Abs(a[i + 1] - b[j + 1]) < 1e-5));
}
