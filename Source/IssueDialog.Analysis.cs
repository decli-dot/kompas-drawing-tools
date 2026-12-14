using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class IssueDialog
{
    private readonly CommandButton analyze=new("Анализ сборки…");
    private async Task ChooseAnalysis(AssemblyAnalysis data)
    {
        if (pending!=null || readingFiles) return;
        using var form=new Form { StartPosition=FormStartPosition.CenterParent, ShowInTaskbar=false };
        Configure(form,"Анализ сборки",new Size(920,700),new Size(670,530));
        var grid=Grid(1,6);
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,60));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute,46));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,40));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute,62));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute,64));
        form.Controls.Add(grid);
        void Note(int row,string text)
        {
            var label=Caption(text,Body);
            label.Margin=new Padding(16,0,16,0);
            grid.Controls.Add(label,0,row);
        }
        Note(0,"Проверьте и при необходимости отредактируйте текст. В отчёт попадёт только показанный текст анализа и отмеченные ниже модели.");
        var preview=new TextBox { Multiline=true, ScrollBars=ScrollBars.Both, WordWrap=false,
            Dock=DockStyle.Fill, BackColor=Input, ForeColor=Ink, Font=Small, AcceptsReturn=true,
            AccessibleName="Текст анализа", MaxLength=ReportAttachment.Limit, Margin=new Padding(16,0,16,0),
            Text=data.Text };
        preview.Select(0,0);
        grid.Controls.Add(preview,0,1);
        Note(2,data.Models.Count==0 ? "Нет отдельных сохранённых M3D с замечаниями. Файлы можно добавить вручную." :
            $"Проблемные детали · {data.Models.Count}. Отметьте файлы для передачи автору через FormSubmit.");
        var list=new ListView { View=View.Details, FullRowSelect=true, CheckBoxes=true,
            AccessibleName="Детали с замечаниями", Dock=DockStyle.Fill, BackColor=Input, ForeColor=Ink,
            ShowItemToolTips=true, Margin=new Padding(16,0,16,0), HeaderStyle=ColumnHeaderStyle.Nonclickable };
        list.Columns.Add("Позиция в отчёте",310);
        list.Columns.Add("Файл целиком",510);
        foreach (var file in data.Models)
            list.Items.Add(new ListViewItem(new[]{file.Label,Path.GetFileName(file.Path)}) { ToolTipText=file.Path });
        grid.Controls.Add(list,0,3);
        Note(4,"В M3D могут быть все исполнения, другие тела, ссылки и данные автора. Общий предел вложений 10 МБ. Добавление в отчёт ничего не отправляет.");
        var add=new CommandButton("Добавить в отчёт",style:CommandStyle.Accent){DialogResult=DialogResult.OK};
        var cancel=new CommandButton("Отмена"){DialogResult=DialogResult.Cancel};
        form.CancelButton=cancel;
        grid.Controls.Add(AboutDialog.Actions(add,cancel),0,5);
        preview.TextChanged+=(_,_)=>add.Enabled=!string.IsNullOrWhiteSpace(preview.Text);
        if (form.ShowDialog(this)!=DialogResult.OK || IsDisposed) return;
        var selected=data.Models.Where((_,i)=>list.Items[i].Checked).ToArray();
        string text=preview.Text;
        if (await AddFilesAsync(current=>AssemblyAnalysis.Attach(current,text,selected)) &&
            string.IsNullOrWhiteSpace(message.Text))
            message.Text="Прошу проверить работу с составом изделия. Диагностика приложена.";
    }
}
