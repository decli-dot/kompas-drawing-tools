using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckFlatReuse(ProductionItem sheet)
    {
        var row=sheet.Row;
        var tree=new AssemblyComposition();
        var cache=tree.Flats;
        var basic=sheet.Layout!;
        var full=new ExportResult { Preview=basic.Preview };
        cache.Put(row,ExportOptions.None,false,basic);
        cache.Put(row,ExportOptions.Mark,true,full);
        Check(cache.Find(row,ExportOptions.None,false)==basic &&
            cache.Find(row,ExportOptions.Mark|ExportOptions.DebugFragment,true)==full &&
            cache.Find(row,ExportOptions.None,true)==null &&
            cache.Find(row,ExportOptions.Mark,false)==null &&
            cache.Find(row,ExportOptions.Sheet,true)==null &&
            new AssemblyComposition().Flats.Find(row,ExportOptions.None,false)==null,
            "Mixing stamps, debug setting, assembly or details in the flat cache");
        row.Stamp++;
        Check(cache.Find(row,ExportOptions.None,false)==null && cache.Find(row,ExportOptions.Mark,true)==null,
            "Stale cached flat after a model update");
        row.Stamp--;
        cache.Put(row,ExportOptions.None,false,basic);
        row.Embodiment++;
        Check(cache.Find(row,ExportOptions.None,false)==null,"Stale cached flat after changing embodiment");
        row.Embodiment--;
        cache.Put(row,ExportOptions.None,false,basic);
        row.BodyId++;
        Check(cache.Find(row,ExportOptions.None,false)==null,"Stale cached body");
        row.BodyId--;
        cache.Put(row,ExportOptions.None,false,basic);
        for (int j=0;j<100;j++) cache.Put(new ComponentRow(),ExportOptions.None,false,basic);
        Check(cache.Find(row,ExportOptions.None,false)==null,"Sheet cache must be bounded");
        full.Warnings.Add("Missing bend");
        cache.Put(row,ExportOptions.Mark,true,full);
        Check(cache.Find(row,ExportOptions.Mark,true)==null,"Cached incomplete result");
    }

    private static void CheckTubeSizes()
    {
        var tube=new ComponentRow { Material="Труба 76х6х1500 кр-04Х18Н10",TubeLengthMm=200 };
        var good=new ExportResult();
        KompasAssembly.DescribeTube(tube,"68","76",(76,6,200),good);
        Check(good.TubeComparison.Contains("по материалу") && good.Warnings.Single().Contains("Габариты изменились"),
            "Matching pipe should still report a diameter change");
        var wrong=new ExportResult();
        KompasAssembly.DescribeTube(tube,"76","76",(76,5.8,199),wrong);
        Check(wrong.Warnings.Count==2 && wrong.TubeComparison.Contains("задано") &&
            wrong.Warnings.Any(w=>w.Contains("Длина")),"Bore and length mismatches");
        var unknown=new ExportResult();
        KompasAssembly.DescribeTube(tube,"76","76",null,unknown);
        Check(unknown.Warnings.Single().Contains("не подтверждено"),"Do not infer a bore from a bounding box");
    }

    private static void CheckGapPreview(StockPlan plan,string folder)
    {
        var product=new ComponentRow { Kind=ComponentKind.Product, Marking="ТСТ.001", Name="Проба" };
        using var dialog=new SheetLayoutPreview(plan,product,folder) { Opacity=0 };
        dialog.Show();
        var controls=Descendants(dialog).ToArray();
        var parts=controls.OfType<ListBox>().Single();
        Check(parts.ItemHeight==dialog.Dp(54) && parts.IndexFromPoint(5,dialog.Dp(40))==0,
            "First open must size the part list before any resize");
        var apply=controls.OfType<Button>().Single(c=>c.AccessibleName=="Пересчитать раскрой с новым зазором");
        var gap=controls.OfType<NumericUpDown>().Single(c=>c.AccessibleName=="Зазор между деталями, мм");
        var export=controls.OfType<Button>().Single(c=>c.Text=="Выгрузить DXF");
        void Click()
        {
            apply.PerformClick();
            var timer=Stopwatch.StartNew();
            while (!gap.Enabled && timer.Elapsed.TotalSeconds<10) { Application.DoEvents(); Thread.Sleep(5); }
            Check(gap.Enabled && export.Enabled,"Gap calculation did not finish");
        }
        gap.Value=3.1m;
        Check(!export.Enabled && apply.Enabled,"Pending gap must not export the old plan");
        Click();
        var revised=dialog.ActivePlan;
        Check(revised.Sheets==2 && revised.Gap==3.1 && plan.Sheets==1 && plan.Gap==3,
            "Recalculation must preserve the original plan");
        var path=Path.Combine(folder,"revised.kdtcut");
        dialog.SaveLayout(path);
        Check(SheetLayoutFile.Read(path).Gap==3.1 && revised.Edits!.IsSaved,"Wrong gap saved");
        var batch=new ProductionBatch(product);
        var target=Path.Combine(folder,"with-gap");
        try
        {
            batch.WritePreview(target,revised,default);
            Check(batch.Output.Files.Count==2 && !batch.Output.Errors.Any(),"Wrong number of sheets after changing gap");
        }
        finally
        {
            foreach (string file in batch.Output.Files) File.Delete(file);
            if (Directory.Exists(target))
            {
                foreach (var sub in Directory.GetDirectories(target)) Directory.Delete(sub);
                Directory.Delete(target);
            }
        }
        Click();
        Check(dialog.ActivePlan==plan && gap.Value==3 && plan.Edits!.FileName==null,"Return to prior gap");
        Click();
        Check(dialog.ActivePlan==revised && revised.Edits!.FileName==path && gap.Value==3.1m,
            "Keep each variant's save path");
        Click();
        dialog.SaveLayout(path);
        Check(plan.Edits!.IsSaved && revised.Edits!.FileName==null && revised.Edits.Unsaved &&
            SheetLayoutFile.Read(path).Gap==3, "A shared Save As must detach the previous owner");
        Click();
        var status=controls.OfType<Label>().Single(c=>c.AccessibleName=="Состояние раскроя");
        Check(status.Text=="Правки не сохранены" && revised.Edits!.FileName==null,
            "Returning to a displaced project must require Save As");
        controls.OfType<CheckBox>().Single(c=>c.Text=="Ручная правка").Checked=true;
        foreach (var width in new[]{729,950,1049,1050,1100,1200,1220,1400})
        {
            dialog.ClientSize=new System.Drawing.Size(dialog.Dp(width),dialog.Dp(550));
            Check(status.Visible && status.Width>=dialog.Dp(175) && status.Bottom<=status.Parent!.Height &&
                status.Parent.Controls.Cast<Control>().Where(c=>c!=status && c.Visible)
                    .All(c=>!c.Bounds.IntersectsWith(status.Bounds)), "Clipped layout status at "+width);
        }
        dialog.Close();
        Console.WriteLine("PASS: sheet cache, tube section checks, gap switch, save and DXF.");
    }
}
