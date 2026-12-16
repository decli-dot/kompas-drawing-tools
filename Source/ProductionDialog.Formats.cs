using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static partial class ProductionDialog
{
    internal static Form Formats(IEnumerable<ComponentRow> rows,ProductionOptions options,bool prompt=false)
    {
        var form=Window("Габариты листа",670,352);
        Caption(form,prompt ? "Укажите габариты листа для раскроя" : "Формат заготовки для раскроя",12,Section,34);
        Caption(form,prompt ? "Выберите один формат для всех листов без габаритов или задайте его для каждого материала." :
            "Размеры из модели имеют приоритет. Настройки действуют для текущего изделия.",49,Small);
        void Field(ComboBox combo,int y,int width)
        {
            var field=new InputField(combo,combo.AccessibleName) { Dock=DockStyle.None };
            field.SetBounds(22,y,width,34);
            form.Controls.Add(field);
        }
        var keys=new List<string> { "" };
        var scope=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Материал листа" };
        scope.Items.Add("Общий формат для листов без габаритов");
        foreach (var group in rows.Where(r=>r.IsItem && r.Spec.Sheet && !r.Spec.SheetSize.HasValue)
            .GroupBy(r=>r.Spec.StockKey).OrderBy(g=>g.First().Spec.Thickness))
        {
            keys.Add(group.Key);
            scope.Items.Add(StockPlan.Material(group.First()));
        }
        if (prompt) scope.Items[0]=$"Все материалы без габаритов ({keys.Count-1})";
        Field(scope,85,626);
        var preset=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Формат листа" };
        var sizes=new[]{(1000,2000),(1250,2500),(1500,3000),(1500,6000),(2000,4000),(2000,6000)};
        preset.Items.Add("Из материала");
        foreach (var pair in sizes) preset.Items.Add($"{pair.Item1} × {pair.Item2}");
        preset.Items.Add("Свой размер");
        Caption(form,"Формат, мм",131,Body).Width=232;
        Field(preset,163,242);
        var sideLabels=new List<Label>();
        NumericUpDown Side(string name,int x,int initial)
        {
            var label=Caption(form,name,131,Body);
            label.SetBounds(x,131,176,28);
            sideLabels.Add(label);
            var input=new NumericUpDown { Minimum=0,Maximum=100000,DecimalPlaces=1,
                Value=initial,AccessibleName=name,TextAlign=HorizontalAlignment.Right,BackColor=Input,ForeColor=Ink };
            input.SetBounds(x,163,174,32);
            form.Controls.Add(input);
            return input;
        }
        var width=Side("Ширина, мм",287,1500);
        var length=Side("Длина, мм",474,3000);
        var note=Caption(form,"",207,Small,68);
        note.UseMnemonic=false;
        form.CancelButton=Button(form,prompt ? "Позже" : "Отмена",401,110,DialogResult.Cancel);
        var apply=Button(form,"Применить",520,128,DialogResult.None,true);
        apply.Icon=Symbol.Sheets;
        form.AcceptButton=apply;
        var draft=options.Formats.ToDictionary(e=>e.Key);
        bool loading=false;
        int previous=0;
        void ShowSides()
        {
            width.Enabled=length.Enabled=preset.SelectedIndex==sizes.Length+1;
            width.Visible=length.Visible=preset.SelectedIndex>0;
            foreach (var label in sideLabels)
                label.Visible=preset.SelectedIndex>0;
        }
        bool Commit()
        {
            if (preset.SelectedIndex==0) draft.Remove(keys[previous]);
            else
            {
                var f=new SheetFormat(keys[previous],(double)width.Value,(double)length.Value);
                if (!SheetFormat.Valid(new[]{f}))
                {
                    note.Text="Каждая сторона должна быть больше 10 мм с учётом отступов по 5 мм.";
                    return false;
                }
                draft[keys[previous]]=f;
            }
            if (prompt)
            {
                var unset=Enumerable.Range(1,keys.Count-1).Where(i=>!draft.ContainsKey("") && !draft.ContainsKey(keys[i])).ToArray();
                apply.Enabled=unset.Length==0;
                note.Text=(apply.Enabled ? "Размеры заданы для всех материалов." :
                    $"Без габаритов · {unset.Length} из {keys.Count-1}\r\n"+scope.Items[unset[0]]+(unset.Length>1 ? $"   и ещё {unset.Length-1}" : ""))+
                    "\r\nИзменить размеры можно в меню «Раскрой → Габариты листа…».";
                return true;
            }
            string summary=draft.TryGetValue("",out var fallback) ? fallback.Size+" мм" : "из материала";
            note.Text=$"Общий формат · {summary}     Индивидуальных форматов · {draft.Keys.Count(k=>k!="")}\r\n"+
                "Указанные здесь размеры сохраняются в проекте раскроя. Файлы КОМПАСа не меняются.";
            return true;
        }
        scope.SelectedIndexChanged+=(_,_)=>{
            if (loading) return;
            int next=scope.SelectedIndex;
            loading=true;
            if (preset.SelectedIndex>=0 && !Commit())
            {
                scope.SelectedIndex=previous;
                loading=false;
                return;
            }
            previous=next;
            preset.Items[0]=prompt && (next==0 || !draft.ContainsKey("")) ? "Выберите размер" :
                next==0 ? "Из материала" : "Как в общем формате";
            if (draft.TryGetValue(keys[previous],out var current))
            {
                width.Value=(decimal)current.Width;
                length.Value=(decimal)current.Length;
                int index=Array.FindIndex(sizes,p=>p.Item1==current.Width && p.Item2==current.Length);
                preset.SelectedIndex=index<0 ? sizes.Length+1 : index+1;
            }
            else preset.SelectedIndex=0;
            ShowSides();
            loading=false;
            Commit();
        };
        preset.SelectedIndexChanged+=(_,_)=>{
            int n=preset.SelectedIndex;
            if (loading || n<0) return;
            if (n>0 && n<=sizes.Length)
            {
                width.Value=sizes[n-1].Item1;
                length.Value=sizes[n-1].Item2;
            }
            ShowSides();
            Commit();
        };
        apply.Click+=(_,_)=>{
            if (!Commit()) return;
            // The batch choice in the prompt covers only the missing materials.
            // Leave other stock, including unambiguous model formats, alone.
            if (prompt && draft.TryGetValue("",out var common))
            {
                foreach (string key in keys.Skip(1).Where(k=>!draft.ContainsKey(k)))
                    draft[key]=new SheetFormat(key,common.Width,common.Length);
                draft.Remove("");
            }
            options.Formats=draft.Values.ToArray();
            form.DialogResult=DialogResult.OK;
        };
        scope.SelectedIndex=prompt && keys.Count==2 ? 1 : 0;
        if (prompt) form.ActiveControl=preset;
        return ScaleWindow(form);
    }
}
