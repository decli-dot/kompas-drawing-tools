using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal abstract class ExportWindow : Form
{
    protected readonly Panel BodyPanel = new() { Dock=DockStyle.Fill, BackColor=Surface, Margin=Padding.Empty };
    protected readonly CommandButton Apply;
    protected readonly CommandButton Cancel = new("Отмена") { DialogResult=DialogResult.Cancel };
    protected readonly CommandButton More = new("",style:CommandStyle.Quiet) { Visible=false, IconColor=Blue };
    protected readonly ToolTip Hints=new() { ShowAlways=true, AutoPopDelay=12000 };

    protected ExportWindow(string title,Size size,Size minimum,string action)
    {
        Configure(this,title,size,minimum);
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=MaximizeBox=MinimizeBox=false;
        Apply=new CommandButton(action,style:CommandStyle.Accent);
        DialogLayout.Mount(this,BodyPanel,More,Apply,Cancel);
        AcceptButton=Apply;
        CancelButton=Cancel;
    }

    // A window can also be hosted by an external message loop without a
    // WindowsFormsSynchronizationContext. Always post results to its own handle.
    internal static void ReadOnWorker<T>(Control owner,Func<T> read,Action<T> show,Action<Exception> failed,
        CancellationToken token=default)
    {
        _=Task.Run(()=>
        {
            if(token.IsCancellationRequested) return;
            T value=default!;
            Exception? error=null;
            try { value=read(); }
            catch(Exception ex) { error=ex; }
            if(token.IsCancellationRequested || !owner.IsHandleCreated) return;
            void Finish()
            {
                if(token.IsCancellationRequested || owner.IsDisposed || owner.Disposing) return;
                if(error!=null) { failed(error);return; }
                try { show(value); }
                catch(Exception ex) { failed(ex); }
            }
            try { owner.BeginInvoke(new Action(Finish)); }
            catch(InvalidOperationException) when(owner.IsDisposed || owner.Disposing || !owner.IsHandleCreated) { }
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Hints.Dispose();
        base.Dispose(disposing);
    }
}
