using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ExportSettingsDialog : ExportWindow
{
    private const string DefaultPattern="{прокат} _ {марка} _ {обозначение} _ {наименование} _ {количество} шт";
    private readonly ExportScope scope;
    private readonly ProductionOptions original;
    private readonly string folder;
    private readonly CommandButton[] tabs;
    private readonly Control[] pages;
    private readonly Label message=Caption("",Small,Error);
    private readonly ExportMaterialGrid grades;
    private readonly OptionCheck iges=new("Также в IGES");
    private readonly Label sample=Caption("",Body);
    private readonly Label annotation=Caption("",Small,Muted);
    private readonly CommandButton addGrade=new("Добавить поле «Марка»",style:CommandStyle.Quiet);
    private readonly ComboBox[] levels={Choice(),Choice(),Choice()};
    private readonly TextBox pattern=new() { MaxLength=250 };
    private readonly ExportLimitBox limit;
    private readonly Label example=Caption("",Small);
    private readonly ExportDistanceBox gap,kerf;
    private readonly OptionCheck cutouts=new("Размещать детали в вырезах других деталей");
    private readonly OptionCheck sheets=new("Выгружать раскрой в DXF по файлу на лист");
    private readonly OptionCheck autosave=new("Автосохранение раскроя при ручной правке");
    private readonly Action<ProductionOptions> save;
    private bool validating;
    internal int CurrentTab { get; private set; }

    internal ExportSettingsDialog(ExportScope scope,string folder,ProductionOptions options,
        Action<ProductionOptions> save,int initialTab=0)
        : base("Настройки выгрузки",new Size(620,534),new Size(470,532),"Применить")
    {
        this.scope=scope;
        this.folder=folder;
        original=options;
        this.save=save;
        BodyPanel.Padding=new Padding(18,10,18,2);
        var grid=Grid(1,3);
        Rows(grid,40,0,32);
        BodyPanel.Controls.Add(grid);
        tabs=new[]{"Материалы","Папки и имена","Раскрой"}.Select(name=>
            new CommandButton(name,style:CommandStyle.Quiet){ Dock=DockStyle.Fill,AccessibleRole=AccessibleRole.PageTab }).ToArray();
        var nav=Grid(3,1);
        for(int i=0;i<tabs.Length;i++)
        {
            int index=i;
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,i==1 ? 38 : 31));
            nav.Controls.Add(tabs[i],i,0);
            tabs[i].Click+=(_,_)=>SelectTab(index);
        }
        grid.Controls.Add(nav,0,0);
        var panel=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty,TabIndex=1 };
        grid.Controls.Add(panel,0,1);
        grid.Controls.Add(message,0,2);
        grades=new ExportMaterialGrid(scope.Materials,options.Naming);
        iges.Checked=options.Naming.ShortIges;
        limit=new ExportLimitBox(options.Naming.Limit);
        pattern.Text=options.Naming.Pattern.Length==0 ? DefaultPattern : options.Naming.Pattern;
        gap=new ExportDistanceBox("Зазор на листе, мм",options.SheetGap);
        kerf=new ExportDistanceBox("Пропил трубы, мм",options.Kerf);
        cutouts.Checked=options.UseCutouts;
        sheets.Checked=options.SheetDxf;
        autosave.Checked=options.LayoutAutosave;
        pages=new Control[]{Materials(),Names(),Cut()};
        panel.Controls.AddRange(pages);
        grades.Changed+=()=>UpdateDraft();
        iges.CheckedChanged+=(_,_)=>UpdateDraft();
        foreach(var c in new Control[]{pattern,limit,gap,kerf}) c.TextChanged+=(_,_)=>UpdateDraft();
        foreach(var c in levels) c.SelectedIndexChanged+=(_,_)=>UpdateDraft();
        Apply.Click+=(_,_)=>
        {
            if(!grades.EndEdit() || UpdateDraft() is not ProductionOptions draft) return;
            try
            {
                save(draft);
                DialogResult=DialogResult.OK;
            }
            catch(Exception ex) { ErrorText("Не удалось сохранить настройки. "+ex.Message); }
        };
        SelectTab(initialTab);
        Shown+=(_,_)=>{grades.Fit();tabs[CurrentTab].Focus();UpdateDraft();};
    }

    private void SelectTab(int index)
    {
        grades.EndEdit();
        CurrentTab=index;
        for(int i=0;i<tabs.Length;i++)
        {
            tabs[i].CurrentTab=i==index;
            pages[i].Visible=i==index;
        }
        UpdateDraft();
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        int i=Array.FindIndex(tabs,t=>t.Focused);
        if(i>=0 && keyData is Keys.Left or Keys.Right)
        {
            int next=(i+(keyData==Keys.Left ? -1 : 1)+tabs.Length)%tabs.Length;
            SelectTab(next);
            tabs[next].Focus();
            return true;
        }
        if(keyData==Keys.Escape && !levels.Any(c=>c.DroppedDown))
        {
            DialogResult=DialogResult.Cancel;
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    private Control Materials()
    {
        var page=Grid(1,4);
        Rows(page,44,0,68,40);
        var head=Grid(2,1);
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(head,186);
        head.Controls.Add(Caption(scope.Dxf>0 ? "Сокращения в DXF" : "Сокращения материалов",Strong),0,0);
        if(scope.Dxf==0) iges.Text=iges.AccessibleName="Сокращать в IGES";
        iges.AccessibleDescription="Заменять марки материалов также в именах файлов IGES";
        iges.Anchor=AnchorStyles.Right;
        iges.Size=new Size(scope.Dxf>0 ? 145 : 180,32);
        var toggle=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty };
        toggle.Controls.Add(iges);
        toggle.Controls.Add(addGrade);
        addGrade.Dock=DockStyle.Fill;
        toggle.Layout+=(_,_)=>iges.Location=new Point(toggle.Width-iges.Width,(toggle.Height-iges.Height)/2);
        head.Controls.Add(toggle,1,0);
        page.Controls.Add(head,0,0);
        page.Controls.Add(grades,0,1);
        sample.BackColor=Canvas;
        sample.Padding=new Padding(10,1,10,1);
        sample.Margin=new Padding(0,8,0,0);
        sample.AccessibleName="Пример имени файла";
        sample.Font=Small;
        page.Controls.Add(sample,0,2);
        page.Controls.Add(annotation,0,3);
        addGrade.Click+=(_,_)=>
        {
            pattern.Text="{марка} _ "+pattern.Text;
            grades.Focus();
        };
        return page;
    }

    private Control Names()
    {
        var page=Grid(1,9);
        Rows(page,36,38,38,38,27,34,43,43,0);
        page.Controls.Add(Caption("Папки внутри изделия",Strong),0,0);
        for(int i=0;i<3;i++)
        {
            var row=Grid(2,1);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,34));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,66));
            row.Controls.Add(Caption("Уровень "+(i+1),Small,Muted),0,0);
            levels[i].Items.AddRange(ProductionOptions.Names);
            levels[i].SelectedIndex=original.Levels[i];
            row.Controls.Add(new InputField(levels[i],"Уровень папки "+(i+1)){Margin=new Padding(0,2,0,2)},1,0);
            page.Controls.Add(row,0,i+1);
        }
        page.Controls.Add(Caption("Шаблон имени без расширения",Small,Muted),0,4);
        page.Controls.Add(new InputField(pattern,"Шаблон имени","Автоматическое имя"),0,5);
        page.Controls.Add(Caption("{прокат}   {марка}   {толщина}   {обозначение}   {наименование}   {количество}",Small,Muted),0,6);
        var length=Grid(2,1);
        length.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(length,105);
        length.Controls.Add(Caption("Длина имени · 0 для авто или от 16 до 251",Small,Muted),0,0);
        length.Controls.Add(new InputField(limit,limit.AccessibleName) { Margin=new Padding(0,4,0,5) },1,0);
        page.Controls.Add(length,0,7);
        example.BackColor=Canvas;
        example.AccessibleName="Пример пути к файлу";
        example.Padding=new Padding(10,2,10,2);
        example.Margin=new Padding(0,6,0,0);
        page.Controls.Add(example,0,8);
        return page;
    }

    private Control Cut()
    {
        var page=Grid(1,6);
        Rows(page,88,46,46,46,54,0);
        var pair=Grid(2,2);
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        Rows(pair,36,34);
        int i=0;
        foreach(var box in new[]{gap,kerf})
        {
            var label=Caption(box.AccessibleName,Small,Muted);
            var field=new InputField(box,box.AccessibleName);
            label.Margin=field.Margin=i==0 ? new Padding(0,0,8,0) : new Padding(8,0,0,0);
            pair.Controls.Add(label,i,0);
            pair.Controls.Add(field,i++,1);
        }
        page.Controls.Add(pair,0,0);
        page.Controls.Add(cutouts,0,1);
        page.Controls.Add(sheets,0,2);
        page.Controls.Add(autosave,0,3);
        page.Controls.Add(Caption("По краям листа оставляем по 5 мм. Для труб длиннее 6 м берём хлысты 12 м.",Small,Muted),0,4);
        return page;
    }

    private void ErrorText(string text)
    {
        SetLiveText(message,text,true);
        Hints.SetToolTip(message,text);
    }

    private ProductionOptions? UpdateDraft()
    {
        if(validating || IsDisposed || Disposing) return null;
        validating=true;
        try
        {
            bool useGrade=string.IsNullOrWhiteSpace(pattern.Text) ||
                pattern.Text.IndexOf("{марка}",StringComparison.OrdinalIgnoreCase)>=0;
            grades.SetScope(useGrade,iges.Checked);
            iges.Visible=scope.Iges!=0 && useGrade;
            addGrade.Visible=!useGrade && scope.Materials.Length>0;
            var changes=grades.Changes().ToArray();
            if(changes.Any(p=>!ExportNaming.ValidAlias(p.Value)))
                throw new UserInputException("Материалы · уберите недопустимые символы или точку в конце.");
            if(!limit.TryRead(out int length))
                throw new UserInputException("Папки и имена · "+ExportNaming.LimitHint);
            string template=pattern.Text.Trim();
            if(template==DefaultPattern && original.Naming.Pattern!=DefaultPattern) template="";
            if(template.Length>0 && template!=original.Naming.Pattern &&
               template.IndexOf("{обозначение}",StringComparison.OrdinalIgnoreCase)<0 &&
               template.IndexOf("{наименование}",StringComparison.OrdinalIgnoreCase)<0)
                throw new UserInputException("Папки и имена · добавьте {обозначение} или {наименование}.");
            var draft=original.Copy();
            draft.Naming=original.Naming.WithChanges(template,length,iges.Checked,changes);
            draft.Levels=levels.Select(box=>box.SelectedIndex).ToArray();
            draft.SheetGap=gap.Millimeters;
            draft.Kerf=kerf.Millimeters;
            draft.UseCutouts=cutouts.Checked;
            draft.SheetDxf=sheets.Checked;
            draft.LayoutAutosave=autosave.Checked;
            DrawExamples(draft);
            ErrorText("");
            Apply.Enabled=true;
            return draft;
        }
        catch(Exception ex) when(ex is UserInputException or IOException or ArgumentException or NotSupportedException)
        {
            ErrorText(ex.Message);
            sample.Text=example.Text="";
            Apply.Enabled=false;
            return null;
        }
        finally { validating=false; }
    }

    private void DrawExamples(ProductionOptions draft)
    {
        string Example(ComponentRow row)
        {
            string dir=draft.Folder(folder,row);
            string stem=folder.Length==0 ? Path.Combine(dir,draft.Naming.Stem(row)) : draft.Naming.PathStem(dir,row,"");
            return stem+(row.CanDxf ? ".dxf" : ".igs");
        }
        var material=grades.Active;
        var row=material?.Sheet ?? material?.Pipe ?? scope.Choices.FirstOrDefault()?.Row;
        string full=row==null ? folder : Example(row);
        SetLiveText(example,full);
        Hints.SetToolTip(example,full);
        string text=material==null ? "В выбранных позициях нет определённых марок материала." :
            !draft.Naming.IncludesGrade ? "В шаблоне имени нет поля «Марка»." : Path.GetFileName(full);
        if(material?.Sheet!=null && material.Pipe!=null && draft.Naming.IncludesGrade && iges.Checked)
            text+=Environment.NewLine+Path.GetFileName(Example(material.Pipe));
        SetLiveText(sample,text);
        Hints.SetToolTip(sample,text);
        string note="Пустое поле сохраняет исходную марку. Замена действует только в именах файлов.";
        if(!iges.Checked && scope.Materials.Any(m=>m.Dxf==0))
            note="Чтобы изменить имена файлов труб, включите сокращения в IGES.";
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<scope.Materials.Length;i++)
        {
            if(!iges.Checked && scope.Materials[i].Dxf==0) continue;
            string alias=grades.ValueAt(i);
            if(alias.Length!=0 && !used.Add(alias))
                note="У разных марок одно сокращение. В составе они останутся раздельными.";
        }
        annotation.Text=note;
        Hints.SetToolTip(annotation,note);
    }
}
