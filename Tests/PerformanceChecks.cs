using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckIgesHeader(string staged,string[] body)
    {
        var ansi=System.Text.Encoding.GetEncoding(1251);
        string Field(string text) => ansi.GetByteCount(text)+"H"+text+",";
        string Line(string payload,char section,int number) => payload.PadRight(72)+section+number.ToString().PadLeft(7);
        byte[] Sample(string global,string eol)
        {
            int rows=(global.Length+71)/72;
            string chunks=global.PadRight(rows*72);
            var records=new[] { Line("Проверка",'S',1) }
                .Concat(Enumerable.Range(0,rows).Select(i=>Line(chunks.Substring(i*72,72),'G',i+1)))
                .Concat(body.Skip(2).Take(3))
                .Concat(new[] { Line("S      1G"+rows.ToString().PadLeft(7)+"D      2P      1",'T',1) });
            return ansi.GetBytes(string.Join(eol,records)+eol);
        }
        for (int n=0;n<72;n++)
        {
            string file="stage.igs";
            string folder=n%2==0 ? @"C:\Каталог, с пробелами;\Папка\" : @"\\server\share\folder\";
            folder+=new string('x',n+70)+"/";
            string eol=n%3==0 ? "\r\n" : "\n";
            string prefix=(n%4==0 ? ",," : "1H,,1H;,")+Field("Деталь,;H"+new string('x',n));
            string suffix="0H,3H1.0,32,38,6,308,15,2Hмм;";
            byte[] expected=Sample(prefix+Field(file.PadRight(file.Length+folder.Length))+suffix,eol);
            File.WriteAllBytes(staged,Sample(prefix+Field(folder+file)+suffix,eol));
            IgesFile.Prepare(staged);
            ExportFiles.CheckIges(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(expected),"Only the temporary path changes in IGES");
            IgesFile.Prepare(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(expected),"IGES header already has a bare file name");
        }

        // C3D marks the creation date with a negative year, but records the
        // same clock reading and a valid day in the model time stamp.
        string Head(string product,string name) => "1H,,1H;,"+Field(product)+Field(name)+
            "0H,3H1.0,32,38,6,308,15,7Ha,;bHcD,1,2,2HMM,1000,1,";
        const string details="1E-6,50000,6HИмя,;H,5Hа;б,в,0,0,";
        const string clean="1E-6,50000,        ,5Hа;б,в,0,0,";
        const string wrong="16H-17741130:235958,";
        for (int offset=0;offset<72;offset++)
        {
            string product="Изделие,;H"+new string('z',offset);
            string dir=offset%2==0 ? @"C:\Локально,;\" : "";
            string file="stage.igs";
            string eol=offset%3==0 ? "\n" : "\r\n";
            string end=offset%5==0 ? ",6Ha;b,cD;" : ";";
            string raw=Head(product,dir+file)+wrong+details+"13H240229:235958"+end;
            string expected=Head(product,file.PadRight(dir.Length+file.Length))+
                "13H240229.235958,   "+clean+"13H240229.235958"+end;
            File.WriteAllBytes(staged,Sample(raw,eol));
            IgesFile.Prepare(staged);
            ExportFiles.CheckIges(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(Sample(expected,eol)),
                "Clear author and recover IGES dates, retaining geometry, units, product and organization");
            IgesFile.Prepare(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(Sample(expected,eol)),"IGES dates are stable on repeat");
        }

        foreach (var sample in new[]
        {
            (Model: "240229:235958", Created: "240229.235959"),
            (Model: "240229:125959", Created: "240229.130000"),
            (Model: "240228:235959", Created: "240229.000000"),
            (Model: "240229:235959", Created: "240301.000000"),
            (Model: "241231:235959", Created: "250101.000000")
        })
        {
            string header=Head("Дата,;H","stage.igs");
            string raw=header+"16H-17741130:"+sample.Created.Substring(7)+","+details+"13H"+sample.Model+";";
            string expected=header+"13H"+sample.Created+",   "+clean+"13H"+sample.Model.Replace(':','.')+";";
            File.WriteAllBytes(staged,Sample(raw,"\r\n"));
            IgesFile.Prepare(staged);
            ExportFiles.CheckIges(staged);
            IgesFile.Prepare(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(Sample(expected,"\r\n")),
                "The IGES file stamp can follow the model stamp by one second across midnight");
        }

        string correct="13H240229:235958;";
        foreach (string dates in new[]
        {
            wrong+details+"13H230229:235958;", wrong+details+"13H240229:235959;",
            wrong+details+"13H240229:235956;", "16H-17741130:000000,"+details+correct,
            "16H-17741130:240000,"+details+"13H240229:235959;",
            wrong+details+"13H240229.235958;", wrong+details+"13H240229:23595;",
            wrong+details+"13H240229:235958!", wrong+details+";", wrong+"1E-6;",
            "16H-17750101:235958,"+details+correct, "15H20240229.235958,"+details+correct,
            "13H240229.235958,"+details+"13H240229.235958;",
            "16H-17741130:265958,"+details+"13H240229:265958;"
        })
        {
            string prefix=Head(wrong+details+correct,"name.igs");
            byte[] original=Sample(prefix+dates,"\n");
            File.WriteAllBytes(staged,original);
            IgesFile.Prepare(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(Sample(prefix+dates.Replace(details,clean),"\n")),
                "Clear only the author even when the converter dates cannot be recovered");
        }

        // Vary the byte position of the author across all record columns.
        // The same text inside another counted property must survive.
        for (int offset=0;offset<72;offset++)
        {
            string author="Автор,;H"+new string('я',83);
            string token=Field(author).TrimEnd(',');
            string prefix=Head(author+new string('x',offset),"stage.igs");
            if (offset%2==0) prefix=",,"+prefix.Substring(8);
            prefix+=(offset%3==0 ? "" : "15H20240229.235958")+",1E-6,50000, ";
            string tail=offset%5==0 ? ";" : ", "+Field(author)+"0,0,13H240229.235958;";
            string eol=offset%2==0 ? "\r\n" : "\n";
            byte[] expected=Sample(prefix+new string(' ',token.Length)+tail,eol);
            File.WriteAllBytes(staged,Sample(prefix+token+tail,eol));
            ExportFiles.CheckIges(staged);
            IgesFile.Prepare(staged);
            IgesFile.Prepare(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(expected),
                "Remove a multi-record author without shifting record boundaries or altering other properties");
        }

        byte[] held=File.ReadAllBytes(staged);
        using (var reader=new FileStream(staged,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            bool blocked=false;
            try { IgesFile.Prepare(staged); }
            catch (IOException ex) { blocked=ex.Message.Contains("IGES"); }
            Check(blocked && File.ReadAllBytes(staged).SequenceEqual(held),"Busy IGES stays intact");
        }

        foreach (string bad in new[] { "", "1H,,1H;,0H,0H,", "1H,,1H;,99999999999Hshort,",
            "1H,,1H;,1Ha,7Hbad,", @"1H,,1H;,1Ha,3HC:\,", "1H,,1H;,1Ha,4Htest!",
            Head("Test","stage.igs")+wrong+"1E-6,50000,9999999999999Htest,5Hа;б,в,0,0,"+correct,
            Head("Test","stage.igs")+"13H240229.235958,1E-6,50000,3Htest,0H,0,0;" })
        {
            byte[] before=Sample(bad,"\r\n");
            File.WriteAllBytes(staged,before);
            bool rejected=false;
            try { IgesFile.Prepare(staged); }
            catch (InvalidDataException) { rejected=true; }
            Check(rejected && File.ReadAllBytes(staged).SequenceEqual(before),"Unrecognized IGES header stays untouched");
        }
    }

    private static void CheckIgesBoundaries(string staged)
    {
        string Field(int n) => n.ToString().PadLeft(8);
        string Row(string s, char kind, int n) => s.PadRight(72)+kind+n.ToString().PadLeft(7);
        string Sample(string entity, string eol, int surface=120, int owner=142, bool extra=false)
        {
            var types=new[] { surface,102,102,owner };
            var rows=new System.Collections.Generic.List<string>
            {
                Row("",'S',1), Row(",,1Hp,8Htest.igs,1;",'G',1)
            };
            for (int i=0; i<types.Length; i++)
            {
                rows.Add(Row(Field(types[i])+Field(i+1),'D',i*2+1));
                rows.Add(Row(Field(types[i])+Field(0)+Field(0)+Field(extra && i==3 ? 2 : 1),'D',i*2+2));
            }
            string Parameter(string value,int id,int n) => Row(value.PadRight(64)+Field(id),'P',n);
            rows.Add(Parameter(surface+",1;",1,1));
            rows.Add(Parameter("102,0;",3,2));
            rows.Add(Parameter("102,0;",5,3));
            if (extra) rows.Add(Parameter(owner+",0,",7,4));
            rows.Add(Parameter(entity,7,extra ? 5 : 4));
            rows.Add(Row("S      1G      1D      8P      "+(extra ? 5 : 4),'T',1));
            return string.Join(eol,rows);
        }
        void Expect(string input, string expected)
        {
            var encoding=System.Text.Encoding.ASCII;
            File.WriteAllText(staged,input,encoding);
            ExportFiles.CheckIges(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(encoding.GetBytes(input)),"IGES inspection must be read-only");
            IgesFile.Prepare(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(encoding.GetBytes(expected)),"Only the dual curve preference may change");
            IgesFile.Prepare(staged);
            Check(File.ReadAllBytes(staged).SequenceEqual(encoding.GetBytes(expected)),"Cached IGES is stable");
        }

        const string dual="142,0,1,3,5,1;", neutral="142,0,1,3,5,3;";
        foreach (string eol in new[] { "\n","\r\n" })
        {
            Expect(Sample(dual,eol),Sample(neutral,eol));
            Expect(Sample(dual,eol,128)+eol,Sample(neutral,eol,128)+eol);
            foreach (string item in new[] { "142,0,1,3,5,2;", "142,0,1,3,5,0;", "142,0,1,3,0,1;",
                "142,0,1,0,5,1;", "142,0,1,3,3,1;", "142,0,1,3,03,1;", "142,0,1,3,9,1;",
                "142,0,1,3,4,1;", "142,0,1,3,1,1;", "142,0,3,1,5,1;", "142,0,1,3,5,1,1;" })
            {
                string original=Sample(item,eol);
                Expect(original,original);
            }
            foreach (string original in new[] { Sample(dual,eol,owner:102),Sample(dual,eol,extra:true),
                Sample(dual,eol,owner:126,extra:true), Sample(dual,eol,surface:144) })
                Expect(original,original);
        }
        string truncated=Sample(dual,"\n");
        truncated=truncated.Substring(0,truncated.Length-1);
        File.WriteAllText(staged,truncated,System.Text.Encoding.ASCII);
        bool blocked=false;
        try { IgesFile.Prepare(staged); }
        catch (InvalidDataException) { blocked=true; }
        Check(blocked && File.ReadAllText(staged)==truncated,"Validate the trailer before editing curve preferences");
    }

    private static void CheckTubeVariants(ComponentRow example)
    {
        int? Lookup(int parent,params (int Parent,bool Variant,string Name,bool Same)[] entries) =>
            KompasAssembly.TubeBlankIndex(parent,entries.Length,i=>
            {
                var entry=entries[i];
                return (entry.Variant,entry.Parent==parent || i==parent,entry.Name,entry.Same);
            });
        var root=(-1,false,"",true);
        var sibling=(0,false,"",true);
        var first=(0,true,"Развёртка",true);
        var second=(2,true,"  РАЗВЕРТКА  ",true);
        Check(Lookup(0,root,first,sibling,second)==1 && Lookup(2,root,first,sibling,second)==3 &&
            Lookup(3,root,first,sibling,second)==3,"Resolve the flat variant of this occurrence only");
        Check(Lookup(2,root,first,sibling,(2,true,"Развёртка старая",true))==null &&
            Lookup(0,root,(0,false,"Развёртка",true))==null &&
            Lookup(2,root,first,sibling,(2,true,"Обработка",true))==null,
            "A name fragment, sibling or regular execution cannot supply a tube blank");
        bool Fails(Func<int?> run)
        {
            try { run();return false; }
            catch (UserInputException) { return true; }
        }
        Check(Fails(()=>Lookup(0,root,first,(0,true,"развертка",true))) &&
            Fails(()=>Lookup(0,root,(0,true,"Развёртка",false))) && Fails(()=>Lookup(2,root)),
            "Reject ambiguous, mismatched or missing tube executions");

        AssemblyVersion CaptureBlank(double mm,string straightShape,string modelShape="bent",int index=1)
        {
            var assembly=new AssemblyComposition();
            var product=assembly.Add(new ComponentRow { Kind=ComponentKind.Product,Name="Стенд" });
            assembly.Add(new ComponentRow { Kind=ComponentKind.Part,Material="Труба 30х30х2;Ст20",
                FileName="VAR-01.m3d",Marking="ТСТ.01",Name="Скоба",Sheet=true,HasBends=true,
                TubeLengthMm=mm,TubeBlank=(index,mm) },product);
            return AssemblyVersion.Capture(assembly,_=>modelShape,new Dictionary<ComponentRow,ExportOptions>(),_=>straightShape);
        }
        var baseline=CaptureBlank(400,"plain");
        var lengthChange=CaptureBlank(700,"plain").Compare(baseline).Single();
        Check(lengthChange.Type==AssemblyVersion.Kind.Geometry && lengthChange.Details.Contains("400 → 700") &&
            CaptureBlank(400,"hole").Compare(baseline).Single().Type==AssemblyVersion.Kind.Geometry &&
            CaptureBlank(400,"plain",index:2).Compare(baseline).Count==1 &&
            CaptureBlank(400,"plain").Compare(baseline).Count==0,
            "Compare the straight tube variant independently of the folded body");
        var old=baseline.Items.Single(x=>x.BlankIndex!=null);
        old.BlankIndex=null;old.BlankGeometry=null;old.BlankLength=null;
        Check(CaptureBlank(400,"plain").Compare(baseline).Single().Type==AssemblyVersion.Kind.Unknown,
            "A snapshot without straight variant data cannot confirm identical geometry");
        var direct=CaptureBlank(400,"plain");
        var tube=direct.Items.Single(x=>x.BlankIndex!=null);
        tube.BlankIndex=null;tube.BlankLength=null;tube.BlankGeometry="direct";
        Check(direct.Compare(baseline).Single().Type==AssemblyVersion.Kind.Unknown &&
            direct.Compare(direct).Count==0 &&
            direct.Compare(CaptureBlank(400,"plain")).Single().Type==AssemblyVersion.Kind.Geometry &&
            CaptureBlank(400,"").Compare(CaptureBlank(400,"plain")).Single().Type==AssemblyVersion.Kind.Unknown,
            "Distinguish legacy, direct and unreadable blanks");
        void CheckPair(int mm,string shape,bool blocked,bool directExport=false,bool noSource=false)
        {
            var a=new ProductionItem(CaptureBlank(400,"plain").Items.Single(x=>x.BlankIndex!=null).Current!)
                { Geometry="bent" };
            var b=new ProductionItem(CaptureBlank(mm,shape,index:2).Items.Single(x=>x.BlankIndex!=null).Current!)
                { Geometry=noSource ? "" : "bent" };
            if (directExport) b.Row.TubeBlank=null;
            ProductionBatch.CheckGeometryConflicts(new[] { a,b },i=>
                i.VerifiedBlank=i==a ? "plain" : directExport ? null : shape);
            Check((a.Row.GeometryConflict.Length>0)==blocked && (b.Row.GeometryConflict.Length>0)==blocked,
                "Duplicate tube numbers must be checked against the exported straight variant");
        }
        CheckPair(400,"plain",false);
        CheckPair(700,"plain",true);
        CheckPair(400,"hole",true);
        CheckPair(400,"",true);
        CheckPair(400,"plain",true,directExport:true);
        CheckPair(400,"plain",true,noSource:true);
        var source=example.ForBranch(1);
        source.Material="Труба 30х30х2;Ст20";
        source.Sheet=source.HasBends=true;
        source.TubeBlank=(1,1250.5);
        var next=source.ForBranch(1);
        next.TubeBlank=null;
        var prior=new AssemblyComposition { Reference=23 };
        var live=new AssemblyComposition { Reference=23 };
        prior.Add(source);
        live.Add(next);
        prior.Inspections.Clean=live.Inspections.Clean=true;
        Check(source.CheckTubeBlank && live.PreviousTubeBlank(next,prior)==source.TubeBlank &&
            AssemblyGeometryCache.Key(next)!=AssemblyGeometryCache.Key(source),
            "Only fresh matching inspections can reuse a variant length");
        next.ModelThickness=99;
        Check(live.PreviousTubeBlank(next,prior)==null,"Reject changed thickness");
        next.ModelThickness=source.ModelThickness;
        next.SourceDigest="different";
        Check(live.PreviousTubeBlank(next,prior)==null,"Reject changed variant source");
        source.AssemblyMachining=true;
        source.Occurrence=new PartOccurrence(source.Marking,false,true);
        Check(!KompasAssembly.CanExportSavedIges(new ExportChoice(source,true,false),true),
            "A tube with a flat variant must use a private model");
    }

    private static void CheckAssemblyReuse(string dir,ComponentRow original)
    {
        var row=original.ForBranch(1);
        var other=row.ForBranch(1);
        other.PartPath=row.PartPath.ToArray();
        var data=new AssemblyComposition { Reference=10 };
        var live=new AssemblyComposition { Reference=10 };
        data.Add(row);
        live.Add(other);
        data.Inspections.Clean=live.Inspections.Clean=true;
        bool Valid() => data.VerifiedSource(row,live);
        Check(Valid(),"Clean identical occurrence");
        var plate=new ComponentRow { Kind=ComponentKind.Body,SectionName="Детали",Name="Пластина",
            Material="Лист 2;Ст3",FileName="Model.a3d",BodyId=3,PartReference=5,SourceDigest="shape",
            Rectangle=true,Plate=PlateBlank.Parse("120 x 80 S=2"),ModelThickness=2,
            Amount=new MaterialAmount(.15,.0000192,7850) };
        var body=plate.ForBranch(1);
        var tree=new AssemblyComposition { Reference=11 };
        var current=new AssemblyComposition { Reference=11 };
        tree.Add(plate);current.Add(body);
        tree.Inspections.Clean=current.Inspections.Clean=true;
        ExportResult? RectangleReport()=>tree.ReportRectangle(plate,current,ExportOptions.None);
        Check(RectangleReport()?.Preview is { Closed:true } outline && FlatArea.Measure(outline) is double squareMetres && Math.Abs(squareMetres-.0096)<1e-10 &&
            tree.ReportRectangle(plate,current,ExportOptions.Mark)==null,"Only a measured plain rectangle can skip reopening the assembly");
        body.Rectangle=false;
        Check(RectangleReport()==null,"Unverified outline");
        body.Rectangle=true;body.SourceDigest="updated";
        Check(RectangleReport()==null,"Stale plate");
        body.SourceDigest=plate.SourceDigest;body.Plate=PlateBlank.Parse("121 x 80 S=2");
        Check(RectangleReport()==null,"Different plate dimensions");
        live.Reference++; Check(!Valid(),"Different assembly"); live.Reference--;
        other.PartPath[1]++; Check(!Valid(),"Changed occurrence"); other.PartPath[1]--;
        other.PartReference++; Check(!Valid(),"New reference"); other.PartReference--;
        other.BodyId++; Check(!Valid(),"Different body"); other.BodyId--;
        other.FileTime=other.FileTime.AddSeconds(1); Check(!Valid(),"Changed source"); other.FileTime=row.FileTime;
        other.SourceDigest=null; Check(!Valid(),"Unverifiable source");
        other.SourceDigest="different"; Check(!Valid(),"Changed contents"); other.SourceDigest=row.SourceDigest;
        other.SourceChanged=true; Check(!Valid(),"Unsaved part"); other.SourceChanged=false;
        other.Stamp++; Check(!Valid(),"Feature change"); other.Stamp--;
        live.Inspections.Clean=false; Check(!Valid(),"Dirty assembly"); live.Inspections.Clean=true;
        Check(Valid(),"Unchanged inputs still usable");
        data.Geometry.Remember(row,"signature");
        Check(data.Geometry.Signature(row)=="signature" && live.Geometry.Signature(row)==null,"Session scope");
        row.Embodiment++; Check(data.Geometry.Signature(row)==null,"Signature for different embodiment"); row.Embodiment--;
        row.PartPath[0]++; Check(data.Geometry.Signature(row)==null,"Signature for different occurrence"); row.PartPath[0]--;
        Check(SheetGeometryCache.Flags(ExportOptions.MaxThickness)!=SheetGeometryCache.Flags(ExportOptions.None) &&
            SheetGeometryCache.Flags(ExportOptions.RemoveChamfers)!=SheetGeometryCache.Flags(ExportOptions.None),
            "Blank preparation must not reuse the original contour");

        CheckTubeVariants(row);
        var pipe=row.ForBranch(1);
        pipe.Sheet=false;
        pipe.Material="Труба 42х7;08Х18Н10";
        pipe.TubeFeatures=(1,1);
        string ordinaryKey = AssemblyGeometryCache.Key(pipe);
        Check(!pipe.NeedsIgesTopology, "Ordinary tubes keep the surface transfer");
        var folded = pipe.ForBranch(1);
        folded.Sheet=true;
        folded.HasBends=false;
        Check(!folded.NeedsIgesTopology, "A flat sheet alone does not require topology");
        string flatKey = AssemblyGeometryCache.Key(folded);
        folded.HasBends=true;
        Check(folded.NeedsIgesTopology && flatKey!=AssemblyGeometryCache.Key(folded) &&
            ordinaryKey!=AssemblyGeometryCache.Key(folded), "Bent tube seams require a separate solid IGES cache entry");
        folded.Kind=ComponentKind.Body;
        Check(!folded.NeedsIgesTopology, "Selected assembly bodies stay isolated");
        bool Plain(ExportOptions opts=0) => AssemblyGeometryCache.PlainTube(new ExportChoice(pipe,true,false,opts));
        Check(Plain() && !Plain(ExportOptions.Tube) && !Plain(ExportOptions.RemoveChamfers) &&
            !Plain(ExportOptions.RemoveThreads),"Only unmodified tubes can reuse IGES");
        pipe.Kind=ComponentKind.Body; Check(!Plain(),"Assembly bodies need fresh verification"); pipe.Kind=ComponentKind.Part;
        var saved = pipe.ForBranch(1);
        saved.AssemblyMachining = true;
        saved.Occurrence = new PartOccurrence(saved.Marking, false, true);
        bool Direct(ExportOptions options = 0, bool verified = true) =>
            KompasAssembly.CanExportSavedIges(new ExportChoice(saved, true, false, options), verified);
        Check(Direct() && !Direct(verified:false), "Direct IGES requires a verified saved part");
        Check(!Direct(ExportOptions.RemoveChamfers) && !Direct(ExportOptions.RemoveThreads), "Edits must stay isolated");
        Check(!KompasAssembly.CanExportSavedIges(new ExportChoice(row, false, true), true), "DXF must stay isolated");
        saved.AssemblyMachining = false; Check(!Direct(), "No prior stock inspection"); saved.AssemblyMachining = true;
        saved.SourceDigest = null; Check(!Direct(), "Missing digest"); saved.SourceDigest = pipe.SourceDigest;
        saved.SourceChanged = true; Check(!Direct(), "Unsaved changes"); saved.SourceChanged = false;
        saved.HasBodies = true; Check(!Direct(), "Multiple bodies"); saved.HasBodies = false;
        saved.Occurrence = new PartOccurrence(saved.Marking, false);
        Check(!Direct(), "The execution must have an unchanged number without document code");
        saved.Occurrence = new PartOccurrence("", false, true);
        Check(!Direct(), "A blank number cannot confirm an execution");
        saved.Occurrence = null;
        Check(!Direct(), "Missing execution");
        string staged=Path.Combine(dir,"stage.igs"), output=Path.Combine(dir,"copy");
        string Record(string value, char kind, int seq=1) => value.PadRight(72)+kind+seq.ToString().PadLeft(7);
        string[] lines =
        {
            Record("", 'S'), Record(",,1Hp,8Htest.igs,1;", 'G'), Record("     144       1", 'D'),
            Record("     144               0       1", 'D', 2),
            Record("144,1;".PadRight(64)+"       1", 'P'),
            Record("S      1G      1D      2P      1", 'T')
        };
        void Reject(string[] records, string reason)
        {
            File.WriteAllLines(staged,records,System.Text.Encoding.ASCII);
            try { ExportFiles.CheckIges(staged); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("IGES accepted "+reason);
        }
        void Wrong(int i,string value)
        {
            var copyLines=(string[])lines.Clone();
            copyLines[i]=value;
            Reject(copyLines,"bad record "+(i+1));
        }
        CheckIgesHeader(staged,lines);
        CheckIgesBoundaries(staged);
        void TestTopology(bool accept, params int[] types)
        {
            var records = lines.Take(2).ToList();
            string Field(int n) => n.ToString().PadLeft(8);
            for (int i=0; i<types.Length; i++)
            {
                records.Add(Record(Field(types[i])+Field(i+1),'D',2*i+1));
                records.Add(Record(Field(types[i])+Field(0)+Field(0)+Field(1),'D',2*i+2));
            }
            for (int i=0; i<types.Length; i++)
            {
                string data = types[i]==186 ? "186,3,1,0;" : types[i]+",1;";
                records.Add(Record(data.PadRight(64)+Field(2*i+1),'P',i+1));
            }
            records.Add(Record("S      1G      1D"+(2*types.Length).ToString().PadLeft(7)+
                "P"+types.Length.ToString().PadLeft(7),'T'));
            var check = new ExportResult();
            string target=Path.Combine(dir,"solid.igs");
            ExportFiles.Write(check,target,temp => File.WriteAllLines(temp,records,System.Text.Encoding.ASCII),
                requireSolid:true);
            Check(File.Exists(target)==accept && check.Errors.Count==(accept ? 0 : 1) &&
                check.Files.Count==(accept ? 1 : 0), "Reject a silent IGES mode fallback before publishing");
            if (accept) File.Delete(target);
        }
        TestTopology(false,144);
        TestTopology(false,186,514,510,508,504);
        TestTopology(false,186,514,186,510,508,504,502);
        TestTopology(false,186,510,514,508,504,502); // Pointer to a face, despite a separate shell.
        TestTopology(true,186,514,510,508,504,502);
        Reject(lines.Take(5).ToArray(),"missing terminator");
        Reject(lines.Select(x=>x.Replace("144","110")).ToArray(),"curve only");
        Wrong(1,Record("",'G',2));
        Wrong(2,lines[2].Replace(" 1 "," 2 "));
        Wrong(3,lines[3].Replace("144","128"));
        Wrong(3,Record("     144               0       2",'D',2));
        Wrong(4,Record("144,1;".PadRight(64)+"       3",'P'));
        Wrong(5,lines[5].Replace("P      1","P      2"));
        File.WriteAllLines(staged,lines,System.Text.Encoding.ASCII);
        byte[] annotated=File.ReadAllBytes(staged);
        annotated[0]=0xd0; annotated[1]=0x90;
        File.WriteAllBytes(staged,annotated);
        ExportFiles.CheckIges(staged);
        File.WriteAllLines(staged,lines,System.Text.Encoding.ASCII);
        var result=new ExportResult { TubeComparison="section" };
        result.Files.Add(staged);
        result.Warnings.Add("stock");
        result.Notes.Add("dimensions");
        result.Errors.Add("failed");
        Check(data.Geometry.Capture(pipe,result,staged)==null,"Failed converter");
        result.Errors.Clear();
        var tubeChoice=new ExportChoice(pipe,true,false,ExportOptions.RemoveChamfers);
        data.Geometry.RememberSection(tubeChoice,result);
        Check(data.Geometry.Section(pipe,ExportOptions.None)==null &&
            data.Geometry.Section(pipe,ExportOptions.Tube)==null,"Different simplification needs another check");
        var file=data.Geometry.Capture(pipe,result,staged)!;
        data.Geometry.Remember(pipe,file);
        result.Warnings.Clear();
        Check(data.Geometry.Section(pipe,ExportOptions.RemoveChamfers)!.Single()=="stock","Keep the original tube warnings");
        File.WriteAllText(staged,"external edit");
        pipe.Stamp++; Check(data.Geometry.Tube(pipe)==null,"Stale IGES"); pipe.Stamp--;
        var copy=new ExportResult();
        data.Geometry.Tube(pipe)!.Write(output,copy);
        Check(copy.Errors.Count==0 && copy.Files.Single()==output+".igs" &&
            File.ReadAllLines(copy.Files.Single()).SequenceEqual(lines) && copy.Warnings.Single()=="stock" &&
            copy.Notes.Single()=="dimensions" && copy.TubeComparison=="section","Validated independent IGES copy");
        live.Inspections.Clean=false;
        data.CheckCurrent(live);
        Check(data.Geometry.Tube(pipe)==null && data.Geometry.Signature(row)==null &&
            data.Geometry.Section(pipe,ExportOptions.RemoveChamfers)==null,"Invalidate dirty results");
    }

    private static void CheckSteelBodyReuse(string dir)
    {
        string file=Path.Combine(dir,"Profiles.a3d");
        File.WriteAllText(file,"first");
        var amount=new MaterialAmount(7.85,.001,7850);
        var row=new ComponentRow { Kind=ComponentKind.Body, CreatedByEasySteel=true, NoDrawing=true,
            FileName=file, FileTime=File.GetLastWriteTimeUtc(file), Stamp=3, PartReference=7,
            PartPath=new[]{2,5}, BodyId=1, Amount=amount, Material="Труба 60х40х3" };
        var prior=new ComponentInspections { Clean=true };
        var next=new ComponentInspections { Clean=true };
        string? Key(ComponentInspections pass,int reference=8,long stamp=0,bool left=false,double length=500) =>
            pass.BodyIdentity(row,reference,stamp,left,(60,40,length));
        var cut=new ComponentInspections.BodyMeasure(500,true,557);
        prior.RememberBody(Key(prior),cut);
        Check(next.ReuseBody(prior,Key(next))==cut && next.Hits==1 &&
            new ComponentInspections { Clean=true }.ReuseBody(next,Key(next))==cut,
            "Unchanged A3D body with zero body stamp carries its measurement across clean traversals");
        void Miss() => Check(next.ReuseBody(prior,Key(next))==null,"Unexpected steel geometry reuse");
        Check(next.ReuseBody(prior,Key(next,reference:9))==null &&
            next.ReuseBody(prior,Key(next,stamp:1))==null && next.ReuseBody(prior,Key(next,left:true))==null &&
            next.ReuseBody(prior,Key(next,length:501))==null && Key(next,length:double.NaN)==null &&
            Key(next,reference:0)==null,"Live solid identity, placement and dimensions");
        row.Stamp=0; Miss(); row.Stamp=4; Miss(); row.Stamp=3;
        row.BodyId++; Miss(); row.BodyId--;
        row.PartPath[0]++; Miss(); row.PartPath[0]--;
        row.PartReference++; Miss(); row.PartReference--;
        row.Embodiment++; Miss(); row.Embodiment--;
        row.NoDrawing=false; Miss(); row.NoDrawing=true;
        row.AssemblyMachining=true; Miss(); row.AssemblyMachining=false;
        row.CreatedByEasySteel=false; Miss(); row.CreatedByEasySteel=true;
        row.PartiallyLoaded=true; Miss(); row.PartiallyLoaded=false;
        row.SourceChanged=true; Miss(); row.SourceChanged=false;
        row.Amount=new MaterialAmount(7.81,.001,7850); Miss();
        row.Amount=new MaterialAmount(7.85,.002,7850); Miss();
        row.Amount=new MaterialAmount(7.85,.001,7800); Miss();
        row.Amount=default; Miss(); row.Amount=amount;
        prior.Clean=false; Miss(); prior.Clean=true;
        next.Clean=false; Miss(); next.Clean=true;
        var invalid=new ComponentInspections { Clean=true };
        invalid.RememberBody(Key(invalid),new ComponentInspections.BodyMeasure(0,false,557));
        invalid.RememberBody(Key(invalid),new ComponentInspections.BodyMeasure(500,false,double.NaN));
        Check(next.ReuseBody(invalid,Key(next))==null && next.Hits==1 && Key(next)==Key(prior),
            "Failed measurements and changed solids do not count as hits");
        var owner=new ComponentRow { Kind=ComponentKind.Assembly, FileName=file, PartReference=7,
            PartPath=new[]{2,5}, Stamp=row.Stamp, FileTime=row.FileTime };
        string? Shared(bool left=false) => next.ProfileIdentity(owner,row,left,(60,40,500));
        var straight=new ComponentInspections.BodyMeasure(500,false,557);
        string? profile=Shared();
        Check(next.Digest(file,row.FileTime.AddSeconds(1))==null,"Reject a timestamp change during traversal");
        owner.Stamp++; Check(Shared()==null,"Changed owner stamp"); owner.Stamp--;
        owner.MissingLink=true; Check(Shared()==null,"Missing owner"); owner.MissingLink=false;
        next.RememberBody(null,cut,profile);
        Check(profile!=null && next.ReuseBody(null,null,profile)==null,"Never share mitres across occurrences");
        next.RememberBody(null,straight,profile);
        owner.PartPath=row.PartPath=new[]{3,5};
        owner.PartReference=row.PartReference=10;
        Check(next.ReuseBody(null,null,Shared())==straight && next.ReuseBody(prior,Key(next))==null &&
            next.ReuseBody(null,null,Shared(true))==null,"Shared straight section, distinct occurrence and handedness");
        var later=new ComponentInspections { Clean=true };
        Check(later.ReuseBody(next,null,profile)==null,"Do not carry a shared profile into the next traversal");
        owner.AssemblyMachining=true; Check(Shared()==null,"No local cuts"); owner.AssemblyMachining=false;
        row.BodyId++; Check(Shared()!=profile,"Different result body"); row.BodyId--;
        row.Material="Труба 60х40х4"; Check(Shared()!=profile,"Different wall"); row.Material="Труба 60х40х3";
        owner.PartReference=row.PartReference=7;
        owner.PartPath=row.PartPath=new[]{2,5};
        File.WriteAllText(file,"other");
        File.SetLastWriteTimeUtc(file,row.FileTime);
        var changed=new ComponentInspections { Clean=true };
        Check(Key(changed)!=null && changed.ReuseBody(prior,Key(changed))==null,
            "Different A3D content with identical time and size");
        File.Delete(file);
        Check(Key(new ComponentInspections { Clean=true })==null,"Missing A3D cannot reuse a measurement");
    }

    private static void CheckPreviewScheduling()
    {
        using var host = new System.Windows.Forms.Form { Opacity = 0, ShowInTaskbar = false };
        using var preview = new AssemblyPreview();
        host.Controls.Add(preview);
        host.Show();
        var sample = new AssemblyComposition();
        var row = new ComponentRow { Kind = ComponentKind.Part, Sheet = true };
        sample.Add(row);
        preview.SetItem(sample, row);
        Check(preview.Visible && preview.PendingPreview == null, "An unbound sample cannot start a CAD preview");

        // Exercise the real timer queue, cancelling before the next message pump.
        var bound = new AssemblyComposition { Reference = 1 };
        var other = new ComponentRow { Kind = ComponentKind.Part };
        bound.Add(other);
        preview.SetItem(bound, other);
        var pending = preview.PendingPreview;
        Check(pending is { IsCompleted: false }, "A document selection should request a preview");
        preview.SetItem(sample, row);
        Check(pending!.IsCompleted && preview.PendingPreview == null, "Switching to an example releases queued work");
    }

    private static void CheckStockInspection(ComponentRow sample)
    {
        var row = sample.ForBranch(1);
        row.AssemblyMachining = true;
        row.Occurrence = new PartOccurrence(row.Marking, false);
        bool Allowed(bool reading = true, bool open = false) => KompasAssembly.CanReadStockInPlace(row, reading, open);
        Check(Allowed(), "Saved local stock can keep its original reference directory");
        Check(!Allowed(reading:false) && !Allowed(open:true), "Editing and existing documents always need a private part");
        bool Profile(bool reading = true, bool open = false) =>
            KompasAssembly.CanReadStockInPlace(row, reading, open, readingBeam:true);
        row.BeamIssue = "Verify";
        Check(!Profile(), "An assembly cut needs the complete pre-machining inspection");
        row.AssemblyMachining = false;
        Check(!Allowed() && Profile(), "Only a dedicated profile check may inspect an inactive saved execution");
        Check(!Profile(reading:false) && !Profile(open:true), "Profile inspection cannot borrow a live part");
        row.BeamIssue = "";
        Check(!Profile(), "No profile to confirm");
        row.AssemblyMachining = true;
        row.SourceChanged = true; Check(!Allowed(), "Unsaved part"); row.SourceChanged = false;
        row.MissingLink = true; Check(!Allowed(), "Unresolved part"); row.MissingLink = false;
        row.PartiallyLoaded = true; Check(!Allowed(), "Partially loaded part"); row.PartiallyLoaded = false;
        row.Problem = "Issue"; Check(!Allowed(), "Invalid part"); row.Problem = "";
        row.FileTime = default; Check(!Allowed(), "Unknown file time"); row.FileTime = sample.FileTime;
        row.Kind = ComponentKind.Body; Check(!Allowed(), "Individual body"); row.Kind = ComponentKind.Part;
        row.FileName = Path.ChangeExtension(sample.FileName, ".a3d"); Check(!Allowed(), "Subassembly");
        row.FileName = @"\\example.invalid\share\part.m3d"; Check(!Allowed(), "UNC path");
        row.FileName = "C:part.m3d"; Check(!Allowed(), "Drive-relative path");
        row.FileName = sample.FileName;
        row.Occurrence = null; Check(!Allowed(), "No occurrence to verify");
    }

    private static void CheckPerformanceCaches(string folder)
    {
        string dir = Directory.CreateDirectory(Path.Combine(folder, "cache-test")).FullName;
        try
        {
            var file = Path.Combine(dir, "Тест.m3d");
            File.WriteAllText(file, "first");
            var row = new ComponentRow { Kind = ComponentKind.Part, Sheet = true, PartReference = 107,
                FileName = file, Marking = "А.100", FileTime = File.GetLastWriteTimeUtc(file), Material = "Лист 2;Ст3",
                ModelThickness = 2, Stamp = 3, PartPath = new[] { 1, 4 } };
            var prior = new ComponentInspections { Clean = true };
            row.SourceDigest = prior.Digest(row.FileName, row.FileTime);
            CheckPreviewScheduling();
            CheckStockInspection(row);
            CheckAssemblyReuse(dir,row);
            CheckSteelBodyReuse(dir);
            var identity = ComponentInspections.Identity(row);
            prior.Remember(identity, row);
            row.Quantity = 20;
            row.Dimensions = "changed in UI";
            var current = new ComponentInspections { Clean = true };
            var restored = current.Reuse(prior, identity);
            Check(restored != null && restored.Quantity == 1 && restored.Dimensions == "" && restored != row,
                "Inspection cache isolates state and per-occurrence quantity");
            void Miss() => Check(current.Reuse(prior, ComponentInspections.Identity(row)) == null, "Invalid reuse");
            row.Embodiment++; Miss(); row.Embodiment--;
            row.Stamp++; Miss(); row.Stamp--;
            row.PartPath = new[] { 4, 1 }; Miss(); row.PartPath = new[] { 1, 4 };
            row.PartReference++; Miss(); row.PartReference--;
            row.NoDrawing = true; Miss(); row.NoDrawing = false;
            row.SourceChanged = true; Miss(); row.SourceChanged = false;
            prior.Clean = false; Miss(); prior.Clean = true;
            current.Clean = false; Miss(); current.Clean = true;

            var flat = new CuttingDxf();
            flat.Line(0,0,200,0);
            flat.Arc(200,50,50,-90,90,false);
            flat.Line(200,100,0,100);
            flat.Line(0,100,0,0);
            flat.Circle(30,40,5);
            flat.Ellipse(150,60,10,0,0,7);
            flat.Line(0,2,200,2,chamfer:true);
            flat.Arc(200,50,48,270,90,false,chamfer:true);
            flat.Circle(30,40,6,chamfer:true);
            flat.Bend(100,0,100,100);
            var result = new ExportResult { Preview = flat, Dimensions = new SheetLayout(flat).Dimensions };
            result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,true,30,2.5,
                Vector3.UnitX, Vector3.UnitY));
            var storage = new SheetPreviewStore(dir);
            storage.Save(row, result);
            var entry = Directory.GetFiles(dir, "*.kdtflat").Single();
            var fresh = new SheetPreviewStore(dir).Find(row);
            Check(fresh != null && fresh.FromPreviewStore && fresh.Dimensions == result.Dimensions &&
                fresh.Bends.Single().Angle=="150" && fresh.Bends[0].To==Vector3.UnitY &&
                fresh.Bends[0].InnerRadius==2.5 && fresh.Bends[0].Inward &&
                fresh.CheckSheet(row).SequenceEqual(result.CheckSheet(row)), "Persistent geometry and bend checks");
            var snapshot = new AssemblyComposition();
            var choice = new ExportChoice(row, false, true, ExportOptions.None);
            snapshot.Flats.Put(row, choice.Options, false, fresh!);
            snapshot.Flats.Put(row, choice.Options, true, SheetGeometryCache.CopyFlat(fresh!));
            Check(KompasAssembly.ReusableProjection(snapshot, choice) == null, "Disk previews cannot drive export");
            snapshot.Flats.Put(row, choice.Options, false, result);
            Check(KompasAssembly.ReusableProjection(snapshot, choice) == result &&
                KompasAssembly.ReusableProjection(snapshot, new ExportChoice(row, false, true, ExportOptions.Mark)) == null,
                "Production reuse requires a live result with matching options");
            row.SourceChanged = true;
            Check(KompasAssembly.ReusableProjection(snapshot, choice) == null, "Do not export stale geometry");
            row.SourceChanged = false;
            string before = Path.Combine(dir,"before.dxf"), after = Path.Combine(dir,"after.dxf");
            flat.Save(before);
            var records=File.ReadAllLines(before);
            Check(records.Count(s=>s=="CHAMFER")==4 && !records.Contains("BEND_ANGLES") &&
                fresh!.Preview!.Geometry.Count(c=>c.Chamfer && c.Style==CuttingDxf.Thin)==3,
                "Cached thin lines, circles and arcs must not turn into bend angle annotations");
            fresh!.Preview!.Save(after);
            Check(File.ReadAllBytes(before).SequenceEqual(File.ReadAllBytes(after)), "Exact native contour after reload");
            flat.HideChamferLines();
            flat.Save(after);
            Check(flat.Closed && flat.HasChamferLines && !flat.Geometry.Any(c=>c.Chamfer) &&
                !File.ReadAllLines(after).Contains("CHAMFER") && flat.Geometry.Count(c=>c.Style==CuttingDxf.Fold)==1 &&
                Math.Abs(FlatArea.Measure(flat)!.Value-FlatArea.Measure(fresh!.Preview!)!.Value)<1e-10,
                "Hiding strokes must leave no layer and retain the cut, openings, bends and area");
            result.FlatOptions=ExportOptions.HideChamferLines;
            storage.Save(row,result);
            Check(storage.Find(row)!.Preview!.Geometry.Count(c=>c.Chamfer)==3,
                "A hidden export cannot replace the full preview on disk");
            result.FlatOptions=ExportOptions.None;
            var amount=row.Amount;
            row.Amount=new MaterialAmount(null,.000123);
            Check(storage.Find(row)==null,"Different insertion volume must not reuse a saved preview");
            row.Amount=amount;
            row.Stamp++;
            Check(storage.Find(row)==null,"Changed stamp");
            row.Stamp--;
            File.WriteAllText(file, "other");
            File.SetLastWriteTimeUtc(file, row.FileTime);
            Check(storage.Find(row)==null, "Same timestamp and length, new file bytes");
            string? changed = current.Digest(file,row.FileTime);
            Check(changed!=row.SourceDigest,"Hash refresh across passes");
            File.WriteAllText(file,"first");
            File.SetLastWriteTimeUtc(file,row.FileTime);
            var bytes = File.ReadAllBytes(entry);
            bytes[bytes.Length/2] ^= 1;
            File.WriteAllBytes(entry,bytes);
            Check(storage.Find(row)==null, "Corrupt disk cache falls back to CAD");
            storage.Save(row, result);
            Check(storage.Find(row)!=null, "Cache repaired on next valid measurement");
            var budgeted=new SheetPreviewStore(dir,8*bytes.Length);
            budgeted.Save(row,result);
            budgeted.Save(row,result);
            Check(budgeted.Scans==1,"A second small write should not rescan an unchanged folder");
            string other=Path.Combine(dir,new string('0',64)+".kdtflat");
            string unrelated=Path.Combine(dir,"untouched.kdtflat");
            File.WriteAllText(unrelated,"user");
            File.WriteAllBytes(other,new byte[bytes.Length*9]);
            File.SetLastWriteTimeUtc(other,DateTime.UtcNow.AddDays(-2));
            budgeted.Save(row,result);
            for (int i=0;i<10 && File.Exists(other);i++) budgeted.Save(row,result);
            Check(!File.Exists(other) && File.ReadAllText(unrelated)=="user" && storage.Find(row)!=null,
                "Bounded cleanup must keep unrelated files and the current valid preview");
            long limit=4L*bytes.Length;
            var left=new SheetPreviewStore(dir,limit);
            var right=new SheetPreviewStore(dir,limit);
            foreach(var writer in new[]{left,right,left,left})
            {
                row.Stamp++;
                writer.Save(row,result);
                long used=Directory.GetFiles(dir,"*.kdtflat").Where(f=>f!=unrelated).Sum(f=>new FileInfo(f).Length);
                Check(used<=limit && writer.Find(row)!=null && File.ReadAllText(unrelated)=="user",
                    "Two preview stores must respect the same limit and keep the newest projection");
            }
            result.Warnings.Add("no");
            row.Stamp++;
            storage.Save(row,result);
            Check(storage.Find(row)==null, "Incomplete projections not saved");
        }
        finally
        {
            foreach (var path in Directory.GetFiles(dir)) File.Delete(path);
            Directory.Delete(dir);
        }
        Console.WriteLine("PASS: independent occurrence checks, RAM budget and protected preview cache invalidation.");
    }
}
