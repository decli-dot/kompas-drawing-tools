using System;
using System.Linq;

namespace KompasDrawingTools;

// The nominal hole for 6H is not the nominal drill in appendix 1.
// GOST 19257-73, tables 1 and 2. For a given pitch the difference
// D - D_hole is constant. Keep only the listed diameter/pitch pairs.
internal readonly struct MetricHole
{
    internal readonly double X,Y,Diameter,Pitch;
    internal MetricHole(double x,double y,double diameter,double pitch) =>
        (X,Y,Diameter,Pitch)=(x,y,diameter,pitch);

    private static readonly (double Pitch,double Difference,int[] Diameters)[] Table =
    {
        (0.5,0.50,new[]{11,12,14,16,18,20,22}),
        (0.75,0.80,new[]{11,12,14,16,18,20,22,24,27,30,33}),
        (1,1.05,new[]{11,12,14,15,16,17,18,20,22,24,25,27,28,30,33,36,39,42,45,48,52,56,60,64,68,72,76,80}),
        (1.25,1.30,new[]{12,14}),
        (1.5,1.57,new[]{12,14,15,16,17,18,20,22,24,25,26,27,28,30,32,33,35,36,38,39,40,42,45,48,50,52,55,56,58,60,62,64,65,68,70,72,75,76,80,85,90,95,100,105,110,115,120,125,130,135,140,145,150}),
        (1.75,1.80,new[]{12}),
        (2,2.10,new[]{14,16,18,20,22,24,25,27,28,30,32,33,36,39,40,42,45,48,50,52,55,56,58,60,62,64,65,68,70,72,75,76,78,80,82,85,90,95,100,105,110,115,120,125,130,135,140,145,150,155,160,165,170,175,180,185,190,195,200}),
        (2.5,2.65,new[]{18,20,22}),
        (3,3.15,new[]{24,27,30,33,36,39,40,42,45,48,50,52,55,56,58,60,62,64,65,68,70,72,75,76,80,85,90,95,100,105,110,115,120,125,130,135,140,145,150,155,160,165,170,175,180,185,190,195,200}),
        (3.5,3.70,new[]{30,33}),
        (4,4.20,new[]{36,39,42,45,48,52,55,56,58,60,62,64,65,68,70,72,75,76,80,85,90,95,100,105,110,115,120,125,130,135,140,145,150,155,160,165,170,175,180,185,190,195,200}),
        (4.5,4.75,new[]{42,45}),
        (5,5.30,new[]{48,52}),
        (5.5,5.80,new[]{56,60}),
        (6,6.30,new[]{64,68,70,72,76,80,85,90,95,100,105,110,115,120,125,130,135,140,145,150,155,160,165,170,175,180,185,190,195,200}),
    };

    internal string Label => $"М{ProductMaterial.Mm(Diameter)}×{ProductMaterial.Mm(Pitch)}";
    internal double? Hole6H()
    {
        if (!(Diameter>0 && Pitch>0 && Diameter<1000 && Pitch<100))
            throw new UserInputException("Не определён диаметр или шаг резьбы фланца.");
        if (Diameter<=10.000001) return null;
        double nominal=Diameter;
        foreach (var row in Table)
            if (Math.Abs(row.Pitch-Pitch)<.000001 && row.Diameters.Any(d=>Math.Abs(d-nominal)<.000001))
                return Math.Round(Diameter-row.Difference,2);
        throw new UserInputException(Label+" · нет размера 6H в таблицах 1 и 2 ГОСТ 19257-73. Проверьте резьбу.");
    }
}
