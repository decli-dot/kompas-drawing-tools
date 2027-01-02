using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static partial class ProductionDialog
{
    internal static BlankSections? ChooseSections(Control owner,BlankSections initial,
        IEnumerable<ComponentRow> components,bool volume,bool add=false)
    {
        using var form=new Form { StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,ShowInTaskbar=false };
        Configure(form,"Разделы отчёта по заготовкам",new Size(706,558),new Size(643,465));
        var body=DialogLayout.Body(42,32,48,36,44,38,0);
        var source=components.ToList();
        var rows=source.Where(c=>c.Purchased || c.Section==SpecificationSection.Materials).ToList();
        var items=source.Where(c=>c.IsItem).ToList();
        int metal=items.Count(r=>r.CuttingTube!=null || BendRules.MetalStock(r));
        var heading=DialogLayout.Heading("",Symbol.ReportLines,Blue);
        body.Controls.Add(heading,0,0);
        var all=new OptionCheck("Добавить изделия-заготовки и остальные детали") { Checked=initial.AllStock };
        body.Controls.Add(all,0,1);
        body.Controls.Add(DialogLayout.Heading("Комплектующие · отдельный лист Excel",Symbol.Excel,Blue),0,2);
        var supply=Grid(3,1);
        foreach (int width in new[]{39,32,29}) supply.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,width));
        var standard=new OptionCheck("Стандартные изделия") { Checked=initial.Standard };
        var other=new OptionCheck("Прочие изделия") { Checked=initial.Other };
        var materials=new OptionCheck("Материалы") { Checked=initial.Materials };
        supply.Controls.Add(standard,0,0);
        supply.Controls.Add(other,1,0);
        supply.Controls.Add(materials,2,0);
        body.Controls.Add(supply,0,3);
        var dimensions=Grid(3,1);
        dimensions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        dimensions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,148));
        FixedLastColumn(dimensions,144);
        var plates=new OptionCheck("Считать EURO-лайт в пластинах") { Checked=initial.Plates };
        dimensions.Controls.Add(plates,0,0);
        const string volumeLabel="Объём пластины, м³";
        dimensions.Controls.Add(Caption(volumeLabel,Small,Muted),1,0);
        var size=new NumericUpDown { DecimalPlaces=6,Increment=.001m,Minimum=.000001m,Maximum=1000,
            Value=initial.PlateVolume,TextAlign=HorizontalAlignment.Right };
        dimensions.Controls.Add(new InputField(size,volumeLabel) { Margin=new Padding(0,5,0,5) },2,0);
        body.Controls.Add(dimensions,0,4);
        var note=Caption("",Small,Muted);
        body.Controls.Add(note,0,5);
        var preview=DialogLayout.Table(form,"Комплектующие к закупке",wrap:true);
        preview.DefaultCellStyle.Font=Small;
        DialogLayout.Column(preview,"name","Наименование",68);
        DialogLayout.Column(preview,"quantity","Нужно",19);
        DialogLayout.Column(preview,"unit","Ед.",13);
        preview.Columns[1].DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
        preview.Columns[2].DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
        preview.AlternatingRowsDefaultCellStyle.BackColor=Subtle;
        preview.AlternatingRowsDefaultCellStyle.ForeColor=Ink;
        body.Controls.Add(preview,0,6);
        var apply=new CommandButton(add ? "Добавить в комплект" : "Применить",style:CommandStyle.Accent)
            { DialogResult=DialogResult.OK };
        DialogLayout.Editor(form,body,apply);
        BlankSections Selection()=>new(all.Checked,standard.Checked,other.Checked,materials.Checked,plates.Checked,size.Value);
        void Update()
        {
            plates.Enabled=materials.Checked;
            size.Enabled=plates.Enabled && plates.Checked;
            note.Text=!plates.Enabled ? "Для расчёта в пластинах включите «Материалы»." :
                "Число пластин округляем вверх по типоразмеру. В деталях и ПДО остаются м³.";
            preview.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
            preview.Rows.Clear();
            var selected=Selection();
            foreach (var group in selected.Components(rows,volume))
            foreach (var (item,_) in group.SupplyLines)
            {
                string name=item.Code=="" ? item.SupplyName : item.Code+" · "+item.SupplyName;
                int i=preview.Rows.Add(name,MaterialAmount.Number(item.Quantity,item.Unit),item.Unit);
                preview.Rows[i].Cells[1].ToolTipText=item.SupplyNote;
            }
            all.Enabled=items.Count>0;
            heading.Text=items.Count==0 ? "Заготовок нет · выберите комплектующие" :
                !all.Checked && metal==0 ? $"В отборе нет металла · можно добавить позиций {items.Count}" :
                all.Checked ? $"Все заготовки · позиций {items.Count}" : $"Лист, трубы, профили и круг · позиций {metal}";
            apply.Enabled=(all.Checked ? items.Count : metal)>0 || preview.Rows.Count>0;
            if (preview.Rows.Count==0)
                preview.Rows.Add(selected.HasSupplies ? "В выбранных разделах нет позиций" : "Выберите разделы комплектующих");
            preview.SizeContent();
            preview.ClearSelection();
        }
        foreach (var check in new[]{all,standard,other,materials,plates}) check.CheckedChanged+=(_,_)=>Update();
        size.ValueChanged+=(_,_)=>Update();
        Update();
        return form.ShowDialog(owner)==DialogResult.OK ? Selection() : null;
    }
}
