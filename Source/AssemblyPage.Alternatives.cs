using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private void ChooseAlternatives()
    {
        var data=composition;
        if (data==null || Busy) return;
        using var picker=new OpenFileDialog
        {
            Title="Выберите спецификацию текущей сборки",
            Filter="Спецификация КОМПАСа (*.spw)|*.spw", RestoreDirectory=true
        };
        if (File.Exists(data.Product.FileName))
        {
            var folder=Path.GetDirectoryName(data.Product.FileName)!;
            string docs=Path.Combine(folder,"КД");
            picker.InitialDirectory=Directory.Exists(docs) ? docs : folder;
        }
        if (picker.ShowDialog(this)!=DialogResult.OK) return;
        string file=picker.FileName;
        Run("Чтение замен из спецификации…",token=>{
            var session = preview.Worker.Connect();
            return session.ReadAlternatives(data,file,token);
        },pairs=>{
            if (closeAfter || data!=composition) return;
            if (pairs.Count==0)
            {
                Message("Не найдены однозначные примечания вида «Доп. замена на поз. 7». Состав сохранён.");
                return;
            }
            using var dialog=ProductionDialog.Alternatives(data,pairs);
            if (dialog.ShowDialog(this)==DialogResult.OK && dialog.Tag is string[] keys)
                ApplyVariant(data.ExceptBranches(keys));
        });
    }

    private void ApplyVariant(AssemblyComposition variant)
    {
        if (composition==null || new HashSet<string>(variant.Omitted).SetEquals(composition.Omitted)) return;
        if (!ConfirmLayoutChanges("Изменение комплектации")) return;
        Display(variant,offerSetup:true);
        Message(variant.Omitted.Length==0 ? "Возвращён полный состав." : variant.Product.Variant);
    }
}

internal static partial class ProductionDialog
{
    internal static Form Alternatives(AssemblyComposition data,List<SpecificationAlternative> pairs)
    {
        var form=Window("Замены по спецификации",820,412);
        Caption(form,"Комплектация · "+data.Product.Description,12,Section,36);
        Caption(form,"Выберите, что включить в отчёты и файлы. Исключение подсборки уберёт её дочерние позиции.",48,Small);
        var grid=new DataGridView
        {
            BackgroundColor=Surface, ForeColor=Ink, GridColor=Border,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells,
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize,EnableHeadersVisualStyles=false,EditMode=DataGridViewEditMode.EditOnEnter,
            ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle { BackColor=Subtle,ForeColor=Ink,Font=Strong },
            DefaultCellStyle=new DataGridViewCellStyle { BackColor=Surface,ForeColor=Ink,Font=Body,
                SelectionBackColor=Selection,SelectionForeColor=SelectionInk,
                Padding=new Padding(4,6,4,6),WrapMode=DataGridViewTriState.True }
        };
        grid.SetBounds(22,88,776,217);
        foreach (string title in new[]{"Основная позиция","Допустимая замена"})
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=title,ReadOnly=true,
                AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,SortMode=DataGridViewColumnSortMode.NotSortable });
        var choice=new DataGridViewComboBoxColumn { HeaderText="Учесть",Width=178,FlatStyle=FlatStyle.Flat,
            SortMode=DataGridViewColumnSortMode.NotSortable };
        choice.Items.AddRange("Обе позиции","Основную","Замену");
        grid.Columns.Add(choice);
        form.Controls.Add(grid);
        foreach (var pair in pairs)
            grid.Rows.Add(pair.Position+" · "+pair.Part.Description,pair.Other+" · "+pair.Replacement.Description,
                choice.Items[data.Omitted.Contains(pair.Replacement.Key) ? 1 : data.Omitted.Contains(pair.Part.Key) ? 2 : 0]);
        Caption(form,"Файлы сборки и спецификации останутся без изменений. «Обновить» вернёт полный состав.",313,Small);
        form.CancelButton=Button(form,"Отмена",556,104,DialogResult.Cancel);
        var apply=Button(form,"Применить",669,130,DialogResult.None,true);
        form.AcceptButton=apply;
        apply.Click+=(_,_)=>{
            if (!grid.EndEdit()) return;
            var skip=new List<string>();
            for (int i=0;i<pairs.Count;i++)
            {
                int selection=choice.Items.IndexOf(grid.Rows[i].Cells[2].Value);
                if (selection==1) skip.Add(pairs[i].Replacement.Key);
                if (selection==2) skip.Add(pairs[i].Part.Key);
            }
            form.Tag=skip.ToArray();
            form.DialogResult=DialogResult.OK;
        };
        return ScaleWindow(form);
    }
}
