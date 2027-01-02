using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckOrderOptions(string folder)
    {
        CheckModelLinks(folder);
        var tree=new AssemblyComposition();
        var root=tree.Add(new ComponentRow { Kind=ComponentKind.Product,Marking="Т.000",Name="Заказ" });
        var assembly=tree.Add(new ComponentRow { Kind=ComponentKind.Assembly,Marking="Т.010",Quantity=2 },root);
        var plain=tree.Add(new ComponentRow { Kind=ComponentKind.Part,Marking="Т.001",Quantity=2 },root);
        ComponentRow Shared(int n)=>new() { Kind=ComponentKind.Part,Marking="Т.002",Name="Лист",
            Sheet=true,Material="Лист 2 ГОСТ 19903-2015;Ст3",Quantity=n };
        tree.Add(Shared(4),assembly);
        var sheet=tree.Add(Shared(3),root).Item;
        var pairs=SpecificationAlternative.Match(tree,new[]{(1,"Т.001","Доп. замена на поз. 7"),
            (1,"Т.001","Доп. замена на поз. 7"),(7,"Т.010 СБ","")});
        Check(pairs.Count==1 && pairs[0].Replacement==assembly.Item,"Repeated specification entries");
        using (var choice=ProductionDialog.Alternatives(tree,pairs))
        {
            choice.Opacity=0;
            choice.Show();
            choice.Size=choice.MinimumSize;
            var grid=Descendants(choice).OfType<WorkshopGrid>().Single();
            var cell=(DataGridViewComboBoxCell)grid[2,0];
            Check(!cell.ReadOnly && grid[0,0].ReadOnly && grid[1,0].ReadOnly,"Only the alternative can be edited");
            cell.Value=cell.Items[1];
            choice.AcceptButton!.PerformClick();
            Check(choice.Tag is string[] omitted && omitted.Single()==assembly.Item.Key && tree.Omitted.Length==0,
                "Alternative dialog changed the original assembly or returned the wrong key");
        }
        Check(SpecificationAlternative.Match(tree,new[]{(1,"Т.001","Другой текст")}).Count==0,"Unrelated notes");
        Reject(()=>SpecificationAlternative.Match(tree,new[]{(1,"Т.001","Замена на поз. 9")}));
        Reject(()=>SpecificationAlternative.Match(tree,new[]{(1,"Т.001","Замена на поз. 1")}));
        var selected=tree.ExceptBranches(new[]{assembly.Item.Key});
        selected.CheckCurrent(tree);
        Check(selected.Rows.Single(r=>r.Marking=="Т.002").Quantity==3 && sheet.Quantity==7 &&
            selected.Rows.Any(r=>r.Marking=="Т.001") && selected.ExceptBranches(Array.Empty<string>())==tree,
            "A common component must survive in the other branch");
        Check(tree.ExceptBranches(new[]{plain.Item.Key}).Rows.Single(r=>r.Marking=="Т.002").Quantity==7,
            "Alternative changed an unrelated quantity");
        var options=new ProductionOptions();
        using(var dialog=ProductionDialog.Formats(tree.Rows,options))
        {
            dialog.Opacity=0;
            dialog.Show();
            var scope=Descendants(dialog).OfType<ComboBox>().Single(c=>c.AccessibleName=="Материал листа");
            var preset=Descendants(dialog).OfType<ComboBox>().Single(c=>c.AccessibleName=="Формат листа");
            preset.SelectedIndex=3;
            scope.SelectedIndex=1;
            preset.SelectedIndex=preset.Items.Count-1;
            var w=Descendants(dialog).OfType<NumericUpDown>().Single(c=>c.AccessibleName=="Ширина, мм");
            var l=Descendants(dialog).OfType<NumericUpDown>().Single(c=>c.AccessibleName=="Длина, мм");
            Check(dialog.Controls.Cast<Control>().Where(c=>c.Visible).All(c=>dialog.ClientRectangle.Contains(c.Bounds)) &&
                Math.Abs(dialog.ClientSize.Width-dialog.Dp(670))<=1, "Sheet format controls exceed dialog bounds");
            w.Value=10;
            Check(!((Button)dialog.AcceptButton!).Enabled,"Invalid dimensions must disable Apply immediately");
            dialog.AcceptButton!.PerformClick();
            Check(options.Formats.Length==0 && dialog.Visible,"Invalid width committed");
            w.Value=2000;l.Value=1000;
            Check(((Button)dialog.AcceptButton).Enabled,"Correcting dimensions must re-enable Apply");
            dialog.AcceptButton.PerformClick();
        }
        var spec=sheet.Spec.StockKey;
        Check(SheetFormat.Find(options.Formats,spec)?.Width==1000 &&
            SheetFormat.Find(options.Formats,spec)?.Length==2000 && SheetFormat.Find(options.Formats,"other")?.Width==1500,
            "Custom material choice and common format");
        Check(!SheetFormat.Valid(new[]{new SheetFormat("",1,3)}) &&
              !SheetFormat.Valid(new[]{new SheetFormat("",2000,double.NaN)}) &&
              !SheetFormat.Valid(options.Formats.Concat(options.Formats).ToArray()),"Invalid formats");
        var flat=new CuttingDxf();
        flat.Line(0,0,120,0);flat.Line(120,0,120,40);flat.Line(120,40,0,40);flat.Line(0,40,0,0);
        ProductionItem Item(ComponentRow row)
        {
            var item=new ProductionItem(row);
            item.SetLayout(new ExportResult { Preview=flat });
            return item;
        }
        var known=Shared(1);
        known.Marking="Т.003";
        known.Material="Лист 2х750х1200 ГОСТ 19903-2015;Ст3";
        var alternate=Shared(1);
        alternate.Material="Лист 2х1000х2000 ГОСТ 19903-2015;Ст3";
        var incomplete=Shared(1);
        incomplete.Material="Лист 3";
        var bought=Shared(1);
        bought.Standard=true;
        var rows=new[]{incomplete,bought,sheet,sheet.ForBranch(2)};
        var none=Array.Empty<SheetFormat>();
        Check(SheetFormat.Missing(rows,none).Single()==sheet &&
              SheetFormat.Missing(rows,options.Formats).Length==0 &&
              SheetFormat.Missing(rows,new[]{new SheetFormat("",1500,3000)}).Length==0 &&
              SheetFormat.Missing(rows.Append(known).ToArray(),none).Length==0 &&
              SheetFormat.Missing(rows.Concat(new[]{known,alternate}).ToArray(),none).Single()==sheet,
              "Ask once per usable stock only if neither selected nor uniquely inferred");
        var mixed=StockPlan.Make(new[]{Item(sheet),Item(known)},tree.Rows,options,default);
        Check(mixed.Groups.Count==2 && mixed.Groups.Any(g=>g.Width==750) && mixed.Groups.Any(g=>g.Width==1000),
            "Model dimensions must take precedence");
        var items=new[]{Item(sheet)};
        var plan=StockPlan.Make(items,tree.Rows,options,default);
        var edits=new SheetEdits(plan);
        Check(plan.Sheets==1 && plan.Missed==0 && edits.Matches(items,options) &&
            !edits.Matches(items,new ProductionOptions()) &&
            plan.WithGap(5,Array.Empty<SheetEdits>(),default).Groups.Single().Width==1000,
            "Edits must stay with their format across gap changes");
        string path=Path.Combine(folder,"sheet-size.kdtcut");
        edits.Save(path,tree.Product);
        var project=SheetLayoutFile.Read(path);
        Check(SheetFormat.Same(project.Formats!,options.Formats),"Project did not preserve sheet sizes");
        var fresh=StockPlan.Make(new[]{Item(sheet)},tree.Rows,new ProductionOptions { Formats=project.Formats! },default);
        SheetEdits.Open(fresh,project,path,default,false);
        var blocked=new ComponentRow { Kind=ComponentKind.Body, Name="Труба $d 30х30x3 ГОСТ 8639;10 ГОСТ 13663 $",
            Material="Труба 30х30х3;10", TubeLengthMm=125, Problem="Ошибка в модели",Quantity=2 };
        tree.Add(blocked,root);
        tree.Add(new ComponentRow { Kind=ComponentKind.Part,Marking="Т.005",FileName=@"Z:\А\Муфта.m3d",
            MissingLink=true,Problem="Нет файла модели" },root);
        tree.ExplainMissingLinks();
        var issue=StockPlan.Make(new[]{new ProductionItem(blocked)},tree.Rows,options,default);
        Check(issue.Missed==2 && issue.Notes.Single().Note.Contains("Т.005") &&
            !issue.Details.Contains("Не определены сечение") && !ExportFiles.Stem(blocked).Contains("$") &&
            !ExportFiles.Stem(blocked).Contains("_  _") && blocked.Name.Contains("$d"),"Link diagnostics and raw identity");
        Console.WriteLine("PASS: sheet format choices, stock priority, layout persistence, alternatives and link diagnostics.");
    }
}
