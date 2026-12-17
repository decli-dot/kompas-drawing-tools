using System;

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
    internal double Height => Top - Bottom;

    // API 7 returns four doubles per page, in sheet coordinates.
    internal double[] Coordinates => new[] { Left, Bottom, Right, Top };
    internal SheetRectangle WithHeight(double height) => new SheetRectangle(Left, Bottom, Right, Bottom + height);
    internal static bool Close(double left, double right) => Math.Abs(left - right) < 0.01;
    internal bool Matches(double[] values) => values.Length == 4 && MatchesFirstPage(values);
    internal bool MatchesFirstPage(double[] values) => values.Length >= 4 && Close(Left, values[0]) &&
        Close(Bottom, values[1]) && Close(Right, values[2]) && Close(Top, values[3]);
}

internal sealed class DemandFrame
{
    internal DemandFrame(SheetRectangle rectangle, int rows)
    {
        Rectangle = rectangle;
        Rows = rows;
    }

    internal SheetRectangle Rectangle { get; set; }
    internal int Rows { get; set; }
    internal DemandFrame Copy() => new DemandFrame(Rectangle, Rows);

    // KOMPAS 23.0.19 can replace the entire frame with this off-sheet page
    // after IText.AddBefore + Update. Only recognize that exact fallback on
    // row growth. Other positions, including manual placements, belong to the user.
    private static readonly SheetRectangle DetachedPage = new SheetRectangle(35, -262, 190, -20);

    internal bool CanRefit(SheetRectangle aligned, double[] bounds, int rows) =>
        Rectangle.MatchesFirstPage(bounds) || aligned.MatchesFirstPage(bounds) ||
        (rows > Rows && DetachedPage.Matches(bounds));
}

internal static class TechnicalDemandLayout
{
    // Form 1, GOST R 2.104-2023, Appendix B. All dimensions are in sheet millimetres.
    private const double TitleBlockWidth = 185;
    private const double SideInset = 5;
    private const double DemandBottom = 70;

    internal static SheetRectangle AvailableFrame(SheetRectangle inside)
    {
        // KOMPAS returns the right edge in the actual orientation and at the actual sheet size.
        double stampRight = inside.Right;
        var frame = new SheetRectangle(stampRight - TitleBlockWidth + SideInset, DemandBottom,
            stampRight - SideInset, inside.Top);
        if (!(frame.Left >= inside.Left - .01 && frame.Right <= inside.Right + .01 &&
              frame.Bottom >= inside.Bottom - .01 && frame.Height > 0 && !double.IsInfinity(frame.Height)))
            throw new UserInputException("В поле первого листа недостаточно места для рамки ТТ шириной 175 мм с нижней границей 70 мм.");
        return frame;
    }

    // Fit against KOMPAS's own wrapped pages. Keep the base and width fixed on every trial.
    internal static SheetRectangle Fit(ComDispatch demand, SheetRectangle available)
    {
        int low = 0;
        int high = (int)Math.Ceiling(available.Height);
        SheetRectangle TryHeight(int mm) => available.WithHeight(Math.Min(mm, available.Height));
        bool Fits(SheetRectangle trial)
        {
            demand.Set("AutoPlacement", false);
            demand.Set("BlocksGabarits", trial.Coordinates);
            if (!Convert.ToBoolean(demand.Call("Update")))
                throw new UserInputException("КОМПАС не подтвердил обновление рамки ТТ.");
            return trial.Matches(ReadBounds(demand));
        }

        if (!available.Matches(ReadBounds(demand)) && !Fits(available))
            throw new UserInputException("Текст ТТ не помещается в одну рамку первого листа при заданной ширине и нижней границе.");
        while (high - low > 1)
        {
            int mid = low + (high - low) / 2;
            if (Fits(TryHeight(mid)))
                high = mid;
            else
                low = mid;
        }
        var result = TryHeight(high);
        if (!result.Matches(ReadBounds(demand)) && !Fits(result))
            throw new UserInputException("КОМПАС изменил габариты итоговой рамки ТТ.");
        return result;
    }

    internal static bool SameBounds(double[] expected, double[] actual)
    {
        if (expected.Length != actual.Length) return false;
        for (int i = 0; i < expected.Length; i++)
            if (!SheetRectangle.Close(expected[i], actual[i])) return false;
        return true;
    }

    internal static double[] ReadBounds(ComDispatch demand) =>
        demand.Get<object>("BlocksGabarits") as double[] ??
            throw new UserInputException("КОМПАС не вернул координаты страниц технических требований.");
}
