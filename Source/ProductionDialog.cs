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

    // Use the same left-to-right order for visual layout and keyboard navigation.
    private static CommandButton Actions(Form form, string caption, int width, string cancel = "Отмена",
        DialogResult result = DialogResult.OK, bool acceptOnEnter = true)
    {
        const int cancelWidth = 110;
        int right = form.ClientSize.Width - 22;
        var accept = Button(form, caption, right - cancelWidth - 10 - width, width, result, true);
        if (acceptOnEnter) form.AcceptButton = accept;
        form.CancelButton = Button(form, cancel, right - cancelWidth, cancelWidth, DialogResult.Cancel);
        return accept;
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

    private static InputField FieldAt(Form form,Control input,int x,int y,int width)
    {
        var field=new InputField(input,input.AccessibleName) { Dock=DockStyle.None };
        field.SetBounds(x,y,width,32);
        form.Controls.Add(field);
        return field;
    }

    private static ExportNaming EditNaming(Control owner,ExportNaming current,ProductionOptions folders)
    {
        using var form=Window("Имена файлов DXF, FRW и IGES",650,386);
        Caption(form,"Шаблон имени без расширения",12,Section);
        Caption(form,"{прокат}   {марка}   {толщина}   {обозначение}   {наименование}   {количество}",48,Small);
        var pattern=new TextBox { AccessibleName="Шаблон имени",Text=current.Pattern,MaxLength=250 };
        FieldAt(form,pattern,22,81,606);
        Caption(form,"Оставьте поле пустым для стандартного имени. Толщина указывается в мм.",116,Small);
        var limit=new ExportLimitBox(current.Limit);
        FieldAt(form,limit,22,152,104);
        var range=Caption(form,"",152,Small,32);
        range.SetBounds(136,147,492,42);
        range.AccessibleName="Ограничение длины имени";
        Caption(form,"Примеры с выбранными папками",194,Strong);
        var example=Caption(form,"",224,Small,95);
        example.UseMnemonic=false;
        example.TextAlign=ContentAlignment.TopLeft;
        example.AccessibleName="Примеры имён файлов";
        var ok=Actions(form,"Применить",130);
        Button(form,"По умолчанию",22,160,DialogResult.None).Click+=(_,_)=>{pattern.Clear();limit.SetLimit(0);};
        ExportNaming result=current;
        void Preview()
        {
            try
            {
                if (!limit.TryRead(out int length))
                {
                    range.ForeColor=Error;
                    SetLiveText(range,ExportNaming.LimitHint);
                    example.Text="";
                    ok.Enabled=false;
                    return;
                }
                range.ForeColor=Muted;
                SetLiveText(range,length==0 ? "Длина имени  ·  Автоматически (0) или от 16 до 251" :
                    "Длина имени  ·  от 16 до 251 символа или 0 для авто");
                result=new ExportNaming(pattern.Text,length);
                var sheet=new ComponentRow{Kind=ComponentKind.Part,Sheet=true,Material="Лист 3;Ст3",Marking="А.001",Name="Полка",Quantity=2};
                var tube=new ComponentRow{Kind=ComponentKind.Part,Material="Труба 30х30х3;Ст3",Marking="А.002",Name="Стойка",Quantity=4};
                string Sample(ComponentRow row,string ext)=>Path.Combine(folders.Folder("Изделие",row),result.Stem(row)+ext);
                example.Text=Sample(sheet,".dxf")+Environment.NewLine+Sample(tube,".igs");
                ok.Enabled=true;
            }
            catch (UserInputException ex) { example.Text=ex.Message;ok.Enabled=false; }
        }
        pattern.TextChanged+=(_,_)=>Preview();
        limit.TextChanged+=(_,_)=>Preview();
        Preview();
        return ScaleWindow(form).ShowDialog(owner)==DialogResult.OK ? result : current;
    }

    internal static void Settings(Control owner,ProductionOptions options)
    {
        using var form=Window("Настройки выгрузки",624,610);
        var heading=Caption(form,"Папки внутри изделия",12,Section);
        var hint=Caption(form,"Выберите уровни слева направо. «Нет» пропускает уровень.",42,Small);
        var naming=options.Naming;
        var names=Button(form,"Имена файлов…",439,162,DialogResult.None);
        names.Top=10;
        heading.Width=hint.Width=names.Left-heading.Left-12;
        var example=Caption(form,"",110,Small);
        var levels=new ComboBox[3];
        void Update()
        {
            var segments=levels.Where(c=>c!=null && c.SelectedIndex>0).Select(c=>c.SelectedIndex).Distinct()
                .Select(i=>new[]{"","DXF","08Х18Н10","Лист 3","3 мм"}[i]);
            example.Text=@"Изделие   \   "+string.Join(@"   \   ",segments.Concat(new[]{"Файл.dxf"}));
        }
        for(int i=0;i<3;i++)
        {
            var c=levels[i]=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Уровень папки "+(i+1) };
            c.Items.AddRange(ProductionOptions.Names);
            FieldAt(form,c,22+i*196,76,187);
            c.SelectedIndex=options.Levels[i];
            c.SelectedIndexChanged+=(_,_)=>Update();
        }
        names.Click+=(_,_)=>naming=EditNaming(form,naming,new ProductionOptions
            { Levels=levels.Select(c=>c.SelectedIndex).ToArray() });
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
        FieldAt(form,size,491,240,108);
        size.Enabled=cards.Checked;
        cards.CheckedChanged+=(_,_)=>size.Enabled=cards.Checked;
        var report=Option("Отчёт о проверке в PDF",options.Report,273);
        var version=Option("Сохранять версии после полной выгрузки и изменений",options.Versions,305);
        Caption(form,"Раскрой заготовок",340,Section);
        NumericUpDown Allowance(string name,int x,double value)
        {
            var label=Caption(form,name,372,Small);
            label.SetBounds(x,372,282,26);
            var input=new NumericUpDown { AccessibleName=name, DecimalPlaces=1, Increment=.1m,
                Minimum=0, Maximum=1000, Value=(decimal)value, TextAlign=HorizontalAlignment.Right };
            FieldAt(form,input,x,400,135);
            return input;
        }
        var gap=Allowance("Зазор между деталями листа, мм",22,options.SheetGap);
        var kerf=Allowance("Пропил между отрезками трубы, мм",318,options.Kerf);
        var cutouts=Option("Размещать детали в вырезах других деталей",options.UseCutouts,435);
        var sheetDxf=Option("Выгружать раскрой в DXF (1:1, по файлу на лист)",options.SheetDxf,467);
        var autosave=Option("Автосохранение раскроя при ручной правке",options.LayoutAutosave,499);
        Caption(form,"По краям листа оставляем по 5 мм. Для труб длиннее 6 м берём хлысты 12 м.",529,Small,24);
        Actions(form,"Применить",130);
        if(ScaleWindow(form).ShowDialog(owner)!=DialogResult.OK)return;
        options.Naming=naming;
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
        var accept = Actions(form, "Сверить", 150, "Пропустить");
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
        Actions(form,"Восстановить",163,"Позже");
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
        Button(form,"Выгрузить только изменения",327,262,DialogResult.Yes,true).Enabled=available>0;
        Button(form,"Выгрузить всё",599,146,DialogResult.OK);
        form.CancelButton=Button(form,"Закрыть",755,112,DialogResult.Cancel);
        form.ActiveControl=(Control)form.CancelButton;
        return ScaleWindow(form).ShowDialog(owner);
    }
}
