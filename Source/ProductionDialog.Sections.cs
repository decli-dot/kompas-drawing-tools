using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static partial class ProductionDialog
{
    internal static BlankSections? ChooseSections(Control owner,BlankSections initial,
        IEnumerable<ComponentRow> components,bool volume)
    {
        using var form=Window("Разделы отчёта по заготовкам",680,531);
        var source=components.ToList();
        var rows=source.Where(c=>c.Purchased || c.Section==SpecificationSection.Materials).ToList();
        var items=source.Where(c=>c.IsItem).ToList();
        int metal=items.Count(r=>r.CuttingTube!=null || BendRules.MetalStock(r));
        var heading=Caption(form,"",12,Section);
        OptionCheck Option(string title,bool value,int x,int y,int width)
        {
            var box=new OptionCheck(title){Dock=DockStyle.None,Checked=value};
            box.SetBounds(x,y,width,30);
            form.Controls.Add(box);
            return box;
        }
        var all=Option("Добавить изделия-заготовки и остальные детали",initial.AllStock,22,48,630);
        Caption(form,"Комплектующие · отдельный лист Excel",91,Section);
        var standard=Option("Стандартные изделия",initial.Standard,22,127,235);
        var other=Option("Прочие изделия",initial.Other,267,127,192);
        var materials=Option("Материалы",initial.Materials,471,127,180);
        var plates=Option("Считать EURO-лайт в пластинах",initial.Plates,22,166,304);
        Caption(form,"Объём пластины, м³",166,Small).SetBounds(339,166,174,30);
        var size=new NumericUpDown {AccessibleName="Объём пластины, м³",DecimalPlaces=6,Increment=.001m,
            Minimum=.000001m,Maximum=1000,Value=initial.PlateVolume,TextAlign=HorizontalAlignment.Right};
        FieldAt(form,size,515,165,141);
        Caption(form,"Число пластин округляем вверх по типоразмеру. В деталях и ПДО остаются м³.",201,Small);
        var preview=new WorkshopGrid
        {
            AccessibleName="Комплектующие к закупке", ReadOnly=true, RowHeadersVisible=false,
            AllowUserToAddRows=false, AllowUserToDeleteRows=false, AllowUserToResizeRows=false,
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill, SelectionMode=DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor=Surface, BorderStyle=BorderStyle.FixedSingle, Font=Small,
            EnableHeadersVisualStyles=false, ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle
            {
                BackColor=Input, ForeColor=Ink, SelectionBackColor=Input, SelectionForeColor=Ink, Font=Strong
            },
            DefaultCellStyle=new DataGridViewCellStyle
            {
                BackColor=Surface, ForeColor=Ink, SelectionBackColor=SelectedRow, SelectionForeColor=SelectedInk,
                WrapMode=DataGridViewTriState.True
            }
        };
        preview.SetBounds(22,238,634,219);
        preview.Columns.Add("name","Наименование");
        preview.Columns.Add("quantity","Нужно");
        preview.Columns.Add("unit","Ед.");
        preview.Columns[1].AutoSizeMode=preview.Columns[2].AutoSizeMode=DataGridViewAutoSizeColumnMode.None;
        preview.Columns[1].Width=104;
        preview.Columns[2].Width=78;
        preview.Columns[1].DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
        preview.Columns[2].DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
        preview.GridColor=Border;
        preview.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        preview.AlternatingRowsDefaultCellStyle.BackColor=Subtle;
        preview.AlternatingRowsDefaultCellStyle.ForeColor=Ink;
        preview.DefaultCellStyle.Padding=new Padding(0,form.Dp(3),0,form.Dp(3));
        form.Controls.Add(preview);
        var apply=Actions(form,"Применить",130);
        BlankSections Selection()=>new(all.Checked,standard.Checked,other.Checked,materials.Checked,plates.Checked,size.Value);
        void Update()
        {
            plates.Enabled=materials.Checked;
            size.Enabled=plates.Enabled && plates.Checked;
            preview.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
            preview.Rows.Clear();
            var selected=Selection();
            foreach (var group in selected.Components(rows,volume))
            foreach (var item in group.Rows)
            {
                string name=item.Code=="" ? item.Name : item.Code+" · "+item.Name;
                int i=preview.Rows.Add(name,MaterialAmount.Number(item.Quantity,item.Unit),item.Unit);
                preview.Rows[i].Cells[1].ToolTipText=item.Note;
            }
            all.Enabled=items.Count>0;
            heading.Text=items.Count==0 ? "Заготовок нет · выберите комплектующие" :
                !all.Checked && metal==0 ? $"В отборе нет металла · можно добавить позиций {items.Count}" :
                all.Checked ? $"Все заготовки · позиций {items.Count}" : $"Лист, трубы, двутавры и круг · позиций {metal}";
            apply.Enabled=(all.Checked ? items.Count : metal)>0 || preview.Rows.Count>0;
            if (preview.Rows.Count==0)
                preview.Rows.Add(selected.HasSupplies ? "В выбранных разделах нет позиций" : "Выберите разделы комплектующих");
            preview.SizeContent();
            preview.ClearSelection();
        }
        foreach (var check in new[]{all,standard,other,materials,plates}) check.CheckedChanged+=(_,_)=>Update();
        size.ValueChanged+=(_,_)=>Update();
        Update();
        return ScaleWindow(form).ShowDialog(owner)==DialogResult.OK ? Selection() : null;
    }
}
