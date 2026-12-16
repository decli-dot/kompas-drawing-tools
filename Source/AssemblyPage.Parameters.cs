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
    }

    private const ExportOptions AnglesMask=ExportOptions.BendAngles|ExportOptions.RightAngles;
    private static string AngleCaption(ExportOptions flags) =>
        (flags & ExportOptions.BendAngles)==0 ? "Скрыть" :
        (flags & ExportOptions.RightAngles)==0 ? "Кроме 90°" : "Все";

    private static void AddAngleChoices(ToolStripItemCollection items, ExportOptions? current,Action<ExportOptions> apply)
    {
        foreach (var mode in new[]{ExportOptions.None,ExportOptions.BendAngles,AnglesMask})
        {
            var item=new ToolStripMenuItem(AngleCaption(mode)) { Checked=current==mode };
            item.Click+=(_,_)=>apply(mode);
            items.Add(item);
        }
    }

    private void SetAngles(ComponentRow row,ExportOptions mode)
    {
        SetCheck(row,"angles",mode!=ExportOptions.None);
        SetCheck(row,"rightAngles",mode==AnglesMask);
    }

    private enum AngleScope { All, Found, Marked }

    private void ApplyAngles(ExportOptions mode,AngleScope scope)
    {
        if (Busy || composition==null) return;
        table.EndEdit();
        var targets=scope==AngleScope.Marked ? selected.ToArray() :
            scope==AngleScope.Found ? FoundItems().ToArray() : composition.Rows.ToArray();
        foreach (var item in targets.Where(r=>Eligible(r,"angles"))) SetAngles(item,mode);
        SyncChecks("angles");
    }

    private void EditParameter(DataGridViewCell cell)
    {
        if (Busy || cell is not ParameterCell || cell.ReadOnly || cell.OwningRow.Tag is not ComponentNode node) return;
        var key=cell.OwningColumn.Name;
        var item=node.Item;
        if (key!="angles")
        {
            SetCheck(item,key,!Checked(item,key));
            SyncChecks(key,item);
            return;
        }
        var menu=PrepareMenu();
        AddAngleChoices(menu.Items,OptionsFor(item)&AnglesMask,mode=>
        {
            if (Busy || !rowsByItem.ContainsKey(item)) return;
            SetAngles(item,mode);
            SyncChecks("angles",item);
        });
        var rect=table.GetCellDisplayRectangle(cell.ColumnIndex,cell.RowIndex,true);
        menu.Show(table,new Point(rect.Left,rect.Bottom));
    }

    private void PaintParameter(DataGridViewCellPaintingEventArgs e,string key,ComponentRow item)
    {
        var g=e.Graphics;
        var r=e.CellBounds;
        if (key=="angles")
        {
            string label=AngleCaption(OptionsFor(item));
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
        else PaintSwitch(g,r,Checked(item,key),false,table.Enabled);
        if (table.Focused && table.CurrentCellAddress==new Point(e.ColumnIndex,e.RowIndex))
        {
            using var pen=new Pen(Accent);
            g.DrawRectangle(pen,Rectangle.Inflate(r,-1,-1));
        }
    }

    private void PaintSwitch(Graphics g,Rectangle r,bool on,bool mixed,bool enabled)
    {
        int h=Math.Min(r.Height-table.HeaderPixels(4),table.HeaderPixels(18));
        if (h<5) return;
        int w=2*h,pad=Math.Max(2,table.HeaderPixels(3));
        var box=new Rectangle(r.Left+(r.Width-w)/2,r.Top+(r.Height-h)/2,w,h);
        var saved=g.Save();
        try
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Color line=enabled ? (on || mixed ? Accent : Muted) : Disabled;
            using var path=Rounded(box,h/2f);
            using var fill=new SolidBrush(on && !mixed ? line : Blend(Surface,line,.09f));
            using var outline=new Pen(line);
            using var knob=new SolidBrush(on && !mixed ? OnAccent : line);
            g.FillPath(fill,path);
            g.DrawPath(outline,path);
            int d=h-2*pad;
            if (mixed) g.FillRectangle(knob,box.Left+w/4,box.Top+h/2-1,w/2,Math.Max(2,pad));
            else g.FillEllipse(knob,on ? box.Right-pad-d : box.Left+pad,box.Top+pad,d,d);
        }
        finally { g.Restore(saved); }
    }
}
