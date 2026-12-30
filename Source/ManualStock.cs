using System;
using System.Globalization;

namespace KompasDrawingTools;

// A decision belongs to one measured position of this composition only.
// The original material, source key and export permissions never change.
internal sealed class ManualStock
{
    internal readonly BlankKind Kind;
    internal readonly double? Diameter, Wall, Length;
    internal readonly string Material;
    private ManualStock(BlankKind kind,string material,double? length=null,double? diameter=null,double? wall=null) =>
        (Kind,Material,Length,Diameter,Wall)=(kind,material,length,diameter,wall);

    internal string Description => "Выбрано вручную · "+(Kind switch
    {
        BlankKind.ReadyPart => "готовая деталь, шт.",
        BlankKind.SealProfile => "уплотнительный профиль",
        _ => Material.Split(';')[0]
    })+(Length is double mm ? " · отрезок "+ProductMaterial.Mm(mm)+" мм с припуском" : "");

    internal static bool Available(ComponentRow row) =>
        row.IsItem && !row.Sheet && !row.Spec.Sheet && !row.Spec.Billet && !row.Spec.BarStock && !row.Spec.RoundBar &&
        row.CuttingTube==null && row.Problem=="" && !row.MissingLink && !row.PartiallyLoaded && row.StockIssue=="" &&
        row.SheetIssue=="" && row.BeamIssue=="" && row.MissingTubeStock=="" && !row.AssemblyMachining &&
        !row.SourceChanged && (row.Seal!=null || row.Turned!=null || ReadyOnly(row));

    // Complex solids need an explicit procurement decision. Without verified
    // dimensions they can only be counted in pieces, never sent to cutting.
    internal static bool ReadyOnly(ComponentRow row) =>
        row.Kind==ComponentKind.Part && !row.HasBodies && row.Turned==null && row.Seal==null &&
        row.Spec.FlatCandidate && row.StockReason!="" && row.FlatIssue=="" && row.FeatureProblem=="" &&
        !row.CanDxf && !row.CanIges && BlankTypes.For(row)==BlankKind.Unknown;

    private static double Read(string text,string name)
    {
        if (!decimal.TryParse(text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out decimal n) || n<=0 || n>1000000m || decimal.Round(n,3)!=n)
            throw new UserInputException(name+" в миллиметрах · укажите положительное число до 1 000 000 с точностью до 0,001 мм.");
        return (double)n;
    }

    internal static ManualStock Create(ComponentRow row,BlankKind kind,string length="",string diameter="",string wall="")
    {
        if (!Available(row)) throw new UserInputException("Для этой позиции выбор заготовки недоступен. Обновите состав.");
        if (kind==BlankKind.ReadyPart) return new ManualStock(kind,row.Material);
        double l=Read(length,"Длина");
        if (kind==BlankKind.SealProfile && row.Seal!=null)
            return new ManualStock(kind,row.Material,l);
        if (kind is not (BlankKind.RoundBar or BlankKind.RoundTube) || row.Turned is not { } part)
            throw new UserInputException("Вид заготовки не соответствует детали.");
        double d=Read(diameter,"Наружный диаметр");
        if (l<part.Depth-.00001 || d<part.Diameter-.00001)
            throw new UserInputException("Заготовка меньше детали. "+part.Limits+". Учтите припуск на обработку.");
        double? t=null;
        string stock="Круг "+ProductMaterial.Mm(d);
        if (kind==BlankKind.RoundTube)
        {
            t=Read(wall,"Толщина стенки");
            if (d<=2*t) throw new UserInputException("Стенка должна быть меньше половины наружного диаметра.");
            if (part.Bore<=0 || d-2*t>part.Bore+.00001)
                throw new UserInputException("Внутренний диаметр трубы больше отверстия детали. "+part.Limits+".");
            if (l>12000) throw new UserInputException("Для трубы длиннее 12 000 мм требуется специальный хлыст.");
            stock="Труба "+ProductMaterial.Mm(d)+"х"+ProductMaterial.Mm(t.Value);
        }
        string material=stock+";"+row.Material;
        var spec=new ProductMaterial(material);
        if (spec.OuterDiameter!=d || spec.WallThickness!=t || spec.SectionAreaMm2 is not >0 ||
            (kind==BlankKind.RoundTube ? !spec.RoundPipe : !spec.RoundBar))
            throw new UserInputException("Не удалось проверить сечение заготовки.");
        return new ManualStock(kind,material,l,d,t);
    }

    internal ComponentRow CuttingCopy(ComponentRow row)
    {
        if (!Available(row)) throw new UserInputException("Изменились данные модели. Повторите выбор заготовки.");
        if (Kind is not (BlankKind.RoundBar or BlankKind.RoundTube)) return row;
        var stock=row.ForBranch(row.Quantity);
        stock.Material=Material;
        if (Kind==BlankKind.RoundBar) stock.BarLengthMm=Length;
        else stock.TubeLengthMm=Length;
        return stock;
    }
}
