using System;
using System.Collections.Generic;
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
    private static void InspectModal<T>(Action show,Action<T> test) where T:Form
    {
        using var timer=new System.Windows.Forms.Timer { Interval=20 };
        Exception? failure=null;
        bool seen=false;
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.OpenForms.OfType<T>().FirstOrDefault(f=>f.Visible && f.Modal);
            if(dialog==null) return;
            timer.Stop();
            seen=true;
            try { dialog.Opacity=0;test(dialog); }
            catch(Exception e) { failure=e; }
            finally
            {
                if(dialog.DialogResult==DialogResult.None) dialog.DialogResult=DialogResult.Cancel;
            }
        };
        timer.Start();
        show();
        if(failure!=null) throw new InvalidOperationException(typeof(T).Name,failure);
        Check(seen,"Missing "+typeof(T).Name);
    }

    private static void InspectExport(AssemblyPage page,Action<ExportDialog> test) =>
        InspectModal(PageField<CommandButton>(page,"export").PerformClick,test);

    private static void SetExportDirectory(AssemblyPage page,string parent)
    {
        InspectExport(page,dialog=>
        {
            InspectModal<ExportFolderDialog>(dialog.ChangeDestination,folder=>
            {
                var input=Descendants(folder).OfType<TextBox>().Single(t=>t.AccessibleName=="Родительская папка");
                input.Text=parent;
                ((Button)folder.AcceptButton!).PerformClick();
            });
            string expected=ExportFiles.ProductFolder(parent,dialog.Scope.Data.Product);
            Check(dialog.Destination==expected && page.ExportFolder==expected,"Parent path must be resolved exactly once");
        });
    }

    private static void RunExport(AssemblyPage page,int? selection=null)
    {
        InspectExport(page,dialog=>
        {
            Check(dialog.Scope.Selected==selection.HasValue &&
                dialog.Scope.Choices.Length==(selection ?? dialog.Scope.Available),"Unexpected export selection");
            ((Button)dialog.AcceptButton!).PerformClick();
            Check(page.Busy && dialog.Progress.Running && dialog.Progress.Visible,"Export did not start");
            var watch=Stopwatch.StartNew();
            while(page.Busy && watch.Elapsed.TotalSeconds<300) {Application.DoEvents();Thread.Sleep(10);}
            Check(!page.Busy && !dialog.Progress.Running && ((Button)dialog.CancelButton!).Text=="Готово",
                "Export did not finish");
        });
        Application.DoEvents();
    }

    private static void CheckExportFolder(AssemblyPage page,AssemblyComposition data)
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var part=data.Rows.First(r=>r.CanDxf);
        var planned=new[]{new ExportChoice(part,false,true)};
        var written=new ExportResult{StockSummary="Вне раскроя 2 шт."};
        var files=new Dictionary<ComponentRow,ExportResult>();
        Check(!ExportScope.AllWritten(planned,files),"Missing file must not become the report destination");
        files.Add(part,written);
        written.Files.Add("sample.frw");
        Check(!ExportScope.AllWritten(planned,files),"A fragment alone cannot confirm DXF export");
        written.Files.Add("sample.DXF");
        Check(ExportScope.AllWritten(planned,files),"Remember successful files independently of missing stock");
        var pair=new[]{new ExportChoice(part,false,true,ExportOptions.DebugFragment)};
        Check(pair[0].Options.HasFlag(ExportOptions.DebugFragment) && ExportScope.AllWritten(pair,files),
            "Complete DXF and FRW pair");
        written.Files.Remove("sample.frw");
        Check(!ExportScope.AllWritten(pair,files),"Missing requested FRW must preserve the previous folder");
        written.Files.Add("sample.frw");
        written.Errors.Add("Ошибка");
        Check(!ExportScope.AllWritten(planned,files),"An unsuccessful export must keep the previous folder");
        SetExportDirectory(page,path);
        CommandButton Open(ExportDialog d) => Descendants(d).OfType<CommandButton>().Single(b=>b.Icon==Symbol.OpenFolder);
        InspectExport(page,d=>
        {
            string before=page.ExportFolder;
            InspectModal<ExportFolderDialog>(d.ChangeDestination,picker=>
            {
                var input=Descendants(picker).OfType<TextBox>().Single(t=>t.AccessibleName=="Родительская папка");
                var example=Descendants(picker).OfType<Label>().Single(t=>t.AccessibleName=="Итоговая папка изделия");
                Check(input.Text==path && example.Text.Contains(data.Product.ExportMarking) && example.Width>picker.ClientSize.Width/2,
                    "Folder preview must show the product designation even at high DPI");
                input.Text=@"..\bad";
                Check(!((Button)picker.AcceptButton!).Enabled && picker.Destination=="","Reject a relative path");
                input.Text=@"C:\Test\NUL";
                Check(!((Button)picker.AcceptButton!).Enabled && picker.Destination=="","Reject a reserved Windows name");
                input.Text=before;
                Check(picker.Destination==before,"Choosing a product folder must not duplicate it");
                input.Text=path+"-cancelled";
                ((Button)picker.CancelButton!).PerformClick();
            });
            Check(page.ExportFolder==before && d.Destination==before && Open(d).Visible && !Open(d).Enabled &&
                !Directory.Exists(path),"Cancel or edit must not create a missing folder");
        });
        var created=Directory.CreateDirectory(ExportFiles.ProductFolder(path,data.Product));
        try
        {
            InspectExport(page,dialog=>
            {
                var watch=Stopwatch.StartNew();
                while(!Open(dialog).Enabled && watch.ElapsedMilliseconds<3000) {Application.DoEvents();Thread.Sleep(4);}
                Check(Open(dialog).Enabled,"Open an existing product folder");
            });
        }
        finally { created.Delete(); Directory.Delete(path); }
    }

    private static void CheckExportSettings()
    {
        var data=new AssemblyComposition();
        var product=data.Add(new ComponentRow{Kind=ComponentKind.Product,Marking="ТСТ.123",Name="Стенд"});
        ComponentRow Item(string stock,string grade,bool pipe=false)
        {
            var row=new ComponentRow{Kind=ComponentKind.Part,Marking="ТСТ.123."+data.Rows.Count,Name=pipe?"Труба":"Опора",
                Sheet=!pipe,Unfold=!pipe,Material=stock+";"+grade};
            return data.Add(row,product).Item;
        }
        var a=Item("Лист 2","08Х18Н10 (AISI 304)");
        var b=Item("Лист 5","08Х18Н10");
        var tube=Item("Труба 30х2","AISI 304",true);
        var c=Item("Лист 2","Ст3");
        var d=Item("Лист 5","Ст3сп");
        var e=Item("Труба 20х2","09Г2С",true);
        var mark=new HashSet<ComponentRow>();
        ExportScope Scope()=>new(data,mark,r=>r==a ? ExportOptions.DebugFragment : ExportOptions.None);
        var scope=Scope();
        Check(scope.Dxf==4 && scope.Iges==2 && scope.Fragments==1 && scope.Materials.Length==4 &&
            scope.Materials[0].Dxf==2 && scope.Materials[0].Iges==1 && scope.Materials[0].Count==3 &&
            scope.Materials[0].Key=="08Х18Н10","Material groups depend on grade, independent of thickness and stock");
        mark.Add(b);mark.Add(e);
        var selected=Scope();
        Check(selected.Selected && selected.Choices.Length==2 && selected.Materials.Length==2 &&
            selected.Iges==1 && selected.Dxf==1 && selected.Fragments==0,"Only marked rows supply groups and formats");
        mark.Clear();mark.Add(product.Item);
        Check(Scope().Choices.Length==0,"A selection with no eligible rows must never expand to all");
        Check(ExportScope.Positions(21,true)=="21 позицию" && ExportScope.Positions(12)=="12 позиций" &&
            ExportScope.Positions(32)=="32 позиции","Position counts");
        string folder=ExportDestination.Resolve(@"D:\Выпуск\",data.Product);
        Check(folder==@"D:\Выпуск\ТСТ.123 Стенд" && ExportDestination.Resolve(folder,data.Product)==folder &&
            ExportDestination.Parent(folder,data.Product)==@"D:\Выпуск" &&
            ExportDestination.Resolve(@"\\папка\ресурс",data.Product)==@"\\папка\ресурс\ТСТ.123 Стенд" &&
            ExportDestination.Resolve(@"D:\",a)==@"D:\"+a.Marking+" Опора","Product folder and standalone filename");
        Check(ExportDestination.Compact(@"D:\длинный\вложенный\путь\ТСТ.123 Стенд",s=>s.Length<21).EndsWith("ТСТ.123 Стенд"),
            "Product designation takes priority over parent directories");

        var options=ProductionOptions.FromPreferences(null,true);
        Check(!options.ForOrder(true,false).Workbook && !options.ForOrder(false,false).Workbook &&
            !options.Report && !options.Cards && !options.BlankReport &&
            !options.SheetDxf && options.Levels.SequenceEqual(new[]{1,2,0}),"Default export files and levels");
        var draft=options.Copy();
        draft.Levels[0]=0;
        Check(options.Levels[0]==1,"Draft must not mutate the original settings");
        var old=new ExportNaming("",0,true,"inox","сталь","ромб");
        var over=old.WithChanges("",0,false,new Dictionary<string,string>{{"СТ3",""},{"08Х18Н10","нерж"}});
        Check(over.Stem(a).Contains("нерж") && over.Stem(b).Contains("нерж") && !over.Stem(tube).Contains("нерж") &&
            over.Stem(c).Contains("Ст3") && over.Stem(d).Contains("сталь") && old.Stem(a).Contains("inox"),
            "Explicit per-grade changes and clearing a legacy alias");
        var roundtrip=new Preferences();
        over.SaveTo(roundtrip);
        Check(over.SameAs(ExportNaming.Restore(roundtrip)),"Preserve legacy and custom settings together");
        CheckExportEditor(scope,folder,options);
        CheckExportProgress(scope,folder);
        CheckRepeatExport(folder,scope);
        CheckRecoveryDialog(folder);
        Console.WriteLine("PASS: unified export, grade aliases, live names, folder layout, cancellation and progress.");
    }

    private static void CheckExportEditor(ExportScope scope,string folder,ProductionOptions options)
    {
        using var owner=TestWindow(720,670);
        owner.Show();
        int saved=0;
        void Edit(Action<ExportSettingsDialog> test,bool fail=false)
        {
            using var dialog=new ExportSettingsDialog(scope,folder,options,draft=>
            {
                if(fail) throw new IOException("Нет доступа");
                options=draft;
                saved++;
            });
            InspectModal(()=>dialog.ShowDialog(owner),test);
        }
        ExportMaterialGrid Materials(Form f)=>Descendants(f).OfType<ExportMaterialGrid>().Single();
        CommandButton Button(Form f,string caption)=>Descendants(f).OfType<CommandButton>().Single(b=>b.Text==caption);
        TextBox Start(ExportMaterialGrid grid,int i=0)
        {
            grid.Focus();
            grid.CurrentCell=grid.Rows[i].Cells["alias"];
            Check(grid.BeginEdit(true),"Expected an editable abbreviation");
            return (TextBox)grid.EditingControl;
        }
        Edit(form=>
        {
            var grid=Materials(form);
            var apply=(Button)form.AcceptButton!;
            var preview=Descendants(form).OfType<Label>().Single(c=>c.AccessibleName=="Пример имени файла");
            Check(Descendants(form).Count(t=>t.AccessibleRole==AccessibleRole.PageTab)==3 &&
                !Descendants(form).Any(c=>c.Text=="Файлы"),"Three settings sections only");
            Check(grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)>grid.Width-grid.Dp(25) &&
                grid.Rows.Count==4 && grid.Rows[0].Cells["alias"].Value.Equals(""),"Grid must fill its initial viewport");
            var pipe=grid.Rows.Cast<DataGridViewRow>().Single(r=>((ExportMaterial)r.Tag).Dxf==0);
            Check(pipe.Cells["alias"].ReadOnly,"Pipe only cells disabled before opt-in");
            var field=Start(grid);
            Check(field.Text=="","Placeholder must never become input");
            field.Text="папка/имя";
            Check(!apply.Enabled && preview.Text=="","Invalid alias is not a path");
            field.Text="нерж";
            Check(apply.Enabled && preview.Text.Contains("нерж") && !preview.Text.Contains(".igs"),"Live DXF preview");
            grid.EndEdit();
            Descendants(form).OfType<OptionCheck>().Single(c=>c.Text=="Также в IGES").Checked=true;
            Check(!pipe.Cells["alias"].ReadOnly && preview.Text.Contains(".igs"),"IGES preview opt-in");
            Button(form,"Папки и имена").PerformClick();
            var pattern=Descendants(form).OfType<TextBox>().Single(t=>t.AccessibleName=="Шаблон имени");
            var limit=Descendants(form).OfType<ExportLimitBox>().Single();
            pattern.Text="{неизвестное}";
            Check(!apply.Enabled,"Unknown naming tokens");
            pattern.Text="{обозначение}";
            Button(form,"Материалы").PerformClick();
            Check(grid.Rows[0].Cells["alias"].ReadOnly,"No material field in the template");
            Button(form,"Добавить поле «Марка»").PerformClick();
            Check(!grid.Rows[0].Cells["alias"].ReadOnly && preview.Text.Contains("нерж"),"Restore the material field");
            Button(form,"Папки и имена").PerformClick();
            limit.Text="8";
            Check(!apply.Enabled,"Reject invalid lengths");
            limit.SetLimit(40);
            Check(apply.Enabled,"Accept valid lengths");
            Button(form,"Раскрой").PerformClick();
            var gap=Descendants(form).OfType<ExportDistanceBox>().Single(c=>c.AccessibleName=="Зазор на листе, мм");
            foreach(string invalid in new[]{"1,25","-1","1001","1,2.3",""})
            {
                gap.Text=invalid;
                Check(!apply.Enabled && gap.Text==invalid,"A cutting distance was silently changed");
            }
            gap.Text="4,5";
            Check(apply.Enabled && gap.Millimeters==4.5,"Comma must be a decimal point, not a group separator");
            gap.Text="5.5";
            Check(apply.Enabled && gap.Millimeters==5.5,"Dot as a decimal separator");
            Descendants(form).OfType<OptionCheck>().Single(c=>c.Text.StartsWith("Размещать детали")).Checked=true;
            apply.PerformClick();
        });
        var inox=scope.Materials[0];
        Check(saved==1 && options.Naming.Stem(inox.Sheet!).Contains("нерж") && options.Naming.Stem(inox.Pipe!).Contains("нерж") &&
            options.SheetGap==5.5 && options.UseCutouts && options.Naming.Limit==40,"Apply all panels in one draft");
        Edit(form=>
        {
            var field=Start(Materials(form));
            Check(field.Text=="нерж","Saved alias restored");
            field.Text="другое";
            ((Button)form.CancelButton!).PerformClick();
        });
        Edit(form=>
        {
            Start(Materials(form)).Text="другое";
            ((Button)form.AcceptButton!).PerformClick();
            Check(form.DialogResult==DialogResult.None && Descendants(form).OfType<Label>().Any(l=>l.Text.Contains("Нет доступа")),
                "A failed write keeps the settings editor open");
        },true);
        Check(saved==1 && options.Naming.Stem(inox.Sheet!).Contains("нерж"),"Cancel and failed save leave settings unchanged");
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try
        {
            var store=new PreferencesStore(path);
            var prefs=store.Load();
            options.SavePreferences(prefs);
            store.Save(prefs);
            var restored=ProductionOptions.FromPreferences(store.Load(),true);
            Check(restored.Naming.SameAs(options.Naming) && restored.SheetGap==options.SheetGap &&
                restored.UseCutouts==options.UseCutouts && restored.Levels.SequenceEqual(options.Levels),
                "Preferences JSON round trip");
        }
        finally { if(File.Exists(path)) File.Delete(path); }
    }

    private static void CheckRecoveryDialog(string folder)
    {
        string path=Path.Combine(folder,new string('Д',94),"Проверка, лист 1.dxf");
        string copy=Path.ChangeExtension(path,".dxf.bak");
        var first=new ComponentRow { Marking="ТСТ.010",Name="Опора" };
        var second=new ComponentRow { Marking="ТСТ.020",Name="Панель "+new string('А',85) };
        var locked=new ExportRecovery(path,copy,new IOException("busy",unchecked((int)0x80070020)));
        var edit=new ExportRecovery(Path.Combine(folder,"Панель.dxf"),null,new UserInputException("Правки сохранены."));
        using var dialog=new ExportRecoveryDialog(new[]{(first,locked),(second,edit)}) { Opacity=0 };
        dialog.Show();
        Application.DoEvents();
        var controls=Descendants(dialog).ToArray();
        CommandButton Button(string name)=>controls.OfType<CommandButton>().Single(c=>c.AccessibleName==name);
        var next=Button("Следующая деталь");
        var prev=Button("Предыдущая деталь");
        Check(!prev.Enabled && next.Enabled && dialog.AcceptButton==dialog.CancelButton &&
            controls.Any(c=>c.Visible && c.Text.Contains("ТСТ.010")) &&
            controls.Any(c=>c.Visible && c.Text.Contains("Файл занят")) &&
            controls.All(c=>!c.Visible || !c.Text.Contains(folder)),"Keep full paths off the initial recovery view");
        Button("Подробности").PerformClick();
        var output=controls.OfType<TextBox>().Single(c=>c.AccessibleName=="Файл выгрузки");
        var backup=controls.OfType<TextBox>().Single(c=>c.AccessibleName=="Резервная копия");
        output.Focus();
        Check(output.Visible && output.ReadOnly && output.Text==path,"Full output path on focus");
        backup.Focus();
        Check(backup.Visible && backup.ReadOnly && backup.Text==copy,"Full backup path on focus");
        var command=ExportRecoveryDialog.ExplorerCommand(locked.Location);
        Check(!command.UseShellExecute && command.Arguments=="/select,\""+copy+"\"","Select the backup in Explorer");
        dialog.Size=dialog.MinimumSize;
        next.PerformClick();
        Check(prev.Enabled && !next.Enabled && backup.Text=="Нет" && !backup.Enabled &&
            !Button("Копировать путь · Резервная копия").Enabled && edit.Location==edit.FileName,
            "Do not reuse the previous recovery path when an output is new");
        Button("Назад").PerformClick();
        Check(!backup.Visible && controls.Any(c=>c.Visible && c.Text.Contains("ТСТ.020")) &&
            controls.Any(c=>c.Visible && c.Text==edit.Reason),"Navigation updates the reason and component together");
        dialog.Close();
    }

    private static void CheckRepeatExport(string folder,ExportScope scope)
    {
        var paths=new[]{Path.Combine(folder,"Образец.dxf"),Path.Combine(folder,"Образец.frw")};
        var thread=Thread.CurrentThread.ManagedThreadId;
        static CommandButton Choice(Form form,DialogResult answer) =>
            Descendants(form).OfType<CommandButton>().Single(b=>b.DialogResult==answer);
        using var gate=new ManualResetEventSlim();
        using (var verifying=ProductionDialog.ExistingFiles(folder,paths,token=>
        {
            if (thread==Thread.CurrentThread.ManagedThreadId) throw new Exception("Read on UI thread");
            gate.Wait(token);
        }))
        {
            verifying.Opacity=0;
            verifying.Show();
            Application.DoEvents();
            var replace=Choice(verifying,DialogResult.Yes);
            Check(!replace.Enabled && Choice(verifying,DialogResult.OK).Enabled &&
                verifying.AcceptButton==verifying.CancelButton,"Lock replacement only during verification");
            gate.Set();
            WaitForReport(()=>replace.Enabled,"A completed read must enable replacement");
            verifying.Close();
        }
        using (var failed=ProductionDialog.ExistingFiles(folder,paths,_=>throw new IOException("FRW занят")))
        {
            failed.Opacity=0;
            failed.Show();
            var fields=Descendants(failed).OfType<TextBox>().ToArray();
            WaitForReport(()=>fields.Any(b=>b.Visible && b.Text.Contains("Не удалось проверить")),"Missing read error");
            Descendants(failed).OfType<CommandButton>().Single(b=>b.AccessibleName=="Подробности").PerformClick();
            Check(!Choice(failed,DialogResult.Yes).Enabled && Choice(failed,DialogResult.OK).Enabled &&
                fields.Any(b=>b.Visible && b.Text.Contains("Образец.dxf") && b.Text.Contains("FRW занят")),
                "An unreadable file must not enable overwriting or prevent saving both");
            failed.Close();
        }
        var report=new[]{"Проверьте комплект\r\n"+paths[0]+".bak"};
        using var recovery=new ExportDialog(scope,folder,Array.Empty<string>(),report) { Opacity=0 };
        recovery.Show();
        recovery.BeginExport();
        int opened=0;
        recovery.FinishExport(Array.Empty<string>(),1,1,new OperationCanceledException(),"Остановлено",showRecovery:()=>opened++);
        Check(Descendants(recovery).Any(c=>c.Visible && c.Text=="Проверьте комплект") &&
            Descendants(recovery).Any(c=>c.Visible && c.Text.Contains("Версии файлов могут различаться")),
            "Cancellation must not hide a failed rollback");
        var reopen=Descendants(recovery).OfType<CommandButton>().Single(b=>b.AccessibleName=="Проверить комплект файлов");
        recovery.Size=recovery.MinimumSize;
        Application.DoEvents();
        var location=Descendants(recovery).OfType<Label>().Single(label=>label.AccessibleName=="Папка выгрузки");
        Check(location.Visible && location.Width==location.Parent!.ClientSize.Width && location.Text.Contains("ТСТ.123"),
            "A completed export must keep the destination visible in a narrow window");
        reopen.PerformClick();
        Check(opened==1,"Reopen recovery from the export result");
        var more=Descendants(recovery).OfType<CommandButton>().Single(b=>b.AccessibleName=="Отчёт о выгрузке");
        InspectModal<ContentDialog>(more.PerformClick,d=>
            Check(Descendants(d).OfType<TextBox>().Single().Text.Contains(paths[0]+".bak"),"Show the full backup path"));
        recovery.Close();
    }

    private static void CheckExportProgress(ExportScope scope,string folder)
    {
        using var dialog=new ExportDialog(scope,folder,Array.Empty<string>(),new[]{"Предыдущий результат"}) { Opacity=0 };
        dialog.Show();
        Application.DoEvents();
        int starts=0,stops=0;
        dialog.StartRequested+=()=>starts++;
        dialog.StopRequested+=()=>stops++;
        ((Button)dialog.AcceptButton!).PerformClick();
        Check(starts==1,"Start once");
        dialog.BeginExport();
        dialog.Progress.Start("Выгрузка",scope.Choices.Length);
        Check(dialog.Progress.Visible && !Descendants(dialog).Any(c=>c.Visible && c.Text=="Выбрать…"),
            "Hide the destination during an operation");
        dialog.Close();
        Check(dialog.Visible && stops==1,"Closing must request cancellation without dropping progress");
        dialog.Progress.Stop();
        dialog.FinishExport(new[]{"file.dxf","file.igs","file.frw"},2,0,new OperationCanceledException(),"Остановлено");
        string info=Descendants(dialog).OfType<ExportSummary>().Single().AccessibleName!;
        Check(info.Contains("DXF 1") && info.Contains("IGES 1") && Descendants(dialog).Any(c=>c.Text.Contains("FRW 1")) &&
            Descendants(dialog).Any(c=>c.Text=="Выгрузка остановлена"),
            "Show only actually written files after cancellation");
        dialog.Close();
        using var incomplete=new ExportDialog(scope,folder,Array.Empty<string>(),new[]{"Пропуск"}) { Opacity=0 };
        incomplete.Show();
        incomplete.BeginExport();
        incomplete.FinishExport(new[]{"file.dxf"},scope.Choices.Length,0,null,"Раскрой",1);
        Check(Descendants(incomplete).Any(c=>c.Text=="Комплект неполный") &&
            Descendants(incomplete).Any(c=>c.Text.Contains("Вне раскроя 1 шт.")),"Incomplete layout is not a success");
        incomplete.Close();
    }
}
