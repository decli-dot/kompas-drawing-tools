using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckMaterialAccounting()
    {
        foreach (string length in new[]{"1,5 м","1,5 м.","1,5м.","1.5m.","1.5 M","1,5 М.",
            "1500 мм","1500мм.","1500 MM.","1500"})
        {
            Check(KompasAssembly.ProfileMillimetres(length)==1500,"Profile units · "+length);
            foreach (string text in new[]{"L="+length,"(Длина: "+length+")","l = "+length+"; проба","L="+length+"@/2"})
                Check(KompasAssembly.HoseCaption("Шланг 16×23 "+text)==1500,"Complete hose length · "+text);
        }
        Check(KompasAssembly.HoseCaption("L=1,5 м., 2 отрезка")==1500 &&
            KompasAssembly.HoseCaption("L=1500.")==1500,"Punctuation after a complete unit or number");
        foreach (string text in new[]{"1,5 см","1.5cm","1,5 м/шт.","1,5 м /шт.","1,5 м²","1,5мкм","1,5 мм3","1,5 ???",
            "1,5,6 м","1, 5 м","1.5.6м","1 500 мм","1,5x18","0 м","-1,5 м"})
            Check(KompasAssembly.HoseCaption("Рукав L="+text)==null,"Do not shorten a caption · "+text);

        ComponentRow Hose(int id,string name) => new()
        {
            Kind=ComponentKind.Body,BodyId=id,SectionName="Материалы",Name=name,Material="Эластомер",
            Amount=new MaterialAmount(null,null,metres:KompasAssembly.HoseCaption(name)/1000)
        };
        var sections=new BlankSections(standard:true,other:true,materials:true);
        IEnumerable<StockWorkbook.Page> Pages(params ComponentRow[] items)
        {
            var data=new AssemblyComposition();
            var product=data.Add(new ComponentRow {Kind=ComponentKind.Product,Name="Испытательный блок"});
            foreach (var item in items) data.Add(item,product);
            return ForComposition(data,items[0]);
        }
        IEnumerable<StockWorkbook.Page> ForComposition(AssemblyComposition data,ComponentRow current)
        {
            var options=data.Positions.ToDictionary(r=>r,r=>ExportOptions.None);
            var scope=new ReportScope(data,new HashSet<ComponentRow>(),current,options,false);
            var files=scope.Files.Where(f=>f.Kind is ReportKind.Pdo or ReportKind.Blanks or ReportKind.Detailed or ReportKind.Material).ToArray();
            var package=new ReportPackage(scope,files,new ProductionOptions {Sections=sections});
            var batch=new ProductionBatch(data.Product,data.Rows);
            batch.Items.AddRange(data.Positions.Select(r=>new ProductionItem(r)));
            package.Prepare(batch,default);
            Check(files.Length==(current.Section==SpecificationSection.Materials ? 4 : 3),"Available supply reports");
            foreach (var file in files)
            {
                var book=(StockWorkbook.Book)package.Document(file,default);
                if (file.Kind==ReportKind.Material) Check(book.Pages.Count==1,"One sheet for selected material");
                var page=book.Pages.Single(p=>p.Name is "Комплектация" or "Комплектующие");
                yield return page;
            }
        }
        XElement Saved(StockWorkbook.Page page)
        {
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
            try
            {
                new StockWorkbook.Book(new[]{page}).Save(path,default);
                using var zip=new ZipArchive(File.OpenRead(path),ZipArchiveMode.Read);
                using var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
                return XElement.Load(stream);
            }
            finally { File.Delete(path); }
        }
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        foreach (string length in new[]{"1,5 м.","1,5м.","1.5 m","1500 мм."})
        {
            var hose=Hose(1,"Рукав 16х23 L="+length);
            hose.Quantity=2;
            foreach (var page in Pages(hose))
            {
                var sheet=Saved(page);
                XElement Cell(string cell)=>sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")==cell);
                Check(Cell("C5").Value=="м" && Cell("D5").Element(ns+"v")?.Value=="3","Two 1.5 m hoses in "+page.Name);
            }
        }
        foreach (bool restored in new[]{false,true})
        foreach (int copies in new[]{1,2})
        foreach (bool sharedPath in new[]{false,true})
        {
            var data=new AssemblyComposition();
            var root=data.Add(new ComponentRow {Kind=ComponentKind.Product,Name="Стенд"});
            for (int i=0;i<copies;i++)
            {
                var sub=data.Add(new ComponentRow {Kind=ComponentKind.Assembly,Name="Блок",FileName="fixture.a3d"},root);
                foreach (int count in sharedPath ? new[]{3,2} : new[]{2,3})
                    data.Add(new ComponentRow {Kind=ComponentKind.Part,Standard=true,Name="Винт М5",Quantity=count,
                        FileName=sharedPath ? "pin.m3d" : "pin"+count+".m3d",MissingLink=count==3 && !restored},sub);
            }
            int confirmed=copies*(restored ? 5 : 2), pending=restored ? 0 : copies*3;
            var preview=sections.Components(data.Positions,false).Single().Rows.Single();
            Check(preview.Quantity==confirmed && preview.Pending==pending,"Confirm each occurrence once per repeated branch");
            foreach (var page in ForComposition(data,data.Root.Children.First().Children.First().Item))
            {
                var row=page.PreviewRows().Single(r=>r[1]=="Винт М5");
                Check(row[3]==confirmed.ToString() && row[4].Contains($"Подтверждено {confirmed} шт.") &&
                    (pending>0 ? row[4].Contains($"Проверить {pending} шт.") : !row[4].Contains("потеряна связь")),
                    "Separate unverified pieces in "+page.Name);
                var sheet=Saved(page);
                Check(sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="D5").Element(ns+"v")?.Value==row[3] &&
                    sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="E5").Value==row[4],
                    "Purchase quantities and recovery notice survive an XLSX round trip");
            }
        }
        var unresolved=new ComponentRow {Kind=ComponentKind.Part,SectionName="Прочие изделия",
            Name="Зажим",Quantity=4,MissingLink=true};
        foreach (var page in Pages(unresolved))
            Check(page.PreviewRows().Any(row=>row[1]=="Зажим" && row[3]=="0" && row[4].Contains("Проверить 4 шт.")),
                "Keep a fully unverified supply visible");
        foreach (string text in new[]{"Рукав 16х23","Шланг Ø16X23 мм","16.0 × 23,00 mm","16*23 ГОСТ 123"})
            Check(KompasAssembly.HoseSection(text)=="16 × 23 мм","Explicit hose section · "+text);
        foreach (string text in new[]{"Рукав 16х23х3","Рукав 16х23 см","Рукав L=230","Шланг 16x0","Шланг 16x23,5м",
            "Рукав 16х23 или 31х40","Рукав L=2x1100"})
            Check(KompasAssembly.HoseSection(text)=="","Unconfirmed hose section · "+text);
        foreach (bool reverse in new[]{false,true})
        {
            var a=Hose(1,"Шланг 16х23 L=2 м");
            var b=Hose(2,"Рукав 21 × 29 мм L=3 м");
            var items=reverse ? new[]{b,a} : new[]{a,b};
            var group=sections.Components(items,false).Single();
            Check(group.Rows.Count==1 && group.Quantity==5 && group.SupplySummary=="5 м" &&
                group.SupplyLines.Count()==3,"Raw material total must exclude its own section details");
            foreach (var page in Pages(items))
            {
                var lines=page.PreviewRows().Where(r=>r[2]=="м").ToArray();
                Check(lines.Length==3 && lines[0][1]=="Эластомер" && double.Parse(lines[0][3])==5 &&
                    lines[1][1].Contains("16 × 23 мм") && double.Parse(lines[1][3])==2 &&
                    lines[2][1].Contains("21 × 29 мм") && double.Parse(lines[2][3])==3,
                    "Total and both hose sections in "+page.Name);
                var sheet=Saved(page);
                XElement Cell(string cell)=>sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")==cell);
                Check(sheet.Descendants(ns+"row").Count(r=>(string?)r.Attribute("outlineLevel")=="1")==2 &&
                    (string?)sheet.Descendants(ns+"outlinePr").Single().Attribute("summaryBelow")=="0" &&
                    Cell("D5").Element(ns+"f")?.Value=="SUBTOTAL(9,D6:D7)" && Cell("D5").Element(ns+"v")?.Value=="5" &&
                    Cell("D6").Element(ns+"v")?.Value=="2" && Cell("D7").Element(ns+"v")?.Value=="3",
                    "Collapsible size breakdown keeps the numeric total");
            }
        }
        var small=Hose(1,"Рукав 16х23 L=2 м");
        var same=Hose(2,"Шланг 16,0 X 23.0 L=3 м");
        foreach (var page in Pages(small,same))
        {
            var row=page.PreviewRows().Single(r=>r[2]=="м");
            Check(row[1].Contains("16 × 23 мм") && double.Parse(row[3])==5,"Single nominal hose size");
        }
        same.BodyName="Рукав 21x29";
        foreach (var page in Pages(small,same))
            Check(page.PreviewRows().Any(row=>row[1]?.Contains("уточнить сечение")==true && double.Parse(row[3])==3),
                "Conflicting section labels stay separate");
        var unclassified=sections.Components(new[]{Hose(7,"Шланг запасной L=2 м"),Hose(8,"Шланг сливной L=3 м")},false)
            .Single().Rows.Single();
        Check(unclassified.Quantity==5 && unclassified.BySection.Length==2 &&
            unclassified.BySection.Any(r=>r.Note.Contains("запасной") && r.Quantity==2) &&
            unclassified.BySection.Any(r=>r.Note.Contains("сливной") && r.Quantity==3),
            "Distinct unresolved hose names must remain identifiable");
        var unknown=Hose(3,"Рукав 21х29 L=3 ед.");
        foreach (var page in Pages(small,unknown))
        {
            var cells=page.PreviewRows().Where(r=>r[2]=="м").ToArray();
            Check(cells[0][3]=="н/д" && cells[2][3]=="н/д" && cells[2][4].Contains("Длину профиля") &&
                !Saved(page).Descendants(ns+"f").Any(),"Never calculate a partial total when a length is missing");
        }
        var other=Hose(4,"Шланг 31х39 L=4 м");
        other.Material="Полимер";
        var selected=Pages(small,Hose(5,"Рукав 21х29 L=3 м"),other).Last().PreviewRows().Where(r=>r[2]=="м").ToArray();
        Check(selected.Length==3 && double.Parse(selected[0][3])==5 && selected.All(r=>!r[1].Contains("Полимер")),
            "A selected raw material retains all of its own sections only");
        var missing=Hose(6,"Рукав 16х23 L=4 м");
        missing.MissingLink=true;
        var tree=new AssemblyComposition();
        var parent=tree.Add(new ComponentRow {Kind=ComponentKind.Product,Name="Установка"});
        tree.Add(small,parent);
        tree.Add(missing,parent);
        Check(tree.MaterialTotal(small).Metres==null && missing.CountText(1,false)=="н/д",
            "A lost link invalidates cached physical measurements");
        foreach (var page in ForComposition(tree,small))
            Check(page.PreviewRows().Any(r=>r[3]=="н/д" && r[4].Contains("Проверить 1 шт.")),
                "Do not silently use a stale length when the source is unavailable");
        Console.WriteLine("PASS: hose units, collapsible sections and separate unresolved quantities in supply workbooks.");
    }
}
