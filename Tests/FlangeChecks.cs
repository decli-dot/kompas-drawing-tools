using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;
using Wall=KompasDrawingTools.RoundBlank.Wall;

internal static partial class Program
{
    private static void CheckFlanges(string folder)
    {
        RoundBlank Annulus(double bore)
        {
            var walls=new[] { new Wall(0,0,0,60,5,60),new Wall(0,0,0,bore,5,bore),
                new Wall(39,0,0,4,5,4),new Wall(-39,0,0,4,5,4),new Wall(0,39,0,5,5,5) };
            return RoundBlank.Analyze(walls,new[]{0d,5d},Math.PI*5*(3600-bore*bore-57)*1e-9,true)!;
        }
        var taps=new[]{new MetricHole(39,0,10,1.5),new MetricHole(0,39,12,1.75)};
        var flange=new FlangeBlank(Annulus(20),null,taps);
        var stock=flange.Build(true);
        double[] Radii(CuttingDxf d) => d.Geometry.Where(c=>c.Kind=="CIRCLE").Select(c=>c.Points[2]).OrderBy(r=>r).ToArray();
        Check(Radii(stock).SequenceEqual(new[]{4,5.1,19,61}) &&
            Radii(flange.Build(false)).SequenceEqual(new[]{4,5.1,20,60}),
            "40 mm inclusive, diameter allowance, ordinary hole next to a threaded hole");
        Check(Radii(new FlangeBlank(Annulus(19.95),null,taps).Build(true)).SequenceEqual(new[]{4,5.1,18.95,60}),
            "No external stock below 40 mm");
        Check(stock.Geometry.Count(c=>c.Centre && c.Style==CuttingDxf.Thin)==2 &&
            stock.Geometry.Where(c=>c.Centre).All(c=>c.Transform(90).Centre && !c.Marking) &&
            stock.Geometry.All(c=>c.Style!=CuttingDxf.Fold),"Centres are separate marking strokes");
        string file=Path.Combine(folder,"flange.dxf");
        stock.Save(file);
        var records=File.ReadAllLines(file);
        Check(records.Count(s=>s=="HOLE_CENTERS")==3 && !records.Contains("BEND_ANGLES"),
            "Separate layer for centre marks");
        Check(new MetricHole(1,2,8,1.25).Hole6H()==null && new MetricHole(1,2,11,1).Hole6H()==9.95 &&
            new MetricHole(1,2,12,1.5).Hole6H()==10.43 && new MetricHole(1,2,16,2).Hole6H()==13.9 &&
            new MetricHole(1,2,20,2.5).Hole6H()==17.35 && new MetricHole(1,2,20,2).Hole6H()==17.9 &&
            new MetricHole(1,2,68,1).Hole6H()==66.95 && new MetricHole(1,2,200,6).Hole6H()==193.7,
            "6H nominal sizes for coarse and fine pitch");
        void Reject(Action a,string note)
        {
            try { a(); } catch (UserInputException) { return; }
            throw new Exception(note);
        }
        Reject(()=>new MetricHole(1,2,12,.9).Hole6H(),"Non-standard pitch");
        Reject(()=>new FlangeBlank(Annulus(20),null,new[]{new MetricHole(0,-39,10,1)}),"Thread without hole");
        Reject(()=>new FlangeBlank(Annulus(20),null,new[]{taps[0],taps[0]}),"Duplicate thread");
        Check(SheetGeometryCache.Flags(ExportOptions.Allowance)==ExportOptions.Allowance &&
            (SheetLayoutFile.Flags & ExportOptions.Allowance)!=0,"Do not reuse dimensions across stock modes");

        // Two flats tangent to radius-5 fillets, R55. Fillet centres form a 30/40/50 triangle.
        var end=new SolidProfile();
        foreach (int s in new[]{-1,1})
        {
            end.Line((-30,45*s),(30,45*s));
            end.Arc((0,0),55,(s*33,-44),(s*55,0),(s*33,44));
            foreach (int t in new[]{-1,1})
                end.Arc((s*30,t*40),5,(s*30,t*45),(s*31.6,t*44.7),(s*33,t*44));
        }
        var rim=FlangeRim.Fit(end,end);
        var extra=rim.Draw(1).Flat;
        Check(extra.Closed && extra.Geometry.Count(c=>c.Kind=="ARC" && c.Points[2]==56)==2 &&
            extra.Geometry.Count(c=>c.Kind=="ARC" && c.Points[2]==5 &&
            Math.Abs(Math.Sqrt(c.Points[0]*c.Points[0]+c.Points[1]*c.Points[1])-51)<.000001)==4 &&
            extra.Geometry.Count(c=>c.Kind=="LINE" && Math.Abs(c.Points[1])==45)==2,
            "Retain the flat spacing and fillet radii while moving both tangent points");
        var centre=new FlangeBlank(Annulus(4),null,new[]{new MetricHole(0,0,10,1.5)});
        Check(centre.Build(true).Geometry.Count(c=>c.Centre)==2 && Radii(centre.Build(true)).Length==4,
            "Do not turn a threaded centre into a machined through bore");
        var component=new ComponentRow {Kind=ComponentKind.Part, Marking="ТСТ.001$|$|$| $|МД", Material="Лист 5;Ст3",
            Name="Фланец", Flange=flange, ProfileKey=flange.Key, FileName="Flange.m3d", ModelThickness=5};
        CheckAllowanceHistory(folder,component);
        Check(component.Marking=="ТСТ.001 МД" && component.ExportMarking=="ТСТ.001" &&
            ExportFiles.CleanMarking("ТСТ.002$|$|$|")=="ТСТ.002" &&
            ExportFiles.CleanMarking("X$1$|$| $|ЭСБ")=="X$1 ЭСБ" && !ExportFiles.Stem(component).Contains("$"),
            "Strip KOMPAS field separators, preserve document codes and literal dollars");
        var tree=new AssemblyComposition();
        tree.Add(new ComponentRow { Kind=ComponentKind.Product,Name="Проверка" });
        tree.Add(component,tree.Root);
        var flat=new ComponentRow {Kind=ComponentKind.Part, Marking="ТСТ.002", Name="Лист", Sheet=true,
            HasBends=false, Unfold=true, Material="Лист 5;Ст3", FileName="Flat.m3d"};
        tree.Add(flat,tree.Root);
        using var host=new Form { ClientSize=new Size(900,650), Opacity=0, ShowInTaskbar=false };
        var tabs=new TabControl{ Dock=DockStyle.Fill };
        var page=new AssemblyPage(autosave:false);
        host.Controls.Add(tabs);
        tabs.TabPages.Add(page);
        host.Show();
        page.Display(tree);
        var table=Descendants(page).OfType<AssemblyGrid>().Single();
        DataGridViewRow Row(ComponentRow c) => table.Rows.Cast<DataGridViewRow>().Single(
            r=>r.Tag is ComponentNode node && node.Item==c);
        Check(Row(flat).Cells["angles"].ReadOnly && Row(flat).Cells["rightAngles"].ReadOnly &&
            Row(flat).Cells["allowance"].ReadOnly && !Row(flat).Cells["marking"].ReadOnly &&
            Row(component).Cells["angles"].ReadOnly && Row(component).Cells["allowance"].Value is true,
            "A flat sheet has no bend controls and only a flange gets stock");
        Row(component).Cells["allowance"].Value=false;
        Check(component.Dimensions==flange.Dimensions(false) && Row(component).Cells["result"].Value.ToString()!.Contains("Ø120"),
            "Nominal dimensions in table · "+Row(component).Cells["result"].Value);
        Row(component).Cells["allowance"].Value=true;
        Check(component.Dimensions==flange.Dimensions(true) && Row(component).Cells["result"].Value.ToString()!.Contains("Ø122") &&
            new ExportChoice(component,false,true,ExportOptions.Allowance|ExportOptions.RightAngles).Options==ExportOptions.Allowance,
            "Stock dimensions and routing");
        host.Close();
        Console.WriteLine("PASS: stepped flange stock, flats, centre marks, thread pitch, 6H holes and flat sheet controls.");
    }

    private static void CheckAllowanceHistory(string folder,ComponentRow row)
    {
        var tree=new AssemblyComposition();
        tree.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Фланцы", FileName="Test.a3d" });
        tree.Add(row,tree.Root);
        var settings=new ProductionOptions { Formats=new[]{new SheetFormat("",500,1000)} };
        StockPlan Calculate(ExportOptions flags)
        {
            var item=new ProductionItem(row) { LayoutOptions=flags };
            item.SetLayout(new ExportResult { Preview=row.Flange!.Build(flags.HasFlag(ExportOptions.Allowance)) });
            return StockPlan.Make(new[]{item},tree.Rows,settings,default);
        }
        var extra=new SheetEdits(Calculate(ExportOptions.Allowance));
        Check(extra.Move(0,0,20,20,0,out _),"Move oversize flange");
        settings.Corrections=new[]{extra};
        var nominal=Calculate(ExportOptions.None);
        Check(nominal.Sheets==1 && nominal.Edits==null,"Nominal flange inherited unsaved oversize edits");
        var plain=new SheetEdits(nominal);
        Check(!extra.SameJob(plain) && plain.Move(0,0,35,35,0,out _),"Separate flange histories");
        string path=Path.Combine(folder,"allowance.kdtcut");
        extra.Save(path,tree.Product);
        Check(Calculate(ExportOptions.None).Edits==null,"Saved oversize layout blocked nominal recalculation");
        settings.Corrections=Array.Empty<SheetEdits>();
        var restored=Calculate(ExportOptions.Allowance);
        SheetEdits.Open(restored,SheetLayoutFile.Read(path),path,default);
        settings.Corrections=new[]{plain,restored.Edits!};
        var resumed=Calculate(ExportOptions.Allowance|ExportOptions.Mark).Edits!;
        Check(resumed.IsSaved && resumed.Current(0).Parts[0].X==extra.Current(0).Parts[0].X &&
            Calculate(ExportOptions.None).Edits!.Current(0).Parts[0].X==plain.Current(0).Parts[0].X,
            "Keep positions per allowance setting while regenerating annotations");
        var otherGap=nominal.WithGap(4,settings.Corrections,default);
        Check(otherGap.Edits==null && otherGap.WithGap(3,settings.Corrections,default).Edits!.SameJob(plain),
            "Restoring a gap must also respect the allowance choice");
        Console.WriteLine("PASS: independent manual, saved and resumed flange layouts with and without allowances.");
    }
}
