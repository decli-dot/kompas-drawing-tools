using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckDxfMaterialNames(string dir)
    {
        var plain=ExportNaming.Default;
        var names=new ExportNaming("",0,true);
        var grade=new ExportNaming("{марка}",0,true);
        ComponentRow Sheet(string material)=>new() { Kind=ComponentKind.Part,Sheet=true,Material=material,
            Marking="А.001-01",Name="Полка",Quantity=2 };
        var stainless=Sheet("Лист$d3х1000х2000 ГОСТ 19903-2015;08Х18Н10(AISI 304) ГОСТ 5582-75$");
        var patterned=Sheet("Лист с чечевичным рифлением-5х1000х2000 Сталь 08Х18Н10(AISI 304) ГОСТ 8568-77");
        var original=plain.Stem(stainless);
        Check(original.Contains("08Х18Н10 (AISI 304)") && names.Stem(stainless)=="Лист 3 _ нерж _ А.001-01 _ Полка _ 2 шт" &&
            grade.Stem(patterned)=="чечевица" && grade.Stem(Sheet("Лист 2;Ст3 с чечевичным рифлением"))=="чечевица" &&
            grade.Stem(Sheet("Лист 2;Сталь 08Х18Н10"))=="нерж" && grade.Stem(Sheet("Лист 2;AISI 304"))=="нерж",
            "DXF aliases belong only to the material field, and the finish takes precedence");
        foreach(string raw in new[]{"Ст3","ст3СП","09Г2С","Сталь 09Г2С ГОСТ 6713-2021"})
            Check(grade.Stem(Sheet("Лист 4;"+raw))=="черняга","Carbon steel alias "+raw);
        foreach(string raw in new[]{"Ст3пс","Сталь 10","09Г2С-12","08Х18Н10Т","AISI 304L","Ст30"})
        {
            var row=Sheet("Лист 4;"+raw);
            row.Name="Ст3 с чечевичным рифлением";
            Check(names.Stem(row)==plain.Stem(row),"Do not match other grades or the part title "+raw);
        }
        var iges=new ComponentRow {Kind=ComponentKind.Part,Material="Труба 42x3;09Г2С"};
        var options=new ProductionOptions { Naming=names,Levels=new[]{2} };
        Check(grade.Stem(iges)=="09Г2С" && options.Folder(dir,stainless)==Path.Combine(dir,"08Х18Н10 (AISI 304)") &&
            ExportFiles.Stem(stainless)==original && stainless.Spec.Grade=="08Х18Н10 (AISI 304)",
            "Keep folders, IGES, reports and the source material unchanged");
        var a=new ExportChoice(Sheet("Лист 3;Ст3"),false,true,ExportOptions.DebugFragment);
        var b=new ExportChoice(Sheet("Лист 3;09Г2С"),false,true);
        var targets=new ExportTargets(new[]{a,b},dir,new ProductionOptions {Naming=names},false);
        Check(targets[a].Stem.Contains("черняга") && targets[b].Stem==targets[a].Stem+" (1)",
            "Reserve suffixes for different grades with identical DXF aliases");
        var group=new StockGroup("Полная строка",1000,2000);
        group.Items.Add(new ProductionItem(patterned));
        Check(names.SheetMaterial(group)=="Лист 5 _ чечевица _ 1000 × 2000 мм" &&
            plain.SheetMaterial(group)==group.Name,"Use actual sheet format, preserve the group label");
        var job=new ProductionBatch(new ComponentRow {Kind=ComponentKind.Product,Name="Проверка"});
        var flat=new CuttingDxf();
        flat.Line(0,0,100,0);flat.Line(100,0,100,50);flat.Line(100,50,0,50);flat.Line(0,50,0,0);
        var item=new ProductionItem(patterned);
        item.SetLayout(new ExportResult { Preview=flat });
        job.Items.Add(item);
        try
        {
            job.WriteDocuments(dir,new ProductionOptions { Naming=names,SheetDxf=true },default);
            job.WritePreview(dir,job.Plan!,default,1,naming:names);
            Check(job.Output.Files.Count==2 && job.Output.Files.All(path=>
                Path.GetFileName(path)=="01 _ Лист 5 _ чечевица _ 1000 × 2000 мм.dxf" && File.Exists(path)),
                "Batch export and single-sheet preview must apply the same DXF alias and format");
        }
        finally
        {
            foreach (string file in job.Output.Files)
            {
                File.Delete(file);
                Directory.Delete(Path.GetDirectoryName(file)!);
            }
        }
        var custom=new ExportNaming("{МАРКА} {толщина} {обозначение}",0,true," inox ","","риф");
        var store=new PreferencesStore(Path.Combine(dir,"dxf-aliases.json"));
        var saved=store.Load();
        custom.SaveTo(saved);
        store.Save(saved);
        var loaded=ExportNaming.Restore(store.Load());
        Check(loaded.SameAs(custom) && loaded.Stem(stainless)=="inox 3 А.001-01" &&
            loaded.Stem(a.Row)=="Ст3 3 А.001-01" && loaded.Stem(patterned)=="риф 5 А.001-01" &&
            !loaded.SameAs(new ExportNaming(custom.Pattern,0,true)) && !plain.SameAs(names),
            "Keep custom and blank replacements across restarts");
        plain.SaveTo(saved);
        Check(ExportNaming.Restore(saved).SameAs(plain) && saved.DxfCarbon==null,
            "Default names disable replacements and clear overrides");
    }

    private static void CheckUiFour(string dir)
    {
        CheckDxfMaterialNames(dir);
        using var window = TestWindow(480, 240);
        var number = new ExportLimitBox(0);
        var field = new InputField(number, "Длина имени") { Dock = DockStyle.Top, Height = window.Dp(34) };
        string copied = "";
        var copy = SupportMail.CopyAddress(text => copied = text);
        copy.Dock = DockStyle.Bottom;
        window.Controls.AddRange(new Control[] { field, copy });
        window.Show();

        for (int n = 16; n <= 251; n++)
        {
            number.UpButton();
            Check(number.TryRead(out int limit) && limit == n, "Increment skipped " + n);
        }
        number.UpButton();
        Check(number.Value == 251, "Limit above maximum");
        for (int n = 250; n >= 16; n--)
        {
            number.DownButton();
            Check(number.Value == n, "Decrement skipped " + n);
        }
        number.DownButton();
        number.DownButton();
        Check(number.Value == 0, "Automatic below 16");
        number.Enabled = false;
        var passive = number.Parent!.Controls.OfType<Label>().Single();
        Check(passive.Visible && passive.ForeColor == InterfaceStyle.Disabled && passive.Text == "0",
            "Disabled numeric palette");
        number.Enabled = true;
        Check(!passive.Visible, "Numeric input obscured by disabled text");
        var steps = field.Controls.OfType<Button>().OrderBy(b => b.Top).ToArray();
        steps[0].PerformClick();
        Check(number.Text == "16", "Increment arrow did not activate");
        steps[1].PerformClick();
        Check(number.Text == "0", "Decrement arrow did not restore automatic length");
        foreach (var text in new[] { "1", "15", "252", "-1", "17,2", "abc", "12345678912345" })
        {
            number.Focus();
            number.Controls.OfType<TextBoxBase>().Single().Text = text;
            copy.Focus();
            Check(number.Text == text && !number.TryRead(out _), "Invalid limit accepted: " + text);
        }
        number.SetLimit(0);
        Check(number.TryRead(out int reset) && reset == 0, "Reset from invalid text");
        foreach (var value in new[] { 0, 16, 17, 251 })
        {
            number.Text = value.ToString();
            Check(number.TryRead(out int parsed) && parsed == value, "Typed limit");
        }
        var store = new PreferencesStore(Path.Combine(dir,"names.json"));
        foreach (var value in new[] { 16, 17, 251, 0 })
        {
            var prefs = store.Load();
            prefs.ExportNamePattern = "{обозначение} - {наименование}";
            prefs.ExportNameLimit = value;
            store.Save(prefs);
            var restored = ExportNaming.Restore(store.Load());
            var example = restored.Stem(new ComponentRow { Kind=ComponentKind.Part, Marking="А.001", Name="Кронштейн опоры" });
            Check(restored.Pattern == prefs.ExportNamePattern && restored.Limit == value &&
                (value == 16 || value == 17 ? example.Length == value : example.EndsWith("опоры")), "Name preference and example");
        }
        Check(ExportNaming.Restore(new Preferences { ExportNameLimit = 1 }).Limit == 0, "Invalid saved limit");
        Check(copy.Text == "Копировать адрес" && copy.Icon == Symbol.Copy, "Copy address command");
        copy.PerformClick();
        Check(copied == SupportMail.Address && copy.Text == "Скопировано" && copy.Icon == Symbol.None, "Inline copy feedback");
        Console.WriteLine("PASS: UI-4 file name limits 0/16..251, invalid input, preference roundtrip, samples and copy feedback.");
    }
}
