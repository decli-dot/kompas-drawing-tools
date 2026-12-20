using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class SheetLayoutPreview
{
    internal StockPlan ActivePlan { get; private set; }
    internal event Action<StockPlan>? LeavingPlan;
    private readonly IReadOnlyList<SheetEdits> corrections;
    private StockPlan? previousPlan;
    private bool switchingPlan, returning;
    private CancellationTokenSource? recalculating;
    private readonly NumericUpDown gap=new()
    {
        Minimum=0, Maximum=1000, Increment=.1m, DecimalPlaces=1, Dock=DockStyle.Fill,
        TextAlign=HorizontalAlignment.Right, AccessibleName="Зазор между деталями, мм"
    };
    private readonly CommandButton applyGap=new("Пересчитать")
    {
        Dock=DockStyle.Fill, AccessibleName="Пересчитать раскрой с новым зазором"
    };

    private Control GapControls(Control body)
    {
        var panel=Grid(2,2);
        panel.Padding=new Padding(12,5,12,6);
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(panel,90);
        Rows(panel,36,0);
        panel.Controls.Add(Caption("Зазор, мм",Body),0,0);
        gap.Value=(decimal)ActivePlan.Gap;
        panel.Controls.Add(new InputField(gap,gap.AccessibleName) { Margin = new Padding(0,0,0,3) },1,0);
        panel.Controls.Add(applyGap,0,1);
        panel.SetColumnSpan(applyGap,2);
        var tip=new ToolTip();
        tip.SetToolTip(gap,"Новый зазор создаёт отдельный вариант. Верните прежний зазор, чтобы продолжить ручную правку.");
        Disposed+=(_,_)=>tip.Dispose();
        gap.ValueChanged+=(_,_)=>UpdateGapControls();
        gap.TextChanged+=(_,_)=>{
            if (!switchingPlan && gap.ContainsFocus)
            {
                // The spin editor commits typed numbers only on validation.
                // Never export an old layout with a new number displayed.
                if (decimal.TryParse(gap.Text,out var typed)) UpdateGapControls(typed);
                else
                {
                    applyGap.Enabled=save.Enabled=saveCurrent.Enabled=saveProject.Enabled=false;
                }
            }
        };
        gap.Validated+=(_,_)=>UpdateGapControls();
        applyGap.Click+=async (_,_)=>await RecalculateGap(body);
        FormClosing+=(_,e)=>{
            if (recalculating==null) return;
            e.Cancel=true;
            recalculating.Cancel();
        };
        return panel;
    }

    private void UpdateGapControls(decimal? typed=null)
    {
        if (switchingPlan || recalculating!=null) return;
        bool different=(decimal)ActivePlan.Gap!=(typed ?? gap.Value);
        gap.Enabled=!Transferring;
        save.Enabled=saveCurrent.Enabled=saveProject.Enabled=!Transferring && !different;
        applyGap.Enabled=!Transferring && (different || previousPlan!=null);
        returning=!different && previousPlan!=null;
        applyGap.Text=returning ? $"Вернуть {ProductMaterial.Mm(previousPlan!.Gap)} мм" : "Пересчитать";
        applyGap.Style=different ? CommandStyle.Accent : CommandStyle.Standard;
    }

    // Each gap has its own board history, project path and recovery file. No COM
    // object crosses threads. The displayed plan is replaced only after success.
    private async Task RecalculateGap(Control body)
    {
        if (viewer.Moving || Transferring || recalculating!=null) return;
        double value=(double)decimal.Round(gap.Value,1,MidpointRounding.AwayFromZero);
        if (value==ActivePlan.Gap)
        {
            if (previousPlan==null || !returning)
            {
                gap.Value=(decimal)ActivePlan.Gap;
                UpdateGapControls();
                return;
            }
            value=previousPlan.Gap;
        }
        RememberView();
        var current=ActivePlan;
        var saved=corrections.ToArray();
        using var job=recalculating=new CancellationTokenSource();
        body.Enabled=false;
        applyGap.Text="Расчёт…";
        UseWaitCursor=true;
        try
        {
            var next=previousPlan?.Gap==value ? previousPlan :
                await Task.Run(()=>current.WithGap(value,saved,job.Token),job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (IsDisposed) return;
            LeavingPlan?.Invoke(current);
            previousPlan=current;
            ActivePlan=next;
            UpdateSheetNotes();
            switchingPlan=true;
            edits=next.Edits??=new SheetEdits(next);
            edits.CheckSavedFile();
            autosaveFailed=false;
            allow.Checked=edits.AllowCutouts;
            degrees.Value=edits.AngleStep;
            manual.Checked=edits.Manual;
            LoadSheet(edits.ActiveSheet,edits.ActiveParts,true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ContentDialog.Inform(this,"Раскрой листов",ex.Message); }
        finally
        {
            switchingPlan=false;
            recalculating=null;
            if (!IsDisposed)
            {
                gap.Value=(decimal)ActivePlan.Gap;
                body.Enabled=true;
                UseWaitCursor=false;
                UpdateGapControls();
                viewer.Focus();
            }
        }
    }
}
