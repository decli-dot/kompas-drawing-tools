using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckBendSide()
    {
        var blank=new CuttingDxf();
        blank.Line(0,0,100,0);
        blank.Arc(100,35,35,270,90,false);
        blank.Line(100,70,0,70);
        blank.Line(0,70,0,0);
        blank.Circle(20,10,4);
        blank.Ellipse(68,32,6,0,0,3);
        var result=new ExportResult();
        void Fold(double x,bool inside,double angle)
        {
            blank.Bend(x,70,x,0);
            result.Bends.Add(new KompasAssembly.BendLocation(blank.Geometry.Last().Points,inside,angle,
                3,Vector3.UnitX,Vector3.UnitY));
        }
        Fold(40,false,90.00000001);
        Fold(54,true,45);
        Check(KompasAssembly.PreferInward(blank,result)==blank && !result.Bends[0].Inward,
            "Equal counts keep the original side");
        Fold(85,false,89.9);
        var turned=KompasAssembly.PreferInward(blank,result);
        var bends=result.Bends;
        Check(turned!=blank && turned.Closed && bends[0].Inward && !bends[1].Inward && bends[2].Inward &&
            bends[0].Axis[0]==-40 && bends[0].Axis==turned.Geometry[6].Points && bends[0].From==Vector3.UnitX &&
            bends[0].To==Vector3.UnitY && bends[0].InnerRadius==3,"Reverse sides and preserve model correspondence");
        Check(bends[0].Label(false)=="" && bends[0].Label(true)=="90" &&
            bends[1].Label(false)=="45" && bends[2].Label(false)=="89,9","Filter only displayed 90 degrees");
        var arc=turned.Geometry[1].Points;
        Check(arc.SequenceEqual(new[]{-100d,35,35,90,270}) && turned.Geometry[4].Points[0]==-20 &&
            turned.Geometry[5].Points[0]==-74 && turned.Geometry[5].Weights.SequenceEqual(blank.Geometry[5].Weights) &&
            blank.Geometry[5].Points[0]==74,"Mirror arcs, holes and rational control points exactly once");
        double Area(CuttingDxf d) => FlatArea.Measure(d,new List<FlatArea.Loop>())!.Value;
        Check(Math.Abs(Area(turned)-Area(blank))<1e-10 && KompasAssembly.PreferInward(turned,result)==turned,
            "Same area and stable orientation");
        var partial=new ExportResult();
        partial.Bends.Add(bends[1]);
        Check(KompasAssembly.PreferInward(blank,partial)==blank && partial.Warnings.Count>0,
            "Unclassified bends must not trigger a partial flip");

        var arrows=new[]{new CuttingDxf.Curve("LINE",CuttingDxf.Thin,new[]{-5d,-1,5,1})};
        var pos=KompasAssembly.BendOrigin(turned,bends[0].Axis,arrows);
        Check(pos is { Y:10, X:-40, Scale:1 },"Place at lower edge even if the axis starts at the top");
        var f=new CuttingDxf();
        f.Line(0,0,100,0);f.Line(100,0,100,100);f.Line(100,100,0,100);f.Line(0,100,0,0);
        f.Bend(100,50,0,50);
        var line=f.Geometry.Last().Points;
        Check(KompasAssembly.BendOrigin(f,line,arrows) is { X:10, Y:50 },"Horizontal fold from the left");
        f.Circle(10,54,3);
        var clear=KompasAssembly.BendOrigin(f,line,arrows);
        Check(clear.HasValue && Math.Abs(clear.Value.X-10)>4 && clear.Value.Y==50,"Avoid a nearby opening");
        Check(SheetGeometryCache.Flags(ExportOptions.BendAngles|ExportOptions.RightAngles)!=
            SheetGeometryCache.Flags(ExportOptions.BendAngles),"Angle setting affects cached outlines");

        ComponentRow Gasket(string material,double depth)
        {
            var row=new ComponentRow { Kind=ComponentKind.Part, Marking="ТСТ.001", Name="Пластина",
                Material=material, Quantity=2 };
            Check(row.Spec.FlatCandidate && !row.CanDxf,"A material name alone is not a contour");
            row.ConfirmFlatMaterial(depth);
            row.ProfileKey="verified";
            return row;
        }
        var rubber=Gasket("МБС-1",3);
        var paronite=Gasket("Паронит ПОН-Б ГОСТ 481-80",2);
        Check(rubber.CanDxf && !rubber.AvailableOptions.HasFlag(ExportOptions.BendAngles) &&
            ExportFiles.Stem(rubber)=="МБС-1 _ ТСТ.001 _ Пластина _ 2 шт" &&
            ExportFiles.Stem(paronite)=="Паронит ПОН-Б _ ТСТ.001 _ Пластина _ 2 шт",
            "Flat material file name without fabricated steel designation");
        Check(rubber.Spec.Thickness==3 && rubber.Spec.StockKey!=Gasket("МБС-1",5).Spec.StockKey &&
            !new ProductMaterial("Круг 60 ГОСТ 2590-2006").FlatCandidate &&
            !new ProductMaterial("Труба 40х3").FlatCandidate && !new ProductMaterial("").FlatCandidate,
            "Separate thickness groups and exclude other stock");
        Console.WriteLine("PASS: inward side, arc and spline reflection, edge labels, optional 90 degrees and flat materials.");
    }
}
