using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ReportGrid : WorkshopGrid
{
    internal event Action? OpenRequested;
    private bool OpenRow(Keys key)
    {
        if(OpenRequested==null || key is not (Keys.Enter or Keys.Space)) return false;
        OpenRequested();
        return true;
    }

    // Enter is a dialog key, Space is normally handled by DataGridView.
    protected override bool ProcessDialogKey(Keys keyData) => OpenRow(keyData) || base.ProcessDialogKey(keyData);
    protected override bool ProcessDataGridViewKey(KeyEventArgs e) => OpenRow(e.KeyData) || base.ProcessDataGridViewKey(e);

    internal ReportGrid(string name)
    {
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        AccessibleName=name;
        ReadOnly=true;
        AllowUserToAddRows=AllowUserToDeleteRows=AllowUserToResizeRows=RowHeadersVisible=MultiSelect=false;
        BackgroundColor=Surface;
        BorderStyle=BorderStyle.None;
        GridColor=Border;
        CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        DefaultCellStyle=new DataGridViewCellStyle
        {
            BackColor=Surface,ForeColor=Ink,SelectionBackColor=SelectedRow,SelectionForeColor=SelectedInk,
            WrapMode=DataGridViewTriState.True
        };
        AlternatingRowsDefaultCellStyle.BackColor=Subtle;
        AlternatingRowsDefaultCellStyle.ForeColor=Ink;
        Font=Body;
        SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;
    }

    internal void Spacing(int horizontal,int vertical)
    {
        // WinForms can return a merged copy of DefaultCellStyle.
        var cells=DefaultCellStyle;
        var headers=ColumnHeadersDefaultCellStyle;
        cells.Padding=headers.Padding=new Padding(this.Dp(horizontal),this.Dp(vertical),this.Dp(horizontal),this.Dp(vertical));
        cells.Font=this.UiFont(Body);
        headers.Font=this.UiFont(Strong);
        DefaultCellStyle=cells;
        ColumnHeadersDefaultCellStyle=headers;
    }

    internal void AddColumn(string label,int width=0)
    {
        Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText=label,Width=this.Dp(width==0 ? 160 : width),
            AutoSizeMode=width==0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            SortMode=DataGridViewColumnSortMode.NotSortable
        });
    }
}

internal sealed class ReportFileList : Panel
{
    private readonly Label heading=Caption("",Strong),counts=Caption("",Small,Muted),
        path=Caption("",Small,Muted),status=Caption("",Small,Muted);
    private string directory="";
    private int measuredWidth;
    private bool resizePending;
    private readonly ToolTip hints=new() { ShowAlways=true };
    private readonly ReportGrid files=new("Список файлов") { ColumnHeadersVisible=false };
    internal event Action<ReportFile>? Preview;
    internal ReportTarget[] Targets { get; private set; }=Array.Empty<ReportTarget>();

    internal ReportFileList()
    {
        Dock=DockStyle.Fill;
        var layout=Grid(1,4);
        Rows(layout,38,42,0,46);
        Controls.Add(layout);
        var top=Grid(2,1);
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(top,151);
        top.Controls.Add(heading,0,0);
        counts.TextAlign=ContentAlignment.MiddleRight;
        top.Controls.Add(counts,1,0);
        layout.Controls.Add(top,0,0);
        path.Padding=new Padding(26,0,0,0);
        path.Paint+=(_,e)=>WorkshopIcons.Draw(e.Graphics,Symbol.Folder,
            new Rectangle(0,(path.Height-path.Dp(19))/2,path.Dp(19),path.Dp(19)),Muted);
        path.SizeChanged+=(_,_)=>FitPath();
        layout.Controls.Add(path,0,1);
        layout.Controls.Add(files,0,2);
        layout.Controls.Add(status,0,3);
        files.ScrollBars=ScrollBars.Vertical;
        files.AddColumn("Формат",34);
        files.AddColumn("Файл");
        files.AddColumn("Предпросмотр",40);
        files.CellPainting+=(_,e)=>
        {
            if(e.RowIndex<0 || e.ColumnIndex is not (0 or 2)) return;
            e.PaintBackground(e.ClipBounds,true);
            var row=files.Rows[e.RowIndex];
            var target=row.Tag as ReportTarget;
            bool selected=(e.State&DataGridViewElementStates.Selected)!=0;
            bool eye=e.ColumnIndex==2;
            var symbol=target==null ? eye ? Symbol.None : Symbol.Folder : eye ? Symbol.Preview : ReportFile.Icon(target.File.Kind);
            int size=this.Dp(eye ? 18 : 22);
            var color=target==null ? Muted : eye ? Blue : target.File.Excel ? Positive : Error;
            WorkshopIcons.Draw(e.Graphics,symbol,new Rectangle(e.CellBounds.X+(e.CellBounds.Width-size)/2,
                e.CellBounds.Y+(e.CellBounds.Height-size)/2,size,size),selected ? SelectedInk :
                SystemInformation.HighContrast ? Ink : color);
            e.Handled=true;
        };
        files.SizeChanged+=(_,_)=>QueueResize();
        files.OpenRequested+=()=>
        {
            // The current cell can be reset by WinForms on the first layout or DPI change.
            if(files.CurrentCell==null) SelectFirstFile();
            Open(files.CurrentCell?.RowIndex ?? -1);
        };
        files.CellClick+=(_,e)=>{ if(e.RowIndex>=0 && e.ColumnIndex==2) Open(e.RowIndex); };
        files.CellDoubleClick+=(_,e)=>{ if(e.RowIndex>=0 && e.ColumnIndex!=2) Open(e.RowIndex); };
        files.CellMouseEnter+=(_,e)=>files.Cursor=e.ColumnIndex==2 && e.RowIndex>=0 &&
            files.Rows[e.RowIndex].Tag!=null ? Cursors.Hand : Cursors.Default;
    }

    private void FitPath()
    {
        if(path.Width<4) return;
        path.Text=ExportDestination.Compact(directory,s=>TextRenderer.MeasureText(s,path.Font).Width+path.Dp(32)<=path.Width);
    }

    private void Open(int index)
    {
        if(index>=0 && index<files.Rows.Count && files.Rows[index].Tag is ReportTarget target)
            Preview?.Invoke(target.File);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing) hints.Dispose();
        base.Dispose(disposing);
    }

    private void QueueResize()
    {
        if(resizePending || !IsHandleCreated || files.RowCount==0) return;
        resizePending=true;
        BeginInvoke(new Action(()=>
        {
            resizePending=false;
            if(!IsDisposed && files.Visible) SizeRows();
        }));
    }

    // Measure the complete list once per width. If WinForms estimates offscreen
    // rows during paint, jumping to the last file can scroll it out of view.
    private void SizeRows()
    {
        if(files.RowCount==0 || files.Columns[1].Width==measuredWidth) return;
        var row=files.CurrentRow;
        bool keep=row?.Displayed==true;
        int width=files.Columns[1].Width;
        files.AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders);
        if(width!=files.Columns[1].Width)
            files.AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders);
        measuredWidth=files.Columns[1].Width;
        if(keep && row is { Visible:true, Displayed:false }) files.FirstDisplayedScrollingRowIndex=row.Index;
    }

    private void SelectFirstFile()
    {
        if(Targets.Length>0) files.CurrentCell=files.Rows[files.Rows[0].Tag==null ? 1 : 0].Cells[1];
    }

    internal void FocusFiles(ISet<ComponentRow>? attention=null)
    {
        if(files.Rows.Count==0) return;
        files.Focus();
        if (attention?.Count>0)
        {
            foreach(DataGridViewRow row in files.Rows)
                if(row.Tag is ReportTarget target && target.File.Part is { } part && attention.Contains(part))
                {
                    files.CurrentCell=row.Cells[1];
                    return;
                }
        }
        if(files.CurrentCell==null) SelectFirstFile();
    }

    internal void ShowFiles(string title,string folder,IEnumerable<ReportTarget> targets,string note="",bool error=false,
        bool warning=false,ISet<ComponentRow>? missingRadii=null)
    {
        Targets=targets.ToArray();
        heading.Text=title;
        int tables=Targets.Count(t=>t.File.Excel);
        counts.Text=Targets.Length==0 ? "" : $"{tables} XLSX  ·  {Targets.Length-tables} PDF";
        directory=path.AccessibleName=folder;
        hints.SetToolTip(path,folder);
        FitPath();
        status.ForeColor=error ? Error : warning ? Warning : Muted;
        SetLiveText(status,note.Length>0 ? note : "Двойной щелчок или Enter откроет предпросмотр.",error);
        files.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
        files.Rows.Clear();
        files.Spacing(4,8);
        files.Columns[0].Width=this.Dp(34);
        files.Columns[2].Width=this.Dp(40);
        bool cards=false;
        foreach(var target in Targets)
        {
            string name=Path.GetFileName(target.Path);
            if(!cards && target.File.Part!=null)
            {
                cards=true;
                int group=files.Rows.Add("",ReportFile.Caption(ReportKind.Cards),"");
                files.Rows[group].DefaultCellStyle.ForeColor=Muted;
                files.Rows[group].DefaultCellStyle.Font=this.UiFont(Strong);
            }
            int index=files.Rows.Add(target.File.Excel ? "XLSX" : "PDF",name,"");
            var row=files.Rows[index];
            row.Tag=target;
            row.Cells[0].ToolTipText=target.File.Excel ? "XLSX" : "PDF";
            if(target.File.Part is { } part && missingRadii?.Contains(part)==true)
            {
                row.Cells[1].Value=name+Environment.NewLine+ProductionBatch.MissingRadius;
                row.Cells[1].Style.ForeColor=Warning;
                row.Cells[1].ToolTipText=ProductionBatch.MissingRadius+Environment.NewLine+target.Path;
            }
            else row.Cells[1].ToolTipText=target.Path;
            row.Cells[2].ToolTipText="Предпросмотр · "+name;
            row.Cells[2].AccessibilityObject.Name="Предпросмотр · "+name;
        }
        measuredWidth=0;
        SizeRows();
        SelectFirstFile();
        hints.SetToolTip(status,status.Text);
    }
}
