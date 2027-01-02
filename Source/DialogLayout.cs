using System;
using System.Drawing;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// The same frame is used by the export, reports and application messages.
internal static class DialogLayout
{
    internal static void Mount(Form form,Panel body,CommandButton? more,params CommandButton[] actions)
    {
        var layout=Grid(1,2);
        Rows(layout,0,66);
        layout.Controls.Add(body,0,0);
        var footer=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Canvas,TabIndex=1 };
        layout.Controls.Add(footer,0,1);
        form.Controls.Add(layout);
        if (more!=null) footer.Controls.Add(more);
        for (int i=0;i<actions.Length;i++)
        {
            actions[i].TabIndex=i+1;
            footer.Controls.Add(actions[i]);
        }
        footer.Paint+=(_,e)=>{ using var pen=new Pen(Border);e.Graphics.DrawLine(pen,0,0,footer.Width,0); };
        footer.Layout+=(_,_)=>
        {
            int d(int value)=>footer.Dp(value);
            int pad=d(footer.Width<d(520) ? 12 : 22),height=d(36),y=(footer.Height-height)/2;
            int right=footer.Width-pad;
            for (int i=actions.Length-1;i>=0;i--)
            {
                var button=actions[i];
                if (!button.Visible) continue;
                int width=Math.Max(d(i==0 ? 116 : 88),button.GetPreferredSize(Size.Empty).Width);
                button.SetBounds(right-width,y,width,height);
                right-=width+d(9);
            }
            if (more?.Visible==true)
            {
                if (more.HasSymbol)
                {
                    string caption=more.AccessibleName ?? "";
                    int needed=TextRenderer.MeasureText(caption,more.Font).Width+d(52);
                    string text=right-pad>=needed ? caption : "";
                    if (more.Text!=text) more.Text=text;
                }
                more.SetBounds(pad,y,Math.Max(1,Math.Min(right-pad,more.GetPreferredSize(Size.Empty).Width)),height);
            }
        };
    }

    internal static TableLayoutPanel Body(params int[] rows)
    {
        var body=Grid(1,rows.Length);
        Rows(body,rows);
        body.BackColor=Surface;
        body.Padding=new Padding(22,12,22,16);
        return body;
    }

    internal static void Editor(Form form,Panel body,CommandButton apply,string cancelText="Отмена",CommandButton? more=null)
    {
        var cancel=new CommandButton(cancelText) { DialogResult=DialogResult.Cancel };
        Mount(form,body,more,apply,cancel);
        form.AcceptButton=apply;
        form.CancelButton=cancel;
    }

    internal static void DetailsButton(CommandButton more,ToolTip hints,bool showing)
    {
        more.Icon=showing ? Symbol.Back : Symbol.Info;
        more.Text=more.AccessibleName=showing ? "Назад" : "Подробности";
        hints.SetToolTip(more,more.AccessibleName);
        more.Parent?.PerformLayout();
    }

    private static void DrawIcon(Control control,Graphics g,Symbol icon,Color color,int left=0)
    {
        int size=control.Dp(24);
        WorkshopIcons.Draw(g,icon,new Rectangle(control.Dp(left),(control.Height-size)/2,size,size),color);
    }

    internal static Label Heading(string text,Symbol icon,Color color)
    {
        var title=Caption(text,Section);
        title.Padding=new Padding(34,0,0,0);
        title.Paint+=(_,e)=>DrawIcon(title,e.Graphics,icon,color);
        return title;
    }

    internal static SurfacePanel Card(Symbol icon,Label name,Label note)
    {
        var card=new SurfacePanel(Subtle) { Dock=DockStyle.Fill,Padding=new Padding(46,10,12,10),TabIndex=1 };
        card.Paint+=(_,e)=>DrawIcon(card,e.Graphics,icon,Blue,13);
        var identity=Grid(1,2);
        Rows(identity,25,0);
        identity.Controls.Add(name,0,0);
        identity.Controls.Add(note,0,1);
        card.Controls.Add(identity);
        return card;
    }

    internal static SurfacePanel SubjectCard(DialogSubject item,ToolTip hints,Action<string> copyText)
    {
        var name=Caption(item.Name,Strong);
        var note=Caption(item.Note,Small,Muted);
        name.AccessibleName=item.Name;
        var card=DialogLayout.Card(item.Icon,name,note);
        card.Margin=new Padding(0,14,0,0);
        hints.SetToolTip(name,item.Name);
        hints.SetToolTip(note,item.Note);
        if (item.Path is string path)
        {
            var copy=CopyButton("Копировать путь",()=>path,note,hints,copyText);
            copy.Dock=DockStyle.Right;
            copy.Width=36;
            card.Controls.Add(copy);
            note.AccessibleDescription=path;
            hints.SetToolTip(note,path);
            var identity=note.Parent!;
            void FitPath()=>note.Text=ExportDestination.Compact(item.Note,
                s=>TextRenderer.MeasureText(s,note.Font).Width<=identity.ClientSize.Width);
            identity.SizeChanged+=(_,_)=>FitPath();
            identity.VisibleChanged+=(_,_)=>FitPath();
        }
        return card;
    }

    internal static CommandButton CopyButton(string action,Func<string> value,Label status,ToolTip hints,Action<string> copyText)
    {
        var copy=new CommandButton("",style:CommandStyle.Quiet) { Icon=Symbol.Copy,IconColor=Blue,AccessibleName=action };
        hints.SetToolTip(copy,action);
        var feedback=new Timer { Interval=2200 };
        string original="";
        copy.Click+=(_,_)=>
        {
            if (!feedback.Enabled) original=status.Text;
            feedback.Stop();
            try { copyText(value());SetLiveText(status,"Скопировано"); }
            catch (System.Runtime.InteropServices.ExternalException) { SetLiveText(status,"Буфер занят. Повторите попытку.",true); }
            feedback.Start();
        };
        feedback.Tick+=(_,_)=>{ feedback.Stop();status.Text=original; };
        copy.Disposed+=(_,_)=>feedback.Dispose();
        return copy;
    }

    internal static WorkshopGrid Table(Form owner,string name,bool wrap=false)
    {
        var grid=new WorkshopGrid
        {
            AccessibleName=name,Dock=DockStyle.Fill,Margin=Padding.Empty,ReadOnly=true,
            RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            AllowUserToResizeRows=false,MultiSelect=false,BackgroundColor=Surface,GridColor=Border,
            BorderStyle=BorderStyle.None,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize
        };
        var pad=new Padding(grid.Dp(7),grid.Dp(6),grid.Dp(7),grid.Dp(6));
        grid.ColumnHeadersDefaultCellStyle.Padding=pad;
        grid.DefaultCellStyle=new DataGridViewCellStyle
        {
            BackColor=Surface,ForeColor=Ink,Font=InterfaceStyle.Body,Padding=pad,
            WrapMode=wrap ? DataGridViewTriState.True : DataGridViewTriState.False,
            SelectionBackColor=SelectedRow,SelectionForeColor=SelectedInk
        };
        grid.RowTemplate.Height=grid.Dp(34);
        // Recalculate fill weights after WinForms has scaled the dialog and its children.
        owner.Load+=(_,_)=>{
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        };
        return grid;
    }

    internal static void Column(WorkshopGrid grid,string key,string caption,int weight) =>
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name=key,HeaderText=caption,FillWeight=weight,
            SortMode=DataGridViewColumnSortMode.NotSortable });
}
