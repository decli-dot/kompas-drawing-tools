using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckStockResolution(string folder)
    {
        CheckProfileSources();
        Check(MaterialAmount.Number(3)==3 && MaterialAmount.Number(2.5f)==2.5 &&
            MaterialAmount.Number(true)==null && MaterialAmount.Number(null)==null && MaterialAmount.Number("4")==null,
            "COM inertia accepts numeric variants only");
        CheckTubeVolume();
        CheckTubePath();
        CheckPrintRequirements(folder);
        CheckPurchaseContext(folder);
        CheckManualStock();
        Console.WriteLine("PASS: measured profiles, drawing instructions, supply context, stock decisions and quantities.");
    }

    private static ProductionReports StockReport(params ComponentRow[] rows)
    {
        var order=new ProductionBatch(new ComponentRow { Kind=ComponentKind.Product,Name="Учебная установка" });
        order.Items.AddRange(rows.Select(r=>new ProductionItem(r)));
        order.PlanStock(new ProductionOptions(),default);
        return new ProductionReports(order,default);
    }

    private static void CheckTubePath()
    {
        var a=new double[]{0,0,0};
        var b=new double[]{0,0,120};
        var c=new double[]{40,0,160};
        var d=new double[]{120,0,160};
        double arc=20*Math.PI;
        var path=new[]{(a,b,120d),(c,b,arc),(c,d,80d)};
        double length=200+arc;
        Check(KompasAssembly.Centerline(path,d,a,length) && KompasAssembly.Centerline(path,a,d,length) &&
            !KompasAssembly.Centerline(path,new double[]{0,1,0},d,length) &&
            !KompasAssembly.Centerline(path,a,d,length+1) &&
            !KompasAssembly.Centerline(new[]{path[0],path[2]},a,d,200),
            "Accept only the continuous native guide between both end centres, in either direction");
    }

    private static void CheckTubeVolume()
    {
        ComponentRow Test(string material,double area,double? length=200)
        {
            var row=new ComponentRow { Kind=ComponentKind.Part,Material=material,Quantity=1,NoDrawing=true,
                Amount=new MaterialAmount(1,area*200e-9,7850) };
            StockChecks.TubeLength(row,700,length);
            StockChecks.CheckTubeVolume(row);
            return row;
        }
        const string tube="Труба 50х4;Ст3";
        var first = new double[] { 0, 0, 0 };
        var second = new double[] { 0, 0, 200 };
        var centers = new[] { first, second };
        var areas = new[] { Math.PI * 50 * 200, Math.PI * 42 * 200 };
        var skins = new List<KompasAssembly.CylinderSkin>
        {
            new(25, first, new double[] { 0, 0, 1 }, 200),
            new(21, second, new double[] { 0, 0, -1 }, 200)
        };
        bool Geometry() => KompasAssembly.StraightTubeFaces(skins, centers, areas, 50, 4, 200);
        ComponentRow Profile(double excess, bool steel=true)
        {
            var r = new ComponentRow { Kind=ComponentKind.Body, Material=tube, Quantity=1, NoDrawing=true,
                CreatedByEasySteel=steel, Amount=new MaterialAmount(.9, Math.PI*46*4*200e-9*(1+excess), 7850) };
            StockChecks.TubeLength(r,200,200);
            StockChecks.CheckTubeVolume(r,Geometry);
            return r;
        }
        var checkedTube = Profile(.006);
        Check(Geometry() && checkedTube.MissingTubeStock=="" && checkedTube.TubeVolumeIssue.Length!=0 &&
            BlankTypes.For(checkedTube)==BlankKind.RoundTube && StockReport(checkedTube).Plan.Bars==1 &&
            ProductionItem.ModelIssues(checkedTube).Count(i=>i.Text==checkedTube.TubeVolumeIssue)==1 &&
            checkedTube.Amount.Kg==.9 && Profile(.02).MissingTubeStock!="" && Profile(.006,false).MissingTubeStock!="",
            "Only an analytically confirmed, plain structural tube may override a small discrepancy. Preserve the model mass");
        areas[0] -= 1;
        Check(!Geometry() && Profile(.006).MissingTubeStock!="", "A cut wall is not a complete cylinder");
        areas[0] += 1;
        centers[1] = new double[] {0,0,199};
        Check(!Geometry(), "Both annuli must span the measured length");
        centers[1] = second;
        skins[1] = new KompasAssembly.CylinderSkin(21,new double[]{0,1,200},new double[]{0,0,-1},200);
        Check(!Geometry(), "Reject a non-concentric bore");
        var solid=Test(tube,Math.PI*25*25);
        var report=StockReport(solid);
        var line=report.Blanks.Single();
        Check(solid.CanIges && solid.MissingTubeStock.Contains("сплошному") &&
            line.Kind==BlankKind.Unknown && line.MassKg==null && line.LengthMm==null &&
            report.Plan.Bars==0 && report.Plan.Notes.Any(n=>n.Omitted && n.Note==solid.MissingTubeStock),
            "A solid rod cannot be cut or weighed as tubing even with an oversized allowance");
        Check(Test(tube,Math.PI*46*4*1.0001).MissingTubeStock=="" &&
            Test(tube,350).MissingTubeStock=="" && Test(tube,1800,null).MissingTubeStock=="" &&
            Test("Труба 40х30х3;Ст3",1200).MissingTubeStock!="",
            "Use known geometry, allow machining and integration tolerance, reject solid rectangular stock");
    }

    private static void CheckProfileSources()
    {
        var row=new ComponentRow { Kind=ComponentKind.Body,CreatedByEasySteel=true,Material="Сталь 09Г2С",
            Quantity=3,BodyName="Образец L=410",Amount=new MaterialAmount(.88,.000112,7800) };
        TubeStock? Parse(string section,string length="410",string steel="Сталь 09Г2С") =>
            TubeStock.FromBody(row,"Трубы ГОСТ 30245",section,steel,length);
        const string section="@131 55×25×2 L=1600 мм";
        Check(Parse(section,"")==null && Parse(section,"0")==null && Parse(section,"410","Сталь 20")==null &&
            Parse("@130 55×25×2")==null && Parse("@131 32×2")==null && Parse("55×2×2")==null &&
            Parse(section+" extra")==null && Parse("55×25×2 L=0")==null,
            "A supplied size, different grade, invalid syntax and round sections do not identify local tube stock");
        var tube=Parse(section)!;
        Check(tube!=null && tube.LocalProfile && tube.Spec.ProfileSection==(55,25),"Rectangular section from own properties");
        tube!.Confirm(row,410);
        tube.Confirm(row,409,true);
        Check(row.CuttingTube==null,"Both section geometry and an independent length are mandatory");
        row.BodyName="Образец L=400";
        tube.Confirm(row,410,true);
        Check(row.CuttingTube==null,"Conflicting caption");
        row.BodyName="Образец L=410";
        tube.Confirm(row,410,true);
        var report=StockReport(row);
        var line=report.Blanks.Single();
        Check(row.CuttingTube==tube && !row.CanIges && !row.CanDxf && row.Material=="Сталь 09Г2С" &&
            line.Kind==BlankKind.ProfileTube && line.LengthMm==410 && line.Metal &&
            Math.Abs(line.MassKg!.Value-.000112*7800)<1e-9 && report.Plan.Bars==1 &&
            report.Plan.Groups.Single().Pieces==3 && report.Plan.Unclassified==0,
            "Local tube goes to the saw with actual material volume and no IGES");
        row.CreatedByEasySteel=false;
        Check(Parse(section)==null,"No inference from an arbitrary body");
        row.CreatedByEasySteel=true;
        row.SectionName="Прочие изделия";
        Check(Parse(section)==null,"Purchased components retain their supply status");
    }

    private static void CheckPrintRequirements(string folder)
    {
        Check(BlankDrawing.PrintInstruction("1. Изделие изготовить методом 3D-печати.") &&
            BlankDrawing.PrintInstruction("2) Выполнить на 3Д принтере. Удалить остатки опор.") &&
            !BlankDrawing.PrintInstruction("Изделие не печатать на 3D-принтере.") &&
            !BlankDrawing.PrintInstruction("Допускается изготовить на 3D-принтере.") &&
            !BlankDrawing.PrintInstruction("Изготовить на 3D-принтере?") &&
            !BlankDrawing.PrintInstruction("Изделие выполнить методом 3D-печати?! Проверить размеры.") &&
            BlankDrawing.PrintInstruction("Выбран материал? Деталь изготовить на 3D-принтере.") &&
            !BlankDrawing.PrintInstruction("Проверить стол 3D-принтера.") &&
            !BlankDrawing.PrintInstruction("Напечатать на 3D-принтере. 3D-печать запрещена."),
            "Require a direct, unambiguous manufacturing instruction");
        var row=new ComponentRow { Kind=ComponentKind.Part,Name="Фиксатор тестовый",Marking="УЧ.275.619-03",
            Material="Полиамид ПА12",Quantity=5 };
        var file=Path.Combine(folder,"print-check.cdw");
        File.WriteAllText(file,"example");
        BlankDrawing Drawing(bool archive=false,string? code=null,string? name=null,string? material=null,bool printing=true)=>
            new("drawing.cdw",archive,code ?? row.Marking,name ?? row.Name,material ?? row.Material,"",false,printing,
                file,File.GetLastWriteTimeUtc(file));
        ProductionItem Resolve(bool incomplete,params BlankDrawing[] docs)
        {
            var entry=new ProductionItem(row);
            BlankDrawing.ResolvePrint(entry,docs,incomplete);
            return entry;
        }
        var active=Drawing();
        var archive=Drawing(true);
        Check(Resolve(false,archive).PrintDrawing==null && Resolve(true,active).PrintDrawing==null &&
            Resolve(false,Drawing(code:"УЧ.275.619-04")).PrintDrawing==null &&
            Resolve(false,Drawing(name:"Кнопка")).PrintDrawing==null &&
            Resolve(false,Drawing(material:"Полиамид ПА6")).PrintDrawing==null &&
            Resolve(false,active,Drawing(printing:false)).PrintDrawing==null,"Check stamp, archive, conflicting and unreadable candidates");
        var item=Resolve(false,archive,active);
        var plan=StockPlan.Make(new[]{item},new[]{row},new ProductionOptions(),default);
        var line=new BlankReportRow(item);
        Check(line.Kind==BlankKind.Print3D && line.Quantity==5 && !line.Metal && !line.Linear && line.MassKg==null &&
            line.Information().Contains(active.Path) && plan.Unclassified==0 && plan.Missed==0 &&
            BlankTypes.Position(row,item.StockKind)==BlankKind.Print3D && StockReport(row).Plan.Unclassified==5,
            "Printing is specific to this calculation, not an assumed polymer technology");
        active.CheckFile();
        File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-1));
        bool changed=false;
        try { active.CheckFile(); } catch (AssemblySourceException) { changed=true; }
        Check(changed,"A changed drawing invalidates the export");
        row.NoDrawing=true;
        Check(!BlankDrawing.PrintCandidate(row),"No print inference for a part without a drawing");
        row.NoDrawing=false;
        row.Material="Лист 3;Ст3";
        Check(!BlankDrawing.PrintCandidate(row),"Never replace specified stock with a printing hint");
    }

    private static void CheckPurchaseContext(string folder)
    {
        string path=Path.Combine(folder,"insert.a3d");
        File.WriteAllText(path,"example");
        AssemblyComposition Parent(string name,bool purchase)
        {
            string file=Path.Combine(folder,name+".a3d");
            File.WriteAllText(file,name);
            var data=new AssemblyComposition();
            var root=data.Add(new ComponentRow { Kind=ComponentKind.Product,Name=name,FileName=file,FileTime=File.GetLastWriteTimeUtc(file) });
            data.Add(new ComponentRow { Kind=ComponentKind.Assembly,Name="Узел",FileName=path,
                FileTime=File.GetLastWriteTimeUtc(path),SectionName=purchase ? "Стандартные изделия" : "Сборочные единицы" },root);
            return data;
        }
        var index=new AssemblySupplies();
        var part=new ComponentRow { Kind=ComponentKind.Part,Name="Сектор",Material="Тест",Quantity=8,StockReason="Не найдено сечение" };
        var data=new AssemblyComposition();
        var product=data.Add(new ComponentRow { Kind=ComponentKind.Product,FileName=path,FileTime=File.GetLastWriteTimeUtc(path) });
        data.Add(part,product);
        var blocked=new ComponentRow { Kind=ComponentKind.Part,Name="Вставка",Quantity=2,FlatIssue="Неверный объём" };
        data.Add(blocked,product);
        var parent=Parent("source-one",true);
        index.Observe(parent);
        product.Item.Embodiment=2;
        index.Observe(data);
        Check(part.SupplyContext=="","Different embodiment");
        product.Item.Embodiment=0;
        index.Observe(data);
        var report=StockReport(part,blocked);
        Check(!part.Purchased && report.Plan.Unclassified==0 && report.Plan.InPurchasedAssembly==8 &&
            report.Plan.Missed==2 && report.Plan.WithoutKind==8 && report.Blanks.Sum(r=>r.Quantity)==10 &&
            report.Groups.Any(g=>g.Title=="Стандартные и прочие узлы · уточнить поставку" && g.Quantity==8) &&
            report.Blanks.Any(r=>r.Information(report.Plan).Contains("Неверный объём")),
            "Advisory parent role does not change sections, hide blocked parts or count them twice");
        index.Observe(Parent("source-two",false));
        index.Observe(data);
        Check(part.SupplyContext=="" && StockReport(part).Plan.Unclassified==8,"Conflicting parent roles");
        var clean=new AssemblySupplies();
        clean.Observe(parent);
        File.SetLastWriteTimeUtc(parent.Product.FileName,DateTime.UtcNow.AddDays(-1));
        clean.Observe(data);
        Check(part.SupplyContext=="","Stale parent reference");
        product.Item.SectionName="Прочие изделия";
        AssemblySupplies.SetContext(data);
        Check(StockReport(part).Plan.InPurchasedAssembly==8,"Supply section explicitly recorded by the product");
    }

    private static void CheckStockDialog(ComponentRow row,ComponentRow seal)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        using (var dialog=new ManualStockDialog(new[]{seal,row},row) { Opacity=0 })
        {
            T Field<T>(string name)=>(T)typeof(ManualStockDialog).GetField(name,hidden)!.GetValue(dialog)!;
            dialog.Show();
            var item=Field<ComboBox>("positions");
            var kind=Field<ComboBox>("kinds");
            var length=Field<TextBox>("length");
            var diameter=Field<TextBox>("diameter");
            var wall=Field<TextBox>("wall");
            var apply=Field<CommandButton>("apply");
            Check(dialog.Item==row && !apply.Enabled && !length.Enabled && !length.Visible && dialog.CancelButton!=null,
                "Selected stock position starts with no implicit decision");
            kind.SelectedItem="Круглая труба";
            length.Text="42,5";
            diameter.Text="40";
            wall.Text="8";
            Check(!apply.Enabled && wall.Visible && diameter.Visible && length.Visible && wall.Enabled && Field<Label>("status").Text.Contains("отверстия"),
                "Invalid bore disables Apply and preserves input");
            wall.Text="15";
            dialog.Size=dialog.MinimumSize;
            Check(apply.Enabled && dialog.Selection?.Kind==BlankKind.RoundTube && dialog.Selection.Length==42.5 &&
                dialog.ClientRectangle.Contains(dialog.RectangleToClient(apply.RectangleToScreen(apply.ClientRectangle))),
                "Valid turning choice and reachable action at minimum width");
            item.SelectedIndex=0;
            kind.SelectedIndex=1;
            Check(dialog.Item==seal && length.Visible && !wall.Visible && !diameter.Visible && !wall.Enabled && !diameter.Enabled && length.Text=="" && !apply.Enabled,
                "No inferred seal length from the circular edge, property or previous item");
            length.Text="128";
            Check(apply.Enabled && dialog.Selection?.Kind==BlankKind.SealProfile,"Confirmed length proposal");
            item.SelectedIndex=1;
            Check(wall.Text=="15" && length.Text=="42,5" && dialog.Selection?.Kind==BlankKind.RoundTube,
                "Keep separate drafts for different positions");
            ((IButtonControl)dialog.CancelButton!).PerformClick();
            Check(dialog.DialogResult==DialogResult.Cancel && row.Manual==null && seal.Manual==null,
                "Cancel leaves all source positions intact");
        }
        using var window=TestWindow(470,590);
        using var view=new ReportView(StockReport(row,seal),new ProductionOptions { Sections=new BlankSections(allStock:true) });
        ComponentRow? target=null;
        view.ChooseStock+=()=>target=view.SelectedPart;
        window.Controls.Add(view);
        window.Show();
        view.SwitchTo(ReportTab.Blanks);
        var command=(CommandButton)typeof(ReportView).GetField("locate",hidden)!.GetValue(view)!;
        Check(command.Enabled && command.Text=="Выбрать заготовку…","Direct action for an unplaced stock choice");
        command.PerformClick();
        Check(target!=null && target==view.SelectedPart && ManualStock.Available(target),"Stock command uses current source");
    }

    private static void CheckManualStock()
    {
        var walls=new[]{
            new RoundBlank.Wall(0,0,0,16,2,18),new RoundBlank.Wall(0,0,2,18,35,18),
            new RoundBlank.Wall(0,0,35,18,37,16),new RoundBlank.Wall(0,0,0,6,37,6)
        };
        double volume=(walls.Take(3).Sum(w=>w.Volume(w.A,w.B))-walls[3].Volume(0,37))*1e-9;
        var blank=RoundBlank.Analyze(walls,new[]{0d,37d},volume)!;
        var row=new ComponentRow { Kind=ComponentKind.Part,Marking="УЧ.401.561",Name="Валик пробный",Quantity=3,
            Material="Сталь 40Х",Amount=new MaterialAmount(volume*7800,volume,7800),Turned=blank };
        bool Rejected(BlankKind type,string length,string diameter="",string wall="")
        {
            try { ManualStock.Create(row,type,length,diameter,wall); return false; }
            catch (UserInputException) { return true; }
        }
        string key=row.Key;
        Check(ManualStock.Available(row) && blank.Bore==12 && blank.Depth==37 && blank.Diameter==36 &&
            StockReport(row).Plan.Unclassified==3,"A turned envelope is not an automatic stock choice");
        Check(Rejected(BlankKind.RoundTube,"40","40","20") && Rejected(BlankKind.RoundTube,"40","40","9") &&
            Rejected(BlankKind.RoundTube,"40","40","-1") && Rejected(BlankKind.RoundBar,"36","39") &&
            Rejected(BlankKind.RoundBar,"40","35") && Rejected(BlankKind.RoundBar,"NaN","39") &&
            Rejected(BlankKind.RoundBar,"1e9","39") && Rejected(BlankKind.RoundBar,"40.00001","39") &&
            Rejected(BlankKind.SealProfile,"123"),"Validate the finished envelope, bore, tube wall and numeric inputs");
        var data=new AssemblyComposition();
        data.Add(row);
        AssemblyVersion Capture() => AssemblyVersion.Capture(data,_=>"same-shape",new Dictionary<ComponentRow,ExportOptions>());
        var initial=Capture();
        row.Manual=ManualStock.Create(row,BlankKind.RoundTube,"40,5","40","15");
        var tube=StockReport(row);
        var line=tube.Blanks.Single();
        Check(tube.Plan.Bars==1 && tube.Plan.Unclassified==0 && tube.Plan.Groups.Single().Pieces==3 &&
            line.Kind==BlankKind.RoundTube && line.LengthMm==40.5 && line.Operation.Contains("Токарный") &&
            Math.Abs(line.MassKg!.Value-Math.PI*15*25*40.5e-9*7800)<1e-9 && line.Information().Contains("вручную") &&
            !row.CanIges && !row.CanDxf && row.Key==key && row.Spec.FlatCandidate &&
            Capture().Compare(initial).Single().Details.Contains("ручной выбор"),"Manual tube on a copy only");
        row.Manual=ManualStock.Create(row,BlankKind.RoundBar,"41.25","42");
        var bar=StockReport(row);
        Check(bar.Plan.Bars==0 && bar.Blanks.Single().Kind==BlankKind.RoundBar && bar.Blanks.Single().LengthMm==41.25 &&
            bar.Groups.Single(g=>g.Title=="Круг").Quantity==3 && line.Information().Contains("Труба"),
            "Round stock is a turning requirement, previous results retain their choice");
        row.Manual=ManualStock.Create(row,BlankKind.ReadyPart);
        var ready=StockReport(row);
        Check(ready.Plan.Bars==0 && ready.Blanks.Single().MassKg==null && ready.Plan.Unclassified==0 &&
            ready.Groups.Single(g=>g.Title=="Готовые детали").Quantity==3,"A supplied part is counted in pieces");
        row.Manual=null;
        Check(Capture().Compare(initial).Count==0 && StockReport(row).Plan.Unclassified==3 && row.Key==key,"Revert to measured source");
        row.Problem="Ошибка модели";
        Check(!ManualStock.Available(row) && Rejected(BlankKind.ReadyPart,"") && StockReport(row).Plan.Missed==3,
            "Manual selection cannot bypass a broken model");
        var complex = new ComponentRow { Kind=ComponentKind.Part, Material="Сталь 45", Quantity=2,
            Name="Образец", StockReason="Несколько уровней поверхности" };
        Check(ManualStock.Available(complex) && ManualStock.ReadyOnly(complex) &&
            BlankTypes.For(complex)==BlankKind.Unknown, "Do not assume a supply route for unclassified geometry");
        bool barRejected=false;
        try { ManualStock.Create(complex,BlankKind.RoundBar,"300","40"); }
        catch (UserInputException) { barRejected=true; }
        Check(barRejected, "Unverified dimensions may not be used as a bar");
        complex.Manual=ManualStock.Create(complex,BlankKind.ReadyPart);
        var pieces = StockReport(complex);
        Check(pieces.Plan.Bars==0 && pieces.Plan.Unclassified==0 &&
            pieces.Groups.Single(g=>g.Title=="Готовые детали").Quantity==2 &&
            !complex.CanDxf && !complex.CanIges, "Ready part must not create cutting geometry");
        complex.Manual=null;
        complex.MissingLink=true;
        Check(!ManualStock.Available(complex),"A missing model must remain visible");
        complex.MissingLink=false;
        complex.SourceChanged=true;
        Check(!ManualStock.Available(complex),"A changed source is not a supply decision");
        var a=new SealProfile.Section(24,new[]{(0d,0d,0d),(6d,0d,0d),(6d,4d,0d),(0d,4d,0d)});
        var b=new SealProfile.Section(24,new[]{(0d,0d,90d),(6d,0d,90d),(6d,4d,90d),(0d,4d,90d)});
        Check(SealProfile.Section.Estimate(new[]{a,b},24*105e-9)==105 &&
            SealProfile.Section.Estimate(new[]{a,b},24*52e-9)==null &&
            SealProfile.Section.Estimate(new[]{a,b,b},24*105e-9)==null,"Require one credible pair of terminal sections");
        var seal=new ComponentRow { Kind=ComponentKind.Part,Name="Прокладка тестовая",Material="Профиль уплотнительный Э-11",Quantity=5 };
        Check(SealProfile.Matches(seal) && !SealProfile.Matches(new ComponentRow { Kind=ComponentKind.Part,
            Name="Профиль уплотнительный",Material="Лист 4;Ст3" }),"A sealing profile is distinct from sheet material");
        seal.Seal=new SealProfile(120,105,138);
        var pending=StockReport(seal);
        Check(pending.Plan.PendingSeals==5 && pending.Plan.Unclassified==0 && pending.Blanks.Single().LengthMm==null &&
            new[]{"120","105","138"}.All(s=>pending.Blanks.Single().Information().Contains(s)),
            "Keep source lengths distinct and never order an estimate");
        row.Problem="";
        CheckStockDialog(row,seal);
        seal.Manual=ManualStock.Create(seal,BlankKind.SealProfile,"125,5");
        var confirmed=StockReport(seal);
        Check(confirmed.Plan.Bars==0 && confirmed.Plan.PendingSeals==0 && confirmed.Blanks.Single().LengthMm==125.5 &&
            confirmed.Groups.Single(g=>g.Unit=="м").Quantity==.6275 && !seal.CanIges && !seal.CanDxf,
            "Confirmed seal cut length per piece and procurement in metres");
        seal.Material="Лист 6;Ст3";
        Check(seal.Manual==null && seal.Seal==null && !ManualStock.Available(seal),"Reset on material replacement");
    }
}
