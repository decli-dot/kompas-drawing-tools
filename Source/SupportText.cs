using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// Report text and analysis may have been entered before the models were
// selected. Redact known project identities again when the ticket is prepared.
internal sealed class SupportText
{
    private readonly Dictionary<string,string> names = new(StringComparer.OrdinalIgnoreCase);
    private void Add(string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(key) && !names.ContainsKey(key)) names.Add(key, value);
    }
    internal void Include(SupportText other)
    {
        foreach (var pair in other.names) names[pair.Key] = pair.Value;
    }
    internal void Include(SupportPrivacy job)
    {
        foreach (var model in job.Models)
        {
            Add(Path.GetFileName(model.Input.Source), Path.GetFileName(model.Output));
            foreach (var item in model.AllIdentities)
            {
                if ((item.Key == null || item.Key.StartsWith("@", StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(item.StructuredCode)) &&
                    !Regex.IsMatch(item.Code, @"^-\d{1,3}$"))
                {
                    Add(item.Code, item.Alias);
                    Add(ExportFiles.WithoutCode(item.Code), item.Alias);
                }
                if (!item.KeepTitle) Add(item.Title.Trim(), item.Label);
            }
        }
    }
    internal void Include(AssemblyAnalysis report)
    {
        if (report.Assembly == null) return;
        int number = 0;
        foreach (var row in report.Assembly.Rows)
        {
            string id = $"[поз. {++number}]";
            Add(Path.GetFileName(row.FileName), id);
            Add(row.Marking, id);
            Add(row.ExportMarking, id);
            if (!row.NoDrawing)
            {
                Add(row.Name, id);
                Add(row.DisplayName, id);
                Add(row.BodyName, id);
            }
        }
    }
    internal string Clean(string text)
    {
        if (names.Count == 0 || text.Length == 0) return text;
        var terms = names.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape);
        var pattern = new Regex(@"(?<![\p{L}\d])(?:" + string.Join("|", terms) + @")(?![\p{L}\d])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return string.Join("\n", text.Split('\n').Select(line =>
            Regex.IsMatch(line, @"^(?:https://filebin\.net/[a-f0-9]{32}|Пароль ZIP \(AES-256\)  [A-Za-z0-9_-]{32}|SHA-256  [a-f0-9]{64})\r?$")
                ? line : pattern.Replace(line, m => names.TryGetValue(m.Value, out string value) ? value : "[скрыто]")));
    }
}
