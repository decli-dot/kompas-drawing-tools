using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckDialogUsability(string dir)
    {
        void Open(Form form)
        {
            form.Opacity=0;
            form.ShowInTaskbar=false;
            form.Show();
            Application.DoEvents();
        }
        TextBox Search(Form form)=>Descendants(form).OfType<TextBox>().Single(c=>c.AccessibleName?.StartsWith("Поиск ·")==true);
        WorkshopGrid Table(Form form)=>Descendants(form).OfType<WorkshopGrid>().Single();
        bool Key(ListDialog form,Keys key)=>(bool)typeof(ListDialog).GetMethod("ProcessCmdKey",
            BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(form,new object[]{new Message(),key})!;

        using (var host=TestWindow(385,152))
        {
            var signatures=new SignatureFields();
            host.Controls.Add(signatures);
            signatures.Bind(Array.Empty<string>());
            Open(host);
            var reset=Descendants(signatures).OfType<CommandButton>().Single(c=>c.AccessibleName=="Сбросить подписи");
            var boxes=SignatureFields.Labels.Select(label=>Descendants(signatures).OfType<ComboBox>()
                .Single(box=>box.AccessibleName==label)).ToArray();
            Check(boxes.Length==4 && boxes.All(c=>!c.Enabled) && !reset.Enabled,"Empty signature directory");
            const string name="Александров-Васильев", longer=name+"а";
            int rowWidth=0;
            boxes[0].DrawItem+=(_,e)=>{
                if ((e.State&DrawItemState.ComboBoxEdit)==0) rowWidth=e.Bounds.Width;
            };
            foreach (int count in new[]{99,100,150})
            {
                var people=Enumerable.Range(1,count-2).Select(i=>"Имя "+i).Append(name).Append(longer).ToArray();
                signatures.Bind(people);
                boxes[0].SelectedItem=name;
                boxes[1].SelectedItem=longer;
                rowWidth=0;
                boxes[0].DroppedDown=true;
                Application.DoEvents();
                boxes[0].DroppedDown=false;
                Check(rowWidth-host.Dp(ChoicePopup.TextInset+ChoicePopup.MarkSpace)>=ChoicePopup.TextWidth(longer,boxes[0].Font)
                    && signatures.Values[0]==name && signatures.Values[1]==longer,
                    "Long names must remain distinguishable on both sides of the 100-item popup limit");
            }
            signatures.Bind(new[]{"А","Б"});
            for (int i=0;i<boxes.Length;i++) boxes[i].SelectedIndex=i%2+1;
            signatures.Bind(new[]{"Б","А"});
            Check(reset.Enabled && signatures.Values.SequenceEqual(new[]{"А","Б","А","Б"}),
                "Reordering the directory must preserve all four signatures by name");
            signatures.Bind(new[]{"Б"});
            Check(signatures.Values.SequenceEqual(new string?[]{null,"Б",null,"Б"}),"Removed signers must clear");
            reset.PerformClick();
            Check(!reset.Enabled && boxes.All(c=>c.SelectedIndex==0) && signatures.Values.All(v=>v==null),
                "Reset must clear all four signatures");
        }
        using (var name=new PresetNameDialog("   "))
        {
            Open(name);
            var input=Descendants(name).OfType<TextBox>().Single();
            var apply=(Button)name.AcceptButton!;
            Check(!apply.Enabled && input.MaxLength==100,"Reject empty preset name");
            input.Text="  Вариант  ";
            Check(apply.Enabled && name.PresetName=="Вариант","Preset name trimming");
        }

        var plan=new DesignationPlan(PackageExample(dir),new DesignationTemplate()) { Prefix="УЧ.310" };
        plan.Calculate();
        string file="Документ "+new string('Я',90)+".cdw";
        var original=new[]{new PackageDocument("Документ.cdw",plan.Root),new PackageDocument(file,plan.Root),
            new PackageDocument("Состав.spw",plan.Root)};
        using (var dialog=new PackageDocumentsDialog(plan,original))
        {
            Open(dialog);
            var grid=Table(dialog);
            var query=Search(dialog);
            var hint=query.Parent!.Controls.OfType<Label>().Single();
            Check(hint.Visible && hint.Text.Contains("Ctrl+F") && query.TextLength==0,"Search hint must not become a value");
            Check(Key(dialog,Keys.Control|Keys.F) && dialog.ActiveControl==query,"Ctrl+F must focus search");
            query.Text="яяя";
            dialog.Size=dialog.MinimumSize;
            Check(!hint.Visible && grid.Rows.Count==1 && grid[0,0].ToolTipText==file &&
                grid[0,0].FormattedValue.ToString()!.EndsWith(".cdw"),"Keep full path and visible extension");
            var remove=Descendants(dialog).OfType<CommandButton>().Single(b=>b.Text=="Исключить");
            remove.PerformClick();
            Check(!remove.Enabled && !grid.Visible && dialog.Documents.Select(d=>d.Path).SequenceEqual(new[]{"Документ.cdw","Состав.spw"}),
                "Removing a filtered row affected the wrong document");
            Check(Key(dialog,Keys.Escape) && query.TextLength==0 && dialog.Visible && grid.Visible && grid.RowCount==2,
                "First Escape must clear the filter and restore the document table");
            dialog.CancelButton!.PerformClick();
            Check(original[1].Path==file && original.All(d=>d.Owner==plan.Root),"Link draft leaked into original");
        }

        var paths=new[]{Path.Combine(dir,"А","Модуль.cdw"),Path.Combine(dir,"Б","Модуль.cdw")};
        using (var dialog=new DrawingChoiceDialog("УЧ.310",paths))
        {
            Open(dialog);
            var accept=(Button)dialog.AcceptButton!;
            Check(!accept.Enabled && dialog.SelectedPath==null,"Implicit choice among same-name drawings");
            var grid=Table(dialog);
            grid.CurrentCell=grid[0,1];
            Check(accept.Enabled && dialog.SelectedPath==paths[1],"Lost selected drawing folder");
            Search(dialog).Text="А"+Path.DirectorySeparatorChar+"Модуль";
            Check(grid.RowCount==1 && !accept.Enabled && dialog.SelectedPath==null,"Search must not confirm a different drawing");
            grid.CurrentCell=grid[0,0];
            accept.PerformClick();
            Check(dialog.SelectedPath==paths[0] && dialog.DialogResult==DialogResult.OK,"Explicit drawing selection");
        }

        var valid=Path.Combine(dir,"test-ok"+SheetLayoutFile.Extension);
        var damaged=Path.Combine(dir,"test-bad"+SheetLayoutFile.Extension);
        new SheetLayoutFile { Product="Узел",ProductId="x",AngleStep=1,
            Items=new[]{new SheetLayoutFile.Item { Id="b",Quantity=1 }},
            Original=new[]{new SheetLayoutFile.Sheet { Width=800,Length=1200,Blanks=new[]{new SheetLayoutFile.Blank()} }}
        }.Write(valid);
        File.WriteAllText(damaged,"broken");
        using (var dialog=new LayoutRecoveryDialog("Узел",new[]{new FileInfo(valid),new FileInfo(damaged)}))
        {
            Open(dialog);
            var restore=(Button)dialog.AcceptButton!;
            Check(restore.Enabled && dialog.SelectedPath==valid,"Valid copy not offered for recovery");
            Table(dialog).CurrentCell=Table(dialog)[0,1];
            Check(!restore.Enabled && dialog.SelectedPath==null && dialog.Note.Text.Contains("прочитать"),
                "Unreadable copy offered for recovery");
            Search(dialog).Text="test-ok";
            Check(restore.Enabled && dialog.SelectedPath==valid,"Recovery search must retain full path");
            dialog.CancelButton!.PerformClick();
            Check(File.Exists(valid) && File.Exists(damaged),"Cancelled recovery removed a file");
        }

        DemandTemplate Template(string title,string type)=>new DemandTemplate { Name=title,
            Scope=new ProductFilter { Product=ProductFilter.Assembly,Type=type },
            Entries=new[]{new DemandEntry("Проверить.",0,true)} };
        var samples=new[]{Template("Соединение на болтах",ProductFilter.Detachable),Template("Шов",ProductFilter.Permanent)};
        using (var dialog=new ComponentDialog(samples,null))
        {
            Open(dialog);
            var rows=Descendants(dialog).OfType<SquareCheckedList>().Single();
            var done=(Button)dialog.AcceptButton!;
            rows.SetItemChecked(1,true);
            Check(!done.Enabled,"Require both connection types");
            Search(dialog).Text="болтах";
            rows.SetItemChecked(0,true);
            Check(done.Enabled && rows.Items.Count==1 && dialog.Note.Text.Contains("Скрыто выбранных · 1"),
                "Hidden weld must remain selected");
            done.PerformClick();
            Check(dialog.Result.Count==2 && dialog.Result[0].Filter.Type==ProductFilter.Detachable &&
                dialog.Result[1].Filter.Type==ProductFilter.Permanent,"Filtered selection must preserve catalog order");
        }
        Console.WriteLine("PASS: dialog search, hidden choices, signatures, drafts, duplicate drawings and recovery.");
    }
}
