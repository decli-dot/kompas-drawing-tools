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
        if (start < 0) return null;
        var m = Regex.Match(name.Substring(start + 2),
            @"^\s*" + number + @"\s*[xх×]\s*" + number + @"\s*S\s*=\s*" + number + @"\s*(?:мм)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        var v = new double[3];
        for (int i = 0; i < v.Length; i++)
            if (!double.TryParse(m.Groups[i+1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out v[i]) || !(v[i] > 0 && v[i] < double.PositiveInfinity)) return null;
        return new PlateBlank(v[0], v[1], v[2]);
    }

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
        private readonly double[] m;
        internal Plane(double area, double[] matrix) => (Area, m) = (area, matrix);
        internal double Alignment(Plane p) => Math.Abs(m[8]*p.m[8] + m[9]*p.m[9] + m[10]*p.m[10]);
        internal double Distance(Plane p) => Math.Abs(m[8]*(p.m[12]-m[12]) +
            m[9]*(p.m[13]-m[13]) + m[10]*(p.m[14]-m[14]));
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
    private void InspectFlatBody(ComDispatch body, ComponentRow row, double? m3)
    {
        if (!row.IsItem || row.Sheet || !row.Spec.Sheet || row.Problem != "") return;
        row.FlatIssue = "Нет развёртки. Толщина и контур не подтверждены";
        try
        {
            using var solid = As(body, "IFeature7");
            var planes = new List<PlateBlank.Plane>();
            int faces = 0;
            foreach (var item in Objects(solid.Get<object>("ModelObjects", 6)))
            {
                using var face = As(item, "IFace");
                faces++;
                if (!face.GetBool("IsPlanar")) continue;
                using var surface = face.RequireObject("MathSurface");
                planes.Add(new PlateBlank.Plane(Convert.ToDouble(face.Call("GetArea", 1)), Matrix(surface)));
            }
            if (planes.Count < 2) return;
            var main = planes.OrderByDescending(p => p.Area).First();
            var opposite = planes.Where(p => main.Alignment(p) > 1 - 1e-8 && main.Distance(p) > .001)
                .OrderByDescending(p => p.Area).FirstOrDefault();
            if (opposite.Area <= 0) return;
            double depth = Math.Round(main.Distance(opposite), 6);
            if (row.Plate != null && row.Plate.Matches(planes, faces, m3))
            {
                row.ModelThickness = row.Plate.Thickness;
                if (row.Spec.Thickness is not double stock || Math.Abs(stock - row.Plate.Thickness) > .0001)
                {
                    row.FlatIssue = "Толщина материала не подтверждает S пластины";
                    return;
                }
                row.FlatIssue = "";
                row.Rectangle = true;
                return;
            }
            if (row.Plate != null)
            {
                row.FlatIssue = "Геометрия не подтверждает прямоугольник " + row.Plate.Description + ". Проверьте контур";
                return;
            }
            // No automatic projection of machined solids. Report a thickness
            // only for two matching large faces with perpendicular sides.
            if (planes.Count == faces && Math.Abs(main.Area - opposite.Area) < main.Area * 1e-7 &&
                planes.All(p => main.Alignment(p) < 1e-8 || main.Alignment(p) > 1 - 1e-8) &&
                m3.HasValue && Math.Abs(m3.Value * 1e9 - main.Area * depth) < main.Area * depth * 1e-7)
            {
                row.ModelThickness = depth;
                row.FlatIssue = "Плоское тело без развёртки. Подтвердите контур реза";
            }
            else row.FlatIssue = "Сложная обработка или отверстия. Проверьте контур заготовки";
        }
        catch (Exception ex) when (ex is COMException or UserInputException or InvalidCastException)
        {
            row.FlatIssue = "Не удалось проверить контур и толщину тела";
        }
    }
}
