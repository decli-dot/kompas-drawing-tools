using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// A modal view of one completed calculation. No document, COM or file access
// is needed when switching sheets, zooming, or inspecting individual pieces.
internal sealed partial class SheetLayoutPreview : Form
{
    internal int LayoutPixels(int value) => this.Dp(value);
    private bool updating;
    private int[] Selection => parts.SelectedIndices.Cast<int>().ToArray();
    private readonly ComboBox sheets=Choice();
    private readonly CommandButton previous=CommandButton.SheetArrow(false,"Предыдущий лист");
    private readonly CommandButton next=CommandButton.SheetArrow(true,"Следующий лист");
    private readonly CommandButton focusPart=new("К детали");
    private readonly CommandButton sheetNotes=new("",style:CommandStyle.Quiet) { Anchor=AnchorStyles.Right };
    private readonly Label material=Caption("",Strong);
    private readonly Label format=Caption("",Small,Muted);
    private readonly Label caption=Caption("",Strong);
    private readonly Label designation=Caption("",Strong);
    private readonly Label details=Caption("",Small,Muted);
    private readonly SheetCanvas viewer=new();
    private readonly ListBox parts=new()
    {
        Dock=DockStyle.Fill,Margin=Padding.Empty,IntegralHeight=false,BorderStyle=BorderStyle.None,
        DrawMode=DrawMode.OwnerDrawFixed,BackColor=Surface,ForeColor=Ink,AccessibleName="Детали на листе"
    };
    private SheetNester.Board Board => edits.Current(sheets.SelectedIndex);

    internal static string FormatText(StockGroup group,double gap,bool compact) =>
        $"{group.Format} мм   ·   Зазор {ProductMaterial.Mm(gap)} мм"+
        (compact ? "" : $"   ·   Отступ {StockPlan.Edge} мм");

    private void UpdateSheetNotes()
    {
        var notes=ActivePlan.Notes.Where(n=>n.Item.Row.Spec.Sheet).ToArray();
        int missed=notes.Where(n=>n.Omitted).Sum(n=>n.Item.Row.Quantity);
        bool alternative=notes.Any(n=>n.FormatWarning);
        sheetNotes.Visible=notes.Length!=0;
        sheetNotes.Icon=alternative ? Symbol.Sheets : Symbol.None;
        sheetNotes.IconColor=Warning;
        sheetNotes.Text=missed>0 ? "Не размещено · "+missed+(alternative?"  ·  "+StockPlan.FormatNotice:"") :
            alternative ? StockPlan.FormatNotice : "Примечания · "+notes.Length;
    }

    internal SheetLayoutPreview(StockPlan plan,ComponentRow product,string directory,string? recoveryFolder=null,
        IReadOnlyList<SheetEdits>? corrections=null)
    {
        if (plan.Sheets==0) throw new UserInputException("Нет размещённых листовых заготовок.");
        ThemeScrollBar(parts);
        this.product=product;
        ActivePlan=plan;
        this.corrections=corrections ?? Array.Empty<SheetEdits>();
        this.directory=directory;
        this.recoveryFolder=recoveryFolder;
        edits=plan.Edits??=new SheetEdits(plan);
        edits.CheckSavedFile();
        string scope=plan.Subset ? "выбранные позиции" : "вся сборка";
        windowTitle=$"Предпросмотр раскроя  ·  {product.Description}  ·  {scope}";
        var body=Grid(2,4);
        Configure(this,windowTitle,new Size(1220,742),new Size(745,495));
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        MinimizeBox=false;
        BackColor=Surface;
        Rows(body,70,50,0,72);
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,265));
        Controls.Add(body);

        var top=Grid(7,1);
        Rows(top,0);
        top.Padding=new Padding(14,0,14,0);
        foreach (int width in new[]{38,156,38,0,38,38})
            top.ColumnStyles.Add(width==0 ? new ColumnStyle(SizeType.Percent,100) : new ColumnStyle(SizeType.Absolute,width));
        FixedLastColumn(top,146);
        void Tool(CommandButton button,int column)
        {
            button.Dock=DockStyle.Fill;
            button.Margin=new Padding(2,18,2,18);
            top.Controls.Add(button,column,0);
        }
        Tool(previous,0);
        top.Controls.Add(new InputField(sheets,"Выбор листа") { Margin=new Padding(3,18,3,18) },1,0);
        Tool(next,2);
        var header=Grid(1,2);
        Rows(header,25,23);
        header.Margin=new Padding(16,11,12,11);
        header.Controls.Add(material,0,0);
        header.Controls.Add(format,0,1);
        top.Controls.Add(header,3,0);
        var smaller=new CommandButton("\uE738") { Font=Icons,AccessibleName="Уменьшить" };
        var larger=new CommandButton(Glyph.Add) { Font=Icons,AccessibleName="Увеличить" };
        var fit=new CommandButton("Вписать лист");
        Tool(smaller,4);
        Tool(larger,5);
        Tool(fit,6);
        smaller.Click+=(_,_)=>viewer.ZoomBy(1/1.4);
        larger.Click+=(_,_)=>viewer.ZoomBy(1.4);
        fit.Click+=(_,_)=>viewer.Fit();
        body.Controls.Add(top,0,0);
        body.SetColumnSpan(top,2);
        AddEditor(body);

        var sidebar=Grid(1,3);
        Rows(sidebar,85,41,0);
        sidebar.Controls.Add(GapControls(body),0,0);
        caption.Padding=new Padding(14,0,4,0);
        caption.BackColor=Subtle;
        sidebar.Controls.Add(caption,0,1);
        sidebar.Controls.Add(parts,0,2);
        body.Controls.Add(sidebar,1,2);
        body.Controls.Add(viewer,0,2);
        void SizeSidebar()
        {
            body.ColumnStyles[1].Width=LayoutPixels(body.Width<LayoutPixels(960) ? 218 : 265);
            parts.ItemHeight=LayoutPixels(54);
        }
        parts.ItemHeight=LayoutPixels(54);
        body.SizeChanged+=(_,_)=>SizeSidebar();
        Load+=(_,_)=>SizeSidebar();
        DpiChanged+=(_,_)=>SizeSidebar();
        var bottom=Grid(4,1);
        Rows(bottom,0);
        bottom.Padding=new Padding(16,0,16,0);
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for (int i=0;i<3;i++) bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var selection=Grid(1,2);
        Rows(selection,26,23);
        selection.Margin=new Padding(0,11,4,12);
        designation.AccessibleName="Обозначение и наименование детали";
        selection.Controls.Add(designation,0,0);
        selection.Controls.Add(details,0,1);
        bottom.Controls.Add(selection,0,0);
        sheetNotes.Click+=(_,_)=>ContentDialog.SheetWarnings(this,"Раскрой листов",
            ActivePlan.Notes.Where(n=>n.Item.Row.Spec.Sheet).OrderByDescending(n=>n.FormatWarning)
                .Select(n=>n.FormatWarning ? n.Note : n.Item.Row.Description+"  ·  "+n.Note));
        bottom.Controls.Add(sheetNotes,1,0);
        UpdateSheetNotes();
        var close=new CommandButton("Закрыть") { DialogResult=DialogResult.Cancel,Anchor=AnchorStyles.Right };
        CancelButton=close;
        focusPart.Anchor=AnchorStyles.Right;
        focusPart.Margin=new Padding(8,0,8,0);
        bottom.Controls.Add(focusPart,2,0);
        bottom.Controls.Add(close,3,0);
        body.Controls.Add(bottom,0,3);
        body.SetColumnSpan(bottom,2);

        previous.Click+=(_,_)=>Step(-1);
        next.Click+=(_,_)=>Step(1);
        void DescribeSheet()
        {
            if (sheets.SelectedIndex<0 || updating) return;
            var group=edits.Group(sheets.SelectedIndex);
            format.Text=FormatText(group,ActivePlan.Gap,body.Width<LayoutPixels(795));
            format.AccessibleName="Ширина × длина · "+FormatText(group,ActivePlan.Gap,false);
        }
        body.SizeChanged+=(_,_)=>DescribeSheet();
        updateFormat=DescribeSheet;
        sheets.SelectedIndexChanged+=(_,_)=>{
            if (updating || sheets.SelectedIndex<0) return;
            LoadSheet(sheets.SelectedIndex,Array.Empty<int>(),true);
        };
        parts.DrawItem+=DrawPart;
        parts.SelectedIndexChanged+=(_,_)=>{ if (!updating) Describe(); };
        viewer.Picked+=(i,toggle)=>{
            if (i<0) parts.ClearSelected();
            else if (toggle) parts.SetSelected(i,!parts.GetSelected(i));
            else if (!parts.GetSelected(i)) SelectParts(new[]{i});
            Describe();
        };
        viewer.Cancelled+=()=>{ if (Transferring) CancelTransfer();else Describe(); };
        parts.MouseDoubleClick+=(_,e)=>{ if (parts.IndexFromPoint(e.Location)>=0) viewer.FocusPart(); };
        focusPart.Click+=(_,_)=>viewer.FocusPart();
        degrees.Value=edits.AngleStep;
        manual.Checked=edits.Manual;
        LoadSheet(edits.ActiveSheet,edits.ActiveParts,true);
        cleanup.Tick+=CleanupTick;
        Disposed+=(_,_)=>cleanup.Dispose();
        FormClosed+=(_,_)=>{
            cleanup.Stop();
            if (edits.IsSaved) edits.RetryCleanup();
            RememberView();
        };
        Shown+=(_,_)=>viewer.Focus();
    }

    private readonly Action updateFormat;

    private void SelectParts(int[] indices)
    {
        updating=true;
        try
        {
            parts.ClearSelected();
            foreach (int i in indices) parts.SetSelected(i,true);
        }
        finally { updating=false; }
    }

    private void LoadSheet(int sheet,int[] indices,bool fit)
    {
        updating=true;
        sheets.BeginUpdate();
        parts.BeginUpdate();
        try
        {
            if (sheets.Items.Count!=edits.Count)
            {
                sheets.Items.Clear();
                for (int n=1;n<=edits.Count;n++) sheets.Items.Add($"Лист {n} из {edits.Count}");
            }
            sheets.SelectedIndex=sheet;
            var group=edits.Group(sheet);
            material.Text=group.Material;
            viewer.SetBoard(group,Board,fit);
            int first=parts.TopIndex;
            parts.Items.Clear();
            foreach (var p in Board.Parts) parts.Items.Add(PartText(p.Shape.Item.Row));
            parts.TopIndex=fit ? 0 : Math.Max(0,Math.Min(parts.Items.Count-1,first));
        }
        finally
        {
            parts.EndUpdate();
            sheets.EndUpdate();
            updating=false;
        }
        SelectParts(indices);
        updateFormat();
        Describe();
    }

    private static string Code(ComponentRow row) => string.IsNullOrWhiteSpace(row.ExportMarking) ?
        "Без обозначения" : row.ExportMarking;
    private static string PartText(ComponentRow row) => Code(row)+"    "+row.DisplayName;

    private void Step(int delta)
    {
        int index=sheets.SelectedIndex+delta;
        if (index>=0 && index<edits.Count) sheets.SelectedIndex=index;
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if (recalculating!=null)
        {
            if (keyData==Keys.Escape) recalculating.Cancel();
            return true;
        }
        if (Transferring) { TransferKey(keyData); return true; }
        if (viewer.Moving)
        {
            if (keyData==Keys.Escape) viewer.CancelMove();
            return true;
        }
        if (gap.ContainsFocus && keyData==Keys.Enter) { applyGap.PerformClick();return true; }
        if (keyData==(Keys.Control|Keys.O)) { RequestFile();return true; }
        if (keyData==(Keys.Control|Keys.S) || keyData==(Keys.Control|Keys.Shift|Keys.S))
        {
            if (saveProject.Enabled) SaveProject((keyData&Keys.Shift)!=0);
            return true;
        }
        if (gap.ContainsFocus) return base.ProcessCmdKey(ref msg,keyData);
        if (EditKey(keyData)) return true;
        if (!sheets.DroppedDown && !degrees.ContainsFocus)
        {
            if (keyData is Keys.PageDown or Keys.Right) { Step(1); return true; }
            if (keyData is Keys.PageUp or Keys.Left) { Step(-1); return true; }
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    private void Describe()
    {
        if (updating || sheets.SelectedIndex<0) return;
        int index=parts.SelectedIndex;
        UpdateEditor();
        details.ForeColor=Muted;
        var selection=Selection;
        viewer.Highlight(selection);
        focusPart.Enabled=index>=0;
        if (Transferring)
        {
            designation.ForeColor=Accent;
            SetLiveText(designation,$"Лист {sourceSheet+1} → {sheets.SelectedIndex+1}   ·   Выбрано {sourceParts.Length}   ·   "+
                "PgUp, PgDn — лист   ·   Стрелки — место   ·   Enter — разместить   ·   Esc — отмена");
            details.Text="Укажите место стрелками или левой кнопкой. Esc или ПКМ отменяет перенос.";
            return;
        }
        if (selection.Length>1)
        {
            designation.ForeColor=Accent;
            designation.Text=$"Выбрано {selection.Length}    ·    № "+string.Join(", ",selection.Select(i=>i+1));
            details.Text="Перетащите группу левой кнопкой. Для поворота выберите одну деталь.";
            return;
        }
        if (index<0)
        {
            designation.ForeColor=Ink;
            designation.Text="Выберите деталь на листе или в списке";
            details.Text=manual.Checked ? "ЛКМ — перенос    ·    ПКМ — поворот    ·    Ctrl + щелчок — выбор нескольких" :
                "Колесо — масштаб    ·    Зажатое колесо — сдвиг    ·    Двойной щелчок — к детали";
            return;
        }
        var p=Board.Parts[index];
        var s=p.Shape;
        designation.ForeColor=Accent;
        SetLiveText(designation,$"№ {index+1}    {PartText(s.Item.Row)}");
        string D(double value)=>ProductMaterial.Dimension(value);
        details.Text=(p.Host==null ? "" : $"В вырезе детали № {Board.Parts.IndexOf(p.Host)+1}   ·   ")+
            $"{D(s.W)} × {D(s.H)} мм   ·   X {D(p.X+StockPlan.Edge)}   Y {D(p.Y+StockPlan.Edge)} мм   ·   Поворот {ProductMaterial.Mm(Math.Round(s.Angle,1))}°";
        if (manual.Checked && details.Width>=LayoutPixels(725))
            details.Text+="    ·    Ctrl + стрелки — 1 мм    ·    с Shift — 0,1 мм";
    }

    private void DrawPart(object? sender,DrawItemEventArgs e)
    {
        int i=e.Index;
        if (updating || sheets.SelectedIndex<0 || i<0 || i>=Board.Parts.Count) return;
        var row=Board.Parts[i].Shape.Item.Row;
        bool active=(e.State&DrawItemState.Selected)!=0;
        var g=e.Graphics;
        var rect=e.Bounds;
        using var bg=new SolidBrush(active ? Blend(Surface,Accent,.14f) : Surface);
        g.FillRectangle(bg,rect);
        using var line=new Pen(Border);
        g.DrawLine(line,0,rect.Bottom-1,rect.Right,rect.Bottom-1);
        if (active)
        {
            using var bar=new SolidBrush(Accent);
            g.FillRectangle(bar,0,rect.Top,LayoutPixels(4),rect.Height);
        }
        int n=LayoutPixels(28),x=LayoutPixels(12),y=rect.Y+(rect.Height-n)/2;
        var number=new Rectangle(x,y,n,n);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var chip=new SolidBrush(active ? Accent : StockDiagrams.PartColor(i));
        g.FillEllipse(chip,number);
        const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|
            TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g,(i+1).ToString(),this.UiFont(Small),number,active ? OnAccent : Color.FromArgb(21,54,75),
            flags|TextFormatFlags.HorizontalCenter);
        int left=x+n+LayoutPixels(10);
        var label=new Rectangle(left,rect.Y+LayoutPixels(5),Math.Max(1,rect.Width-left-6),LayoutPixels(22));
        TextRenderer.DrawText(g,Code(row),this.UiFont(Strong),label,active ? Accent : Ink,flags);
        label.Offset(0,LayoutPixels(21));
        TextRenderer.DrawText(g,row.DisplayName,this.UiFont(Small),label,Muted,flags);
    }
}
