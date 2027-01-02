using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Render only the currently requested sheet or PDF page. No conversion to a
// temporary file, Excel installation or installation of a PDF viewer is required.
internal sealed class ReportPreviewDialog : ExportWindow
{
    private readonly ReportPackage package;
    private readonly ReportTarget[] documents;
    private readonly Label name=Caption("",Strong),note=Caption("",Small,Muted);
    private readonly CommandButton previous=CommandButton.SheetArrow(false,"Предыдущий лист");
    private readonly CommandButton next=CommandButton.SheetArrow(true,"Следующий лист");
    private readonly ComboBox pages=Choice();
    private readonly ReportGrid grid=new("Предпросмотр ведомости");
    private readonly Panel surface=new() { Dock=DockStyle.Fill,Margin=Padding.Empty,AutoScroll=true,BackColor=Canvas };
    private readonly PictureBox image=new() { SizeMode=PictureBoxSizeMode.Zoom,Dock=DockStyle.Fill };
    private readonly Label loading=Caption("Готовим предпросмотр…",Body,Muted);
    private readonly List<(StockWorkbook.Page? Page,byte[]? Picture,int Pdf)> sheets=new();
    private readonly CancellationTokenSource lifetime=new();
    private readonly bool add;
    private readonly Panel content=new() { Dock=DockStyle.Fill,Margin=Padding.Empty };
    private ShopPdf.Pages? pdf;
    private bool updating,working,zoomed;
    private int first;
    private int documentIndex;

    internal ReportPreviewDialog(ReportPackage package,ReportTarget target,ReportTarget[]? targets,bool add)
        : base("Предпросмотр",new Size(930,646),new Size(460,464),"Добавить в комплект")
    {
        InterfaceStyle.ThemeScrollBar(surface);
        this.package=package;
        this.add=add;
        bool excel=target.File.Excel;
        documents=target.File.Part==null ? new[]{target} :
            (targets ?? ReportTarget.Plan(Path.GetDirectoryName(Path.GetDirectoryName(target.Path))!,package.Scope.Data.Product,
                package.Files,default,false)).Where(t=>t.File.Kind==ReportKind.Cards).ToArray();
        documentIndex=Math.Max(0,Array.FindIndex(documents,t=>t.File==target.File));
        BodyPanel.Padding=new Padding(18,8,18,10);
        var body=Grid(1,5);
        Rows(body,38,excel?58:1,42,0,46);
        BodyPanel.Controls.Add(body);
        body.Controls.Add(name,0,0);
        if(excel)
        {
            var meta=Grid(2,2);
            Rows(meta,22,0);
            meta.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,41));
            meta.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,59));
            meta.BackColor=Subtle;
            meta.Padding=new Padding(10,2,10,3);
            var product=package.Scope.Data.Product;
            void Field(int col,string label,string value)
            {
                meta.Controls.Add(Caption(label,Small,Muted),col,0);
                var text=Caption(value,Strong);
                Hints.SetToolTip(text,value);
                meta.Controls.Add(text,col,1);
            }
            Field(0,"Обозначение изделия",ReportFile.Designation(product));
            Field(1,"Наименование изделия",ReportFile.ProductTitle(product));
            body.Controls.Add(meta,0,1);
        }
        var navigation=Grid(3,1);
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,40));
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(navigation,40);
        previous.Dock=next.Dock=DockStyle.Fill;
        navigation.Padding=new Padding(0,4,0,4);
        navigation.Controls.Add(previous,0,0);
        navigation.Controls.Add(new InputField(pages,"Лист предпросмотра") { Margin=new Padding(8,0,8,0) },1,0);
        navigation.Controls.Add(next,2,0);
        body.Controls.Add(navigation,0,2);
        body.Controls.Add(content,0,3);
        content.Controls.AddRange(new Control[]{grid,surface,loading});
        surface.Controls.Add(image);
        grid.Visible=surface.Visible=false;
        loading.TextAlign=ContentAlignment.MiddleCenter;
        image.AccessibleName="Страница документа";
        image.Cursor=Cursors.Hand;
        image.Click+=(_,_)=>Zoom();
        grid.RowPostPaint+=PaintHeading;
        body.Controls.Add(note,0,4);
        previous.Click+=(_,_)=>MovePage(-1);
        next.Click+=(_,_)=>MovePage(1);
        Hints.SetToolTip(previous,"Предыдущий лист · Ctrl+Page Up");
        Hints.SetToolTip(next,"Следующий лист · Ctrl+Page Down");
        pages.SelectedIndexChanged+=(_,_)=>{ if(!updating && !working && pages.SelectedIndex>=0) ShowSheet(); };
        More.Click+=(_,_)=>Zoom();
        Apply.Visible=add;
        Apply.Enabled=false;
        Apply.DialogResult=DialogResult.OK;
        Cancel.Text="Закрыть";
        AcceptButton=Cancel;
        Shown+=(_,_)=>LoadDocument(0);
    }

    private void PaintHeading(object? sender,DataGridViewRowPostPaintEventArgs e)
    {
        if(grid.Rows[e.RowIndex].Tag is not string text) return;
        var rect=e.RowBounds;
        rect.Inflate(-this.Dp(6),-1);
        TextRenderer.DrawText(e.Graphics,text,this.UiFont(Strong),rect,
            grid.Rows[e.RowIndex].Selected ? SelectedInk : Ink,
            TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
    }

    private void BusyView()
    {
        working=true;
        Apply.Enabled=false;
        More.Visible=grid.Visible=surface.Visible=false;
        pages.Enabled=previous.Enabled=next.Enabled=false;
        loading.Visible=true;
        Hints.SetToolTip(loading,null);
        loading.ForeColor=Muted;
        SetLiveText(loading,"Готовим предпросмотр…");
        note.Text="";
    }

    private void ErrorView(Exception error)
    {
        if(lifetime.IsCancellationRequested || IsDisposed) return;
        working=false;
        loading.Visible=true;
        loading.ForeColor=Error;
        SetLiveText(loading,error.Message,true);
        Hints.SetToolTip(loading,error.Message);
        UpdateNavigation();
    }

    private void LoadDocument(int offset)
    {
        BusyView();
        var target=documents[documentIndex];
        var token=lifetime.Token;
        name.Text=Path.GetFileName(target.Path);
        Hints.SetToolTip(name,name.Text);
        // A missing bend map must not leave the previous part's sheets
        // available under the new filename.
        updating=true;
        pages.Items.Clear();
        sheets.Clear();
        pdf=null;
        var old=image.Image;
        image.Image=null;
        old?.Dispose();
        ReadOnWorker(this,()=>package.Document(target.File,token),data=>
        {
            pdf=data as ShopPdf.Pages;
            first=0;
            if(data is StockWorkbook.Book book)
            {
                for(int i=0;i<book.Pages.Count;i++)
                {
                    var sheet=book.Pages[i];
                    if(i==book.Active) first=sheets.Count;
                    pages.Items.Add(sheet.Name);
                    sheets.Add((sheet,null,0));
                    int number=0;
                    foreach(var picture in sheet.Images)
                    {
                        pages.Items.Add(sheet.Name+" · схема "+(++number));
                        sheets.Add((sheet,picture.Png,0));
                    }
                }
            }
            else if(pdf!=null)
            {
                string prefix=target.File.Part!=null ? $"Карта {documentIndex+1} из {documents.Length} · " : "";
                for(int i=0;i<pdf.Count;i++)
                {
                    pages.Items.Add(prefix+$"Лист {i+1} из {pdf.Count} · "+(pdf.Large?"A3":"A4"));
                    sheets.Add((null,null,i));
                }
            }
            pages.SelectedIndex=offset<0 ? sheets.Count-1 : first;
            updating=false;
            ShowSheet();
        },error=>{ updating=false;ErrorView(error); },token);
    }

    private void ShowSheet()
    {
        BusyView();
        var current=sheets[pages.SelectedIndex];
        var token=lifetime.Token;
        void Ready()
        {
            string text=current.Page?.Subtitle ?? (documents[documentIndex].File.Part is { } part ?
                part.Description+" · "+part.Quantity+" шт." : ExportFiles.ProductName(package.Scope.Data.Product));
            SetLiveText(note,text);
            Hints.SetToolTip(note,text);
            loading.Visible=false;
            working=false;
            Apply.Enabled=add;
            UpdateNavigation();
        }
        void ShowImage(byte[] bytes)
        {
            using var stream=new MemoryStream(bytes,false);
            using var decoded=Image.FromStream(stream);
            var old=image.Image;
            image.Image=new Bitmap(decoded);
            old?.Dispose();
            image.Dock=DockStyle.Fill;
            zoomed=false;
            surface.AutoScrollPosition=Point.Empty;
            surface.Visible=true;
            More.Visible=true;
            ZoomLabel();
            Ready();
        }
        try
        {
            if(current.Picture!=null) ShowImage(current.Picture);
            else if(current.Page!=null)
            {
                FillTable(current.Page);
                grid.Visible=true;
                Ready();
            }
            else
            {
                var document=pdf!;
                ReadOnWorker(this,()=>document.Image(current.Pdf),ShowImage,ErrorView,token);
            }
        }
        catch(Exception e) { ErrorView(e); }
    }

    private void FillTable(StockWorkbook.Page page)
    {
        grid.Visible=false;
        grid.SuspendLayout();
        try
        {
            grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
            grid.Rows.Clear();
            grid.Columns.Clear();
            grid.Spacing(5,6);
            foreach(string label in page.Labels) grid.AddColumn(label,118);
            int[] widths=page.Labels.Select((s,i)=>Math.Max(88,Math.Min(294,page.ColumnWidth(i)*7))).ToArray();
            int total=widths.Sum();
            for(int col=0;col<widths.Length;col++)
            {
                var c=grid.Columns[col];
                c.Width=this.Dp(widths[col]);
                c.MinimumWidth=this.Dp(Math.Min(widths[col],col==0 ? 150 : 100));
                c.FillWeight=widths[col]*100f/total;
                c.AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
            }
            foreach(var cells in page.PreviewRows())
            {
                if(cells.All(string.IsNullOrEmpty)) continue;
                bool header=!string.IsNullOrEmpty(cells[0]) && cells.Skip(1).All(string.IsNullOrEmpty);
                int index=header ? grid.Rows.Add() : grid.Rows.Add(cells);
                if(!header) continue;
                var row=grid.Rows[index];
                row.Tag=cells[0];
                row.DefaultCellStyle.BackColor=Subtle;
                foreach(DataGridViewCell c in row.Cells) { c.ToolTipText=cells[0];c.AccessibilityObject.Name=cells[0]; }
            }
            grid.SizeContent();
            grid.ClearSelection();
        }
        finally { grid.ResumeLayout(); }
    }

    private void ZoomLabel()
    {
        More.Icon=zoomed ? Symbol.Fit : Symbol.Search;
        More.Text=More.AccessibleName=zoomed ? "Вписать лист" : "Увеличить";
        Hints.SetToolTip(More,More.Text);
        More.Parent.PerformLayout();
    }

    private void Zoom()
    {
        if(working || image.Image==null || !surface.Visible) return;
        zoomed=!zoomed;
        surface.AutoScrollPosition=Point.Empty;
        image.Dock=zoomed ? DockStyle.None : DockStyle.Fill;
        if(zoomed) image.SetBounds(0,0,image.Image.Width,image.Image.Height);
        ZoomLabel();
    }

    private void UpdateNavigation()
    {
        pages.Enabled=sheets.Count>1;
        int pos=pages.SelectedIndex+(documentIndex>0 ? 1 : 0);
        int count=sheets.Count+(documentIndex>0 ? 1 : 0)+(documentIndex<documents.Length-1 ? 1 : 0);
        CommandButton.UpdateArrows(previous,next,Math.Max(0,pos),count);
        if(sheets.Count==0)
        {
            previous.Enabled=documentIndex>0;
            next.Enabled=documentIndex<documents.Length-1;
        }
    }

    private void MovePage(int delta)
    {
        if(working) return;
        int page=pages.SelectedIndex+delta;
        if(sheets.Count>0 && page>=0 && page<sheets.Count) { pages.SelectedIndex=page;return; }
        if(documentIndex+delta<0 || documentIndex+delta>=documents.Length) return;
        documentIndex+=delta;
        LoadDocument(delta);
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(keyData==(Keys.Control|Keys.PageDown)) { MovePage(1);return true; }
        if(keyData==(Keys.Control|Keys.PageUp)) { MovePage(-1);return true; }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing && !lifetime.IsCancellationRequested)
        {
            lifetime.Cancel();
            lifetime.Dispose();
            image.Image?.Dispose();
            image.Image=null;
        }
        base.Dispose(disposing);
    }
}
