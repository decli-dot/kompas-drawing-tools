using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

// The grid contains occurrences. All counts, grade replacements and output
// paths must instead refer to the same set of distinct exportable positions.
internal sealed class ExportScope
{
    internal readonly AssemblyComposition Data;
    internal readonly bool Selected;
    internal readonly int Available;
    internal readonly ExportChoice[] Choices;
    internal readonly int Dxf, Iges, Fragments;
    internal readonly ExportMaterial[] Materials;

    internal ExportScope(AssemblyComposition data,HashSet<ComponentRow> marked,Func<ComponentRow,ExportOptions> options)
    {
        Data=data;
        Selected=marked.Count!=0;
        var eligible=data.Rows.Where(r=>r.CanDxf || r.CanIges).ToArray();
        Available=eligible.Length;
        Choices=eligible.Where(r=>!Selected || marked.Contains(r))
            .Select(r=>new ExportChoice(r,true,true,options(r))).ToArray();
        Dxf=Choices.Count(c=>c.Dxf);
        Iges=Choices.Count(c=>c.Iges);
        Fragments=Choices.Count(c=>c.Dxf && c.Options.HasFlag(ExportOptions.DebugFragment));
        Materials=Choices.GroupBy(c=>ExportNaming.MaterialKey(c.Row.Spec.Grade),StringComparer.Ordinal)
            .Where(g=>g.Key.Length!=0).Select(g=>new ExportMaterial(g.Key,g))
            .OrderByDescending(m=>m.Count).ThenBy(m=>m.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static bool AllWritten(ExportChoice[] choices,IReadOnlyDictionary<ComponentRow,ExportResult> results)
    {
        if(choices.Length==0 || results.Count!=choices.Length) return false;
        foreach(var choice in choices)
        {
            if(!choice.Selected || !results.TryGetValue(choice.Row,out var result) ||
                result.Errors.Count!=0 || result.Recovery.Count!=0) return false;
            bool Has(string extension)=>result.Files.Any(f=>f.EndsWith(extension,StringComparison.OrdinalIgnoreCase));
            if(choice.Dxf && !Has(".dxf") || choice.Iges && !Has(".igs")) return false;
            if(choice.Dxf && choice.Options.HasFlag(ExportOptions.DebugFragment) && !Has(".frw")) return false;
        }
        return true;
    }

    internal static string Positions(int count,bool action=false) =>
        count+" "+(count%100 is >=11 and <=14 ? "позиций" : (count%10) switch
        {
            1=>action ? "позицию" : "позиция", 2 or 3 or 4=>"позиции", _=>"позиций"
        });

    internal string Summary => Selected ? $"Выбрано {Choices.Length} из {Available}" :
        Available==1 ? Positions(1) : "Все "+Positions(Available);
}

internal sealed class ExportMaterial
{
    internal readonly string Key, Name;
    internal readonly ComponentRow? Sheet, Pipe;
    internal readonly int Dxf, Iges;
    internal int Count => rows.Length;
    private readonly ComponentRow[] rows;

    internal ExportMaterial(string key,IEnumerable<ExportChoice> choices)
    {
        Key=key;
        rows=choices.Select(c=>c.Row).ToArray();
        Sheet=rows.FirstOrDefault(r=>r.CanDxf);
        Pipe=rows.FirstOrDefault(r=>r.CanIges);
        Dxf=rows.Count(r=>r.CanDxf);
        Iges=rows.Count(r=>r.CanIges);
        string[] grades=rows.Select(r=>r.Spec.Grade.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Name=key=="08Х18Н10" && grades.Length>1 && grades.Any(g=>g.IndexOf("ISI",StringComparison.OrdinalIgnoreCase)>=0)
            ? "08Х18Н10 (AISI 304)" : grades.OrderBy(g=>g.Length).First();
    }

    // A legacy finish-specific override can differ within a single grade.
    // Merely opening the editor must not flatten such profiles.
    internal string? Current(ExportNaming naming)
    {
        string[] values=rows.Select(naming.Abbreviation).Distinct().Take(2).ToArray();
        return values.Length==1 ? values[0] : null;
    }
}

internal static class ExportDestination
{
    internal static string Parent(string path,ComponentRow product)
    {
        string end=path.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        return string.Equals(Path.GetFileName(end),ExportFiles.ProductName(product),StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(end) ?? path : path;
    }

    internal static string Resolve(string input,ComponentRow product)
    {
        string path=input.Trim().Replace('/','\\');
        bool network=path.StartsWith(@"\\",StringComparison.Ordinal);
        bool drive=path.Length>=3 && path[0] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') && path[1]==':' && path[2]=='\\';
        if (!network && !drive) throw new UserInputException(@"Укажите полный путь, например D:\Заготовки.");
        string[] parts=path.Substring(network ? 2 : 3).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries);
        if (network && parts.Length<2) throw new UserInputException("Укажите сервер и общую папку.");
        foreach (var part in parts)
            if (part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || ExportFiles.IsDeviceName(part) ||
                part.EndsWith(".",StringComparison.Ordinal) || part.EndsWith(" ",StringComparison.Ordinal))
                throw new UserInputException("Проверьте символы в пути к папке.");
        string full=Path.GetFullPath(path);
        if (full.Length>Path.GetPathRoot(full)!.Length) full=full.TrimEnd('\\');
        return ExportFiles.ProductFolder(full,product);
    }

    internal static string Compact(string full,Func<string,bool> fits)
    {
        if (fits(full)) return full;
        string path=full.TrimEnd('\\','/');
        int separator=path.LastIndexOfAny(new[]{'\\','/'});
        string end=separator<0 ? path : path.Substring(separator+1);
        string root=path.Length>2 && path[1]==':' ? path.Substring(0,3) : "";
        if (root.Length!=0)
        {
            for(int next=path.IndexOf('\\',3);next>=0;next=path.IndexOf('\\',next+1))
            {
                string candidate=root+"…"+path.Substring(next);
                if (fits(candidate)) return candidate;
            }
        }
        if (fits(@"…\"+end)) return @"…\"+end;
        if (fits(end)) return end;
        int lo=0,hi=end.Length;
        while (lo+1<hi)
        {
            int n=(lo+hi)/2;
            if (fits(end.Substring(0,n)+"…")) lo=n; else hi=n;
        }
        if (lo>0 && char.IsHighSurrogate(end[lo-1])) lo--;
        return end.Substring(0,lo)+"…";
    }
}
