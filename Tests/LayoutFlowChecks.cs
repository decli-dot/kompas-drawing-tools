using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckLayoutFlow()
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        static T Field<T>(Control owner,string name) => (T)owner.GetType().GetField(name,hidden)!.GetValue(owner)!;
        static void Key(Control owner, Keys key)
        {
            var handled=owner.GetType().GetMethod("ProcessCmdKey",hidden)!.Invoke(owner,new object[]{new Message(),key});
            Check(handled is true,"Unhandled key "+key+" in "+owner.GetType().Name);
        }

        var nested=new CuttingDxf();
        TestOutline(nested,0,0,220,80);
        TestOutline(nested,30,10,60,50);
        TestOutline(nested,40,20,40,30);
        TestOutline(nested,110,10,50,50);
        TestOutline(nested,120,20,30,30);
        nested.Circle(190,30,12);
        nested.Circle(190,30,8);
        var review=new CutReview(nested);
        using (var form=new CutReviewDialog("Образец",review,false) { Opacity=0,ShowInTaskbar=false })
        {
            form.Show();
            var choices=Descendants(form).OfType<ComboBox>().Single(c=>c.AccessibleName=="Группа контуров и обработка");
            CommandButton Button(string text)=>Descendants(form).OfType<CommandButton>().Single(c=>c.Text==text);
            var apply=Button("Применить");
            Check(choices.Items.Count==2 && choices.CanFocus && !apply.Enabled,"Missing disputed groups or premature approval");
            choices.SelectedIndex=1;
            Button("Гравировка").PerformClick();
            Check(choices.SelectedIndex==0 && form.ActiveControl==choices && review.Engraved==2 && !apply.Enabled,
                "Keyboard decision did not advance to the next unresolved group");
            Button("Рез по КД").PerformClick();
            Check(review.Confirmed==1 && !apply.Enabled,"Unresolved diameter did not prevent acceptance");
            Reject(()=>review.Confirm());
            Button("Меньший Ø").PerformClick();
            Check(apply.Enabled && review.Excluded==1 && review.Confirm().Apply(nested).CutIssue=="",
                "Combined diameter and arbitrary nested groups remain unusable");
            Button("Сбросить").PerformClick();
            Check(!apply.Enabled && !review.Resolved && choices.SelectedIndex==0 && form.ActiveControl==choices,
                "Reset lost keyboard focus or retained an approval");
            Button("Отмена").PerformClick();
            Check(form.DialogResult==DialogResult.Cancel && form.Selection==null && nested.CutIssue.Length!=0,
                "Cancel changed source cut approval");
        }

        var raw=new CuttingDxf();
        TestOutline(raw,0,0,80,40);
        var row=new ComponentRow { Kind=ComponentKind.Part,Name="Прямоугольник",Marking="ОБР.001",
            Sheet=true,Unfold=true,Material=SamplePlate,ModelThickness=4,Quantity=4 };
        var item=new ProductionItem(row);
        var layout=new ExportResult { Preview=raw };
        item.SetLayout(layout);
        var plan=TestPlacement(item);
        var group=plan.Groups.Single();
        var shape=new SheetNester.Shape(item,0);
        var source=new SheetNester.Board();
        source.Add(new SheetNester.Placed(shape,10,10));
        source.Add(new SheetNester.Placed(shape,10,100));
        group.Boards.Clear();
        group.Boards.Add(source);
        double x=(group.Length-shape.W)/2-StockPlan.Edge,y=(group.Width-shape.H)/2-StockPlan.Edge;
        for (int i=0;i<2;i++)
        {
            var target=new SheetNester.Board();
            target.Add(new SheetNester.Placed(shape,x,y));
            group.Boards.Add(target);
        }
        using (var form=new SheetLayoutPreview(plan,new ComponentRow { Kind=ComponentKind.Product },Path.GetTempPath())
            { Opacity=0,ShowInTaskbar=false })
        {
            form.Show();
            var edits=plan.Edits!;
            var target=edits.Current(1);
            Field<OptionCheck>(form,"manual").Checked=true;
            var list=Field<ListBox>(form,"parts");
            list.SelectedIndex=0;
            var sheets=Field<ComboBox>(form,"sheets");
            void Start()
            {
                Key(form,Keys.Control|Keys.M);
                Check(sheets.SelectedIndex==1,"Ctrl+M did not begin placement on a compatible sheet");
            }
            Start();
            Key(form,Keys.PageDown);
            Check(sheets.SelectedIndex==2,"Keyboard could not switch compatible destination");
            Key(form,Keys.PageUp);
            Key(form,Keys.Enter);
            Check(edits.Current(0)==source && edits.Current(1)==target && !edits.CanUndo &&
                Field<Label>(form,"details").Text.Contains("пересечение"),"Collision accepted or reason suppressed");
            Key(form,Keys.Escape);
            Check(sheets.SelectedIndex==0 && list.SelectedIndex==0 && !edits.CanUndo,"Cancel lost source selection");
            Start();
            Key(form,Keys.Shift|Keys.Right);
            Key(form,Keys.Control|Keys.Shift|Keys.Up);
            Key(form,Keys.Enter);
            Check(edits.Current(0).Parts.Count==1 && edits.Current(1).Parts.Count==2 &&
                Math.Abs(edits.Current(1).Parts.Last().X-x-100)<.001 &&
                Math.Abs(edits.Current(1).Parts.Last().Y-y-.1)<.001,"Subpixel transfer or confirmation failed");
            Key(form,Keys.Control|Keys.Z);
            Check(edits.Current(0)==source && edits.Current(1)==target && sheets.SelectedIndex==0 &&
                list.SelectedIndex==0,"Undo did not restore both boards and the source selection");
        }

        var picture=new AssemblyPreview.SheetPicture(layout);
        using var page=new AssemblyPage(autosave:false);
        var search=PageField<TextBox>(page,"search");
        var preview=PageField<AssemblyPreview>(page,"preview");
        preview.Paused=true;
        using var host=TestWindow(500,520);
        host.Controls.Add(preview);
        host.Show();
        search.Text="Прямоугольник";
        preview.SetItem(new AssemblyComposition(),row);
        Field<CommandButton>(preview,"showSheet").PerformClick();
        typeof(AssemblyPreview).GetField("sheet",hidden)!.SetValue(preview,picture);
        void Tool(AssemblyPreview.Instrument next)=>
            typeof(AssemblyPreview).GetMethod("SetTool",hidden)!.Invoke(preview,new object[]{next});
        Tool(AssemblyPreview.Instrument.Base);
        Key(preview,Keys.Home);
        Key(preview,Keys.Right);
        Key(preview,Keys.Enter);
        Check(picture.Datum!=null && picture.Datum.SequenceEqual(new double[]{80,0,80,40}),
            "The keyboard selected the wrong datum edge");
        Field<CommandButton>(preview,"ruler").PerformClick();
        Key(preview,Keys.Home);
        Key(preview,Keys.Enter);
        Key(preview,Keys.Right);
        Key(preview,Keys.Enter);
        Check(preview.AccessibleDescription.Contains(ProductMaterial.Dimension(80)+" мм") &&
            preview.AccessibleDescription.Contains("ΔX "+ProductMaterial.Dimension(80)) &&
            preview.AccessibleDescription.Contains("ΔY "+ProductMaterial.Dimension(0)),
            "Keyboard measurement result missing from accessible text");
        Key(page,Keys.Escape);
        Check(search.Text=="Прямоугольник" && !preview.CancelSheetTool() && picture.Datum!=null,
            "Escape cleared search or the confirmed datum before leaving the tool");
        Console.WriteLine("PASS: keyboard cut decisions, sheet transfer, collision, cancel, undo, datum and ruler.");
    }
}
