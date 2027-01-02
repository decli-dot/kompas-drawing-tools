using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckContentNotices()
    {
        const string title="Не удалось сохранить раскрой";
        string path=@"\\files\Примеры\"+new string('А',92)+@"\Лоток & опора.dxf";
        string raw="Файл занят другим процессом. «"+path+"»\nПовторите позже.";
        var failure=new IOException(raw,unchecked((int)0x80070020));
        using (var dialog=DialogProblem.Create(title,raw,failure))
        {
            string copied="";
            dialog.CopyText=text=>copied=text;
            dialog.Opacity=0;
            dialog.Show();
            Application.DoEvents();
            var controls=Descendants(dialog).ToArray();
            CommandButton Action(string name)=>controls.OfType<CommandButton>().Single(b=>b.AccessibleName==name);
            TextBox Page()=>controls.OfType<TextBox>().Single(t=>t.Visible);
            var close=(CommandButton)dialog.CancelButton!;
            Check(dialog.AcceptButton==close && dialog.ActiveControl==close && dialog.Text=="Ошибка" &&
                Page().Text.Contains("Файл занят") && controls.Any(c=>c.Visible && c.Text=="Лоток & опора.dxf") &&
                !controls.Any(c=>c.Visible && c.Text.Contains(path)),"Show the reason and file name, not a technical path");
            Action("Копировать путь").PerformClick();
            Check(copied==path,"Copy the original UNC path independent of abbreviation");
            Action("Подробности").PerformClick();
            Check(Page().ReadOnly && Page().Text==raw.Replace("\n","\r\n"),"Keep all technical details and line breaks");
            Action("Копировать текст").PerformClick();
            Check(copied==Page().Text,"Copy the visible error details without modifying the clipboard in tests");
            Action("Назад").PerformClick();
            var normal=dialog.Size;
            foreach (var size in new[]{dialog.MinimumSize,normal})
            {
                dialog.Size=size;
                Application.DoEvents();
                Check(controls.OfType<CommandButton>().Where(c=>c.Visible).All(b=>b.Parent!.ClientRectangle.Contains(b.Bounds)) &&
                    Page().Visible && Page().Height>=Page().Font.Height && !Page().Text.Contains(path),
                    "Resizing lost the safe summary or clipped a visible action");
            }
        }

        // Repeated creation exercises DPI layout, including the native edit handle.
        using (var prompt=new ContentDialog("Удалить набор?","Шаблоны останутся в каталоге.","Удалить набор",
            subject:new DialogSubject(new string('Н',110),"Фильтры",Symbol.Bookmark)) { Opacity=0 })
        {
            prompt.Show();
            Application.DoEvents();
            var controls=Descendants(prompt).ToArray();
            Check(prompt.ActiveControl==prompt.CancelButton && prompt.AcceptButton==prompt.CancelButton &&
                controls.Any(t=>t.Visible && t.Text.Contains("останутся")),"Keep the consequence and safe action visible");
            controls.OfType<CommandButton>().Single(b=>b.AccessibleName=="Подробности").PerformClick();
            Check(controls.OfType<TextBox>().Single(t=>t.Visible).Text.Contains(new string('Н',110)),
                "Show the whole long name before deleting");
        }
        using (var shortWarning=DialogProblem.Create("Проверьте фильтр","Выберите тип изделия.",
            new UserInputException("Выберите тип изделия.")))
        {
            Check(shortWarning.Text=="Предупреждение" &&
                Descendants(shortWarning).OfType<CommandButton>().Single().DialogResult==DialogResult.Cancel,
                "No empty details page for a single validation message");
        }
        using (var technical=DialogProblem.Create("Не удалось прочитать модель","HRESULT 0x80004005"))
            Check(Descendants(technical).OfType<TextBox>().Any(t=>t.Text=="HRESULT 0x80004005"),"Preserve a bare diagnostic");
        foreach (var answer in new[]{DialogResult.Yes,DialogResult.OK,DialogResult.Cancel})
        {
            using var conflict=ProductionDialog.ExistingFiles(@"D:\Набор",new[]{@"D:\Набор\Лист.dxf",@"D:\Набор\Лист.frw"});
            conflict.Opacity=0;
            conflict.Show();
            Application.DoEvents();
            var buttons=Descendants(conflict).OfType<CommandButton>().ToArray();
            var choice=buttons.Single(b=>b.DialogResult==answer);
            Check(choice.Text==(answer==DialogResult.Yes ? "Заменить" :
                answer==DialogResult.OK ? "Сохранить обе версии" : "Отмена"),"Conflict choice mapped to wrong result");
            buttons.Single(b=>b.AccessibleName=="Подробности").PerformClick();
            var files=Descendants(conflict).OfType<TextBox>().Single(t=>t.Visible);
            Check(files.Text.Contains("Лист.dxf") && files.Text.Contains("Лист.frw"),"Review files before replacing");
            buttons.Single(b=>b.AccessibleName=="Назад").PerformClick();
            choice.PerformClick();
            Check(conflict.DialogResult==answer,"Lost choice after reviewing names");
        }
        Console.WriteLine("PASS: error and warning cards, exact copies, safe focus, long names, disclosure and all conflict outcomes.");
    }
}
