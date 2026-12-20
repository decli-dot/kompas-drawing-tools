using System;
using System.IO;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal sealed class ExportNaming
{
    internal readonly string Pattern;
    internal readonly int Limit;
    private static readonly Regex Token = new(@"\{(прокат|марка|толщина|обозначение|наименование|количество)\}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal const int Shortest = 16, Longest = 251;
    internal const string LimitHint = "Введите 0 для автоматического выбора или целое число от 16 до 251.";
    internal static bool ValidLimit(int value) => value == 0 || value >= Shortest && value <= Longest;

    internal static readonly ExportNaming Default = new("",0);

    internal static ExportNaming Restore(Preferences? preferences)
    {
        if (preferences == null) return Default;
        try { return new ExportNaming(preferences.ExportNamePattern ?? "", preferences.ExportNameLimit); }
        catch (UserInputException) { return Default; }
    }

    internal ExportNaming(string pattern,int limit)
    {
        Pattern=pattern.Trim();
        if (!ValidLimit(limit)) throw new UserInputException(LimitHint);
        Limit=limit;
        string literal=Token.Replace(Pattern,"");
        if (Pattern.Length>0 && (!Token.IsMatch(Pattern) || literal.IndexOfAny(new[]{'{','}'})>=0))
            throw new UserInputException("Используйте поля из списка в фигурных скобках.");
        if (literal.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new UserInputException("Недопустимый символ в имени файла. Папки задаются отдельно.");
    }

    internal static string Thickness(ComponentRow row) =>
        (row.Spec.Thickness ?? row.Spec.WallThickness) is double mm ? ProductMaterial.Mm(mm) : "";

    internal string Stem(ComponentRow row,string suffix="",int available=Longest)
    {
        int length=Math.Min(available,Limit==0 ? Longest : Limit)-suffix.Length;
        if (length<8) throw new UserInputException("Слишком длинный путь. Выберите папку ближе к корню диска.");
        string name=Pattern.Length==0 ? ExportFiles.Stem(row) : Token.Replace(Pattern,match=>
            match.Groups[1].Value.ToLowerInvariant() switch
            {
                "прокат"=>row.Spec.Stock, "марка"=>row.Spec.Grade, "толщина"=>Thickness(row),
                "обозначение"=>row.ExportMarking, "наименование"=>row.DisplayName,
                "количество"=>row.Quantity.ToString(), _=>""
            });
        name=ExportFiles.SafeName(string.IsNullOrWhiteSpace(name) ? ExportFiles.Stem(row) : name);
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
