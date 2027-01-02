using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Build in logical units like the other dialogs. A short screen scrolls the
// contents, and a popup near the bottom opens above its button.
internal class AnchoredPopup : Form
{
    internal readonly CommandButton AnchorButton;
    internal bool CenterOnAnchor { get; set; }
    private readonly List<(Control View,int Height,int Page)> rows=new();
    private readonly List<CommandButton> tabs=new();
    private TableLayoutPanel layout=null!;
    private int page=-1;
    private readonly bool above;

    internal AnchoredPopup(CommandButton anchor,string title,Symbol icon,Color color,bool above=false)
    {
        Text=title;
        AnchorButton=anchor;
        this.above=above;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        ShowInTaskbar=false;
        Location=anchor.PointToScreen(new Point(0,anchor.Height));
        var header=Grid(2,1);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(header,32);
        header.Controls.Add(DialogLayout.Heading(title,icon,color),0,0);
        var close=new CommandButton("","\uE711",CommandStyle.Quiet)
            { Dock=DockStyle.Fill,AccessibleName="Закрыть",TabIndex=1 };
        close.Click+=(_,_)=>Dismiss();
        header.Controls.Add(close,1,0);
        Add(header,32);
    }

    internal void Add(Control view,int height=36)
    {
        view.Dock=DockStyle.Fill;
        view.TabIndex=rows.Count;
        rows.Add((view,height,page));
    }

    internal Label Hint(string text)
    {
        var label=Caption(text,Small,Muted);
        label.AutoEllipsis=true;
        label.Padding=new Padding(0,0,0,5);
        Add(label,27);
        return label;
    }

    internal void Section(string text)
    {
        var heading=Caption(text,Strong);
        heading.Padding=new Padding(0,7,0,0);
        Add(heading,34);
    }

    internal void Across(params Control[] cells)
    {
        var row=Grid(cells.Length,1);
        for(int i=0;i<cells.Length;i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/cells.Length));
            cells[i].Dock=DockStyle.Fill;
            cells[i].TabIndex=i;
            cells[i].Margin=new Padding(i==0 ? 0 : 3,2,i==cells.Length-1 ? 0 : 3,2);
            row.Controls.Add(cells[i],i,0);
        }
        Add(row,38);
    }

    internal void Tabs(params string[] titles)
    {
        foreach (string title in titles)
        {
            var tab=new CommandButton(title,style:CommandStyle.Quiet) { CurrentTab=tabs.Count==0 };
            int index=tabs.Count;
            tab.Click+=(_,_)=>SelectPage(index);
            tabs.Add(tab);
        }
        Across(tabs.ToArray());
        page=0;
    }

    internal void NextPage()=>page++;

    private void SelectPage(int index)
    {
        for(int i=0;i<tabs.Count;i++) tabs[i].CurrentTab=i==index;
        layout.SuspendLayout();
        try
        {
            int height=0;
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                bool show=row.Page<0 || row.Page==index;
                row.View.Visible=show;
                layout.RowStyles[i].Height=show ? this.Dp(row.Height) : 0;
                if (show) height+=this.Dp(row.Height);
            }
            layout.Height=height;
            Height=Math.Min(Screen.FromControl(AnchorButton).WorkingArea.Height,height+this.Dp(24));
            Place();
        }
        finally { layout.ResumeLayout(true); }
    }

    internal void Build(int width,Control initial)
    {
        int height=rows.Sum(r=>r.Height);
        Configure(this,Text,new Size(width,height+24),Size.Empty);
        BackColor=InputBorder;
        Padding=new Padding(1);
        var scroll=new Panel { Dock=DockStyle.Fill,AutoScroll=true,BackColor=Surface,Padding=new Padding(16,11,16,11) };
        ThemeScrollBar(scroll);
        layout=Grid(1,rows.Count);
        layout.Dock=DockStyle.Top;
        layout.Height=height;
        Rows(layout,rows.Select(r=>r.Height).ToArray());
        foreach (var row in rows) layout.Controls.Add(row.View,0,row.View.TabIndex);
        scroll.Controls.Add(layout);
        Controls.Add(scroll);
        Load+=(_,_)=>{
            if (tabs.Count>0) SelectPage(0);
            else Place();
            if (Owner!=null) Opacity=Owner.Opacity;
            if (initial.CanSelect) initial.Select();
        };
    }

    private void Place()
    {
        var area=Screen.FromControl(AnchorButton).WorkingArea;
        var button=AnchorButton.RectangleToScreen(AnchorButton.ClientRectangle);
        int gap=this.Dp(4),bottom=button.Bottom+gap,top=button.Top-gap-Height;
        int y=(above || bottom+Height>area.Bottom) && top>=area.Top ? top : bottom;
        int x=CenterOnAnchor ? button.Left+(button.Width-Width)/2 : button.Left;
        Location=new Point(Math.Max(area.Left,Math.Min(x,area.Right-Width)),
            Math.Max(area.Top,Math.Min(y,area.Bottom-Height)));
    }

    internal void Dismiss()
    {
        Close();
        if (AnchorButton.CanFocus) AnchorButton.Focus();
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData==Keys.Escape) { Dismiss();return true; }
        return base.ProcessDialogKey(keyData);
    }
}
