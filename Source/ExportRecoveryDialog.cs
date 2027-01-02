using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Keep full paths out of the explanation. The selected component and the Explorer
// target are shared by the summary and the two selectable, read-only path fields.
internal sealed class ExportRecoveryDialog : ExportWindow
{
    private readonly (ComponentRow Part,ExportRecovery File)[] items;
    private readonly Label title=DialogLayout.Heading("",Symbol.Warning,Warning);
    private readonly Label reason=Caption("",Body);
    private readonly Label part=Caption("",Strong);
    private readonly Label state=Caption("",Small,Muted);
    private readonly Label index=Caption("",Small,Muted);
    private readonly CommandButton previous=CommandButton.SheetArrow(false,"Предыдущая деталь");
    private readonly CommandButton next=CommandButton.SheetArrow(true,"Следующая деталь");
    private readonly TableLayoutPanel summary=Grid(1,4),details=Grid(1,5);
    private readonly TextBox output=new() { ReadOnly=true },backup=new() { ReadOnly=true };
    private int current;

    internal ExportRecoveryDialog((ComponentRow Part,ExportRecovery File)[] entries)
        : base("Экспорт заготовок",new Size(540,282),new Size(454,322),"Показать в папке")
    {
        items=entries;
        BodyPanel.Padding=new Padding(22,14,22,18);
        var body=Grid(1,2);
        Rows(body,0,68);
        BodyPanel.Controls.Add(body);
        var top=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty };
        top.Controls.AddRange(new Control[]{summary,details});
        body.Controls.Add(top,0,0);
        Rows(summary,45,24,24,0);
        summary.Controls.Add(title,0,0);
        summary.Controls.Add(reason,0,1);
        summary.Controls.Add(Caption("Повторите выгрузку в пустую папку.",Body),0,2);
        Rows(details,20,30,24,30,0);
        AddPath(0,"Файл выгрузки",output);
        AddPath(2,"Резервная копия",backup);

        var card=DialogLayout.Card(Symbol.Drawing,part,state);
        body.Controls.Add(card,0,1);
        var nav=Grid(3,1);
        nav.Dock=DockStyle.Right;
        nav.Width=128;
        nav.Padding=new Padding(0,7,0,7);
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,34));
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(nav,34);
        index.TextAlign=ContentAlignment.MiddleCenter;
        previous.Dock=next.Dock=DockStyle.Fill;
        nav.Controls.Add(previous,0,0);
        nav.Controls.Add(index,1,0);
        nav.Controls.Add(next,2,0);
        card.Controls.Add(nav);
        previous.Click+=(_,_)=>SelectItem(current-1);
        next.Click+=(_,_)=>SelectItem(current+1);
        Hints.SetToolTip(previous,previous.AccessibleName);
        Hints.SetToolTip(next,next.AccessibleName);
        nav.Visible=entries.Length>1;

        More.Visible=true;
        More.Click+=(_,_)=>ShowPaths(!details.Visible);
        Apply.Icon=Symbol.OpenFolder;
        Apply.Click+=(_,_)=>Locate();
        Cancel.Text="Закрыть";
        AcceptButton=CancelButton=Cancel;
        Shown+=(_,_)=>Cancel.Focus();
        SelectItem(0);
        ShowPaths(false);
    }

    private void AddPath(int row,string caption,TextBox box)
    {
        var field=Grid(2,1);
        field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(field,38);
        var label=Caption(caption,Small,Muted);
        field.Controls.Add(new InputField(box,caption),0,0);
        box.Font=Small;
        var copy=new CommandButton("",style:CommandStyle.Quiet)
        {
            Icon=Symbol.Copy,IconColor=Blue,AccessibleName="Копировать путь · "+caption,
            Dock=DockStyle.Fill,Margin=new Padding(6,0,0,0)
        };
        Hints.SetToolTip(copy,"Копировать путь");
        var feedback=new Timer { Interval=2200 };
        void Reset()
        {
            feedback.Stop();
            label.Text=caption;
            copy.Enabled=box.Enabled;
        }
        feedback.Tick+=(_,_)=>Reset();
        copy.Disposed+=(_,_)=>feedback.Dispose();
        box.GotFocus+=(_,_)=>FitPath(box);
        box.LostFocus+=(_,_)=>FitPath(box);
        box.SizeChanged+=(_,_)=>FitPath(box);
        box.TextChanged+=(_,_)=>Reset();
        box.EnabledChanged+=(_,_)=>Reset();
        copy.Click+=(_,_)=>
        {
            if (FullPath(box) is not string path || !SupportMail.Copy(this,path)) return;
            SetLiveText(label,caption+"  ·  Скопировано");
            feedback.Stop();
            feedback.Start();
        };
        field.Controls.Add(copy,1,0);
        details.Controls.Add(label,0,row);
        details.Controls.Add(field,0,row+1);
    }

    private void SelectItem(int position)
    {
        if ((uint)position>=(uint)items.Length) return;
        current=position;
        var (row,file)=items[current];
        title.Text=file.Format=="IGES" ? "Проверьте файлы детали" : "DXF и FRW могут не совпадать";
        SetLiveText(reason,file.Reason,true);
        string name=string.Join("  ·  ",new[]{row.ExportMarking,row.DisplayName}.Where(s=>!string.IsNullOrWhiteSpace(s)));
        part.Text=name.Length==0 ? Path.GetFileName(file.FileName) : name;
        part.AccessibleName=part.Text;
        Hints.SetToolTip(part,part.Text);
        state.Text=file.Backup==null ? "Резервной копии нет" : $"Резервная копия {file.Format} сохранена";
        index.Text=$"{current+1} / {items.Length}";
        CommandButton.UpdateArrows(previous,next,current,items.Length);
        Apply.AccessibleDescription=file.Backup==null ? "Выделить файл выгрузки в Проводнике" :
            "Выделить резервную копию в Проводнике";
        Hints.SetToolTip(Apply,Apply.AccessibleDescription);
        backup.Enabled=file.Backup!=null;
        if (details.Visible) RevealNames();
    }

    private void ShowPaths(bool show)
    {
        details.Visible=show;
        summary.Visible=!show;
        DialogLayout.DetailsButton(More,Hints,show);
        if (show) RevealNames();
    }

    private void RevealNames()
    {
        FitPath(output);
        FitPath(backup);
    }

    private string? FullPath(TextBox box) => box==output ? items[current].File.FileName : items[current].File.Backup;

    private void FitPath(TextBox box)
    {
        if (box.Width<=0) return;
        string full=FullPath(box) ?? "Нет";
        Hints.SetToolTip(box,full);
        box.AccessibleDescription=full;
        box.Text=box.Focused ? full : ExportDestination.Compact(full,
            s=>TextRenderer.MeasureText(s,box.Font).Width+box.Dp(4)<=box.Width);
        if (box.Focused) box.SelectAll();
    }

    private void Locate()
    {
        var path=items[current].File.Location;
        ReadOnWorker(this,()=>File.Exists(path),exists=>
        {
            if (items[current].File.Location!=path) return;
            if (exists)
            {
                Process.Start(ExplorerCommand(path))?.Dispose();
                return;
            }
            ContentDialog.Warn(this,"Файл недоступен","Файл перемещён или папка недоступна. Проверьте путь в подробностях.");
        },ex=>ContentDialog.Fail(this,"Не удалось открыть папку",ex));
    }

    internal static ProcessStartInfo ExplorerCommand(string path)
    {
        string explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        return new ProcessStartInfo(explorer,"/select,\""+path+"\"") { UseShellExecute=false };
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if (details.Visible && key==Keys.Escape) { ShowPaths(false);More.Focus();return true; }
        if (!output.Focused && !backup.Focused && key is Keys.Left or Keys.Right)
        {
            SelectItem(current+(key==Keys.Left ? -1 : 1));
            return true;
        }
        return base.ProcessCmdKey(ref msg,key);
    }
}
