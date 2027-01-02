using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal enum NoticeKind { Information, Warning, Error }

internal sealed class ContentDialog : Form
{
    private readonly ToolTip hints=new() { ShowAlways=true,AutoPopDelay=12000 };
    private readonly Panel body=new() { Dock=DockStyle.Fill,BackColor=Surface,Margin=Padding.Empty,
        Padding=new Padding(22,14,22,18) };
    private readonly TextBox summary;
    private readonly TextBox? detail;
    private readonly CommandButton? more;
    internal readonly CommandButton? Alternative;
    internal Action<string> CopyText { private get; set; }=Clipboard.SetText;

    internal ContentDialog(string title,string message,string? action,string? alternative=null,
        string? closeText=null,int? dialogWidth=null,NoticeKind kind=NoticeKind.Warning,
        string? details=null,DialogSubject? subject=null,string? caption=null)
    {
        var actions=new List<CommandButton>();
        if (action!=null)
            actions.Add(new CommandButton(action,style:CommandStyle.Accent) { DialogResult=DialogResult.OK });
        if (alternative!=null)
        {
            Alternative=new CommandButton(alternative) { DialogResult=DialogResult.No };
            actions.Add(Alternative);
        }
        var close=new CommandButton(closeText ?? (action==null ? "Закрыть" : "Отмена"),
            style:action==null ? CommandStyle.Accent : CommandStyle.Standard) { DialogResult=DialogResult.Cancel };
        actions.Add(close);
        // Keep even very long object names available before a destructive action.
        if (subject!=null && details==null &&
            (TextRenderer.MeasureText(subject.Name,Strong).Width>this.Dp(315) ||
             TextRenderer.MeasureText(subject.Note,Small).Width>this.Dp(315)))
            details=subject.Name+"\r\n"+subject.Note;
        bool hasDetails=!string.IsNullOrWhiteSpace(details);
        int Logical(int pixels)=>(int)Math.Ceiling(pixels*96d/this.Dp(96));
        int buttons=actions.Select((b,i)=>Math.Max(i==0 ? 116 : 88,Logical(b.GetPreferredSize(Size.Empty).Width))+9).Sum();
        int minimum=Math.Max(454,buttons+60+(hasDetails ? 44 : 0));
        int width=Math.Max(dialogWidth ?? 540,minimum-14);
        int Measure(string s,Font font,int span) => Logical(MeasureHeight(s,font,this.Dp(span)));
        int top=Math.Max(45,Measure(title,Section,minimum-104)+14);
        int measured=Measure(message,Body,width-60);
        int textHeight=Math.Max(36,Math.Min(265,measured+14));
        int card=subject==null ? 0 : 82;
        int frame=32+top+card+66;
        int height=frame+textHeight;
        int minHeight=frame+Math.Max(48,Math.Min(178,Measure(message,Body,minimum-80)+14));
        if (hasDetails)
        {
            minHeight=Math.Max(232,minHeight);
            height=Math.Max(height,subject==null ? 232 : 262);
        }
        string window=caption ?? (kind==NoticeKind.Error ? "Ошибка" :
            kind==NoticeKind.Information ? Program.ProductName : action==null ? "Предупреждение" : "Подтверждение действия");
        Configure(this,window,new Size(width,height),new Size(minimum,Math.Min(height,minHeight)+40));
        AccessibleName=title;
        StartPosition=FormStartPosition.CenterParent;
        MaximizeBox=MinimizeBox=ShowInTaskbar=false;

        var page=Grid(1,subject==null ? 2 : 3);
        if (subject==null) Rows(page,top,0);
        else Rows(page,top,0,card);
        var (icon,ink)=kind switch
        {
            NoticeKind.Error=>(Symbol.Error,Error),
            NoticeKind.Warning=>(Symbol.Warning,Warning),
            _=>(Symbol.Info,Blue)
        };
        var heading=DialogLayout.Heading(title,icon,ink);
        heading.AccessibleName=title;
        hints.SetToolTip(heading,title);
        page.Controls.Add(heading,0,0);
        summary=ReadOnlyText(message,title,Body);
        summary.TabIndex=0;
        Scrolling(summary,measured>textHeight-8);
        page.Controls.Add(summary,0,1);
        if (subject!=null) page.Controls.Add(DialogLayout.SubjectCard(subject,hints,text=>CopyText(text)),0,2);
        body.Controls.Add(page);

        if (hasDetails)
        {
            var expanded=Grid(1,2);
            Rows(expanded,43,0);
            var bar=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty };
            var label=Caption("Подробности",Strong);
            detail=ReadOnlyText(details!,"Подробности",Small,alwaysFocusable:true);
            detail.TabIndex=1;
            var copy=DialogLayout.CopyButton("Копировать текст",()=>detail.Text,label,hints,text=>CopyText(text));
            copy.Dock=DockStyle.Right;
            copy.Width=36;
            bar.Controls.Add(label);
            bar.Controls.Add(copy);
            expanded.Controls.Add(bar,0,0);
            expanded.Controls.Add(detail,0,1);
            expanded.Visible=false;
            body.Controls.Add(expanded);
            more=new CommandButton("",style:CommandStyle.Quiet) { IconColor=Blue };
            DialogLayout.DetailsButton(more,hints,false);
            more.Click+=(_,_)=>
            {
                bool show=!expanded.Visible;
                page.Visible=!show;
                expanded.Visible=show;
                DialogLayout.DetailsButton(more,hints,show);
                if (show) { detail.Select(0,0);detail.ScrollToCaret(); }
                more.Focus();
            };
        }
        DialogLayout.Mount(this,body,more,actions.ToArray());
        AcceptButton=CancelButton=close;
        ActiveControl=close;
        Shown+=(_,_)=>close.Focus();
    }

    private static int MeasureHeight(string text,Font font,int width) =>
        TextRenderer.MeasureText(text,font,new Size(Math.Max(1,width),int.MaxValue),
            TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.TextBoxControl).Height;

    private static void Scrolling(TextBox box,bool scroll)
    {
        box.TabStop=scroll;
        box.ScrollBars=scroll ? ScrollBars.Vertical : ScrollBars.None;
    }

    private static string Lines(string value) => value.Replace("\r\n","\n").Replace('\r','\n').Replace("\n","\r\n");

    private static TextBox ReadOnlyText(string text,string name,Font font,bool alwaysFocusable=false)
    {
        var box=new TextBox
        {
            Multiline=true,ReadOnly=true,WordWrap=true,BorderStyle=BorderStyle.None,
            BackColor=Surface,ForeColor=Ink,Font=font,Text=Lines(text),AccessibleName=name,
            Dock=DockStyle.Fill,Margin=Padding.Empty
        };
        // Changing ScrollBars recreates a Win32 edit. Never do it inside
        // WM_CREATE, the DPI pass or a nested layout of the same control.
        bool pending=false;
        void Fit()
        {
            if (pending || !box.IsHandleCreated || !box.Visible) return;
            pending=true;
            box.BeginInvoke(new Action(()=>
            {
                pending=false;
                if (box.IsDisposed || !box.Visible || box.Width<=0 || box.Height<=0) return;
                int lines=box.GetLineFromCharIndex(Math.Max(0,box.TextLength-1))+1;
                Scrolling(box,lines*box.Font.Height>box.Height);
                if (alwaysFocusable) box.TabStop=true;
            }));
        }
        box.HandleCreated+=(_,_)=>{ ThemeScrollBar(box.Handle);Fit(); };
        box.SystemColorsChanged+=(_,_)=>{ if (box.IsHandleCreated) ThemeScrollBar(box.Handle); };
        box.VisibleChanged+=(_,_)=>Fit();
        box.SizeChanged+=(_,_)=>Fit();
        box.TextChanged+=(_,_)=>Fit();
        box.KeyDown+=(_,e)=>
        {
            if (e.KeyData== (Keys.Control|Keys.A)) { box.SelectAll();e.SuppressKeyPress=true; }
        };
        return box;
    }

    // A background check can finish while the user is inspecting the list.
    internal void UpdateMessage(string message,string? details=null)
    {
        summary.Text=Lines(message);
        if (detail!=null && details!=null) detail.Text=Lines(details);
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if (key==Keys.Escape && detail?.Visible==true) { more!.PerformClick();return true; }
        return base.ProcessCmdKey(ref msg,key);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hints.Dispose();
        base.Dispose(disposing);
    }

    internal static bool Ask(IWin32Window owner,string title,string message,string action,
        DialogSubject? subject=null,string? details=null,NoticeKind kind=NoticeKind.Warning)
    {
        using var dialog=new ContentDialog(title,message,action,kind:kind,details:details,subject:subject);
        return dialog.ShowDialog(owner)==DialogResult.OK;
    }

    internal static void Inform(IWin32Window? owner,string title,string message) =>
        ShowNotice(owner,new ContentDialog(title,message,null,kind:NoticeKind.Information));

    internal static void Warn(IWin32Window? owner,string title,string message,string? details=null,DialogSubject? subject=null) =>
        ShowNotice(owner,new ContentDialog(title,message,null,details:details,subject:subject));

    internal static void SheetWarnings(IWin32Window owner,string title,IEnumerable<string> notes)
    {
        var messages=notes.Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
        if (messages.Length==0) return;
        if (messages.Length==1) { Warn(owner,title,messages[0]);return; }
        Warn(owner,title,messages[0],string.Join("\r\n\r\n",messages),
            new DialogSubject($"Замечаний · {messages.Length}","Полный список в подробностях",Symbol.Sheets));
    }

    internal static void Fail(IWin32Window? owner,string title,Exception error) =>
        ShowNotice(owner,DialogProblem.Create(title,error.Message,error));

    internal static void Fail(IWin32Window? owner,string title,string message) =>
        ShowNotice(owner,DialogProblem.Create(title,message));

    internal static void Fail(IWin32Window? owner,string title,string reason,string details,DialogSubject? subject=null) =>
        ShowNotice(owner,new ContentDialog(title,reason,null,kind:NoticeKind.Error,details:details,subject:subject));

    private static void ShowNotice(IWin32Window? owner,ContentDialog dialog)
    {
        using (dialog)
        {
            if (owner==null) { dialog.StartPosition=FormStartPosition.CenterScreen;dialog.ShowDialog(); }
            else dialog.ShowDialog(owner);
        }
    }
}
