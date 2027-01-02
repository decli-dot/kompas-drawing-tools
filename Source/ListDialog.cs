using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Filter the view only. The caller owns the complete list and the selected objects.
internal class ListDialog : Form
{
    private readonly TextBox query=new();
    private readonly CommandButton clear=new("×",style:CommandStyle.Quiet) { AccessibleName="Очистить поиск" };
    private readonly Label count=Caption("",Small,Muted);
    private readonly Label empty=Caption("",Body,Muted);
    private Control list=null!;
    private readonly Panel viewport=new() { Dock=DockStyle.Fill,Margin=Padding.Empty };
    protected readonly TableLayoutPanel BodyGrid;
    internal readonly Label Note=Caption("",Small,Muted);
    internal event Action? QueryChanged;
    internal string Query { get; private set; }="";

    internal ListDialog(string title,Size size,Size minimum,string heading,Symbol icon,string hint,int bottom=48)
    {
        Configure(this,title,size,minimum);
        StartPosition=FormStartPosition.CenterParent;
        MinimizeBox=ShowInTaskbar=false;
        BodyGrid=DialogLayout.Body(44,54,0,bottom);
        BodyGrid.Padding=new Padding(20,10,20,6);
        var header=Grid(2,1);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(DialogLayout.Heading(heading,icon,Blue),0,0);
        count.AutoSize=true;
        count.Anchor=AnchorStyles.Right;
        count.Dock=DockStyle.None;
        count.Margin=new Padding(8,0,0,0);
        header.Controls.Add(count,1,0);
        BodyGrid.Controls.Add(header,0,0);

        var bar=new Panel { Dock=DockStyle.Fill,Margin=new Padding(0,6,0,12) };
        var input=new InputField(query,"Поиск · "+hint,hint+"  ·  Ctrl+F") { TabIndex=0 };
        clear.TabIndex=1;
        clear.Dock=DockStyle.Right;
        clear.Width=36;
        clear.Visible=false;
        clear.Click+=(_,_)=>ClearQuery();
        bar.Controls.Add(input);
        bar.Controls.Add(clear);
        BodyGrid.Controls.Add(bar,0,1);
        viewport.TabIndex=1;
        empty.TextAlign=ContentAlignment.MiddleCenter;
        empty.BackColor=Subtle;
        empty.Padding=new Padding(12,0,12,0);
        viewport.Controls.Add(empty);
        BodyGrid.Controls.Add(viewport,0,2);
        BodyGrid.Controls.Add(Note,0,3);
        query.TextChanged+=(_,_)=>{
            Query=query.Text.Trim();
            clear.Visible=query.TextLength>0;
            QueryChanged?.Invoke();
        };
    }

    internal void Attach(Control view,CommandButton apply,string cancel="Отмена",CommandButton? more=null,CommandButton? alternative=null)
    {
        list=view;
        viewport.Controls.Add(view);
        if (alternative==null) DialogLayout.Editor(this,BodyGrid,apply,cancel,more);
        else
        {
            var close=new CommandButton(cancel) { DialogResult=DialogResult.Cancel };
            DialogLayout.Mount(this,BodyGrid,more,apply,alternative,close);
            CancelButton=close;
        }
        ActiveControl=view;
    }

    internal static void ShortenFileNames(WorkshopGrid grid)
    {
        grid.CellFormatting+=(_,e)=>
        {
            if (e.ColumnIndex!=0 || e.RowIndex<0 || e.Value is not string file) return;
            var font=e.CellStyle.Font ?? grid.Font;
            int available=grid.Columns[0].Width-e.CellStyle.Padding.Horizontal-grid.Dp(6);
            bool Fits(string value)=>TextRenderer.MeasureText(value,font).Width<=available;
            if (available>0 && !Fits(file)) e.Value=WorkshopGrid.ShortenCell(file,Fits);
        };
    }

    internal bool Matches(params string[] fields)
    {
        string term=Query;
        return term.Length==0 || fields.Any(value=>value.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0);
    }

    internal void Results(int shown,int total,string noun,string missing)
    {
        SetLiveText(count,Query.Length==0 ? $"{noun} · {total}" : $"Найдено · {shown} из {total}");
        empty.Text=total==0 ? missing : "Ничего не найдено. Измените запрос или нажмите Esc.";
        list.Visible=shown>0;
        empty.Visible=shown==0;
    }

    protected void ClearQuery()
    {
        query.Clear();
        query.Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if (key==(Keys.Control|Keys.F)) { query.Focus();query.SelectAll();return true; }
        if (key==Keys.Escape && query.TextLength!=0)
        {
            if (ActiveControl is ComboBox { DroppedDown:true }) return base.ProcessCmdKey(ref msg,key);
            ClearQuery();
            return true;
        }
        return base.ProcessCmdKey(ref msg,key);
    }
}
