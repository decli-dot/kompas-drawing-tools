using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static AnchoredPopup OpenAssemblyActions(AssemblyPage page,string button)
    {
        var command=PageField<CommandButton>(page,button);
        command.PerformClick();
        var popup=PageField<AnchoredPopup>(page,"actions");
        Check(popup!=null && popup.Visible && popup.AnchorButton==command && command.CurrentTab &&
            Screen.FromControl(command).WorkingArea.Contains(popup.Bounds),
            $"Action panel not available: {button}, enabled={command.Enabled}, visible={command.Visible}, busy={page.Busy}, focus={command.Focused}, open={popup!=null}");
        return popup!;
    }

    private static void ClickAssemblyCommand(AssemblyPage page,string button,string prefix)
    {
        var popup=OpenAssemblyActions(page,button);
        var control=Descendants(popup).OfType<ButtonBase>().Single(entry=>entry.Visible &&
            (entry.AccessibleName??entry.Text).StartsWith(prefix,StringComparison.Ordinal));
        Check(control.Enabled,"Inactive command: "+prefix);
        if (control is CommandButton action) action.PerformClick();
        else typeof(CheckBox).GetMethod("OnClick",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
                .Invoke(control,new object[]{EventArgs.Empty});
        if (popup.Visible) popup.Dismiss();
    }

    private static void CheckSheetLayers()
    {
        using var host=TestWindow(700,590);
        using var preview=new AssemblyPreview { Paused=true, Dock=DockStyle.None };
        host.Controls.Add(preview);
        host.Show();
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        T Field<T>(string name)=>(T)typeof(AssemblyPreview).GetField(name,flags)!.GetValue(preview)!;
        CommandButton Button(string name)=>Field<CommandButton>(name);
        var tree=new AssemblyComposition();
        var root=tree.Add(new ComponentRow { Kind=ComponentKind.Product,Name="Узел" });
        var part=new ComponentRow { Kind=ComponentKind.Part,Name="Образец",Sheet=true,Unfold=true,
            Material="Лист 2;Ст3",ModelThickness=2,HasSheetChamfers=true };
        tree.Add(part,root);
        var sizes=Button("showDimensions");
        var overall=Button("overallLayer");
        var bends=Button("bendLayer");
        var mark=Button("markingLayer");
        var chamfer=Button("chamferLayer");
        var restore=Button("restoreAnnotations");
        var modes=Field<CommandButton[]>("angleModes");
        preview.SetItem(tree,part,ExportOptions.BendAngles);
        Check(!sizes.Visible && !modes.Any(b=>b.Visible),"Sheet controls in model mode");
        Button("showSheet").PerformClick();
        Check(sizes.Visible && !Button("rotateSheet").Enabled && !preview.Controls.OfType<OptionCheck>().Any() &&
            modes[1].CurrentTab && !restore.Enabled,"Layer controls while loading");
        var flat=new CuttingDxf();
        flat.Line(0,0,320,0); flat.Line(320,0,320,150); flat.Line(320,150,0,150); flat.Line(0,150,0,0);
        flat.Circle(155,75,33);
        flat.Bend(40,0,40,150);
        flat.Bend(270,0,270,150);
        var result=new ExportResult {Preview=flat,Dimensions="320 × 150"};
        AssemblyPreview.SheetPicture LoadPicture()
        {
            var p=new AssemblyPreview.SheetPicture(result,part,Field<int>("turns"),Field<double[]?>("rememberedDatum"));
            typeof(AssemblyPreview).GetField("sheet",flags)!.SetValue(preview,p);
            typeof(AssemblyPreview).GetMethod("ApplySheetTools",flags)!.Invoke(preview,null);
            typeof(AssemblyPreview).GetMethod("Schedule",flags)!.Invoke(preview,null);
            return p;
        }
        var picture=LoadPicture();
        void Layout(int width,int height)
        {
            preview.Size=new Size(preview.Dp(width),preview.Dp(height));
            var buttons=preview.Controls.OfType<CommandButton>().Where(b=>b.Visible).ToArray();
            var area=Field<Rectangle>("sheetArea");
            Check(area.Width>0 && area.Height>0 && preview.ClientRectangle.Contains(area),"Missing sheet canvas");
            foreach (var b in buttons)
            {
                Check(preview.ClientRectangle.Contains(b.Bounds) && !area.IntersectsWith(b.Bounds) &&
                    !buttons.Any(o=>o!=b && o.Bounds.IntersectsWith(b.Bounds)),"Clipped or overlapping layer: "+b.Text);
                Check(!string.IsNullOrEmpty(b.AccessibleName??b.Text),"Unnamed preview action");
                if (modes.Contains(b))
                    Check(b.Width>=TextRenderer.MeasureText(b.Text,b.Font,Size.Empty,TextFormatFlags.NoPadding).Width+
                        b.Dp(5)+b.Dp(4),"Angle label clipped: "+b.Text);
            }
            using var image=new Bitmap(preview.Width,preview.Height);
            preview.DrawToBitmap(image,preview.ClientRectangle);
        }
        Layout(690,570); Layout(286,365); Layout(148,540); Layout(253,295);
        Check(!chamfer.Visible && !restore.Enabled,"Feature flag alone exposed a phantom layer");
        part.ProjectedChamfers=false;
        preview.RefreshSheetLayers(part);
        Check(!chamfer.Visible && preview.Ready && mark.Right==bends.Right,"Stale chamfer option after measurement");
        part.ProjectedChamfers=true;
        preview.RefreshSheetLayers(part);
        Check(!chamfer.Visible,"A delayed estimate overrode the rendered sheet");
        flat.Line(7,0,7,150,chamfer:true);
        picture=LoadPicture();
        Layout(690,570); Layout(286,365); Layout(148,540); Layout(253,295);
        Check(chamfer.Visible && preview.Ready && !chamfer.Bounds.IntersectsWith(mark.Bounds),"Newly detected chamfer lines");
        var sourceCount=flat.Geometry.Count;
        chamfer.PerformClick();
        Check(!picture.ShowChamfers && preview.Ready && !preview.BuildingSheet && restore.Enabled &&
            Field<AssemblyPreview.SheetPicture>("sheet")==picture && flat.Geometry.Count==sourceCount &&
            Field<ExportOptions>("sheetOptions")==ExportOptions.BendAngles,"Chamfer toggle must be local");
        restore.PerformClick();
        Check(picture.ShowChamfers && !restore.Enabled && preview.Ready,"Local layer restoration");
        preview.SetItem(tree,part,ExportOptions.BendAngles|ExportOptions.HideChamferLines);
        Check(!picture.ShowChamfers && !restore.Enabled && preview.Ready,"Hidden in the table");
        chamfer.PerformClick();
        Check(picture.ShowChamfers && restore.Enabled && preview.Ready,"Reopen the hidden layer locally");
        preview.SetItem(tree,part,ExportOptions.BendAngles);
        Check(picture.ShowChamfers && !restore.Enabled && preview.Ready,"Table and preview state reconciled");
        string point="";
        for (int step=0;step<40 && !point.StartsWith("Центр");step++)
        {
            picture.SelectSnap(AssemblyPreview.Instrument.Measure,Keys.Right);
            point=picture.ToolCaption(AssemblyPreview.Instrument.Measure)!;
        }
        Check(point.StartsWith("Центр") && !point.Contains("Ø"),"Hole centres must snap without a diameter label");
        picture.ClearMeasure();
        Check(overall.CurrentTab && bends.CurrentTab && overall.AccessibilityObject.Role==AccessibleRole.CheckButton &&
            (overall.AccessibilityObject.State&AccessibleStates.Checked)!=0,"Missing current layer state");
        overall.PerformClick();
        sizes.PerformClick();
        Check(!overall.CurrentTab && !bends.CurrentTab && sizes.Icon==Symbol.PreviewOff,"Hide dimensions");
        sizes.PerformClick();
        Check(!overall.CurrentTab && bends.CurrentTab && !picture.Overall && picture.Bends,"Remember selected layers");
        bends.PerformClick();
        overall.PerformClick();
        Check(overall.CurrentTab && !bends.CurrentTab && preview.Ready && !preview.BuildingSheet &&
            picture==Field<AssemblyPreview.SheetPicture>("sheet"),"Dimension layers rebuilt the sheet");

        Button("datum").PerformClick();
        Layout(148,540); Layout(286,365);
        Check(Button("firstEdge").Visible && Button("lastEdge").Visible && !Button("ruler").Visible,"Base toolbar");
        Button("lastEdge").PerformClick();
        Check(picture.Datum!=null && picture.Datum==picture.EndEdge && picture.Datum[0]==320 &&
            bends.CurrentTab && Button("ruler").Visible,"Choose right edge and show bend distances");
        Button("rotateSheet").PerformClick();
        picture=Field<AssemblyPreview.SheetPicture>("sheet");
        Check(picture.HorizontalEdges && picture.Datum!=null && picture.Datum==picture.EndEdge &&
            picture.DatumName=="Снизу","Rotated edge no longer tracks the cut");
        Button("datum").PerformClick();
        Check(preview.CancelSheetTool() && picture.Datum==picture.EndEdge,"Cancelling changed the base");

        foreach (int i in new[]{2,0,1})
        {
            modes[i].PerformClick();
            Check(modes.Single(b=>b.CurrentTab && b.TabStop)==modes[i] &&
                (modes[i].AccessibilityObject.State&AccessibleStates.Checked)!=0 &&
                Field<ExportOptions?>("previewOverride")== (i==1 ? null : i==2 ? AssemblyPage.AnglesMask : ExportOptions.None),
                "Angle mode, focus or linked values");
        }
        LoadPicture();
        chamfer.PerformClick();
        mark.PerformClick();
        Check(restore.Enabled && !chamfer.CurrentTab && mark.CurrentTab &&
            Field<ExportOptions>("sheetOptions")==ExportOptions.BendAngles &&
            Field<ExportOptions?>("previewOverride")== (ExportOptions.BendAngles|ExportOptions.Mark|ExportOptions.HideChamferLines),
            "Preview overrides changed export options");
        var again=LoadPicture();
        Check(again.HorizontalEdges && again.Datum!=null && again.Datum==again.EndEdge,"Rebuilding lost rotation or datum");
        Button("datum").PerformClick();
        Button("nearestEdge").PerformClick();
        Check(again.Datum==null && !Button("datum").CurrentTab,"Nearest edge did not clear the explicit datum");
        restore.PerformClick();
        Check(!restore.Enabled && chamfer.CurrentTab && !mark.CurrentTab && modes[1].CurrentTab &&
            Field<ExportOptions?>("previewOverride")==null,"Restore original annotations");
        // Return to vertical bends. The height of the pane now limits the
        // extra rows, just as it does in the side panel of the workspace.
        LoadPicture();
        for (int turn=0;turn<3;turn++) Button("rotateSheet").PerformClick();
        for (int x=70;x<=220;x+=30) flat.Bend(x,0,x,150);
        result=new ExportResult {Preview=flat,Dimensions="320 × 150"};
        var dense=LoadPicture();
        Layout(286,365);
        Check(dense.ReducedDimensions,"Missing indication of compact dimension rows");
        Layout(690,570);
        Check(!dense.ReducedDimensions,"Larger view did not restore full dimension rows");
        preview.SetItem(tree,new ComponentRow { Kind=ComponentKind.Part,Sheet=true,Material="Лист 2;Ст3",HasBends=false });
        Check(preview.Flat && !bends.Visible && !Button("datum").Visible && !chamfer.Visible && mark.Visible &&
            !modes.Any(b=>b.Visible) && Field<int>("turns")==0 && Field<double[]?>("rememberedDatum")==null,
            "Stale layer controls on plain plate");
        Layout(286,365);
        preview.SetItem(null,null);
        Check(!sizes.Visible && !mark.Visible && !restore.Visible,"Stale layers on empty preview");
        Console.WriteLine("PASS: inline sheet layers, keyboard state, rotation, base, preview-only annotations and narrow layout.");
    }

    private static void CheckPreviewFrames()
    {
        using var host=TestWindow(640,510);
        using var preview=new AssemblyPreview();
        host.Controls.Add(preview);
        host.Show();
        Application.DoEvents();
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        object? Field(string name)=>typeof(AssemblyPreview).GetField(name,flags)!.GetValue(preview);
        var tree=new AssemblyComposition();
        var root=tree.Add(new ComponentRow{Kind=ComponentKind.Product,Name="Узел"});
        var other=tree.Add(new ComponentRow{Kind=ComponentKind.Part,Name="Планка",Marking="ТЕСТ.02"},root);
        var mesh=new PreviewMesh();
        mesh.Points.AddRange(new[]{System.Numerics.Vector3.Zero,System.Numerics.Vector3.UnitX,System.Numerics.Vector3.UnitY});
        mesh.Indices.AddRange(new[]{0,1,2});
        var opposite=new PreviewMesh();
        opposite.Points.AddRange(new[]{System.Numerics.Vector3.UnitX,System.Numerics.Vector3.One,System.Numerics.Vector3.UnitY});
        opposite.Indices.AddRange(new[]{0,1,2});
        var remember=typeof(AssemblyPreview).GetMethod("Remember",flags)!;
        preview.SetItem(tree,null);
        remember.Invoke(preview,new object[]{root.Item,mesh});
        remember.Invoke(preview,new object[]{other.Item,opposite});
        // A preview can be painted before an application message loop has
        // installed its synchronization context. Completion still belongs to
        // the control's owner, even during a nested paint or a handle change.
        int owner=System.Threading.Thread.CurrentThread.ManagedThreadId;
        int wrongThread=0;
        preview.Invalidated+=(_,_)=>{
            if (System.Threading.Thread.CurrentThread.ManagedThreadId!=owner)
                System.Threading.Interlocked.Increment(ref wrongThread);
        };
        preview.SetItem(tree,root.Item);
        var context=System.Threading.SynchronizationContext.Current;
        try
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            preview.Refresh();
        }
        finally { System.Threading.SynchronizationContext.SetSynchronizationContext(context); }
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while ((Field("rendering")!=null || Field("frame")==null) && timer.ElapsedMilliseconds<7000)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(2);
        }
        Check(Field("rendering")==null && Field("frame") is Bitmap, "A frame must reach the preview without an ambient context");
        Check(System.Threading.Volatile.Read(ref wrongThread)==0, "The renderer invalidated the window from a worker thread");
        preview.SetItem(tree,other.Item);
        preview.Refresh();
        typeof(Control).GetMethod("RecreateHandle",flags)!.Invoke(preview,null);
        for (int i=0;i<8;i++)
        {
            preview.SetItem(tree,i%2==0 ? root.Item : other.Item);
            preview.Refresh();
        }
        var time=System.Diagnostics.Stopwatch.StartNew();
        while ((Field("rendering")!=null || Field("frame")==null) && time.ElapsedMilliseconds<7000)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(2);
        }
        var rect=(Rectangle)typeof(AssemblyPreview).GetProperty("Area",flags)!.GetValue(preview);
        Check(Field("frameSource")==opposite && Field("frame") is Bitmap bitmap && bitmap.Size==rect.Size,
            "The final frame must be from the current component");
        var rotation=(System.Numerics.Matrix4x4)typeof(AssemblyPreview).GetProperty("Rotation",flags)!.GetValue(preview);
        var size=MeshRenderer.Fit(opposite,rotation);
        using var expected=MeshRenderer.ScreenFrame(opposite,rect.Size,rotation,size.Pivot,size.Span,
            System.Numerics.Vector2.Zero,1,InterfaceStyle.Subtle,false,default);
        int ink=0;
        for (int y=3;y<rect.Height;y+=13)
            for (int x=3;x<rect.Width;x+=13)
            {
                var actual=((Bitmap)Field("frame")!).GetPixel(x,y);
                Check(actual==expected.GetPixel(x,y),"Superseded pixels appeared after switching the part");
                if (actual.ToArgb()!=InterfaceStyle.Subtle.ToArgb()) ink++;
            }
        Check(ink>0,"The mesh is visible");
        preview.SetItem(tree,root.Item);
        Check(Field("frame")==null,"Clear stale frames before requesting the next one");
        preview.Refresh();
        preview.SetItem(null,null);
        preview.Dispose();
        Application.DoEvents();
        Check(Field("rendering")==null && Field("frame")==null, "A closed preview retained a frame");
        Check(System.Threading.Volatile.Read(ref wrongThread)==0, "The preview must repaint on its UI thread");
        Console.WriteLine("PASS: UI-thread preview frames, handle recreation, cancellation, selected pixels and disposal.");
    }

    private static void CheckAssemblyWorkspace()
    {
        const string issue = "Гиб 1 · до кромки 10 мм, минимум 12 мм";
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Бак", Marking="Т.01" });
        var plate = data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Уголок", Marking="Т.01.01",
            Sheet=true, HasBends=true, HasSheetChamfers=true, Unfold=true, NoDrawing=true, Dimensions="125,0 × 245,0",
            Material="Лист 2 ГОСТ 19903-2015;08Х18Н10 (AISI 304)", SheetIssues=new[]{new ReviewIssue(issue,IssueLevel.Error)} },root);
        var flat = data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Пластина", Marking="Т.01.02",
            Sheet=true, HasBends=false, HasSheetChamfers=true, Unfold=true, Dimensions="60,0 × 40,0", Material="Лист 3;Ст3" },root);
        var tube = data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Стойка", Marking="Т.01.03",
            Material="Труба 60х3 08Х18Н10", Dimensions="500,0", TubeFeatures=(1,1) },root);
        using var form = new Form { Opacity=0, ShowInTaskbar=false };
        using var tabs = new TabControl { Dock=DockStyle.Fill };
        var page = new AssemblyPage(autosave:false);
        var grid = PageField<AssemblyGrid>(page,"table");
        var pane = PageField<AssemblyPreview>(page,"preview");
        var filter = PageField<OptionCheck>(page,"onlyIssues");
        var search = PageField<TextBox>(page,"search");
        var export = PageField<CommandButton>(page,"export");
        var mark = PageField<CommandButton>(page, "markMenu");
        var sourceState = PageField<Label>(page, "sourceState");
        var sourceAction = PageField<CommandButton>(page, "sourceAction");
        void CheckAction(CommandButton action)
        {
            var bar = action.Parent!;
            Check(action.Visible && action.Enabled && mark.Visible && action.Icon==Symbol.Download &&
                action.Text=="Экспорт" && action.Style==CommandStyle.Accent && bar.ClientRectangle.Contains(action.Bounds) &&
                action.Width >= action.GetPreferredSize(Size.Empty).Width && mark.Right < action.Left &&
                bar.GetChildAtPoint(new Point(action.Left + 4, action.Top + action.Height/2), GetChildAtPointSkip.Invisible) == action,
                "Export clipped or intercepted at width " + bar.Width);
        }
        DataGridViewRow Row(ComponentNode node) => grid.Rows.Cast<DataGridViewRow>().Single(r => r.Tag == node);
        void Resize(int w)
        {
            form.ClientSize = new Size(grid.HeaderPixels(w),grid.HeaderPixels(660));
            Application.DoEvents();
        }
        tabs.TabPages.Add(page);
        form.Controls.Add(tabs);
        form.Show();
        Resize(1070);
        page.ShowComposition();
        var picker = PageField<AssemblySourcePicker>(page, "sourcePicker");
        var open = PageField<CommandButton>(page, "open");
        var more = PageField<CommandButton>(page, "otherActions");
        var workspace = (TableLayoutPanel)open.Parent!.Parent!;
        Check(picker.Browse.Icon == Symbol.Folder,"Choose file action");
        var package = new AssemblyPackagePage(null, _=>{});
        tabs.TabPages.Add(package);
        var other = Descendants(package).OfType<AssemblySourcePicker>().Single();
        foreach (int width in new[]{1070, 480, 415, 1070})
        {
            Resize(width);
            Check(!page.Busy && !page.Measuring && !grid.Visible && !pane.Visible &&
                !search.Visible && !export.Visible && picker.Visible && picker.Enabled &&
                !open.Visible && !open.Parent.Visible && workspace.GetRowHeights()[0]==0,
                "The initial tab must wait for a source before connecting to KOMPAS");
            var active = picker.Active;
            var browse = picker.Browse;
            Check(picker.Controls.OfType<Label>().Single().Text=="Выберите исходный документ" &&
                picker.Controls.OfType<CommandButton>().Count()==3 &&
                active.Text=="Из открытого документа" && browse.Text=="Открыть документ…" &&
                active.Visible && browse.Visible && (active.Top==browse.Top && active.Right<browse.Left ||
                    active.Left==browse.Left && active.Bottom<browse.Top) &&
                active.Width==browse.Width && active.Width>=active.GetPreferredSize(Size.Empty).Width &&
                browse.Width>=browse.GetPreferredSize(Size.Empty).Width &&
                Math.Abs(active.Left-(picker.Width-browse.Right))<=1,
                "The initial buttons must be centered, legible, and equally wide");
            Check(more.Visible && more.Enabled && more.Text=="Другие действия ▾" &&
                more.AccessibleName=="Другие действия" && more.Style==CommandStyle.Quiet &&
                more.Top>browse.Bottom && Math.Abs(more.Left-(picker.Width-more.Right))<=1 &&
                new[]{active,browse,more}.All(b=>picker.ClientRectangle.Contains(b.Bounds) &&
                    b.Width>=b.GetPreferredSize(Size.Empty).Width &&
                    picker.GetChildAtPoint(new Point(b.Left+b.Width/2,b.Top+b.Height/2))==b),
                "Other source actions must be centered below the document choices");
            var extra=OpenAssemblyActions(page,"otherActions");
            var commands=Descendants(extra).OfType<CommandButton>().Where(b=>b.Visible && b.Text.Length>0)
                .OrderBy(b=>b.TabIndex).ToArray();
            Check(extra.Text=="Другие действия" && commands.Select(b=>b.Text).SequenceEqual(new[]{
                    "Прочитать с диска…","DXF из открытой детали…","Проверить сетевые ссылки…" }) &&
                commands.Select(b=>b.Icon).SequenceEqual(new[]{Symbol.Clock,Symbol.Download,Symbol.Link}) &&
                commands.All(b=>b.Enabled && b.Width>=b.GetPreferredSize(Size.Empty).Width) &&
                Descendants(extra).OfType<Label>().Any(l=>l.Text.Contains("в отдельном КОМПАСе")),
                "Source menu must offer only the three additional actions with the separate-session hint");
            more.PerformClick();
            Check(!extra.Visible && !more.CurrentTab,"Second click must close the source actions");
            tabs.SelectedTab = package;
            Application.DoEvents();
            Check(other.Visible && other.Controls.OfType<CommandButton>().Count()==2 &&
                other.Active.Height==active.Height && other.Browse.Height==browse.Height &&
                other.Browse.Text=="Открыть сборку…" && other.Active.Text=="Из активной сборки",
                "Package commands must stay assembly-only");
            tabs.SelectedTab = page;
            page.ShowComposition();
            Application.DoEvents();
        }
        Resize(1070);
        var pendingMenu=OpenAssemblyActions(page,"otherActions");
        page.Display(data);
        Check(!pendingMenu.Visible && !more.CurrentTab && !more.Visible && open.Visible && open.Enabled &&
            open.Text=="Сборка ▾" && workspace.GetRowHeights()[0]>0,"Source controls must give way to the loaded toolbar");
        tabs.SelectedTab = package;
        tabs.SelectedTab = page;
        page.ShowComposition();
        Check(!page.Busy && !picker.Visible && grid.Visible && grid.Rows.Count>0 &&
            PageField<AssemblyComposition>(page, "composition")==data, "Keep current assembly when returning to tab");
        page.Display(null);
        Check(picker.Visible && picker.Enabled && more.Visible && !open.Visible && !grid.Visible && !pane.Visible,
            "Closing a document must restore the initial choices");
        bool Offers(string text)
        {
            var popup=OpenAssemblyActions(page,"open");
            bool found=Descendants(popup).OfType<CommandButton>().Any(x=>x.Enabled && x.Text==text);
            popup.Dismiss();
            return found;
        }
        var disk=new AssemblyComposition();
        disk.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Узел", FileName=@"C:\test\read.a3d",
            FileTime=DateTime.UtcNow });
        disk.RecordSources(new(),false,false,true,true);
        disk.ConfirmDiskRead();
        page.Display(disk);
        Check(!more.Visible && open.Visible && open.Text=="С диска ▾" && Offers("Заново прочитать с диска") &&
            Offers("Закрыть сохранённую версию") && !Offers("DXF из открытой детали…"),"Saved document actions");
        page.Display(null);
        Check(!open.Visible && more.Visible && more.Enabled,"Reset after a disk read");
        Console.WriteLine("PASS: empty document picker, three other actions, assembly-only package, tab return and disk reset.");
        foreach (var sample in new[] { (plate.Item,true,false), (tube.Item,false,true),
            (new ComponentRow {Kind=ComponentKind.Part,Name="Вал",Material="Сталь 45"},false,false) })
        {
            var (item, dxf, iges) = sample;
            var single = new AssemblyComposition();
            var rootPart = single.Add(item);
            single.ExplainMissingLinks();
            page.Display(single);
            Check(single.StandalonePart && single.PositionCount==1 && single.UniqueComponents.Single()==rootPart &&
                single.Positions.Single()==item && item.Quantity==1 && item.CanDxf==dxf && item.CanIges==iges &&
                export.Enabled && export.Visible && export.Text==(dxf || iges ? "Экспорт" : "Папка и настройки") &&
                Offers("DXF из открытой детали…")==dxf && grid.Visible && grid.Rows.Count==1 && grid.Rows[0].Tag==rootPart &&
                open.Visible && !more.Visible && open.Text=="Деталь ▾" && !Offers("Восстановить связи…") && !Offers("Сверить спецификации A3D и CDW…"),
                "Standalone M3D must have one row, native capabilities and only applicable actions");
            if (dxf || iges)
            {
                Resize(415);
                CheckAction(export);
                InspectExport(page,dialog=>Check(dialog.Scope.Summary=="1 позиция" &&
                    ((Button)dialog.AcceptButton!).Text=="Выгрузить 1 позицию","Standalone part captions"));
                grid.Rows[0].Cells["select"].Value = true;
                CheckAction(export);
                grid.Rows[0].Cells["select"].Value = false;
                Resize(1070);
            }
            else
            {
                Check(!mark.Visible && PageField<Label>(page,"status").Text.Contains("нет DXF или IGES"),
                    "A part without export formats must offer folder and settings only");
                InspectExport(page,dialog=>Check(dialog.AcceptButton==dialog.CancelButton &&
                    !Descendants(dialog).OfType<Button>().Any(b=>b.Visible && b.Text.StartsWith("Выгрузить")) &&
                    dialog.Scope.Choices.Length==0,"Cannot start export without available formats"));
            }
            var viewMode=PageField<ComboBox>(page,"view");
            viewMode.SelectedIndex=1;
            Check(grid.Rows.Cast<DataGridViewRow>().Count(r=>r.Tag==rootPart)==1,"Standalone part lost in summary");
            viewMode.SelectedIndex=0;
            Check(AssemblyVersion.Capture(single,_=>"model",new System.Collections.Generic.Dictionary<ComponentRow,ExportOptions>())
                .Items.Count==1,"Missing standalone part in a version");
        }
        page.Display(null);
        Console.WriteLine("PASS: standalone sheet DXF, tube IGES, review-only part, summary and versions.");
        const string why="Почему остановлена выгрузка…";
        AssemblyComposition Recalculated()
        {
            var result=new AssemblyComposition();
            result.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Узел", FileName=@"C:\test\root.a3d" });
            result.RecordSources(new(),true,true,true,true);
            return result;
        }
        const string ignore="Игнорировать изменения";
        // A null decision means that even a single source prompt is unexpected.
        void CheckSourcePrompt(Action trigger, bool? allow, params string[] expected)
        {
            bool valid = true;
            int prompts = 0;
            using var timer = new Timer { Interval=25 };
            timer.Tick += (_,_) =>
            {
                var dialog=Application.OpenForms.OfType<ContentDialog>().FirstOrDefault();
                if (dialog==null) return;
                dialog.Opacity=0;
                prompts++;
                var buttons=Descendants(dialog).OfType<CommandButton>().ToArray();
                var button=buttons.FirstOrDefault(b=>b.Text==ignore);
                var message=string.Join(" ",Descendants(dialog).OfType<TextBox>().Select(b=>b.Text));
                valid &= expected.All(message.Contains);
                valid &= !page.Busy && dialog.AcceptButton==dialog.CancelButton && button!=null &&
                    buttons.Any(b=>b.Text=="Прочитать с диска") && button.Width>=button.GetPreferredSize(Size.Empty).Width;
                if (allow==true && button!=null) button.PerformClick();
                else dialog.Close();
            };
            timer.Start();
            trigger();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while (page.Busy && watch.Elapsed.TotalSeconds<10) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
            Application.DoEvents();
            Check(!page.Busy && valid && prompts==(allow.HasValue?1:0),
                "Offer the source once at read time, never when exporting or redisplaying the same tree");
        }
        var recalculated=Recalculated();
        var sourceStatus=PageField<Label>(page,"status");
        CheckSourcePrompt(()=>page.ReadComposition("Тест","Чтение…",_=>recalculated),false);
        Check(!recalculated.IgnoringAssemblyChanges && sourceStatus.Text==recalculated.SourceNotice && Offers(why),
            "Cancel must keep the warning and guidance for the current assembly");
        CheckSourcePrompt(()=>page.Display(recalculated,true),null);
        CheckSourcePrompt(PageField<CommandButton>(page,"reportsMenu").PerformClick,null);
        Check(!recalculated.IgnoringAssemblyChanges && sourceStatus.Text.Contains("Нажмите здесь"),
            "Blocked export must point back to the source choice without a dialog");
        CheckSourcePrompt(()=>typeof(Control).GetMethod("OnClick",System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(sourceStatus,new object[]{EventArgs.Empty}),true);
        Check(recalculated.IgnoringAssemblyChanges && !Offers(why) &&
            PageField<Label>(page,"title").Text.Contains("игнорируются"),"Visible override for the loaded assembly");
        ClickAssemblyCommand(page,"open",ignore);
        Check(!recalculated.IgnoringAssemblyChanges && Offers(why),"The model menu must restore the default guard");
        CheckSourcePrompt(()=>ClickAssemblyCommand(page,"open",ignore),true);
        var nextRead=Recalculated();
        CheckSourcePrompt(()=>page.ReadComposition("Тест","Обновление…",_=>nextRead),true);
        Check(nextRead.IgnoringAssemblyChanges,"The user can approve the new reading immediately");
        Console.WriteLine("PASS: source prompt on read and refresh, defer, no export prompt, status and menu retry.");
        var components=new AssemblyComposition();
        var parent=components.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Изделие", FileName=@"C:\test\main.a3d" });
        var nested=components.Add(new ComponentRow { Kind=ComponentKind.Assembly, Name="Узел", FileName=@"C:\test\sub.a3d" },parent);
        var detail=components.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Вал", FileName=@"C:\test\shaft.m3d" },nested);
        components.RecordSources(new(){nested.Item.FileName,detail.Item.FileName},false,false,false,false);
        CheckSourcePrompt(()=>page.ReadComposition("Тест","Чтение…",_=>components),false,
            "Подсборка · sub.a3d","Деталь · shaft.m3d","геометрия с диска","Проверьте результат");
        Check(!detail.Item.ChangeApproved && Offers(why),"Cancel must block exports for changed children");
        Resize(415);
        void CheckSourceState(string expected)
        {
            Check(sourceAction.Width >= sourceAction.GetPreferredSize(Size.Empty).Width,
                "Truncated source action before search or resize");
            search.Text = "Вал";
            search.Clear();
            filter.Checked = true;
            filter.Checked = false;
            tabs.SelectedTab = package;
            tabs.SelectedTab = page;
            page.ShowComposition();
            Application.DoEvents();
            Check(sourceState.Visible && sourceState.Text == expected && sourceAction.Visible && sourceAction.Enabled &&
                sourceState.Width >= TextRenderer.MeasureText(sourceState.Text, sourceState.Font).Width &&
                sourceAction.Parent!.ClientRectangle.Contains(sourceAction.Bounds),
                "Source choice lost after search, filter and tab switch: " + expected);
        }
        CheckSourceState("Выгрузка заблокирована");
        CheckSourcePrompt(sourceAction.PerformClick,true,"sub.a3d","shaft.m3d");
        CheckSourceState("Изменения игнорируются");
        Check(nested.Item.ChangeApproved && detail.Item.ChangeApproved && !parent.Item.ChangeApproved,
            "A clean head assembly with modified children must also trigger the source choice");
        sourceAction.PerformClick();
        CheckSourceState("Выгрузка заблокирована");
        Resize(1070);
        Check(!detail.Item.ChangeApproved && !nested.Item.ChangeApproved,"Revoke approval for all affected models");
        page.Display(data,false);
        Check(Offers("Прочитать сохранённую версию…") && !Offers(why) && !Offers(ignore+"…"),"Only show current source issues");
        pane.Paused = true;
        grid.CurrentCell = Row(plate).Cells["name"];
        Check(Row(plate).Cells["name"].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.BentSheet)) &&
            Row(flat).Cells["name"].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.Plate)) &&
            Row(tube).Cells["name"].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.RoundTube)) &&
            Row(plate).Cells["name"].Style.Padding.Left>=grid.HeaderPixels(29) &&
            grid.CopyValue(false)==plate.Item.DisplayName,"Details and blanks use the same symbols without editing names");
        Check(pane.Visible && !grid.Columns["angles"].Visible && !grid.Columns["mark"].Visible &&
            grid.Columns["result"].Displayed && Row(plate).Cells["name"].FormattedValue.ToString()!.Contains("Т.01.01 БЧ") &&
            Row(plate).Cells["result"].Value.Equals(issue) && PageField<Label>(page,"detail").Text.Contains(issue) &&
            !Row(plate).Cells["material"].FormattedValue.ToString()!.Contains("19903") &&
            grid.CopyValue(true).Contains("19903") && grid.CopyValue(true).Contains("Т.01.01 БЧ"),
            "Compact view must keep the original data and render the selected issue");
        var errors = PageField<LinkLabel>(page,"errorLink");
        var warnings = PageField<LinkLabel>(page,"warningLink");
        var advice = PageField<LinkLabel>(page,"recommendationLink");
        Check(errors.Text=="Ошибок 1" && errors.Enabled && !warnings.Enabled && !advice.Enabled,
            "A measured bend violation must have its own counter");
        using (var pixels=new Bitmap(advice.Width,advice.Height))
        using (var graphics=Graphics.FromImage(pixels))
        using (var paint=new PaintEventArgs(graphics,advice.ClientRectangle))
        {
            graphics.Clear(Color.Magenta);
            typeof(Control).GetMethod("OnPaint",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
                .Invoke(advice,new object[]{paint});
            Check(pixels.GetPixel(0,0).ToArgb()==advice.BackColor.ToArgb(),
                "An empty counter must erase the previous text after relayout");
        }
        var reviewBatch = new ProductionBatch(data.Product);
        plate.Item.Amount = flat.Item.Amount = new MaterialAmount(1,null);
        var first = new ProductionItem(plate.Item);
        var second = new ProductionItem(flat.Item);
        first.Issues.Add(issue,IssueLevel.Error);
        first.Issues.Add(issue);
        first.Issues.Add("Проверить обозначение");
        var unresolved = new UnresolvedMirrorException("Не удалось определить зеркальное исполнение");
        first.RecordInspectionFailure(unresolved);
        plate.Item.PreviewIssue = ReviewIssue.InspectionFailure(unresolved.Message,unresolved);
        second.Issues.Add("Подходит меньший формат",IssueLevel.Recommendation);
        reviewBatch.Items.AddRange(new[]{first,second});
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(AssemblyPage).GetMethod("AcceptReview",flags)!.Invoke(page,new object[]{reviewBatch,true});
        typeof(AssemblyPage).GetMethod("RefreshChecks",flags)!.Invoke(page,null);
        var counts = new ReviewCounts(reviewBatch.Review().SelectMany(p=>p.Issues));
        Check(counts.Errors==1 && counts.Recommendations==1 && counts.Warnings==2 &&
            filter.Text.EndsWith("(2)") && errors.Text+" · "+warnings.Text+" · "+advice.Text==counts.Summary &&
            PageField<System.Collections.Generic.List<string>>(page,"log")[0].Contains(counts.Summary) &&
            Row(plate).Cells["result"].FormattedValue.Equals("Ошибок 1\nПредупреждений 2") &&
            Row(plate).Cells["result"].ToolTipText.Contains("Предупреждение · Проверить обозначение") &&
            Row(flat).Cells["result"].ToolTipText.Contains("Рекомендация · Подходит меньший формат"),
            "Mixed levels, deduplication, unique positions and report totals");
        plate.Item.PreviewProblem = "";
        foreach (int w in new[]{1050,470,1050})
        {
            Resize(w);
            var bar=errors.Parent!;
            Check(new[]{errors,warnings,advice}.All(link=>link.Visible && link.Enabled && link.TabStop &&
                    bar.ClientRectangle.Contains(link.Bounds) && !link.Bounds.IntersectsWith(PageField<Label>(page,"status").Bounds)) &&
                errors.Right<warnings.Left && warnings.Right<advice.Left,"Review counters overlap at "+w);
        }
        var document=OpenAssemblyActions(page,"open");
        CommandButton DocButton(string title)=>Descendants(document).OfType<CommandButton>().Single(b=>b.Text==title);
        Check(DocButton("Обновить состав").Visible && !DocButton("Сохранить версию").Visible,"Initial document page");
        DocButton("Связи").PerformClick();
        Check(DocButton("Восстановить связи…").Visible && !DocButton("Обновить состав").Visible,"Link actions");
        DocButton("Версии").PerformClick();
        Check(DocButton("Сохранить версию").Visible && !DocButton("Восстановить связи…").Visible,"Version actions");
        document.Dismiss();
        var checkPanel=OpenAssemblyActions(page,"inspect");
        Check(Descendants(checkPanel).OfType<Label>().Any(l=>l.Text==counts.Summary) &&
            Descendants(checkPanel).OfType<CommandButton>().Count(b=>b.Text.Contains("F8"))==2,"Check results and shortcuts");
        var firstSwitch=Descendants(checkPanel).OfType<OptionCheck>().Single();
        firstSwitch.Checked=true;
        Check(checkPanel.IsDisposed && filter.Checked,"Apply issues filter");
        checkPanel=OpenAssemblyActions(page,"inspect");
        var secondSwitch=Descendants(checkPanel).OfType<OptionCheck>().Single();
        Check(secondSwitch.Checked,"Restore issue filter state");
        secondSwitch.Checked=false;
        Check(!filter.Checked && checkPanel.IsDisposed,"Clear issue filter");

        DataGridViewRow[] VisibleRows() => grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Visible).ToArray();
        var before = VisibleRows();
        Row(tube).Cells["select"].Value=true;
        var noSheets=OpenAssemblyActions(page,"productionMenu");
        Check(Descendants(noSheets).OfType<Label>().Any(l=>l.Text.Contains("нет листовых заготовок")) &&
            Descendants(noSheets).OfType<CommandButton>().Single(b=>b.Text=="Выгрузить DXF").Enabled==false,
            "A tube-only selection must not prompt for an output folder");
        noSheets.Dismiss();
        ActivateCounter(warnings);
        Check(VisibleRows().SequenceEqual(new[]{Row(plate)}) && !form.OwnedForms.OfType<AnchoredPopup>().Any() &&
            warnings.AccessibleDescription=="Снять фильтр" && warnings.Text.EndsWith("×") &&
            !filter.Checked && filter.Text.EndsWith("(2)") && Row(tube).Cells["select"].Value is true &&
            PageField<Label>(page,"status").Text.Contains("Найдено 1") &&
            PageField<Label>(page,"status").Text.Contains("скрыто фильтром 1"), "Mixed position or hidden selection lost");
        var choicesPanel=OpenAssemblyActions(page,"markMenu");
        var checks=Descendants(choicesPanel).OfType<OptionCheck>().ToArray();
        var sheetsChoice=checks.Single(c=>c.AccessibleName=="Все листы");
        var foundChoice=checks.Single(c=>c.AccessibleName=="Найденные");
        void MarkFound()=>typeof(CheckBox).GetMethod("OnClick",flags)!.Invoke(foundChoice,new object[]{EventArgs.Empty});
        Check(Descendants(choicesPanel).OfType<Label>().Any(l=>l.Text.Contains("скрыто 1")),"Show hidden marks");
        MarkFound();
        Check(choicesPanel.Visible && sheetsChoice.CheckState==CheckState.Indeterminate &&
            foundChoice.Checked && Row(plate).Cells["select"].Value is true && Row(tube).Cells["select"].Value is true,
            "Select found, preserve hidden and show partial sheet choice");
        MarkFound();
        Check(!sheetsChoice.Checked && Row(plate).Cells["select"].Value is false && Row(tube).Cells["select"].Value is true,
            "Clear only the matches");
        var markHint=Descendants(choicesPanel).OfType<Label>().Single(l=>l.Text.StartsWith("Отмечено "));
        Descendants(choicesPanel).OfType<CommandButton>().Single(b=>b.Text=="Снять все").PerformClick();
        Check(markHint.Text=="Без отметок — экспорт всех заготовок (3)" &&
            Row(plate).Cells["select"].Value is false && Row(tube).Cells["select"].Value is false,
            "Clearing marks under a filter must announce the entire export scope");
        var pipes=checks.Single(c=>c.AccessibleName=="Все трубы");
        typeof(CheckBox).GetMethod("OnClick",flags)!.Invoke(pipes,new object[]{EventArgs.Empty});
        Check(markHint.Text=="Отмечено 1 из 3 · скрыто 1","A new mark must restore the filtered selection count");
        choicesPanel.Dismiss();
        ActivateCounter(advice);
        Check(VisibleRows().SequenceEqual(new[]{Row(flat)}) && !warnings.Text.Contains("×") && advice.Text.Contains("×"),
            "Changing the category must replace the previous filter");
        ActivateCounter(advice);
        Check(before.SequenceEqual(VisibleRows()) && grid.CurrentRow==Row(plate) && Row(tube).Cells["select"].Value is true,
            "Repeated click must restore the original tree, current position and selection");
        search.Text="Т.01.01";
        ActivateCounter(advice);
        Check(VisibleRows().Length==0 && search.Text=="Т.01.01" && advice.Enabled && errors.Enabled,
            "The category must intersect the current search without altering totals");
        ActivateCounter(advice);
        Check(search.Text=="Т.01.01" && Row(plate).Visible && !Row(flat).Visible, "Keep search on reset");
        search.Clear();
        filter.Checked=true;
        var withIssues = VisibleRows();
        ActivateCounter(errors);
        Check(VisibleRows().SequenceEqual(new[]{Row(plate)}), "Single issue should filter the table");
        ActivateCounter(errors);
        Check(filter.Checked && withIssues.SequenceEqual(VisibleRows()), "Preserve general issue filter");
        ActivateCounter(warnings);
        filter.Checked=false;
        Check(before.SequenceEqual(VisibleRows()) && !warnings.Text.Contains("×"), "Return to all items");
        var tableView=PageField<ComboBox>(page,"view");
        tableView.SelectedIndex=1;
        PageField<System.Collections.Generic.List<(ComponentRow,string)>>(page,"errors").Add((data.Product,"Ошибка записи"));
        typeof(AssemblyPage).GetMethod("RefreshChecks",flags)!.Invoke(page,null);
        Check(errors.Text=="Ошибок 2","Product-level errors must stay visible in summary view");
        ActivateCounter(errors);
        Check(VisibleRows().Length==2 && Row(root).Visible && Row(plate).Visible && tableView.SelectedIndex==1,
            "Include the failed report in the filtered summary");
        ActivateCounter(errors);
        Check(tableView.SelectedIndex==1 && VisibleRows().Length==3 && VisibleRows().All(r=>r.Tag!=root),
            "Return to the original summary after product-level errors");
        ActivateCounter(advice);
        typeof(AssemblyPage).GetMethod("AcceptReview",flags)!.Invoke(page,new object[]{new ProductionBatch(data.Product),true});
        typeof(AssemblyPage).GetMethod("RefreshChecks",flags)!.Invoke(page,null);
        Check(VisibleRows().Length==0 && advice.Enabled && advice.AccessibleName=="Рекомендаций 0",
            "A filter must remain removable after its last issue disappears");
        ActivateCounter(advice);
        Check(!advice.Enabled && VisibleRows().Length==3, "Empty category reset");
        tableView.SelectedIndex=0;
        ActivateCounter(errors);
        page.Display(data,false);
        pane.Paused=true;
        grid.CurrentCell = Row(plate).Cells["name"];
        Check(errors.Text=="Ошибок 1" && warnings.Text=="Предупреждений 0" && advice.Text=="Рекомендаций 0",
            "Stale counters after refreshing the assembly");
        Check(before.Length==VisibleRows().Length, "Category filter leaked into the next assembly");
        Console.WriteLine("PASS: three review counters, per-category filters, selection, search, reset and resizing.");
        CheckAction(export);
        InspectExport(page,dialog=>Check(!dialog.Scope.Selected && dialog.Scope.Choices.Length==3 &&
            dialog.Scope.Dxf==2 && dialog.Scope.Iges==1,"Default export includes all eligible rows"));
        Resize(415);
        CheckAction(export);
        Row(plate).Cells[0].Value=true;
        CheckAction(export);
        Row(tube).Cells[0].Value=true;
        CheckAction(export);
        Check(sourceState.Text == "Открытая модель" && !sourceAction.Visible, "Stale source warning");
        Resize(1070);
        InspectExport(page,dialog=>Check(dialog.Scope.Selected && dialog.Scope.Choices.Length==2 &&
            dialog.Scope.Dxf==1 && dialog.Scope.Iges==1 && ((Button)dialog.AcceptButton!).Text=="Выгрузить 2 позиции",
            "Selected export scope"));
        PageField<CommandButton>(page,"parameters").PerformClick();
        Check(PageField<CommandButton>(page, "sheets").CurrentTab && !PageField<CommandButton>(page, "tubes").CurrentTab &&
            PageField<CommandButton>(page, "sheets").Style != CommandStyle.Accent, "Sheet mode is a tab, not an action");
        Check(!pane.Visible && grid.Columns["name"].Frozen && grid.Columns["angles"].Visible && !grid.Columns["threads"].Visible &&
            !Row(tube).Visible && Row(plate).Visible && Row(flat).Visible,"Sheet parameters only");
        Check(!grid.Columns["rightAngles"].Visible && grid.Columns["angles"].HeaderText=="Углы гиба" &&
            grid.Columns["select"].HeaderText=="Выгрузить","Single bend-annotation selector");
        void ClickOption(string key,ComponentNode? position=null)
        {
            var cell=Row(position ?? plate).Cells[key];
            grid.CurrentCell=cell;
            var args=new DataGridViewCellMouseEventArgs(cell.ColumnIndex,cell.RowIndex,4,4,
                new MouseEventArgs(MouseButtons.Left,1,4,4,0));
            typeof(DataGridView).GetMethod("OnCellMouseClick",System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(grid,new object[]{args});
        }
        var choices=PageField<ContextMenuStrip>(page,"commandMenu");
        Check(choices is WorkshopMenu && choices.Renderer is ChoiceMenuRenderer,"Shared context menu theme");
        choices.Opacity=0;
        const string lines="chamferLines";
        const ExportOptions hide=ExportOptions.HideChamferLines;
        var lineColumn=grid.Columns[lines];
        var lineMenu=lineColumn.HeaderCell.ContextMenuStrip;
        void BulkLines(int scope,int mode)
        {
            var entry=(ToolStripMenuItem)lineMenu.Items[scope];
            Check(entry.Enabled && entry.DropDownItems.Count==2,"Chamfer line scope");
            entry.DropDownItems[mode].PerformClick();
        }
        bool VisibleLines(ComponentNode node) => Row(node).Cells[lines].Value is true;
        Check(lineColumn.Visible && lineColumn.HeaderText=="Линии фасок" && VisibleLines(plate) && VisibleLines(flat) &&
            !Row(flat).Cells[lines].ReadOnly && Row(tube).Cells[lines].ReadOnly &&
            !tube.Item.AvailableOptions.HasFlag(hide),"Default thin strokes on sheet parts only");
        Check(AssemblyPage.PartDxfModes(plate.Item).Select(p=>p.Options).SequenceEqual(new[]{
            ExportOptions.None,ExportOptions.Mark,hide,hide|ExportOptions.Mark}),"Quick DXF mode and marking");
        ClickOption(lines);
        Check(choices.Visible && choices.Items.Count==2 && choices.Items[0].Text=="Скрыть" &&
            choices.Items[1].Text=="Тонкие линии" && ((ToolStripMenuItem)choices.Items[1]).Checked,
            "Chamfer line choices and default");
        choices.Items[0].PerformClick();
        choices.Close();
        Check(!VisibleLines(plate) && VisibleLines(flat),"Hide strokes on one part");
        foreach(var key in new[]{Keys.Space,Keys.Enter,Keys.Alt|Keys.Down})
        {
            var args=new KeyEventArgs(key);
            typeof(DataGridView).GetMethod("OnKeyDown",System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(grid,new object[]{args});
            Check(args.SuppressKeyPress && choices.Visible && ((ToolStripMenuItem)choices.Items[0]).Checked,
                "Reopen chamfer menu from keyboard");
            choices.Close(ToolStripDropDownCloseReason.Keyboard);
            Check(!VisibleLines(plate),"Closing the menu must not apply a change");
        }
        foreach(int width in new[]{470,1050})
        {
            Resize(width);
            Check(grid.CurrentCell==Row(plate).Cells[lines] &&
                grid.GetCellDisplayRectangle(lineColumn.Index,Row(plate).Index,true).Width>=lineColumn.Width-1,
                "Keep the current line selector in view across resize "+width);
        }
        var annotations=ExportOptions.BendAngles|ExportOptions.RightAngles|ExportOptions.Mark;
        var hidden=AssemblyPage.SetAnnotation(annotations,hide,false);
        Check(hidden==(annotations|hide) && !AssemblyPage.EnabledFor(hidden,hide) &&
            AssemblyPage.SetAnnotation(hidden,hide,true)==annotations,"Separate visibility of chamfer and bend annotations");
        BulkLines(1,0);
        BulkLines(3,1);
        Check(VisibleLines(plate) && !VisibleLines(flat),"Only marked sheets");
        BulkLines(1,1);
        Check(VisibleLines(plate) && VisibleLines(flat),"Show on all sheets");
        foreach (int option in new[]{2,1,0})
        {
            ClickOption("angles");
            Check(choices.Visible && choices.Items.Count==3,"Bend mode popup");
            choices.Items[option].PerformClick();
            choices.Close();
            Check((Row(plate).Cells["angles"].Value is true)==(option!=0) &&
                (Row(plate).Cells["rightAngles"].Value is true)==(option==2),"Set bend mode "+option);
        }
        Check(VisibleLines(plate) && VisibleLines(flat),"Angle selection must preserve the chamfer setting");
        ClickOption("frw");
        Check(Row(plate).Cells["frw"].Value is true,"Fragment switch");
        ClickOption("frw");
        var menu=grid.Columns["marking"].HeaderCell.ContextMenuStrip;
        menu.Items[7].PerformClick();
        Check(Row(plate).Cells["marking"].Value is true && Row(flat).Cells["marking"].Value is false,
            "Bulk setting for marked sheets changed another row");
        PageField<CommandButton>(page,"tubes").PerformClick();
        Check(!grid.Columns["angles"].Visible && !lineColumn.Visible && grid.Columns["threads"].Visible && Row(tube).Visible &&
            !Row(plate).Visible,"Tube parameters only");
        Row(tube).Cells["threads"].Value=true;
        ClickHeader(grid,"select");
        Check(Row(plate).Cells[0].Value is true && Row(tube).Cells[0].Value is false,"Group select changed a hidden sheet");
        PageField<CommandButton>(page,"parameters").PerformClick();
        Check(pane.Visible && grid.CurrentRow == Row(plate) && Row(plate).Cells["marking"].Value is true &&
            Row(tube).Cells["threads"].Value is true,"Return to component lost export settings");
        search.Text="19903";
        filter.Checked=true;
        Check(Row(plate).Visible && !Row(flat).Visible && !Row(tube).Visible, "Search must use the complete material");
        page.ChangeParameters(AssemblyPage.ParameterView.Sheets);
        BulkLines(2,0);
        Check(!VisibleLines(plate) && VisibleLines(flat),"Only found sheets");
        page.UpdateChamferLines(plate.Item,true);
        Check(!VisibleLines(plate) && lineColumn.Visible,"Measured lines stay available while hidden");
        page.UpdateChamferLines(plate.Item,false);
        Check(Row(plate).Cells[lines].ReadOnly && !lineColumn.Visible && AssemblyPage.PartDxfModes(plate.Item).Length==2,
            "Outer chamfers alone must not offer a useless line selector");
        page.ChangeParameters(AssemblyPage.ParameterView.Off);
        Check(filter.Checked && search.Text=="19903" && grid.CurrentRow==Row(plate),"Lost search on return");
        filter.Checked=false;
        search.Clear();
        foreach (int width in new[]{690,465,940,1100})
        {
            Resize(width);
            CheckAction(export);
            Check(grid.Columns["result"].Displayed && grid.GetCellDisplayRectangle(grid.Columns["result"].Index,-1,true).Width
                >=grid.Columns["result"].Width-2 && export.Height>=export.Font.Height,
                "Narrow layout clipped diagnostics or export at "+width);
        }
        CheckExportFolder(page,data);
        PageField<CommandButton>(page,"viewMenu").PerformClick();
        PageField<OptionCheck>(page,"detailed").Checked=true;
        PageField<ComboBox>(page,"view").SelectedIndex=1;
        Check(grid.Columns["mark"].Visible && grid.Columns["drawing"].Visible && !grid.Columns["local"].Visible,
            "Detailed summary columns");
        var prefs=new Preferences();
        page.SaveView(prefs);
        using var restored = new AssemblyPage(autosave:false,preferences:prefs);
        Check(PageField<OptionCheck>(restored,"detailed").Checked &&
            PageField<ComboBox>(restored,"view").SelectedIndex==1, "Saved layout did not restore");
        Resize(415);
        var searchData = new AssemblyComposition();
        var parentRow = searchData.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Сборка" });
        for (int i=0; i<100; i++)
            searchData.Add(new ComponentRow { Kind=ComponentKind.Part, Marking="К." + i, Name="Кронштейн " + i, Material="Ст3" }, parentRow);
        page.Display(searchData);
        var toggle = PageField<CommandButton>(page,"viewMenu");
        var reset = PageField<CommandButton>(page,"resetSearch");
        var rows = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is ComponentNode).ToList();
        foreach (int count in new[] { 0, 10, 100 })
        {
            for (int i=0; i<rows.Count; i++)
                ((ComponentNode)rows[i].Tag).Item.SheetIssues = i<count
                    ? new[]{new ReviewIssue(issue,IssueLevel.Error)} : Array.Empty<ReviewIssue>();
            typeof(AssemblyPage).GetMethod("RefreshChecks",flags)!.Invoke(page,null);
            search.Text = "Кронштейн";
            Check(count == 0 ? !filter.Text.Contains("(") : filter.Text.EndsWith("(" + count + ")"), "Expected " + count + " positions with issues, got " + filter.Text);
            if (count>0)
            {
                ActivateCounter(errors);
                Check(VisibleRows().Length==count && errors.Parent.ClientRectangle.Contains(errors.Bounds)
                    && errors.Right<warnings.Left && warnings.Right<advice.Left, "Compact issue filter at count "+count);
                ActivateCounter(errors);
            }
            int width = search.Width;
            for (int step=0; step<2; step++)
            {
                Check(reset.Visible && search.Width == width && width >= grid.HeaderPixels(140) &&
                    !filter.Bounds.IntersectsWith(toggle.Bounds) && !reset.Bounds.IntersectsWith(filter.Bounds),
                    "Query squeezed by clear, filter or view controls at count " + count);
                toggle.PerformClick();
            }
            reset.PerformClick();
            Check(search.TextLength == 0 && search.Width == width && !reset.Visible, "Reserve clear button space");
        }
        var stock=new AssemblyComposition();
        var product=stock.Add(new ComponentRow { Kind=ComponentKind.Product,Name="Учебная рама" });
        var profile=stock.Add(new ComponentRow { Kind=ComponentKind.Part,Marking="Т.03",Name="Профиль",
            Material="Труба 65х35х4;Ст3",TubeFeatures=(2,1) },product);
        var raw=stock.Add(new ComponentRow { Kind=ComponentKind.Body,Marking="Т.04",Name="Стойка",
            Material="Труба 45х45х3;Ст3" },product);
        var angle=stock.Add(new ComponentRow { Kind=ComponentKind.Body,Marking="Т.05",Name="Уголок",
            Material="Уголок 45х4;Ст3" },product);
        var channel=stock.Add(new ComponentRow { Kind=ComponentKind.Body,Marking="Т.06",Name="Швеллер",
            Material="Швеллер 10П;Ст3" },product);
        tableView.SelectedIndex=0;
        page.Display(stock);
        Check(Row(angle).Cells["name"].ToolTipText.StartsWith("Уголок") &&
            Row(channel).Cells["name"].ToolTipText.StartsWith("Швеллер"),"Structural section captions");
        page.ChangeParameters(AssemblyPage.ParameterView.Tubes);
        foreach (int w in new[]{1050,470,1050})
        {
            Resize(w);
            Check(Row(profile).Visible && !Row(angle).Visible && !Row(channel).Visible &&
                !Row(profile).Cells["chamfers"].ReadOnly && !Row(profile).Cells["threads"].ReadOnly &&
                Row(raw).Cells["chamfers"].ReadOnly && Row(raw).Cells["threads"].ReadOnly,
                "Tube operations must be available only on eligible parts");
        }
        ClickOption("chamfers",profile);
        Check(Row(profile).Cells["chamfers"].Value is true && Row(profile).Cells["threads"].Value is false,
            "Profile chamfers must not enable thread removal");
        ClickOption("threads",profile);
        page.ChangeParameters(AssemblyPage.ParameterView.Off);
        page.ChangeParameters(AssemblyPage.ParameterView.Tubes);
        Check(Row(profile).Cells["chamfers"].Value is true && Row(profile).Cells["threads"].Value is true,
            "Profile tube choices must survive switching tabs");
        form.Close();
        Console.WriteLine("PASS: split action, 0/10/100 issues, source state after filter, tab changes and revoke.");
        Console.WriteLine("PASS: compact workspace, unified export, sheet/tube groups, marked-only settings, search, DPI and view preferences.");
    }
}
