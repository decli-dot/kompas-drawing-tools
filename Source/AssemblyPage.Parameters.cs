using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    // Keep the boolean binding for old projects. The full cell is the hit target,
    // so the small native checkbox must not toggle the value a second time.
    private sealed class ParameterCell : DataGridViewCheckBoxCell
    {
        public ParameterCell() { }
        protected override void OnContentClick(DataGridViewCellEventArgs e) { }
        protected override void OnContentDoubleClick(DataGridViewCellEventArgs e) { }
        protected override AccessibleObject CreateAccessibilityInstance() => new ParameterAccessibility(this);

        private sealed class ParameterAccessibility : DataGridViewCheckBoxCellAccessibleObject
        {
            private readonly ParameterCell cell;
            internal ParameterAccessibility(ParameterCell cell) : base(cell) => this.cell=cell;
            public override AccessibleStates State
            {
                get
                {
                    // Keyboard focus selects the row. The square independently
                    // indicates whether this position is included in the export.
                    var state=base.State;
                    if (cell.OwningColumn?.Name!="select") return state;
                    return !cell.ReadOnly && cell.Value is true ? state|AccessibleStates.Checked :
                        state&~AccessibleStates.Checked;
                }
            }
            public override string Value
            {
                get => ParameterMode(cell) ?? base.Value;
                set => base.Value=value;
            }
        }
    }

    internal const ExportOptions AnglesMask=ExportOptions.BendAngles|ExportOptions.RightAngles;
    private static bool HasModes(string key) => key is "angles" or "chamferLines";
    private static ExportOptions ModeMask(string key) => key=="angles" ? AnglesMask : ExportOptions.HideChamferLines;

    private static string ModeCaption(string key,ExportOptions flags) => key=="chamferLines"
        ? flags.HasFlag(ExportOptions.HideChamferLines) ? "Скрыть" : "Тонкие линии"
        : (flags & ExportOptions.BendAngles)==0 ? "Выключено" :
          (flags & ExportOptions.RightAngles)==0 ? "Кроме 90°" : "Все";

    internal static string? ParameterMode(DataGridViewCell cell)
    {
        if (cell is not ParameterCell || cell.OwningRow==null || cell.OwningColumn==null ||
            !HasModes(cell.OwningColumn.Name)) return null;
        if (cell.ReadOnly) return "";
        string key=cell.OwningColumn.Name;
        var flags=SetAnnotation(ExportOptions.None,OptionFlags[key],cell.Value is true);
        if (key=="angles" && cell.OwningRow.Cells["rightAngles"].Value is true)
            flags|=ExportOptions.RightAngles;
        return ModeCaption(key,flags);
    }

    private static void AddModeChoices(ToolStripItemCollection items,string key,ExportOptions? current,Action<ExportOptions> apply)
    {
        var choices=key=="chamferLines"
            ? new[]{ExportOptions.HideChamferLines,ExportOptions.None}
            : new[]{ExportOptions.None,ExportOptions.BendAngles,AnglesMask};
        foreach (var mode in choices)
        {
            var item=new ToolStripMenuItem(ModeCaption(key,mode)) { Checked=current==mode };
            item.Click+=(_,_)=>apply(mode);
            items.Add(item);
        }
    }

    private void SetMode(ComponentRow row,string key,ExportOptions flags)
    {
        SetCheck(row,key,EnabledFor(flags,OptionFlags[key]));
        if (key=="angles") SetCheck(row,"rightAngles",flags.HasFlag(ExportOptions.RightAngles));
    }

    private enum ModeScope { All, Found, Marked }

    private void ApplyMode(string key,ExportOptions mode,ModeScope scope)
    {
        if (Busy || composition==null) return;
        table.EndEdit();
        var targets=scope==ModeScope.Marked ? selected.ToArray() :
            scope==ModeScope.Found ? FoundItems().ToArray() : composition.Rows.ToArray();
        foreach (var item in targets.Where(r=>Eligible(r,key))) SetMode(item,key,mode);
        SyncChecks(key);
    }

    internal void UpdateChamferLines(ComponentRow item,bool present)
    {
        const string key="chamferLines";
        if (!item.Sheet || item.Kind!=ComponentKind.Part || item.FromSolid || item.RolledShell) return;
        bool before=Eligible(item,key);
        item.ProjectedChamfers=present;
        bool available=Eligible(item,key);
        if (available==before) return;
        if (!available && optionsByItem.TryGetValue(item,out var flags))
            optionsByItem[item]=flags & ~ExportOptions.HideChamferLines;
        preview.RefreshSheetLayers(item);
        bool previous=filling;
        filling=true;
        try
        {
            foreach (var row in Occurrences(item))
            {
                var cell=row.Cells[key];
                cell.ReadOnly=!available;
                cell.Value=available && Checked(item,key);
                cell.ToolTipText=available ? (string)table.Columns[key].Tag : "На развёртке нет внутренних линий фасок";
                table.InvalidateCell(cell);
            }
        }
        finally { filling=previous; }
        UpdateCheckHeaders();
        if (EditingParameters) ShowApplicableColumns();
    }

    private void EditParameter(DataGridViewCell cell)
    {
        if (Busy || cell is not ParameterCell || cell.ReadOnly || cell.OwningRow.Tag is not ComponentNode node) return;
        var key=cell.OwningColumn.Name;
        var item=node.Item;
        if (!HasModes(key))
        {
            SetCheck(item,key,!Checked(item,key));
            SyncChecks(key,item);
            return;
        }
        var menu=PrepareMenu();
        AddModeChoices(menu.Items,key,OptionsFor(item)&ModeMask(key),mode=>
        {
            if (Busy || !rowsByItem.ContainsKey(item) || !Eligible(item,key)) return;
            SetMode(item,key,mode);
            SyncChecks(key,item);
        });
        var rect=table.GetCellDisplayRectangle(cell.ColumnIndex,cell.RowIndex,true);
        menu.Show(table,new Point(rect.Left,rect.Bottom));
    }

    private void PaintParameter(DataGridViewCellPaintingEventArgs e,string key,ComponentRow item)
    {
        var g=e.Graphics;
        var r=e.CellBounds;
        bool highlighted=(e.State&DataGridViewElementStates.Selected)!=0 &&
            e.CellStyle.SelectionBackColor.ToArgb()==SystemColors.Highlight.ToArgb();
        Color? contrast=highlighted ? SystemColors.HighlightText :
            SystemInformation.HighContrast ? SystemColors.WindowText : (Color?)null;
        if (HasModes(key))
        {
            string label=ModeCaption(key,OptionsFor(item));
            int h=Math.Min(r.Height-table.HeaderPixels(4),table.HeaderPixels(25));
            var area=new Rectangle(r.Left+table.HeaderPixels(5),r.Y+(r.Height-h)/2,r.Width-table.HeaderPixels(10),h);
            using var shape=Rounded(area,table.HeaderPixels(5));
            using var fill=new SolidBrush(Checked(item,key) ? Blend(Surface,Accent,.19f) : Surface);
            using var border=new Pen(Checked(item,key) ? Accent : InputBorder);
            g.FillPath(fill,shape);
            g.DrawPath(border,shape);
            TextRenderer.DrawText(g,label+"  ▾",this.UiFont(Small),area,Ink,TextFormatFlags.VerticalCenter |
                TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        else if (key=="select") ChoiceMarks.Square(g, r, table.HeaderPixels(16), Checked(item,key),
            enabled:table.Enabled,ink:contrast);
        else PaintSwitch(g,r,Checked(item,key),false,table.Enabled);
        if (table.Focused && table.CurrentCellAddress==new Point(e.ColumnIndex,e.RowIndex))
        {
            using var pen=new Pen(contrast ?? Accent);
            g.DrawRectangle(pen,Rectangle.Inflate(r,-1,-1));
        }
    }

    private void PaintSwitch(Graphics g,Rectangle r,bool on,bool mixed,bool enabled) =>
        ChoiceMarks.Switch(g, r, table.HeaderPixels(18), on, mixed, enabled);
}
