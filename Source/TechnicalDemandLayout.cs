using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal readonly struct SheetRectangle
{
    internal SheetRectangle(double left, double bottom, double right, double top)
    {
        Left = left;
        Bottom = bottom;
        Right = right;
        Top = top;
    }

    internal double Left { get; }
    internal double Bottom { get; }
    internal double Right { get; }
    internal double Top { get; }
    internal double Width => Right - Left;
    internal double Height => Top - Bottom;

    internal bool IsValid => Width > 0 && Height > 0 &&
        !double.IsInfinity(Width) && !double.IsInfinity(Height);

    internal bool MatchesPlacement(SheetRectangle value) => Width > 0 && Height > 0 &&
        Close(Left, value.Left) && Close(Bottom, value.Bottom) && Close(Right, value.Right) &&
        Close(Top, value.Top);

    internal static bool Close(double left, double right) => Math.Abs(left - right) < 0.01;
}

internal static class TechnicalDemandLayout
{
    internal const double Width = 185.0;
    internal const int FormatA3 = 3;
    internal const int FormatA4 = 4;

    internal static double ParagraphHeight(int rows, double lineStep, double glyphHeight,
        double before, double after, bool last)
    {
        // KOMPAS reports line-to-line pitch. The last row has no extra pitch below its letters.
        return before + (last ? (rows - 1) * lineStep + glyphHeight : rows * lineStep + after);
    }

    internal static SheetRectangle ForSheet(int format, SheetRectangle usableSheet, double textHeight)
    {
        if (!usableSheet.IsValid || !(textHeight > 0) || double.IsInfinity(textHeight))
            throw new UserInputException("Не удалось определить границы первого листа или высоту ТТ.");

        SheetRectangle frame;
        switch (format)
        {
            case FormatA4:
                frame = new SheetRectangle(20, 70, 205, 70 + textHeight);
                break;
            case FormatA3:
                frame = new SheetRectangle(230, 100, 415, 100 + textHeight);
                break;
            default:
                throw new UserInputException("Для размещения ТТ предусмотрены форматы А4 и А3 первого листа.");
        }

        if (frame.Left < usableSheet.Left - .01 || frame.Right > usableSheet.Right + .01 ||
            frame.Bottom < usableSheet.Bottom - .01 || frame.Top > usableSheet.Top + .01)
            throw new UserInputException("Рамка ТТ по координатам для выбранного формата выходит за границы первого листа.");

        return frame;
    }

    internal static int CountWrappedLines(string content, double firstWidth, double nextWidth, Func<string, double> measure)
    {
        string[] words = Regex.Split(content.Trim(), @"\s+");
        int rows = 1;
        double available = firstWidth;
        string line = "";
        foreach (string word in words)
        {
            string joined = line.Length == 0 ? word : line + " " + word;
            if (measure(joined) <= available)
            {
                line = joined;
                continue;
            }

            if (line.Length != 0)
            {
                rows++;
                available = nextWidth;
            }
            line = word;
            double wordWidth = measure(word);
            if (wordWidth > available)
            {
                rows += (int)Math.Ceiling((wordWidth - available) / nextWidth);
                available = nextWidth;
            }
        }
        return rows;
    }

    internal static Array? EncodeLike(Array source, IReadOnlyList<SheetRectangle> bounds, SheetRectangle target)
    {
        if (source.GetType().GetElementType() != typeof(double) || bounds.Count == 0 ||
            source.Length != bounds.Count * 4)
            return null;

        // The SDK exposes a SAFEARRAY of doubles without specifying the coordinate order.
        // Match the actual values against the typed rectangles from API 5 before writing it.
        bool blocksFirst = source.Rank == 1 ||
            (source.Rank == 2 && source.GetLength(0) == bounds.Count && source.GetLength(1) == 4);
        bool coordinatesFirst = source.Rank == 1 ||
            (source.Rank == 2 && source.GetLength(0) == 4 && source.GetLength(1) == bounds.Count);
        var values = source.Cast<double>().ToArray();
        blocksFirst = blocksFirst &&
            (Matches(values, bounds, false, false) || Matches(values, bounds, false, true));
        coordinatesFirst = coordinatesFirst &&
            (Matches(values, bounds, true, false) || Matches(values, bounds, true, true));
        if (!blocksFirst && !coordinatesFirst)
            return null;

        bool groupedByCoordinate = !blocksFirst;
        bool upperSecond = !Matches(values, bounds, groupedByCoordinate, false);
        double[] coordinates = AsCoordinates(target, upperSecond);
        int lower = source.GetLowerBound(0);
        if (source.Rank == 1)
        {
            if (lower == 0)
                return coordinates;
            Array vector = Array.CreateInstance(typeof(double), new[] { 4 }, new[] { lower });
            for (int i = 0; i < coordinates.Length; i++)
                vector.SetValue(coordinates[i], lower + i);
            return vector;
        }

        int otherLower = source.GetLowerBound(1);
        int[] sizes = groupedByCoordinate ? new[] { 4, 1 } : new[] { 1, 4 };
        Array matrix = Array.CreateInstance(typeof(double), sizes, new[] { lower, otherLower });
        for (int i = 0; i < coordinates.Length; i++)
            matrix.SetValue(coordinates[i], lower + (groupedByCoordinate ? i : 0),
                otherLower + (groupedByCoordinate ? 0 : i));
        return matrix;
    }

    private static bool Matches(double[] values, IReadOnlyList<SheetRectangle> bounds, bool groupedByCoordinate,
        bool upperSecond)
    {
        for (int i = 0; i < bounds.Count; i++)
        {
            double[] coordinates = AsCoordinates(bounds[i], upperSecond);
            for (int axis = 0; axis < coordinates.Length; axis++)
            {
                int index = groupedByCoordinate ? axis * bounds.Count + i : i * 4 + axis;
                if (!SheetRectangle.Close(values[index], coordinates[axis]))
                    return false;
            }
        }
        return true;
    }

    private static double[] AsCoordinates(SheetRectangle rect, bool upperSecond) =>
        upperSecond ? new[] { rect.Left, rect.Top, rect.Right, rect.Bottom } :
            new[] { rect.Left, rect.Bottom, rect.Right, rect.Top };
}
