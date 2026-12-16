using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private CuttingDxf BuildUnfold(ComDispatch docs, ComDispatch doc, ComDispatch part, string source, ComDispatch? body,
        ExportOptions options, ExportResult result, ComponentRow row, bool details)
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
            try { result.Solid = SolidMesh(part, row); }
            catch (Exception ex) { result.Warnings.Add("Без изометрии · " + ex.Message); }
        }
        if (row.RolledShell)
            return UnrollShell(doc, parameters, bodyId, row);
        double[] matrix;
        if (parameters.GetBool("IsCreated"))
            matrix = UnfoldMatrix(doc);
        else
        {
            matrix = CreateUnfold(doc, feature, parameters, bodyId);
            SaveCopy(doc, source);
        }

        using var versions = As(part, "IEmbodimentsManager");
        int index = versions.GetInt("CurrentEmbodimentIndex");
        CuttingDxf dxf;
        var bends = result.Bends;
        var splines = new List<double[]>();
        // Only the curves in this temporary view are exported. Saving the
        // drawing itself would also include the frame, stamp and annotations.
        using var drawing = docs.Call("Add", 1, false) as ComDispatch ??
            throw new UserInputException("Не удалось создать чертёж для развёртки.");
        try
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
            dxf = ReadCurves(geometry);
            if (!dxf.Closed && dxf.HasSplines)
                dxf = ReadCurves(geometry, splines);
            // Pick the same side for the viewer, DXF, FRW and stock layouts, even without annotations.
            {
                using var model = As(doc, "IKompasDocument3D");
                foreach (var line in dxf.Geometry.Where(c => c.Style == CuttingDxf.Fold))
                {
                    try { bends.Add(LocateBend(projection, model, line.Points, row.ModelThickness)); }
                    catch (Exception ex) when (!angles) { result.Warnings.Add(ex.Message); }
                }
            }
        }
        finally { CloseHidden(drawing, doc); }
        if (splines.Count > 0)
        {
            using var embodiment = versions.RequireObject("CurrentEmbodiment");
            // The view mirrors Y for a left-handed embodiment. Its math
            // curves still use the original part's coordinate system.
            if (embodiment.GetBool("LeftHandedCS"))
                for (int i = 4; i < 7; i++) matrix[i] = -matrix[i];
            ReadFlatEdges(doc, parameters, matrix, dxf, splines, bodyId);
        }
        dxf = PreferInward(dxf,result);
        if (angles)
            foreach (var bend in bends)
                AddBendLabel(docs, doc, bend, dxf, result,options.HasFlag(ExportOptions.RightAngles));
        return dxf;
    }

    private static bool SameMatrix(double[] actual, double[] expected) =>
        actual.Length == expected.Length && actual.Zip(expected, (a, b) => Math.Abs(a - b) < 1e-8).All(equal => equal);

    private double[] UnfoldMatrix(ComDispatch doc)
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
        throw new UserInputException("В модели нет ориентации «Развёртка». Задайте её в КОМПАСе.");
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

    private double[] CreateUnfold(ComDispatch doc, ComDispatch feature, ComDispatch parameters, int? bodyId)
    {
        // Called only on an isolated M3D. KOMPAS calculates bend allowances
        // from the sheet model. Keep the largest flat face stationary.
        ComDispatch? fixedFace = null;
        double area = 0;
        try
        {
            foreach (var item in Objects(feature.Get<object>("ModelObjects", 6))) // o3d_face
            {
                using var face = As(item, "IFace");
                if (!face.GetBool("IsPlanar") || !MatchesBody(face, bodyId)) continue;
                double value = Convert.ToDouble(face.Call("GetArea", 1));
                if (value <= area) continue;
                fixedFace?.Dispose();
                fixedFace = face.Retain();
                area = value;
            }
            if (fixedFace == null) throw new UserInputException("Не найдена плоская грань для развёртки.");
            using var surface = fixedFace.RequireObject("MathSurface");
            var matrix = Matrix(surface);
            parameters.Set("FixedFaces", fixedFace);
            using var model = As(doc, "IKompasDocument3D");
            if (!Convert.ToBoolean(parameters.Call("UpdateParam")) || !Convert.ToBoolean(model.Call("RebuildDocument")) ||
                !parameters.GetBool("IsCreated"))
                throw new UserInputException("Задайте параметры развёртки в модели и обновите состав.");
            return matrix;
        }
        finally { fixedFace?.Dispose(); }
    }

    private CuttingDxf ReadCurves(ComDispatch geometry, List<double[]>? deferred = null)
    {
        var dxf = new CuttingDxf();
        foreach (string collection in new[] { "Ellipses", "EllipseArcs", "Beziers", "NurbsesByPoints",
                     "PolyLines2D", "DrawingContours", "ConicCurves", "MacroObjects", "Rectangles", "RegularPolygons" })
        {
            using var curves = geometry.RequireObject(collection);
            if (curves.GetInt("Count") != 0)
                throw new UserInputException("На развёртке есть неподдерживаемые кривые (" + collection + ").");
        }

        foreach (string collection in new[] { "LineSegments", "Arcs", "Circles", "Nurbses" })
        {
            using var source = geometry.RequireObject(collection);
            using var curves = As(source, "I" + collection);
            int count = curves.GetInt("Count");
            for (int i = 0; i < count; i++)
            {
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
                    else deferred.Add(xy);
                }
                else
                    // Xc in ICircle has a Cyrillic 'с' in the v23 dispatch table.
                    dxf.Circle((double)curve.GetById(1, "Xc")!, Value("Yc"), Value("Radius"));
            }
        }
        return dxf;
    }

    // At a bend relief v23 sometimes projects splines from both skins, or
    // a spline from one skin and its adjacent line from the other. Recover
    // only real edges on the front plane of the unfolded solid, never bridge
    // a gap with a straight segment. This operates on the private M3D copy.
    private void ReadFlatEdges(ComDispatch doc, ComDispatch parameters, double[] matrix, CuttingDxf dxf,
        List<double[]> deferred, int? bodyId)
    {
        using var model = As(doc, "IKompasDocument3D");
        parameters.Set("Unfold", true);
        if (!Convert.ToBoolean(model.Call("RebuildDocument")) || !parameters.GetBool("Unfold"))
            throw new UserInputException("Не удалось проверить рёбра развёртки.");
        using var top = model.RequireObject("TopPart");
        using var feature = As(top, "IFeature7");
        double Project(double[] xyz, int offset, int axis) =>
            xyz[offset] * matrix[axis] + xyz[offset + 1] * matrix[axis + 1] + xyz[offset + 2] * matrix[axis + 2];
        foreach (var item in Objects(feature.Get<object>("ModelObjects", 6)))
        {
            using var face = As(item, "IFace");
            if (!face.GetBool("IsPlanar") || !MatchesBody(face, bodyId)) continue;
            using var surface = face.RequireObject("MathSurface");
            var plane = Matrix(surface);
            double normal = Project(plane, 8, 8) * (face.GetBool("NormalOrientation") ? 1 : -1);
            if (normal < 1 - 1e-9) continue;
            foreach (var obj in Objects(face.Get<object>("LimitingEdges")))
            {
                using var edge = As(obj, "IEdge");
                if (edge.GetBool("IsStraight") || edge.GetBool("IsArc") || edge.GetBool("IsCircle")) continue;
                using var curve = edge.RequireObject("MathCurve");
                using var degree = new ComDispatch.OutValue(VarEnum.VT_I4);
                using var min = new ComDispatch.OutDouble();
                using var max = new ComDispatch.OutDouble();
                using var points = new ComDispatch.OutValue();
                using var weights = new ComDispatch.OutValue();
                using var knots = new ComDispatch.OutValue();
                if (!Convert.ToBoolean(curve.Call("GetNurbs3DParams", false, degree, min, max, points, weights, knots)) ||
                    points.Variant is not double[] xyz || weights.Variant is not double[] w ||
                    knots.Variant is not double[] u || xyz.Length < 6 || xyz.Length % 3 != 0) continue;
                var xy = new double[xyz.Length / 3 * 2];
                for (int i = 0; i < xyz.Length / 3; i++)
                {
                    xy[2 * i] = Project(xyz, 3 * i, 0);
                    xy[2 * i + 1] = Project(xyz, 3 * i, 4);
                }
                if (!dxf.OpenEnd(xy[0], xy[1]) || !dxf.OpenEnd(xy[xy.Length - 2], xy.Last())) continue;
                dxf.Spline(xy, w, u);
                deferred.RemoveAll(other => SharedEnd(xy, other));
            }
        }
        if (deferred.Count != 0 || !dxf.HasSplines)
            throw new UserInputException("Не удалось сопоставить сплайны с рёбрами развёртки.");
    }

    private static bool SharedEnd(double[] a, double[] b) =>
        new[] { 0, a.Length - 2 }.Any(i => new[] { 0, b.Length - 2 }.Any(j =>
            Math.Abs(a[i] - b[j]) < 1e-5 && Math.Abs(a[i + 1] - b[j + 1]) < 1e-5));
}
