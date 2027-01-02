using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ExportFolderDialog : ExportWindow
{
    private readonly TextBox parent = new() { AccessibleName="Родительская папка" };
    private readonly Label preview=Caption("",Strong);
    private readonly ComponentRow product;
    private readonly List<CommandButton> recent=new();
    internal string Destination { get; private set; }="";

    internal ExportFolderDialog(ComponentRow product,string current,IEnumerable<string> history,string? export=null)
        : base("Папка выгрузки",new Size(610,386),new Size(458,416),"Применить")
    {
        this.product=product;
        var grid=Grid(1,6);
        Rows(grid,26,36,92,30,0,4);
        BodyPanel.Padding=new Padding(22,12,22,8);
        BodyPanel.Controls.Add(grid);
        grid.Controls.Add(Caption("Родительская папка",Small,Muted),0,0);
        var row=Grid(2,1);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(row,120);
        parent.Text=ExportDestination.Parent(current,product);
        row.Controls.Add(new InputField(parent,parent.AccessibleName) { Margin=new Padding(0,0,9,0) },0,0);
        var browse=new CommandButton("Обзор…") { Dock=DockStyle.Fill,Icon=Symbol.Folder,IconColor=Blue };
        browse.Click+=(_,_)=>Browse();
        row.Controls.Add(browse,1,0);
        grid.Controls.Add(row,0,1);
        var target=Grid(1,2);
        Rows(target,24,0);
        target.Margin=new Padding(0,12,0,4);
        target.BackColor=Canvas;
        target.Padding=new Padding(12,4,12,6);
        target.Controls.Add(Caption("Итоговая папка изделия",Small,Muted),0,0);
        preview.AccessibleName="Итоговая папка изделия";
        target.Controls.Add(preview,0,1);
        grid.Controls.Add(target,0,2);
        grid.Controls.Add(Caption("Недавние папки",Strong),0,3);
        var list=Grid(1,3);
        for(int i=0;i<3;i++) list.RowStyles.Add(new RowStyle(SizeType.Percent,100/3f));
        grid.Controls.Add(list,0,4);
        string previous=export==null ? "" : ExportDestination.Parent(export,product);
        foreach(string path in new[]{previous,parent.Text}.Concat(history).Where(s=>s.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(3))
        {
            bool linked=path==previous;
            var b=new CommandButton(path,style:CommandStyle.Quiet)
            {
                Dock=DockStyle.Fill, Icon=linked ? Symbol.Link : Symbol.Folder, IconColor=Blue,
                AccessibleName=linked ? "Последний экспорт заготовок · "+export : path, Tag=path, TextAlign=ContentAlignment.MiddleLeft
            };
            void Fit()
            {
                string prefix=linked ? "Как у заготовок · " : "";
                b.Text=prefix+ExportDestination.Compact(path,s=>
                    TextRenderer.MeasureText(prefix+s,b.Font).Width+b.Dp(56)<=b.ClientSize.Width);
            }
            b.SizeChanged+=(_,_)=>Fit();
            b.Click+=(_,_)=>{ parent.Text=path; parent.Select(parent.TextLength,0); };
            Hints.SetToolTip(b,b.AccessibleName);
            list.Controls.Add(b,0,recent.Count);
            recent.Add(b);
        }
        parent.TextChanged+=(_,_)=>UpdatePath();
        SizeChanged+=(_,_)=>UpdatePath();
        Apply.Click+=(_,_)=>{ if(UpdatePath()) DialogResult=DialogResult.OK; };
        Shown+=(_,_)=>{ target.PerformLayout();UpdatePath();parent.Focus();parent.SelectAll(); };
        UpdatePath();
    }

    private bool UpdatePath()
    {
        try
        {
            Destination=ExportDestination.Resolve(parent.Text,product);
            preview.ForeColor=Ink;
            SetLiveText(preview,ExportDestination.Compact(Destination,TextFits));
            Hints.SetToolTip(preview,Destination);
            preview.AccessibleDescription=Destination;
            Apply.Enabled=true;
        }
        catch(Exception e) when(e is UserInputException or ArgumentException or IOException or NotSupportedException or System.Security.SecurityException)
        {
            Destination="";
            preview.ForeColor=Error;
            SetLiveText(preview,e.Message,true);
            Hints.SetToolTip(preview,e.Message);
            preview.AccessibleDescription=e.Message;
            Apply.Enabled=false;
        }
        foreach(var button in recent)
        {
            bool active=string.Equals(button.Tag as string,parent.Text.Trim(),StringComparison.OrdinalIgnoreCase);
            if(button.Highlight==active) continue;
            button.Highlight=active;
            button.Invalidate();
        }
        return Apply.Enabled;
    }

    private bool TextFits(string path)
    {
        var text=TextRenderer.MeasureText(path,preview.Font,new Size(Math.Max(1,preview.Width),int.MaxValue),
            TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        return text.Height<=preview.Height && text.Width<=preview.Width;
    }

    private void Browse()
    {
        try
        {
            string? folder=FolderPicker.Show(this,parent.Text.Trim(),ExportFiles.ProductName(product));
            if (folder==null) return;
            parent.Text=folder;
            parent.Focus();
            parent.Select(parent.TextLength,0);
        }
        catch(Exception ex) { ContentDialog.Fail(this,"Не удалось выбрать папку",ex); }
    }
}
