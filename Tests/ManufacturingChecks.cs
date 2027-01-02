using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckProfileTubeCuts()
    {
        // A translated, oblique frame. Reverse each normal independently
        // and change the order of faces on the second end.
        double[] u={.8,-.6,0}, v={.48,.64,-.6}, axis={.36,.48,.8};
        double[] Plane(double[] n,double x,double y,double z)
        {
            var m=new double[16];
            for (int i=0;i<3;i++)
            {
                m[8+i]=n[i];
                m[12+i]=120000*(i-1)+x*u[i]+y*v[i]+z*axis[i];
            }
            return m;
        }
        ProfileTubeEnd End(double z,double a=0,double b=0,double height=50,bool rounded=false)
        {
            double scale=Math.Sqrt(1+a*a+b*b);
            var n=Enumerable.Range(0,3).Select(i=>(axis[i]-a*u[i]-b*v[i])*(z==0 ? -1 : 1)/scale).ToArray();
            double area=6*(50+height-6)-(rounded ? (4-Math.PI)*(36-9) : 0);
            var e=new ProfileTubeEnd(Plane(n,0,0,z),area*scale);
            foreach (int sign in new[]{-1,1})
            foreach (double inset in new[]{0d,3})
            {
                e.Walls.Add(Plane(u.Select(t=>sign*t).ToArray(),sign*(25-inset),10,125));
                e.Walls.Add(Plane(v.Select(t=>sign*t).ToArray(),-12,sign*(height/2-inset),-5));
                if (rounded) e.Corners.AddRange(new[]{6d,3});
            }
            if (z>0) e.Walls.Reverse();
            return e;
        }
        var tube=new ComponentRow { Kind=ComponentKind.Body,NoDrawing=true,Marking="Т.001",Name="Труба",
            BodyName="Труба@/L = 1555 мм",Material="Труба 50х50х3;08Х18Н10 (AISI 304)" };
        void Expect(ProfileTubeEnd one,ProfileTubeEnd two,double mm,bool oblique)
        {
            var check=ProfileTubeEnd.Measure(tube.Spec,new[]{two,one});
            Check(check.Length is double length && Math.Abs(length-mm)<1e-6 && check.Oblique==oblique,
                "Profile tube envelope and cut type must be independent of placement");
            tube.ObliqueTubeCut=check.Oblique;
            tube.CaptionIssue=StockChecks.LengthIssue(tube,check.Length);
        }
        Expect(End(0),End(1555),1555,false);
        Check(!StockChecks.Issues(tube).Any(),"1555 and 1555.0 are the same length");
        Expect(End(0),End(1554),1554,false);
        Check(tube.CaptionIssue.Contains("1554") && !tube.ObliqueTubeCut,"Measured length differs from caption");
        Expect(End(0),End(1530,1),1555,true);
        Check(tube.CaptionIssue=="" && ProductionItem.ModelIssues(tube).Any(i=>i.Text==StockChecks.ObliqueCut && i.Level==IssueLevel.Warning) &&
            AssemblyPage.SummaryOf(tube,StockChecks.ObliqueCut).Contains("чертёж") && tube.NoDrawing,
            "A mitre requires a drawing even when overall length agrees");
        tube.BodyName="Труба";
        Expect(End(0,-.5),End(1517.5,1),1555,true);
        Check(StockChecks.Issues(tube).Single()==StockChecks.ObliqueCut,"Two mitres without a caption");
        tube.Material="Труба 50х30х3;09Г2С";
        Expect(End(0,0,0,30,true),End(1542.7,.3,.4,30,true),1555,true);
        Expect(End(0,0,0,30,true),End(12,0,0,30,true),12,false);
        var flat=End(0,0,0,30);
        Check(flat.SquareCenter(tube.Spec) is { } center &&
            center.Zip(new[]{-120000d,0,120000},(p,q)=>Math.Abs(p-q)<1e-6).All(equal=>equal) &&
            End(0,.15,0,30).SquareCenter(tube.Spec)==null,
            "Only a complete square cut identifies the centre of the guide");
        var sides=new List<double>{50,50,30,30,44,44,24,24}.Select(w=>w*500).ToList();
        var corners=new List<(double,double)>();
        string? Identity(ProfileTubeEnd last,double volume=444*500e-9) =>
            ProfileTubeEnd.StraightKey(tube.Spec,new[]{flat,last},sides,corners,volume);
        Check(Identity(End(500,0,0,30))!=null && Identity(End(500,.01,0,30))==null &&
            Identity(End(500,0,0,30),443*500e-9)==null,"A mitre or a missing volume invalidates a straight profile");
        sides[0]-=1;
        Check(Identity(End(500,0,0,30))==null,"A machined wall cannot share a simple tube key");
        sides=new List<double>{38,38,18,18,38,38,18,18}.Select(w=>w*500).ToList();
        corners=Enumerable.Repeat((6d,Math.PI*6*250),4).Concat(Enumerable.Repeat((3d,Math.PI*3*250),4)).ToList();
        string? RoundedKey()=>ProfileTubeEnd.StraightKey(tube.Spec,new[]{End(0,0,0,30,true),End(500,0,0,30,true)},
            sides,corners,(444-(4-Math.PI)*27)*500e-9);
        Check(RoundedKey()!=null,"Full rounded profile with two plain ends");
        corners.Add((3,45));
        Check(RoundedKey()==null,"Additional cylindrical faces invalidate a straight profile");
        var broken=End(500,0,0,30);
        broken.Walls.RemoveAt(0);
        var partial=ProfileTubeEnd.Measure(tube.Spec,new[]{broken,End(0,.5,0,30)});
        Check(partial.Length==null && partial.Oblique,"One confirmed mitre needs a drawing even without a full length");
        Check(ProfileTubeEnd.Measure(tube.Spec,new[]{flat,broken}).Length==null &&
            ProfileTubeEnd.Measure(tube.Spec,new[]{flat,End(500)}).Length==null &&
            ProfileTubeEnd.Measure(tube.Spec,new[]{flat,End(500,0,0,30),End(10,0,0,30)}).Length==null &&
            ProfileTubeEnd.Measure(new ProductMaterial("Труба 50х30х4"),new[]{flat,End(500,0,0,30)}).Length==null &&
            StockChecks.LengthIssue(tube,null).Contains(StockChecks.UnverifiedLength),
            "An incomplete end, wrong wall, wrong section or ambiguous caps cannot confirm a length");
        u=new[]{1d,0,0}; v=new[]{0d,1,0}; axis=new[]{0d,0,1};
        var fork=End(0,0,0,30,true);
        ProfileTubeEnd Land(double z)=>new(Plane(axis,0,0,z),110);
        var tips=new[]{Land(540),Land(540),Land(486)};
        Check(fork.SplitLength(tube.Spec,(50,30,540),tips)==540 &&
            fork.SplitLength(tube.Spec,(50,30,542),tips)==null &&
            fork.SplitLength(tube.Spec,(50,40,540),tips)==null &&
            fork.SplitLength(tube.Spec,(50,30,540),tips.Skip(1).ToArray())==null &&
            End(0,.1,0,30).SplitLength(tube.Spec,(50,30,540),tips)==null,
            "A split end needs matching transverse extents and two lands at the opposite axial limit");
    }

    private static void CheckManufacturing(string folder)
    {
        CheckProfileTubeCuts();
        var axis=new[]{.6,.8,0};
        KompasAssembly.CylinderSkin SkinAt(double radius,double t,double length,int sign=1)=>
            new(radius,new[]{.6*t,.8*t,0},new[]{.6*sign,.8*sign,0},length);
        var shellPair=new[]{SkinAt(120,0,200),SkinAt(117,200,200,-1)};
        KompasAssembly.CylinderSkin Bore(double x,double y)=>new(8,new[]{x,y,117},new[]{0d,0,1},4);
        Check(KompasAssembly.PlainShell(shellPair,234,3) && !KompasAssembly.PlainShell(shellPair,234,4) &&
            shellPair[1].CrossDrilled(Bore(60,80)) && !shellPair[1].CrossDrilled(Bore(60,81)) &&
            !shellPair[1].CrossDrilled(Bore(3,4)) && !shellPair[1].CrossDrilled(SkinAt(10,0,100)),
            "Defer only a radial bore within both ends of the matched rolled shell");
        var walls=new List<KompasAssembly.CylinderSkin>{SkinAt(38,1,45.229),SkinAt(34.5,48,48,-1)};
        Check(KompasAssembly.AxialTubeLength(walls,76,3.5)==48,"Bevel on a tilted 48 mm tube");
        Check(KompasAssembly.AxialTubeLength(walls,76,3.5,fullWalls:true)==null,
            "A shortened local patch cannot establish the length of an unnamed slotted tube");
        var slot=new List<KompasAssembly.CylinderSkin>{SkinAt(38,0,310),SkinAt(34.5,310,310,-1)};
        Check(KompasAssembly.AxialTubeLength(slot,76,3.5,fullWalls:true)==310,
            "A longitudinal slot preserves the full span of both coaxial skins");
        slot.Add(SkinAt(38,410,310));
        Check(KompasAssembly.AxialTubeLength(slot,76,3.5,fullWalls:true)==null,
            "Extra disconnected cylinders invalidate a slotted tube");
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
            Check(ProductionItem.ModelIssues(sheet).Any(s=>s.Text.Contains("минимум Ø"+pair.Item2) && s.Level==IssueLevel.Error),"Undersize shell");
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
        Check(new ExportResult { PlateWarning=wrong }.CheckSheet(body).Single().Text==wrong, "Show discrepancy during background measurement");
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
            ProductionItem.ModelIssues(tube).Any(s=>s.Text.Contains("40х20")),"One verified profile across all outputs");
        var square=new ComponentRow { Kind=ComponentKind.Part, Sheet=true, ModelThickness=3,
            Material="Труба 30х30х3;Ст3", Quantity=2 };
        var solid=new ComponentRow { Kind=ComponentKind.Body, Material="Труба 40х20х3;Ст3" };
        double? Axial(double x,double y,double z,bool single=true) =>
            KompasAssembly.TubeProfile(square,solid,single,(x,y,z)).AxialMillimeters(x,y,z);
        Check(Axial(30,30,425.5)==425.5 && Axial(30,18,30)==18 && square.ConfirmedProfile==null &&
            square.ProfileIssue=="","A matching part section must determine the length despite conflicting body stock");
        Check(Axial(30,30,425.5,false)==null && Axial(32,38,425.5)==null,
            "Do not borrow the part profile for independent bodies or guess an unmatched axis");
        solid.Material="Труба";
        Check(Axial(425.5,30,30)==425.5,"An incomplete body material must not hide a matching part profile");
        solid.Material="Труба 40х20х3;Ст3";
        Check(Axial(40,20,210)==210 && square.ConfirmedProfile==solid.Material && square.ProfileIssue!="",
            "Keep the verified body profile when the part section does not fit");
        var sheetPart=new ComponentRow {Kind=ComponentKind.Part,Material="Лист 3;Ст3",Sheet=true};
        KompasAssembly.RequireSingleSheet(sheetPart,1);
        bool RejectPart(int count)
        {
            try { KompasAssembly.RequireSingleSheet(sheetPart,count); return false; }
            catch (UserInputException) { return true; }
        }
        Check(RejectPart(0) && RejectPart(2),"An individual DXF requires exactly one body");
        sheetPart.ApplyBillets(new[]{"Основание"},null);
        Check(RejectPart(1),"Do not cut an active billet as sheet stock");
        sheetPart.Material="Труба 20х2";
        Check(RejectPart(1),"No DXF for an individual pipe");
        CheckSavedSources();
        string scratch = Directory.CreateDirectory(Path.Combine(folder,"Повторная выгрузка")).FullName;
        try
        {
            CheckFileCollisions(scratch);
            CheckExportRecovery(scratch);
        }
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
        var single=new AssemblyComposition();
        single.Add(new ComponentRow { Kind=ComponentKind.Part, FileName=part, FileTime=DateTime.UtcNow });
        single.RecordSources(Files(part),true,true,false,false);
        Check(single.CanIgnoreAssemblyChanges && Blocked(single,true,part).Contains("детали") &&
            single.SourceChoiceText().Contains("part.m3d") && single.SourceChoiceText().Contains("сохранённая геометрия"),
            "Single-part export requires a decision when the source has unsaved changes");
        single.SetIgnoreAssemblyChanges(true);
        single.RequireSavedSources(true,Files(part));
        single.RecordSources(Files(part),true,true,false,false);
        Check(!single.IgnoringAssemblyChanges,"Refreshing a standalone part must clear prior consent");
        single.Product.FileName="";
        single.Product.FileTime=default;
        single.RecordSources(Files(),true,true,false,false);
        Check(!single.CanIgnoreAssemblyChanges && Blocked(single,true).Contains("сохраните деталь"),
            "An unsaved standalone M3D has no source for conversion");
        var clean=Read(false,false,false,@"C:\other\part.m3d");
        clean.RequireSavedSources(false,Files(@"C:\other\part.m3d"));
        Check(Blocked(clean,true).Contains("main.a3d") && Blocked(clean,false,part.ToUpperInvariant()).Contains("part.m3d"),
            "Live root and component changes stop output even for an unrelated selected row");
        var dirty=Read(true,true,true);
        Check(dirty.Product.SourceChanged && Blocked(dirty,false).Contains("при открытии") &&
            Blocked(Read(true,false,false),false).Contains("До чтения") &&
            Blocked(Read(false,true,false),false).Contains("во время чтения"),
            "Changed on open, before inspection or during inspection requires a new snapshot");
        Check(clean.SourceNotice.Length==0 && clean.SourceDetails.Length==0 && clean.ReadOnlyAtInspection,
            "Read-only access by itself must not require a rebuild");
        var prior=Read(true,true,false);
        Check(dirty.SourceDetails.Contains("при открытии") && dirty.SourceDetails.Contains("только для чтения") &&
            dirty.SourceDetails.Contains("копию всего комплекта") && dirty.SourceDetails.Contains("файлы подсборок") &&
            dirty.SourceDetails.Contains("перестройте головную сборку") && dirty.SourceDetails.Contains("Открыть документ") &&
            prior.SourceDetails.StartsWith("До чтения") && !prior.SourceDetails.Contains("изменения в сборке при открытии"),
            "Separate a recalculation on open from an already changed read-only editor");
        try { dirty.ConfirmDiskRead(); throw new Exception("Changed disk assembly accepted"); }
        catch (AssemblySourceException ex)
        {
            Check(!dirty.FromDisk && ex.Message.Contains(dirty.SourceDetails),
                "A repeat disk read must keep the block and explain the recovery steps");
        }
        var writable=Read(false,false,false);
        writable.RecordSources(Files(),true,true,false,false);
        Check(Blocked(writable,false).Contains("сохраните или отмените") && !writable.SourceDetails.Contains("перестройте"),
            "An edited document needs a decision about pending changes");
        writable.RecordSources(Files(),true,true,true,false);
        Check(writable.SourceDetails.Contains("перестройте") && !writable.ReadOnlyAtInspection,
            "An assembly opened for writing can also be recalculated on open");
        writable.RecordSources(Files(),false,false,true,true);
        writable.RequireSavedSources(false,Files());
        Check(!writable.Product.SourceChanged && writable.SourceDetails.Length==0 && writable.SourceNotice.Length==0,
            "A new clean inspection must not show stale advice");
        Console.WriteLine("PASS: recalculation on open, recovery guidance and unchanged saved-source guard.");
        var branchDirty=Read(false,false,false,sub);
        var filtered=branchDirty.ExceptBranches(new[]{branchDirty.Rows[1].Key});
        Check(branchDirty.Rows[1].SourceChanged && Blocked(filtered,false).Contains("inner.a3d"),
            "Hiding a branch cannot reset the source guard");
        bool RejectDisk(AssemblyComposition snapshot)
        {
            try { snapshot.ConfirmDiskRead(); return false; }
            catch (AssemblySourceException) { return !snapshot.FromDisk; }
        }
        Check(filtered.SavedVersionNotice().Contains("inner.a3d") && RejectDisk(dirty) && RejectDisk(branchDirty) &&
            RejectDisk(clean),"Saved session refuses changes and unavailable files, including hidden branches");
        const string inside=sub+"|>Вставка.m3d";
        AssemblyComposition Embedded(string key=inside,string section="Материалы",bool incomplete=false)
        {
            var tree=Read(false,false,true);
            foreach(var row in tree.Rows) row.FileTime=DateTime.UtcNow;
            var branch=tree.Root.Children.Single();
            ComponentRow Insert() => new() { Kind=ComponentKind.Part, FileName=key, SectionName=section };
            tree.Add(Insert(),branch);
            var repeated=Insert();
            repeated.PartiallyLoaded=incomplete;
            tree.Add(repeated,branch);
            tree.RecordSources(Files(),false,false,true,true);
            return tree;
        }
        var embedded=Embedded();
        embedded.ConfirmDiskRead();
        Check(embedded.FromDisk && embedded.Rows.Last().Quantity==2 && embedded.Rows.Last().FileTime==default &&
            Blocked(embedded,false,sub).Contains("inner.a3d") &&
            Blocked(embedded.ExceptBranches(new[]{embedded.Rows[1].Key}),false,sub).Contains("inner.a3d"),
            "Local material uses its actual A3D owner, even if the branch is hidden");
        var unstamped=Embedded();
        unstamped.Rows[1].FileTime=default;
        var missing=Embedded();
        missing.Rows.Last().MissingLink=true;
        Check(RejectDisk(unstamped) && RejectDisk(missing) && RejectDisk(Embedded(incomplete:true)) &&
            RejectDisk(Embedded(part)) && RejectDisk(Embedded(root+"|>Вставка.m3d")) &&
            RejectDisk(Embedded(section:"Детали")),
            "Only fully loaded embedded material in its own stamped assembly may omit a file stamp");
        foreach(var item in clean.Rows) item.FileTime=DateTime.UtcNow;
        clean.ConfirmDiskRead();
        Check(clean.FromDisk && Blocked(clean,true).Contains("main.a3d") && Blocked(clean,false,part).Contains("part.m3d"),
            "Saved mode still checks the live state of its own session");
        var stale=Blocked(Read(false,false,false,part),false);
        Check(stale.Contains("part.m3d") && stale.Contains("При чтении") && stale.Contains("Обновить состав"),
            "Closing an edited part without refreshing cannot validate an old snapshot");
        Console.WriteLine("PASS: saved-source guard for assemblies, filtered branches and parts.");

        var allowed=Read(true,true,true,root.ToUpperInvariant());
        var selection=allowed.ExceptBranches(new[]{allowed.Rows[1].Key});
        Check(allowed.CanIgnoreAssemblyChanges && !clean.CanIgnoreAssemblyChanges &&
            branchDirty.CanIgnoreAssemblyChanges && Read(true,true,false,part).CanIgnoreAssemblyChanges,
            "A live reading can include changed assemblies and parts. Disk mode stays strict");
        selection.SetIgnoreAssemblyChanges(true);
        selection.RequireSavedSources(true,Files(root.ToUpperInvariant()));
        Check(allowed.IgnoringAssemblyChanges && allowed.Product.SourceChanged && allowed.SourceNotice.Length>0 &&
            RejectDisk(allowed) && Blocked(selection,true,sub).Contains("inner.a3d") &&
            Blocked(selection,true,root,part).Contains("part.m3d") && Blocked(selection,false).Contains("Обновите"),
            "Consent does not clear diagnostics or bypass changed dependencies, even in omitted branches");
        Check(!Read(true,true,true,root).IgnoringAssemblyChanges,"Consent must not follow another read of the same file");
        allowed.SetIgnoreAssemblyChanges(false);
        Check(Blocked(selection,true,root)==allowed.SourceNotice,"Removing consent must restore the block immediately");
        allowed.SetIgnoreAssemblyChanges(true);
        allowed.RecordSources(Files(root),true,true,false,false);
        Check(!allowed.IgnoringAssemblyChanges && Blocked(allowed,true,root)==allowed.SourceNotice,
            "A new inspection resets consent");
        Console.WriteLine("PASS: explicit assembly change override, refresh, filtered components and saved-mode isolation.");

        filtered.SetIgnoreAssemblyChanges(true);
        filtered.RequireSavedSources(false,Files(sub));
        Check(branchDirty.Rows[1].ChangeApproved && !branchDirty.Product.ChangeApproved &&
            Blocked(filtered,false,sub,part).Contains("part.m3d") && Blocked(filtered,false).Contains("inner.a3d") &&
            Blocked(filtered,true,sub).Contains("Обновите") && RejectDisk(branchDirty),
            "Only the listed subassembly is approved, including when its branch is hidden");
        var partDirty=Read(false,false,false,part.ToUpperInvariant());
        var tube=partDirty.Rows[2];
        tube.Material="Труба 33,7х3";
        tube.TubeLengthMm=400;
        tube.Amount=new MaterialAmount(.001,.0001,7900);
        var stock=tube.ForBranch(1);
        BlankReportRow Line()=>new(new ProductionItem(stock));
        Check(Blocked(partDirty,false,part).Contains("part.m3d") && Line().LengthMm==null,
            "A changed detail must first be approved, including its stock row");
        partDirty.SetIgnoreAssemblyChanges(true);
        partDirty.RequireSavedSources(false,Files(part,@"C:\test\elsewhere.m3d"));
        Check(stock.ChangeApproved && Line().LengthMm==400 && Line().MassKg>0,
            "Approved part measurements must reach the blank report");
        partDirty.SetIgnoreAssemblyChanges(false);
        Check(!stock.ChangeApproved && Line().LengthMm==null,"Revocation must reach existing stock rows");
        var mixed=Read(true,true,false,root,sub,part,@"C:\test\other.m3d");
        string warning=mixed.SourceChoiceText();
        Check(warning.Contains("main.a3d") && warning.Contains("inner.a3d") && warning.Contains("part.m3d") &&
            !warning.Contains("other.m3d") && warning.Contains("геометрия с диска"),"Warn about affected files only");
        mixed.SetIgnoreAssemblyChanges(true);
        mixed.RequireSavedSources(true,Files(root,sub,part));
        Check(mixed.Rows.All(r=>r.ChangeApproved) && Blocked(mixed,true,root,part).Contains("inner.a3d"),
            "Every affected model needs a matching current state");
        try { mixed.CheckCurrent(Read(true,true,false,root,sub)); throw new Exception("Accepted a different set of files"); }
        catch (AssemblySourceException) { }
        Console.WriteLine("PASS: targeted consent for subassemblies and parts, stock report, cancellation and new edits.");
    }

    private static void CheckFileCollisions(string dir)
    {
        var part=new ComponentRow { Kind=ComponentKind.Part, Material="Лист 2;Ст3", Sheet=true, Marking="А.007", Name="Полка" };
        ExportChoice Choice()=>new(part,false,true,ExportOptions.DebugFragment);
        var a=Choice();var b=Choice();
        var job=new ProductionOptions();
        ExportTargets Targets(bool copy)=>new(new[]{a,b},dir,job,copy);
        var naming=new ProductionOptions {Levels=new[]{1,2,4},Naming=new ExportNaming("{обозначение} - {наименование} - {количество} шт",0)};
        var tube=new ComponentRow {Kind=ComponentKind.Part,Material="Труба 30х30х2,5;Ст3"};
        Check(naming.Folder(dir,tube)==Path.Combine(dir,"IGES","Ст3","2,5 мм") &&
            naming.Folder(dir,part)==Path.Combine(dir,"DXF","Ст3","2 мм") &&
            naming.Naming.Stem(part)=="А.007 - Полка - "+part.Quantity+" шт","Sheet and wall thickness, name fields");
        tube.Material="Труба 57х3,5;Ст3";
        Check(ExportNaming.Thickness(tube)=="3,5","Round tube wall");
        foreach(var pattern in new[]{@"..\{марка}","{файл}","{марка}{","constant"})
        {
            bool rejected=false;
            try { _=new ExportNaming(pattern,0); } catch(UserInputException){rejected=true;}
            Check(rejected,"Invalid file pattern "+pattern);
        }
        naming.Naming=new ExportNaming("{наименование} {количество} шт",16);
        part.Name=new string('Я',42);
        var shortNames=new ExportTargets(new[]{a,b},dir,naming,false);
        Check(Path.GetFileName(shortNames[a].Stem).Length==16 && Path.GetFileName(shortNames[b].Stem).Length==16 &&
            shortNames[b].Stem.EndsWith(" (1)") && shortNames[a].Stem!=shortNames[b].Stem,"Reserve names after shortening");
        part.Name="Полка";
        var initial=Targets(false)[a];
        var stem=initial.Stem;
        var seeded=new ExportResult();
        initial.Publish(seeded,default,path=>
        {
            ExportFiles.Write(seeded,path+".dxf",temp=>File.WriteAllText(temp,"first"));
            ExportFiles.Write(seeded,path+".frw",temp=>File.WriteAllText(temp,"second"));
        });
        var overwrite=Targets(false);
        // A copy made in a different session must not change the receipt under test.
        var copies=new ExportTargets(new[]{a,b},dir,new ProductionOptions(),true);
        using (var dialog=ProductionDialog.ExistingFiles(dir,overwrite.Existing))
        {
            dialog.Opacity=0;
            dialog.Show();
            var buttons=Descendants(dialog).OfType<CommandButton>().Where(b=>b.DialogResult!=System.Windows.Forms.DialogResult.None).ToArray();
            Check(buttons.Length==3 && buttons.All(b=>b.Visible && b.Parent!.ClientRectangle.Contains(b.Bounds)) && buttons.All(b=>b.Width>=b.GetPreferredSize(System.Drawing.Size.Empty).Width) &&
                buttons.Select(b=>b.DialogResult).Distinct().Count()==3, "All conflict choices fit at current DPI");
            Check(dialog.CancelButton != null && dialog.CancelButton == dialog.AcceptButton &&
                dialog.CancelButton.DialogResult == System.Windows.Forms.DialogResult.Cancel, "Safe default on conflict");
        }
        Check(overwrite.Existing.Count==2 && copies.Existing.Count==0 && copies[a].Stem==stem+" (1)" &&
            copies[b].Stem==stem+" (2)" && overwrite[b].Stem==stem+" (1)","Conflicts and same-batch reservations");
        ExportResult? last=null;
        ExportResult Write(ExportTargets.Target target,bool fail=false,Action? verify=null)
        {
            var result=last=new ExportResult();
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
        var host = new AssemblyReadinessHost { File = Path.Combine(dir,"main.a3d") };
        using var doc = ComDispatch.FromRuntimeObject(host);
        var assembly = new AssemblyComposition { Reference = host.Document };
        assembly.Add(new ComponentRow { Kind=ComponentKind.Product, FileName=host.File });
        KompasAssembly.RequireAssemblyMode(doc,doc,output:assembly);
        try
        {
            Write(overwrite[a],verify:()=>
            {
                host.Editing=true;
                KompasAssembly.RequireAssemblyMode(doc,doc,output:assembly);
            });
            throw new Exception("A component edit started during conversion was ignored");
        }
        catch (AssemblySourceException ex) when (ex.Message.Contains("редактирование компонента")) { }
        Check(File.ReadAllText(stem+".dxf")=="first" && File.ReadAllText(stem+".frw")=="second" &&
            Directory.GetFiles(dir).Length==2,"An edit during conversion must stop publication and leave no temporary files");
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
        IOException? conflict=null;
        try { Write(overwrite[a]); } catch (IOException ex) { conflict=ex; }
        string detail=last?.Details+" "+conflict;
        Check(conflict!=null && conflict.Message.Contains(stem+".frw"),"Expected FRW conflict after conversion. "+detail);
        Check(File.ReadAllText(stem+".dxf")=="first","DXF changed despite FRW conflict. "+detail);
        Check(File.ReadAllText(stem+".frw")=="changed by someone else","Concurrent FRW edit lost. "+detail);
        Check(Directory.GetFiles(dir).Length==4 && last!.Files.Count==0 && last.Errors.Count==0,
            "Failed preflight left staging, a backup or a reported output. "+detail);
        try { Targets(false); throw new Exception("A changed receipt must block replacement"); }
        catch (IOException) { }
        File.WriteAllText(stem+".frw","second");
        Check(Write(Targets(false)[a]).Files.Count==2 && File.ReadAllText(stem+".frw")=="new frw" &&
            File.ReadAllText(stem+".dxf")=="new dxf" && Directory.GetFiles(dir).Length==4,"Atomic replacement and cleanup");
        var cancel=Targets(false);
        var cancelled=new CancellationToken(true);
        try { cancel[a].Publish(new ExportResult(),cancelled,_=>{}); throw new Exception("Missing cancellation"); }
        catch (OperationCanceledException) { }
        Check(Directory.GetFiles(dir).Length==4,"Cancellation leaves no temporary files");
    }
}
