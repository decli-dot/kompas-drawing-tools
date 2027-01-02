using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using System.Threading;

namespace KompasDrawingTools;

// Minimal SpreadsheetML package. Runs offline on .NET Framework without Excel.
internal static class StockWorkbook
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static XElement El(string tag, params object[] content) => new(Main + tag, content);
    private static XAttribute A(string key, object value) => new(key, value);
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static XElement Link(int id,string type,string file) => new(Package+"Relationship",
        A("Id","rId"+id),A("Type",Rel.NamespaceName+"/"+type),A("Target",file));
    private static void Save(ZipArchive zip,string file,XElement data)
    {
        using var stream=zip.CreateEntry(file).Open();
        data.Save(stream,SaveOptions.DisableFormatting);
    }

    internal sealed class Book : IReportDocument
    {
        internal readonly IReadOnlyList<Page> Pages;
        internal readonly int Active;
        internal Book(IReadOnlyList<Page> pages,int active=0) => (Pages,Active)=(pages,active);
        public void Save(string path,CancellationToken token) => WritePages(path,Pages,token,Active);
    }

    internal static void Write(string path, ProductionBatch batch, CancellationToken token) =>
        Detailed(batch,token).Save(path,token);

    internal static Book Detailed(ProductionBatch batch,CancellationToken token)
    {
        var plan=batch.Plan!;
        var product=batch.Product;
        token.ThrowIfCancellationRequested();
        if (plan.Subset && batch.Items.Count>0 && batch.Items.All(i=>i.Row.Section==SpecificationSection.Materials))
        {
            var material=Supplies(plan,product,ReportFile.Caption(ReportKind.Material));
            if (plan.MissingModels>0) material.Heading(StockPlan.Incomplete(plan.MissingModels),13);
            if (plan.Variant.Length>0) material.Heading(plan.Variant,13);
            AppendReview(material,batch);
            return new Book(new[]{material});
        }
        var kind=plan.Subset ? ReportKind.Selected : ReportKind.Detailed;
        var pages=new List<Page> { Overview(batch,plan,product,ReportFile.Caption(kind)), Blanks(plan,product) };
        if (plan.Supplies.Count>0 || plan.Additional.Count>0) pages.Add(Supplies(plan,product));
        pages.Add(Boards(plan,product,token));
        pages.Add(Bars(plan,product,token));
        return new Book(pages);
    }

    internal static void WriteBlankReport(string path,ComponentRow product,IReadOnlyList<BlankReportRow> rows,
        CancellationToken token,StockPlan? plan=null,IReadOnlyList<RequirementGroup>? components=null,StockPlan? inspection=null,
        int missingModels=0) =>
        BlankReport(product,rows,token,plan,components,inspection,missingModels).Save(path,token);

    internal static Book BlankReport(ComponentRow product,IReadOnlyList<BlankReportRow> rows,
        CancellationToken token,StockPlan? plan=null,IReadOnlyList<RequirementGroup>? components=null,
        StockPlan? inspection=null,int missingModels=0)
    {
        bool suppliesOnly=rows.Count==0 && components is { Count: >0 };
        string description=suppliesOnly ? "В выбранных разделах нет заготовок. Откройте лист «Комплектующие»." :
            "Количество на изделие. Масса и длина на одну заготовку. Масса листа рассчитана по наружному контуру.";
        if (plan==null && missingModels>0) description=StockPlan.Incomplete(missingModels)+". "+description;
        var page=new Page(product,"Заготовки","Отчёт по заготовкам",
            description+(product.Variant.Length==0 ? "" : " "+product.Variant)+(plan==null?"":" "+plan.Summary+"."),
            new[]{9,46,12,67,27,23,30,60},
            "№ п/п","Деталь","Кол-во, шт","Материал","Масса заготовки материала, кг","Длина заготовки, мм","Вид обработки","Сведения")
            { FilterColumns="DG" };
        int number=0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            string information=row.Information(plan ?? inspection);
            bool warning=information.Contains("Вне раскроя") || !row.MassKg.HasValue;
            page.Row(Math.Max(InfoHeight(information,49),17*Math.Max(row.Detail.Length/38+1,row.Material.Length/61+1)));
            page.Num('A',++number,16);
            page.Text('B',row.Detail.Length==0 ? "н/д" : row.Detail);
            page.Num('C',row.Quantity,16);
            page.Text('D',row.Material.Length==0 ? "н/д" : row.Material);
            page.Num('E',row.MassKg,row.MassKg.HasValue ? 6 : 13);
            if (row.Linear) page.Num('F',row.LengthMm,row.LengthMm.HasValue ? 15 : 13);
            else page.Text('F',"-",16);
            page.Text('G',row.Operation,17);
            if (information!="") page.Text('H',information,warning ? 13 : 0);
        }
        var pages=new List<Page>{page};
        if (plan!=null)
        {
            pages.Add(Boards(plan,product,token));
            pages.Add(Bars(plan,product,token));
        }
        if (components is { Count: >0 })
        {
            var supplies=new Page(product,"Комплектующие","Комплектующие",
                components.Any(g=>g.Rows.Any(r=>r.Unit=="пласт."))
                    ? "На всё изделие. Число пластин EURO-лайт округлено вверх после суммирования по типоразмеру."
                    : "Потребность на всё изделие по выбранным разделам.",
                new[]{25,57,13,18,37},"Обозначение","Наименование","Ед.","Потребность","Сведения");
            SupplyRows(supplies,components);
            pages.Add(supplies);
        }
        return new Book(pages,suppliesOnly ? pages.Count-1 : 0);
    }

    private static int InfoHeight(string note,int width) =>
        Math.Min(405,Math.Max(24,18*note.Split('\n').Sum(s=>s.Length/width+1)+5));

    private static void SupplyRows(Page page,IEnumerable<RequirementGroup> groups)
    {
        foreach (var group in groups)
        {
            if (group.Rows.Count==0) continue;
            page.Heading(group.Title);
            foreach (var (row,detail) in group.SupplyLines)
            {
                bool warning=row.Pending>0 || row.Note!="" && row.Note!="По свойствам модели" &&
                    !(row.Unit=="пласт." && row.Quantity.HasValue);
                string note=row.SupplyNote;
                page.Row(Math.Max(InfoHeight(note,29),Math.Max(26,18*(row.Name.Length/44+1))),detail);
                page.Text('A',row.Code);
                page.Text('B',row.Name);
                page.Text('C',row.Unit);
                // SUBTOTAL(9) includes collapsed rows. An outer subtotal skips
                // this nested subtotal and counts the hose lengths only once.
                string? total=row.BySection.Length==0 ? null : $"SUBTOTAL(9,D{page.N+1}:D{page.N+row.BySection.Length})";
                page.Num('D',row.Quantity,row.Quantity==null ? 13 : row.Unit is "шт." or "пласт." ? 9 : 14,total);
                if (note!="") page.Text('E',note,warning?13:2);
            }
        }
    }

    internal static void WritePdo(string path,ProductionReports data,CancellationToken token) =>
        Pdo(data,token).Save(path,token);

    internal static Book Pdo(ProductionReports data,CancellationToken token)
    {
        var product=data.Product;
        var plan=data.Plan;
        var page=new Page(product,"Потребность","Отчёт ПДО",
            plan.Summary+" · Масса заготовок на изделие. Количество листов и хлыстов по раскрою. "+plan.Variant,
            new[]{68,22,15,15,23,54},"Материал и стандарт","Формат или длина, мм","Нужно","Ед.","Масса заготовок, кг","Сведения");
        foreach (var group in data.Groups.Where(g=>!g.Supply))
        {
            token.ThrowIfCancellationRequested();
            if (group.Rows.Count==0) continue;
            page.Heading(group.Title);
            foreach (var row in group.Rows)
            {
                page.Row(Math.Max(InfoHeight(row.Information,42),Math.Max(28,18*(row.Name.Length/55+1))));
                page.Text('A',row.Name);
                page.Text('B',row.Format);
                page.Num('C',row.Quantity,row.Quantity.HasValue ? group.Unit=="м" ? 14 : 9 : 13);
                page.Text('D',group.Unit);
                page.Num('E',row.Mass,row.Mass.HasValue?6:13);
                if (row.Information!="") page.Text('F',row.Information,13);
            }
            page.Row();
            page.Text('A',group.Missed>0?"Итого по размещённым, масса по всем заготовкам":"Итого по группе",4);
            page.Num('C',group.Quantity,group.Unit=="м" ? 14 : 9);
            page.Text('D',group.Unit);
            page.Num('E',group.Mass,group.Mass.HasValue?6:13);
        }
        if (data.Unknown>0 && data.KnownMass!=null)
        {
            page.Row();
            page.Text('A',"Масса заготовок с известными данными",4);
            page.Num('E',data.KnownMass,6);
        }
        page.Row();
        page.Text('A',"Масса всех заготовок",4);
        page.Num('E',data.Mass,data.Mass.HasValue?6:13);
        if (data.Unknown>0) page.Text('F',$"Без массы {data.Unknown} шт.",13);
        foreach (var warning in plan.FormatWarnings) page.Heading(warning.Note,13,40);
        if (!data.Groups.Any(g=>g.Supply && g.Rows.Count>0)) return new Book(new[]{page});
        var supplies=new Page(product,"Комплектация","Комплектация",
            "Количество на всё изделие. Одинаковые материалы суммируются по свойству модели до округления.",
            new[]{25,57,13,18,37},"Обозначение","Наименование","Ед.","Потребность","Сведения");
        SupplyRows(supplies,data.Groups.Where(g=>g.Supply));
        bool suppliesOnly=!data.Blanks.Any() && plan.Supplies.Count>0;
        return new Book(new[]{page,supplies},suppliesOnly ? 1 : 0);
    }

    private static void WritePages(string path,IReadOnlyList<Page> pages,CancellationToken token,int activePage=0)
    {
        using var output=File.Create(path);
        using var zip=new ZipArchive(output,ZipArchiveMode.Create);
        XNamespace types="http://schemas.openxmlformats.org/package/2006/content-types";
        XElement Part(string file,string type) => new(types+"Override",A("PartName","/xl/"+file+".xml"),
            A("ContentType","application/vnd.openxmlformats-officedocument."+type+"+xml"));
        Save(zip,"[Content_Types].xml",new XElement(types+"Types",
            new XElement(types+"Default",A("Extension","rels"),A("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(types+"Default",A("Extension","xml"),A("ContentType","application/xml")),
            new XElement(types+"Default",A("Extension","png"),A("ContentType","image/png")),
            Part("workbook","spreadsheetml.sheet.main"),Part("styles","spreadsheetml.styles"),
            pages.Select((p,i)=>Part("worksheets/sheet"+(i+1),"spreadsheetml.worksheet")),
            pages.Select((p,i)=>p.Images.Count==0 ? null : Part("drawings/drawing"+(i+1),"drawing"))));
        Save(zip,"_rels/.rels",new XElement(Package+"Relationships",Link(1,"officeDocument","xl/workbook.xml")));
        Save(zip,"xl/_rels/workbook.xml.rels",new XElement(Package+"Relationships",
            pages.Select((p,i)=>Link(i+1,"worksheet","worksheets/sheet"+(i+1)+".xml")),Link(pages.Count+1,"styles","styles.xml")));
        Save(zip,"xl/workbook.xml",El("workbook",new XAttribute(XNamespace.Xmlns+"r",Rel),
            El("bookViews",El("workbookView",A("activeTab",activePage))),
            El("sheets",pages.Select((p,i)=>El("sheet",A("name",p.Name),A("sheetId",i+1),new XAttribute(Rel+"id","rId"+(i+1))))),
            El("definedNames",pages.Select((p,i)=>El("definedName",A("name","_xlnm.Print_Titles"),A("localSheetId",i),"'"+p.Name+"'!$1:$3"))),
            El("calcPr",A("calcId",191029),A("calcMode","auto"),A("fullCalcOnLoad",1))));
        Save(zip,"xl/styles.xml",Styles());
        for (int i=0;i<pages.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            pages[i].SaveTo(zip,i+1);
        }
    }

    internal sealed class Page
    {
        internal readonly string Name;
        internal string FilterColumns="";
        internal int N;
        internal readonly List<(int Start,int End,byte[] Png)> Images=new();
        private readonly int[] widths;
        internal int ColumnWidth(int index) => widths[index];
        private readonly XElement data=El("sheetData");
        private readonly List<string> merges=new();
        private XElement row=null!;
        private bool outlined;
        private char Last => (char)('A'+widths.Length-1);

        internal readonly string Subtitle;
        internal readonly string[] Labels;
        internal Page(ComponentRow product,string name,string title,string subtitle,int[] widths,params string[] labels)
        {
            (Name,Subtitle,Labels)=(name,subtitle,labels);
            this.widths=widths;
            Heading(title,1,34);
            // Preserve the filter, frozen header and formula coordinates (first data row 4).
            ProductFields(product,subtitle);
            Row(32);
            for(int j=0;j<labels.Length;j++) Text((char)('A'+j),labels[j],3);
        }

        private void ProductFields(ComponentRow product,string subtitle)
        {
            int total=widths.Sum(),offset=0;
            int Boundary(int percent,int start,int limit)
            {
                int end=start;
                do { offset+=widths[end++]; } while(end<limit && 100*offset<total*percent);
                return end;
            }
            int first=Boundary(21,0,widths.Length-2),second=Boundary(49,first,widths.Length-1);
            string code="Обозначение изделия\n"+ReportFile.Designation(product);
            string name="Наименование изделия\n"+ReportFile.ProductTitle(product);
            int Height(string value,int start,int end)
            {
                int size=Math.Max(6,widths.Skip(start).Take(end-start).Sum()*4/5);
                return value.Split('\n').Sum(s=>1+s.Length/size)*16+10;
            }
            void Field(string value,int start,int end,int style)
            {
                char left=(char)('A'+start);
                Text(left,value,style);
                if(end-start>1) merges.Add($"{left}{N}:{(char)('A'+end-1)}{N}");
            }
            Row(Math.Min(408,Math.Max(Height(subtitle,second,widths.Length),
                Math.Max(Height(code,0,first),Height(name,first,second)))));
            Field(code,0,first,18);
            Field(name,first,second,18);
            Field(subtitle,second,widths.Length,2);
        }

        // Use the same cells and cached numeric results as the saved workbook.
        internal IEnumerable<string[]> PreviewRows()
        {
            foreach(var line in data.Elements().Skip(3))
            {
                var cells=new string[widths.Length];
                foreach(var cell in line.Elements(Main+"c"))
                {
                    int column=cell.Attribute("r")!.Value[0]-'A';
                    string text=cell.Element(Main+"is")?.Value ?? cell.Element(Main+"v")?.Value ?? "";
                    if(cell.Element(Main+"v")!=null && double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double value))
                    {
                        // Match the workbook number formats in Styles() without recalculating formulas.
                        string format=(int?)cell.Attribute("s") switch
                        {
                            5 or 9 or 11=>"0",
                            6 or 7 or 10 or 12=>"#,##0.0000",
                            14=>"0.0########",
                            15=>"0.0##",
                            _=>"0.#########"
                        };
                        text=value.ToString(format,CultureInfo.CurrentCulture);
                    }
                    cells[column]=text;
                }
                yield return cells;
            }
        }

        internal void Row(int height=24,bool detail=false)
        {
            row=El("row",A("r",++N),A("ht",height),A("customHeight",1));
            if (detail)
            {
                outlined=true;
                row.Add(A("outlineLevel",1));
            }
            data.Add(row);
        }
        internal void Text(char col,string value,int style=0)
        {
            row.Add(El("c",A("r",col.ToString()+N),A("s",style),A("t","inlineStr"),
                El("is",El("t",new string(value.Where(System.Xml.XmlConvert.IsXmlChar).ToArray())))));
        }
        internal void Num(char col,double? value,int style=6,string? formula=null)
        {
            if (!value.HasValue) { Text(col,"н/д",style);return; }
            row.Add(El("c",A("r",col.ToString()+N),A("s",style),formula==null?null!:El("f",formula),
                El("v",value.Value.ToString("G15",CultureInfo.InvariantCulture))));
        }
        internal void Merged(string value,int style,char last)
        {
            Text('A',value,style);
            merges.Add($"A{N}:{last}{N}");
        }
        internal void Heading(string value,int style=4,int height=26)
        {
            Row(Math.Max(height,(value.Length/125+1)*18));
            Merged(value,style,Last);
        }
        internal void Picture(byte[] png,int rows)
        {
            Images.Add((N,N+rows,png));
            for (int i=0;i<rows;i++) Row(18);
        }
        internal void SaveTo(ZipArchive zip,int id)
        {
            Save(zip,"xl/worksheets/sheet"+id+".xml",El("worksheet",new XAttribute(XNamespace.Xmlns+"r",Rel),
                El("sheetPr",outlined ? El("outlinePr",A("summaryBelow",0)) : null!,El("pageSetUpPr",A("fitToPage",1))),
                El("dimension",A("ref","A1:"+Last+N)),
                El("sheetViews",El("sheetView",A("showGridLines",0),A("workbookViewId",0),
                    El("pane",A("ySplit",3),A("topLeftCell","A4"),A("activePane","bottomLeft"),A("state","frozen")))),
                El("sheetFormatPr",A("defaultRowHeight",18),outlined ? A("outlineLevelRow",1) : null!),
                El("cols",widths.Select((w,i)=>El("col",A("min",i+1),A("max",i+1),A("width",w),A("customWidth",1)))),
                // Keep the whole row together when sorting by a visible column.
                // showButton=0 redirects clicks on the next arrow to the leftmost header.
                // Hide individual arrows without grouping the headers.
                data,FilterColumns.Length==0 ? null! : El("autoFilter",A("ref","A3:"+Last+N),
                    Enumerable.Range(0,widths.Length).Where(i=>FilterColumns.IndexOf((char)('A'+i))<0)
                        .Select(i=>El("filterColumn",A("colId",i),A("hiddenButton",1)))),
                El("mergeCells",A("count",merges.Count),merges.Select(m=>El("mergeCell",A("ref",m)))),
                El("pageMargins",A("left",.3),A("right",.3),A("top",.45),A("bottom",.45),A("header",.2),A("footer",.2)),
                El("pageSetup",A("paperSize",9),A("orientation","landscape"),A("fitToWidth",1),A("fitToHeight",0)),
                Images.Count==0 ? null! : El("drawing",new XAttribute(Rel+"id","rId1"))));
            if (Images.Count==0) return;
            XNamespace d="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
            XNamespace a="http://schemas.openxmlformats.org/drawingml/2006/main";
            var drawing=new XElement(d+"wsDr",new XAttribute(XNamespace.Xmlns+"xdr",d),new XAttribute(XNamespace.Xmlns+"a",a),
                new XAttribute(XNamespace.Xmlns+"r",Rel));
            var images=new XElement(Package+"Relationships");
            XElement Anchor(string name,int col,int r) => new(d+name,new XElement(d+"col",col),new XElement(d+"colOff",0),
                new XElement(d+"row",r),new XElement(d+"rowOff",0));
            for (int j=0;j<Images.Count;j++)
            {
                var (from,to,png)=Images[j];
                string file="plan"+id+"-"+(j+1)+".png";
                using (var stream=zip.CreateEntry("xl/media/"+file,CompressionLevel.NoCompression).Open())
                    stream.Write(png,0,png.Length);
                images.Add(Link(j+1,"image","../media/"+file));
                drawing.Add(new XElement(d+"twoCellAnchor",Anchor("from",0,from),Anchor("to",widths.Length,to),
                    new XElement(d+"pic",
                        new XElement(d+"nvPicPr",new XElement(d+"cNvPr",A("id",j+1),A("name",Name+" "+(j+1))),
                            new XElement(d+"cNvPicPr")),
                        new XElement(d+"blipFill",new XElement(a+"blip",new XAttribute(Rel+"embed","rId"+(j+1))),
                            new XElement(a+"stretch",new XElement(a+"fillRect"))),
                        new XElement(d+"spPr",new XElement(a+"prstGeom",A("prst","rect"),new XElement(a+"avLst")))),
                    new XElement(d+"clientData")));
            }
            Save(zip,"xl/worksheets/_rels/sheet"+id+".xml.rels",new XElement(Package+"Relationships",
                Link(1,"drawing","../drawings/drawing"+id+".xml")));
            Save(zip,"xl/drawings/drawing"+id+".xml",drawing);
            Save(zip,"xl/drawings/_rels/drawing"+id+".xml.rels",images);
        }
    }

    private static Page Overview(ProductionBatch batch,StockPlan plan,ComponentRow product,string title)
    {
        var page=new Page(product,"Потребность",title,
            plan.Summary+"     •     "+plan.Parameters,new[]{53,17,18,12,12,12,27},
            "Материал и стандарт","Формат, мм","Рабочий размер, мм","Деталей, шт.","Нужно","Ед.","Расчёт");
        if (plan.Variant.Length>0) page.Heading(plan.Variant,13);
        foreach (bool sheet in new[]{true,false})
        {
            var groups=plan.Groups.Where(g=>g.Sheet==sheet).ToList();
            if (groups.Count==0) continue;
            page.Heading(sheet?"Листовой прокат":plan.HasBeams ? "Трубы и фасонный прокат" : "Трубы");
            int first=page.N+1;
            foreach (var g in groups)
            {
                void Line(string format,string usable,int qty,int count,string note)
                {
                    page.Row(Math.Max(40,(g.Material.Length/45+1)*18));
                    page.Text('A',g.Material);
                    page.Text('B',format);page.Text('C',usable);
                    page.Num('D',qty,5);page.Num('E',count,9);page.Text('F',sheet?"лист":"хлыст");
                    page.Text('G',note,2);
                }
                if (sheet) Line(g.Format,g.Usable,g.Pieces,g.Count,plan.Edits?.Changed==true ? "Ручная правка" :
                    g.Minimum?"Минимум подтверждён":"Лучшая найденная раскладка");
                else foreach (var b in g.Bars.GroupBy(t=>t.Length).OrderBy(t=>t.Key))
                    Line(b.Key.ToString(),b.Key.ToString(),b.Sum(t=>t.Cuts.Count),b.Count(),
                        "Остаток "+ProductMaterial.Mm((double)b.Sum(t=>t.Remaining))+" мм");
            }
            int last=page.N;
            page.Row(26);page.Merged(sheet?"Итого листов":"Итого хлыстов",8,'C');
            page.Num('D',groups.Sum(g=>g.Pieces),9,last<first?null:$"SUM(D{first}:D{last})");
            page.Num('E',groups.Sum(g=>g.Count),9,last<first?null:$"SUM(E{first}:E{last})");
        }
        if (plan.Missed>0) page.Heading($"Неполный расчёт. Не размещено {plan.Missed} шт. Эти детали в итог не входят.",13);
        AppendReview(page,batch);
        page.Heading($"Координаты и схемы приведены на вкладках «Листы» и «{plan.BarsTitle}». При изменении состава или количества выполните раскрой заново.",2,32);
        return page;
    }

    private static void AppendReview(Page page,ProductionBatch batch)
    {
        if (batch.Plan!.Notes.Count==0 && batch.Items.All(i=>i.Issues.Count==0)) return;
        page.Heading("Проверить перед заказом",3);
        foreach (var (item,issues) in batch.Review())
        {
            if (issues.Length==0) continue;
            var row=item.Row;
            string description=row.Description;
            if (row.MissingLink && (row.Purchased || row.Section==SpecificationSection.Materials))
            {
                string material=StockPlan.Material(row);
                if (material.Length!=0 && material!=row.DisplayName) description+=" · "+material;
                description+=" · "+row.Quantity+" шт.";
            }
            foreach (var issue in issues)
                page.Heading(description+"  ·  "+issue.Description,issue.Level==IssueLevel.Recommendation?2:13);
        }
    }

    private static Page Blanks(StockPlan plan,ComponentRow product)
    {
        var page=new Page(product,"Заготовки","Заготовки",
            "Масса по исходной модели. Листы и хлысты посчитаны на всю группу. Их количество приведено в итоговых строках.",
            new[]{24,27,23,10,14,15,12,12,14,15},"Обозначение","Наименование","Габариты, мм","Кол., шт.",
            "Масса 1 шт., кг","Масса всего, кг","Листов, шт.","Хлыстов, шт.","Длина 1 шт., м","Длина всего, м");
        var all=plan.Groups.SelectMany(g=>g.Positions).ToArray();
        double? Sum(IEnumerable<(ProductionItem Item,int Quantity)> items,Func<ProductionItem,double?> get)
        {
            double? total=0;
            foreach (var (item,qty) in items) total+=get(item)*qty;
            return total;
        }
        foreach (var group in plan.Groups)
        {
            page.Heading(group.Name);
            int start=page.N+1;
            var positions=group.Positions.ToArray();
            foreach (var (item,qty) in positions)
            {
                var r=item.Row;
                page.Row(Math.Max(22,18*Math.Max((r.DisplayName.Length+21)/22,(r.ExportMarking.Length+18)/19)));
                page.Text('A',r.ExportMarking);page.Text('B',r.DisplayName);page.Text('C',item.Size);
                page.Num('D',qty,5);
                page.Num('E',r.Amount.Kg);page.Num('F',r.Amount.Kg*qty,7,$"D{page.N}*E{page.N}");
                if (!group.Sheet)
                {
                    page.Num('I',item.Length);
                    page.Num('J',item.Length*qty,7,$"D{page.N}*I{page.N}");
                }
            }
            int end=page.N;
            page.Row(25);page.Merged("Итого по группе",8,'C');
            page.Num('D',group.Pieces,9,$"SUBTOTAL(9,D{start}:D{end})");
            page.Num('F',Sum(positions,i=>i.Row.Amount.Kg),10,$"SUBTOTAL(9,F{start}:F{end})");
            page.Num(group.Sheet?'G':'H',group.Count,9);
            if (!group.Sheet) page.Num('J',Sum(positions,i=>i.Length),10,$"SUBTOTAL(9,J{start}:J{end})");
        }
        if (all.Length>0)
        {
            int last=page.N;
            page.Row(28);page.Merged("Всего размещено",3,'C');
            page.Num('D',all.Sum(i=>i.Quantity),11,$"SUBTOTAL(9,D4:D{last})");
            page.Num('F',Sum(all,i=>i.Row.Amount.Kg),12,$"SUBTOTAL(9,F4:F{last})");
            page.Num('G',plan.Sheets,11,$"SUM(G4:G{last})");page.Num('H',plan.Bars,11,$"SUM(H4:H{last})");
            page.Num('J',Sum(all.Where(i=>i.Item.CuttingRow.Spec.BarStock),i=>i.Length),12,$"SUBTOTAL(9,J4:J{last})");
        }
        foreach (var n in plan.Notes.Where(n=>n.Omitted && n.Item.Row.IsItem))
            page.Heading(n.Item.Row.Description+"   ·   "+n.Item.Row.Quantity+" шт.   ·   "+
                (n.Item.Row.Plate?.Description is string size ? size + " · " : "") + n.Note,13);
        return page;
    }

    private static Page Supplies(StockPlan plan,ComponentRow product,string title="Комплектация")
    {
        var p=new Page(product,"Комплектация",title,
            (plan.Subset ? "По выбранным позициям. " : "Количество на всё изделие. ") +
            "Одинаковые материалы суммируются по свойству модели до округления.",
            new[]{25,57,13,18,37},"Обозначение","Наименование","Ед.","Потребность","Сведения");
        SupplyRows(p,ProductionReports.Supplies(plan));
        if (plan.Additional.Count>0)
        {
            p.Heading("Детали вне раскроя листов и хлыстов");
            foreach (var item in plan.Additional)
            {
                var r=item.Row;
                string note=string.Join("\n",new[]{StockPlan.Material(item.CuttingRow),item.StockReason}.Where(s=>s!=""));
                bool metres=item.Choice?.Kind==BlankKind.SealProfile;
                p.Row(Math.Max(36,InfoHeight(note,29)));
                p.Text('A',r.ExportMarking);p.Text('B',r.DisplayName);p.Text('C',metres ? "м" : "шт.");
                p.Num('D',metres ? r.Quantity*item.Length : r.Quantity,metres ? 14 : 9);p.Text('E',note);
            }
        }
        return p;
    }

    private static Page Boards(StockPlan plan,ComponentRow product,CancellationToken token)
    {
        string[] labels={"№","Обозначение","Наименование","X, мм","Y, мм","По X, мм","По Y, мм","Поворот, °"};
        var p=new Page(product,"Листы","Раскладка листов",
            "X вдоль длины, Y вдоль ширины. Координаты нижнего левого угла габарита от края листа, мм. Поворот от DXF против часовой стрелки.",
            plan.HasCutouts ? new[]{8,24,27,16,16,16,16,14,13} : new[]{10,25,30,17,17,17,17,17},
            plan.HasCutouts ? labels.Concat(new[]{"В вырезе детали №"}).ToArray() : labels);
        Skipped(p,plan,true);
        foreach (var warning in plan.FormatWarnings) p.Heading(warning.Note,13,40);
        foreach (var (n,g,board) in plan.SheetLayouts())
        {
            token.ThrowIfCancellationRequested();
            p.Heading($"Лист {n}   /   {g.Name}   ·   рабочая зона {g.Usable} мм",4,32);
            p.Picture(StockDiagrams.Board(g,board),20);
            int k=0;
            foreach (var cut in board.Parts)
            {
                var r=cut.Shape.Item.Row;
                p.Row(Math.Max(20,17*(r.DisplayName.Length/25+1)));
                p.Num('A',++k,9);p.Text('B',r.ExportMarking);p.Text('C',r.DisplayName);
                p.Num('D',cut.X+StockPlan.Edge,15);p.Num('E',cut.Y+StockPlan.Edge,15);
                p.Num('F',cut.Shape.W,15);p.Num('G',cut.Shape.H,15);p.Num('H',cut.Shape.Angle,15);
                if (cut.Host!=null) p.Num('I',board.Parts.IndexOf(cut.Host)+1,9);
            }
            if (board.Parts.Any(part=>part.Host!=null))
            {
                p.Heading($"Лист {n}   /   Размещение в вырезах   ·   номера из таблицы выше",4,28);
                foreach (var view in StockDiagrams.CutoutViews(board))
                {
                    token.ThrowIfCancellationRequested();
                    p.Picture(view,15);
                }
            }
        }
        if (plan.Sheets==0) p.Heading("Размещённых листовых заготовок нет");
        return p;
    }

    private static void Skipped(Page page,StockPlan plan,bool sheet)
    {
        // Unknown stock stays in the overview and blanks. Lost supplies have
        // their own section, even if their name resembles a stock profile.
        foreach (var n in plan.Notes.Where(n=>n.Omitted && n.Item.Row.IsItem))
        {
            var spec=n.Item.CuttingRow.Spec;
            if (sheet ? !spec.Sheet : spec.Sheet || !spec.BarStock) continue;
            page.Heading($"Вне раскроя · {n.Item.Row.Description} · {n.Item.Row.Quantity} шт. · {n.Note}",13);
        }
    }

    private static Page Bars(StockPlan plan,ComponentRow product,CancellationToken token)
    {
        var p=new Page(product,plan.BarsTitle,(plan.HasBeams ? "Раскрой хлыстов" : "Раскрой труб"),
            $"Пропил {ProductMaterial.Mm(plan.Kerf)} мм между соседними отрезками. Начало и конец указаны от начала хлыста. Остаток приведён после последнего отрезка.",
            new[]{10,26,27,18,18,17,17,17},"№","Обозначение","Наименование","Длина, мм","Пропил до, мм","Начало, мм","Конец, мм","Остаток, мм");
        Skipped(p,plan,false);
        int n=0;
        foreach (var g in plan.Groups)
        foreach (var bar in g.Bars)
        {
            token.ThrowIfCancellationRequested();
            p.Heading($"Хлыст {++n}   /   {bar.Length} мм   ·   {g.Name}",4,30);
            p.Picture(StockDiagrams.Bar(bar,plan.Kerf),4);
            double x=0;
            for (int j=0;j<bar.Cuts.Count;j++)
            {
                var cut=bar.Cuts[j];
                double kerf=j==0 ? 0 : plan.Kerf;
                p.Row(Math.Max(20,17*(cut.Row.DisplayName.Length/23+1)));
                p.Num('A',j+1,9);p.Text('B',cut.Row.ExportMarking);p.Text('C',cut.Row.DisplayName);
                p.Num('D',cut.Millimeters,15);p.Num('E',kerf,15);
                x+=kerf;
                p.Num('F',x,15);x+=cut.Millimeters!.Value;p.Num('G',x,15);
                if (j==bar.Cuts.Count-1) p.Num('H',(double)bar.Remaining,10);
            }
        }
        if (n==0) p.Heading("На хлыстах нет заготовок");
        return p;
    }

    private static XElement Styles()
    {
        XElement Font(string color,int size,bool bold) => El("font",bold ? El("b") : null!,
            El("sz",A("val",size)),El("color",A("rgb","FF"+color)),El("name",A("val","Calibri")));
        XElement Fill(string color) => El("fill",El("patternFill",A("patternType","solid"),
            El("fgColor",A("rgb","FF"+color)),El("bgColor",A("indexed",64))));
        XElement Cell(int font,int fill,int num = 0,string align = "left",int indent=0) => El("xf",A("fontId",font),
            A("fillId",fill),A("borderId",0),A("numFmtId",num),A("xfId",0),A("applyNumberFormat",1),
            A("applyAlignment",1),A("applyFill",1),A("applyFont",1),
            El("alignment",A("horizontal",align),A("vertical","center"),A("wrapText",1),indent>0 ? A("indent",indent) : null!));
        return El("styleSheet",El("numFmts",A("count",3),El("numFmt",A("numFmtId",164),A("formatCode","#,##0.0000")),
            El("numFmt",A("numFmtId",165),A("formatCode","0.0########")),El("numFmt",A("numFmtId",166),A("formatCode","0.0##"))),
            El("fonts",A("count",5),Font("152F42",10,false),Font("FFFFFF",15,true),Font("FFFFFF",10,true),Font("0F5269",10,true),Font("8C4319",10,true)),
            El("fills",A("count",7),El("fill",El("patternFill",A("patternType","none"))),
                El("fill",El("patternFill",A("patternType","gray125"))),Fill("173F59"),Fill("236C7B"),Fill("DCEEF2"),Fill("EFF5F8"),Fill("FFF0DE")),
            El("borders",A("count",1),El("border",El("left"),El("right"),El("top"),El("bottom"),El("diagonal"))),
            El("cellStyleXfs",A("count",1),El("xf",A("fontId",0),A("fillId",0),A("borderId",0),A("numFmtId",0))),
            El("cellXfs",A("count",19),Cell(0,0),Cell(1,2),Cell(0,5),Cell(2,3,0,"center"),Cell(3,4),
                Cell(0,0,1,"right"),Cell(0,0,164,"right"),Cell(0,5,164,"right"),Cell(3,5),Cell(3,4,1,"right"),Cell(3,4,164,"right"),
                Cell(2,3,1,"right"),Cell(2,3,164,"right"),Cell(4,6),Cell(3,4,165,"right"),Cell(0,0,166,"right"),
                Cell(0,0,0,"center"),Cell(0,0,0,"left",1),Cell(3,5)),
            El("cellStyles",A("count",1),El("cellStyle",A("name","Normal"),A("xfId",0),A("builtinId",0))));
    }
}
