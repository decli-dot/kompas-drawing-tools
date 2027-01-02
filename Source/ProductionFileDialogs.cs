using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class DrawingChoiceDialog : ListDialog
{
    internal string? SelectedPath { get; private set; }

    internal DrawingChoiceDialog(string code,string[] paths)
        : base("Сверка спецификаций",new Size(760,430),new Size(540,360),
            code,Symbol.Drawing,"Имя чертежа или часть пути",58)
    {
        var grid=DialogLayout.Table(this,"Чертежи для сверки");
        DialogLayout.Column(grid,"file","Чертёж",42);
        DialogLayout.Column(grid,"folder","Папка",58);
        ShortenFileNames(grid);
        grid.CellFormatting+=(_,e)=>{
            if (e.ColumnIndex!=1 || e.RowIndex<0 || e.Value is not string folder) return;
            int width=grid.Columns[1].Width-e.CellStyle.Padding.Horizontal-grid.Dp(6);
            e.Value=ExportDestination.Compact(folder,value=>TextRenderer.MeasureText(value,grid.Font).Width<=width);
        };
        var accept=new CommandButton("Сверить",style:CommandStyle.Accent) { Enabled=false };
        Attach(grid,accept,"Пропустить");
        ActiveControl=(Control)CancelButton!;
        void SelectPath()
        {
            SelectedPath=grid.SelectedRows.Count==1 ? grid.SelectedRows[0].Tag as string : null;
            accept.Enabled=SelectedPath!=null;
            Note.Text=SelectedPath ?? "Выберите чертёж для сверки со сборкой.";
        }
        void Fill()
        {
            grid.Rows.Clear();
            foreach (string path in paths)
            {
                if (!Matches(path)) continue;
                var row=grid.Rows[grid.Rows.Add(Path.GetFileName(path),Path.GetDirectoryName(path))];
                row.Tag=path;
                row.Cells[0].ToolTipText=row.Cells[1].ToolTipText=path;
            }
            Results(grid.Rows.Count,paths.Length,"Чертежей","Чертежей для сверки нет.");
            grid.CurrentCell=null;
            grid.ClearSelection();
            SelectPath();
        }
        // A name collision always requires a deliberate choice, including after a search.
        grid.SelectionChanged+=(_,_)=>SelectPath();
        grid.CellDoubleClick+=(_,e)=>{ if (e.RowIndex>=0 && e.ColumnIndex>=0) accept.PerformClick(); };
        accept.Click+=(_,_)=>{ if (SelectedPath!=null) DialogResult=DialogResult.OK; };
        QueryChanged+=Fill;
        Shown+=(_,_)=>{ grid.CurrentCell=null;grid.ClearSelection();SelectPath(); };
        Fill();
    }
}

internal sealed class LayoutRecoveryDialog : ListDialog
{
    private sealed class Copy
    {
        internal readonly FileInfo File;
        internal readonly string[] Values;
        internal readonly bool Readable;
        internal readonly string? Revision;

        internal Copy(FileInfo file)
        {
            File=file;
            string date=file.LastWriteTime.ToString("dd.MM.yyyy   HH:mm:ss");
            try
            {
                var data=SheetLayoutFile.Read(file.FullName);
                Revision=data.Revision;
                Values=new[]{date,data.Subset ? "По выбору" : "Вся сборка",data.Items.Length.ToString(),
                    (data.ActiveSheet+1).ToString(),data.Cursor.ToString()};
                Readable=true;
            }
            catch (Exception)
            {
                Values=new[]{date,"Не читается","—","—","—"};
                // A damaged draft can still be removed after confirmation.
                try { Revision=SheetLayoutStorage.Revision(file.FullName); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal string? SelectedPath { get; private set; }

    internal LayoutRecoveryDialog(string product,FileInfo[] files)
        : base("Восстановление раскроя",new Size(744,416),new Size(603,360),
            product,Symbol.Sheets,"Дата, время или состав",56)
    {
        var grid=DialogLayout.Table(this,"Автокопии раскроя");
        DialogLayout.Column(grid,"date","Изменено",32);
        DialogLayout.Column(grid,"scope","Состав",23);
        DialogLayout.Column(grid,"items","Позиций",17);
        DialogLayout.Column(grid,"sheet","Лист",13);
        DialogLayout.Column(grid,"edits","Правок",15);
        var copies=files.Select(file=>new Copy(file)).ToList();
        var delete=new CommandButton("Удалить копию",Glyph.Delete,CommandStyle.Quiet) { AccessibleName="Удалить копию" };
        var restore=new CommandButton("Восстановить",style:CommandStyle.Accent);
        Attach(grid,restore,"Позже",delete);
        Copy? Current()=>grid.CurrentRow?.Tag as Copy;
        void SelectCopy()
        {
            var copy=Current();
            delete.Enabled=copy?.Revision!=null;
            SelectedPath=copy?.Readable==true ? copy.File.FullName : null;
            restore.Enabled=SelectedPath!=null;
            Note.ForeColor=copy?.Readable==false ? Error : Muted;
            Note.Text=copy?.Readable==false ? "Не удалось прочитать эту копию. Проверьте файл или выберите другую дату." :
                "Перед восстановлением проверим развёртки в КОМПАСе.\r\nАвтокопии доступны в меню «Раскрой». Для сохранения проекта нажмите Ctrl+S.";
        }
        void Fill(int index=0)
        {
            grid.Rows.Clear();
            foreach (var copy in copies)
            {
                if (!Matches(copy.Values[0],copy.Values[1],copy.File.Name)) continue;
                var row=grid.Rows[grid.Rows.Add(copy.Values)];
                row.Tag=copy;
                row.Cells[0].ToolTipText=copy.File.FullName;
                if (!copy.Readable) row.Cells[1].Style.ForeColor=Error;
            }
            Results(grid.Rows.Count,copies.Count,"Копий","Сохранённых автокопий нет.");
            if (grid.Rows.Count>0) grid.CurrentCell=grid.Rows[Math.Min(index,grid.Rows.Count-1)].Cells[0];
            SelectCopy();
        }
        grid.CurrentCellChanged+=(_,_)=>SelectCopy();
        grid.CellDoubleClick+=(_,e)=>{ if (e.RowIndex>=0 && e.ColumnIndex>=0) restore.PerformClick(); };
        restore.Click+=(_,_)=>{ if (SelectedPath!=null) DialogResult=DialogResult.OK; };
        delete.Click+=(_,_)=>{
            if (Current() is not Copy copy) return;
            int index=grid.CurrentRow!.Index;
            var file=copy.File;
            if (!ContentDialog.Ask(this,"Удалить автокопию?",
                "Будет удалена только автокопия. Файлы проектов сохранятся.","Удалить",
                new DialogSubject(file.Name,"Автокопия от "+file.LastWriteTime.ToString("dd.MM.yyyy HH:mm:ss"),Symbol.Sheets),
                file.FullName)) return;
            try
            {
                if (copy.Revision==null || !SheetLayoutStorage.Delete(file.FullName,copy.Revision))
                    throw new UserInputException("Копия изменилась или недоступна. Откройте список заново.");
            }
            catch (Exception ex) { ContentDialog.Fail(this,"Не удалось удалить копию",ex);return; }
            copies.Remove(copy);
            if (copies.Count==0) DialogResult=DialogResult.Cancel;
            else Fill(index);
        };
        QueryChanged+=()=>Fill();
        Fill();
    }
}
