using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static partial class ProductionDialog
{
    internal static Form Formats(IEnumerable<ComponentRow> rows,ProductionOptions options,bool prompt=false,bool legacy=false)
    {
        var form=new Form { StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,ShowInTaskbar=false };
        Configure(form,"Габариты листа",new Size(670,406),new Size(530,442));
        var body=DialogLayout.Body(40,38,24,34,78,0);
        body.Controls.Add(DialogLayout.Heading(prompt ? "Укажите габариты листа" : "Формат листа для раскроя",Symbol.Sheets,Blue),0,0);
        body.Controls.Add(Caption(legacy ? "В старом раскрое неясно, к какому материалу относятся размеры. Задайте их заново." : prompt ?
            "Задайте общий размер для листов без габаритов или выберите отдельный материал." :
            "Размеры из модели имеют приоритет. Настройки действуют для текущего изделия.",Small,Muted),0,1);
        body.Controls.Add(Caption("Материал листа",Small,Muted),0,2);
        var keys=new List<string> { "" };
        var scope=Choice();
        scope.Items.Add("Общий формат для листов без габаритов");
        foreach (var group in rows.Where(r=>r.IsItem && r.Spec.Sheet && !r.Spec.SheetSize.HasValue)
            .GroupBy(r=>r.Spec.StockKey).OrderBy(g=>g.First().Spec.Thickness))
        {
            keys.Add(group.Key);
            scope.Items.Add(StockPlan.Material(group.First()));
        }
        if (prompt) scope.Items[0]=$"Все материалы без габаритов ({keys.Count-1})";
        body.Controls.Add(new InputField(scope,"Материал листа") { TabIndex=0 },0,3);
        var preset=Choice();
        var sizes=new[]{(1000,2000),(1250,2500),(1500,3000),(1500,6000),(2000,4000),(2000,6000)};
        preset.Items.Add("Из материала");
        foreach (var pair in sizes) preset.Items.Add(SheetFormat.Dimensions(pair.Item1,pair.Item2));
        preset.Items.Add("Свой размер");
        var dimensions=Grid(3,2);
        dimensions.TabIndex=1;
        dimensions.Padding=new Padding(0,10,0,0);
        Rows(dimensions,26,34);
        foreach (int weight in new[]{42,29,29}) dimensions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,weight));
        dimensions.Controls.Add(Caption("Формат, мм",Small,Muted),0,0);
        var format=new InputField(preset,"Формат листа");
        dimensions.Controls.Add(format,0,1);
        NumericUpDown Side(string name,int column,int initial)
        {
            var label=Caption(name,Small,Muted);
            label.Margin=new Padding(12,0,0,0);
            dimensions.Controls.Add(label,column,0);
            var input=new NumericUpDown { Minimum=0,Maximum=100000,DecimalPlaces=1,
                Value=initial,TextAlign=HorizontalAlignment.Right };
            dimensions.Controls.Add(new InputField(input,name) { TabIndex=column,Margin=new Padding(12,0,0,0) },column,1);
            return input;
        }
        var width=Side("Ширина, мм",1,1500);
        var length=Side("Длина, мм",2,3000);
        body.Controls.Add(dimensions,0,4);
        var state=Caption("",Strong);
        var note=Caption("",Small,Muted);
        var summaryCard=DialogLayout.Card(Symbol.Info,state,note);
        summaryCard.Margin=new Padding(0,8,0,0);
        body.Controls.Add(summaryCard,0,5);
        var apply=new CommandButton("Применить",style:CommandStyle.Accent);
        DialogLayout.Editor(form,body,apply,prompt && !legacy ? "Позже" : "Отмена");
        var draft=options.Formats.ToDictionary(e=>e.Key);
        bool loading=false;
        int previous=0;
        void ShowSides()
        {
            width.Enabled=length.Enabled=preset.SelectedIndex==sizes.Length+1;
            dimensions.SuspendLayout();
            bool show=preset.SelectedIndex>0;
            foreach (Control child in dimensions.Controls)
                if (dimensions.GetColumn(child)>0) child.Visible=show;
            dimensions.SetColumnSpan(format,show ? 1 : 3);
            dimensions.ResumeLayout();
        }
        bool Commit()
        {
            state.ForeColor=Ink;
            if (preset.SelectedIndex==0) draft.Remove(keys[previous]);
            else
            {
                var f=new SheetFormat(keys[previous],(double)width.Value,(double)length.Value);
                if (!SheetFormat.Valid(new[]{f}))
                {
                    apply.Enabled=false;
                    state.ForeColor=Error;
                    state.Text="Проверьте габариты";
                    SetLiveText(note,"Каждая сторона должна быть больше 10 мм с учётом отступов по 5 мм.",true);
                    return false;
                }
                draft[keys[previous]]=f;
            }
            if (prompt)
            {
                var unset=Enumerable.Range(1,keys.Count-1).Where(i=>!draft.ContainsKey("") && !draft.ContainsKey(keys[i])).ToArray();
                apply.Enabled=unset.Length==0;
                state.Text=apply.Enabled ? "Размеры заданы для всех материалов" :
                    $"Без габаритов · {unset.Length} из {keys.Count-1}";
                note.Text=apply.Enabled ? "Размеры можно изменить в меню «Раскрой → Габариты листа…»." :
                    scope.Items[unset[0]]+(unset.Length>1 ? $"   и ещё {unset.Length-1}" : "");
                return true;
            }
            apply.Enabled=true;
            string summary=draft.TryGetValue("",out var fallback) ? fallback.Size+" мм" : "из материала";
            state.Text=$"Общий формат · {summary}";
            note.Text=$"Индивидуальных форматов · {draft.Keys.Count(k=>k!="")}. Размеры сохраняются в проекте раскроя.";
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
            loading=true;
            if (n>0 && n<=sizes.Length)
            {
                width.Value=sizes[n-1].Item1;
                length.Value=sizes[n-1].Item2;
            }
            ShowSides();
            loading=false;
            Commit();
        };
        width.ValueChanged+=(_,_)=>{ if (!loading) Commit(); };
        length.ValueChanged+=(_,_)=>{ if (!loading) Commit(); };
        apply.Click+=(_,_)=>{
            if (!Commit() || !apply.Enabled) return;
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
        return form;
    }
}
