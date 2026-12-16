using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static partial class ProductionDialog
{
    internal static Form Window(string title,int width,int height) => new Form
    {
        Text=title, Font=Body, Icon=AppIcon, ClientSize=new Size(width,height), BackColor=Surface, ForeColor=Ink,
        FormBorderStyle=FormBorderStyle.FixedDialog, AutoScaleMode=AutoScaleMode.Dpi,
        StartPosition=FormStartPosition.CenterParent, ShowInTaskbar=false, MaximizeBox=false, MinimizeBox=false
    };

    // Scale the whole layout once. Scaling the empty form in Window() before
    // adding its children leaves all SetBounds coordinates at 96 dpi.
    private static Form ScaleWindow(Form form)
    {
        float scale=form.Dp(96)/96f;
        if (scale!=1)
        {
            var client=form.ClientSize;
            foreach (var table in form.Controls.OfType<DataGridView>())
                foreach (DataGridViewColumn column in table.Columns)
                    if (column.AutoSizeMode!=DataGridViewAutoSizeColumnMode.Fill)
                        column.Width=(int)Math.Round(column.Width*scale);
            form.Scale(new SizeF(scale,scale));
            form.ClientSize=new Size(form.Dp(client.Width),form.Dp(client.Height));
        }
        form.Load+=(_,_)=>FitFonts(form,true);
        form.DpiChanged+=(_,_)=>form.BeginInvoke(new Action(()=>{ if (!form.IsDisposed) FitFonts(form); }));
        return form;
    }

    private static Label Caption(Form form,string text,int y,Font font, int height = 28)
    {
        var label = new Label { Text=text,Font=font,ForeColor=font == Small ? Muted : Ink,
            TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true };
        label.SetBounds(22,y,form.ClientSize.Width-44,height);
        form.Controls.Add(label);
        return label;
    }
    private static CommandButton Button(Form form,string text,int x,int width,DialogResult result,bool primary = false)
    {
        var b = new CommandButton(text,style:primary ? CommandStyle.Accent : CommandStyle.Standard) { DialogResult=result };
        b.SetBounds(x,form.ClientSize.Height-54,width,34);
        form.Controls.Add(b);
        return b;
    }

    internal static Form ExistingFiles(string folder, IReadOnlyCollection<string> files)
    {
        const int width = 564;
        int prefix = folder.TrimEnd(Path.DirectorySeparatorChar).Length + 1;
        var form = Window("Повторная выгрузка", width, 392);
        Caption(form, "Файлы уже существуют", 12, Section, 32);
        Caption(form, $"Выберите действие для всех совпадений ({files.Count})", 44, Body);
        var names = new TextBox
        {
            ReadOnly = true, Multiline = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Папка и существующие файлы", Font = Small, BackColor = Input,
            BorderStyle = BorderStyle.FixedSingle, ForeColor = Ink,
            Text = folder + "\r\n\r\n" + string.Join("\r\n", files.Select(path => path.Substring(prefix)))
        };
        names.SetBounds(22, 79, width - 44, 114);
        form.Controls.Add(names);
        void Choice(string text, int y, DialogResult answer)
        {
            var button = new CommandButton(text) { DialogResult = answer };
            button.SetBounds(22, y, width - 44, 42);
            form.Controls.Add(button);
        }
        Choice("Заменить перечисленные файлы", 208, DialogResult.Yes);
        Choice("Сохранить обе версии · добавить (1), (2)…", 257, DialogResult.OK);
        var cancel = Button(form, "Отмена", width - 136, 114, DialogResult.Cancel);
        var hint = Caption(form, "При отмене выгрузка не начнётся.", 340, Small);
        hint.Width = width - 178;
        form.CancelButton = form.AcceptButton = cancel;
        form.ActiveControl = cancel;
        return ScaleWindow(form);
    }

    internal static void Settings(Control owner,ProductionOptions options)
    {
        using var form=Window("Настроить выгрузку",624,610);
        Caption(form,"Папки внутри изделия",12,Section);
        Caption(form,"Выберите уровни слева направо. «Нет» пропускает уровень.",42,Small);
        var example=Caption(form,"",110,Small);
        var levels=new ComboBox[3];
        void Update()
        {
            var segments=levels.Where(c=>c!=null && c.SelectedIndex>0).Select(c=>c.SelectedIndex).Distinct()
                .Select(i=>new[]{"","DXF","08Х18Н10","Лист 3"}[i]);
            example.Text=@"Изделие   \   "+string.Join(@"   \   ",segments.Concat(new[]{"Файл.dxf"}));
        }
        for(int i=0;i<3;i++)
        {
            var c=levels[i]=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Уровень папки "+(i+1) };
            c.Items.AddRange(ProductionOptions.Names);
            c.SetBounds(22+i*196,76,187,30);
            c.SelectedIndex=options.Levels[i];
            c.SelectedIndexChanged+=(_,_)=>Update();
            form.Controls.Add(c);
        }
        Update();
        Caption(form,"При выгрузке",143,Section);
        OptionCheck Option(string name,bool initial,int y)
        {
            var check=new OptionCheck(name){ Dock=DockStyle.None,Checked=initial };
            check.SetBounds(22,y,450,30);form.Controls.Add(check);return check;
        }
        var full=Option("Отчёт ПДО в Excel при полной выгрузке",options.FullWorkbook,177);
        var stock=Option("Ведомость в Excel при выборочной выгрузке",options.Workbook,209);
        var cards=Option("Карты гибов в PDF",options.Cards,241);
        var size=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Формат карты гибов"};
        size.Items.AddRange(new object[]{"А4","А3"});size.SelectedIndex=options.A3 ? 1:0;
        size.SetBounds(491,242,108,30);form.Controls.Add(size);
        var report=Option("Отчёт о проверке в PDF",options.Report,273);
        var version=Option("Сохранять версии после полной выгрузки и изменений",options.Versions,305);
        Caption(form,"Раскрой заготовок",340,Section);
        NumericUpDown Allowance(string name,int x,double value)
        {
            var label=Caption(form,name,372,Body);
            label.SetBounds(x,372,282,26);
            var input=new NumericUpDown { AccessibleName=name, DecimalPlaces=1, Increment=.1m,
                Minimum=0, Maximum=1000, Value=(decimal)value, TextAlign=HorizontalAlignment.Right };
            input.SetBounds(x,402,135,28);
            form.Controls.Add(input);
            return input;
        }
        var gap=Allowance("Зазор между деталями листа, мм",22,options.SheetGap);
        var kerf=Allowance("Пропил между отрезками трубы, мм",318,options.Kerf);
        var cutouts=Option("Размещать детали в вырезах других деталей",options.UseCutouts,435);
        var sheetDxf=Option("Выгружать раскрой в DXF (1:1, по файлу на лист)",options.SheetDxf,467);
        var autosave=Option("Автосохранение раскроя при ручной правке",options.LayoutAutosave,499);
        Caption(form,"По краям листа оставляем по 5 мм. Для труб длиннее 6 м берём хлысты 12 м.",529,Small,24);
        form.CancelButton=Button(form,"Отмена",357,104,DialogResult.Cancel);
        form.AcceptButton=Button(form,"Применить",471,130,DialogResult.OK,true);
        if(ScaleWindow(form).ShowDialog(owner)!=DialogResult.OK)return;
        options.Levels=levels.Select(c=>c.SelectedIndex).ToArray();
        options.FullWorkbook=full.Checked;options.Workbook=stock.Checked;options.Cards=cards.Checked;options.Report=report.Checked;
        options.SheetGap=(double)gap.Value;options.Kerf=(double)kerf.Value;
        options.UseCutouts=cutouts.Checked;
        options.SheetDxf=sheetDxf.Checked;
        options.LayoutAutosave=autosave.Checked;
        options.Versions=version.Checked;options.A3=size.SelectedIndex==1;
    }

    internal static string? ChooseDrawing(Control owner, string code, string[] paths)
    {
        using var form = Window("Сверка спецификаций", 680, 320);
        Caption(form, code, 14, Section, 32);
        Caption(form, "Найдено несколько чертежей. Выберите файл для сверки со сборкой.", 48, Body);
        var list = new ListBox { IntegralHeight = false, HorizontalScrollbar = true,
            AccessibleName = "Чертежи для сверки", Font = Body, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Subtle, ForeColor = Ink };
        list.SetBounds(22, 86, 636, 152);
        form.Controls.Add(list);
        list.Items.AddRange(paths);
        form.CancelButton = Button(form, "Пропустить", 358, 140, DialogResult.Cancel);
        var accept = Button(form, "Сверить", 508, 150, DialogResult.OK, true);
        form.AcceptButton = accept;
        accept.Enabled = false;
        list.SelectedIndexChanged += (_, _) => accept.Enabled = list.SelectedIndex >= 0;
        return ScaleWindow(form).ShowDialog(owner) == DialogResult.OK ? list.SelectedItem as string : null;
    }

    internal static string? Recovery(Control owner,string product,FileInfo[] files)
    {
        using var form=Window("Восстановление раскроя",600,308);
        Caption(form,product,14,Section,32);
        Caption(form,"Выберите автокопию. Перед восстановлением проверим развёртки в КОМПАСе.",48,Body);
        var list=new ListBox { IntegralHeight=false,AccessibleName="Автокопии раскроя",Font=Body,
            BorderStyle=BorderStyle.FixedSingle,BackColor=Subtle,ForeColor=Ink };
        list.SetBounds(22,86,556,116);
        form.Controls.Add(list);
        var copies=files.ToList();
        foreach (var entry in copies)
        {
            string label=entry.LastWriteTime.ToString("dd.MM.yyyy   HH:mm:ss");
            try
            {
                var file=SheetLayoutFile.Read(entry.FullName);
                label+="      "+(file.Subset ? "По выбору" : "Вся сборка")+
                    $"    ·    позиций {file.Items.Length}    ·    лист № {file.ActiveSheet+1}    ·    правок {file.Cursor}";
            }
            catch (Exception) { label+="      Не удалось прочитать копию"; }
            list.Items.Add(label);
        }
        list.SelectedIndex=0;
        Caption(form,"Копии доступны в меню «Раскрой». Чтобы сохранить проект, нажмите Ctrl + S.",207,Small,38);
        var delete=Button(form,"Удалить копию",22,148,DialogResult.None);
        form.CancelButton=Button(form,"Позже",299,106,DialogResult.Cancel);
        form.AcceptButton=Button(form,"Восстановить",415,163,DialogResult.OK,true);
        list.MouseDoubleClick+=(_,e)=>{ if (list.IndexFromPoint(e.Location)>=0) form.DialogResult=DialogResult.OK; };
        delete.Click+=(_,_)=>{
            int i=list.SelectedIndex;
            if (i<0 || !ContentDialog.Ask(form,"Удалить автокопию?",
                "Автокопия от "+copies[i].LastWriteTime.ToString("dd.MM.yyyy HH:mm:ss")+" будет удалена. Файлы проектов сохранятся.","Удалить")) return;
            try { copies[i].Delete(); }
            catch (Exception ex) { ContentDialog.Inform(form,"Не удалось удалить копию",ex.Message);return; }
            copies.RemoveAt(i);
            list.Items.RemoveAt(i);
            if (copies.Count==0) form.DialogResult=DialogResult.Cancel;
            else list.SelectedIndex=Math.Min(i,copies.Count-1);
        };
        return ScaleWindow(form).ShowDialog(owner)==DialogResult.OK && list.SelectedIndex>=0 ? copies[list.SelectedIndex].FullName : null;
    }

    internal static DialogResult Compare(Control owner, AssemblyVersion before,List<AssemblyVersion.Change> changes,int available)
    {
        using var form=Window("Сравнение версий",890,545);
        Caption(form,before.Product,14,Section,35);
        Caption(form,$"Сравнение с версией от {before.Created}   ·   Изменений {changes.Count}   ·   К выгрузке {available}",51,Body);
        var grid=new DataGridView
        {
            ReadOnly=true,RowHeadersVisible=false, AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            AllowUserToResizeRows=false,BackgroundColor=Subtle,BorderStyle=BorderStyle.None,
            AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
            ColumnHeadersHeight=37, EnableHeadersVisualStyles=false,
            ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=Subtle,ForeColor=Ink,Font=Strong},
            DefaultCellStyle=new DataGridViewCellStyle{BackColor=Surface,ForeColor=Ink,Font=Body,Padding=new Padding(4,5,4,5),
                WrapMode=DataGridViewTriState.True,SelectionBackColor=Selection,SelectionForeColor=SelectionInk}
        };
        grid.SetBounds(22,91,846,345);
        grid.Columns.Add("type","Изменение");grid.Columns[0].Width=142;
        grid.Columns.Add("code","Обозначение");grid.Columns[1].Width=183;
        grid.Columns.Add("name","Наименование");grid.Columns[2].Width=178;
        grid.Columns.Add("note","Подробности");grid.Columns[3].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
        form.Controls.Add(grid);
        foreach(var change in changes)
        {
            var row=grid.Rows[grid.Rows.Add(change.Label,change.Entry.Code,change.Entry.Name,change.Details)];
            Color ink=change.Type switch
            {
                AssemblyVersion.Kind.Added=>Color.SeaGreen,AssemblyVersion.Kind.Removed=>Color.IndianRed,
                AssemblyVersion.Kind.Quantity=>Color.DodgerBlue,_=>Color.DarkOrange
            };
            row.Cells[0].Style.BackColor=Blend(Surface,ink,.25f);
            row.Cells[0].Style.Font=Strong;
        }
        grid.ClearSelection();
        Caption(form,changes.Count==0 ? "Изменений нет. Состав, геометрия и настройки совпадают." :
            "Для изменений берётся новое общее количество. Ранее выгруженные файлы остаются в папке.",444,Small,33);
        form.CancelButton=Button(form,"Закрыть",327,112,DialogResult.Cancel);
        Button(form,"Выгрузить всё",449,146,DialogResult.OK);
        Button(form,"Выгрузить только изменения",605,262,DialogResult.Yes,true).Enabled=available>0;
        return ScaleWindow(form).ShowDialog(owner);
    }
}
