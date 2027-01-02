using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ExportDialog : ExportWindow
{
    internal readonly ExportScope Scope;
    internal readonly OperationMeter Progress=new();
    internal event Action? StartRequested, StopRequested, SettingsRequested;
    internal event Action<string>? DestinationChanged;
    private readonly IReadOnlyList<string> log;
    private readonly bool setupOnly;
    private readonly ExportSummary summary=new();
    private readonly Label heading=Caption("",Strong);
    private readonly Label count=Caption("",Small,Muted);
    private readonly Label note=Caption("",Small,Muted);
    private readonly CommandButton settings=new("Настройки выгрузки",style:CommandStyle.Quiet)
        { Icon=Symbol.Sliders, IconColor=Blue };
    private readonly Label hint=Caption("Имена, материалы, раскрой  ›",Small,Muted);
    private readonly Panel details=new() { Dock=DockStyle.Fill,Margin=Padding.Empty };
    private readonly ExportLocation location;
    private readonly Panel setup=new() { Dock=DockStyle.Fill,Margin=Padding.Empty };
    private readonly string document;
    private bool running,done,stopping;
    internal string Destination => location.Destination;

    internal ExportDialog(ExportScope scope,string target,IReadOnlyList<string> recent,IReadOnlyList<string> report,
        bool settingsOnly=false) : base("Экспорт",new Size(610,356),new Size(456,380),
            "Выгрузить "+ExportScope.Positions(scope.Choices.Length,true))
    {
        Scope=scope;
        location=new ExportLocation(scope.Data.Product,target,recent,Hints);
        location.DestinationChanged+=path=>DestinationChanged?.Invoke(path);
        location.AvailabilityChanged+=exists=>{ if(done) Apply.Enabled=exists; };
        log=report;
        setupOnly=settingsOnly;
        document=Path.GetFileName(scope.Data.Product.FileName);
        if(string.IsNullOrEmpty(document)) document=ExportFiles.ProductName(scope.Data.Product);
        var body=Grid(1,4);
        Rows(body,34,0,82,50);
        BodyPanel.Padding=new Padding(22,10,22,6);
        BodyPanel.Controls.Add(body);
        var title=Grid(2,1);
        title.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(title,166);
        title.Controls.Add(heading,0,0);
        count.TextAlign=ContentAlignment.MiddleRight;
        title.Controls.Add(count,1,0);
        body.Controls.Add(title,0,0);
        body.Controls.Add(summary,0,1);
        body.Controls.Add(details,0,2);
        body.Controls.Add(setup,0,3);
        heading.Text=document;
        Hints.SetToolTip(heading,document);
        count.Text=scope.Choices.Length==0 ? "Нет доступных позиций" : scope.Summary;
        summary.SetCounts(scope.Dxf,scope.Iges);
        details.Controls.Add(location);
        details.Controls.Add(Progress);
        settings.Anchor=AnchorStyles.Left;
        setup.Controls.Add(settings);
        setup.Controls.Add(hint);
        hint.TextAlign=ContentAlignment.MiddleRight;
        hint.Dock=DockStyle.None;
        hint.Cursor=Cursors.Hand;
        setup.Layout+=(_,_)=>
        {
            settings.Size=settings.GetPreferredSize(Size.Empty);
            settings.Location=new Point(0,(setup.Height-settings.Height)/2);
            hint.SetBounds(settings.Right+4,0,Math.Max(0,setup.Width-settings.Right-8),setup.Height);
            hint.Visible=!done && hint.Width>=TextRenderer.MeasureText(hint.Text,hint.Font).Width;
        };
        hint.Click+=(_,_)=>settings.PerformClick();
        settings.Click+=(_,_)=>SettingsRequested?.Invoke();
        Apply.Icon=Symbol.Download;
        Apply.Visible=!settingsOnly;
        Apply.Enabled=scope.Choices.Length>0;
        if(!Apply.Enabled) Hints.SetToolTip(Apply,"Нет доступных заготовок DXF или IGES.");
        if(settingsOnly)
        {
            Cancel.Text="Готово";
            AcceptButton=Cancel;
        }
        More.Text=More.AccessibleName="Отчёт о выгрузке";
        More.Icon=Symbol.Report;
        More.Visible=true;
        More.Enabled=log.Count>0;
        Hints.SetToolTip(More,More.Enabled?More.Text:"Отчёт появится после первой выгрузки.");
        More.Click+=(_,_)=>ContentDialog.Inform(this,"Отчёт о выгрузке",string.Join("\r\n\r\n",log));
        Apply.Click+=(_,_)=>
        {
            if (running) Stop();
            else if(done) location.OpenDestination();
            else if(!setupOnly) StartRequested?.Invoke();
        };
        if(scope.Fragments!=0) hint.Text=$"Дополнительно FRW · {scope.Fragments}  ›";
        Shown+=(_,_)=>{ location.CheckDestination();if(!setupOnly && Apply.Enabled) Apply.Focus(); };
    }

    internal void ChangeDestination()
    {
        if(!running && !done) location.Choose();
    }

    internal void BeginExport()
    {
        running=true;
        heading.Text="Выгружаем заготовки";
        location.Visible=false;
        Progress.BringToFront();
        setup.Visible=false;
        Cancel.Visible=More.Visible=false;
        Apply.Icon=Symbol.Stop;
        Apply.Text="Остановить";
        Apply.Parent.PerformLayout();
        AcceptButton=CancelButton=null;
        Apply.Focus();
    }

    internal void ResumeSetup()
    {
        running=stopping=false;
        heading.Text=document;
        location.Visible=setup.Visible=Cancel.Visible=More.Visible=true;
        location.BringToFront();
        Apply.Icon=Symbol.Download;
        Apply.Text="Выгрузить "+ExportScope.Positions(Scope.Choices.Length,true);
        Apply.Enabled=Scope.Choices.Length!=0;
        Apply.Parent.PerformLayout();
        AcceptButton=Apply;
        CancelButton=Cancel;
        Apply.Focus();
    }

    private void Stop()
    {
        if(!running || stopping) return;
        stopping=true;
        heading.Text="Останавливаем выгрузку";
        Apply.Enabled=false;
        StopRequested?.Invoke();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (running)
        {
            Stop();
            e.Cancel=true;
            DialogResult=DialogResult.None;
        }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(running && keyData==Keys.Escape) { Stop();return true; }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    internal void FinishExport(IEnumerable<string> files,int completed,int errors,Exception? failure,string status,int missed=0,
        Action? showRecovery=null)
    {
        bool needsRecovery=showRecovery!=null;
        running=false;
        done=true;
        var output=files.ToArray();
        bool cancelled=failure is OperationCanceledException;
        bool problem=needsRecovery || !cancelled && (failure!=null || errors>0);
        bool incomplete=missed>0 || completed<Scope.Choices.Length;
        heading.Text=needsRecovery ? "Проверьте комплект" : cancelled ? "Выгрузка остановлена" : problem ? "Выгрузка с ошибками" :
            incomplete ? "Комплект неполный" : "Выгрузка завершена";
        heading.ForeColor=problem ? Error : cancelled || incomplete ? Warning : Positive;
        Hints.SetToolTip(heading,heading.Text);
        count.Text=$"Обработано {completed} из {Scope.Choices.Length}";
        summary.SetCounts(output.Count(f=>f.EndsWith(".dxf",StringComparison.OrdinalIgnoreCase)),
            output.Count(f=>f.EndsWith(".igs",StringComparison.OrdinalIgnoreCase)));
        var target=Caption(Destination,Body);
        target.AccessibleName="Папка выгрузки";
        target.BackColor=Canvas;
        target.Padding=new Padding(this.Dp(10),0,this.Dp(10),0);
        target.Font=this.UiFont(Body);
        Hints.SetToolTip(target,Destination);
        target.AccessibleDescription=Destination;
        details.Controls.Add(target);
        target.BringToFront();
        void UpdatePath()=>target.Text=ExportDestination.Compact(Destination,
            s=>TextRenderer.MeasureText(s,target.Font).Width+target.Padding.Horizontal<=details.ClientSize.Width);
        details.SizeChanged+=(_,_)=>UpdatePath();
        UpdatePath();
        setup.Visible=true;
        settings.Visible=hint.Visible=false;
        note.Dock=DockStyle.Fill;
        int fragments=output.Count(f=>f.EndsWith(".frw",StringComparison.OrdinalIgnoreCase));
        string detailsText=missed>0 && !cancelled
            ? $"Вне раскроя {missed} шт. · Ошибок записи {errors}. Подробнее в отчёте о выгрузке." : status;
        if(showRecovery!=null)
        {
            detailsText="Версии файлов могут различаться.";
            var review=new CommandButton("Подробнее…",style:CommandStyle.Quiet)
            {
                Icon=Symbol.Warning,IconColor=Warning,Font=this.UiFont(Body),Dock=DockStyle.Right,
                AccessibleName="Проверить комплект файлов"
            };
            review.Width=review.GetPreferredSize(Size.Empty).Width;
            review.Click+=(_,_)=>showRecovery();
            setup.Controls.Add(review);
        }
        else if(fragments!=0) detailsText=$"Фрагментов FRW {fragments} · "+detailsText;
        SetLiveText(note,detailsText,problem || incomplete);
        note.ForeColor=problem ? Error : missed>0 ? Warning : Muted;
        Hints.SetToolTip(note,detailsText);
        setup.Controls.Add(note);
        note.BringToFront();
        More.Visible=Cancel.Visible=true;
        More.Enabled=log.Count>0;
        Hints.SetToolTip(More,"Отчёт о выгрузке");
        Apply.Icon=Symbol.OpenFolder;
        Apply.Text="Открыть папку";
        Apply.Enabled=false;
        Cancel.Text="Готово";
        AcceptButton=CancelButton=Cancel;
        Apply.Parent.PerformLayout();
        Cancel.Focus();
        location.CheckDestination();
    }
}
