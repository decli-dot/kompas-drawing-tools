using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class AssemblyComposition
{
    private AssemblyComposition? original;
    internal AssemblyComposition Complete => original ?? this;
    internal string[] Omitted { get; private set; }=Array.Empty<string>();

    // A shared M3D may remain in another branch. Start from occurrence counts,
    // never subtract a component's total quantity from the whole product.
    internal AssemblyComposition ExceptBranches(IEnumerable<string> keys)
    {
        var skip=new HashSet<string>(keys,StringComparer.OrdinalIgnoreCase);
        if (skip.Count==0) return Complete;
        var root=Complete.Root;
        if (root.Children.Count(n=>skip.Contains(n.Item.Key))!=skip.Count)
            throw new UserInputException("Позиции замен изменились. Выберите варианты по спецификации заново.");
        var result=new AssemblyComposition { original=Complete,Reference=Reference,Excluded=Excluded,Omitted=skip.ToArray() };
        void Copy(ComponentNode node,ComponentNode? parent)
        {
            if (node.Parent==root && skip.Contains(node.Item.Key)) return;
            var copy=result.Add(node.Item.ForBranch(node.Instances),parent);
            foreach (var child in node.Children) Copy(child,copy);
        }
        Copy(root,null);
        result.Product.Variant="Исключено по выбору · "+string.Join(", ",
            root.Children.Where(n=>skip.Contains(n.Item.Key)).Select(n=>n.Item.ExportMarking));
        return result;
    }
}

internal sealed class SpecificationAlternative
{
    internal readonly ComponentRow Part,Replacement;
    internal readonly int Position,Other;
    private SpecificationAlternative(ComponentRow part,int position,ComponentRow replacement,int other) =>
        (Part,Position,Replacement,Other)=(part,position,replacement,other);

    // Only an explicit, unambiguous two-position note can be offered. The user
    // chooses the branch. Similar names or identical geometry are insufficient.
    internal static List<SpecificationAlternative> Match(AssemblyComposition tree,
        IEnumerable<(int Position,string Code,string Note)> entries)
    {
        var groups=entries.GroupBy(e=>e.Position).ToDictionary(g=>g.Key,g=>g.ToArray());
        var parts=tree.Complete.Root.Children.ToLookup(n=>n.Item.ExportMarking,StringComparer.OrdinalIgnoreCase);
        ComponentRow Resolve(int position)
        {
            if (groups.TryGetValue(position,out var rows))
            {
                var codes=rows.Select(e=>ExportFiles.WithoutCode(e.Code)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (codes.Length==1 && codes[0].Length!=0 && parts[codes[0]].Count()==1)
                    return parts[codes[0]].Single().Item;
            }
            throw new UserInputException($"Позиция {position} не имеет однозначного соответствия в верхнем уровне сборки.");
        }
        var result=new List<SpecificationAlternative>();
        var used=new HashSet<ComponentRow>();
        foreach (var pair in groups)
        {
            var targets=pair.Value.Select(e=>Regex.Match(e.Note,
                @"^\s*(?:(?:доп\.?|допускается)\s+)?замена\s+на\s+поз(?:ицию)?\.?\s*№?\s*(\d+)\s*\.?\s*$",
                RegexOptions.IgnoreCase)).Where(m=>m.Success).Select(m=>m.Groups[1].Value).Distinct().ToArray();
            if (targets.Length==0) continue;
            if (targets.Length!=1 || !int.TryParse(targets[0],out int other))
                throw new UserInputException($"Неоднозначная замена у позиции {pair.Key}.");
            var part=Resolve(pair.Key);
            var replacement=Resolve(other);
            if (!used.Add(part) || !used.Add(replacement))
                throw new UserInputException("Пересекающиеся замены. Проверьте позиции в спецификации.");
            result.Add(new SpecificationAlternative(part,pair.Key,replacement,other));
        }
        return result;
    }
}

internal sealed partial class KompasAssembly
{
    internal List<SpecificationAlternative> ReadAlternatives(AssemblyComposition data,string path,CancellationToken token)
    {
        path=Path.GetFullPath(path);
        if (!path.EndsWith(".spw",StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new UserInputException("Выберите спецификацию КОМПАСа (.spw).");
        using var current=ActiveAssembly();
        data.CheckCurrent(Read(token));
        using var docs=application.RequireObject("Documents");
        using var existing=docs.GetObject("Item",path);
        using var doc=existing?.Retain() ?? docs.Call("Open",path,false,true) as ComDispatch ??
            throw new UserInputException("КОМПАС не открыл спецификацию.");
        if (!string.Equals(doc.Get<string>("PathName"),path,StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("КОМПАС вернул другой документ.");
        try
        {
            using var sp=As(doc,"ISpecificationDocument");
            using var descriptions=sp.RequireObject("SpecificationDescriptions");
            using var active=descriptions.RequireObject("Active");
            using var objects=active.RequireObject("BaseObjects");
            var entries=new List<(int,string,string)>();
            int count=objects.GetInt("Count");
            for (int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();
                using var obj=objects.RequireObject("Item",i);
                using var columns=obj.RequireObject("Columns");
                string code="",note="",number="";
                int n=columns.GetInt("Count");
                for (int j=0;j<n;j++)
                {
                    using var col=columns.RequireObject("Item",j);
                    int type=col.GetInt("ColumnType");
                    if (type!=3 && type!=4 && type!=7) continue;
                    using var txt=col.GetObject("Text");
                    string value=txt?.Get<string>("Str").Trim() ?? "";
                    if (type==3) number=value;
                    else if (type==4) code=value;
                    else note=value;
                }
                if (int.TryParse(number,out int position)) entries.Add((position,code,note));
            }
            return SpecificationAlternative.Match(data,entries);
        }
        finally
        {
            if (existing==null)
            {
                if (doc.GetBool("Active")) current.Set("Active",true);
                doc.Call("Close",0);
            }
        }
    }
}
