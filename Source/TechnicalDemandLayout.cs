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
}

internal static class TechnicalDemandLayout
{
    internal static SheetRectangle AvailableFrame(int format, SheetRectangle inside)
    {
        double left, bottom;
        switch (format)
        {
            case 4: left = 20; bottom = 70; break;
            case 3: left = 230; bottom = 100; break;
            default: throw new UserInputException("Для размещения ТТ предусмотрены форматы А4 и А3 первого листа.");
        }

        var frame = new SheetRectangle(left, bottom, left + 185, inside.Top);
        if (!(frame.Left >= inside.Left - .01 && frame.Right <= inside.Right + .01 &&
              frame.Bottom >= inside.Bottom - .01 && frame.Height > 0 && !double.IsInfinity(frame.Height)))
            throw new UserInputException("Рамка ТТ по заданным координатам выходит за границы первого листа.");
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

    internal static double[] ReadBounds(ComDispatch demand) =>
        demand.Get<object>("BlocksGabarits") as double[] ??
            throw new UserInputException("КОМПАС не вернул координаты страниц технических требований.");
}
