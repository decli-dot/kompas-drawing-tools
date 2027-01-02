using System;
using System.Numerics;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    // Only the annotations are part of the CAD projection. The two dimension
    // layers and their visibility are preferences of this viewer.
    private bool showSizes=true, overall=true, bends=true;
    private int turns;
    private double[]? rememberedDatum;
    private ExportOptions? previewOverride;
    private ExportOptions PreviewOptions => Flat ? previewOverride ?? sheetOptions : sheetOptions;
    private bool CanShowBends => sheet?.HasFolds!=false && item?.AvailableOptions.HasFlag(ExportOptions.BendAngles)==true;
    private bool CanShowChamfers => sheet?.HasChamfers==true;
    private bool DimensionsVisible => showSizes && (overall || bends && CanShowBends);

    private readonly CommandButton rotateSheet=new("90°",style:CommandStyle.Quiet)
        { Icon=Symbol.Rotate, AccessibleName="Повернуть на 90°" };
    private readonly CommandButton ruler=new("Линейка",style:CommandStyle.Quiet)
        { Icon=Symbol.Ruler, AccessibleRole=AccessibleRole.CheckButton };
    private readonly CommandButton datum=new("База",style:CommandStyle.Quiet) { Icon=Symbol.Datum };
    private readonly CommandButton nearestEdge=new("Ближайший край",style:CommandStyle.Quiet);
    private readonly CommandButton firstEdge=new("Слева",style:CommandStyle.Quiet);
    private readonly CommandButton lastEdge=new("Справа",style:CommandStyle.Quiet);
    private readonly CommandButton cancelEdge=new("×",style:CommandStyle.Quiet) { AccessibleName="Отменить выбор базы" };
    private readonly CommandButton showDimensions=new("Размеры",style:CommandStyle.Quiet) { Icon=Symbol.Preview };
    private readonly CommandButton overallLayer=Layer("Габариты",Symbol.Dimension,"Габаритные размеры");
    private readonly CommandButton bendLayer=Layer("До гибов",Symbol.FoldOffset,"Размеры до осей гиба");
    private readonly CommandButton markingLayer=Layer("Маркировка",Symbol.Marking,"Маркировка");
    private readonly CommandButton chamferLayer=Layer("Линии фасок",Symbol.Chamfer,"Линии фасок");
    private readonly CommandButton[] angleModes =
    {
        AngleButton("Нет","Скрыть стрелки и углы гиба",ExportOptions.None),
        AngleButton("Кроме 90°","Стрелки и углы гиба, кроме 90°",ExportOptions.BendAngles),
        AngleButton("Все","Стрелки и все углы гиба",AssemblyPage.AnglesMask)
    };
    private readonly CommandButton restoreAnnotations=new("Как при выгрузке",style:CommandStyle.Quiet)
        { Icon=Symbol.Restart, AccessibleName="Обозначения как при выгрузке" };

    private static CommandButton Layer(string text,Symbol icon,string name) =>
        new(text) { Icon=icon, AccessibleName=name, AccessibleRole=AccessibleRole.CheckButton };
    private static CommandButton AngleButton(string text,string name,ExportOptions flags) =>
        new(text) { AccessibleName=name, AccessibleRole=AccessibleRole.RadioButton, Tag=flags };

    private void ConfigureSheetTools()
    {
        showModel.TabIndex=0;
        showSheet.TabIndex=afterTube.TabIndex=1;
        diffTube.TabIndex=2;
        int tab=3;
        foreach (var button in new[] { rotateSheet, ruler, datum, nearestEdge, firstEdge, lastEdge, cancelEdge,
            locate, fit, showDimensions, overallLayer, bendLayer, angleModes[0], angleModes[1], angleModes[2],
            markingLayer, chamferLayer, restoreAnnotations, expand })
        {
            if (button.Parent==null) Controls.Add(button);
            button.TabIndex=tab++;
            button.AccessibleName??=button.Text;
            fitHint.SetToolTip(button,button.AccessibleName);
        }
        bendNotice.TabIndex=tab;
        rotateSheet.Click+=(_,_)=>{
            if (sheet==null) return;
            turns=(turns+1)%4;
            sheet=sheet.Rotate(turns);
            rememberedDatum=sheet.Datum;
            ApplySheetTools();
            SetTool(Instrument.None);
            LocateButtons();
            Fit();
        };
        ruler.Click+=(_,_)=>SetTool(tool==Instrument.Measure ? Instrument.None : Instrument.Measure);
        datum.Click+=(_,_)=>SetTool(Instrument.Base);
        nearestEdge.Click+=(_,_)=>ChooseEdge(null);
        firstEdge.Click+=(_,_)=>ChooseEdge(sheet?.StartEdge);
        lastEdge.Click+=(_,_)=>ChooseEdge(sheet?.EndEdge);
        cancelEdge.Click+=(_,_)=>CancelSheetTool();
        showDimensions.Click+=(_,_)=>ChangeDimensions(null);
        overallLayer.Click+=(_,_)=>ChangeDimensions(overallLayer);
        bendLayer.Click+=(_,_)=>ChangeDimensions(bendLayer);
        foreach (var button in angleModes)
        {
            button.Click+=(_,_)=>ChangeAnnotations((PreviewOptions & ~AssemblyPage.AnglesMask) | (ExportOptions)button.Tag);
            button.PreviewKeyDown+=(_,e)=>{
                if (e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End) e.IsInputKey=true;
            };
            button.KeyDown+=(_,e)=>{
                if (e.KeyCode is not (Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End)) return;
                int index=Array.IndexOf(angleModes,button);
                int next=e.KeyCode switch
                {
                    Keys.Home=>0, Keys.End=>angleModes.Length-1,
                    _=>(index+(e.KeyCode is Keys.Left or Keys.Up ? -1 : 1)+angleModes.Length)%angleModes.Length
                };
                angleModes[next].Focus();
                angleModes[next].PerformClick();
                e.SuppressKeyPress=true;
            };
        }
        markingLayer.Click+=(_,_)=>ToggleAnnotation(ExportOptions.Mark);
        chamferLayer.Click+=(_,_)=>ToggleAnnotation(ExportOptions.HideChamferLines);
        restoreAnnotations.Click+=(_,_)=>ChangeAnnotations(sheetOptions);
        fitHint.SetToolTip(restoreAnnotations,"Только предпросмотр. Вернуть углы, маркировку и линии фасок из параметров детали.");
        fitHint.SetToolTip(ruler,"Укажите две точки или кромки. Стрелки, Home и End — выбор, Enter — принять, Esc — выход.");
    }

    private void ToggleAnnotation(ExportOptions flag) => ChangeAnnotations(
        AssemblyPage.SetAnnotation(PreviewOptions,flag,!AssemblyPage.EnabledFor(PreviewOptions,flag)));

    private void ChangeAnnotations(ExportOptions options)
    {
        if (!Flat) return;
        var previous=PreviewOptions;
        if (previous==options) return;
        previewOverride=options==sheetOptions ? null : options;
        if (ApplyChamferVisibility(previous)) return;
        SetTool(Instrument.None);
        sheet=null;
        SwitchPreview(keepView:true);
    }

    // The two chamfer states share the same cut, angles, lettering and
    // placement. Only paint visibility changes, including a table override.
    private bool ApplyChamferVisibility(ExportOptions previous)
    {
        if (!Flat || sheet==null || ((previous^PreviewOptions)&~ExportOptions.HideChamferLines)!=0)
            return false;
        ApplySheetTools();
        SyncSheetTools();
        Invalidate();
        return true;
    }

    private void ChangeDimensions(CommandButton? layer)
    {
        if (!Flat) return;
        if (tool!=Instrument.None) SetTool(Instrument.None);
        var area=Area;
        bool manual=sheet!=null && ViewMoved && area.Width>0 && area.Height>0;
        float scale=manual ? sheet!.Scale(area,PreviewScale,DimensionsVisible) : 1;
        if (layer==null)
        {
            showSizes=!DimensionsVisible;
            if (showSizes && !overall && (!bends || !CanShowBends))
            {
                overall=true;
                if (CanShowBends) bends=true;
            }
        }
        else
        {
            if (!showSizes) overall=bends=false;
            showSizes=true;
            if (layer==overallLayer) overall=!overall;
            else bends=!bends;
        }
        ApplySheetTools();
        if (manual) zoom*=scale/sheet!.Scale(area,PreviewScale,DimensionsVisible);
        SyncSheetTools();
        Invalidate();
    }

    private bool ViewMoved => zoom!=1 || pan!=Vector2.Zero;

    // A measurement may finish after the preview. The displayed geometry
    // remains authoritative for its controls.
    internal void RefreshSheetLayers(ComponentRow row)
    {
        if (item!=row || !Flat) return;
        LocateButtons();
        Invalidate();
    }

    private void ApplySheetTools()
    {
        if (sheet==null) return;
        if (!sheet.HasChamfers && previewOverride is ExportOptions local)
        {
            var effective=(local&~ExportOptions.HideChamferLines) | (sheetOptions&ExportOptions.HideChamferLines);
            previewOverride=effective==sheetOptions ? null : effective;
        }
        sheet.ShowChamfers=AssemblyPage.EnabledFor(PreviewOptions,ExportOptions.HideChamferLines);
        sheet.Overall=overall;
        sheet.Bends=bends && CanShowBends;
        rememberedDatum=sheet.Datum;
    }

    private void ResetSheetTools()
    {
        turns=0;
        rememberedDatum=null;
        previewOverride=null;
        SetTool(Instrument.None);
    }

    private void SyncSheetTools()
    {
        bool ready=sheet!=null;
        rotateSheet.Enabled=ruler.Enabled=datum.Enabled=ready;
        ruler.CurrentTab=tool==Instrument.Measure;
        datum.CurrentTab=sheet?.Datum!=null;
        nearestEdge.CurrentTab=!datum.CurrentTab;
        firstEdge.CurrentTab=datum.CurrentTab && sheet!.Datum==sheet.StartEdge;
        lastEdge.CurrentTab=datum.CurrentTab && sheet!.Datum==sheet.EndEdge;
        bool visible=DimensionsVisible;
        showDimensions.Icon=visible ? Symbol.Preview : Symbol.PreviewOff;
        string action=visible ? "Скрыть все размеры" : "Показать размеры";
        if (showDimensions.AccessibleName!=action)
        {
            showDimensions.AccessibleName=action;
            fitHint.SetToolTip(showDimensions,action);
            showDimensions.Invalidate();
        }
        overallLayer.CurrentTab=visible && overall;
        bendLayer.CurrentTab=visible && bends;
        var options=PreviewOptions;
        var mode=options.HasFlag(ExportOptions.BendAngles) ? options & AssemblyPage.AnglesMask : ExportOptions.None;
        foreach (var button in angleModes)
            button.TabStop=button.CurrentTab=(ExportOptions)button.Tag==mode;
        markingLayer.CurrentTab=AssemblyPage.EnabledFor(options,ExportOptions.Mark);
        chamferLayer.CurrentTab=AssemblyPage.EnabledFor(options,ExportOptions.HideChamferLines);
        restoreAnnotations.Enabled=previewOverride!=null;
    }
}
