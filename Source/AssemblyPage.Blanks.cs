using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private void ConfigureBlanks()
    {
        if (Busy || composition==null) return;
        var rows=composition.Rows.Where(r=>r.BaseDxf && (r.Blank!=null || r.Flange!=null) ||
            r.RoundPart && r.AvailableOptions.HasFlag(ExportOptions.RemoveChamfers))
            .OrderBy(r=>r.Marking).ToArray();
        if (rows.Length==0)
        {
            Message("Нет труб с операцией фаски или круглых деталей с подтверждённым контуром заготовки.");
            return;
        }
        using var dialog=new Form { StartPosition=FormStartPosition.CenterParent, ShowInTaskbar=false };
        Configure(dialog,"Подготовка заготовок",new Size(930,530),new Size(660,400));
        var grid=Grid(1,4);
        Rows(grid,74,0,54,64);
        dialog.Controls.Add(grid);
        var info=Caption("Отметьте нужные операции. Фаски труб исключаются в копии для IGES. «Макс. толщина» убирает ступени. На фланцах припуски по диаметрам +2 и −2 мм. При проходе менее 40 мм меняется только внутренний диаметр.",Body);
        info.Margin=new Padding(16,4,16,4);
        grid.Controls.Add(info,0,0);
        var list=new SquareListView { Dock=DockStyle.Fill, View=View.Details, CheckBoxes=true, FullRowSelect=true,
            HideSelection=false, ShowItemToolTips=true, HeaderStyle=ColumnHeaderStyle.Nonclickable,
            AccessibleName="Подготовка деталей", BackColor=Input, ForeColor=Ink, Margin=new Padding(16,0,16,0) };
        list.Columns.Add("Деталь");
        list.Columns.Add("Способ");
        list.Columns.Add("Заготовка");
        list.SizeChanged+=(_,_)=>{
            int width=Math.Max(1,list.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-3);
            list.Columns[0].Width=width/3;
            list.Columns[1].Width=width/4;
            list.Columns[2].Width=width-list.Columns[0].Width-list.Columns[1].Width;
        };
        string Column(ComponentRow r) => r.Flange!=null ? "allowance" : r.Blank==null ? "chamfers" :
            r.Blank.Stepped ? "maximum" : "sheetChamfers";
        foreach (var r in rows)
        {
            string mode=r.Flange!=null ? "DXF · Припуск на Ø" : r.Blank==null ? "IGES · Убрать фаски" : "DXF · "+r.Blank.Option;
            string note=r.Flange?.Sizes(true) ?? r.Blank?.SizeAndCuts ?? $"Операций фаски {r.TubeFeatures.Chamfers} · {r.Spec.Stock}";
            list.Items.Add(new ListViewItem(new[]{r.Description,mode,note})
                { Checked=Checked(r,Column(r)), ToolTipText=r.Description+" · "+mode+" · "+note });
        }
        grid.Controls.Add(list,0,1);
        var hint=Caption("Проверьте отверстия и припуски по чертежу перед резкой. Выбор действует до обновления состава. Исходные модели сохраняют свою геометрию.",Small,Muted);
        hint.Margin=new Padding(16,2,16,2);
        grid.Controls.Add(hint,0,2);
        var apply=new CommandButton("Применить",style:CommandStyle.Accent){DialogResult=DialogResult.OK};
        var cancel=new CommandButton("Отмена"){DialogResult=DialogResult.Cancel};
        dialog.AcceptButton=apply;
        dialog.CancelButton=cancel;
        var all=new CommandButton("Выбрать все");
        var none=new CommandButton("Снять все");
        all.Click+=(_,_)=>{ foreach(ListViewItem line in list.Items) line.Checked=true; };
        none.Click+=(_,_)=>{ foreach(ListViewItem line in list.Items) line.Checked=false; };
        grid.Controls.Add(AboutDialog.Actions(all,none,apply,cancel),0,3);
        if (dialog.ShowDialog(this)!=DialogResult.OK) return;
        table.EndEdit();
        for (int i=0;i<rows.Length;i++) SetCheck(rows[i],Column(rows[i]),list.Items[i].Checked);
        SyncChecks("chamfers");
        SyncChecks("sheetChamfers");
        SyncChecks("maximum");
        SyncChecks("allowance");
        Message($"Подготовка заготовок · включено {list.CheckedItems.Count} из {rows.Length}. Проверьте предпросмотр перед выгрузкой.");
    }
}
