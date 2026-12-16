using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckSolidProfiles()
    {
        // The back face traverses the same lines and semicircle backwards.
        SolidProfile Make(bool reverse, double holeX = 15)
        {
            var p = new SolidProfile();
            if (reverse)
            {
                p.Circle((holeX, 10), 3);
                p.Arc((40, 10), 10, (40, 20), (50, 10), (40, 0));
                p.Line((40, 0), (0, 0));
                p.Line((0, 0), (0, 20));
                p.Line((0, 20), (40, 20));
            }
            else
            {
                p.Line((0, 0), (40, 0));
                p.Line((40, 20), (0, 20));
                p.Line((0, 20), (0, 0));
                p.Arc((40, 10), 10, (40, 0), (50, 10), (40, 20));
                p.Circle((holeX, 10), 3);
            }
            return p;
        }
        var front = Make(false);
        var back = Make(true);
        double area = 800 + 41 * Math.PI;
        Check(front.Check(back, area, area, 3, area * 3e-9) == "", "Reversed through cut");
        Check(front.Check(Make(true, 16), area, area, 3, area * 3e-9) != "", "Shifted hole");
        Check(front.Check(back, area, area, 3, area * 2e-9) != "" &&
            front.Check(back, area, area, 3, null) != "", "Missing or inconsistent volume");
        Check(front.Check(back, area, area + 1, 3, area * 3e-9) != "", "Blind pocket");
        back.Line((100,100), (130,100));
        Check(front.Check(back, area, area, 3, area * 3e-9) != "", "Unclosed reverse face");

        var a = Make(false);
        var b = Make(true);
        a.Ellipse((30, 10), (35, 10), (30, 13), 3, 5);
        b.Ellipse((30, 10), (30, 7), (25, 10), 5, 3);
        double net = area - 15 * Math.PI;
        Check(a.Check(b, net, net, 2, net * 2e-9) == "", "Reversed elliptical hole");
        var ellipse = a.Flat.Geometry.Single(c => c.Kind == "SPLINE");
        Check(ellipse.Weights.Length == 9 && SheetLayout.Sample(ellipse).All(p =>
            Math.Abs(Math.Pow((p.X-30)/5,2) + Math.Pow((p.Y-10)/3,2) - 1) < 1e-10),
            "Ellipse must be an exact rational spline");
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind=ComponentKind.Product });
        var row = data.Add(new ComponentRow { Kind=ComponentKind.Part, Material="Лист 2", ProfileKey=a.Key }, root).Item;
        Check(row.CanDxf && !row.Sheet && row.AvailableOptions == (ExportOptions.Mark | ExportOptions.DebugFragment),
            "Solid profile should allow marking and FRW without bending options");
        var changed = row.ForBranch(1);
        changed.ProfileKey = front.Key;
        data.Add(changed, root);
        Check(!row.CanDxf && row.FlatIssue != "", "Conflicting cuts on repeated bodies");
    }

    private static void CheckSpecificationReview(string folder)
    {
        var model = new SpecificationRows();
        var drawing = new SpecificationRows();
        model.Add(35, "50", "", "ВМ-50", "", "22,4 кг");
        drawing.Add(35, "50", "", "ВМ-50", "22.4", "кг");
        Check(!model.Differences(drawing).Any(), "Material amount in the note was missed");
        drawing.Add(35, "51", "", "ВМ-50", "", "1 кг");
        Check(model.Differences(drawing).Single().Contains("23,4 кг"), "Note quantity was not accumulated");

        model = new SpecificationRows();
        drawing = new SpecificationRows();
        model.Add(30, "3", "T.003$|$|", "Труба", "6", "");
        drawing.Add(20, "4", "T.003", "Труба", "6", "");
        string moved = model.Differences(drawing).Single();
        Check(moved.Contains("30 → CDW 20") && moved.Contains("A3D 6 · CDW 6") && !moved.Contains("нет строки"),
            "Section mismatch presented as missing parts");
        model.Add(25,"8","", @"Шайба C 12..\..\Users\Private\part.m3d", "1", "");
        Check(!string.Join("",model.Differences(drawing)).Contains("Private"), "A path leaked into the report");
        model.Add(35,"6","","Материал","","лист 20х25");
        Check(model.Differences(drawing).Any(d => d.Contains("количество не указано") && d.Contains("лист 20х25")),
            "Free-form note mistaken for a material amount");

        string root = Directory.CreateDirectory(Path.Combine(folder, "spec-fixture")).FullName;
        void Add(string path)
        {
            string file = Path.Combine(root,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "");
        }
        try
        {
            Add(@"КД\Бак\Т.001 СБ _ Бак.cdw");
            Add(@"КД\100.20.300.400.000СБ - Трубопровод.cdw");
            Add(@"КД\100.20.300.400.000-01ЭСБ - Другое исполнение.cdw");
            Add(@"КД\Т.001-01 _ Исполнение.cdw");
            Add(@"КД\Т.0010 - Другое.cdw");
            Add(@"архив\Т.001 - Старая копия.cdw");
            Add(@"КД\Т.002 _ Крышка.cdw");
            Add(@"Т.002 - Другая копия.cdw");
            var index = new SpecificationDrawings();
            index.Scan(root,default);
            Check(index.Find("Т.001").Single().EndsWith("СБ _ Бак.cdw") &&
                index.Find("100.20.300.400.000").Single().EndsWith("СБ - Трубопровод.cdw") &&
                index.Find("100.20.300.400.000-01").Length==1 &&
                index.Find("Т.002").Length == 2 && index.Find("Т.003").Length == 0, "Unsafe CDW search");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void CheckTubePassage()
    {
        // With 4k+2 segments the polygon reaches the extrema of only one
        // diameter. Model a complete tube and a solid cylinder after rebuild.
        PreviewMesh Mesh(int segments,int axis,float length,float bore)
        {
            var mesh=new PreviewMesh();
            foreach (float radius in bore>0 ? new[]{44.5f,bore} : new[]{44.5f})
            foreach (float z in new[]{0f,length})
            for (int i=0;i<segments;i++)
            {
                double a=2*Math.PI*i/segments;
                float x=(float)(radius*Math.Cos(a)), y=(float)(radius*Math.Sin(a));
                mesh.Points.Add(axis==0 ? new Vector3(z,x,y) : axis==1 ? new Vector3(y,z,x) : new Vector3(x,y,z));
            }
            for (int i=0;i<segments;i++)
            {
                int j=(i+1)%segments;
                void Strip(int a,int b) => mesh.Indices.AddRange(new[]{a+i,a+j,b+j,a+i,b+j,b+i});
                Strip(0,segments);
                if (bore>0)
                {
                    Strip(3*segments,2*segments);
                    Strip(2*segments,0);
                    Strip(segments,3*segments);
                }
                else if (i>0 && j>0)
                    mesh.Indices.AddRange(new[]{0,j,i,segments,segments+i,segments+j});
            }
            return mesh;
        }
        foreach (int segments in new[]{48,50,64,82,90,96})
        for (int axis=0;axis<3;axis++)
        foreach (int length in new[]{20,200})
        {
            var source=Mesh(segments,axis,length,41);
            source.CheckPassage(Mesh(segments+2,axis,length,40),ExportOptions.RemoveChamfers);
            try { source.CheckPassage(Mesh(segments,axis,length,0),ExportOptions.RemoveThreads); }
            catch (BlockedPassageException) { continue; }
            throw new InvalidOperationException($"Capped tube accepted: segments={segments}, axis={axis}, length={length}");
        }
        Console.WriteLine("PASS: open and capped tube meshes across six tessellations, three axes and two lengths.");
    }

    private static void CheckFabrication(string folder)
    {
        CheckTubePassage();
        CheckSolidProfiles();
        CheckBendSide();
        CheckFlanges(folder);
        CheckSpecificationReview(folder);
        CheckBlankAndAnalysis(folder);
        foreach (string sign in new[] { "x", "Х", "×", "х", "X" })
        {
            var plate = PlateBlank.Parse($"Пластина@/Лист$d2,5х1500х3000$@/ 40,5{sign}120.5 S = 2,5 мм");
            Check(plate != null && plate.Length == 40.5 && plate.Width == 120.5 &&
                plate.Thickness == 2.5 && plate.Outline().Closed, "Stock format confused with plate, or swapped axes");
        }
        foreach (string invalid in new[] { "Лист 2х1500х3000", "X@/L = 34 мм", "X@/0x10 S=1",
            "X@/10x10 S=0", "X@/10x10 S=1@/other", "X@/10x10 S=1.2.3", "X@/10x10" })
            Check(PlateBlank.Parse(invalid) == null, "Unsafe plate name " + invalid);

        var blank = PlateBlank.Parse("Пластина@/Лист@/120 x 80 S=2")!;
        Check(blank.Fits(80,120,2) && blank.Fits(120,80,2) && !blank.Fits(80,120,3) &&
            !blank.Fits(80,119.99,2), "Profile dimensions must match the structural plate data");
        var planes = new List<PlateBlank.Plane>();
        void Pair(int axis, double distance, double area)
        {
            foreach (double offset in new[] { 0, distance })
            {
                var m = new double[16];
                m[8+axis] = offset == 0 ? -1 : 1;
                m[12+axis] = 123 + offset;
                planes.Add(new PlateBlank.Plane(area, m));
            }
        }
        Pair(0,80,240);
        Pair(1,2,9600);
        Pair(2,120,160);
        Check(blank.Matches(planes, 6, .0000192) && !blank.Matches(planes, 7, .0000192) &&
            !blank.Matches(planes, 6, .0000191) && !blank.Matches(planes, 6, null) &&
            !PlateBlank.Parse("X@/60х160 S=2")!.Matches(planes, 6, .0000192),
            "A caption or a bounding box cannot certify a plate");
        var tree = new AssemblyComposition();
        var root = tree.Add(new ComponentRow { Kind = ComponentKind.Product });
        var first = new ComponentRow { Kind = ComponentKind.Body, BodyName = "P", Plate = blank,
            Material = "Лист 2", NoDrawing = true, Rectangle = true };
        tree.Add(first, root);
        Check(first.CanDxf && !first.AvailableOptions.HasFlag(ExportOptions.BendAngles), "Straight plate options");
        var cut = first.ForBranch(1);
        cut.Rectangle = false;
        tree.Add(cut, root);
        Check(!first.CanDxf && first.Warning.Length > 0, "Ignored a conflicting occurrence");

        // Model an annular end in the XY plane. The same diagonal in a solid
        // cap hits the centre even when it is exactly on a triangle edge.
        PreviewMesh Ring(float inner)
        {
            var mesh = new PreviewMesh();
            foreach (float r in new[] { 10f, inner })
                mesh.Points.AddRange(new[] { new Vector3(-r,-r,0), new Vector3(r,-r,0),
                    new Vector3(r,r,0), new Vector3(-r,r,0) });
            for (int i=0; i<4; i++)
            {
                int j=(i+1)%4;
                mesh.Indices.AddRange(new[] {i,j,j+4,i,j+4,i+4});
            }
            return mesh;
        }
        var open = Ring(6);
        var rebuilt = Ring(7);
        open.CheckPassage(rebuilt, ExportOptions.Tube);
        rebuilt.Indices.AddRange(new[] {4,5,6,4,6,7});
        bool blocked = false;
        try { open.CheckPassage(rebuilt, ExportOptions.RemoveThreads); }
        catch (UserInputException ex) { blocked = ex.Message.Contains("Убрать резьбу"); }
        Check(blocked, "Suppression capped a through bore");

        CuttingDxf Folded(int sign)
        {
            var f = blank.Outline();
            f.Circle(23,40+sign*12,5);
            f.Bend(0,40+sign*20,120,40+sign*20);
            return f;
        }
        var left=Folded(1);
        var right=Folded(-1);
        Check(FlatComparison.Mirrored(left,right) && !FlatComparison.Mirrored(left,left), "Handed versions");
        right.Circle(15,10,4);
        Check(!FlatComparison.Mirrored(left,right), "Additional hole ignored");

        var duplicateBatch = new ProductionBatch(new ComponentRow());
        ProductionItem Laser(string code, string geometry, CuttingDxf profile, string material = "Лист 3 ГОСТ 19903-2015;08Х18Н10 ГОСТ 7350-77")
        {
            var item = new ProductionItem(new ComponentRow { Kind = ComponentKind.Part, Marking = code, Material = material })
                { Geometry = geometry, Layout = new ExportResult { Preview = profile } };
            duplicateBatch.Items.Add(item);
            return item;
        }
        var firstCut = Laser("Т.01", "first", left);
        var sameCut = Laser("Т.02", "second", Folded(1));
        var otherCut = Laser("Т.03", "third", right);
        var thicker = Laser("Т.04", "fourth", Folded(1), "Лист 4 ГОСТ 19903-2015;08Х18Н10 ГОСТ 7350-77");
        duplicateBatch.CheckDuplicates();
        bool Matched(ProductionItem i) => i.Issues.Any(x => x.StartsWith("Совпадает контур реза"));
        Check(Matched(firstCut) && Matched(sameCut) && !Matched(otherCut) && !Matched(thicker),
            "Cut comparison must respect holes and material even when 3D signatures differ");

        var a = new SpecificationRows();
        var b = new SpecificationRows();
        a.Add(15,"6","ТСТ.10-01ЭСБ","Подсборка","1","");
        b.Add(15,"6","ТСТ.10-01 СБ","Подсборка","1","");
        a.Add(35,"1","","Кабель","12,5","мм");
        a.Add(35,"1","","Кабель","7.5","мм");
        b.Add(35,"8","","Кабель","20","мм");
        Check(!a.Differences(b).Any(), "Quantity of collapsed members or renamed position");
        a.Add(25,"2","","","4","");
        b.Add(25,"2","","","4","");
        b.Add(25,"3","","Шайба","4","");
        Check(a.MissingNames(b).Count()==1 && a.Differences(b).Single().Contains("Шайба") &&
            SpecificationRows.MatchesCode("ТСТ.01 СБ","ТСТ.01") &&
            SpecificationRows.MatchesCode("ТСТ.01СБ","ТСТ.01") &&
            SpecificationRows.MatchesCode("ТСТ.01$|$|ЭСБ","ТСТ.01") &&
            !SpecificationRows.MatchesCode("ТСТ.01МД","ТСТ.01") &&
            !SpecificationRows.MatchesCode("ТСТ.01-01СБ","ТСТ.01") &&
            !SpecificationRows.MatchesCode("ТСТ.01-01 СБ","ТСТ.01"), "Ambiguous specification match");
        a.Add(20,"4","ТСТ.02","Профиль Труба 20х2","2","");
        b.Add(20,"4","ТСТ.02","Профиль","2","");
        Check(b.UniqueName("ТСТ.02")=="Профиль" && b.UniqueName("")==null, "Unsafe documentation name");
        b.Add(35,"1","","Кабель","1","м");
        Check(a.Differences(b).Count()==2, "Mixed material units");
        Check(new ProductionItem(new ComponentRow {Kind=ComponentKind.Part, Standard=true, Name="PLib_0",
            NameFromFile=true}).Issues.Any(), "Silent file-name fallback");

        foreach (bool reverse in new[] { false, true })
        {
            var data = new AssemblyComposition();
            var product = data.Add(new ComponentRow {Kind=ComponentKind.Product, Name="Изделие"});
            foreach (int n in reverse ? new[]{3,2,1} : new[]{1,2,3})
            {
                data.Add(new ComponentRow {Kind=ComponentKind.Body, BodyName="Шланг", SectionName="Материалы",
                    BodyId=n, Name="Шланг", Material="Шланг", Quantity=n==2 ? 2 : 1,
                    Amount=new MaterialAmount(n*.1,n*.0001,metres:n*.25)},product);
            }
            var rows=data.Rows.Skip(1).ToArray();
            var total=data.MaterialTotal(rows[0]);
            Check(rows.Length == 3 && Math.Abs(total.Kg!.Value-.8)<1e-12 &&
                Math.Abs(total.M3!.Value-.0008)<1e-12 && total.Metres==2, "Occurrence amount lost or counted twice");
            var batch=new ProductionBatch(data.Product);
            foreach (var row in rows) batch.Items.Add(new ProductionItem(row));
            foreach (bool volume in new[] { true, false })
            {
                batch.PlanStock(new ProductionOptions { Subset=reverse, Volume=volume },default);
                string path=Path.Combine(folder,$"stock-{reverse}-{volume}.xlsx");
                StockWorkbook.Write(path,batch,default);
                using var file=new ZipArchive(File.OpenRead(path),ZipArchiveMode.Read);
                using var page=file.GetEntry("xl/worksheets/sheet3.xml")!.Open();
                XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var cells=XDocument.Load(page).Descendants(ns+"row").Single(r=>r.Value.Contains("Шланг"))
                    .Elements(ns+"c").ToDictionary(c=>((string)c.Attribute("r")!)[0]);
                Check(cells['C'].Value=="м" && double.Parse(cells['D'].Value,CultureInfo.InvariantCulture)==2,
                    "Hose length must be numeric, aggregated and independent of the default material unit");
            }
        }
    }
}
