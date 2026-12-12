using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// The drawing font does not contain the Unicode subscript glyphs. Keep Unicode
// in the template and use a native two-position component with an empty top.
internal static class KompasTextRuns
{
    private const int Plain = 0;          // ksTItString
    internal const int Upper = 4;         // ksTItUpperDeviation
    private const int Lower = 5;          // ksTItLowerDeviation
    private const int End = 6;            // ksTItDeviationEnd
    internal const int Special = 17;      // ksTItSpecialSymbol
    private const int SpecialEnd = 18;    // ksTItSpecialSymbolEnd
    internal const int RoughnessNumber = 171;
    // Only explicitly marked values use the native symbol. Other mentions of Ra/Rz stay plain.
    internal const string RoughnessPattern = @"\[\[(R[az] [0-9]+(?:,[0-9]+)?)\]\]";
    internal static string PlainText(string text) => Regex.Replace(text, RoughnessPattern, "$1");
    private const int DigitOffset = '₀' - '0';

    // Check the expanded rule as well as the choice ID. An administrator can
    // change a filter's output independently of the caption in the drop-down.
    internal static void ValidateRoughness(string text)
    {
        if (!text.Contains("[[R")) return;
        foreach (Match m in Regex.Matches(text, RoughnessPattern + @"|\[\[R[az]\b"))
        {
            if (!m.Groups[1].Success)
                throw new UserInputException("Проверьте запись знака шероховатости. Пример — [[Ra 12,5]].");
            var label = m.Groups[1].Value;
            _ = new Roughness(label.Substring(0, 2), label.Substring(3), RoughnessSign.AnyMethod, false);
        }
    }

    internal static IEnumerable<(int Type, string Text)> Encode(string text)
    {
        int start = 0;
        foreach (Match match in Regex.Matches(text, RoughnessPattern + "|[₀-₉]+|[–—′]"))
        {
            if (match.Index > start) yield return (Plain, text.Substring(start, match.Index - start));
            start = match.Index + match.Length;
            if (match.Groups[1].Success)
            {
                // The symbol encloses a separate editable text item. Its own Str must be empty.
                yield return (Special, "");
                yield return (Plain, match.Groups[1].Value);
                yield return (SpecialEnd, "");
                continue;
            }
            if (NeedsFontCheck(match.Value))
            {
                yield return (Plain, match.Value);
                continue;
            }
            yield return (Upper, "");
            var digits = match.Value.ToCharArray();
            for (int i = 0; i < digits.Length; i++) digits[i] = (char)(digits[i] - DigitOffset);
            yield return (Lower, new string(digits));
            yield return (End, "");
        }
        if (start < text.Length) yield return (Plain, text.Substring(start));
    }

    internal static bool NeedsFontCheck(string text) => text is "–" or "—" or "′";

    // Change only the missing glyph, preserving custom drawing styles and the
    // original code point. The Unicode GOST faces also lack the minute sign.
    internal static string? SymbolFont(string face, string symbol)
    {
        bool Is(string name) => face.Equals(name, StringComparison.OrdinalIgnoreCase);
        if (symbol == "′")
            return Is("GOST type A") || Is("GOST type B") || Is("GOST Type AU") || Is("GOST Type BU") ? "Arial" : null;
        if (symbol is "–" or "—")
            return Is("GOST type A") ? "GOST Type AU" : Is("GOST type B") ? "GOST Type BU" : null;
        return null;
    }

    internal static string Decode(int type, string text, int number = 0)
    {
        // KOMPAS can merge the following ordinary text into the end component.
        if (type == Special)
        {
            if (number != RoughnessNumber) throw new UserInputException("КОМПАС изменил знак шероховатости в ТТ.");
            return "[[" + text;
        }
        if (type == SpecialEnd) return "]]" + text;
        if (type != Lower) return text;
        var digits = text.ToCharArray();
        for (int i = 0; i < digits.Length; i++)
            if (digits[i] >= '0' && digits[i] <= '9') digits[i] = (char)(digits[i] + DigitOffset);
        return new string(digits);
    }
}
