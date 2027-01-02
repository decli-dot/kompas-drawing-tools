using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ExportMaterialGrid : WorkshopGrid
{
    private const int Alias=3,Clear=4;
    private readonly ExportMaterial[] materials;
    private readonly string?[] initial;
    private TextBox? editor;
    private bool hasGrade=true,iges,initialized;
    private readonly HashSet<int> cleared=new();
    internal event Action? Changed;
    internal ExportMaterial? Active => CurrentRow?.Tag as ExportMaterial ?? materials.FirstOrDefault();

    internal ExportMaterialGrid(ExportMaterial[] groups,ExportNaming naming)
    {
        materials=groups;
        initial=groups.Select(g=>g.Current(naming)).ToArray();
        AccessibleName="Сокращения материалов";
        AllowUserToAddRows=AllowUserToDeleteRows=AllowUserToResizeRows=AllowUserToOrderColumns=false;
        AllowUserToResizeColumns=RowHeadersVisible=MultiSelect=ShowCellErrors=ShowRowErrors=false;
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        BackgroundColor=Surface;
        BorderStyle=BorderStyle.None;
        GridColor=Border;
        CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        ColumnHeadersDefaultCellStyle.Font=Small;
        SelectionMode=DataGridViewSelectionMode.CellSelect;
        EditMode=DataGridViewEditMode.EditOnEnter;
        DefaultCellStyle=new DataGridViewCellStyle
        {
            Font=Body,BackColor=Surface,ForeColor=Ink,SelectionBackColor=SelectedRow,SelectionForeColor=SelectedInk,
            Padding=new Padding(4,0,4,0)
        };
        void Add(string name,string title,float weight,bool center=false)
        {
            var col=new DataGridViewTextBoxColumn { Name=name,HeaderText=title,ReadOnly=name!="alias",
                AutoSizeMode=weight>0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
                FillWeight=Math.Max(1,weight),SortMode=DataGridViewColumnSortMode.NotSortable };
            if(center) col.HeaderCell.Style.Alignment=col.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            Columns.Add(col);
        }
        Add("grade","Марка в модели",46);
        Add("dxf","DXF",0,true);
        Add("iges","IGES",0,true);
        Add("alias","В имени файла",54);
        Add("clear","",0,true);
        Columns[0].DefaultCellStyle.Font=Strong;
        Columns[0].DefaultCellStyle.WrapMode=DataGridViewTriState.True;
        Columns[Alias].DefaultCellStyle.BackColor=Input;
        Columns[Clear].DefaultCellStyle.ForeColor=Blue;
        for(int i=0;i<materials.Length;i++)
        {
            var m=materials[i];
            int n=Rows.Add(m.Name,m.Dxf==0 ? "—" : m.Dxf.ToString(),m.Iges==0 ? "—" : m.Iges.ToString(),initial[i] ?? "","");
            Rows[n].Tag=m;
            Rows[n].Cells[0].ToolTipText=m.Name;
            Rows[n].Cells[Clear].ToolTipText="Вернуть исходную марку";
            Rows[n].Cells[Alias].ToolTipText="Сокращение для "+m.Name;
        }
        Fit();
        DpiChangedAfterParent+=(_,_)=>Fit();
        HandleCreated+=(_,_)=>Fit();
        CurrentCellChanged+=(_,_)=>Changed?.Invoke();
        CellValueChanged+=(_,e)=>{ if(e.ColumnIndex==Alias && e.RowIndex>=0) Changed?.Invoke(); };
        EditingControlShowing+=(_,e)=>
        {
            if(editor!=null) editor.TextChanged-=Typed;
            editor=e.Control as TextBox;
            if(editor==null) return;
            editor.AccessibleName="Сокращение для "+Active?.Name;
            editor.TextChanged+=Typed;
        };
        CellEndEdit+=(_,_)=>
        {
            if(editor!=null) editor.TextChanged-=Typed;
            editor=null;
            Changed?.Invoke();
        };
        CellClick+=(_,e)=>
        {
            if(e.RowIndex<0 || e.ColumnIndex<0 || Rows[e.RowIndex].Cells[Alias].ReadOnly) return;
            if(e.ColumnIndex==Clear) ClearAlias(e.RowIndex);
            else if(e.ColumnIndex!=Alias)
            {
                CurrentCell=Rows[e.RowIndex].Cells[Alias];
            }
        };
        CellFormatting+=FormatCell;
        CellPainting+=DrawAlias;
    }

    internal void Fit()
    {
        ColumnHeadersHeight=this.Dp(32);
        Columns[1].Width=Columns[2].Width=this.Dp(55);
        Columns[Clear].Width=this.Dp(32);
        foreach(DataGridViewRow row in Rows) row.MinimumHeight=this.Dp(38);
        SizeContent();
        // WinForms can calculate the fill columns before the first DPI pass.
        PerformLayout();
    }

    private void Typed(object? sender,EventArgs e) => Changed?.Invoke();

    private void ClearAlias(int index)
    {
        EndEdit();
        var cell=Rows[index].Cells[Alias];
        cleared.Add(index);
        cell.Value="";
        CurrentCell=cell;
    }

    internal string ValueAt(int i) =>
        (CurrentCell?.RowIndex==i && CurrentCell.ColumnIndex==Alias && editor!=null
            ? editor.Text : Convert.ToString(Rows[i].Cells[Alias].Value) ?? "").Trim();

    internal IEnumerable<KeyValuePair<string,string>> Changes()
    {
        for(int i=0;i<materials.Length;i++)
        {
            if(Rows[i].Cells[Alias].ReadOnly) continue;
            string value=ValueAt(i);
            if(value!=(initial[i] ?? "") || initial[i]==null && cleared.Contains(i))
                yield return new KeyValuePair<string,string>(materials[i].Key,value);
        }
    }

    internal void SetScope(bool patternHasGrade,bool includeIges)
    {
        if(initialized && hasGrade==patternHasGrade && iges==includeIges) return;
        initialized=true;
        hasGrade=patternHasGrade;
        iges=includeIges;
        for(int i=0;i<materials.Length;i++)
        {
            var cell=Rows[i].Cells[Alias];
            cell.ReadOnly=!hasGrade || !iges && materials[i].Dxf==0;
            cell.Style.BackColor=cell.ReadOnly ? Subtle : Input;
        }
        Columns[2].DefaultCellStyle.ForeColor=iges ? Ink : Disabled;
        Invalidate();
    }

    private void FormatCell(object? sender,DataGridViewCellFormattingEventArgs e)
    {
        if(e.RowIndex<0 || e.ColumnIndex!=Clear) return;
        var cell=Rows[e.RowIndex].Cells[Alias];
        string value=Convert.ToString(cell.Value)?.Trim() ?? "";
        e.Value=!cell.ReadOnly && (value.Length>0 || initial[e.RowIndex]==null && !cleared.Contains(e.RowIndex)) ? "×" : "";
    }

    private void DrawAlias(object? sender,DataGridViewCellPaintingEventArgs e)
    {
        if(e.ColumnIndex!=Alias || e.RowIndex<0) return;
        var cell=Rows[e.RowIndex].Cells[Alias];
        if(cell.IsInEditMode) return;
        // A formatted value would also be passed to the in-place text editor.
        string value=Convert.ToString(cell.Value)?.Trim() ?? "";
        bool empty=cell.ReadOnly || value.Length==0;
        bool mixed=initial[e.RowIndex]==null && !cleared.Contains(e.RowIndex);
        bool invalid=!empty && !ExportNaming.ValidAlias(value);
        string text=!empty ? value : !hasGrade ? "—" : mixed && !cell.ReadOnly ? "Разные значения" : "Без замены";
        var box=Rectangle.Inflate(e.CellBounds,-this.Dp(3),-this.Dp(4));
        if(box.Width<12 || box.Height<12) return;
        var g=e.Graphics;
        var state=g.Save();
        g.SetClip(e.ClipBounds,System.Drawing.Drawing2D.CombineMode.Intersect);
        using var background=new SolidBrush(Surface);
        g.FillRectangle(background,e.CellBounds);
        e.Paint(e.ClipBounds,DataGridViewPaintParts.Border);
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var shape=Rounded(box,this.Dp(5));
        using var fill=new SolidBrush(cell.ReadOnly ? Subtle : Input);
        using var pen=new Pen(invalid ? Error : cell.Selected && Focused ? Blue : cell.ReadOnly ? Border : InputBorder);
        g.FillPath(fill,shape);
        g.DrawPath(pen,shape);
        TextRenderer.DrawText(g,text,this.UiFont(empty ? Small : Body),Rectangle.Inflate(box,-this.Dp(7),0),
            invalid ? Error : empty ? Muted : Ink,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
            TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.PreserveGraphicsClipping);
        g.Restore(state);
        e.Handled=true;
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if(keyData==Keys.Enter && CurrentCell?.ColumnIndex==Alias)
        {
            int index=CurrentCell.RowIndex;
            if(!EndEdit()) return true;
            for(int i=index+1;i<Rows.Count;i++)
            {
                if(Rows[i].Cells[Alias].ReadOnly) continue;
                CurrentCell=Rows[i].Cells[Alias];
                return true;
            }
            FindForm()?.SelectNextControl(this,true,true,true,true);
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }
}
