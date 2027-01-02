using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ReportView : UserControl
{
    private enum Page { List, Sheets, Tubes, Pdo }
    private ProductionReports data;
    private readonly TableLayoutPanel root=Grid(2,3);
    private readonly WorkshopGrid grid=new();
    private readonly TableLayoutPanel side=Grid(1,5);
    private readonly SurfacePanel left=new(Surface) {Dock=DockStyle.Fill,Padding=new Padding(2)};
    private readonly ComboBox groupPicker=Choice();
    private readonly InputField groupField;
    private readonly ReportDiagram drawing=new();
    private readonly ListBox groups=new() { Dock=DockStyle.Fill, BorderStyle=BorderStyle.None,
        BackColor=Surface,ForeColor=Ink,IntegralHeight=false,DrawMode=DrawMode.OwnerDrawFixed,AccessibleName="Разделы ПДО" };
    private readonly Label heading=Caption("",Strong);
    private readonly Label sectionSummary=Caption("",Small,Muted);
    private readonly TableLayoutPanel header=Grid(1,3);
    private readonly Label position=Caption("",Strong);
    private readonly Label type=Caption("",Small,Blue);
    private readonly Panel badge=new() { Dock=DockStyle.Fill,Margin=Padding.Empty };
    private readonly TableLayoutPanel identity=Grid(2,2);
    private BlankKind selectedKind;
    private readonly Label meta=Caption("",Small,Muted);
    private readonly Label summary=Caption("",Small);
    private readonly Label empty=Caption("",Body,Muted);
    private readonly ComboBox picker=Choice();
    private readonly CommandButton before=CommandButton.SheetArrow(false,"Предыдущий лист или хлыст");
    private readonly CommandButton after=CommandButton.SheetArrow(true,"Следующий лист или хлыст");
    private readonly CommandButton locate=new("Показать в раскрое");
    private readonly CommandButton reset=new("Сбросить фильтры",style:CommandStyle.Quiet);
    private readonly CommandButton formatWarning=new(StockPlan.FormatNotice,style:CommandStyle.Quiet)
        { Icon=Symbol.Sheets, IconColor=Warning };
    private readonly CommandButton list=new("Ведомость"), sheets=new("Раскрой листов"), tubes=new("Раскрой труб");
    private readonly CommandButton edit=new("Редактор раскроя…",style:CommandStyle.Quiet);
    private readonly CommandButton sections=new("Разделы…",style:CommandStyle.Quiet);
    private readonly TableLayoutPanel toolbar=Grid(6,1),footer=Grid(3,1),navigation=Grid(3,1);
    private readonly ContextMenuStrip filter=new WorkshopMenu();
    private readonly ToolTip tips=new();
    private readonly Dictionary<BlankReportRow,int> numbers=new();
    private readonly ProductionOptions settings;
    internal event Action? SectionsChanged;
    internal void ApplySections(BlankSections selection)
    {
        settings.Sections=selection;
        numbers.Clear();
        foreach (var row in data.Blanks.Where(selection.Includes)) numbers.Add(row,numbers.Count+1);
        material=operation=null;
        if (grid.Columns.Count>0) ShowPage(page);
        SectionsChanged?.Invoke();
    }
    private RequirementGroup[] pdoGroups=Array.Empty<RequirementGroup>();
    private string[] sectionTotals=Array.Empty<string>();
    private readonly Label emptyPdo=Caption("Для этого изделия нет данных ПДО.",Body,Muted);
    private string? material,operation;
    private BlankReportRow? current;
    private ReportLayout? board,bar;
    private Page page,blankPage;
    private bool binding,compactColumns;
    internal event Action<StockPlan,int,int>? EditLayout;
    internal event Action? SetFormats;
    internal event Action? ChooseStock;

    internal ReportView(ProductionReports reports,ProductionOptions? options=null)
    {
        data=reports;
        settings=options ?? new ProductionOptions();
        ApplySections(settings.Sections);
        board=data.Sheets.FirstOrDefault();
        bar=data.Tubes.FirstOrDefault();
        AutoScaleMode=AutoScaleMode.None;
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        BackColor=Canvas;
        Font=Body;
        AccessibleName="Производственные отчёты";
        list.Icon=Symbol.List;
        sheets.Icon=Symbol.Sheets;
        tubes.Icon=Symbol.Pipe;
        reset.Icon=Symbol.Filter;
        edit.Icon=Symbol.Pen;
        locate.IconColor=Blue;
        Rows(root,46,0,40);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,260));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        Controls.Add(root);
        void FillBar(TableLayoutPanel panel,int flexible,params Control[] buttons)
        {
            Rows(panel,0);
            for (int i=0;i<buttons.Length;i++)
            {
                panel.ColumnStyles.Add(i==flexible ? new ColumnStyle(SizeType.Percent,100) : new ColumnStyle(SizeType.AutoSize));
                panel.Controls.Add(buttons[i],i,0);
                if (buttons[i] is ButtonBase b) b.Anchor=AnchorStyles.Left;
            }
        }
        FillBar(toolbar,3,list,sheets,tubes,heading,edit,sections);
        tips.SetToolTip(sections,"Состав ведомости и предпросмотр комплектующих для Excel");
        sections.Click+=(_,_)=>
        {
            var selected=ProductionDialog.ChooseSections(this,settings.Sections,
                data.Plan.Supplies.Concat(data.Lines.Keys.Select(i=>i.CuttingRow)),data.Plan.Volume);
            if (selected!=null) ApplySections(selected);
        };
        groupField=new InputField(groupPicker,"Раздел ПДО");
        Rows(header,0,1,1);
        header.Controls.Add(toolbar,0,0);
        header.Controls.Add(sectionSummary,0,1);
        header.Controls.Add(groupField,0,2);
        root.Controls.Add(header,0,0);
        root.SetColumnSpan(header,2);
        FillBar(footer,0,summary,formatWarning,reset);
        formatWarning.Click+=(_,_)=>ContentDialog.SheetWarnings(this,"Проверка формата листа",
            data.Plan.FormatWarnings.Select(n=>n.Note));
        root.Controls.Add(footer,0,2);
        root.SetColumnSpan(footer,2);
        root.Controls.Add(left,0,1);
        left.Controls.Add(side);
        left.Controls.Add(groups);
        emptyPdo.TextAlign=ContentAlignment.MiddleCenter;
        emptyPdo.Visible=false;
        left.Controls.Add(emptyPdo);
        ThemeScrollBar(groups);
        Rows(side,58,40,0,84,43);
        side.BackColor=Surface;
        var choose=new InputField(picker,"Лист или хлыст");
        tips.SetToolTip(before,before.AccessibleName);
        tips.SetToolTip(after,after.AccessibleName);
        FillBar(navigation,1,before,choose,after);
        // A symbol-only button needs one square, even in the minimum-width sidebar.
        before.AutoSize=after.AutoSize=false;
        Rows(identity,23,0);
        identity.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,40));
        identity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        identity.Controls.Add(badge,0,0);
        identity.SetRowSpan(badge,2);
        identity.Controls.Add(type,1,0);
        identity.Controls.Add(position,1,1);
        type.TextAlign=ContentAlignment.BottomLeft;
        position.TextAlign=ContentAlignment.TopLeft;
        badge.Paint+=(_,e)=>BlankIcons.Draw(e.Graphics,selectedKind,
            new Rectangle(0,0,badge.Width-this.Dp(5),badge.Height),Surface,false);
        side.Controls.Add(identity,0,0);
        side.Controls.Add(navigation,0,1);
        var frame=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty };
        side.Controls.Add(frame,0,2);
        empty.TextAlign=ContentAlignment.MiddleCenter;
        frame.Controls.Add(drawing);
        frame.Controls.Add(empty);
        side.Controls.Add(meta,0,3);
        side.Controls.Add(locate,0,4);
        locate.Dock=DockStyle.Fill;
        grid.Dock=DockStyle.Fill;
        grid.ReadOnly=true;
        grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=false;
        grid.EnableHeadersVisualStyles=grid.RowHeadersVisible=grid.MultiSelect=false;
        grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        grid.BorderStyle=BorderStyle.None;
        grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None;
        grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle { Font=Strong,BackColor=Subtle,ForeColor=Muted,
            SelectionBackColor=Subtle,SelectionForeColor=Ink,WrapMode=DataGridViewTriState.True };
        grid.DefaultCellStyle=new DataGridViewCellStyle { Font=Body,BackColor=Surface,ForeColor=Ink,
            SelectionBackColor=SelectedRow,SelectionForeColor=SelectedInk,WrapMode=DataGridViewTriState.True };
        grid.GridColor=Border;
        grid.BackgroundColor=Surface;
        grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        grid.AccessibleName="Строки отчёта";
        root.Controls.Add(grid,1,1);
        // SelectionChanged fires before CurrentRow follows the newly selected cell.
        grid.CurrentCellChanged+=(_,_)=>{ if (!binding) ShowCurrent(); };
        grid.SizeChanged+=(_,_)=>{if (!binding) RevealSelection();};
        grid.CellPainting+=PaintSymbol;
        grid.RowPostPaint+=(_,e)=>
        {
            if ((e.State & DataGridViewElementStates.Selected)==0) return;
            using var edge=new SolidBrush(Blue);
            e.Graphics.FillRectangle(edge,0,e.RowBounds.Top,this.Dp(3),e.RowBounds.Height);
        };
        grid.ColumnHeaderMouseClick+=(_,e)=>ShowFilter(e.ColumnIndex);
        grid.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0 && locate.Visible && locate.Enabled) Jump();};
        grid.KeyDown+=(_,e)=>
        {
            if (e.KeyCode==Keys.Enter && locate.Visible && locate.Enabled)
            { e.SuppressKeyPress=true; Jump(); }
            else if (e.Alt && e.KeyCode==Keys.Down && grid.CurrentCell!=null)
            { e.SuppressKeyPress=true; ShowFilter(grid.CurrentCell.ColumnIndex); }
        };
        list.Click+=(_,_)=>ShowPage(Page.List);
        sheets.Click+=(_,_)=>ShowPage(Page.Sheets);
        tubes.Click+=(_,_)=>ShowPage(Page.Tubes);
        reset.Click+=(_,_)=>{material=operation=null; ShowPage(Page.List);};
        edit.Click+=(_,_)=>
        {
            if (board==null) SetFormats?.Invoke();
            else EditLayout?.Invoke(data.Plan,board.Number-1,grid.CurrentRow?.Index??-1);
        };
        locate.Click+=(_,_)=>Jump();
        before.Click+=(_,_)=>picker.SelectedIndex--;
        after.Click+=(_,_)=>picker.SelectedIndex++;
        picker.SelectedIndexChanged+=(_,_)=>{ if(!binding) PickLayout(); };
        drawing.Pick+=SelectCut;
        groups.DrawItem+=DrawGroup;
        BindPdoGroups();
        groups.SelectedIndexChanged+=(_,_)=>{
            if (binding || groups.SelectedIndex<0) return;
            groupPicker.SelectedIndex=groups.SelectedIndex;
            if (page==Page.Pdo) ShowPage(page);
        };
        // Browsing an open list must not rebuild the table or lose its current row on Esc.
        void SelectGroup()
        {
            int index=groupPicker.SelectedIndex;
            if (!binding && index>=0 && index!=groups.SelectedIndex) groups.SelectedIndex=index;
        }
        groupPicker.SelectedIndexChanged+=(_,_)=>{ if (!groupPicker.DroppedDown) SelectGroup(); };
        groupPicker.SelectionChangeCommitted+=(_,_)=>SelectGroup();
        groupPicker.DropDownClosed+=(_,_)=>groupPicker.SelectedIndex=groups.SelectedIndex;
        tips.SetToolTip(edit,board==null?"Задать размеры доступных листов":
            "Открыть текущий лист для ручной правки и сохранения в DXF");
        SizeChanged+=(_,_)=>ResizeReport();
        DpiChangedAfterParent+=(_,_)=>
        {
            // The report data is already calculated. Only rebuild cell metrics
            // (minimum widths, symbol insets and wrapped rows) for this monitor.
            if (!binding && grid.Columns.Count!=0) ShowPage(page,grid.CurrentRow?.Index);
            else ResizeReport();
        };
        ResizeReport();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { filter.Dispose(); tips.Dispose(); }
        base.Dispose(disposing);
    }

    internal void SwitchTo(ReportTab tab)=>ShowPage(tab==ReportTab.Pdo?Page.Pdo:blankPage);

    private void BindPdoGroups()
    {
        string? selected=groups.SelectedItem as string;
        bool previous=binding;
        binding=true;
        groups.BeginUpdate();
        groupPicker.BeginUpdate();
        try
        {
            groups.Items.Clear();
            groupPicker.Items.Clear();
            pdoGroups=data.Groups.Where(group=>group.Rows.Count!=0).ToArray();
            sectionTotals=pdoGroups.Select(Summary).ToArray();
            for (int i=0;i<pdoGroups.Length;i++)
            {
                var section=pdoGroups[i];
                groups.Items.Add(section.Title);
                string total="  ·  "+sectionTotals[i];
                groupPicker.Items.Add(new IconChoice(GroupIcon(section.Title).Icon,section.Title+total,
                    section.ShortTitle==null ? null : section.ShortTitle+total));
            }
            if (pdoGroups.Length!=0)
                groupPicker.SelectedIndex=groups.SelectedIndex=Math.Max(0,Array.FindIndex(pdoGroups,g=>g.Title==selected));
        }
        finally { groupPicker.EndUpdate();groups.EndUpdate();binding=previous; }
    }

    internal void RefreshLayout(ProductionReports updated)
    {
        data=updated;
        BindPdoGroups();
        board=data.Sheets.ElementAtOrDefault(data.Plan.Edits?.ActiveSheet??0)??data.Sheets.FirstOrDefault();
        bar=data.Tubes.ElementAtOrDefault((bar?.Number??1)-1);
        ShowPage(page,page==Page.Sheets?data.Plan.Edits?.ActiveParts.FirstOrDefault():null);
    }

    private void ResizeReport()
    {
        bool small=Width<this.Dp(970),tiny=Width<this.Dp(710);
        int pad=this.Dp(tiny ? 5:10);
        root.Padding=new Padding(pad,0,pad,0);
        bool pdo=page==Page.Pdo,shortView=Height<this.Dp(335);
        bool separate = page == Page.List && (Width < this.Dp(970) || material != null || operation != null);
        int noteHeight = separate ? this.Dp(24) : 0;
        header.RowStyles[1].Height = noteHeight;
        sectionSummary.Visible = separate;
        sectionSummary.Font = this.UiFont(Small);
        sectionSummary.Margin = new Padding(pad,0,0,0);
        bool compact=pdo && pdoGroups.Length>0 && Width<this.Dp(760);
        bool chooseGroup=compact && pdoGroups.Length>1;
        // With several columns at their minimum WinForms can leave a few
        // extra pixels and show a redundant horizontal scrollbar.
        bool fitColumns=Width<this.Dp(550);
        if (pdo && (binding || fitColumns!=compactColumns))
        {
            compactColumns=fitColumns;
            foreach (DataGridViewColumn column in grid.Columns)
                if (column.Tag is int weight)
                    column.FillWeight=fitColumns ? column.MinimumWidth : weight;
        }
        int barHeight=this.Dp(shortView?40:54);
        root.RowStyles[0].Height=barHeight+noteHeight;
        header.RowStyles[2].Height=chooseGroup ? barHeight : 0;
        toolbar.Visible=!chooseGroup;
        groupField.Visible=chooseGroup;
        groupField.Margin=new Padding(0,(barHeight-this.Dp(34))/2,0,(barHeight-this.Dp(34))/2);
        groupPicker.Font=this.UiFont(Body);
        if (pdo && pdoGroups.Length>0)
            heading.Text=compact ? groupPicker.Text : "Потребность на изделие     /     "+groups.SelectedItem;
        root.RowStyles[2].Height=this.Dp(shortView?31:39);
        int max=this.Dp(page is Page.Sheets or Page.Tubes ? 650 : 355);
        double ratio=page==Page.List || pdo ? .28 : .46;
        left.Visible=!compact;
        root.ColumnStyles[0].Width=compact ? 0 : pdo && pdoGroups.Length==0 ? Math.Max(0,Width-2*pad) :
            Math.Max(this.Dp(tiny?175:220),Math.Min(max,(int)(Width*ratio)));
        grid.Margin=compact ? Padding.Empty : new Padding(pad,0,0,0);
        groups.ItemHeight=this.Dp(56);
        side.Padding=new Padding(pad,0,pad,pad);
        side.RowStyles[0].Height=this.Dp(shortView ? 40 : tiny ? 86 : 70);
        identity.ColumnStyles[0].Width=this.Dp(tiny?30:42);
        identity.RowStyles[0].Height=shortView ? 0 : this.Dp(tiny ? 40 : 24);
        position.TextAlign=shortView?ContentAlignment.MiddleLeft:ContentAlignment.TopLeft;
        side.RowStyles[1].Height=picker.Items.Count!=0?this.Dp(40):0;
        side.RowStyles[3].Height=shortView?0:this.Dp(Height<this.Dp(380)?58:82);
        navigation.GetControlFromPosition(1,0).Margin=new Padding(this.Dp(2),this.Dp(4),this.Dp(2),this.Dp(4));
        side.RowStyles[4].Height=this.Dp(39);
        position.Font=this.UiFont(small?Small:Strong);
        locate.Font=picker.Font=this.UiFont(small?Small:Body);
        before.Size=after.Size=new Size(this.Dp(34),this.Dp(34));
        locate.Margin=new Padding(0,this.Dp(5),0,0);
        var cells=grid.DefaultCellStyle;
        cells.Padding=grid.ColumnHeadersDefaultCellStyle.Padding=new Padding(this.Dp(5),this.Dp(6),this.Dp(5),this.Dp(6));
        cells.Font=this.UiFont(small?Small:Body);
        grid.DefaultCellStyle=cells;
        grid.ColumnHeadersDefaultCellStyle.Font=this.UiFont(small?Small:Strong);
        bool narrow=Width<this.Dp(560);
        list.Icon=narrow?Symbol.None:Symbol.List;
        tubes.Icon=narrow?Symbol.None:Symbol.Pipe;
        sheets.Icon=narrow?Symbol.None:Symbol.Sheets;
        edit.Icon=tiny?Symbol.None:Symbol.Pen;
        list.Text=tiny?"Ведомость":$"Ведомость  {numbers.Count}";
        sheets.Text=(small?"Листы":"Раскрой листов")+"  "+data.Sheets.Count;
        tubes.Text=(small ? data.Plan.BarsTitle : data.Plan.HasBeams ? "Раскрой хлыстов" : "Раскрой труб")+"  "+data.Tubes.Count;
        edit.Text=board==null ? tiny?"Формат…":"Габариты листа…" : tiny?"Правка…":"Редактор раскроя…";
        foreach (var b in new[]{list,sheets,tubes,edit,sections,reset,formatWarning})
        {
            b.Font=this.UiFont(tiny?Small:Body);
            b.Margin=new Padding(0,0,this.Dp(3),0);
            b.Size=b.GetPreferredSize(Size.Empty);
        }
        heading.Margin=new Padding(pdo ? 0:pad,0,0,0);
        heading.TextAlign=pdo?ContentAlignment.MiddleLeft:ContentAlignment.MiddleRight;
        heading.Font=this.UiFont(pdo?Strong:Small);
        heading.ForeColor=pdo?Ink:Muted;
        meta.Font=this.UiFont(small?Small:Body);
        heading.Visible=pdo || !tiny && (!separate || material != null || operation != null);
    }

    private static string Kg(double? value)=>value?.ToString("0.00",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))??"н/д";
    private static string Num(double? value)=>value.HasValue?ProductMaterial.Mm(value.Value):"н/д";
    private static string Weight(double? kg,int unknown) => unknown==0 ? $"Масса заготовок {Kg(kg)} кг" :
        (kg.HasValue ? $"Известная масса {Kg(kg)} кг · " : "")+$"без массы {unknown} шт.";
    private static string Summary(RequirementGroup group)
    {
        if (group.Supply) return group.SupplySummary;
        string unit=group.Unit;
        if (unit is "лист" or "хлыст" && group.Quantity is double q)
        {
            int n=(int)q%100;
            bool many=n>=11 && n<=14 || n%10==0 || n%10>=5;
            unit+=many?"ов":n%10==1?"":"а";
        }
        string qty=MaterialAmount.Number(group.Quantity,unit)+" "+unit;
        if (group.ShortTitle!=null) return qty;
        if (group.Missed>0 && !group.Rows.Any(r=>r.Quantity.HasValue)) qty="Вне раскроя";
        return qty+" · "+Kg(group.Mass)+" кг"+(group.Missed>0?" *":"");
    }

    private static (Symbol Icon,Color Color) GroupIcon(string title)=>title switch
    {
        "Листовой прокат"=>(Symbol.Sheets,Blue),
        "Трубы" or "Фасонный прокат"=>(Symbol.Pipe,Tube),
        "Круг"=>(Symbol.Round,Violet),
        "Стандартные изделия"=>(Symbol.Bolt,Warning),
        "Прочие изделия"=>(Symbol.Assembly,Positive),
        _=>(Symbol.Layers,Muted)
    };

    private void DrawGroup(object sender,DrawItemEventArgs e)
    {
        if (e.Index<0 || e.Index>=pdoGroups.Length) return;
        bool active=(e.State&DrawItemState.Selected)!=0;
        var b=e.Bounds;
        using var fill=new SolidBrush(active?SelectedRow:Surface);
        e.Graphics.FillRectangle(fill,b);
        int x=this.Dp(10),icon=this.Dp(21);
        var (symbol,color)=GroupIcon(pdoGroups[e.Index].Title);
        bool contrast=active && SystemInformation.HighContrast;
        WorkshopIcons.Draw(e.Graphics,symbol,new Rectangle(b.X+x,b.Y+(b.Height-icon)/2,icon,icon),contrast?SelectedInk:color);
        var area=new Rectangle(b.X+2*x+icon,b.Y+this.Dp(5),b.Width-x*3-icon,b.Height/2-this.Dp(4));
        var flags=TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
        var group=pdoGroups[e.Index];
        string title=group.ShortTitle ?? group.Title;
        TextRenderer.DrawText(e.Graphics,title,this.UiFont(b.Width<this.Dp(230)?Small:Strong),area,contrast?SelectedInk:active?Blue:Ink,flags);
        area.Offset(0,b.Height/2-this.Dp(3));
        TextRenderer.DrawText(e.Graphics,sectionTotals[e.Index],this.UiFont(Small),area,contrast?SelectedInk:Muted,flags);
        if (active)
        {
            using var ink=new SolidBrush(Blue);
            e.Graphics.FillRectangle(ink,b.Left,b.Top,this.Dp(3),b.Height);
        }
        e.DrawFocusRectangle();
    }

    private void PaintSymbol(object sender,DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex<0) return;
        string name=grid.Columns[e.ColumnIndex].Name;
        Rectangle b=e.CellBounds;
        if (e.RowIndex<0)
        {
            if (page!=Page.List || name!="material" && name!="operation") return;
            e.Paint(e.ClipBounds,e.PaintParts);
            bool active=(name=="material"?material:operation)!=null;
            int size=this.Dp(15);
            WorkshopIcons.Draw(e.Graphics,Symbol.Filter,new Rectangle(b.Right-size-this.Dp(6),b.Top+(b.Height-size)/2,size,size),
                active?SystemInformation.HighContrast?SelectedInk:Blue:Muted);
            e.Handled=true;
            return;
        }
        var kind=grid.Rows[e.RowIndex].Tag switch
        {
            BlankReportRow line when name=="detail" => line.Kind,
            Requirement supply when name=="name" => supply.Kind,
            _ => BlankKind.Unknown
        };
        if (kind==BlankKind.Unknown) return;
        e.Paint(e.ClipBounds,e.PaintParts);
        int d=this.Dp(24);
        bool selected=(e.State&DataGridViewElementStates.Selected)!=0;
        BlankIcons.Draw(e.Graphics,kind,new Rectangle(b.Left+this.Dp(5),b.Top+(b.Height-d)/2,d,d),
            selected?e.CellStyle.SelectionBackColor:e.CellStyle.BackColor,selected);
        e.Handled=true;
    }

    private void Column(string name,string label,int width,int minimum,bool numeric=false)
    {
        var column=new DataGridViewTextBoxColumn { Name=name,HeaderText=label,FillWeight=width,
            MinimumWidth=this.Dp(minimum),SortMode=DataGridViewColumnSortMode.NotSortable };
        if (numeric)
        {
            column.DefaultCellStyle.Alignment=column.HeaderCell.Style.Alignment=DataGridViewContentAlignment.MiddleRight;
            column.DefaultCellStyle.WrapMode=DataGridViewTriState.False;
        }
        column.DefaultCellStyle.Padding=new Padding(this.Dp(6),this.Dp(5),this.Dp(6),this.Dp(5));
        if (name=="detail")
        {
            column.DefaultCellStyle.Padding=new Padding(this.Dp(34),this.Dp(5),this.Dp(3),this.Dp(5));
            column.DefaultCellStyle.SelectionForeColor=SystemInformation.HighContrast?SelectedInk:Blue;
        }
        if (page==Page.Pdo) column.Tag=width;
        grid.Columns.Add(column);
    }

    private void Add(object tag,params string[] fields)
    {
        var row=grid.Rows[grid.Rows.Add(fields)];
        row.Tag=tag;
        row.MinimumHeight=this.Dp(38);
        foreach (DataGridViewCell cell in row.Cells) cell.ToolTipText=(string)cell.Value;
        if (tag is BlankReportRow blank)
        {
            var cell=row.Cells["detail"];
            cell.ToolTipText=BlankIcons.Caption(blank.Kind)+Environment.NewLine+blank.Detail;
            var info=blank.Information(data.Plan);
            if (info.Length!=0)
            {
                cell.ToolTipText+=Environment.NewLine+info;
                if (grid.Columns.Contains("mass")) row.Cells["mass"].ToolTipText=info;
                if (grid.Columns.Contains("length")) row.Cells["length"].ToolTipText=info;
            }
            cell.AccessibilityObject.Name=BlankIcons.Caption(blank.Kind)+" · "+blank.Detail;
        }
    }

    private void ShowPage(Page next,int? desired=null)
    {
        binding=true;
        grid.SuspendLayout();
        root.SuspendLayout();
        try
        {
            page=next;
            bool pdo=page==Page.Pdo,blanks=page==Page.List;
            if (!pdo) blankPage=page;
            bool noSections=pdo && pdoGroups.Length==0;
            emptyPdo.Visible=noSections;
            grid.Visible=!noSections;
            groups.Visible=pdo && !noSections;
            side.Visible=!pdo;
            edit.Visible=page==Page.Sheets;
            sections.Visible=blanks;
            list.Visible=tubes.Visible=sheets.Visible=!pdo;
            list.CurrentTab=blanks;
            sheets.CurrentTab=page==Page.Sheets;
            tubes.CurrentTab=page==Page.Tubes;
            reset.Visible=blanks && (operation!=null || material!=null);
            formatWarning.Visible=page!=Page.Tubes && data.Plan.FormatWarnings.Any();
            // Measure wrapped rows once per page, after the last insertion. Measuring
            // only visible rows lets WinForms scroll past the target on a long jump.
            grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
            grid.Rows.Clear();
            grid.Columns.Clear();
            if (noSections)
            {
                heading.Text="Потребность на изделие";
                summary.Text="";
            }
            else if (pdo) ShowSection(pdoGroups[groups.SelectedIndex]);
            else if (blanks) ShowBlanks();
            else ShowPlacements();
            grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
            if (grid.Rows.Count>0)
            {
                int row=desired??0;
                if (blanks && current!=null)
                    row=grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r=>r.Tag==current)?.Index??0;
                grid.CurrentCell=grid[blanks?1:0,Math.Min(row,grid.Rows.Count-1)];
            }
            if (pdo) tips.SetToolTip(groupPicker,groupPicker.Text);
            if (data.Plan.MissingModels>0)
                summary.Text=StockPlan.Incomplete(data.Plan.MissingModels)+" · "+summary.Text;
            tips.SetToolTip(summary,summary.Text);
            ResizeReport();
            tips.SetToolTip(heading,pdo && pdoGroups.Length==1 ? groupPicker.Text : heading.Text);
        }
        finally { root.ResumeLayout();grid.ResumeLayout();binding=false; }
        RevealSelection();
        ShowCurrent();
    }

    private void RevealSelection()
    {
        if (IsDisposed || !grid.Visible || grid.CurrentRow is not { Visible:true } row ||
            grid.Height<=grid.ColumnHeadersHeight || row.Frozen) return;
        var bounds=grid.GetRowDisplayRectangle(row.Index,false);
        if (row.Displayed && bounds.Bottom<=grid.ClientSize.Height) return;
        int first=row.Index,room=(grid.Height-grid.ColumnHeadersHeight)/2;
        while (first>0 && (room-=grid.Rows[first-1].Height)>0) first--;
        grid.FirstDisplayedScrollingRowIndex=first;
    }

    private void ShowBlanks()
    {
        var selected=settings.Sections;
        heading.Text=selected.AllStock?"Все заготовки":"Только металл";
        if (selected.Standard && selected.Other && selected.Materials) heading.Text+=" · с комплектующими";
        else if (selected.HasSupplies)
        {
            var names=new List<string>();
            if (selected.Standard) names.Add("стандартные");
            if (selected.Other) names.Add("прочие");
            if (selected.Materials) names.Add("материалы");
            heading.Text+=" · "+string.Join(", ",names);
        }
        sectionSummary.Text=heading.Text;
        sectionSummary.AccessibleName="Разделы ведомости · " + heading.Text;
        Column("number","№",4,44,true);
        Column("detail","Деталь",24,171);
        Column("qty","Кол-во,\nшт.",7,67,true);
        Column("material","Материал",26,164);
        Column("mass","Масса,\nкг/шт.",10,78,true);
        Column("length","Длина,\nмм/шт.",10,82,true);
        Column("operation","Вид обработки",18,125);
        void Mark(string key,string? selection)
        {
            var col=grid.Columns[key];
            col.ToolTipText=selection??"Фильтр · нажмите заголовок или Alt + ↓";
            col.HeaderCell.Style.Padding=new Padding(this.Dp(5),this.Dp(6),this.Dp(25),this.Dp(6));
            if (selection==null) return;
            col.HeaderCell.Style.BackColor=col.HeaderCell.Style.SelectionBackColor=SelectedRow;
            col.HeaderCell.Style.ForeColor=col.HeaderCell.Style.SelectionForeColor=SelectedInk;
        }
        Mark("material",material);
        Mark("operation",operation);
        var rows=data.Blanks.Where(numbers.ContainsKey).Where(Matches).ToList();
        foreach (var r in rows)
            Add(r,numbers[r].ToString(),r.Detail,r.Quantity.ToString(),r.Material==""?"н/д":r.Material,
                Kg(r.MassKg),r.Linear?Num(r.LengthMm):"—",r.Operation);
        var total=ProductionReports.Total(rows);
        summary.Text=$"Позиций {rows.Count} · {rows.Sum(r=>r.Quantity)} шт.    "+Weight(total.Kg,total.Unknown);
        if (material!=null || operation!=null)
            heading.Text=string.Join(" · ",new[]{operation,material}.Where(t=>t!=null));
    }

    private bool Matches(BlankReportRow r)=>(material==null || material==r.Material) &&
        (operation==null || operation==r.Operation);

    private void ShowFilter(int index)
    {
        if (page!=Page.List || index<0) return;
        string key=grid.Columns[index].Name;
        if (key!="material" && key!="operation") return;
        bool stock=key=="material";
        string? value=stock?material:operation;
        if (filter.Visible) filter.Close();
        while (filter.Items.Count>0) filter.Items[0].Dispose();
        void Option(string? option)
        {
            var item=new ToolStripMenuItem(option==null ? stock ? "Все материалы" : "Все виды обработки" :
                option==""?"н/д":option.Replace("&","&&")){Checked=option==value};
            item.Click+=(_,_)=>{if (stock) material=option;else operation=option;ShowPage(Page.List);};
            filter.Items.Add(item);
        }
        Option(null);
        filter.Items.Add(new ToolStripSeparator());
        foreach (var item in data.Blanks.Where(numbers.ContainsKey).Select(b=>stock?b.Material:b.Operation).Distinct().OrderBy(x=>x)) Option(item);
        var rect=grid.GetCellDisplayRectangle(index,-1,true);
        filter.Show(grid,rect.Left,rect.Bottom);
    }

    private void ShowSection(RequirementGroup group)
    {
        if (group.Supply)
        {
            Column("name","Наименование",64,186);
            Column("quantity","Потребность",18,104,true);
            Column("unit","Ед.",12,55);
            foreach (var (r,_) in group.SupplyLines)
            {
                Add(r,(r.Code.Length>0?r.Code+" - ":"")+r.SupplyName,MaterialAmount.Number(r.Quantity,r.Unit),r.Unit);
                var cell=grid.Rows[grid.Rows.Count-1].Cells[0];
                if (r.Kind!=BlankKind.Unknown)
                {
                    cell.Style.Padding=new Padding(this.Dp(34),this.Dp(5),this.Dp(3),this.Dp(5));
                    cell.ToolTipText=BlankIcons.Caption(r.Kind)+Environment.NewLine+cell.ToolTipText;
                    cell.AccessibilityObject.Name=BlankIcons.Caption(r.Kind)+" · "+cell.Value;
                }
                if (r.SupplyNote!="") cell.ToolTipText+=Environment.NewLine+r.SupplyNote;
            }
        }
        else if (group.ShortTitle!=null)
        {
            Column("stock","Позиция и материал",43,145);
            Column("qty","Кол-во, "+group.Unit,14,82,true);
            Column("info","Сведения",43,144);
            foreach (var r in group.Rows)
                Add(r,r.Name,MaterialAmount.Number(r.Quantity,group.Unit),r.Information);
        }
        else
        {
            Column("stock","Материал и стандарт",47,122);
            Column("format","Формат или длина, мм",22,87);
            Column("qty",group.Unit=="лист"?"Листы, шт.":group.Unit=="хлыст"?"Хлысты, шт.":"Нужно, "+group.Unit,14,70,true);
            Column("mass","Масса заготовок, кг",17,94,true);
            foreach (var r in group.Rows)
            {
                Add(r,r.Name,r.Unplaced==0?r.Format:$"Вне раскроя {r.Unplaced} шт.",Num(r.Quantity),Kg(r.Mass));
                if (r.Information!="")
                    foreach (DataGridViewCell cell in grid.Rows[grid.Rows.Count-1].Cells)
                        cell.ToolTipText+=Environment.NewLine+r.Information;
            }
        }
        summary.Text=$"Листов {data.Plan.Sheets} · хлыстов {data.Plan.Bars} · "+Weight(data.KnownMass,data.Unknown)+
            (data.Plan.Missed>0?$" · * вне раскроя {data.Plan.Missed} шт.":"");
    }

    private ReportLayout? Active => page==Page.Tubes ? bar : board;

    private void ShowPlacements()
    {
        var layout=Active;
        bool sheet=page==Page.Sheets;
        SetPicker(sheet?data.Sheets:data.Tubes,layout);
        heading.Text=sheet ? $"Край 5 мм · зазор {Num(data.Plan.Gap)} мм" : $"Пропил {Num(data.Plan.Kerf)} мм";
        Column("number","№",7,42,true);
        Column("detail","Деталь",39,152);
        Column("size",sheet?"Габариты, мм":"Длина, мм",21,111,true);
        Column("coords",sheet?"X / Y, мм":"Начало / конец, мм",22,121,true);
        if (sheet) Column("angle","Угол",10,64,true);
        if (layout==null)
        {
            summary.Text=sheet?"Нет размещённых листовых заготовок. Проверьте габариты листа.":"На хлыстах нет заготовок.";
            return;
        }
        double start=0;
        for (int k=0;k<layout.Items.Length;k++)
        {
            var item=layout.Items[k];
            var r=data.Lines[item];
            string n=(k+1).ToString();
            if (layout.Board is { } stock)
            {
                var part=stock.Parts[k];
                Add(r,n,r.Detail,Num(part.Shape.W)+" × "+Num(part.Shape.H),
                    Num(part.X+StockPlan.Edge)+" / "+Num(part.Y+StockPlan.Edge),Num(part.Shape.Angle)+"°");
            }
            else
            {
                double length=item.Millimeters!.Value;
                Add(r,n,r.Detail,Num(length),Num(start)+" / "+Num(start+length));
                start+=length+data.Plan.Kerf;
            }
        }
        summary.Text=layout.Label+" · "+layout.Items.Length+" шт. · "+layout.Group.Material;
    }

    private void SetPicker(List<ReportLayout> layouts,ReportLayout? selected)
    {
        picker.BeginUpdate();
        try
        {
            picker.Items.Clear();
            picker.Items.AddRange(layouts.Cast<object>().ToArray());
            if (selected!=null) picker.SelectedItem=selected;
        }
        finally {picker.EndUpdate();}
        navigation.Visible=layouts.Count>0;
        side.RowStyles[1].Height=layouts.Count>0?this.Dp(40):0;
        CommandButton.UpdateArrows(before,after,picker.SelectedIndex,picker.Items.Count);
    }

    private void ShowCurrent()
    {
        if (page==Page.Pdo) return;
        bool blanks=page==Page.List;
        var line=grid.CurrentRow?.Tag as BlankReportRow;
        bool choice=CanChooseStock(line);
        locate.Icon=choice ? Symbol.None : blanks ? Symbol.Arrow : Symbol.Back;
        locate.Text=choice ? "Выбрать заготовку…" : blanks ? "В раскрой" : "К ведомости";
        locate.Enabled=choice || !blanks || line!=null && data.Locations[line].Count!=0;
        if (blanks)
        {
            current=line;
            var layouts=line==null ? new List<ReportLayout>() : data.Locations[line];
            binding=true;
            try { SetPicker(layouts,layouts.FirstOrDefault(l=>l==board || l==bar)??layouts.FirstOrDefault()); }
            finally { binding=false; }
        }
        PaintSelection(line);
    }

    internal ComponentRow? SelectedPart => (grid.CurrentRow?.Tag as BlankReportRow)?.Sources.FirstOrDefault()?.Row;

    private void PaintSelection(BlankReportRow? line)
    {
        var layout=picker.SelectedItem as ReportLayout;
        selectedKind=line?.Kind??BlankKind.Unknown;
        type.Text=line==null ? "" : BlankIcons.Caption(selectedKind);
        badge.AccessibleName=type.Text;
        tips.SetToolTip(badge,type.Text);
        tips.SetToolTip(type,type.Text);
        badge.Invalidate();
        position.Text=line?.Detail??(page==Page.List?"Нет заготовок":"Нет размещений");
        bool blanks=page==Page.List;
        var selected=layout==null ? Array.Empty<int>() : Enumerable.Range(0,layout.Items.Length)
            .Where(i=>blanks ? data.Lines[layout.Items[i]]==line : i==grid.CurrentRow?.Index).ToArray();
        drawing.Set(layout,data.Plan.Kerf,selected);
        drawing.Visible=layout!=null;
        empty.Visible=layout==null;
        empty.Text=line==null ? (blanks && numbers.Count==0 ? BlankSections.EmptyHint(data.Blanks.Count>0) : "Нет данных") :
            line.Kind==BlankKind.Billet?"Готовая заготовка · раскрой не требуется":
            line.Kind==BlankKind.RoundBar?"Круг · токарная обработка":
            line.Kind is BlankKind.Print3D or BlankKind.SealProfile or BlankKind.ReadyPart ? line.Information(data.Plan) :
            line.Sources.FirstOrDefault()?.InPurchase==true ? "Уточните поставку узла" : "Вне раскроя";
        if (line!=null && layout==null)
        {
            var problem=data.Plan.Notes.FirstOrDefault(n=>n.Omitted && line.Sources.Contains(n.Item)).Note;
            if (!string.IsNullOrEmpty(problem)) empty.Text+=Environment.NewLine+problem;
            else if (line.Kind==BlankKind.Unknown) empty.Text=line.Sources[0].StockReason;
        }
        tips.SetToolTip(empty,empty.Text);
        string size=layout==null?"":layout.Bar is { } stock ? $"{stock.Length} мм · остаток {Num((double)stock.Remaining)} мм" :
            layout.Group.Format+" мм";
        meta.Text=line==null?"":(size!=""?size+Environment.NewLine:"")+(blanks ?
            $"{line.Quantity} шт. × {Kg(line.MassKg)} кг"+Environment.NewLine+"Всего   "+Kg(line.Quantity*line.MassKg)+" кг" :
            layout?.Board!=null ? layout.Group.Material : line.Material);
        string info=line?.Information(data.Plan) ?? "";
        if (blanks && line!=null && !line.MassKg.HasValue)
            meta.Text=$"Количество   {line.Quantity} шт." + (line.LengthMm.HasValue ?
                Environment.NewLine+"Длина   "+Num(line.LengthMm)+" мм/шт." : Environment.NewLine+"Масса не рассчитана");
        if (line?.Sources.Any(i=>i.Row.DensityIssue.Length>0)==true) meta.Text="Сверьте плотность материала";
        tips.SetToolTip(meta,info.Length==0 ? meta.Text : info);
        tips.SetToolTip(position,type.Text+Environment.NewLine+position.Text+Environment.NewLine+meta.Text+
            (info.Length>0 ? Environment.NewLine+info : ""));
    }

    private void PickLayout()
    {
        CommandButton.UpdateArrows(before,after,picker.SelectedIndex,picker.Items.Count);
        if (picker.SelectedItem is not ReportLayout layout) return;
        if (layout.Bar==null) board=layout;else bar=layout;
        if (page==Page.List)
        {
            PaintSelection(current);
        }
        else ShowPage(page);
    }

    private void SelectCut(int index)
    {
        if (picker.SelectedItem is not ReportLayout layout) return;
        if (page==Page.List) ReturnTo(data.Lines[layout.Items[index]],layout);
        else grid.CurrentCell=grid[1,index];
    }

    private bool CanChooseStock(BlankReportRow? line) =>
        ChooseStock!=null && page==Page.List && line!=null && data.Locations[line].Count==0 &&
        line.Kind!=BlankKind.Print3D && line.Sources.Count==1 && ManualStock.Available(line.Sources[0].Row);

    private void Jump()
    {
        if (CanChooseStock(grid.CurrentRow?.Tag as BlankReportRow)) ChooseStock?.Invoke();
        else if (page==Page.List && picker.SelectedItem is ReportLayout layout)
        {
            if (layout.Bar==null) board=layout;else bar=layout;
            ShowPage(layout.Bar==null?Page.Sheets:Page.Tubes,Array.FindIndex(layout.Items,i=>data.Lines[i]==current));
        }
        else ReturnTo(grid.CurrentRow?.Tag as BlankReportRow,Active);
    }

    private void ReturnTo(BlankReportRow? line,ReportLayout? layout)
    {
        if (layout?.Bar!=null) bar=layout;
        else if (layout!=null) board=layout;
        if (line!=null && !numbers.ContainsKey(line))
        {
            ContentDialog.Warn(this,"Позиция вне ведомости","Откройте «Ведомость → Разделы…» и добавьте остальные детали.");
            return;
        }
        if (line!=null && !Matches(line)) material=operation=null;
        current=line;
        ShowPage(Page.List);
    }
}
