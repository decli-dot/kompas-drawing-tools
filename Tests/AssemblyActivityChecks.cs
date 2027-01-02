using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckAssemblyActivity()
    {
        using var form=new Form { Opacity=0,ShowInTaskbar=false };
        using var tabs=new TabControl { Dock=DockStyle.Fill };
        var page=new AssemblyPage(autosave:false);
        tabs.TabPages.Add(page);
        form.Controls.Add(tabs);
        var grid=PageField<AssemblyGrid>(page,"table");
        var meter=PageField<OperationMeter>(page,"activity");
        var picker=PageField<AssemblySourcePicker>(page,"sourcePicker");
        var more=PageField<CommandButton>(page,"otherActions");
        var button=PageField<CommandButton>(page,"export");
        form.Show();
        form.ClientSize=new Size(grid.HeaderPixels(490),grid.HeaderPixels(540));
        void Wait()
        {
            var clock=Stopwatch.StartNew();
            while (page.Busy && clock.Elapsed.TotalSeconds<10) { Application.DoEvents();Thread.Sleep(5); }
            Check(!page.Busy && !meter.Running && !meter.Visible,"Meter outlived the operation");
        }
        using var gate=new ManualResetEventSlim();
        var extra=OpenAssemblyActions(page,"otherActions");
        page.ReadComposition("Тест","Открытие…",token=>{
            gate.Wait(5000,token);
            token.ThrowIfCancellationRequested();
            return new AssemblyComposition();
        });
        try
        {
            Application.DoEvents();
            Check(page.Busy && !picker.Enabled && !more.Enabled && !extra.Visible && meter.Visible && meter.Running && meter.Percent==null && button.Enabled &&
                meter.Width>grid.HeaderPixels(210) && meter.Height>=grid.HeaderPixels(40),"Unknown-duration read on a narrow display");
            meter.Report("Развёртки",3,12);
            Check(meter.Percent==25 && meter.Counter=="3 / 12","Progress must count completed parts");
            meter.Report("Раскрой");
            Check(meter.Percent==null && meter.Counter=="","Cannot reuse the previous stage's percentage");
            button.PerformClick();
            meter.Report("Позднее сообщение",9,10);
            Check(meter.Cancelling && meter.Percent==null && !button.Enabled,"Cancellation must remain visible while the worker is leaving");
        }
        finally { gate.Set(); }
        Wait();
        Check(picker.Visible && picker.Enabled && more.Visible && more.Enabled && PageField<Label>(page,"status").Text.Contains("отменено"),
            "After cancellation offer a new source and keep the status visible");
        page.ReadComposition("Тест","Чтение…",_=>throw new UserInputException("Контрольная ошибка"));
        Wait();
        Check(picker.Visible && picker.Enabled && more.Visible && more.Enabled && PageField<Label>(page,"status").Text=="Контрольная ошибка",
            "After failure offer a new source and keep the error visible");
        var tree=new AssemblyComposition();
        tree.Add(new ComponentRow {Kind=ComponentKind.Product,Name="Пример"});
        page.ReadComposition("Тест","Чтение…",_=>tree);
        Check(!meter.Cancelling && meter.Running && meter.Percent==null,"Restart must clear stale counts and cancellation");
        Wait();
        Console.WriteLine("PASS: assembly progress, stage boundaries, narrow display, cancellation, error cleanup and restart.");
        CheckSheetPrompt(page,tree,Wait);
    }

    private static void CheckSheetPrompt(AssemblyPage page,AssemblyComposition tree,Action wait)
    {
        ComponentRow Sheet(string marking,string stock) => tree.Add(new ComponentRow { Kind=ComponentKind.Part,
            Marking=marking,Name="Пластина",Sheet=true,HasBends=false,Material=stock,Dimensions="80 × 60" },tree.Root).Item;
        var first=Sheet("А.001","Лист 1;Ст3");
        var second=Sheet("А.002","Лист 3;Ст3");
        Sheet("А.003","Лист 1;Ст3");
        var known=Sheet("А.004","Лист 5х1000х2000;Ст3");
        var settings=PageField<ProductionOptions>(page,"production");
        using var timer=new System.Windows.Forms.Timer { Interval=20 };
        int prompts=0;
        bool explicitSize=false;
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.OpenForms.OfType<Form>().FirstOrDefault(f=>f.Text=="Габариты листа");
            if (dialog==null) return;
            dialog.Opacity=0;
            ++prompts;
            var scope=Descendants(dialog).OfType<ComboBox>().Single(c=>c.AccessibleName=="Материал листа");
            var preset=Descendants(dialog).OfType<ComboBox>().Single(c=>c.AccessibleName=="Формат листа");
            var apply=(Button)dialog.AcceptButton!;
            explicitSize=scope.Items.Count==3 && !apply.Enabled && preset.SelectedIndex==0;
            preset.SelectedIndex=3;
            if (prompts==1 || prompts>2) { dialog.CancelButton!.PerformClick(); return; }
            scope.SelectedIndex=1;
            preset.SelectedIndex=2;
            apply.PerformClick();
        };
        timer.Start();
        void Read()
        {
            page.ReadComposition("Тест","Чтение…",_=>tree);
            wait();
            Application.DoEvents();
        }
        Read();
        Check(prompts==1 && explicitSize && settings.Formats.Length==0,"Later must leave the dimensions untouched");
        Read();
        Check(prompts==2 && explicitSize && settings.Formats.Length==2 &&
            SheetFormat.Find(settings.Formats,first.Spec.StockKey)?.Width==1250 &&
            SheetFormat.Find(settings.Formats,second.Spec.StockKey)?.Width==1500 &&
            SheetFormat.Find(settings.Formats,known.Spec.StockKey)==null && known.Spec.SheetSize==(1000,2000),
            "Apply to missing materials only and retain individual overrides");
        Read();
        Check(prompts==2,"Repeated assembly refresh must respect the existing formats");
        Console.WriteLine("PASS: automatic sheet size prompt, grouped stock, defer, overrides and refresh.");
    }
}
