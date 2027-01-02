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
        var form=new Form { StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,ShowInTaskbar=false };
        Configure(form,"Замены по спецификации",new Size(820,460),new Size(610,435));
        var body=DialogLayout.Body(44,44,0,54);
        body.Controls.Add(DialogLayout.Heading("Комплектация · "+data.Product.Description,Symbol.Assembly,Blue),0,0);
        body.Controls.Add(Caption("Выберите позиции для отчётов и выгрузки. Вместе с подсборкой исключаются все её детали.",Small,Muted),0,1);
        var grid=DialogLayout.Table(form,"Замены по спецификации",wrap:true);
        grid.ReadOnly=false;
        grid.SelectionMode=DataGridViewSelectionMode.CellSelect;
        grid.EditMode=DataGridViewEditMode.EditOnEnter;
        DialogLayout.Column(grid,"source","Основная позиция",36);
        DialogLayout.Column(grid,"replacement","Допустимая замена",36);
        grid.Columns[0].ReadOnly=grid.Columns[1].ReadOnly=true;
        var choice=new DataGridViewComboBoxColumn { HeaderText="Учесть",FillWeight=28,FlatStyle=FlatStyle.Flat,
            SortMode=DataGridViewColumnSortMode.NotSortable };
        choice.Items.AddRange("Обе позиции","Основную","Замену");
        grid.Columns.Add(choice);
        body.Controls.Add(grid,0,2);
        foreach (var pair in pairs)
            grid.Rows.Add(pair.Position+" · "+pair.Part.Description,pair.Other+" · "+pair.Replacement.Description,
                choice.Items[data.Omitted.Contains(pair.Replacement.Key) ? 1 : data.Omitted.Contains(pair.Part.Key) ? 2 : 0]);
        grid.SizeContent();
        body.Controls.Add(Caption("Файлы сборки и спецификации останутся без изменений. «Обновить» вернёт полный состав.",Small,Muted),0,3);
        var apply=new CommandButton("Применить",style:CommandStyle.Accent);
        DialogLayout.Editor(form,body,apply);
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
        return form;
    }
}
