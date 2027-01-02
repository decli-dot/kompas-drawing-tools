using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ManualStockDialog : Form
{
    private readonly ComboBox positions=Choice(), kinds=Choice();
    private readonly List<BlankKind> modes=new();
    private readonly TextBox diameter=new(), wall=new(), length=new();
    private readonly Label model=Caption("",Strong), hint=Caption("",Body), status=Caption("",Small);
    private readonly CommandButton apply=new("Применить",style:CommandStyle.Accent);
    private readonly Label material=Caption("",Small,Muted);
    private readonly ToolTip tips=new();
    private readonly TableLayoutPanel sizes=Grid(3,2);
    private readonly ComponentRow[] rows;
    private bool filling;
    private int dimensionCount=-1;
    private readonly Dictionary<ComponentRow,(int Mode,string Length,string Diameter,string Wall)> drafts=new();
    internal ComponentRow Item { get; private set; }=null!;
    internal ManualStock? Selection { get; private set; }

    internal ManualStockDialog(ComponentRow[] choices,ComponentRow? current)
    {
        rows=choices;
        Configure(this,"Выбрать заготовку",new Size(624,492),new Size(490,524));
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        MinimizeBox=false;
        var body=DialogLayout.Body(24,34,84,26,34,0,0,46);
        body.RowStyles[5].SizeType=SizeType.AutoSize;
        sizes.AutoSize=true;
        sizes.AutoSizeMode=AutoSizeMode.GrowAndShrink;
        body.Controls.Add(Caption("Позиция в составе",Small,Muted),0,0);
        body.Controls.Add(new InputField(positions,"Позиция в составе") { TabIndex=0 },0,1);
        var card=DialogLayout.Card(Symbol.Details,model,material);
        card.Margin=new Padding(0,12,0,4);
        body.Controls.Add(card,0,2);
        body.Controls.Add(Caption("Вид заготовки",Small,Muted),0,3);
        body.Controls.Add(new InputField(kinds,"Вид заготовки") { TabIndex=1 },0,4);

        sizes.TabIndex=2;
        sizes.Padding=new Padding(0,8,0,0);
        Rows(sizes,26,34);
        void Field(int col,string caption,TextBox input)
        {
            sizes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
            sizes.Controls.Add(Caption(caption,Small,Muted),col,0);
            sizes.Controls.Add(new InputField(input,caption) { TabIndex=col,
                Margin=new Padding(0,0,col==2 ? 0 : 10,0) },col,1);
            input.TextChanged+=(_,_)=>UpdateChoice();
        }
        Field(0,"Длина, мм",length);
        Field(1,"Диаметр, мм",diameter);
        Field(2,"Стенка, мм",wall);
        body.Controls.Add(sizes,0,5);
        body.Controls.Add(hint,0,6);
        body.Controls.Add(status,0,7);
        DialogLayout.Editor(this,body,apply);
        apply.Click+=(_,_)=>Confirm();
        positions.SelectedIndexChanged+=(_,_)=>LoadPosition();
        kinds.SelectedIndexChanged+=(_,_)=>UpdateChoice();
        foreach (var row in rows)
            positions.Items.Add($"{row.Quantity} шт. · {row.Description}"+(row.Manual!=null ? " · вручную" : ""));
        positions.SelectedIndex=Math.Max(0,Array.IndexOf(rows,current));
        Shown+=(_,_)=>{ if (rows.Length==1) kinds.Focus(); else positions.Focus(); };
    }

    private void LoadPosition()
    {
        if (positions.SelectedIndex<0) return;
        filling=true;
        if (Item!=null) drafts[Item]=(kinds.SelectedIndex,length.Text,diameter.Text,wall.Text);
        Item=rows[positions.SelectedIndex];
        tips.SetToolTip(positions,positions.Text);
        model.Text=ManualStock.ReadyOnly(Item) ? Item.StockReason :
            Item.Turned?.Limits ?? (Item.Seal?.Measurements is { Length:>0 } measures
            ? measures : "Уплотнительный профиль · длина в модели не задана");
        material.Text=string.IsNullOrWhiteSpace(Item.FullMaterial) ? "Материал не указан" : Item.FullMaterial;
        tips.SetToolTip(model,model.Text);
        tips.SetToolTip(material,material.Text);
        modes.Clear();
        kinds.Items.Clear();
        void Add(BlankKind kind,string text) { modes.Add(kind); kinds.Items.Add(text); }
        Add(BlankKind.Unknown,Item.Manual==null ? "По модели" : "По модели · снять ручной выбор");
        if (Item.Seal!=null) Add(BlankKind.SealProfile,"Уплотнительный профиль · отрезок");
        else if (Item.Turned!=null)
        {
            Add(BlankKind.RoundBar,"Круг");
            if (Item.Turned?.Bore>0) Add(BlankKind.RoundTube,"Круглая труба");
        }
        Add(BlankKind.ReadyPart,"Готовая деталь · целиком");
        static string Mm(double? value) => value is double mm ? ProductMaterial.Mm(mm) : "";
        var previous=Item.Manual;
        if (!drafts.TryGetValue(Item,out var draft))
            draft=(modes.IndexOf(previous?.Kind ?? BlankKind.Unknown),Mm(previous?.Length),Mm(previous?.Diameter),Mm(previous?.Wall));
        kinds.SelectedIndex=draft.Mode;
        length.Text=draft.Length;
        diameter.Text=draft.Diameter;
        wall.Text=draft.Wall;
        filling=false;
        UpdateChoice();
    }

    private void UpdateChoice()
    {
        if (filling || kinds.SelectedIndex<0) return;
        var kind=modes[kinds.SelectedIndex];
        length.Enabled=kind is BlankKind.RoundBar or BlankKind.RoundTube or BlankKind.SealProfile;
        diameter.Enabled=kind is BlankKind.RoundBar or BlankKind.RoundTube;
        wall.Enabled=kind==BlankKind.RoundTube;
        int count=wall.Enabled ? 3 : diameter.Enabled ? 2 : length.Enabled ? 1 : 0;
        if (dimensionCount!=count)
        {
            dimensionCount=count;
            sizes.SuspendLayout();
            for (int i=0;i<3;i++)
            {
                sizes.ColumnStyles[i].SizeType=i<count ? SizeType.Percent : SizeType.Absolute;
                sizes.ColumnStyles[i].Width=i<count ? 100 : 0;
            }
            foreach (Control field in sizes.Controls)
            {
                int column=sizes.GetColumn(field);
                field.Visible=column<count;
                field.Margin=field is InputField && column<count-1 ? new Padding(0,0,IsHandleCreated ? sizes.Dp(10) : 10,0) : Padding.Empty;
            }
            sizes.Visible=count>0;
            sizes.ResumeLayout();
        }
        hint.Text=kind switch
        {
            BlankKind.ReadyPart=>"Подтвердите поставку целиком. Деталь учитывается в штуках без раскроя и расчёта массы заготовки.",
            BlankKind.SealProfile=>"Введите длину одного отрезка с припуском. Измерения модели приведены для справки.",
            BlankKind.RoundBar or BlankKind.RoundTube=>"Введите размеры одной заготовки с припуском. Сверьте материал и допуски по чертежу.",
            _ when Item.Manual!=null=>"После применения программа снова определит вид заготовки по модели и чертежу.",
            _ when ManualStock.ReadyOnly(Item)=>"Прокат по геометрии не подтверждён. Если деталь поступает целиком, выберите «Готовая деталь».",
            _=>"Выберите способ поставки. Подтверждённый выбор действует до обновления состава."
        };
        try
        {
            Selection=kind==BlankKind.Unknown ? null : ManualStock.Create(Item,kind,length.Text,diameter.Text,wall.Text);
            apply.Enabled=Selection?.Description!=Item.Manual?.Description;
            status.ForeColor=Muted;
            SetLiveText(status,Selection?.Description ?? (Item.Manual==null ?
                "Исходная модель останется без изменений." : "Сейчас · "+Item.Manual.Description));
        }
        catch (UserInputException ex)
        {
            Selection=null;
            apply.Enabled=false;
            status.ForeColor=Error;
            SetLiveText(status,ex.Message,true);
        }
        tips.SetToolTip(status,status.Text);
    }

    private void Confirm()
    {
        UpdateChoice();
        if (!apply.Enabled) return;
        string choice=Selection?.Description ?? "Вернуть определение по модели";
        string text=choice+"\r\n\r\nВыбор действует для всех экземпляров до обновления состава. "+
            "Исходные файлы останутся без изменений.";
        if (ContentDialog.Ask(this,"Подтвердите выбор заготовки",text,"Применить",
            new DialogSubject(Item.Description+" · "+Item.Quantity+" шт.",Item.FullMaterial,Symbol.Drawing)))
            DialogResult=DialogResult.OK;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed partial class AssemblyPage
{
    private void ChooseStock()
    {
        var data=composition;
        if (data==null || Busy) return;
        var rows=data.Positions.Where(ManualStock.Available).OrderBy(r=>r.ExportMarking).ThenBy(r=>r.Name).ToArray();
        if (rows.Length==0)
        {
            ContentDialog.Warn(this,"Выбрать заготовку",
                "Нет позиций для ручного выбора. Проверьте связи, материал и геометрию моделей и обновите состав.");
            return;
        }
        var current=InReports ? reportView?.SelectedPart : (table.CurrentRow?.Tag as ComponentNode)?.Item;
        using var dialog=new ManualStockDialog(rows,current);
        if (dialog.ShowDialog(this)!=DialogResult.OK || composition!=data || Busy) return;
        var row=dialog.Item;
        row.Manual=dialog.Selection;
        lastLayout=null;
        InvalidateReports();
        UpdatePositionKind(row,BlankTypes.For(row));
        review.Remove(row);
        verified.Remove(row);
        notices.RemoveAll(i=>i.Item==row);
        coverage="Изменён выбор заготовки. Для обновления результатов повторите проверку изделия.";
        RefreshChecks();
        if (!InReports) ShowDetail(false);
        Message((row.Manual?.Description ?? "Возвращено определение по модели")+". Пересчитайте отчёт.");
    }
}
