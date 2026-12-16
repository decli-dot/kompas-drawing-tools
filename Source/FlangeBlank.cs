using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

internal sealed class FlangeBlank
{
    private const double Eps=.00001;
    private readonly RoundBlank stock;
    private readonly FlangeRim? rim;
    private readonly List<(double X,double Y,double Radius,bool Central,MetricHole? Thread)> holes=new();
    private readonly double x,y;
    internal double Depth => stock.Depth;
    internal double Outer => stock.Diameter;
    internal readonly double Inner;
    internal string Key { get; }
    private readonly string specs;
    internal string Description => Summary(false);
    internal string Summary(bool allowance) =>
        (allowance ? "С припусками · " : "Без припусков · ")+Sizes(allowance)+specs;
    private readonly string basicSize,stockSize;

    internal FlangeBlank(RoundBlank round, FlangeRim? flats, IReadOnlyList<MetricHole> threads)
    {
        stock=round;
        rim=flats;
        var rings=round.Profile.Flat.Geometry;
        x=rings[0].Points[0];
        y=rings[0].Points[1];
        if (flats!=null && (Math.Abs(x-flats.X)>Eps || Math.Abs(y-flats.Y)>Eps ||
            Math.Abs(Outer/2-flats.Radius)>Eps)) throw new UserInputException("Не подтверждена ось наружных дуг.");
        int count=0;
        foreach (var ring in rings.Skip(1))
        {
            var p=ring.Points;
            bool central=Near(p[0],p[1],x,y);
            if (central) Inner=p[2]*2;
            var matches=threads.Where(t=>Near(t.X,t.Y,p[0],p[1])).ToArray();
            if (matches.Length>1) throw new UserInputException("У одного отверстия несколько обозначений резьбы.");
            holes.Add((p[0],p[1],p[2],central,matches.Length==0 ? null : matches[0]));
            count+=matches.Length;
        }
        if (threads.Count!=count)
            throw new UserInputException("Не все резьбы сопоставлены со сквозными отверстиями фланца.");
        specs=string.Concat(threads.GroupBy(t=>t.Label).Select(g=>
            " · "+g.Count()+" отв. "+g.Key+" "+(g.First().Hole6H() is double d ? "Ø"+ProductMaterial.Mm(d) : "только оси")));
        Key=round.Key+"|"+flats?.Draw(0).Key+"|"+string.Join(";",threads.Select(t=>
            FormattableString.Invariant($"{t.X:F5}/{t.Y:F5}/{t.Diameter:R}/{t.Pitch:R}")).OrderBy(s=>s,StringComparer.Ordinal));
        basicSize=new SheetLayout(Build(false)).Dimensions;
        stockSize=new SheetLayout(Build(true)).Dimensions;
    }

    private static bool Near(double ax,double ay,double bx,double by) =>
        Math.Abs(ax-bx)<Eps && Math.Abs(ay-by)<Eps;
    private double Outside(bool allowance) => allowance && rim?.Rectangular!=true && Inner>=40-Eps ? 1 : 0;
    internal string Dimensions(bool allowance) => allowance ? stockSize : basicSize;
    internal string Sizes(bool allowance)
    {
        string D(double d) => "Ø"+ProductMaterial.Mm(d);
        string result=rim is { Rectangular:true }
            ? ProductMaterial.Mm(2*Math.Max(rim.HalfLength,rim.HalfWidth))+" × "+
                ProductMaterial.Mm(2*Math.Min(rim.HalfLength,rim.HalfWidth))+" мм"
            : "наружный "+D(Outer+2*Outside(allowance));
        if (Inner>0 && !holes.Any(h=>h.Central && h.Thread!=null))
            result+=" · проход "+D(Inner-(allowance ? 2 : 0));
        if (rim is { Rectangular:false }) result+=" · лыски "+ProductMaterial.Mm(2*rim.HalfWidth)+" мм";
        if (rim is { Fillet:>0 }) result+=" · R"+ProductMaterial.Mm(rim.Fillet);
        return result;
    }

    internal CuttingDxf Build(bool allowance,List<string>? notes=null)
    {
        double extra=Outside(allowance);
        var result=rim?.Draw(extra).Flat ?? new CuttingDxf();
        if (rim==null) result.Circle(x,y,Outer/2+extra);
        notes?.Add((allowance ? "Фланец с припусками · " : "Фланец без припусков · ")+Sizes(allowance));
        var cuts=new List<(double X,double Y,double R)>();
        foreach (var hole in holes)
        {
            double r=hole.Radius;
            if (hole.Thread is MetricHole tap)
            {
                if (tap.Hole6H() is not double diameter)
                {
                    // Keep both strokes entirely inside the original hole.
                    result.HoleCentre(hole.X,hole.Y,Math.Min(3,r*.85));
                    continue;
                }
                r=diameter/2;
            }
            else if (hole.Central && allowance) r-=1;
            if (r<=Eps) throw new UserInputException("После припуска не остаётся центрального отверстия.");
            double Distance(double a,double b) => Math.Sqrt((a-hole.X)*(a-hole.X)+(b-hole.Y)*(b-hole.Y));
            if (Distance(x,y)+r>=Outer/2+extra-Eps ||
                cuts.Any(c=>Distance(c.X,c.Y)<=c.R+r+Eps) ||
                rim!=null && !rim.Contains(hole.X,hole.Y,r,extra))
                throw new UserInputException("Отверстия фланца пересекают друг друга или край заготовки.");
            cuts.Add((hole.X,hole.Y,r));
            result.Circle(hole.X,hole.Y,r);
        }
        if (notes!=null)
            foreach (var group in holes.Where(h=>h.Thread.HasValue).Select(h=>h.Thread!.Value).GroupBy(t=>t.Label))
                notes.Add(group.Count()+" отв. "+group.Key+(group.First().Hole6H() is double d
                    ? " · Ø"+ProductMaterial.Mm(d)+" мм · ГОСТ 19257-73, 6H" : " · только оси на слое HOLE_CENTERS"));
        if (!result.Closed) throw new UserInputException("Контур заготовки фланца не замкнут.");
        return result;
    }
}
