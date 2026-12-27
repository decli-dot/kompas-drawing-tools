using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    internal sealed class BendLocation
    {
        internal readonly double[] Axis;
        internal readonly bool Inward;
        internal readonly string Angle;
        // Mirroring changes the direction, never the included angle.
        private readonly double sweep;
        internal double Sweep => sweep;
        internal double IncludedAngle => Math.Max(0, 180 - sweep);
        internal bool IsRightAngle => Math.Abs(IncludedAngle - 90) <= 1e-6;
        internal BendLocation OtherSide(double[] axis) => new(axis,!Inward,sweep,InnerRadius,From,To);
        internal string Label(bool rightAngles) => !rightAngles && IsRightAngle ? "" : Angle;
        internal readonly double? InnerRadius;
        internal readonly Vector3 From, To;
        internal string Direction => Inward ? "вовнутрь" : "наружу";

        internal BendLocation(double[] axis, bool inward, double degrees, double? radius, Vector3 from, Vector3 to)
        {
            Axis = axis;
            Inward = inward;
            sweep = degrees;
            Angle = IsRightAngle ? "90" : ProductMaterial.Mm(IncludedAngle);
            if (!IsRightAngle && Angle == "90")
                Angle = IncludedAngle.ToString("0.######", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
            InnerRadius = radius > 0 ? radius : null;
            From = from;
            To = to;
        }
    }

    private readonly Dictionary<(bool Inward, string Angle), List<CuttingDxf.Curve>> labels = new();

    // FindFace maps a point in the flat view to the visible skin in the
    // folded model. This works for mirrored parts and several bends created
    // by one operation. The cylinder sweep is the turn from the flat sheet.
    private BendLocation LocateBend(ComDispatch projection, ComDispatch model, double[] axis, double? thickness)
    {
        foreach (double t in new[] { .5, .33, .67 })
        {
            double x = axis[0] + t * (axis[2] - axis[0]);
            double y = axis[1] + t * (axis[3] - axis[1]);
            using var found = projection.Call("FindFace", x, y, model) as ComDispatch;
            if (found == null) continue;
            using var face = As(found, "IFace");
            if (!face.GetBool("IsCylinder")) continue;
            using var surface = face.RequireObject("MathSurface");
            double a = surface.Get<double>("ParamUMin"), b = surface.Get<double>("ParamUMax");
            double degrees = Math.Abs(b - a) * 180 / Math.PI;
            if (!(degrees > .0005 && degrees < 359.9995)) continue;
            // v23 can return the previous face's IsSalient until evaluation.
            // Compare the outward normal to the chord of this cylinder instead.
            double minV = surface.Get<double>("ParamVMin"), maxV = surface.Get<double>("ParamVMax");
            double v = (minV + maxV) / 2;
            double[] Evaluate(string method, double u)
            {
                using var px = new ComDispatch.OutDouble();
                using var py = new ComDispatch.OutDouble();
                using var pz = new ComDispatch.OutDouble();
                if (!Convert.ToBoolean(surface.Call(method, u, v, px, py, pz)))
                    throw new UserInputException("Не удалось измерить цилиндрическую грань сгиба.");
                return new[] { px.Value, py.Value, pz.Value };
            }
            var start = Evaluate("GetPoint", a);
            var end = Evaluate("GetPoint", b);
            var mid = Evaluate("GetPoint", (a + b) / 2);
            var normal = Evaluate("GetNormal", (a + b) / 2);
            double side = 0;
            for (int i = 0; i < 3; i++) side += normal[i] * (mid[i] - (start[i] + end[i]) / 2);
            if (!face.GetBool("NormalOrientation")) side = -side;
            if (Math.Abs(side) > 1e-9)
            {
                // The convex face is the outer skin. Use actual model thickness
                // for the offset, never the stock text on the specification.
                double chord = Math.Sqrt(start.Zip(end, (m, n) => (m - n) * (m - n)).Sum());
                double radius = chord / (2 * Math.Abs(Math.Sin((b - a) / 2)));
                Vector3 OnAxis(double parameter)
                {
                    v = parameter;
                    var xyz = Evaluate("GetPoint", (a + b) / 2);
                    return new Vector3((float)xyz[0], (float)xyz[1], (float)xyz[2]);
                }
                return new BendLocation(axis, side < 0, degrees, side < 0 ? radius : radius - thickness,
                    OnAxis(minV), OnAxis(maxV));
            }
        }
        throw new UserInputException("Не удалось определить угол и сторону гиба. Проверьте развёртку в модели.");
    }

    // The axis passes through the gap between the arrows. Choose the same
    // perpendicular for either endpoint order, readable from below or right.
    internal static (double Cos, double Sin) BendBaseline(double dx, double dy)
    {
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 0)) throw new UserInputException("Нулевая длина линии гиба.");
        double sign = Math.Abs(dy) < length * 1e-10 ? Math.Sign(dx) : -Math.Sign(dy);
        return (-sign * dy / length, sign * dx / length);
    }

    private void AddBendLabel(ComDispatch docs, ComDispatch previous, BendLocation bend, CuttingDxf flat,
        ExportResult result, bool rightAngles)
    {
        string number = bend.Label(rightAngles);
        var key = (bend.Inward, number);
        if (!labels.TryGetValue(key, out var curves))
        {
            curves = LoadLabel(docs, previous, bend.Inward, number);
            labels.Add(key, curves);
        }
        var p = bend.Axis;
        if (BendOrigin(flat,p,curves) is not { } origin)
        {
            result.Warnings.Add($"Гиб {bend.Direction} {bend.Angle}° · нет свободного места для стрелок. Проверьте карту гибов.");
            return;
        }
        var (cos, sin) = BendBaseline(p[2] - p[0], p[3] - p[1]);
        foreach (var curve in curves)
        {
            var xy = new double[curve.Points.Length];
            for (int i = 0; i < xy.Length; i += 2)
            {
                double x = curve.Points[i]*origin.Scale, y = curve.Points[i + 1]*origin.Scale;
                xy[i] = origin.X + x * cos - y * sin;
                xy[i + 1] = origin.Y + x * sin + y * cos;
            }
            if (curve.Kind == "LINE") flat.Bend(xy[0], xy[1], xy[2], xy[3], arrow: true);
            else flat.Spline(xy, curve.Weights, curve.Knots, label: true);
        }
        string direction = bend.Inward ? "вовнутрь" : "наружу";
        result.Notes.Add($"Гиб {direction} {bend.Angle}° · X {origin.X:0.##} · Y {origin.Y:0.##} мм");
    }

    private List<CuttingDxf.Curve> LoadLabel(ComDispatch docs, ComDispatch previous, bool inward, string value,
        bool textOnly = false)
    {
        string path = Path.Combine(Path.GetTempPath(), "KDT-" + Guid.NewGuid().ToString("N") + ".frw");
        return WithCleanup(() =>
        {
            using (var stream = typeof(KompasAssembly).Assembly.GetManifestResourceStream(inward ? "BendIn.frw" : "BendOut.frw")
                ?? throw new UserInputException("Отсутствует фрагмент обозначения гиба."))
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                stream.CopyTo(file);
            using var doc = docs.Call("Open", path, false, false) as ComDispatch ??
                throw new UserInputException("Не удалось открыть копию фрагмента гиба.");
            if (doc.GetBool("Visible") || !string.Equals(doc.Get<string>("PathName"), path, StringComparison.OrdinalIgnoreCase))
                throw new UserInputException("КОМПАС вернул другой фрагмент.");
            return WithCleanup(() =>
            {
                using var d2 = As(doc, "IKompasDocument2D");
                using var manager = d2.RequireObject("ViewsAndLayersManager");
                using var views = manager.RequireObject("Views");
                using var view = views.RequireObject("View", 0);
                using var container = As(view, "IDrawingContainer");
                using var texts = container.RequireObject("DrawingTexts");
                using var drawingText = texts.RequireObject("Item", 0);
                using var text = As(drawingText, "IText");
                // Replace preserves the item's height, slant and typeface.
                if (value.Length!=0 && value != "90" && (!Convert.ToBoolean(text.Call("Replace", "90", value, true, false, false)) ||
                    !Convert.ToBoolean(drawingText.Call("Update"))))
                    throw new UserInputException("Не удалось подставить текст в образец обозначения.");
                if (value.Length!=0 && text.Get<string>("Str") != value)
                    throw new UserInputException("Текст обозначения не совпал с исходным.");

                var api = Legacy();
                using var legacy = api.Call("TransferInterface", doc, 1, 0) as ComDispatch ??
                    throw new UserInputException("Не удалось получить фрагмент для преобразования текста.");
                if (!textOnly)
                {
                    using var macros = container.RequireObject("MacroObjects");
                    using var arrows = macros.RequireObject("Item", 0);
                    CommitCurves(legacy, legacy.Call("ksDecomposeObj", arrows.GetInt("Reference"), 0, .001, false));
                }
                if (value.Length!=0) CommitCurves(legacy, legacy.Call("ksConvertTextToCurve", drawingText.GetInt("Reference")));

                var curves = new List<CuttingDxf.Curve>();
                using var lines = container.RequireObject("LineSegments");
                int count = textOnly ? 0 : lines.GetInt("Count");
                if (!textOnly && count != 8) throw new UserInputException("Не удалось прочитать стрелки фрагмента.");
                for (int i = 0; i < count; i++)
                {
                    using var line = lines.RequireObject("Item", i);
                    curves.Add(new CuttingDxf.Curve("LINE", CuttingDxf.Thin, new[] { line.Get<double>("X1"),
                        line.Get<double>("Y1"), line.Get<double>("X2"), line.Get<double>("Y2") }));
                }
                if (value.Length==0) return curves;
                using var contours = container.RequireObject("DrawingContours");
                int letters = contours.GetInt("Count");
                if (letters == 0) throw new UserInputException("КОМПАС не вернул контуры цифр.");
                for (int i = 0; i < letters; i++)
                {
                    using var obj = contours.RequireObject("Item", i);
                    using var contour = As(obj, "IContour");
                    curves.Add(LetterSpline(contour));
                }
                return curves;
            }, () => CloseHidden(doc, previous));
        }, () => File.Delete(path));
    }

    private static void CommitCurves(ComDispatch document, object? value)
    {
        int group = Convert.ToInt32(value);
        if (group == 0) throw new UserInputException("Нет кривых в обозначении гиба.");
        try
        {
            if (!Convert.ToBoolean(document.Call("ksStoreTmpGroup", group)))
                throw new UserInputException("Не удалось преобразовать обозначение в кривые.");
        }
        finally
        {
            document.Call("ksClearGroup", group, false);
            document.Call("ksDeleteObj", group);
        }
    }

    // The supplied font yields linear and quadratic Bezier segments. Elevate
    // straight segments exactly and join them into one spline per glyph loop.
    private static CuttingDxf.Curve LetterSpline(ComDispatch contour)
    {
        int count = contour.GetInt("Count");
        var points = new List<double>();
        var knots = new List<double> { 0, 0, 0 };
        for (int i = 0; i < count; i++)
        {
            using var segment = contour.RequireObject("Segment", i);
            using var curve = segment.RequireObject("Curve2D");
            using var p = new ComDispatch.OutValue();
            using var w = new ComDispatch.OutValue();
            using var u = new ComDispatch.OutValue();
            using var min = new ComDispatch.OutDouble();
            using var max = new ComDispatch.OutDouble();
            if (!Convert.ToBoolean(curve.Call("GetNurbsParams", false, p, w, u, min, max)) ||
                p.Variant is not double[] xy || w.Variant is not double[] weights || u.Variant is not double[] parameters ||
                !(xy.Length == 4 || xy.Length == 6) || weights.Length * 2 != xy.Length ||
                weights.Any(a => a != 1) || parameters.Length != xy.Length)
                throw new UserInputException("Не удалось преобразовать текст в сплайн.");
            if (i == 0) { points.Add(xy[0]); points.Add(xy[1]); }
            else if (!SamePoint(points, xy[0], xy[1]))
                throw new UserInputException("Разрыв в контуре цифры.");
            points.Add(xy.Length == 4 ? (xy[0] + xy[2]) / 2 : xy[2]);
            points.Add(xy.Length == 4 ? (xy[1] + xy[3]) / 2 : xy[3]);
            points.Add(xy[xy.Length - 2]); points.Add(xy[xy.Length - 1]);
            knots.Add(i + 1); knots.Add(i + 1);
        }
        if (count == 0 || !SamePoint(points, points[0], points[1]))
            throw new UserInputException("Не замкнут контур цифры.");
        knots.Add(count);
        return new CuttingDxf.Curve("SPLINE", CuttingDxf.Thin, points.ToArray(),
            Enumerable.Repeat(1d, points.Count / 2).ToArray(), knots.ToArray());
    }

    private static bool SamePoint(List<double> points, double x, double y) =>
        Math.Abs(points[points.Count - 2] - x) < 1e-6 && Math.Abs(points[points.Count - 1] - y) < 1e-6;
}
