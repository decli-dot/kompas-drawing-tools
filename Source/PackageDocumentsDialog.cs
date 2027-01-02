using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class PackageDocumentsDialog : ListDialog
{
    internal readonly List<PackageDocument> Documents;

    internal PackageDocumentsDialog(DesignationPlan plan,IEnumerable<PackageDocument> source)
        : base("Связи с КД",new Size(840,552),new Size(580,457),"Чертежи и спецификации",
            Symbol.Link,"Документ, модель или часть пути",106)
    {
        Documents=source.Select(d=>d.Draft()).ToList();
        var models=plan.Items.Where(i=>!i.Library && !i.Local).ToArray();
        var names=models.Select(i=>(i.Original+"  "+i.Source.DisplayName).Trim()).ToArray();
        foreach (var group in Enumerable.Range(0,names.Length).GroupBy(i=>names[i],AssemblyPackage.Paths).Where(g=>g.Count()>1))
            foreach (int i in group) names[i]+=" · "+models[i].Source.FileName;
        var indexes=models.Select((m,i)=>(m,i)).ToDictionary(p=>p.m,p=>p.i);
        int Index(PackageDocument doc)=>doc.Owner!=null && indexes.TryGetValue(doc.Owner,out int i) ? i : -1;
        var list=DialogLayout.Table(this,"Связи документов с моделями");
        DialogLayout.Column(list,"document","Документ",37);
        DialogLayout.Column(list,"model","Исходная модель",35);
        DialogLayout.Column(list,"folder","Папка",28);
        list.CellFormatting+=(_,e)=>
        {
            if (e.ColumnIndex!=2 || e.RowIndex<0 || e.Value is not string path) return;
            int width=list.Columns[2].Width-e.CellStyle.Padding.Horizontal-list.Dp(6);
            if (width>0) e.Value=ExportDestination.Compact(path,s=>TextRenderer.MeasureText(s,list.Font).Width<=width);
        };
        ShortenFileNames(list);
        var model=Choice();
        model.Items.AddRange(names);
        var add=new CommandButton("Добавить…",Glyph.Add);
        var remove=new CommandButton("Исключить") { Icon=Symbol.Exclude };
        var skip=new CommandButton("Исключить спорные",style:CommandStyle.Quiet)
            { Icon=Symbol.Exclude,AccessibleName="Исключить спорные" };
        var done=new CommandButton("Применить",style:CommandStyle.Accent) { DialogResult=DialogResult.OK };
        BodyGrid.Controls.Remove(Note);
        var editing=Grid(1,3);
        Rows(editing,31,34,0);
        editing.TabIndex=2;
        editing.Controls.Add(Caption("Модель для документа",Small,Muted),0,0);
        var bar=Grid(3,1);
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(new InputField(model,"Модель для документа") { Margin=new Padding(0,0,10,0) },0,0);
        bar.Controls.Add(add,1,0);
        remove.Margin=new Padding(8,0,0,0);
        bar.Controls.Add(remove,2,0);
        editing.Controls.Add(bar,0,1);
        editing.Controls.Add(Note,0,2);
        BodyGrid.Controls.Add(editing,0,3);
        Attach(list,done,more:skip);
        bool filling=false;
        PackageDocument? Current()=>list.CurrentRow?.Tag as PackageDocument;
        void SelectModel()
        {
            if (filling) return;
            var doc=Current();
            remove.Enabled=doc!=null;
            model.SelectedIndex=doc==null ? models.Length>0 ? 0 : -1 : Index(doc);
            add.Enabled=model.SelectedIndex>=0;
        }
        void Fill(PackageDocument? select=null)
        {
            select??=Current();
            int old=list.CurrentRow?.Index ?? 0;
            int keep=-1;
            filling=true;
            list.Rows.Clear();
            int pending=Documents.Count(d=>d.Pending);
            list.Columns[2].Visible=pending!=0 || Documents.GroupBy(d=>Path.GetFileName(d.Path),AssemblyPackage.Paths).Any(g=>g.Count()>1);
            foreach (var doc in Documents)
            {
                int i=Index(doc);
                string owner=doc.Pending ? doc.ReviewReason : i<0 ? "Выберите модель" : names[i];
                if (!Matches(doc.Path,owner)) continue;
                string folder=Path.GetDirectoryName(doc.Path) ?? "";
                int n=list.Rows.Add(Path.GetFileName(doc.Path),owner,folder);
                var row=list.Rows[n];
                row.Tag=doc;
                row.Cells[0].ToolTipText=doc.Path;
                row.Cells[1].ToolTipText=owner;
                row.Cells[2].ToolTipText=folder;
                if (doc.Pending) row.Cells[1].Style.ForeColor=Warning;
                if (doc==select) keep=n;
            }
            if (list.Rows.Count!=0)
                list.CurrentCell=list.Rows[keep>=0 ? keep : Math.Min(old,list.Rows.Count-1)].Cells[0];
            filling=false;
            SelectModel();
            Results(list.Rows.Count,Documents.Count,"Документов","Выберите модель и добавьте чертежи или спецификации.");
            done.Enabled=pending==0;
            skip.Visible=pending>1;
            SetLiveText(Note,pending!=0 ? $"Проверьте документы · {pending}. Выберите модель или исключите документ."+
                (Query.Length==0 ? "" : " Учтены и скрытые строки.") :
                Query.Length==0 ? "Проверьте связи, подобранные по именам. При копировании их проверит КОМПАС." :
                "Поиск скрывает строки. Изменения сохранятся для всего списка.");
        }
        list.SelectionChanged+=(_,_)=>SelectModel();
        model.SelectionChangeCommitted+=(_,_)=>
        {
            int i=model.SelectedIndex;
            if (i<0) return;
            add.Enabled=true;
            if (Current() is not PackageDocument doc) return;
            bool pending=doc.Pending;
            doc.Owner=models[i];
            if (pending || Query.Length!=0) Fill(doc);
            else
            {
                var cell=list.CurrentRow!.Cells[1];
                cell.Value=cell.ToolTipText=names[i];
            }
        };
        add.Click+=(_,_)=>
        {
            if (model.SelectedIndex<0) return;
            using var picker=new OpenFileDialog { Multiselect=true,Filter="Чертежи и спецификации|*.cdw;*.spw" };
            if (picker.ShowDialog(this)!=DialogResult.OK) return;
            var owner=models[model.SelectedIndex];
            PackageDocument? last=null;
            foreach (string file in picker.FileNames)
                if (!Documents.Any(d=>AssemblyPackage.Paths.Equals(d.Path,file)))
                    Documents.Add(last=new PackageDocument(file,owner));
            if (last==null) return;
            if (Query.Length!=0) ClearQuery();
            Fill(last);
        };
        remove.Click+=(_,_)=>
        {
            if (Current() is not PackageDocument doc) return;
            Documents.Remove(doc);
            Fill();
        };
        skip.Click+=(_,_)=>
        {
            var unresolved=Documents.Where(d=>d.Pending).ToArray();
            if (!ContentDialog.Ask(this,"Исключить спорные документы?",
                $"Из списка будут исключены все неподтверждённые документы · {unresolved.Length}, включая скрытые поиском. Файлы останутся на диске.",
                "Исключить",details:string.Join("\n",unresolved.Select(d=>d.ReviewReason+" · "+d.Path)))) return;
            Documents.RemoveAll(d=>d.Pending);
            Fill();
        };
        QueryChanged+=()=>Fill();
        Fill();
    }
}
