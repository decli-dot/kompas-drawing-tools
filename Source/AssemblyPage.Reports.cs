using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal enum ReportTab { Details, Blanks, Pdo }

internal sealed partial class AssemblyPage
{
    private readonly Panel reportHost=new() { Visible=false, Dock=DockStyle.Fill, Margin=Padding.Empty };
    private readonly ReportSteps reportHint=new();
    private readonly CommandButton detailsTab=new("Детали",style:CommandStyle.Quiet);
    private readonly CommandButton blanksTab=new("Заготовки",style:CommandStyle.Quiet);
    private readonly CommandButton pdoTab=new("ПДО",style:CommandStyle.Quiet);
    private readonly CommandButton recalculate=new("Пересчитать","\uE72C",CommandStyle.Quiet);
    private readonly CommandButton toExcel=new("В Excel") { Icon=Symbol.Excel, IconColor=Positive };
    private ReportTab reportTab;
    private bool InReports => reportTab!=ReportTab.Details;
    private ProductionReports? reports;
    private ReportView? reportView;

    private Control ReportTabs()
    {
        var tabs=Bar(dimensionsProgress,detailsTab,blanksTab,pdoTab,dimensionsProgress,recalculate,toExcel);
        tabs.BackColor=Surface;
        reportHost.Controls.Add(reportHint);
        void Tab(CommandButton button,ReportTab tab)
        {
            button.Click+=(_,_)=>SwitchReport(tab);
            button.AccessibleName=button.Text;
        }
        Tab(detailsTab,ReportTab.Details);
        Tab(blanksTab,ReportTab.Blanks);
        Tab(pdoTab,ReportTab.Pdo);
        recalculate.AccessibleName="Пересчитать отчёты";
        hints.SetToolTip(recalculate,"Заново проверить состав, рассчитать заготовки, раскрой и потребность");
        recalculate.Click+=(_,_)=>CalculateReports();
        toExcel.Click+=(_,_)=>WriteReportExcel();
        return tabs;
    }

    private void UpdateReportTabs(int width)
    {
        bool available=composition!=null && !Busy && !inspectingModel;
        bool symbols=width>=this.Dp(InReports?685:515);
        detailsTab.Icon=symbols?Symbol.Details:Symbol.None;
        blanksTab.Icon=symbols?Symbol.Layers:Symbol.None;
        pdoTab.Icon=symbols?Symbol.Report:Symbol.None;
        void Tab(CommandButton b,ReportTab t)
        {
            b.CurrentTab=t==reportTab;
            b.Font=this.UiFont(t==reportTab?Strong:Body);
            b.Enabled=t==ReportTab.Details ? !Busy : available;
            CaptionButton(b,b.Text);
            b.Invalidate();
        }
        Tab(detailsTab,ReportTab.Details);
        Tab(blanksTab,ReportTab.Blanks);
        Tab(pdoTab,ReportTab.Pdo);
        recalculate.Visible=toExcel.Visible=InReports;
        reportHost.Enabled=!Busy || reportView==null;
        if (!Busy) reportHint.SetStep(-1);
        if (InReports && reports==null && !Busy) reportHint.Text="Для обновления данных нажмите «Пересчитать».";
        recalculate.Enabled=available;
        toExcel.Enabled=available && reports!=null && (reportTab==ReportTab.Pdo || reports.Blanks.Any(production.Sections.Includes) ||
            reports.Plan.Supplies.Any(r=>production.Sections.Includes(r.Section)));
        CaptionButton(recalculate,width<this.Dp(545)?"":"Пересчитать");
        CaptionButton(toExcel,width<this.Dp(460)?"":"В Excel");
        toExcel.AccessibleName=reportTab==ReportTab.Pdo?"Экспорт ПДО в Excel":"Экспорт заготовок в Excel";
        hints.SetToolTip(toExcel,reportTab==ReportTab.Pdo ? "Всё изделие · потребность и комплектация" :
            "Выбранные разделы ведомости без фильтров столбцов и полный раскрой");
    }

    private void SwitchReport(ReportTab next)
    {
        if (Busy || next!=ReportTab.Details && (composition==null || inspectingModel)) return;
        table.EndEdit();
        reportTab=next;
        SetBusyState();
        if (!InReports)
        {
            table.Focus();
            ShowSelection();
            MeasureMissingSheets();
        }
        else if (reports==null) CalculateReports();
        else PresentReports();
    }

    private void InvalidateReports()
    {
        reports=null;
        reportView?.Dispose();
        reportView=null;
        reportHint.Visible=true;
        reportHint.Text="Для обновления данных нажмите «Пересчитать».";
        toExcel.Enabled=false;
    }

    private void CalculateReports()
    {
        var data=composition;
        if (!InReports || data==null || Busy) return;
        InvalidateReports();
        reportHint.Text="Расчёт заготовок и потребности на изделие…";
        reportHint.SetStep(0);
        var options=CurrentOptions(data);
        var settings=production.ForOrder(false,Volume);
        settings.Corrections=corrections.ToArray();
        Run("Подготовка отчётов…",token=>
        {
            var session=preview.Worker.Connect();
            var batch=session.InspectProduct(data,options,false,true,token,s=>Post(()=>Message(s)),blankReport:true,progress:InspectProgress);
            Post(()=>
            {
                if (!activity.Cancelling) reportHint.SetStep(2);
                Message("Расчёт раскроя листов и хлыстов…");
            });
            batch.PlanStock(settings,token);
            var result=new ProductionReports(batch,token);
            token.ThrowIfCancellationRequested();
            return result;
        },result=>
        {
            if (composition!=data || closeAfter) return;
            foreach (var item in result.Lines.Keys.Where(i=>i.Layout!=null))
                SetLayoutDimensions(item.Row,item.Size,item.Layout!);
            if (result.Plan.Sheets>0) Remember(result.Plan);
            AcceptReports(result);
        },cancelled:"Расчёт отчётов остановлен.",keepTable:true);
    }

    private void AcceptReports(ProductionReports value)
    {
        InvalidateReports();
        reports=value;
        foreach (var line in value.Lines) UpdatePositionKind(line.Key.Row,line.Value.Kind);
        if (InReports) PresentReports();
    }

    private void PresentReports()
    {
        var value=reports!;
        if (reportView==null)
        {
            reportView=new ReportView(value,production);
            reportView.SectionsChanged+=()=>UpdateReportTabs(ClientSize.Width);
            reportView.SetFormats+=ConfigureFormats;
            reportView.ChooseStock+=()=>Post(ChooseStock);
            reportView.EditLayout+=(plan,index,cut)=>
            {
                var edits=plan.Edits??=new SheetEdits(plan);
                edits.ActiveSheet=index;
                edits.ActiveParts=cut>=0?new[]{cut}:Array.Empty<int>();
                ShowLayout(plan);
            };
            reportHost.Controls.Add(reportView);
            FitFonts(reportView, initial: true);
            reportHint.Visible=false;
        }
        reportView.SwitchTo(reportTab);
        Message(value.Plan.Summary+(value.Unknown==0?"":$" · без массы {value.Unknown} шт."),
            value.Plan.Missed!=0 || value.Unknown!=0);
    }

    private void WriteReportExcel()
    {
        var data=composition;
        var value=reports;
        if (Busy || !InReports || data==null || value==null ||
            Target(data,directory:reportDestinations.For(data.Product).Current(ExportFolder)) is not string folderName) return;
        bool pdo=reportTab==ReportTab.Pdo;
        var sections=production.Sections;
        Run("Сверка состава перед выгрузкой Excel…",token=>
        {
            var session=preview.Worker.Connect();
            data.CheckCurrent(session.Read(token,data));
            session.CheckLayoutSources(value.Plan,token);
            session.CheckOutputSources(data,token,value.Lines.Keys);
            token.ThrowIfCancellationRequested();
            Post(()=>Message(pdo?"Запись отчёта ПДО…":"Запись ведомости и раскроя…"));
            var result=new ExportResult { StockSummary=value.Plan.Summary, StockDetails=value.Plan.Details };
            value.WriteExcel(folderName,pdo,result,token,()=>session.CheckOutputSources(data,token,value.Lines.Keys),sections);
            return result;
        },result=>{log.Clear(); ClearIssues(); CompleteFiles(result);});
    }
}
