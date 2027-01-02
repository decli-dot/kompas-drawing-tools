using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ReportsDialog : ExportWindow
{
    internal readonly OperationMeter Progress=new();
    internal readonly ReportScope Scope;
    internal readonly ProductionOptions Draft;
    internal readonly ExportLocation LocationPanel;
    internal event Action<ReportFile[],ReportTarget?>? Requested;
    internal event Action? StopRequested;
    private readonly Dictionary<ReportKind,OptionCheck> choices=new();
    private readonly Label heading=Caption("",Strong), count=Caption("",Small,Muted);
    private readonly Label busyTitle=Caption("",Section);
    private readonly Panel busyPane=new() { Dock=DockStyle.Fill,Margin=Padding.Empty };
    private readonly Panel home=new() { Dock=DockStyle.Fill,Margin=Padding.Empty };
    private readonly ReportFileList list=new();
    private readonly CommandButton a4=new("A4",style:CommandStyle.Quiet);
    private readonly CommandButton a3=new("A3",style:CommandStyle.Quiet);
    private readonly CommandButton sections=new("Разделы…",style:CommandStyle.Quiet)
        { Icon=Symbol.Sliders,IconColor=Blue,AccessibleName="Разделы отчёта по заготовкам" };
    private readonly ReportKind[] selection;
    private readonly TableLayoutPanel selectionBody=Grid(1,5);
    private readonly TableLayoutPanel cardNotice=Grid(2,1);
    private readonly CommandButton reviewCards=new("",style:CommandStyle.Quiet)
        { Icon=Symbol.Arrow, IconColor=Warning };
    private CancellationTokenSource? planning;
    private bool running,stopping,showingList;
    private ReportPackage? result;
    private string details="";
    internal string Destination => LocationPanel.Destination;
    // Temporarily absent options retain their previous setting for the next selection.
    internal ReportKind[] Kinds => Enum.GetValues(typeof(ReportKind)).Cast<ReportKind>()
        .Where(kind=>choices.TryGetValue(kind,out var pick) && pick.Enabled ? pick.Checked : selection.Contains(kind)).ToArray();
    internal ReportFile[] SelectedFiles => Scope.Files.Where(f=>choices[f.Kind].Checked && choices[f.Kind].Enabled).ToArray();

    internal ReportsDialog(ReportScope scope,ProductionOptions options,string folder,IReadOnlyList<string> history,
        string? previous,ReportKind[]? selected=null)
        : base("Отчёты",new Size(624,500+(scope.HasSelection?46:0)+(scope.CurrentMaterial!=null?78:0)),
            new Size(464,490),"Сформировать")
    {
        Scope=scope;
        Draft=options.Copy();
        selection=selected ?? new[]{ReportKind.Pdo,ReportKind.Inspection,ReportKind.Selected,ReportKind.Cards};
        LocationPanel=new ExportLocation(scope.Data.Product,folder,history,Hints,previous);
        BodyPanel.Padding=new Padding(20,8,20,12);
        BodyPanel.Controls.AddRange(new Control[]{home,list,busyPane});
        list.Visible=busyPane.Visible=false;
        list.Preview+=Preview;
        var body=selectionBody;
        Rows(body,34,0,1,80,36);
        cardNotice.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(cardNotice,144);
        var note=Caption(ProductionBatch.MissingRadius,Small,Warning);
        Hints.SetToolTip(note,ProductionBatch.MissingRadius+". Откройте список файлов, чтобы проверить позиции.");
        cardNotice.Controls.Add(note,0,0);
        cardNotice.Controls.Add(reviewCards,1,0);
        cardNotice.TabIndex=3;
        reviewCards.Click+=(_,_)=>ShowList(true);
        body.Controls.Add(cardNotice,0,4);
        home.Controls.Add(body);
        var title=Grid(2,1);
        title.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(title,151);
        title.Controls.Add(heading,0,0);
        count.TextAlign=ContentAlignment.MiddleRight;
        title.Controls.Add(count,1,0);
        body.Controls.Add(title,0,0);
        string name=Path.GetFileName(scope.Data.Product.FileName);
        heading.Text=string.IsNullOrEmpty(name) ? ExportFiles.ProductName(scope.Data.Product) : name;
        Hints.SetToolTip(heading,heading.Text);
        body.Controls.Add(BuildRows(),0,1);
        body.Controls.Add(new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Border },0,2);
        LocationPanel.TabIndex=2;
        body.Controls.Add(LocationPanel,0,3);
        var work=Grid(1,4);
        work.RowStyles.Add(new RowStyle(SizeType.Percent,48));
        work.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        work.RowStyles.Add(new RowStyle(SizeType.Absolute,84));
        work.RowStyles.Add(new RowStyle(SizeType.Percent,52));
        work.Controls.Add(busyTitle,0,1);
        work.Controls.Add(Progress,0,2);
        busyPane.Controls.Add(work);
        sections.Click+=(_,_)=>ChooseSections();
        Hints.SetToolTip(sections,"Разделы отчёта по заготовкам");
        a4.Click+=(_,_)=>SetSize(false);
        a3.Click+=(_,_)=>SetSize(true);
        SetSize(Draft.A3);
        Cancel.Click+=(_,_)=>{ if(showingList && !running) BackToSelection(); };
        More.Click+=(_,_) =>
        {
            if(result!=null) ContentDialog.Inform(this,"Результат формирования",details);
            else if(!running) ShowList();
        };
        Apply.Click+=(_,_) =>
        {
            if(running) Stop();
            else if(result!=null) LocationPanel.OpenDestination();
            else if(planning==null && SelectedFiles.Length>0) Requested?.Invoke(SelectedFiles,null);
        };
        LocationPanel.AvailabilityChanged+=available=>{ if(result!=null && !running) Apply.Enabled=available; };
        Shown+=(_,_)=>
        {
            LocationPanel.CheckDestination();
            UpdateSelection();
            if(choices.Values.FirstOrDefault(b=>b.Enabled) is { } first) first.Focus();
            else Cancel.Focus();
        };
        ShowSelection();
    }

    private Control BuildRows()
    {
        var viewport=new Panel { Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty,TabIndex=1 };
        InterfaceStyle.ThemeScrollBar(viewport);
        var rows=new List<Control>();
        void Group(string caption,int n)
        {
            var header=Grid(2,1);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            FixedLastColumn(header,120);
            var text=Caption(caption,Strong);
            Hints.SetToolTip(text,caption);
            header.Controls.Add(text,0,0);
            var total=Caption(ExportScope.Positions(n),Small,Muted);
            total.TextAlign=ContentAlignment.MiddleRight;
            header.Controls.Add(total,1,0);
            header.Padding=new Padding(0,0,0,1);
            header.Paint+=(_,e)=>{ using var line=new Pen(Border);e.Graphics.DrawLine(line,0,header.Height-1,header.Width,header.Height-1); };
            rows.Add(header);
        }
        Group(Scope.Options.Count==0 ? "Обновите состав изделия" : "Всё изделие",Scope.Options.Count);
        rows.Add(Row(ReportKind.Pdo));
        rows.Add(Row(ReportKind.Blanks));
        rows.Add(Row(ReportKind.Detailed));
        rows.Add(Row(ReportKind.Inspection));
        if(Scope.HasSelection)
        {
            Group("По выбору в составе",Scope.Count);
            rows.Add(Row(ReportKind.Selected));
        }
        rows.Add(Row(ReportKind.Cards));
        if(Scope.CurrentMaterial is { } material)
        {
            Group(material.DisplayName.Length==0 ? "Текущий материал" : material.DisplayName,Scope.Material.Length);
            rows.Add(Row(ReportKind.Material));
        }
        var stack=Grid(1,rows.Count);
        stack.Dock=DockStyle.Top;
        for(int i=0;i<rows.Count;i++)
        {
            stack.RowStyles.Add(new RowStyle(SizeType.Percent,100f/rows.Count));
            rows[i].TabIndex=i;
            stack.Controls.Add(rows[i],0,i);
        }
        viewport.Controls.Add(stack);
        viewport.Layout+=(_,_)=>stack.Height=Math.Max(viewport.Dp(36)*rows.Count,Math.Min(viewport.ClientSize.Height,viewport.Dp(51)*rows.Count));
        return viewport;
    }

    private Control Row(ReportKind kind)
    {
        bool cards=kind==ReportKind.Cards,excel=!cards && kind!=ReportKind.Inspection;
        string caption=kind==ReportKind.Selected ? "Ведомость заготовок" : ReportFile.Caption(kind);
        string? why=Scope.Unavailable(kind);
        var row=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty };
        var pick=choices[kind]=new OptionCheck(caption,rowChoice:true)
        {
            Dock=DockStyle.None,Checked=why==null && selection.Contains(kind),Enabled=why==null,TabIndex=0,
            RowIcon=ReportFile.Icon(kind),RowIconColor=excel ? Positive : Error
        };
        if(why!=null)
        {
            if(Scope.Options.Count>0) pick.Text=caption+" · "+why;
            pick.AccessibleDescription=why;
        }
        Hints.SetToolTip(row,pick.Text);
        Hints.SetToolTip(pick,pick.Text);
        var type=Caption(cards ? Scope.Cards.Length+" PDF" : excel ? "XLSX" : "PDF",Small,Muted);
        type.TextAlign=ContentAlignment.MiddleRight;
        type.Dock=DockStyle.None;
        var eye=new CommandButton("",style:CommandStyle.Quiet) { Icon=Symbol.Preview,IconColor=Muted,
            Enabled=why==null,AccessibleName="Предпросмотр · "+caption,TabIndex=4 };
        Hints.SetToolTip(eye,eye.AccessibleName);
        eye.Click+=(_,_)=>Preview(Scope.Files.First(f=>f.Kind==kind));
        pick.CheckedChanged+=(_,_)=>UpdateSelection();
        row.Controls.AddRange(new Control[]{pick,type,eye});
        if(cards)
        {
            int index=0;
            foreach(var b in new[]{a4,a3})
            {
                b.Enabled=why==null;
                b.AccessibleName="Формат карт гибов · "+b.Text;
                b.AccessibleRole=AccessibleRole.RadioButton;
                b.PreviewKeyDown+=(_,e)=>
                {
                    if(e.KeyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down) e.IsInputKey=true;
                };
                b.KeyDown+=(_,e)=>
                {
                    if(e.KeyData is not (Keys.Left or Keys.Right or Keys.Up or Keys.Down)) return;
                    var other=b==a4 ? a3 : a4;
                    other.Focus();
                    other.PerformClick();
                    e.Handled=e.SuppressKeyPress=true;
                };
                b.TabIndex=++index;
                row.Controls.Add(b);
            }
        }
        if(kind==ReportKind.Blanks)
        {
            sections.Enabled=why==null;
            sections.TabIndex=1;
            row.Controls.Add(sections);
        }
        row.Layout+=(_,_)=>
        {
            int d(int value)=>row.Dp(value);
            int width=row.Width,h=d(34),y=(row.Height-h)/2;
            eye.SetBounds(width-d(36),y,d(36),h);
            type.SetBounds(eye.Left-d(66),0,d(59),row.Height);
            int end=type.Left-d(2);
            if(cards)
            {
                int w=Math.Max(d(40),a4.GetPreferredSize(Size.Empty).Width);
                a3.SetBounds(end-w,y,w,h);
                a4.SetBounds(end-2*w,y,w,h);
                end=a4.Left-d(3);
            }
            if(kind==ReportKind.Blanks)
            {
                string text=width<d(493) ? "" : "Разделы…";
                if(text!=sections.Text) sections.Text=text;
                int w=sections.GetPreferredSize(Size.Empty).Width;
                sections.SetBounds(end-w,y,w,h);
                end=sections.Left-d(3);
            }
            pick.SetBounds(0,0,Math.Max(1,end),row.Height);
        };
        return row;
    }

    private void SetSize(bool large)
    {
        Draft.A3=large;
        a4.CurrentTab=!large;
        a3.CurrentTab=large;
    }

    private void ChooseSections()
    {
        var mark=choices[ReportKind.Blanks];
        var value=ProductionDialog.ChooseSections(this,Draft.Sections,Scope.Options.Keys,Scope.Volume,!mark.Checked);
        if(value==null) return;
        Draft.Sections=value;
        mark.Checked=true;
    }

    private void UpdateSelection()
    {
        var files=SelectedFiles;
        int excel=files.Count(f=>f.Excel);
        SetLiveText(count,Scope.Options.Count==0 ? "В составе нет позиций" :
            files.Length==0 ? "Выберите документы" : $"{excel} XLSX · {files.Length-excel} PDF");
        int pending=files.Count(f=>f.Part!=null && Scope.MissingRadii.Contains(f.Part));
        reviewCards.Text=$"Проверить · {pending}";
        reviewCards.AccessibleName=$"Перейти к картам без радиуса гиба · {pending}";
        ToggleCardNotice(pending>0);
        Apply.Icon=Symbol.Download;
        Apply.Text=files.Length==0 || pending>0 ? "Сформировать" : "Сформировать "+ReportScope.FileCount(files.Length);
        More.Enabled=Apply.Enabled=files.Length>0;
        Hints.SetToolTip(Apply,files.Length==0 ? "Отметьте документы для формирования." : Apply.Text);
        Apply.Parent.PerformLayout();
        Apply.Invalidate();
    }

    private void ToggleCardNotice(bool visible)
    {
        int height=visible ? this.Dp(36) : 0;
        if (selectionBody.RowStyles[4].Height!=height) selectionBody.RowStyles[4].Height=height;
        cardNotice.Visible=visible;
    }

    private void ShowSelection()
    {
        showingList=false;
        list.Visible=busyPane.Visible=false;
        home.Visible=true;
        More.Text=More.AccessibleName="Список файлов";
        More.Icon=Symbol.List;
        More.Visible=Cancel.Visible=true;
        Cancel.Text="Отмена";
        Cancel.DialogResult=DialogResult.Cancel;
        Hints.SetToolTip(More,More.Text);
        AcceptButton=Apply;
        CancelButton=Cancel;
        UpdateSelection();
    }

    private void ShowList(bool focusWarning=false)
    {
        if(planning!=null || showingList) return;
        var files=SelectedFiles;
        if(files.Length==0) return;
        string folder=Destination;
        showingList=true;
        home.Visible=false;
        list.Visible=true;
        More.Visible=false;
        Cancel.Text="Назад";
        Cancel.DialogResult=DialogResult.None;
        Apply.Enabled=false;
        list.ShowFiles("Список файлов",folder,Array.Empty<ReportTarget>(),"Проверяем имена файлов…");
        var token=(planning=new CancellationTokenSource()).Token;
        var product=Scope.Data.Product;
        ReadOnWorker(this,()=>ReportTarget.Plan(folder,product,files,token),targets=>
        {
            EndPlanning();
            ShowPlannedFiles(targets);
            Apply.Enabled=true;
            list.FocusFiles(focusWarning ? Scope.MissingRadii : null);
        },error=>
        {
            EndPlanning();
            list.ShowFiles("Список файлов",folder,Array.Empty<ReportTarget>(),error.Message,true);
        },token);
    }

    private void ShowPlannedFiles(ReportTarget[] targets)
    {
        int n=targets.Count(t=>t.File.Part!=null && Scope.MissingRadii.Contains(t.File.Part));
        list.ShowFiles("Список файлов",Destination,targets,
            n==0 ? "" : $"Выбрано {targets.Length} · проверить карты без радиуса гиба · {n}",
            warning:n>0,missingRadii:Scope.MissingRadii);
    }

    private void EndPlanning()
    {
        planning?.Cancel();
        planning?.Dispose();
        planning=null;
    }

    private void Preview(ReportFile file)
    {
        if(running) return;
        if(result!=null)
        {
            var target=result.Saved.First(s=>s.File==file);
            ShowPreview(result,target,false);
            return;
        }
        try
        {
            var target=showingList ? list.Targets.First(t=>t.File==file)
                : new ReportTarget(file,file.PathFor(Destination,Scope.Data.Product,checkDisk:false));
            Requested?.Invoke(Scope.Files.Where(f=>f.Kind==file.Kind).ToArray(),target);
        }
        catch(Exception e) { ContentDialog.Fail(this,"Предпросмотр",e); }
    }

    private void ShowPreview(ReportPackage package,ReportTarget target,bool canAdd)
    {
        var mark=choices[target.File.Kind];
        var pages=result!=null ? result.Saved.ToArray() : showingList ? list.Targets : null;
        using var dialog=new ReportPreviewDialog(package,target,pages,canAdd && !mark.Checked);
        if(dialog.ShowDialog(this)==DialogResult.OK && canAdd) mark.Checked=true;
    }

    internal void BeginJob(bool preview)
    {
        running=true;
        stopping=false;
        home.Visible=list.Visible=false;
        busyPane.Visible=true;
        busyTitle.Text=preview ? "Готовим предпросмотр" : "Формируем отчёты";
        Cancel.Visible=More.Visible=false;
        AcceptButton=CancelButton=null;
        Apply.Text="Остановить";
        Apply.Icon=Symbol.Stop;
        Apply.Enabled=true;
        Hints.SetToolTip(Apply,Apply.Text);
        Apply.Parent.PerformLayout();
        Apply.Focus();
    }

    private void Stop()
    {
        if(!running || stopping) return;
        stopping=true;
        busyTitle.Text="Останавливаем операцию";
        Apply.Enabled=false;
        StopRequested?.Invoke();
    }

    internal void Finished(ReportPackage package,ReportTarget? preview,Exception? failure,string message)
    {
        running=false;
        busyPane.Visible=false;
        if(preview!=null)
        {
            if (failure==null && package.WithCards)
            {
                foreach (var item in package.Batch.Items)
                    if (Scope.Cards.Contains(item.Row) && item.Layout is { } layout)
                    {
                        if (ProductionBatch.MissingBendRadius(layout)) Scope.MissingRadii.Add(item.Row);
                        else Scope.MissingRadii.Remove(item.Row);
                    }
                if(showingList) ShowPlannedFiles(list.Targets);
            }
            if(showingList)
            {
                list.Visible=Cancel.Visible=true;
                Apply.Enabled=true;
                AcceptButton=Apply;
                CancelButton=Cancel;
                Cancel.DialogResult=DialogResult.None;
                UpdateSelection();
                list.FocusFiles();
            }
            else ShowSelection();
            if(failure==null) ShowPreview(package,preview,true);
            else if(failure is not OperationCanceledException) ContentDialog.Fail(this,"Не удалось открыть предпросмотр",message);
            return;
        }
        result=package;
        showingList=false;
        var output=package.Output;
        bool cancelled=failure is OperationCanceledException;
        bool error=failure!=null || output.Errors.Count>0;
        bool skipped=output.SkippedCards.Count>0;
        bool limited=output.Warnings.Count!=0;
        string title=cancelled ? "Формирование остановлено" : !error && !skipped ?
            limited ? "Отчёты готовы с предупреждениями" : "Отчёты готовы" :
            package.Saved.Count>0 ? "Не все отчёты готовы" : "Не удалось сформировать отчёты";
        details=string.Join("\r\n",new[]{failure==null ? "" : message,output.Details}.Where(t=>t.Length>0));
        var reason=failure!=null ? message : output.Errors.FirstOrDefault() ?? output.SkippedCards.FirstOrDefault() ?? output.Warnings.FirstOrDefault() ?? "";
        list.Visible=true;
        list.ShowFiles(title,Destination,package.Saved,$"Готово {package.Saved.Count} из {package.Files.Length}"+
            (reason.Length==0 ? "" : " · "+reason),error && !cancelled,warning:(skipped || limited) && !error);
        More.Text=More.AccessibleName="Подробнее";
        More.Icon=Symbol.Info;
        More.Visible=More.Enabled=details.Length>0;
        Hints.SetToolTip(More,"Показать сохранённые файлы, пропуски и ошибки");
        Apply.Icon=Symbol.OpenFolder;
        Apply.Text="Открыть папку";
        Apply.Enabled=false;
        Hints.SetToolTip(Apply,Destination);
        Cancel.Visible=true;
        Cancel.Text="Готово";
        Cancel.DialogResult=DialogResult.Cancel;
        AcceptButton=CancelButton=Cancel;
        Apply.Parent.PerformLayout();
        Cancel.Focus();
        LocationPanel.CheckDestination();
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(running && keyData==Keys.Escape) { Stop();return true; }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    private void BackToSelection()
    {
        EndPlanning();
        ShowSelection();
        More.Focus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(running || showingList && e.CloseReason==CloseReason.UserClosing)
        {
            if(running) Stop();
            else BackToSelection();
            e.Cancel=true;
            DialogResult=DialogResult.None;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing) EndPlanning();
        base.Dispose(disposing);
    }
}
