using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static partial class ProductionDialog
{
    internal static Form ConfirmExport(string folder,ExportTargets plan)
    {
        string info=string.Join("\r\n\r\n",plan.Preserved);
        if (plan.Existing.Count==0)
            return new ContentDialog("Совпадают имена файлов",
                "Не удалось подтвердить, что файлы относятся к тем же позициям. Сохраним новые с номером, прежние останутся на месте.",
                "Сохранить обе версии",dialogWidth:584,details:info,caption:"Повторная выгрузка",
                subject:new DialogSubject($"Новые имена · {plan.Preserved.Count}",folder,Symbol.Folder,folder));
        return ExistingFiles(folder,plan.Existing,plan.ReadExisting,
            string.Join("\r\n\r\n",plan.Replacements),info,plan.Preserved.Count);
    }

    internal static Form ExistingFiles(string folder,IReadOnlyCollection<string> files,
        Action<CancellationToken>? readExisting=null,string matches="",string preserved="",int kept=0)
    {
        string root=folder.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        string list=folder+"\r\n\r\n"+string.Join("\r\n",files.Select(path=>
            path.StartsWith(root,StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path));
        if (matches.Length>0) list="К замене\r\n"+matches;
        if (kept>0) list+="\r\n\r\nСохраним отдельно\r\n"+preserved;
        string ready="Можно заменить проверенные файлы или сохранить новые с номером."+
            (kept>0 ? $"\r\nОтдельно сохраним ещё {kept} поз. с совпавшим именем." : "");
        var form=new ContentDialog("Файлы уже существуют",readExisting==null ? ready :
            "Проверяем файлы перед заменой…\r\nУже можно сохранить обе версии или отменить выгрузку.",
            "Сохранить обе версии","Заменить",dialogWidth:584,details:list,caption:"Повторная выгрузка",
            subject:new DialogSubject($"Совпадений · {files.Count}",folder,Symbol.Folder,folder));
        var replace=form.Alternative!;
        replace.DialogResult=DialogResult.Yes;
        if (readExisting==null) return form;

        // Cancelling and keeping both versions need no read access to old files.
        var request=new CancellationTokenSource();
        var token=request.Token;
        replace.Enabled=false;
        form.Shown+=(_,_)=>ExportWindow.ReadOnWorker(form,()=>
        {
            readExisting(token);
            return true;
        },_=>{
            form.UpdateMessage(ready);
            replace.Enabled=true;
        },error=>form.UpdateMessage("Не удалось проверить файлы для замены.\r\nСохраните обе версии или проверьте файлы.",
            error.Message+"\r\n\r\n"+list),token);
        void StopReading(object? sender,EventArgs args)
        {
            form.Disposed-=StopReading;
            request.Cancel();
            request.Dispose();
        }
        form.Disposed+=StopReading;
        return form;
    }

    internal static string? ChooseDrawing(Control owner, string code, string[] paths)
    {
        using var form=new DrawingChoiceDialog(code,paths);
        return form.ShowDialog(owner)==DialogResult.OK ? form.SelectedPath : null;
    }

    internal static string? Recovery(Control owner,string product,FileInfo[] files)
    {
        using var form=new LayoutRecoveryDialog(product,files);
        return form.ShowDialog(owner)==DialogResult.OK ? form.SelectedPath : null;
    }

    internal static DialogResult Compare(Control owner, AssemblyVersion before, List<AssemblyVersion.Change> changes, int available)
    {
        using var form = Comparison(before, changes, available);
        return form.ShowDialog(owner);
    }

    internal static Form Comparison(AssemblyVersion before, List<AssemblyVersion.Change> changes, int available)
    {
        var form=new ListDialog("Сравнение версий",new Size(895,556),new Size(625,420),
            before.Product,Symbol.Layers,"Обозначение, наименование или изменение",58);
        var grid=DialogLayout.Table(form,"Изменения в составе изделия",wrap:true);
        DialogLayout.Column(grid,"type","Изменение",19);
        DialogLayout.Column(grid,"code","Обозначение",23);
        DialogLayout.Column(grid,"name","Наименование",23);
        DialogLayout.Column(grid,"note","Подробности",35);
        var changed=new CommandButton("Выгрузить только изменения",style:CommandStyle.Accent)
            { DialogResult=DialogResult.Yes,Enabled=available>0 };
        var all=new CommandButton("Выгрузить всё") { DialogResult=DialogResult.OK };
        form.Attach(grid,changed,"Закрыть",alternative:all);
        form.AcceptButton=null;
        form.ActiveControl=(Control)form.CancelButton!;
        void Fill()
        {
            object? selected=grid.CurrentRow?.Tag;
            DataGridViewRow? keep=null;
            grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
            grid.Rows.Clear();
            foreach (var change in changes)
            {
                if (!form.Matches(change.Entry.Code,change.Entry.Name,change.Label,change.Details)) continue;
                var row=grid.Rows[grid.Rows.Add(change.Label,change.Entry.Code,change.Entry.Name,change.Details)];
                row.Tag=change;
                if (change==selected) keep=row;
                var style=row.Cells[0].Style;
                style.Font=Strong;
                style.ForeColor=SystemInformation.HighContrast ? Ink : change.Type switch
                {
                    AssemblyVersion.Kind.Added=>Positive,
                    AssemblyVersion.Kind.Removed=>Error,
                    AssemblyVersion.Kind.Quantity=>Blue,
                    _=>Warning
                };
            }
            grid.SizeContent();
            if (keep!=null) grid.CurrentCell=keep.Cells[0];
            else grid.ClearSelection();
            form.Results(grid.Rows.Count,changes.Count,"Изменений","Состав, геометрия и настройки совпадают.");
            form.Note.Text=$"Версия от {before.Created}   ·   Изменений к выгрузке {available}\r\n"+
                (form.Query.Length==0 ? "Учитывается новое общее количество. Ранее выгруженные файлы останутся в папке." :
                    "Поиск влияет только на список. Обе команды выгрузки учитывают и скрытые позиции.");
        }
        form.QueryChanged+=Fill;
        Fill();
        return form;
    }
}
