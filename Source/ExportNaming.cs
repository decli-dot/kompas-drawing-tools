using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal sealed class ExportNaming
{
    internal readonly string Pattern;
    internal readonly int Limit;
    internal readonly bool ShortDxf;
    internal readonly bool ShortIges;
    private readonly Dictionary<string,string> materials = new(StringComparer.Ordinal);
    internal readonly (string Stainless,string Carbon,string Lentil) Aliases;
    private static readonly Regex LentilPattern = new(
        @"\b(?:чечевичн\p{L}*[\s-]+рифл[её]н\p{L}*|рифл[её]н\p{L}*[\s-]+чечевичн\p{L}*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Token = new(@"\{(прокат|марка|толщина|обозначение|наименование|количество)\}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal const int Shortest = 16, Longest = 251;
    internal const string LimitHint = "Введите 0 для автоматического выбора или целое число от 16 до 251.";
    internal static bool ValidLimit(int value) => value == 0 || value >= Shortest && value <= Longest;

    internal static readonly ExportNaming Default = new("",0);

    internal static ExportNaming Restore(Preferences? preferences)
    {
        if (preferences == null) return Default;
        string pattern=preferences.ExportNamePattern ?? "";
        int limit=preferences.ExportNameLimit;
        try
        {
            var naming = new ExportNaming(pattern,limit,preferences.ShortDxf,preferences.DxfStainless,
                preferences.DxfCarbon,preferences.DxfLentil,preferences.ShortIges);
            if (preferences.ExportMaterialNames != null)
                foreach (var pair in preferences.ExportMaterialNames)
                    if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value!=null && ValidAlias(pair.Value.Trim()))
                        naming.materials[pair.Key]=pair.Value.Trim();
            return naming;
        }
        catch (UserInputException)
        {
            // A malformed abbreviation must not discard an existing valid template.
            try { return new ExportNaming(pattern,limit); }
            catch (UserInputException) { return Default; }
        }
    }

    internal bool SameAs(ExportNaming other) => Pattern==other.Pattern && Limit==other.Limit &&
        ShortDxf==other.ShortDxf && ShortIges==other.ShortIges && Aliases==other.Aliases &&
        materials.Count==other.materials.Count &&
        materials.All(pair=>other.materials.TryGetValue(pair.Key,out var value) && value==pair.Value);

    internal Dictionary<string,string> CopyMaterials() => new(materials, StringComparer.Ordinal);

    internal void SaveTo(Preferences preferences)
    {
        preferences.ExportNamePattern=Pattern.Length==0 ? null : Pattern;
        preferences.ExportNameLimit=Limit;
        preferences.ShortDxf=ShortDxf;
        preferences.ShortIges=ShortIges;
        preferences.ExportMaterialNames=materials.Count==0 ? null : CopyMaterials();
        preferences.DxfStainless=Aliases.Stainless==Default.Aliases.Stainless ? null : Aliases.Stainless;
        preferences.DxfCarbon=Aliases.Carbon==Default.Aliases.Carbon ? null : Aliases.Carbon;
        preferences.DxfLentil=Aliases.Lentil==Default.Aliases.Lentil ? null : Aliases.Lentil;
    }

    internal static bool ValidAlias(string value) =>
        value.IndexOfAny(Path.GetInvalidFileNameChars())<0 && !value.EndsWith(".",StringComparison.Ordinal);

    internal ExportNaming(string pattern,int limit,bool shortDxf=false,string? stainless=null,
        string? carbon=null,string? lentil=null,bool shortIges=false,
        IReadOnlyDictionary<string,string>? materialNames=null)
    {
        string Alias(string? text,string fallback)
        {
            string value=(text ?? fallback).Trim();
            if (!ValidAlias(value))
                throw new UserInputException("Уберите из сокращения недопустимые символы или точку в конце.");
            return value;
        }
        ShortDxf=shortDxf;
        ShortIges=shortIges;
        Aliases=(Alias(stainless,"нерж"),Alias(carbon,"черняга"),Alias(lentil,"чечевица"));
        Pattern=pattern.Trim();
        if (!ValidLimit(limit)) throw new UserInputException(LimitHint);
        Limit=limit;
        string literal=Token.Replace(Pattern,"");
        if (Pattern.Length>0 && (!Token.IsMatch(Pattern) || literal.IndexOfAny(new[]{'{','}'})>=0))
            throw new UserInputException("Используйте поля из списка в фигурных скобках.");
        if (literal.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new UserInputException("Недопустимый символ в имени файла. Папки задаются отдельно.");
        if (materialNames!=null)
            foreach (var pair in materialNames) materials.Add(pair.Key, Alias(pair.Value, ""));
    }

    internal static string Thickness(ComponentRow row) =>
        (row.Spec.Thickness ?? row.Spec.WallThickness) is double mm ? ProductMaterial.Mm(mm) : "";

    internal bool IncludesGrade => Pattern.Length==0 || Pattern.IndexOf("{марка}",StringComparison.OrdinalIgnoreCase)>=0;

    // Keep overrides for grades outside the current selection. A blank override
    // also opts that grade out of a legacy group abbreviation.
    internal ExportNaming WithChanges(string pattern,int limit,bool iges,IEnumerable<KeyValuePair<string,string>> changes)
    {
        var result=new ExportNaming(pattern,limit,ShortDxf,Aliases.Stainless,Aliases.Carbon,Aliases.Lentil,iges);
        foreach (var pair in materials) result.materials.Add(pair.Key,pair.Value);
        foreach (var pair in changes)
        {
            string value=pair.Value.Trim();
            if (!ValidAlias(value)) throw new UserInputException("Уберите из сокращения недопустимые символы или точку в конце.");
            if (value.Length==0 && !ShortDxf) result.materials.Remove(pair.Key);
            else result.materials[pair.Key]=value;
        }
        return result;
    }

    internal static string MaterialKey(string grade)
    {
        string clean=Regex.Replace(grade.Trim().ToUpperInvariant(),@"\s+"," ");
        if(clean.StartsWith("СТАЛЬ ",StringComparison.Ordinal)) clean=clean.Substring(6);
        string key=clean.Replace(" ","");
        string normalized=key.Replace('X','Х').Replace('H','Н').Replace('А','A');
        if (normalized is "08Х18Н10" or "08Х18Н10(AISI304)" or "08Х18Н10AISI304" or "AISI304") return "08Х18Н10";
        return key.Replace('C','С').Replace('T','Т') switch
        {
            "СТ3" => "СТ3", "СТ3СП" => "СТ3СП", "09Г2С" => "09Г2С",
            _ => clean
        };
    }

    internal string Abbreviation(ComponentRow row)
    {
        string key=MaterialKey(row.Spec.Grade);
        if (materials.TryGetValue(key,out var value)) return value;
        if (!ShortDxf) return "";
        // Preserve existing user profiles until this particular grade is edited.
        if (LentilPattern.IsMatch(row.FullMaterial))
            return Aliases.Lentil;
        return key switch
        {
            "08Х18Н10" => Aliases.Stainless,
            "СТ3" or "СТ3СП" or "09Г2С" => Aliases.Carbon,
            _ => ""
        };
    }

    private string? ShortGrade(ComponentRow row)
    {
        if ((!ShortDxf && materials.Count==0) || !(row.CanDxf || ShortIges && row.CanIges)) return null;
        string alias=Abbreviation(row);
        return alias.Length>0 ? alias : null;
    }

    internal string SheetMaterial(StockGroup group)
    {
        if (group.Items.Count==0) return group.Name;
        var row=group.Items[0].Row;
        string? alias=ShortGrade(row);
        return alias!=null && row.Spec.Thickness is double thickness ?
            $"Лист {ProductMaterial.Mm(thickness)} _ {alias} _ {group.Format} мм" : group.Name;
    }

    internal string Stem(ComponentRow row,string suffix="",int available=Longest)
    {
        int length=Math.Min(available,Limit==0 ? Longest : Limit)-suffix.Length;
        if (length<8) throw new UserInputException("Слишком длинный путь. Выберите папку ближе к корню диска.");
        string grade=ShortGrade(row) ?? row.Spec.Grade;
        string name=Pattern.Length==0 ? ExportFiles.Stem(row,grade) : Token.Replace(Pattern,match=>
            match.Groups[1].Value.ToLowerInvariant() switch
            {
                "прокат"=>row.Spec.Stock, "марка"=>grade, "толщина"=>Thickness(row),
                "обозначение"=>row.ExportMarking, "наименование"=>row.DisplayName,
                "количество"=>row.Quantity.ToString(), _=>""
            });
        name=ExportFiles.SafeName(string.IsNullOrWhiteSpace(name) ? ExportFiles.Stem(row,grade) : name);
        if (name.Length>length)
        {
            // Keep both ends, including the execution/quantity suffix on short names.
            int tail=length/3, head=length-tail-1;
            if (char.IsHighSurrogate(name[head-1])) head--;
            if (char.IsLowSurrogate(name[name.Length-tail])) tail--;
            name=ExportFiles.SafeName(name.Substring(0,head)+"…"+name.Substring(name.Length-tail));
        }
        return name+suffix;
    }

    internal string PathStem(string folder,ComponentRow row,string suffix)
    {
        string prefix=Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        // Allow a GUID, the file extension and a backup extension in this same folder.
        if (prefix.Length+40>259)
            throw new UserInputException("Слишком длинный путь. Сократите папку изделия или число уровней.");
        return prefix+Stem(row,suffix,259-prefix.Length-4);
    }
}
