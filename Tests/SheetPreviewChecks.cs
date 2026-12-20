using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckLayoutPreviewCad(string output,AssemblyComposition data,string operation)
    {
        bool edit=operation!="--layout-preview",reopen=operation is "--layout-reopen" or "--layout-recover";
        bool draft=operation is "--layout-autosave" or "--layout-recover";
        using var form=new Form { Opacity=0,ShowInTaskbar=false,ClientSize=new Size(1460,770) };
        var tabs=new TabControl { Dock=DockStyle.Fill };
        var page=new AssemblyPage(settingsFolder:output,autosave:draft);
        form.Controls.Add(tabs);
        tabs.TabPages.Add(page);
        form.Show();
        page.Display(data);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        T Field<T>(string name)=>(T)typeof(AssemblyPage).GetField(name,flags)!.GetValue(page)!;
        var folder=Field<TextBox>("folder");
        string project=Path.Combine(output,"sample.kdtcut");
        string recovery=page.RecoveryFolder(data.Product)!;
        string unused=folder.Text=Path.Combine(output,reopen ? "reopened" : edit ? "direct" : "unused");
        var settings=Field<ProductionOptions>("production");
        if (!reopen) settings.Formats=CadSheetFormats(data);
        settings.UseCutouts=!reopen;
        if (reopen) settings.SheetGap=8;
        var menu=Field<ContextMenuStrip>("commandMenu");
        menu.Opacity=0;
        void Menu(string name)
        {
            Field<Button>("productionMenu").PerformClick();
            menu.Items.OfType<ToolStripMenuItem>().Single(c=>c.Text.StartsWith(name,StringComparison.Ordinal)).PerformClick();
        }
        void Snap(Control control,string name)
        {
            control.Refresh();
            using var bmp=new Bitmap(control.Width,control.Height);
            control.DrawToBitmap(bmp,new Rectangle(Point.Empty,control.Size));
            bmp.Save(Path.Combine(output,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        void Preview(Action start,bool subset,bool cached)
        {
            Exception? error=null;
            bool seen=false;
            using var timer=new System.Windows.Forms.Timer { Interval=80 };
            timer.Tick+=(_,_)=>{
                var prompt=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="Восстановление раскроя");
                if (prompt!=null)
                {
                    try
                    {
                        Check(draft && reopen && prompt.Controls.OfType<ListBox>().Single().Items.Count==1,"Recovery offered for wrong session");
                        Snap(prompt,"restore");
                        ((Button)prompt.AcceptButton!).PerformClick();
                    }
                    catch (Exception ex) { error=ex;prompt.Close(); }
                    return;
                }
                var dialog=Application.OpenForms.OfType<SheetLayoutPreview>().FirstOrDefault();
                if (dialog==null) return;
                timer.Stop();
                dialog.Opacity=0;
                try
                {
                    dialog.ClientSize=new Size(1280,708);
                    var controls=Descendants(dialog).ToArray();
                    var sheets=controls.OfType<ComboBox>().Single();
                    var list=controls.OfType<ListBox>().Single();
                    var viewer=controls.OfType<SheetCanvas>().Single();
                    var label=controls.OfType<Label>().Single(l=>l.AccessibleName=="Обозначение и наименование детали");
                    var plan=Field<StockPlan>("lastLayout");
                    // A newly sized material can insert a sheet before the transfer pair.
                    // Locate the four blanks on two boards of the same stock, including after a 3+1 save.
                    int transferTo=edit ? plan.SheetLayouts().First(s=>s.Group.Count==2 && s.Group.Pieces==4).Number-1 : -1;
                    int transferFrom=transferTo+1;
                    if (reopen)
                    {
                        var saved=plan.Edits!;
                        var path=draft ? Directory.GetFiles(recovery,"*.kdtcut").Single() : project;
                        Check((draft ? saved.Unsaved && saved.FileName==null && saved.RecoveryPath==path : saved.IsSaved) &&
                            saved.CanUndo && saved.CanRedo && saved.Manual &&
                            saved.ActiveSheet==transferTo && sheets.SelectedIndex==transferTo &&
                            list.SelectedIndices.Cast<int>().SequenceEqual(SheetLayoutFile.Read(path).Selected) &&
                            saved.Current(transferTo).Parts.Count==3 && saved.Current(transferFrom).Parts.Count==1 &&
                            settings.UseCutouts && settings.SheetGap==3 &&
                            controls.OfType<NumericUpDown>().Single(c=>c.AccessibleName=="Шаг поворота, градусы").Value==30,"Project cursor, sheet, selection and settings");
                        Snap(dialog.Controls[0],"reopened");
                        void Command(string name)=>controls.OfType<Button>().Single(b=>b.Text==name).PerformClick();
                        Command("Повторить");
                        Check(!saved.IsSaved && !saved.Changed && saved.Current(transferTo).Parts.Count==2,"Redo reset after restart");
                        Command("Отменить");
                        Command("Отменить");
                        Check(sheets.SelectedIndex==transferFrom && saved.Current(transferFrom).Parts.Count==2,"Undo transfer after restart");
                        Command("Повторить");
                        Check(saved.IsSaved!=draft && sheets.SelectedIndex==transferTo,"Redo transfer after restart");
                        if (draft)
                        {
                            Check(SheetLayoutFile.Read(path).Selected.SequenceEqual(new[]{2}),"Continue editing recovered plan");
                            dialog.SaveLayout(project);
                            Check(saved.IsSaved && !File.Exists(path),"Manual save retires recovered draft");
                        }
                        dialog.ClientSize=new Size(730,480);
                        Snap(dialog.Controls[0],"narrow");
                        dialog.ClientSize=new Size(1280,708);
                        Command("Все листы в DXF");
                        seen=true;
                        return;
                    }
                    Check(plan.Subset==subset && plan.Sheets==sheets.Items.Count &&
                        (subset ? plan.Sheets==1 : plan.Sheets>1 && plan.Nested>0),"Unexpected preview scope");
                    if (cached)
                    {
                        Check(sheets.SelectedIndex==0 && list.SelectedIndex==0 &&
                            label.Text.Contains(plan.SheetLayouts().First().Board.Parts[0].Shape.Item.Row.ExportMarking),
                            "Last layout must restore the selected piece");
                        list.ClearSelected();
                    }
                    var next=controls.OfType<Button>().Single(b=>b.AccessibleName=="Следующий лист");
                    var previous=controls.OfType<CommandButton>().Single(b=>b.AccessibleName=="Предыдущий лист");
                    Check(previous.Icon==Symbol.Back && ((CommandButton)next).Icon==Symbol.Arrow &&
                        controls.OfType<CommandButton>().Any(b=>b.Text=="Вписать лист"),"Sheet commands");
                    int hits=0;
                    foreach (var (number,group,board) in plan.SheetLayouts())
                    {
                        if (number>1) next.PerformClick();
                        Check(previous.Enabled==(number>1) && next.Enabled==(number<plan.Sheets),"Sheet navigation boundaries");
                        Check(sheets.SelectedIndex==number-1 && list.SelectedIndex==-1 &&
                            list.Items.Count==board.Parts.Count && controls.Any(c=>c.Text==group.Name),"Sheet navigation");
                        Check(viewer.Labels.Count==board.Parts.Count &&
                            viewer.Labels.All(t=>viewer.Hit(Point.Round(t.Center))==t.Index),"Missing or obscured number");
                        for (int i=0;i<board.Parts.Count;i++)
                        {
                            var part=board.Parts[i];
                            var s=part.Shape;
                            // A frame can be only a few pixels wide around a large opening.
                            var a=viewer.Project(part.X,part.Top);
                            var b=viewer.Project(part.Right,part.Y);
                            var pt=Point.Empty;
                            for (int y=(int)Math.Ceiling(a.Y);y<b.Y && pt.IsEmpty;y++)
                            for (int x=(int)Math.Ceiling(a.X);x<b.X;x++)
                                if (viewer.Hit(new Point(x,y))==i) { pt=new Point(x,y); break; }
                            Check(!pt.IsEmpty,"No visible material on sheet "+number+" · "+s.Item.Row.Description);
                            typeof(SheetCanvas).GetMethod("OnMouseDown",flags)!.Invoke(viewer,
                                new object[]{new MouseEventArgs(MouseButtons.Left,1,pt.X,pt.Y,0)});
                            Check(list.SelectedIndex==i && label.Text.Contains(s.Item.Row.ExportMarking) &&
                                label.Text.Contains(s.Item.Row.Name),"Picked another piece "+label.Text);
                            hits++;
                        }
                        if (!cached) Snap(dialog.Controls[0],subset ? "selection" : "sheet"+number);
                        if (!cached && board.Parts.Last().Host is { } host)
                        {
                            var nested=board.Parts.Last();
                            var center=Point.Round(viewer.Project(nested.X+nested.Shape.W/2,nested.Y+nested.Shape.H/2));
                            viewer.ZoomBy(3.5,center);
                            Snap(dialog.Controls[0],"nested"+number);
                            viewer.Fit();
                            list.SelectedIndex=board.Parts.IndexOf(host);
                            Check(label.Text.Contains(host.Shape.Item.Row.ExportMarking),"Select the host from the list");
                            Snap(dialog.Controls[0],"host"+number);
                        }
                    }
                    Check(!next.Enabled,"Cannot go beyond last sheet");
                    sheets.SelectedIndex=0;
                    list.SelectedIndex=0;
                    controls.OfType<Button>().Single(b=>b.Text=="К детали").PerformClick();
                    Check(label.Text.Contains(plan.SheetLayouts().First().Board.Parts[0].Shape.Item.Row.ExportMarking),
                        "Picking from the list must update the caption");
                    Console.WriteLine($"PASS: {plan.Sheets} sheets, {hits} hits, {plan.Nested} nested, cached={cached}");
                    if (edit)
                    {
                        sheets.SelectedIndex=1;
                        var manual=controls.OfType<CheckBox>().Single(b=>b.Text=="Ручная правка");
                        var edits=plan.Edits!;
                        var before=edits.Current(1);
                        var frame=before.Parts[4];
                        Point At(double x,double y)=>Point.Round(viewer.Project(x,y));
                        Point PickFrame()=>Point.Round(viewer.Labels.Single(t=>t.Index==4).Center);
                        var pick=PickFrame();
                        var place=At(frame.X+85,frame.Y+910);
                        Check(viewer.Hit(pick)==4 && before.Parts[8].Host==frame,"Expected frame with inserts");
                        void Mouse(string action,Point pt)=>typeof(SheetCanvas).GetMethod("OnMouse"+action,flags)!
                            .Invoke(viewer,new object[]{new MouseEventArgs(MouseButtons.Left,1,pt.X,pt.Y,0)});
                        void Drag(Point end,string? image=null)
                        {
                            Mouse("Down",pick);
                            Mouse("Move",end);
                            if (image!=null) Snap(dialog.Controls[0],image);
                            Mouse("Up",end);
                        }
                        void Click(string caption)=>controls.OfType<Button>().Single(b=>b.Text==caption).PerformClick();
                        Drag(place);
                        Check(!manual.Checked && !edits.Changed,"Manual editing must be opt-in");
                        manual.Checked=true;
                        pick=PickFrame();
                        Point ShiftBy(double x,double y)=>new(pick.X+At(x,y).X-At(0,0).X,pick.Y+At(x,y).Y-At(0,0).Y);
                        place=ShiftBy(75,800);
                        Drag(ShiftBy(320-frame.Pivot.X,340-frame.Pivot.Y),"collision");
                        Check(!edits.CanUndo && controls.Any(c=>c.Text.Contains("нарушен зазор")),"Overlap accepted");
                        Drag(ShiftBy(60-frame.Pivot.X,1480-frame.Pivot.Y),"margin");
                        Check(!edits.CanUndo && controls.Any(c=>c.Text.Contains("за рабочую зону")),"Edge accepted");
                        Check(!Directory.Exists(recovery),"Preview or invalid moves created a draft");
                        Drag(place);
                        Check(edits.Changed && plan.Nested==11,"Drag with nested parts");
                        Check(draft==dialog.Autosaved,"Autosave opt-out or missing first checkpoint");
                        controls.OfType<NumericUpDown>().Single(c=>c.AccessibleName=="Шаг поворота, градусы").Value=30;
                        controls.OfType<Button>().Single(b=>b.AccessibleName=="Повернуть против часовой стрелки").PerformClick();
                        var rotated=edits.Current(1);
                        Check(Math.Abs(rotated.Parts[4].Shape.Angle-30)<.001 && rotated.Parts[8].Host==rotated.Parts[4],
                            "Rotation must include nested parts");
                        Snap(dialog.Controls[0],"rotated");
                        Click("Отменить");
                        Check(Math.Abs(edits.Current(1).Parts[4].Shape.Angle)<.001,"Undo rotation");
                        Click("Повторить");
                        Check(edits.Current(1)==rotated,"Redo rotation");
                        Click("Вернуть автораскрой");
                        Check(!edits.Changed && edits.Current(1)==before,"Restore original layout");
                        Click("Отменить");
                        manual.Checked=false;
                        Check(edits.Changed && edits.Current(1)==rotated,"Undo reset and lock");
                        manual.Checked=true;
                        Click("Вернуть автораскрой");
                        CheckManualGestures(dialog,plan,transferTo,n=>Snap(dialog.Controls[0],n));
                        Click("Вернуть автораскрой");
                        Click("Отменить");
                        list.SelectedIndex=2;
                        if (draft)
                        {
                            string path=Directory.GetFiles(recovery,"*.kdtcut").Single();
                            var file=SheetLayoutFile.Read(path);
                            Check(!edits.IsSaved && !File.Exists(project) && edits.RecoveryPath==path &&
                                file.Cursor==file.History.Length-1 && file.ActiveSheet==transferTo,"Autosave undo cursor before closing window");
                        }
                        else
                        {
                            dialog.SaveLayout(project);
                            Check(File.Exists(project) && edits.IsSaved && edits.CanRedo && edits.ActiveParts.SequenceEqual(new[]{2}),
                                "Save layout with redo branch");
                        }
                        Snap(dialog.Controls[0],"saved");
                        var gap=controls.OfType<NumericUpDown>().Single(c=>c.AccessibleName=="Зазор между деталями, мм");
                        var applyGap=controls.OfType<Button>().Single(c=>c.AccessibleName=="Пересчитать раскрой с новым зазором");
                        void SwitchGap()
                        {
                            applyGap.PerformClick();
                            var wait=Stopwatch.StartNew();
                            while (!gap.Enabled && wait.Elapsed.TotalSeconds<90) { Application.DoEvents(); Thread.Sleep(10); }
                            Check(gap.Enabled,"Gap change did not finish");
                        }
                        gap.Value=5;
                        SwitchGap();
                        Check(dialog.ActivePlan.Gap==5 && dialog.ActivePlan.Edits?.Changed==false &&
                            dialog.ActivePlan.Edits.FileName==null && !manual.Checked,"Recalculated plan inherited manual file or state");
                        Snap(dialog.Controls[0],"gap-5");
                        SwitchGap();
                        Check(dialog.ActivePlan==plan && edits.Changed && edits.CanUndo && edits.CanRedo &&
                            (draft ? dialog.Autosaved : edits.IsSaved) && list.SelectedIndex==2 && sheets.SelectedIndex==transferTo &&
                            gap.Value==3 && manual.Checked,"Gap switch lost manual edits, selection, save or history");
                        Console.WriteLine("PASS: switch gap 3-5-3 with manual transfer, selection and undo history.");
                        Click("Все листы в DXF");
                    }
                    seen=true;
                }
                catch (Exception ex) { error=ex; }
                finally { if (!edit || !seen) dialog.Close(); }
            };
            timer.Start();
            var watch=Stopwatch.StartNew();
            start();
            while ((page.Busy || page.Measuring || (!seen && error==null && watch.Elapsed.TotalSeconds<2)) &&
                watch.Elapsed.TotalSeconds<240)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            Application.DoEvents();
            if (error!=null) throw new InvalidOperationException("Layout preview check",error);
            Check(seen && !page.Busy && !page.Measuring,"Preview did not finish · "+Field<Label>("status").Text);
            if (!edit) Check(!Directory.Exists(unused) && folder.Text==unused,"Preview touched output directory");
        }
        if (draft && reopen) Preview(()=>{},false,false);
        else if (reopen) Preview(()=>page.OpenLayout(project),false,false);
        else Preview(()=>Menu("Предпросмотр раскроя ·"),false,false);
        var last=Field<StockPlan>("lastLayout");
        if (edit)
        {
            Check(Directory.Exists(folder.Text),"No direct export · "+Field<Label>("status").Text);
            var direct=Directory.GetFiles(folder.Text,"*.dxf",SearchOption.AllDirectories);
            Check(direct.Length==last.Sheets,"Direct export · "+Field<Label>("status").Text);
            if (reopen)
            {
                var original=Directory.GetFiles(Path.Combine(output,"direct"),"*.dxf",SearchOption.AllDirectories);
                Check(original.Length==direct.Length && direct.All(path=>File.ReadAllBytes(path).SequenceEqual(
                    File.ReadAllBytes(original.Single(f=>Path.GetFileName(f)==Path.GetFileName(path))))),
                    "Different DXFs after reopening");
                Console.WriteLine($"PASS: project restored in a new process, undo/redo and {direct.Length} identical DXFs.");
                return;
            }
            folder.Text=Path.Combine(output,"full");
            settings.SheetDxf=true;
            settings.Versions=false;
            ClickAssemblyCommand(page,"exportMenu","Выгрузить всё");
            var timer=Stopwatch.StartNew();
            while ((page.Busy || page.Measuring) && timer.Elapsed.TotalSeconds<240)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            Check(!page.Busy && !page.Measuring && Directory.GetFiles(folder.Text,"*.xlsx").Length==1 &&
                Field<StockPlan>("lastLayout").Edits?.Changed==true,"Full export · "+Field<Label>("status").Text);
            foreach (string path in direct)
            {
                var combined=Path.Combine(folder.Text,"Раскрой DXF",Path.GetFileName(path));
                Check(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(combined)),"Different layouts · "+path);
            }
            Console.WriteLine($"PASS: drag, rotate, margins, undo, reset, {direct.Length} identical DXFs with workbook.");
            return;
        }
        Snap(page,"page");
        Preview(()=>Menu("Последний раскрой"),false,true);
        Check(last==Field<StockPlan>("lastLayout"),"Last preview was recalculated");
        Field<ComboBox>("view").SelectedIndex=1;
        var selectedSheet = SampleSheet(data);
        var row=Field<AssemblyGrid>("table").Rows.Cast<DataGridViewRow>().First(r=>
            r.Tag is ComponentNode n && n.Item == selectedSheet);
        row.Cells["select"].Value=true;
        Preview(()=>Menu("Предпросмотр раскроя · выбрано 1"),true,false);
    }

    private static void CheckManualGestures(SheetLayoutPreview dialog,StockPlan plan,int transferTo,Action<string> snap)
    {
        var controls=Descendants(dialog).ToArray();
        var viewer=controls.OfType<SheetCanvas>().Single();
        var sheets=controls.OfType<ComboBox>().Single();
        var list=controls.OfType<ListBox>().Single();
        var allow=controls.OfType<CheckBox>().Single(c=>c.Text=="Разрешить в вырезах");
        var turn=controls.OfType<Button>().Single(b=>b.AccessibleName=="Повернуть против часовой стрелки");
        var edits=plan.Edits!;
        SheetNester.Board Current()=>edits.Current(sheets.SelectedIndex);
        Point At(double x,double y)=>Point.Round(viewer.Project(x,y));
        Point Tag(int i)=>Point.Round(viewer.Labels.Single(t=>t.Index==i).Center);
        void Click(string caption)=>controls.OfType<Button>().Single(b=>b.Text==caption).PerformClick();
        void Mouse(string action,Point pos,MouseButtons buttons=MouseButtons.Left) =>
            typeof(SheetCanvas).GetMethod("OnMouse"+action,BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(viewer,new object[]{new MouseEventArgs(buttons,1,pos.X,pos.Y,0)});
        void Ctrl(int index)
        {
            Point pt=Tag(index);
            viewer.StartGesture(new MouseEventArgs(MouseButtons.Left,1,pt.X,pt.Y,0),true);
            Mouse("Up",pt);
        }
        void Shift(int index,double dx,double dy)
        {
            Point p=Tag(index);
            var offset=viewer.Project(dx,dy);var zero=viewer.Project(0,0);
            var end=Point.Round(new PointF(p.X+offset.X-zero.X,p.Y+offset.Y-zero.Y));
            Mouse("Down",p);
            Mouse("Move",end);
            Mouse("Up",end);
        }

        sheets.SelectedIndex=1;
        var before=Current();
        list.ClearSelected();
        for (int i=8;i<=11;i++) Ctrl(i);
        Ctrl(9);
        Check(list.SelectedIndices.Count==3,"Ctrl toggles an insert");
        Ctrl(9);
        Check(list.SelectedIndices.Count==4 && !turn.Enabled,"Select inserts 9 through 12");
        Mouse("Down",Tag(8),MouseButtons.Right);
        Check(!viewer.Moving && list.SelectedIndices.Count==4,"No mouse rotation for multiple selection");
        var p=before.Parts[8];
        double dx=before.Parts[5].X-before.Parts[4].X+25;
        allow.Checked=false;
        Shift(8,dx,12);
        Check(Current()==before && controls.Any(c=>c.Text.Contains("включите «Разрешить")),"Manual nesting setting");
        allow.Checked=true;
        Shift(8,dx,12);
        var moved=Current();
        Check(moved.Parts.Skip(8).All(r=>r.Host==moved.Parts[5]) && list.SelectedIndices.Count==4 &&
            moved.Parts.Skip(8).Select((r,i)=>Math.Abs((r.X-moved.Parts[8].X)-(before.Parts[8+i].X-p.X))<1e-6).All(x=>x),
            "Rigid move to the other frame");
        snap("multi");
        Click("Отменить");
        Check(Current()==before,"Undo a group in one action");
        Click("Повторить");
        list.ClearSelected();
        var rib=moved.Parts[8];
        Shift(8,1322.9-rib.Pivot.X,428.51-rib.Pivot.Y);
        Check(Current().Parts[8].Host==Current().Parts[2],"Insert in the sloped opening");
        snap("opening");
        Click("Отменить");

        // Turn both large blanks to make room for one from the other sheet.
        int transferFrom=transferTo+1;
        Check(edits.Compatible(transferFrom,transferTo),"Expected two compatible sheets");
        sheets.SelectedIndex=transferTo;
        for (int i=0;i<2;i++)
        {
            Shift(i,0,330);
            var root=Current().Parts[i];
            var center=viewer.Project(root.Pivot.X,root.Pivot.Y);
            Point start=At(root.Pivot.X+310,root.Pivot.Y);
            Point end=Point.Round(new PointF(center.X,center.Y-100));
            Mouse("Down",start,MouseButtons.Right);
            Mouse("Move",end,MouseButtons.Right);
            Check(viewer.Moving,"RMB drag started");
            if (i==0) snap("turn");
            Mouse("Up",end,MouseButtons.Right);
            var turned=Current().Parts[i];
            Check(Math.Abs(turned.Shape.Angle-90)<1 && Math.Abs(turned.Pivot.X-root.Pivot.X)<.001,
                "Mouse rotation around a fixed pivot");
            Shift(i,430+820*i-turned.Pivot.X,0);
            Check(Math.Abs(Current().Parts[i].Pivot.X-430-820*i)<3,"Position turned blank");
        }
        var destination=Current();
        sheets.SelectedIndex=transferFrom;
        var source=Current();
        list.SelectedIndex=0;
        Click("На лист № "+(transferTo+1));
        Check(sheets.SelectedIndex==transferTo,"Choose compatible sheet");
        Mouse("Down",At(460,700));
        Check(edits.Current(transferFrom)==source && edits.Current(transferTo)==destination,"Reject overlapping transfer");
        Mouse("Down",At(460,700),MouseButtons.Right);
        Check(sheets.SelectedIndex==transferFrom && list.SelectedIndex==0 && Current()==source,"Cancel transfer");
        Click("На лист № "+(transferTo+1));
        Point free=At(2320,700);
        Mouse("Move",free);
        snap("placing");
        Mouse("Down",free);
        Check(edits.Current(transferFrom).Parts.Count==1 && Current().Parts.Count==3 && list.SelectedIndex==2,
            "Place on a compatible sheet");
        snap("transferred");
        Click("Отменить");
        Check(sheets.SelectedIndex==transferFrom && Current()==source && edits.Current(transferTo)==destination,"Undo both sheets");
        Click("Повторить");
        Check(sheets.SelectedIndex==transferTo && Current().Parts.Count==3 && list.SelectedIndex==2,"Redo both sheets");
        Console.WriteLine("PASS: Ctrl selection, separate cutout option, RMB turn, transfer and undo.");
    }
}
