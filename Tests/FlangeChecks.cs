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
        CheckGroovedFlange();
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
        var rectangle=new SolidProfile();
        foreach (int s in new[]{-1,1})
        {
            rectangle.Line((-42.5,s*53),(42.5,s*53));
            rectangle.Line((s*58.5,-37),(s*58.5,37));
            foreach (int t in new[]{-1,1})
                rectangle.Arc((s*42.5,t*37),16,(s*58.5,t*37),
                    (s*(42.5+Math.Sqrt(128)),t*(37+Math.Sqrt(128))),(s*42.5,t*53));
        }
        var box=FlangeRim.Fit(rectangle,rectangle);
        Check(box.Rectangular && box.Draw(1).Key==rectangle.Key && box.Contains(0,0,38.75,0) &&
            !box.Contains(55,49,3,0) && !box.Contains(55,0,4,0),"Rectangular rim and corner clearance");
        Reject(()=>FlangeRim.Fit(rectangle,end),"Mismatched cap outlines");
        foreach (double bore in new[]{38.75,30.75})
        {
            double r=box.Radius;
            var cylinder=new[]{new Wall(0,0,0,r,8,r),new Wall(0,0,0,bore,8,bore),
                new Wall(41,36,0,6.5,8,6.5),new Wall(-41,36,0,6.5,8,6.5),
                new Wall(41,-36,0,6.5,8,6.5),new Wall(-41,-36,0,6.5,8,6.5)};
            var blank=RoundBlank.Analyze(cylinder,new[]{0d,8d},Math.PI*8*(r*r-bore*bore-4*6.5*6.5)*1e-9,true)!;
            var rectangular=new FlangeBlank(blank,box,Array.Empty<MetricHole>());
            var developed=rectangular.Build(true);
            Check(developed.Closed && rectangular.Dimensions(true)==rectangular.Dimensions(false) &&
                developed.Geometry.Count(c=>c.Kind=="LINE")==4 &&
                developed.Geometry.Count(c=>c.Kind=="ARC" && c.Points[2]==16)==4 &&
                Radii(developed).SequenceEqual(new[]{6.5,6.5,6.5,6.5,bore-1}) &&
                Radii(rectangular.Build(false)).Last()==bore && rectangular.Summary(true).Contains("117 × 106"),
                "Rectangular flange stock changes only the bore");
        }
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
        using var host=TestWindow(900,650);
        var tabs=new TabControl{ Dock=DockStyle.Fill };
        var page=new AssemblyPage(autosave:false);
        host.Controls.Add(tabs);
        tabs.TabPages.Add(page);
        host.Show();
        page.Display(tree);
        page.ChangeParameters(AssemblyPage.ParameterView.All);
        var table=Descendants(page).OfType<AssemblyGrid>().Single();
        DataGridViewRow Row(ComponentRow c) => table.Rows.Cast<DataGridViewRow>().Single(
            r=>r.Tag is ComponentNode node && node.Item==c);
        Check(Row(flat).Cells["angles"].ReadOnly && Row(flat).Cells["rightAngles"].ReadOnly &&
            Row(flat).Cells["allowance"].ReadOnly && !Row(flat).Cells["marking"].ReadOnly &&
            Row(component).Cells["angles"].ReadOnly && Row(component).Cells["allowance"].Value is true,
            "A flat sheet has no bend controls and only a flange gets stock");
        table.FirstDisplayedScrollingColumnIndex=table.Columns["marking"].Index;
        var header=table.GroupHeaderBounds("Листовые заготовки");
        Check(header.Height>0 && header.Left==table.GetCellDisplayRectangle(table.Columns["marking"].Index,-1,true).Left &&
            header.Right==table.GetCellDisplayRectangle(table.Columns["allowance"].Index,-1,true).Right &&
            table.Columns["allowance"].HeaderCell.ToolTipText.StartsWith("Листовые заготовки") &&
            table.GroupHeaderBounds("Трубные заготовки").IsEmpty, "Flange allowances belong to the sheet heading");
        ClickHeader(table,"allowance",group:true);
        Check(Row(component).Cells["allowance"].Value is true && !table.Columns["allowance"].HeaderCell.ContextMenuStrip.Visible,
            "Sheet caption must not toggle allowances");
        ClickHeader(table,"allowance");
        Check(component.Dimensions==flange.Dimensions(false) && Row(component).Cells["size"].ToolTipText.Contains("Ø120") &&
            Equals(Row(component).Cells["result"].Value,""), "Nominal diameters belong with dimensions");
        Row(component).Cells["allowance"].Value=true;
        Check(component.Dimensions==flange.Dimensions(true) && Row(component).Cells["size"].ToolTipText.Contains("Ø122") &&
            Equals(Row(component).Cells["result"].Value,"") &&
            new ExportChoice(component,false,true,ExportOptions.Allowance|ExportOptions.RightAngles).Options==ExportOptions.Allowance,
            "Stock dimensions and routing");
        host.ClientSize=new Size(table.HeaderPixels(1150),host.ClientSize.Height);
        PageField<ComboBox>(page,"view").SelectedIndex=1;
        PageField<TextBox>(page,"search").Text="Фланец";
        table.HorizontalScrollingOffset=0;
        // Leave part of the last checkbox visible, as in a narrow filtered view.
        int rightEdge=table.ClientSize.Width;
        int origin=table.GetCellDisplayRectangle(0,-1,true).Left;
        int before=table.Columns.Cast<DataGridViewColumn>().Where(c=>c.Visible && c.Name!="name" &&
            c.DisplayIndex<table.Columns["allowance"].DisplayIndex).Sum(c=>c.Width);
        table.Columns["name"].Width=rightEdge-origin-before-table.Columns["allowance"].Width/2;
        var allowance=table.OptionHeaderBounds(table.Columns["allowance"]);
        Check(allowance.Width>0 && allowance.Width<table.Columns["allowance"].Width &&
            allowance.Right==rightEdge && table.GroupHeaderBounds("Листовые заготовки").Right==rightEdge,
            "A partly visible allowance must remain under the sheet caption after filtering");
        host.Close();
        Console.WriteLine("PASS: stepped flange stock, flats, centre marks, thread pitch, 6H holes and flat sheet controls.");
    }

    private static void CheckGroovedFlange()
    {
        // Ø200 × 12, bore Ø90.5, eight Ø18 holes on Ø160 and a 7.5 × 5 face groove.
        double annulus=Math.PI*(60.25*60.25-52.75*52.75);
        double end=Math.PI*(100*100-45.25*45.25-8*9*9);
        double volume=(12*end-5*annulus)*1e-9;
        foreach (int sign in new[]{1,-1})
        {
            double z=12*sign, floor=7*sign;
            var walls=new[]{
                new Wall(0,0,0,100,z,100),new Wall(0,0,z,45.25,0,45.25),
                new Wall(0,0,z,52.75,floor,52.75),new Wall(0,0,floor,60.25,z,60.25)
            }.Concat(Enumerable.Range(0,8).Select(i=>
                new Wall(80*Math.Cos(i*Math.PI/4),80*Math.Sin(i*Math.PI/4),0,9,z,9))).ToArray();
            var planes=new[]{z,z,floor,0d};
            var areas=new[]{Math.PI*(52.75*52.75-45.25*45.25),Math.PI*(100*100-60.25*60.25-8*9*9),annulus,end};
            RoundBlank? Analyze() => RoundBlank.Analyze(walls,planes,volume,true,areas);
            var shape=Analyze()!;
            Check(shape!=null && shape.Openings==9 && shape.Depth==12 &&
                RoundBlank.Analyze(walls.Reverse().ToArray(),planes,volume,true,areas)?.Key==shape.Key,
                "An end groove on either face leaves exactly nine through holes");
            var blank=new FlangeBlank(shape!,null,Array.Empty<MetricHole>());
            foreach (bool extra in new[]{false,true})
            {
                var flat=blank.Build(extra);
                Check(flat.Closed && flat.Geometry.All(c=>c.Kind=="CIRCLE") &&
                    flat.Geometry.Select(c=>c.Points[2]).OrderBy(r=>r).SequenceEqual(
                        Enumerable.Repeat(9d,8).Concat(new[]{extra ? 44.25 : 45.25, extra ? 101d : 100d})),
                    "Face groove must not add circles to a cutting profile");
            }
            Check(RoundBlank.Analyze(walls,planes,volume,true)==null &&
                RoundBlank.Analyze(walls,planes,12*end*1e-9,true,areas)==null,
                "Require a measured floor and the net volume including the groove");
            areas[2]+=1;
            Check(Analyze()==null,"Inconsistent groove floor");
            areas[2]=annulus;
            walls[4]=new Wall(67,0,0,9,z,9);
            Check(Analyze()==null,"A bolt hole cannot intersect the groove");
            walls[4]=new Wall(80,0,0,9,z,9);
            walls[2]=new Wall(0,0,z,52.75,0,52.75);
            walls[3]=new Wall(0,0,z,60.25,0,60.25);
            Check(RoundBlank.Analyze(walls,planes,12*(end-annulus)*1e-9,true,areas)==null,
                "Even matching volume cannot turn a through annular slot into a groove");
        }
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
