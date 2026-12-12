using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// The editor shows readable captions. Catalog text holds immutable field IDs,
// so renaming a filter never changes a reference or a saved answer.
internal static class TemplateFields
{
    private static readonly Regex Token = new Regex(@"\{\{([^{}]+)\}\}");
    private static readonly Regex Positive = new Regex(@"\A[0-9]+(?:[.,][0-9]+)?\z");

    internal static IEnumerable<string> Keys(string text) => Token.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value);

    internal static string ForEditor(RuleBook book, string text) => Token.Replace(text, m =>
        "{{" + (book.Filters.FirstOrDefault(f => f.Id == m.Groups[1].Value)?.Name ?? m.Groups[1].Value) + "}}");

    internal static string FromEditor(RuleBook book, string text)
    {
        string other = Token.Replace(text, "");
        if (other.Contains("{{") || other.Contains("}}"))
            throw new UserInputException("Незавершённая подстановка. Вставьте значение фильтра из списка.");
        return Token.Replace(text, m =>
        {
            var field = book.Filters.FirstOrDefault(f => f.Name.Equals(m.Groups[1].Value, StringComparison.CurrentCultureIgnoreCase));
            if (field == null) throw new UserInputException("Нет фильтра «" + m.Groups[1].Value + "».");
            return "{{" + field.Id + "}}";
        });
    }

    internal static bool Number(string value, out string normalized)
    {
        normalized = value.Trim().Replace('.', ',');
        return Positive.IsMatch(normalized) && decimal.TryParse(normalized.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal parsed) && parsed > 0;
    }

    internal static string? Expand(string text, IReadOnlyDictionary<string, DemandFilter> fields,
        Func<string, string> get, Action<string> missing)
    {
        bool available = true;
        string output = Token.Replace(text, m =>
        {
            var field = fields[m.Groups[1].Value];
            string value = get(field.Id);
            if (value.Length == 0)
            {
                missing(field.Name);
                available = false;
                return "";
            }
            if (field.Numeric) return value;
            if (field.Multiple) return string.Join(", ", field.Selected(value).Select(v => v.Output ?? v.Name));
            var item = field.Values.First(v => v.Id == value);
            return item.Output ?? item.Name;
        });
        return available ? output : null;
    }
}
