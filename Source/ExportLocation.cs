using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Both production dialogs edit a parent path and display the final product
// directory. Only the reports dialog offers a link to the successful parts job.
internal sealed class ExportLocation : Panel
{
    private readonly ComponentRow product;
    private readonly ToolTip hints;
    private readonly IReadOnlyList<string> history;
    private readonly string? previous;
    private readonly Label label=Caption("Папка выгрузки",Strong);
    private readonly Label linked=Caption("Из экспорта заготовок",Small,Muted);
    private readonly CommandButton reuse=new("Как у заготовок",style:CommandStyle.Quiet)
        { Icon=Symbol.Link,IconColor=Blue,AccessibleName="Как у заготовок" };
    private readonly CommandButton path=new("")
        { Icon=Symbol.Folder,IconColor=Blue,TextAlign=ContentAlignment.MiddleLeft };
    private readonly CommandButton choose=new("Выбрать…") { AccessibleName="Выбрать папку выгрузки" };
    private readonly CommandButton open=new("Открыть в Проводнике",style:CommandStyle.Quiet)
        { Icon=Symbol.OpenFolder,IconColor=Blue,AccessibleName="Открыть папку в Проводнике" };
    private int request;
    internal string Destination { get; private set; }
    internal event Action<string>? DestinationChanged;
    internal event Action<bool>? AvailabilityChanged;
    internal bool Linked => string.Equals(Destination,previous,StringComparison.OrdinalIgnoreCase);

    internal ExportLocation(ComponentRow product,string current,IReadOnlyList<string> history,ToolTip hints,string? previous=null)
    {
        (this.product,Destination,this.history,this.hints,this.previous)=(product,current,history,hints,previous);
        Dock=DockStyle.Fill;
        Margin=Padding.Empty;
        label.Dock=linked.Dock=DockStyle.None;
        linked.Padding=new Padding(23,0,0,0);
        linked.Paint+=(_,e)=>WorkshopIcons.Draw(e.Graphics,Symbol.Link,
            new Rectangle(0,(linked.Height-linked.Dp(17))/2,linked.Dp(17),linked.Dp(17)),Blue);
        reuse.Font=Small;
        open.Enabled=false;
        Controls.AddRange(new Control[]{label,linked,reuse,open,path,choose});
        ChangeLink();
        if(previous!=null)
        {
            hints.SetToolTip(reuse,"Последний экспорт заготовок · "+previous);
            hints.SetToolTip(linked,previous);
            reuse.Click+=(_,_)=>{ Set(previous);choose.Focus(); };
        }
        choose.Click+=(_,_)=>Choose();
        path.Click+=(_,_)=>Choose();
        open.Click+=(_,_)=>OpenDestination();
        Layout+=(_,_)=>Arrange();
        path.SizeChanged+=(_,_)=>FitPath();
        VisibleChanged+=(_,_)=>{ if(Visible) { PerformLayout();FitPath(); } };
    }

    private void ChangeLink()
    {
        linked.Visible=previous!=null && Linked;
        reuse.Visible=previous!=null && !Linked;
    }

    private void Arrange()
    {
        int d(int n)=>this.Dp(n);
        int top=d(40),height=d(34);
        int title=TextRenderer.MeasureText(label.Text,label.Font).Width+d(4);
        label.SetBounds(0,0,title,top);
        int start=title+d(9),end=title;
        if(previous!=null)
        {
            int size=Math.Max(TextRenderer.MeasureText(linked.Text,linked.Font).Width+d(25),reuse.GetPreferredSize(Size.Empty).Width);
            end=start+size;
            linked.SetBounds(start,0,size,top);
            reuse.SetBounds(start,(top-height)/2,size,height);
        }
        int limit=Width-end-d(4);
        string caption=limit>=TextRenderer.MeasureText("Открыть в Проводнике",open.Font).Width+d(56)
            ? "Открыть в Проводнике" : limit>d(120) ? "Открыть" : "";
        if(open.Text!=caption) open.Text=caption;
        int ow=Math.Min(Math.Max(d(34),limit),open.GetPreferredSize(Size.Empty).Width);
        open.SetBounds(Width-ow,(top-height)/2,ow,height);
        int cw=Math.Max(d(100),choose.GetPreferredSize(Size.Empty).Width);
        choose.SetBounds(Width-cw,top,cw,d(38));
        path.SetBounds(0,top,Math.Max(1,Width-cw-d(9)),d(38));
    }

    private void FitPath()
    {
        if(path.Width<4) return;
        path.AccessibleName="Папка выгрузки · "+Destination;
        hints.SetToolTip(path,Destination);
        string text=ExportDestination.Compact(Destination,s=>TextRenderer.MeasureText(s,path.Font).Width+path.Dp(56)<=path.Width);
        if(path.Text!=text) path.Text=text;
    }

    private void Set(string target)
    {
        Destination=target;
        ChangeLink();
        FitPath();
        DestinationChanged?.Invoke(target);
        CheckDestination();
    }

    internal void Choose()
    {
        using var dialog=new ExportFolderDialog(product,Destination,history,previous);
        if(dialog.ShowDialog(FindForm())==DialogResult.OK) Set(dialog.Destination);
    }

    internal void CheckDestination()
    {
        int id=++request;
        string target=Destination;
        open.Enabled=false;
        ExportWindow.ReadOnWorker(this,()=>Directory.Exists(target),exists=>ShowAvailability(id,target,exists),
            _=>ShowAvailability(id,target,false));
    }

    private void ShowAvailability(int id,string target,bool exists)
    {
        if(id!=request) return;
        open.Enabled=exists;
        string info=exists ? "Открыть папку в Проводнике" : "Папка будет создана при выгрузке.";
        open.AccessibleDescription=info;
        hints.SetToolTip(open,info);
        hints.SetToolTip(path,exists ? target : target+Environment.NewLine+info);
        AvailabilityChanged?.Invoke(exists);
    }

    internal void OpenDestination()
    {
        try
        {
            if(!Directory.Exists(Destination))
            {
                CheckDestination();
                ContentDialog.Warn(this,"Папка выгрузки","Папка ещё не создана или недоступна.");
                return;
            }
            Process.Start(new ProcessStartInfo(Destination) { UseShellExecute=true,Verb="open" })?.Dispose();
        }
        catch(Exception e) { ContentDialog.Fail(this,"Не удалось открыть папку",e); }
    }
}
