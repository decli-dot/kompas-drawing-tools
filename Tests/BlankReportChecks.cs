using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckBlankReport(string folder)
    {
        bool Near(double? actual,double expected) => actual is double value && Math.Abs(value-expected)<1e-9;
        Check(Near(MaterialAmount.FromModel(null,0,null,0,7.9).DensityKgM3,7900) &&
            Near(MaterialAmount.FromModel(null,1,null,1,.0000079).DensityKgM3,7900) &&
            Near(MaterialAmount.FromModel(null,2,null,3,7.9).DensityKgM3,7900) &&
            MaterialAmount.FromModel(2,1,.5,3).DensityKgM3==null &&
            MaterialAmount.FromModel(null,99,null,0,7.9).DensityKgM3==null,"Density units and unavailable values");
        var material=new MaterialAmount(1,.1,7900);
        Check(material.SameDensity(new MaterialAmount(1,.1,7899.999999999)) &&
            !material.SameDensity(new MaterialAmount(1,.1,7850)) && !material.SameDensity(default),
            "Only negligible numerical noise is permitted on reread");
        var tree=new AssemblyComposition();
        var root=tree.Add(new ComponentRow{Kind=ComponentKind.Product,Name="Узел"});
        var branch=tree.Add(new ComponentRow{Kind=ComponentKind.Assembly,Name="Вложенный узел"},root);
        ComponentRow Part(string id,string name,string stock) => new() {
            Kind=ComponentKind.Part, Marking="ТСТ."+id, Name=name, Material=stock, Amount=new MaterialAmount(.001,.0001,7900) };
        var sheet=Part("001","Пластина","Лист$d2 ГОСТ 19903-2015;Ст3$");
        sheet.Sheet=true;
        sheet.Quantity=2;
        tree.Add(sheet,branch);
        tree.Add(sheet.ForBranch(1),root);
        var cut=new CuttingDxf();
        // A 100 x 60 rectangle with a 20 x 10 corner notch and an internal hole.
        cut.Line(0,0,100,0);cut.Line(100,0,100,50);cut.Line(80,50,100,50);
        cut.Line(80,50,80,60);cut.Line(80,60,0,60);cut.Line(0,60,0,0);
        cut.Circle(30,30,10);
        cut.Bend(50,0,50,60);
        var first=new ProductionItem(sheet);
        first.SetLayout(new ExportResult { Preview=cut });
        var bent=new BlankReportRow(first);
        Check(Near(first.Area,(5800-100*Math.PI)*1e-6) && Near(first.OutsideArea,.0058) &&
            Near(bent.MassKg,.0058*.002*7900) && bent.Quantity==3 && bent.Operation=="Гибочный станок" &&
            bent.Detail=="ТСТ.001 - Пластина" && !bent.Linear,"Outside contour, not net area, box, model mass or order total");
        var gasket=Part("003","Прокладка","МБС-1");
        gasket.ConfirmFlatMaterial(3);
        gasket.Amount=new MaterialAmount(.002,.00001,1500);
        var disk=new CuttingDxf();
        disk.Circle(0,0,20);disk.Circle(0,0,8);
        var second=new ProductionItem(gasket);
        second.SetLayout(new ExportResult { Preview=disk });
        var seal=new BlankReportRow(second);
        Check(seal.Operation=="-" && seal.Material=="МБС-1" && Near(seal.MassKg,Math.PI*400*3*1500/1e9),
            "Actual sheet thickness and material density for a flat non-metallic gasket");
        var rings=new CuttingDxf();
        rings.Circle(30,0,5);rings.Circle(30,0,2);
        rings.Line(0,-20,60,-20);rings.Line(60,-20,60,20);rings.Line(60,20,0,20);
        rings.Line(0,20,0,0);rings.Line(0,0,0,-20);
        var net=FlatArea.Measure(rings,null,out var gross);
        Check(Near(net,(2400-21*Math.PI)*1e-6) && Near(gross,.0024),
            "A ray across a hole and its island must still start on the outside contour");
        var bar=Part("005","Вал","Круг$d35 ГОСТ 2590-2006;Сталь 45$");
        bar.BarLengthMm=bar.Spec.AxialMillimeters(33,563.2,33);
        Check(!bar.CanIges && !bar.CanDxf && bar.BarLengthMm==563.2 && bar.Spec.AxialMillimeters(35,35,8)==8 &&
            bar.Spec.AxialMillimeters(35,12,54)==null && new ProductMaterial("Круг Ø35,5").OuterDiameter==35.5 &&
            new ProductMaterial("Круг ГОСТ 2590-2006").SectionAreaMm2==null,"Round bar length, stock diameter and export eligibility");
        var profile=Part("006","Труба","Труба 60х60х3");
        profile.Kind=ComponentKind.Body;profile.NoDrawing=true;profile.TubeLengthMm=1200;
        var pipe=Part("007","Патрубок","Труба 33,7х3");
        pipe.TubeLengthMm=550;
        var shell=Part("009","Деталь","Лист 1;Ст3");
        shell.RolledShell=true;
        var box=Part("010","Деталь","Труба 50х30х2");
        var other=Part("011","Труба","Труба");
        var billet=Part("012","Переходник","Лист 3;Ст3");
        billet.Amount=new MaterialAmount(2,.001);
        billet.ApplyBillets(new[]{"Труба 40х3"},.001);
        Check(billet.Amount.Kg==.001 && billet.Amount.M3==null && !billet.Spec.Sheet,
            "An active billet replaces both assigned material and finished mass");
        billet.Quantity=4;
        billet.Sheet=billet.Unfold=true;
        var order=new ProductionBatch(tree.Product);
        var billetItem=new ProductionItem(billet);
        order.Items.Add(billetItem);
        order.PlanStock(new ProductionOptions(),default);
        var reports=new ProductionReports(order,default);
        var reportLine=reports.Blanks.Single();
        Check(ProductMaterial.BilletField("Изделие заготовка") && ProductMaterial.BilletField("ИЗДЕЛИЕ‑ЗАГОТОВКА") &&
            !ProductMaterial.BilletField("Изделие-заготовка насоса") && billet.Spec.Billet && !billet.Spec.FlatCandidate &&
            !new ExportChoice(billet,true,true,ExportOptions.Sheet).Selected && billet.AvailableOptions==ExportOptions.None &&
            !billetItem.Issues.Any() && reports.Plan.Missed==0 && reports.Plan.Groups.Count==0 &&
            reports.Plan.Additional.Single()==billetItem && reports.Locations[reportLine].Count==0 &&
            reportLine.Kind==BlankKind.Billet && reportLine.Material=="Изделие-заготовка Труба 40х3" &&
            reportLine.Operation=="-" && !reportLine.Linear && reportLine.Quantity==4 && Near(reportLine.MassKg,.001) &&
            reports.Groups.Single(g=>g.Title=="Другие заготовки").Rows.Single().Quantity==4 && Near(reports.Mass,.004),
            "Billet stock must reach both reports exactly once without a DXF, IGES, or unplaced warning");
        var textOnly=Part("013","Вставка","Изделие заготовка Лист 1,5х1500х3000");
        textOnly.Amount=default;
        Check(!textOnly.Spec.Sheet && !textOnly.Spec.CheckBody && new BlankReportRow(new ProductionItem(textOnly)).MassKg==null,
            "An explicit billet caption is not sheet stock and has no inferred weight");
        textOnly.Material="Лист 1;Ст3";
        textOnly.ApplyBillets(Array.Empty<string>(),0);
        textOnly.Sheet=true;
        Check(!textOnly.Spec.Billet && textOnly.CanDxf,"Replacing the material must restore ordinary stock rules");
        BlankKind Kind(ComponentRow row)=>new BlankReportRow(new ProductionItem(row)).Kind;
        Check(seal.Kind==BlankKind.Plate && bent.Kind==BlankKind.BentSheet &&
            Kind(shell)==BlankKind.Shell && Kind(profile)==BlankKind.ProfileTube &&
            Kind(box)==BlankKind.ProfileTube && Kind(pipe)==BlankKind.RoundTube &&
            Kind(bar)==BlankKind.RoundBar && Kind(other)==BlankKind.Unknown,
            "Shared blank symbols must follow the cross-section, shell operation and flat geometry");
        var plain=Part("012","Пластина","Лист 2;Ст3");
        plain.NoDrawing=true;
        plain.Rectangle=true;
        var marked=Part("013 БЧ","Полоса","Лист 2;Ст3");
        var drawn=Part("014","Пластина","Лист 2;Ст3");
        drawn.Sheet=true;
        drawn.HasBends=false;
        Check(Kind(plain)==BlankKind.PlainPlate && Kind(marked)==Kind(plain) &&
            Kind(drawn)==BlankKind.Plate && Kind(plain)!=Kind(drawn) &&
            BlankTypes.For(plain,true)==BlankKind.BentSheet && BlankTypes.For(shell,true)==BlankKind.Shell &&
            BlankTypes.For(root.Item)==BlankKind.Unknown && BlankTypes.For(branch.Item)==BlankKind.Unknown,
            "Flat no-drawing plates, drawn plates, actual bends and shells must have distinct shared symbols");
        using (var plainImage=new System.Drawing.Bitmap(32,32))
        using (var cutImage=new System.Drawing.Bitmap(32,32))
        {
            void Symbol(System.Drawing.Bitmap image,BlankKind kind)
            {
                using var g=System.Drawing.Graphics.FromImage(image);
                g.Clear(InterfaceStyle.Surface);
                BlankIcons.Draw(g,kind,new System.Drawing.Rectangle(0,0,32,32),InterfaceStyle.Surface,false);
            }
            Symbol(plainImage,Kind(plain));
            Symbol(cutImage,Kind(drawn));
            Check(plainImage.GetPixel(16,16).ToArgb()!=cutImage.GetPixel(16,16).ToArgb() &&
                cutImage.GetPixel(16,16).ToArgb()==InterfaceStyle.Surface.ToArgb(),
                "Only the drawn plate symbol has a centre cutout");
        }
        var unknown=Part("008","Крышка","Лист 2");
        unknown.Amount=new MaterialAmount(1,.0005);
        var last=new ProductionItem(unknown);
        last.SetLayout(new ExportResult { Preview=disk });
        var missing=new ComponentRow {Kind=ComponentKind.Assembly,MissingLink=true,FileName="absent.a3d"};
        var batch=new ProductionBatch(tree.Product,tree.Rows.Concat(new[]{missing,missing.ForBranch(2)}));
        batch.Items.AddRange(new[]{last,new ProductionItem(branch.Item),new ProductionItem(pipe),first,second,
            new ProductionItem(bar),new ProductionItem(profile),new ProductionItem(new ComponentRow{Kind=ComponentKind.Part,Standard=true}),
            new ProductionItem(new ComponentRow{Kind=ComponentKind.Part,HasBodies=true}),
            new ProductionItem(new ComponentRow{Kind=ComponentKind.Body,SectionName="Материалы"})});
        Check(!BlankSections.Metal.Includes(seal) && BlankSections.Metal.Includes(bent) &&
            BlankReportRow.Build(batch.Items,default).Count(BlankSections.Metal.Includes)==5,
            "Default list excludes the nonmetal seal and retains sheet, round stock and tubes");
        batch.WriteDocuments(folder,new ProductionOptions{BlankReport=true,Sections=new BlankSections(allStock:true)},default);
        Check(batch.Plan==null && batch.Output.Files.Count==1 && !batch.Output.Errors.Any() &&
            last.Issues.Any(s=>s.Contains("плотность")),"Blank report should not require a nesting plan");
        using var book=new ZipArchive(File.OpenRead(batch.Output.Files.Single()),ZipArchiveMode.Read);
        using var stream=book.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var page=XDocument.Load(stream).Root!;
        var cells=page.Descendants(ns+"c").ToDictionary(c=>(string)c.Attribute("r")!);
        var header=page.Descendants(ns+"row").Single(r=>(string?)r.Attribute("r")=="2");
        Check(header.Value.Contains(StockPlan.Incomplete(1)) && cells["A2"].Value.StartsWith("Обозначение изделия",StringComparison.Ordinal) &&
            header.Value.Contains("Наименование изделия\n"+tree.Product.Name) && batch.Output.StockSummary.Contains(StockPlan.Incomplete(1)),
            "Missing assemblies must remain visible in a parts-only workbook, including when no plan is needed");
        double Number(string address) => double.Parse(cells[address].Element(ns+"v")!.Value,CultureInfo.InvariantCulture);
        Check(book.GetEntry("xl/worksheets/sheet2.xml")==null &&
            (string?)page.Element(ns+"autoFilter")?.Attribute("ref")=="A3:H9" &&
            page.Element(ns+"autoFilter")!.ElementsAfterSelf().First().Name==ns+"mergeCells" &&
            (string?)page.Descendants(ns+"pane").Single().Attribute("ySplit")=="3" &&
            "ABCDEFGH".Select(c=>cells[c+"3"].Value).SequenceEqual(new[]{"№ п/п","Деталь","Кол-во, шт","Материал",
                "Масса заготовки материала, кг","Длина заготовки, мм","Вид обработки","Сведения"}),"One filtered table with PDO headers");
        var hidden=page.Element(ns+"autoFilter")!.Elements(ns+"filterColumn").ToArray();
        Check(hidden.Select(c=>(int)c.Attribute("colId")!).SequenceEqual(new[]{0,1,2,4,5,7}) &&
            hidden.All(c=>(bool?)c.Attribute("hiddenButton")==true && (bool?)c.Attribute("showButton")!=false),
            "D and G must open their own menus when clicked, without grouping them with A and E");
        Check(Number("A4")==1 && Number("A9")==6 && Number("C4")==3 && cells["B4"].Value==bent.Detail &&
            cells["D4"].Value=="Лист 2 ГОСТ 19903-2015 Ст3" && Near(Number("E4"),bent.MassKg!.Value) &&
            cells["F4"].Value=="-" && cells["G5"].Value=="-" && cells["E9"].Value=="н/д","Sheet data and missing density");
        Check(Near(Number("E6"),Math.PI*35*35/4*563.2*7900/1e9) && Number("F6")==563.2 &&
            cells["G6"].Value=="Токарный станок" && cells["B7"].Value=="ТСТ.006 БЧ - Труба" &&
            cells["G7"].Value=="Лентопильный станок" && Near(Number("E7"),(3600-54*54)*1200d*7900/1e9) &&
            Number("F7")==1200 && cells["G8"].Value=="Лазерный труборез" &&
            Near(Number("E8"),Math.PI*(33.7-3)*3*550*7900/1e9),"Round, rectangular and circular hollow sections");
        profile.Marking+=" БЧ";
        Check(new BlankReportRow(new ProductionItem(profile){ProfileSectionMm2=670}) is {Detail:"ТСТ.006 БЧ - Труба"} measured &&
            Near(measured.MassKg,670d*1200*7900/1e9),"Measured section and no repeated БЧ");
        var another=profile.ForBranch(2);
        another.BodyName="Труба@/L = 1200 мм";
        var shortTube=profile.ForBranch(4);
        shortTube.TubeLengthMm=300;
        var combined=BlankReportRow.Build(new[]{profile,another,shortTube}.Select(r=>new ProductionItem(r)),default);
        Check(combined.Count==2 && combined.Single(r=>r.LengthMm==1200).Quantity==3 &&
            combined.Single(r=>r.LengthMm==300).Quantity==4 && profile.Quantity==1,
            "Same labelled blanks from different bodies must add up without merging lengths or changing the product");
        var solid=profile.ForBranch(profile.Quantity);
        solid.Material="Труба 40х40х2";
        solid.TubeLengthMm=210;
        var checkedProfile=new BlankReportRow(new ProductionItem(profile){VerifiedStock=solid,ProfileSectionMm2=293.7});
        Check(checkedProfile.Material=="Труба 40х40х2" && checkedProfile.LengthMm==210 &&
            Near(checkedProfile.MassKg,293.7*210*7900/1e9) && profile.Material=="Труба 60х60х3" &&
            profile.TubeLengthMm==1200,"Verified stock is local to the report, never written into the source row");
        var physical=sheet.ForBranch(sheet.Quantity);
        physical.Material="Лист 3";
        physical.ModelThickness=3;
        physical.Amount=new MaterialAmount(1,.1,7850);
        var checkedPlate=new BlankReportRow(new ProductionItem(sheet){VerifiedStock=physical,OutsideArea=.004});
        Check(checkedPlate.Material==bent.Material && checkedPlate.MassKg==null &&
            sheet.Spec.Thickness==2 && sheet.Amount.DensityKgM3==7900,"A sheet must not silently switch to a different body material");
        sheet.NoDrawing=true;
        Check(new BlankReportRow(first).Operation=="-","БЧ has priority over bends");
        var open=new CuttingDxf();
        open.Line(0,0,1,0);
        first.SetLayout(new ExportResult{Preview=open});
        Check(new BlankReportRow(first).MassKg==null,"Open outline must not fall back to the model or stale area");
        pipe.TubeLengthMm=null;
        Check(new BlankReportRow(new ProductionItem(pipe)) is {LengthMm:null,MassKg:null,Linear:true},
            "Missing length must not become a zero mass");
        var empty=new ProductionBatch(tree.Product);
        empty.WriteDocuments(folder,new ProductionOptions{BlankReport=true},default);
        Check(!empty.Output.Files.Any() && empty.Output.Errors.Count==1,"Empty product");
        Console.WriteLine("PASS: blank mass, outer contours, product quantities, processing and Excel filters.");
    }
}
