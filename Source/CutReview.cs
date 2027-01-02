using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// A part cut from one sheet cannot keep an island floating inside a hole.
// An annotation or both rims of a countersink can produce this projection.
// Keep the native curves for review and require an explicit decision per part.
internal sealed class CutReview
{
    internal readonly FlatArea.Loop[] Rings;
    internal readonly (FlatArea.Loop Inner,FlatArea.Loop Outer)[] Bores;
    private readonly CuttingDxf flat;
    private readonly HashSet<FlatArea.Loop> engraving=new();
    private readonly HashSet<FlatArea.Loop> omitted=new();
    private readonly HashSet<FlatArea.Loop> confirmed=new();
    internal int Confirmed => confirmed.Count;
    internal int Engraved => engraving.Count;
    internal int Excluded => omitted.Count;
    internal bool Engrave(FlatArea.Loop path) => engraving.Contains(path);
    internal bool Exclude(FlatArea.Loop path) => omitted.Contains(path);
    internal static bool Concentric(FlatArea.Loop path) =>
        path.Depth==2 && path.Circle is { } small && path.Parent?.Circle is { } big &&
        Math.Abs(small.X-big.X)<.00001 && Math.Abs(small.Y-big.Y)<.00001 && big.Radius>small.Radius;

    internal static string Problem(IReadOnlyList<FlatArea.Loop> rings,HashSet<string>? approved=null)
    {
        var nested=rings.Where(r=>r.Depth>=2 && (approved==null || !approved.Contains(SheetLayoutFile.Geometry(r.Curves)))).ToArray();
        if (nested.Length==0) return "";
        string message=nested.All(Concentric)
            ? "Две кромки одного отверстия на слое реза. Проверьте конус или зенковку и выберите диаметр заготовки"
            : "Контур внутри выреза. Проверьте надписи и отделите гравировку от реза";
        return message+" в «Раскрой → Контуры реза». DXF и размещение остановлены";
    }

    internal CutReview(CuttingDxf source,CutSelection? saved=null)
    {
        flat=source;
        var paths=new List<FlatArea.Loop>();
        if (FlatArea.Measure(flat,paths)==null || paths.Count==0)
            throw new UserInputException("Для выбора обработки нужны замкнутые контуры заготовки.");
        Rings=paths.ToArray();
        Bores=Rings.Where(r=>Concentric(r) && Rings.Count(x=>x.Parent==r.Parent)==1 &&
            !Rings.Any(x=>x.Parent==r)).Select(r=>(r,r.Parent!)).ToArray();
        if (saved!=null)
        {
            saved.Restore(flat,Rings,engraving,omitted,confirmed);
            if (omitted.Any(r=>!Bores.Any(p=>r==p.Inner || r==p.Outer)) || engraving.Any(r=>r.Depth==0))
                throw new UserInputException("Изменилась вложенность контуров. Повторите выбор обработки.");
        }
    }

    internal bool CanEngrave(FlatArea.Loop path) => path.Depth>0 && !Bores.Any(p=>p.Inner==path || p.Outer==path);

    // Move the complete glyph, including islands. Moving only its nested
    // rings would leave the outside of a letter on the cutting layer.
    internal static FlatArea.Loop Root(FlatArea.Loop path)
    {
        while (path.Parent is { Depth: >0 } parent) path=parent;
        return path;
    }

    internal void Mark(IEnumerable<FlatArea.Loop> selected,bool value)
    {
        var roots=new HashSet<FlatArea.Loop>(selected.Where(CanEngrave).Select(Root));
        foreach (var path in Rings.Where(r=>roots.Contains(Root(r))))
        {
            if (value) { engraving.Add(path); confirmed.Remove(path); }
            else
            {
                engraving.Remove(path);
                if (path.Depth>1) confirmed.Add(path);
            }
        }
    }

    internal void Diameter(bool smaller)
    {
        foreach (var pair in Bores) Diameter(pair,smaller);
    }

    internal void Diameter((FlatArea.Loop Inner,FlatArea.Loop Outer) pair,bool smaller)
    {
        if (!Bores.Contains(pair)) throw new UserInputException("Неизвестная пара кромок.");
        omitted.Remove(smaller ? pair.Inner : pair.Outer);
        omitted.Add(smaller ? pair.Outer : pair.Inner);
    }

    internal void Clear()
    {
        engraving.Clear();
        confirmed.Clear();
        omitted.Clear();
    }

    internal bool Pending(FlatArea.Loop path) => path.Depth>1 && !engraving.Contains(path) &&
        !confirmed.Contains(path) && !omitted.Contains(path) && (path.Parent==null || !omitted.Contains(path.Parent));
    internal bool Resolved => !Rings.Any(Pending);

    internal CuttingDxf Process()
    {
        if (!Resolved) throw new UserInputException(Problem(Rings));
        var result=flat.Route(engraving.SelectMany(r=>r.Curves),omitted.SelectMany(r=>r.Curves));
        if (confirmed.Count>0)
            result.ApprovedIslands=new HashSet<string>(confirmed.Select(r=>SheetLayoutFile.Geometry(r.Curves)));
        if (!result.Closed || FlatArea.Measure(result)==null || result.CutIssue.Length!=0)
            throw new UserInputException("Не подтверждён итоговый контур реза. Повторите выбор обработки.");
        return result;
    }

    internal string SelectedSizes => string.Join(", ",Bores
        .Where(p=>Exclude(p.Inner) || Exclude(p.Outer))
        .Select(p=>"Ø"+ProductMaterial.Mm(2*(Exclude(p.Inner) ? p.Outer : p.Inner).Circle!.Value.Radius))
        .Distinct());

    internal CutSelection Confirm() => new(flat,Process(),SelectedSizes,engraving,omitted,confirmed);
}

// No global toggle and no remembered diameters for unrelated parts. A new
// projection must reproduce exactly the cut paths shown to the operator.
internal sealed class CutSelection
{
    private readonly string source;
    private readonly HashSet<string> engraved,removed,confirmed;
    internal readonly string Key,Description;
    internal const string Stale="Обработка контуров изменилась. Повторите расчёт раскроя.";

    internal CutSelection(CuttingDxf flat,CuttingDxf result,string sizes,IEnumerable<FlatArea.Loop> marking,
        IEnumerable<FlatArea.Loop> omit,IEnumerable<FlatArea.Loop> keep)
    {
        source=SheetLayoutFile.Geometry(flat.Geometry);
        // A version records the decision fingerprint, never a reusable approval.
        Key=source+"/"+SheetLayoutFile.Geometry(result.Geometry);
        engraved=new HashSet<string>(marking.Select(r=>SheetLayoutFile.Geometry(r.Curves)));
        removed=new HashSet<string>(omit.Select(r=>SheetLayoutFile.Geometry(r.Curves)));
        confirmed=new HashSet<string>(keep.Select(r=>SheetLayoutFile.Geometry(r.Curves)));
        Description="Контуры реза"+
            (removed.Count>0 ? $" · рез {sizes} мм · исключено кромок {removed.Count}" : "")+
            (engraved.Count>0 ? $" · на слой {CuttingDxf.EngravingLayer} перенесено {engraved.Count}" : "")+
            (confirmed.Count>0 ? $" · подтверждено вложенных вырезов {confirmed.Count}" : "");
    }

    internal void Restore(CuttingDxf flat,FlatArea.Loop[] rings,HashSet<FlatArea.Loop> marking,HashSet<FlatArea.Loop> omit,HashSet<FlatArea.Loop> keep)
    {
        const string changed="Контуры изменились. Заново выберите обработку в «Раскрой → Контуры реза».";
        if (SheetLayoutFile.Geometry(flat.Geometry)!=source) throw new UserInputException(changed);
        foreach (var path in rings)
        {
            string id=SheetLayoutFile.Geometry(path.Curves);
            if (engraved.Contains(id)) marking.Add(path);
            if (removed.Contains(id)) omit.Add(path);
            if (confirmed.Contains(id)) keep.Add(path);
        }
        if (marking.Count!=engraved.Count || omit.Count!=removed.Count || keep.Count!=confirmed.Count) throw new UserInputException(changed);
    }

    internal CuttingDxf Apply(CuttingDxf source)
    {
        var result=new CutReview(source,this).Process();
        result.Selection=this;
        return result;
    }
}
