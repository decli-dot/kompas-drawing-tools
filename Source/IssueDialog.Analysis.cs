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
    private async Task ChooseAnalysis(AssemblyAnalysis data, bool sessionOnly=false)
    {
        if (pending!=null || readingFiles) return;
        using var form=new Form { StartPosition=FormStartPosition.CenterParent, ShowInTaskbar=false };
        Configure(form,sessionOnly ? "Диагностика приложения" : "Анализ сборки",new Size(920,700),new Size(670,530));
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
        Note(0,"Проверьте и отредактируйте текст. В отчёт попадёт только показанная диагностика" +
            (sessionOnly ? "." : " и отмеченные ниже модели."));
        var preview=new TextBox { Multiline=true, ScrollBars=ScrollBars.Both, WordWrap=false,
            Dock=DockStyle.Fill, BackColor=Input, ForeColor=Ink, Font=Small, AcceptsReturn=true,
            AccessibleName="Текст анализа", MaxLength=ReportAttachment.Limit, Margin=new Padding(16,0,16,0),
            Text=data.Text };
        preview.Select(0,0);
        grid.Controls.Add(preview,0,1);
        Note(2,data.Models.Count==0 ? "Нет отдельных сохранённых M3D с замечаниями. Файлы можно добавить вручную." :
            $"Проблемные детали · {data.Models.Count}. Отметьте файлы для передачи автору через FormSubmit.");
        var list=new SquareListView { View=View.Details, FullRowSelect=true, CheckBoxes=true,
            AccessibleName="Детали с замечаниями", Dock=DockStyle.Fill, BackColor=Input, ForeColor=Ink,
            ShowItemToolTips=true, Margin=new Padding(16,0,16,0), HeaderStyle=ColumnHeaderStyle.Nonclickable };
        list.Columns.Add("Позиция в отчёте");
        list.Columns.Add("Файл целиком");
        list.SizeChanged+=(_,_)=>{
            int width=Math.Max(1,list.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-3);
            list.Columns[0].Width=width*2/5;
            list.Columns[1].Width=width-list.Columns[0].Width;
        };
        foreach (var file in data.Models)
            list.Items.Add(new ListViewItem(new[]{file.Label,Path.GetFileName(file.Path)}) { ToolTipText=file.Path });
        grid.Controls.Add(list,0,3);
        Note(4,"В копиях заменим обозначения и наименования. Для БЧ сохраним название. Проверьте геометрию, авторство и текст. Предел вложений 10 МБ.");
        if (sessionOnly)
            for (int i=2;i<=4;i++) grid.RowStyles[i]=new RowStyle(SizeType.Absolute,0);
        var add=new CommandButton("Добавить в отчёт",style:CommandStyle.Accent){DialogResult=DialogResult.OK};
        var cancel=new CommandButton("Отмена"){DialogResult=DialogResult.Cancel};
        form.CancelButton=cancel;
        grid.Controls.Add(AboutDialog.Actions(add,cancel),0,5);
        preview.TextChanged+=(_,_)=>add.Enabled=!string.IsNullOrWhiteSpace(preview.Text);
        if (form.ShowDialog(this)!=DialogResult.OK || IsDisposed) return;
        var selected=data.Models.Where((_,i)=>list.Items[i].Checked).ToArray();
        privateNames.Include(data);
        if (await AddPrivateFiles(selected.Select(f => f.Path).ToArray(), preview.Text, selected) &&
            string.IsNullOrWhiteSpace(message.Text))
            message.Text=sessionOnly ? "Прошу проверить работу приложения. Диагностика приложена." :
                "Прошу проверить работу с составом изделия. Диагностика приложена.";
    }
}
