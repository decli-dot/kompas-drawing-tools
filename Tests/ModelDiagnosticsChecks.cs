using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static AssemblyComposition CheckLocalStockFailures()
    {
        static AssemblyComposition Tree(string risk="")
        {
            var data=new AssemblyComposition();
            var top=data.Add(new ComponentRow { Kind=ComponentKind.Product, FileName="jig.a3d", Marking="УЗ.50",
                Problem=ComponentRow.InvalidModel, InvalidOperation=risk=="assembly" ? "Вырез:5" : "",
                ModelErrorCode=risk=="code" ? 145 : 0 });
            void Body(int id,bool current,string mark,string material) => data.Add(new ComponentRow
            {
                Kind=ComponentKind.Body, FileName=risk=="wrong owner" ? "other.a3d" : top.Item.FileName,
                Marking=mark, Material=material, BodyId=id, NoDrawing=true, Rectangle=mark=="УЗ.51",
                Amount=new MaterialAmount(0.3,id==2 && risk=="volume" ? .0006 : .0004),
                Problem=ComponentRow.InvalidModel, CheckedAssemblyBody=current
            },top);
            Body(1,true,"УЗ.51","Лист 2;Ст3");
            Body(2,risk!="duplicate","УЗ.51","Лист 2;Ст3");
            Body(3,true,"УЗ.52","Труба 30х30х3;10");
            data.Add(new ComponentRow {Kind=ComponentKind.Part,FileName="joint.m3d",Marking="УЗ.53-02",
                Problem=ComponentRow.InvalidModel,InvalidOperation=risk=="unknown" ? "" : "Эскиз:7",
                Material="Лист 2;Ст3",Sheet=true},top);
            if (risk=="missing" || risk=="incomplete")
                data.Add(new ComponentRow {Kind=ComponentKind.Part,FileName="branch.m3d",Marking="УЗ.54",
                    MissingLink=risk=="missing",PartiallyLoaded=risk=="incomplete"},top);
            data.ExplainMissingLinks();
            return data;
        }
        var valid=Tree();
        var plate=valid.Rows[1];
        var tube=valid.Rows[2];
        var part=valid.Rows[3];
        Check(plate.Quantity==2 && plate.CanDxf && !plate.CanIges && tube.CanIges && !tube.CanDxf &&
            plate.UsesCheckedBody && tube.UsesCheckedBody && plate.ModelHint==null && tube.ModelHint==null &&
            !valid.Product.ReportProblem && !valid.Product.CanRebuild && !part.CanDxf &&
            valid.Rows.Where(r=>r.ReportProblem).SequenceEqual(new[]{part}) &&
            valid.Rows.SelectMany(ProductionItem.ModelIssues).Count(i=>i.Text.Contains("Эскиз:7"))==1,
            "Only the invalid component is marked when the histories of all local solids are current");
        foreach (string risk in new[]{"assembly","code","unknown","missing","incomplete","wrong owner","duplicate","volume"})
        {
            var guarded=Tree(risk);
            Check(!guarded.Rows[1].CanDxf && !guarded.Rows[1].UsesCheckedBody && guarded.Rows[1].ReportProblem &&
                (risk is "duplicate" or "volume" ? guarded.Rows[2].CanIges : !guarded.Rows[2].CanIges),
                "Unconfirmed manufacturing geometry must stay blocked: "+risk);
        }
        var changed=Tree();
        changed.Rows[1].CheckedAssemblyBody=false;
        bool rejected=false;
        try { valid.CheckCurrent(changed); }
        catch (UserInputException) { rejected=true; }
        Check(rejected,"Revalidation must catch loss of a body-specific approval");
        changed=Tree();
        changed.Rows[1].Amount=new MaterialAmount(0.3,.00039);
        rejected=false;
        try { valid.CheckCurrent(changed); }
        catch (UserInputException) { rejected=true; }
        Check(rejected,"Revalidation must catch a body volume change without a change of identity");
        Console.WriteLine("PASS: isolate verified A3D stock, preserve individual failures and reject stale or mixed bodies.");
        return valid;
    }

    private static void CheckModelDiagnostics()
    {
        var inspected=CheckLocalStockFailures();
        const string operation = "Скругление:17";
        const string partCode = "ДМ.817.035.661.258.042-09";
        var data=new AssemblyComposition();
        var top=data.Add(new ComponentRow { Kind=ComponentKind.Product, FileName="stand.a3d",
            Marking="ДМ.817", Problem=ComponentRow.InvalidModel });
        ComponentNode Plate(ComponentNode owner,string code) => data.Add(new ComponentRow {
            Kind=ComponentKind.Body, FileName=owner.Item.FileName, Marking=code, Name="Вставка",
            Material="Лист 2;Ст3", Rectangle=true, Problem=ComponentRow.InvalidModel },owner);
        var stock=Plate(top,"ДМ.817.111");
        var branch=data.Add(new ComponentRow { Kind=ComponentKind.Assembly, FileName="frame.a3d",
            Marking="ДМ.817.035", Problem=ComponentRow.InvalidModel },top);
        var inner=Plate(branch,"ДМ.817.112");
        var valid=data.Add(new ComponentRow { Kind=ComponentKind.Part, FileName="link.m3d",
            Marking="ДМ.817.035.661.258.042", Sheet=true, Material="Лист 2;Ст3" },branch);
        var faulty=data.Add(new ComponentRow { Kind=ComponentKind.Part, FileName="link.m3d",
            Marking=partCode, Embodiment=2, Problem=ComponentRow.InvalidModel, InvalidOperation=operation },branch);
        var neighbor=data.Add(new ComponentRow { Kind=ComponentKind.Assembly, Marking="ДМ.310",
            FileName="box.a3d", Problem=ComponentRow.InvalidModel, InvalidOperation="Смещение грани:8" },top);
        var second=Plate(neighbor,"ДМ.310.007");
        data.ExplainMissingLinks();
        Check(!top.Item.CanRebuild && !branch.Item.CanRebuild && neighbor.Item.CanRebuild &&
            !data.AllowsRebuild(branch) && !faulty.Item.CanRebuild &&
            faulty.Item.ModelHint==("",operation,true) && valid.Item.ModelHint==null && valid.Item.CanDxf,
            "A nested operation belongs to its own execution and grants no new rebuild permission");
        foreach (var node in new[]{stock,branch,inner,top})
        {
            var row=node.Item;
            Check(row.ModelHint==(partCode,operation,true) && row.Problem.Contains(partCode) && row.Problem.Contains(operation) &&
                !row.CanDxf && !row.CanIges && !row.Problem.Contains(neighbor.Item.InvalidOperation),
                "Follow the failed branch and preserve its blocking status");
        }
        Check(second.Item.ModelHint==(neighbor.Item.Marking,neighbor.Item.InvalidOperation,false) &&
            !second.Item.Problem.Contains(partCode) && second.Item.Problem.Contains(neighbor.Item.Marking),
            "Use the local assembly failure on its own stock");
        var alone=new AssemblyComposition();
        var own=alone.Add(new ComponentRow { Kind=ComponentKind.Part, FileName="plate.m3d", Marking="ТМ.042",
            Problem=ComponentRow.InvalidModel, ModelErrorCode=23 });
        var face=alone.Add(new ComponentRow { Kind=ComponentKind.Body, Name="Опора",
            Problem=ComponentRow.InvalidModel },own);
        alone.ExplainMissingLinks();
        Check(own.Item.Problem.Contains("23") && face.Item.ModelHint?.Source==own.Item.Marking &&
            face.Item.Problem.Contains("детали") && face.Item.Problem.Contains("23"),
            "A part error code stays with the part and its bodies");
        var diagnosed=new AssemblyComposition();
        var contour=diagnosed.Add(new ComponentRow { Kind=ComponentKind.Part, Problem=ComponentRow.InvalidModel,
            ModelErrorCode=304 });
        diagnosed.ExplainMissingLinks();
        Check(contour.Item.ModelHint?.Reason=="Разрыв контура" && contour.Item.Problem.Contains("304") &&
            ComponentRow.OperationProblem("Эскиз:6",145,true).Contains("Потеряна опора") &&
            ComponentRow.OperationProblem("Эскиз:6",145,true).Contains("Эскиз:6") &&
            ComponentRow.ErrorMeaning(0)==null && ComponentRow.ErrorMeaning(9999)==null,
            "Only a documented model error code can identify a concrete cause");
        var unknown=new AssemblyComposition();
        var noName=unknown.Add(new ComponentRow { Kind=ComponentKind.Part, Problem=ComponentRow.InvalidModel });
        unknown.ExplainMissingLinks();
        Check(noName.Item.ModelHint?.Reason=="Перестройте деталь" && !noName.Item.Problem.Contains("код 0") &&
            noName.Item.Problem.Contains("не указал"),"Do not invent an unnamed operation or show zero as an error");
        var repeated=new AssemblyComposition();
        var common=repeated.Add(new ComponentRow {Kind=ComponentKind.Product,Marking="ТМ.1"});
        var first=repeated.Add(new ComponentRow {Kind=ComponentKind.Part,Marking="ТМ.17",FileName="link.m3d"},common);
        repeated.Add(new ComponentRow {Kind=ComponentKind.Part,Marking="ТМ.17",FileName="link.m3d",
            Problem=ComponentRow.InvalidModel, InvalidOperation=operation},common);
        repeated.ExplainMissingLinks();
        Check(first.Item.Quantity==2 && first.Item.ModelHint?.Reason==operation && common.Item.ModelHint==null,
            "Keep failures from a later occurrence without marking a healthy parent");

        using var form=TestWindow(1050,780);
        using var tabs=new TabControl {Dock=DockStyle.Fill};
        var page=new AssemblyPage(autosave:false);
        tabs.TabPages.Add(page);
        form.Controls.Add(tabs);
        form.Show();
        page.ShowComposition();
        page.Display(data);
        var grid=PageField<AssemblyGrid>(page,"table");
        var details=PageField<OptionCheck>(page,"detailed");
        var filter=PageField<OptionCheck>(page,"onlyIssues");
        DataGridViewCell Result(ComponentRow row) => grid.Rows.Cast<DataGridViewRow>()
            .First(r=>r.Tag is ComponentNode n && n.Item==row).Cells["result"];
        details.Checked=false;
        foreach (int w in new[]{1050,470,1050})
        {
            form.ClientSize=new Size(form.Dp(w),form.Dp(w==470 ? 590 : 780));
            Application.DoEvents();
            string label=(string)Result(stock.Item).FormattedValue;
            string prefix="Ошибка · "+operation+"\nДеталь …";
            Check(label.StartsWith(prefix) && label.EndsWith("258.042-09") &&
                partCode.EndsWith("."+label.Substring(prefix.Length)) &&
                ((string)Result(second.Item).FormattedValue).Contains("\nСборка ДМ.310") &&
                Result(stock.Item).ToolTipText.Contains(partCode) && Result(stock.Item).ToolTipText.Contains(operation) &&
                (string)Result(faulty.Item).FormattedValue=="Ошибка\n"+operation,
                "Compact status preserves the execution suffix and operation at "+w);
        }
        details.Checked=true;
        Check(((string)Result(stock.Item).FormattedValue).Contains(partCode) &&
            ((string)Result(stock.Item).FormattedValue).Contains(operation),"Detailed view keeps the full diagnostic");
        details.Checked=false;
        filter.Checked=true;
        Check(Result(stock.Item).OwningRow.Visible && !Result(valid.Item).OwningRow.Visible,
            "Model diagnostics participate in the issue filter");
        filter.Checked=false;
        page.Display(null);
        page.Display(diagnosed);
        Check((string)Result(contour.Item).FormattedValue=="Ошибка\nРазрыв контура",
            "A known code without an operation shows a short cause");
        page.Display(repeated);
        Check((string)Result(first.Item).FormattedValue=="Ошибка\n"+operation,
            "Reopening a composition cannot retain a previous model origin");
        page.Display(inspected);
        var checkedPlate=Result(inspected.Rows[1]);
        var badPart=Result(inspected.Rows[3]);
        Check(string.IsNullOrEmpty(Result(inspected.Product).Value as string) &&
            string.IsNullOrEmpty(checkedPlate.Value as string) &&
            (string)badPart.FormattedValue=="Ошибка\nЭскиз:7",
            "A child error is not a status on the product or its verified plates");
        filter.Checked=true;
        Check(!checkedPlate.OwningRow.Visible && badPart.OwningRow.Visible,
            "The issue filter hides independently verified plates");
        filter.Checked=false;
        var sheets=new AssemblyComposition();
        var product=sheets.Add(new ComponentRow {Kind=ComponentKind.Product,Marking="ПК.12"});
        var conflict=sheets.Add(new ComponentRow {Kind=ComponentKind.Part, Marking="ПК.12.031",
            Sheet=true, Material="Лист 1,5;Ст3",ModelThickness=2},product).Item;
        var cone=sheets.Add(new ComponentRow {Kind=ComponentKind.Body,Marking="ПК.12.032",Material="Лист 8;Ст3",
            FlatIssue="Коническая поверхность. Проверьте фаску или зенковку"},product).Item;
        var more=sheets.Add(new ComponentRow {Kind=ComponentKind.Part, Marking="ПК.12.033",
            Material="Лист 2;Ст3",Sheet=true,ModelThickness=2,DensityIssue="Проверьте плотность",
            GaugeIssue="Материал 2 мм, модель 5 мм. Сверьте толщину по КД."},product).Item;
        page.Display(sheets);
        foreach (int width in new[]{1050,470,1050})
        {
            form.ClientSize=new Size(form.Dp(width),form.Dp(width==470 ? 590 : 780));
            Application.DoEvents();
            string sizes=(string)Result(conflict).FormattedValue;
            Check(!conflict.CanDxf && sizes.StartsWith("Ошибка\nЛист 1,5 · ") && sizes.Contains(" 2") &&
                !sizes.Contains("…") && Result(conflict).ToolTipText.Contains(conflict.ThicknessIssue),
                "Show both gauge values, never shorten a dimension");
            Check((string)Result(cone).FormattedValue=="Ошибка\nКоническая грань" &&
                Result(cone).ToolTipText.Contains("фаску или зенковку"),"Identify the cone without guessing its purpose");
            string grouped=(string)Result(more).FormattedValue;
            Check(grouped.Contains("+1") && grouped.Contains("Лист 2 · модель 5 мм") &&
                !more.CanDxf,"Use the conflicting occurrence even when the first body has the right thickness");
        }
        Console.WriteLine("PASS: model operation, execution, inherited stock diagnostics and compact grid.");
    }
}
