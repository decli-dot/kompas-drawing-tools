using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckManufacturing(string folder)
    {
        var axis=new[]{.6,.8,0};
        KompasAssembly.CylinderSkin SkinAt(double radius,double t,double length,int sign=1)=>
            new(radius,new[]{.6*t,.8*t,0},new[]{.6*sign,.8*sign,0},length);
        var walls=new List<KompasAssembly.CylinderSkin>{SkinAt(38,1,45.229),SkinAt(34.5,48,48,-1)};
        Check(KompasAssembly.AxialTubeLength(walls,76,3.5)==48,"Bevel on a tilted 48 mm tube");
        walls[0]=SkinAt(30.15,1,66);
        walls[1]=SkinAt(27.15,0,70);
        Check(KompasAssembly.AxialTubeLength(walls,60.3,3)==70,"Chamfered 70 mm tube");
        walls.Add(SkinAt(27.15,0,74));
        Check(KompasAssembly.AxialTubeLength(walls,60.3,3)==null,"Ambiguous end faces");
        Check(SkinAt(38,0,8).AxialSpan(SkinAt(34.5,10,5))==null &&
            SkinAt(38,0,8).AxialSpan(new KompasAssembly.CylinderSkin(34.5,new[]{0d,0,3},axis,5))==null,
            "Do not combine disconnected or offset cylindrical walls");
        var adapter=new ComponentRow {Kind=ComponentKind.Part,Material="Круг 25;Ст3",BarLengthMm=32};
        var diff=StockChecks.SourceDifference(adapter,null,31.5633);
        Check(diff.Contains("32 мм") && diff.Contains("31,563") && adapter.BarLengthMm==32,
            "Stock length comes from the saved part, with the assembly length reported separately");
        var rebuild=new AssemblyComposition();
        var parent=rebuild.Add(new ComponentRow {Kind=ComponentKind.Product,Marking="ТСТ.20 ЭСБ",FileName="test.a3d",
            Problem="Ошибка в модели",InvalidOperation="Элемент выдавливания:2"});
        var affected=rebuild.Add(new ComponentRow {Kind=ComponentKind.Body,Material="Труба 60х3;Ст3",
            Name="Труба",Problem="Ошибка в модели"},parent);
        rebuild.ExplainMissingLinks();
        Check(parent.Item.CanRebuild && !affected.Item.CanIges && affected.Item.Problem.Contains("ТСТ.20") &&
            affected.Item.Problem.Contains(parent.Item.InvalidOperation),"Invalid owner must be named and block body export");
        var sheet=new ComponentRow { Kind=ComponentKind.Part, Sheet=true, Material="Лист 10;Ст3" };
        ExportResult Bend(double turn)
        {
            var shape=new CuttingDxf();
            shape.Bend(100,0,100,120);
            var result=new ExportResult {Preview=shape};
            result.Bends.Add(new KompasAssembly.BendLocation(shape.Geometry[0].Points,true,turn,6,default,default));
            return result;
        }
        var acute=Bend(120);
        Check(acute.Bends[0].Angle=="60" && acute.CheckBends(sheet).Single().Contains("внутренний угол 60°") &&
            acute.BendReport(sheet).Issues.Single().Affects(1),"Acute inside angle for gauge outside radius table");
        Check(AssemblyPage.SummaryOf(sheet, acute.CheckBends(sheet).Single()) == "Гиб 1 · угол < 90°",
            "Compact view identifies an angle violation");
        Check(!Bend(90).CheckBends(sheet).Any() && !Bend(30).CheckBends(sheet).Any() &&
            Bend(30).Bends.Single().Label(false)=="150","Right and obtuse angles");
        Check(Bend(90.0001).Bends.Single().Label(false)=="89,9999" && Bend(90.0001).CheckBends(sheet).Any(),
            "An acute bend must not be hidden by display rounding");
        sheet.RolledShell=true;
        Check(!Bend(120).CheckBends(sheet).Any() && sheet.TypeName=="Обечайка" &&
            new BlankReportRow(new ProductionItem(sheet)).Operation=="Вальцовочный станок","Roll vs press");
        foreach(var pair in new[]{(1d,95d),(1.5,330d),(2d,330d),(10d,330d)})
        {
            sheet.ModelThickness=pair.Item1;
            sheet.RollDiameter=pair.Item2;
            Check(StockChecks.RollingIssue(sheet)=="","Inclusive rolling diameter");
            sheet.RollDiameter-=.01;
            Check(ProductionItem.ModelIssues(sheet).Any(s=>s.Contains("минимум Ø"+pair.Item2)),"Undersize shell");
        }
        sheet.ModelThickness=.8;
        Check(StockChecks.RollingIssue(sheet)=="","No diameter limit below 1 mm");
        sheet.ModelThickness=2;
        sheet.RollDiameter=null;
        Check(StockChecks.RollingIssue(sheet).Contains("не определён"),"Missing diameter must not pass");
        sheet.Material="Лист 2;паронит";
        Check(StockChecks.RollingIssue(sheet)=="","Non-metal sheet");
        sheet.Material="Труба 159х3";
        Check(StockChecks.RollingIssue(sheet)=="","Pipe is not a rolled sheet");
        KompasAssembly.CylinderSkin Skin(double r,double x=0)=>new(r,new[]{x,0,10},new[]{0d,1,0});
        var skins=new List<KompasAssembly.CylinderSkin>{Skin(166.5),Skin(165),Skin(6),Skin(4.5,40)};
        Check(KompasAssembly.RollingDiameter(skins,1.5)==330 && KompasAssembly.RollingDiameter(skins,2)==null,
            "Only concentric surfaces matching sheet thickness count");
        skins.Add(Skin(4.5));
        Check(KompasAssembly.RollingDiameter(skins,1.5)==null,"Ambiguous rolling axis");
        var body=new ComponentRow {Kind=ComponentKind.Body,Name="Тело:1",SectionName="Детали"};
        Check(StockChecks.Placeholder(body),"No material");
        body.Material="Лист 2;Ст3";
        Check(!StockChecks.Placeholder(body),"Complete generic body");
        body.SectionName="";
        body.Name="Тела";
        Check(StockChecks.Placeholder(body),"Empty explicit section");
        body.Name="Тело корпуса";
        Check(!StockChecks.Placeholder(body),"Named component without section");
        body.NoDrawing=true;
        body.Plate=PlateBlank.Parse("Пластина 1938 х 660 S = 1 мм");
        body.ModelThickness=1;
        Check(body.Plate!=null && StockChecks.PlateIssue(body,new SheetLayout(PlateBlank.Parse("БЧ@/660×1938 S=1")!.Outline()))=="",
            "Plate rotation");
        var wrong=StockChecks.PlateIssue(body,new SheetLayout(PlateBlank.Parse("БЧ@/660×1918 S=1")!.Outline()));
        Check(wrong.Contains("1938") && wrong.Contains("1918") && wrong.Contains("DXF"), "Compare actual outline with caption");
        Check(new ExportResult { PlateWarning=wrong }.CheckSheet(body).Single()==wrong, "Show discrepancy during background measurement");
        body.Material="Труба 30х30х2";
        body.BodyName="Профиль@/Труба 30х30х2@/L = 629,5 мм";
        Check(StockChecks.LengthIssue(body,629.49)=="" && StockChecks.LengthIssue(body,630).Contains("629,5") &&
            StockChecks.LengthIssue(body,null).Contains("Не удалось") && StockChecks.CaptionLength("Труба 30x30x2")==null,
            "Length must be measured independently from the name");
        body.NoDrawing=false;
        Check(StockChecks.LengthIssue(body,632)=="","No comparison on non-БЧ tube");
        var tube=new ComponentRow { Kind=ComponentKind.Part, Marking="П.001", Material="Труба 40х20х2;Ст3" };
        body.Material="Труба 40х40х2;Ст3";
        Check(StockChecks.ConfirmProfile(tube,body,(40,20,210))==null &&
            StockChecks.ConfirmProfile(tube,body,(40,40,210))==210 && tube.Material.Contains("40х20") &&
            StockPlan.Material(tube).Contains("40х40") && ExportFiles.Stem(tube).Contains("40х40") &&
            new BlankReportRow(new ProductionItem(tube)).Material.Contains("40х40") &&
            ProductionItem.ModelIssues(tube).Any(s=>s.Contains("40х20")),"One verified profile across all outputs");
        CheckSavedSources();
        string scratch = Directory.CreateDirectory(Path.Combine(folder,"Повторная выгрузка")).FullName;
        try { CheckFileCollisions(scratch); }
        finally
        {
            foreach (string file in Directory.GetFiles(scratch)) File.Delete(file);
            Directory.Delete(scratch);
        }
        Console.WriteLine("PASS: internal angles, rolling, БЧ captions, profile agreement and safe paired replacement.");
    }

    private static void CheckSavedSources()
    {
        const string root = @"C:\test\main.a3d", sub = @"C:\test\inner.a3d", part = @"C:\test\part.m3d";
        HashSet<string> Files(params string[] paths) => new(paths, StringComparer.OrdinalIgnoreCase);
        AssemblyComposition Read(bool before, bool after, bool opened, params string[] changes)
        {
            var data = new AssemblyComposition();
            var product = data.Add(new ComponentRow { Kind=ComponentKind.Product, FileName=root });
            var branch = data.Add(new ComponentRow { Kind=ComponentKind.Assembly, FileName=sub },product);
            data.Add(new ComponentRow { Kind=ComponentKind.Part, FileName=part },branch);
            data.RecordSources(Files(changes),before,after,opened,true);
            return data;
        }
        string Blocked(AssemblyComposition data, bool live, params string[] changes)
        {
            try { data.RequireSavedSources(live,Files(changes)); }
            catch (AssemblySourceException e) { return e.Message; }
            throw new Exception("Unsaved source was accepted");
        }
        var clean=Read(false,false,false,@"C:\other\part.m3d");
        clean.RequireSavedSources(false,Files(@"C:\other\part.m3d"));
        Check(Blocked(clean,true).Contains("main.a3d") && Blocked(clean,false,part.ToUpperInvariant()).Contains("part.m3d"),
            "Live root and component changes stop output even for an unrelated selected row");
        var dirty=Read(true,true,true);
        Check(dirty.Product.SourceChanged && Blocked(dirty,false).Contains("при открытии") &&
            Blocked(Read(true,false,false),false).Contains("До чтения") &&
            Blocked(Read(false,true,false),false).Contains("во время чтения"),
            "Changed on open, before inspection or during inspection requires a new snapshot");
        var branchDirty=Read(false,false,false,sub);
        var filtered=branchDirty.ExceptBranches(new[]{branchDirty.Rows[1].Key});
        Check(branchDirty.Rows[1].SourceChanged && Blocked(filtered,false).Contains("inner.a3d"),
            "Hiding a branch cannot reset the source guard");
        var stale=Blocked(Read(false,false,false,part),false);
        Check(stale.Contains("part.m3d") && stale.Contains("При чтении") && stale.Contains("Обновить состав"),
            "Closing an edited part without refreshing cannot validate an old snapshot");
        Console.WriteLine("PASS: saved-source guard for assemblies, filtered branches and parts.");
    }

    private static void CheckFileCollisions(string dir)
    {
        var part=new ComponentRow { Kind=ComponentKind.Part, Material="Лист 2;Ст3", Sheet=true, Marking="А.007", Name="Полка" };
        ExportChoice Choice()=>new(part,false,true,ExportOptions.DebugFragment);
        var a=Choice();var b=Choice();
        ExportTargets Targets(bool copy)=>new(new[]{a,b},dir,null,copy);
        var stem=Targets(false)[a].Stem;
        File.WriteAllText(stem+".dxf","first"); File.WriteAllText(stem+".frw","second");
        var overwrite=Targets(false);
        var copies=Targets(true);
        using (var dialog=ProductionDialog.ExistingFiles(dir,overwrite.Existing))
        {
            var buttons=dialog.Controls.OfType<CommandButton>().ToArray();
            Check(buttons.Length==3 && buttons.All(b=>b.Width>=b.GetPreferredSize(System.Drawing.Size.Empty).Width) &&
                buttons.Select(b=>b.DialogResult).Distinct().Count()==3, "All conflict choices fit at current DPI");
            Check(dialog.CancelButton != null && dialog.CancelButton == dialog.AcceptButton &&
                dialog.CancelButton.DialogResult == System.Windows.Forms.DialogResult.Cancel, "Safe default on conflict");
        }
        Check(overwrite.Existing.Count==2 && copies.Existing.Count==0 && copies[a].Stem==stem+" (1)" &&
            copies[b].Stem==stem+" (2)" && overwrite[b].Stem==stem+" (1)","Conflicts and same-batch reservations");
        ExportResult Write(ExportTargets.Target target,bool fail=false,Action? verify=null)
        {
            var result=new ExportResult();
            target.Publish(result,default,p=>{
                ExportFiles.Write(result,p+".dxf",temp=>File.WriteAllText(temp,"new dxf"));
                ExportFiles.Write(result,p+".frw",temp=>{
                    if (fail) throw new IOException("Test failure");
                    File.WriteAllText(temp,"new frw");
                });
            },verify);
            return result;
        }
        try
        {
            Write(overwrite[a],verify:()=>throw new AssemblySourceException("edit during conversion"));
            throw new Exception("Missing publication guard");
        }
        catch (AssemblySourceException) { }
        Check(File.ReadAllText(stem+".dxf")=="first" && File.ReadAllText(stem+".frw")=="second" &&
            Directory.GetFiles(dir).Length==2,"A change during conversion preserves both original files and cleans staging");
        var blockedReport=new ExportResult();
        try
        {
            ExportFiles.Write(blockedReport,stem+".xlsx",p=>File.WriteAllText(p,"test"),
                ()=>throw new AssemblySourceException("edit while writing report"));
            throw new Exception("Missing report guard");
        }
        catch (AssemblySourceException) { }
        Check(Directory.GetFiles(dir).Length==2 && blockedReport.Files.Count==0,
            "Changed sources prevent publishing a prepared report");
        Check(Write(overwrite[a],true).Errors.Count==1 && File.ReadAllText(stem+".dxf")=="first" &&
            File.ReadAllText(stem+".frw")=="second","Keep previous versions after conversion failure");
        Check(Write(copies[a]).Files.Count==2 && File.ReadAllText(stem+".dxf")=="first","Save both");
        File.WriteAllText(stem+".frw","changed by someone else");
        bool stopped=false;
        try { Write(overwrite[a]); } catch (IOException) { stopped=true; }
        Check(stopped && File.ReadAllText(stem+".dxf")=="first" &&
            File.ReadAllText(stem+".frw")=="changed by someone else","Rollback after conflict in second file");
        Check(Write(Targets(false)[a]).Files.Count==2 && File.ReadAllText(stem+".frw")=="new frw" &&
            File.ReadAllText(stem+".dxf")=="new dxf" && Directory.GetFiles(dir).Length==4,"Atomic replacement and cleanup");
        var cancel=Targets(false);
        var cancelled=new CancellationToken(true);
        try { cancel[a].Publish(new ExportResult(),cancelled,_=>{}); throw new Exception("Missing cancellation"); }
        catch (OperationCanceledException) { }
        Check(Directory.GetFiles(dir).Length==4,"Cancellation leaves no temporary files");
    }
}
