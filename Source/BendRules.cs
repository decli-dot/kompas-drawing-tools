using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// Press brake limits in mm apply only to the listed gauges. Rolling has its own limits.
internal static class BendRules
{
    private static readonly (double Thickness, double Minimum, double Radius)[] Rules =
    {
        (1, 12, 2.5), (1.5, 12, 2.5), (2, 12, 2.5),
        (3, 15, 3), (4, 25, 6), (5, 35, 8), (6, 35, 8), (8, 60, 17)
    };

    // Some non-metal stock is also entered with the prefix «Лист».
    private static readonly Regex NonMetal = new(
        @"\b(?:паронит|резин|МБС|ТМКЩ|ПОН[- ]|ПВХ|ПНД|ПВД|ПЭТ|фторопласт|текстолит|стеклотекстолит|пластик|полиэтилен|поликарбонат|полипропилен|полиамид|полиуретан|капролон|оргстекл|фанер|силикон|картон|PTFE|PVC|EPDM|NBR)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IdentifiedMetal(string material) => !NonMetal.IsMatch(material) &&
        Regex.IsMatch(material.Trim(),@"^(?:сталь\b|ст[0-9]|\d{2}[ХГ][\d\p{L}]+\b|AISI\s*\d|алюминий\b|медь\b|латунь\b|бронза\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool MetalStock(ComponentRow row) =>
        (row.Spec.Sheet && (!row.Spec.MeasuredSheet || row.Sheet && !row.FromSolid || IdentifiedMetal(row.Material)) ||
            row.Spec.BarStock || row.Spec.RoundBar || row.Turned!=null && row.Manual?.Kind!=BlankKind.ReadyPart) &&
        !NonMetal.IsMatch(row.ConfirmedProfile ?? row.Material);

    internal static bool MetalSheet(ComponentRow row) => row.Spec.Sheet && MetalStock(row);

    private const double Epsilon = 1e-6; // Numerical noise in CAD coordinates, not a machining tolerance.
    private const double RollingRadius = 30; // mm, inclusive. Classify each axis before checking the diameter.
    private const double AllowedDistanceShortfall = 0.25; // mm, for edge distance and U-channel pitch only.

    // Compare at the precision of the inspection report to absorb projection noise at the boundary.
    private static bool TooShort(double distance, double minimum) =>
        Math.Round(distance, 6, MidpointRounding.AwayFromZero) < minimum - AllowedDistanceShortfall;

    private static string Mm(double value) => value.ToString("0.######", CultureInfo.GetCultureInfo("ru-RU"));

    private static double? RollingDiameter(KompasAssembly.BendLocation? bend) =>
        bend?.InnerRadius is double r && r < double.PositiveInfinity &&
        Math.Round(r, 6, MidpointRounding.AwayFromZero) >= RollingRadius ? 2 * r : null;

    // Numbers refer to the fold order in the 1:1 projection, including axes
    // for which KOMPAS could not identify the cylindrical face.
    internal sealed class Issue
    {
        internal readonly int First, Second;
        internal readonly string Detail;
        internal readonly IssueLevel Level;
        internal Issue(string detail, int first = 0, int second = 0, IssueLevel level = IssueLevel.Error) =>
            (Detail, First, Second, Level) = (detail, first, second, level);
        internal bool Affects(int number) => number > 0 && (First == number || Second == number);
        internal string Title => First == 0 ? "Проверка гибов" : Second == 0 ? $"Гиб {First}" : $"Гибы {First} и {Second}";
        internal string Description => char.ToUpperInvariant(Detail[0]) + Detail.Substring(1);
        internal string Message => First == 0 ? Detail : Title + " · " + Detail;
    }

    internal sealed class Report
    {
        internal readonly KompasAssembly.BendLocation?[] Locations;
        internal readonly double?[] RollDiameters;
        internal readonly Issue[] Issues;
        internal readonly string[] Messages;

        internal Report(ComponentRow row, ExportResult result)
        {
            var axes = result.Preview?.Geometry.Where(c => c.Style == CuttingDxf.Fold)
                .Select(c => c.Points).ToArray() ?? Array.Empty<double[]>();
            Locations = axes.Select(axis => result.Bends.FirstOrDefault(b => b.Axis == axis || b.Axis.SequenceEqual(axis))).ToArray();
            bool inspect = axes.Length > 0 && MetalSheet(row) && !row.FromSolid && !row.RolledShell;
            RollDiameters = inspect ? Locations.Select(RollingDiameter).ToArray() : new double?[axes.Length];
            Issues = inspect ? Inspect(row, result, axes, this).ToArray() : Array.Empty<Issue>();
            Messages = Issues.Select(issue => issue.Message).ToArray();
        }
    }

    private static IEnumerable<Issue> Inspect(ComponentRow row, ExportResult result, double[][] axes,
        Report report)
    {
        var bends = report.Locations;
        double? gauge = row.ModelThickness > 0 ? row.ModelThickness : row.Spec.Thickness;
        for (int i = 0; i < bends.Length; i++)
        {
            if (report.RollDiameters[i] is double diameter)
            {
                string issue = StockChecks.RollingDiameterIssue(gauge, diameter);
                if (issue.Length != 0) yield return new Issue(issue, i + 1, level: StockChecks.RollingLevel(gauge,diameter));
            }
            else if (bends[i] is { } bend && bend.IncludedAngle < 90 - Epsilon)
                yield return new Issue($"внутренний угол {Mm(bend.IncludedAngle)}°, минимум 90° для гибочного станка", i+1);
        }
        if (report.RollDiameters.All(d => d.HasValue)) yield break;
        if (!gauge.HasValue)
        {
            yield return new Issue("Не определена толщина листа для проверки гибов", level: IssueLevel.Warning);
            yield break;
        }
        var rule = Rules.FirstOrDefault(r => Math.Abs(r.Thickness - gauge.Value) <= Epsilon);
        if (rule.Thickness == 0)
        {
            for (int i = 0; i < bends.Length; i++)
                if (bends[i] is { InnerRadius: null }) yield return new Issue("не определён внутренний радиус", i + 1, level: IssueLevel.Warning);
            yield break;
        }
        var cuts = result.Preview!.Geometry.Where(c => c.Style == CuttingDxf.Cut)
            .Select(c => SheetLayout.Sample(c).ToArray()).ToArray();
        for (int i = 0; i < axes.Length; i++)
        {
            if (report.RollDiameters[i].HasValue) continue;
            double? distance = SheetDimensions.EdgeDistance(axes[i], cuts);
            if (distance == null)
                yield return new Issue("не удалось определить расстояние до кромки", i + 1, level: IssueLevel.Warning);
            else if (TooShort(distance.Value, rule.Minimum))
                yield return new Issue($"до кромки {Mm(distance.Value)} мм, минимум {Mm(rule.Minimum)} мм", i + 1);

            if (bends[i]?.InnerRadius is not double radius || double.IsInfinity(radius))
                yield return new Issue($"не определён внутренний радиус, требуется R{Mm(rule.Radius)} мм", i + 1, level: IssueLevel.Warning);
            else if (Math.Abs(radius - rule.Radius) > Epsilon)
                yield return new Issue($"внутренний радиус R{Mm(radius)} мм, требуется R{Mm(rule.Radius)} мм", i + 1);
        }

        foreach (var pair in ChannelPitches(axes, bends, cuts, rule.Minimum))
            yield return new Issue($"П-профиль · между осями {Mm(pair.Distance)} мм, минимум {Mm(rule.Minimum)} мм", pair.First, pair.Second);
    }

    internal static IEnumerable<(int First, int Second, double Distance)> ChannelPitches(
        double[][] axes, KompasAssembly.BendLocation?[] bends, (double X, double Y)[][] cuts, double minimum)
    {
        // A rolled section separates flanges but is never a channel flange itself.
        var candidates = Enumerable.Range(0, axes.Length)
            .Where(i => bends[i]?.IsRightAngle == true && !RollingDiameter(bends[i]).HasValue);
        foreach (var family in candidates.GroupBy(i => SheetDimensions.BendFamily(axes[i])))
        {
            if (family.Count() < 2) continue;
            // Only the grouping key is rounded. Measure on the original unit normal.
            var p = axes[family.First()];
            var (c, s) = KompasAssembly.BendBaseline(p[2] - p[0], p[3] - p[1]);
            var lines = family.Select(i => (Index: i, Line: SheetDimensions.ProjectBend(axes[i], c, s)))
                .OrderBy(x => x.Line.U).ToArray();
            var reported = new List<(double Left, double Right)>();
            // Even an unrecognised or non-90° fold can separate two flanges.
            var obstacles = cuts.Concat(axes.Select(a => new[] { (X: a[0], Y: a[1]), (X: a[2], Y: a[3]) }))
                .Select(path => path.Select(q => (U: c * q.X + s * q.Y, V: s * q.X - c * q.Y)).ToArray()).ToArray();
            for (int i = 0; i < lines.Length; i++)
            for (int j = i + 1; j < lines.Length; j++)
            {
                var (first, a) = lines[i];
                var (second, b) = lines[j];
                double pitch = b.U - a.U;
                if (!TooShort(pitch, minimum)) break;
                if (pitch <= Epsilon || bends[first]!.Inward != bends[second]!.Inward) continue;
                // Keep actual intervals for split axes, but report their common pitch only once.
                if (reported.Any(r => Math.Abs(r.Left - a.U) <= Epsilon && Math.Abs(r.Right - b.U) <= Epsilon)) continue;
                if (!ShareWeb(a, b, obstacles)) continue;
                reported.Add((a.U, b.U));
                yield return (Math.Min(first, second) + 1, Math.Max(first, second) + 1, pitch);
            }
        }
    }

    // A channel needs at least one strip of material running straight between
    // the two axes. Clip each cut or fold to the gap and exclude its V interval.
    private static bool ShareWeb(SheetDimensions.Datum left, SheetDimensions.Datum right,
        (double U, double V)[][] obstacles)
    {
        double low = Math.Max(left.Low, right.Low), high = Math.Min(left.High, right.High);
        if (high <= low + Epsilon) return false;
        var blocked = new List<(double Low, double High)>();
        foreach (var path in obstacles)
        for (int k = 1; k < path.Length; k++)
        {
            var a = path[k - 1];
            var b = path[k];
            if (a.U > b.U) (a, b) = (b, a);
            if (b.U <= left.U + Epsilon || a.U >= right.U - Epsilon) continue;
            double At(double u) => a.V + (b.V - a.V) * (u - a.U) / (b.U - a.U);
            double v1 = a.U < left.U ? At(left.U) : a.V;
            double v2 = b.U > right.U ? At(right.U) : b.V;
            double from = Math.Min(v1, v2), to = Math.Max(v1, v2);
            if (from <= low + Epsilon && to >= high - Epsilon) return false;
            if (to > low && from < high) blocked.Add((from, to));
        }
        foreach (var span in blocked.OrderBy(r => r.Low))
        {
            if (span.Low > low + Epsilon) return true;
            low = Math.Max(low, span.High);
        }
        return low + Epsilon < high;
    }
}
