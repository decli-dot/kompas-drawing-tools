using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// Report text and analysis may have been entered before the models were
// selected. Redact known project identities again when the ticket is prepared.
internal sealed class SupportText
{
    private readonly Dictionary<string,string> names = new(StringComparer.OrdinalIgnoreCase);
    private bool previous;
    private static string Normalized(string key) => Regex.Replace(key.Trim(),@"\s+"," ");
    private void Add(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        string normalized=Normalized(key);
        if (!names.ContainsKey(normalized)) names.Add(normalized,value);
    }
    internal void Include(SupportText other)
    {
        previous |= other.previous;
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
        if (report.PreviousNames!=null) Include(report.PreviousNames);
        else if (report.Assembly!=null) IncludeRows(report.Assembly.Rows);
    }
    internal bool HasNames => names.Count>0;
    internal void IncludeRows(IEnumerable<ComponentRow> rows,bool previous=false)
    {
        this.previous |= previous;
        int number = 0;
        foreach (var row in rows)
        {
            string id = $"[поз. {++number}]";
            void Identity(string key)
            {
                if (string.IsNullOrWhiteSpace(key)) return;
                Add(key,id);
                if (!previous) return;
                // An exception in the operation history may already have had
                // paths stripped. A designation containing slashes then has
                // the same prefix plus the path placeholder. Protect both
                // that spelling and the file name made by the exporter.
                if (key.Contains("/") || key.Contains("\\"))
                {
                    string shortened=AssemblyAnalysis.Clean(key);
                    if (shortened!="[путь скрыт]") Add(shortened,id);
                }
                Add(ExportFiles.SafeName(key),id);
            }
            // Local components can use an owner|component identifier.
            foreach (string path in row.FileName.Split('|'))
            {
                string file=path.Substring(Math.Max(path.LastIndexOf('\\'),path.LastIndexOf('/'))+1);
                Identity(file);
                if (previous && SupportModels.IsModel(file)) Identity(file.Substring(0,file.Length-4));
            }
            Identity(row.Marking);
            Identity(row.ExportMarking);
            if (previous)
            {
                Identity(row.Description);
                Identity(Regex.Replace(row.ExportMarking,@"\s*([-–.])\s*","$1"));
            }
            if (previous || !row.NoDrawing)
            {
                Identity(row.Name);
                Identity(row.DisplayName);
                Identity(row.BodyName);
            }
        }
    }
    private const string Receipt=@"^(?:https://filebin\.net/[a-f0-9]{32}|Пароль ZIP \(AES-256\)  [A-Za-z0-9_-]{32}|SHA-256  [a-f0-9]{64})\r?$";
    private static readonly Regex FileSuffix=new(
        @"\G[^\s\\/""<>]{0,255}\.(?:dxf|frw|ige?s|m3d|a3d|cdw|spw|pdf|xlsx)\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    private static readonly Regex Protected=new(
        @"\G(?:"+Receipt+@"|\[поз\. \d+\]|\[(?:скрыто|путь скрыт)\])",RegexOptions.Multiline);

    // Use the longest known term at each position. Many thousands of
    // designations can share a prefix in a large assembly.
    private sealed class Term
    {
        private readonly Dictionary<char,Term> next=new();
        private string? alias;

        internal void Add(string key,string value)
        {
            var node=this;
            foreach (char c in key)
            {
                char letter=char.ToUpperInvariant(c);
                if (!node.next.TryGetValue(letter,out var child)) node.next.Add(letter,child=new Term());
                node=child;
            }
            node.alias=value;
        }

        internal int Find(string text,int start,out string? value)
        {
            int end=start;
            value=null;
            var node=this;
            for (int i=start;i<text.Length;i++)
            {
                char c=text[i];
                char letter=char.IsWhiteSpace(c) ? ' ' : char.ToUpperInvariant(c);
                if (!node.next.TryGetValue(letter,out node)) break;
                if (letter==' ')
                    while (i+1<text.Length && char.IsWhiteSpace(text[i+1])) i++;
                if (node.alias==null) continue;
                value=node.alias;
                end=i+1;
            }
            return end;
        }
    }

    private string CleanPrevious(string text)
    {
        var terms=new Term();
        foreach (var pair in names) terms.Add(pair.Key,pair.Value);
        text=string.Join("\n",text.Split('\n').Select(line=>
            Regex.IsMatch(line,Receipt) ? line : AssemblyAnalysis.HidePaths(line)));
        var result=new StringBuilder(text.Length);
        for (int i=0;i<text.Length;)
        {
            if (i==0 || text[i-1]=='\n' || text[i]=='[')
            {
                var keep=Protected.Match(text,i);
                if (keep.Success)
                {
                    result.Append(keep.Value);
                    i+=keep.Length;
                    continue;
                }
            }
            int end=terms.Find(text,i,out var alias);
            if (end==i) { result.Append(text[i++]); continue; }

            // A file template can concatenate a designation and a title in
            // either order. Preserve unrelated words and exception types.
            while (end<text.Length)
            {
                int next=terms.Find(text,end,out _);
                if (next==end) break;
                end=next;
                alias="[скрыто]";
            }
            bool partial=i>0 && char.IsLetterOrDigit(text[i-1]) ||
                end<text.Length && char.IsLetterOrDigit(text[end]);
            if (partial && !FileSuffix.IsMatch(text,end)) result.Append(text,i,end-i);
            else result.Append(alias);
            i=end;
        }
        return result.ToString();
    }

    internal string Clean(string text)
    {
        if (names.Count == 0 || text.Length == 0) return text;
        if (previous) return CleanPrevious(text);
        // Text copied from a table may use tabs or non-breaking spaces in
        // the same designation. Match horizontal spacing within a single line.
        var terms = names.Keys.OrderByDescending(k => k.Length).Select(k => k.IndexOf(' ')<0
            ? Regex.Escape(k) : string.Join(@"[^\S\r\n]+",k.Split(' ').Select(Regex.Escape)));
        var pattern = new Regex(@"(?<![\p{L}\d])(?:" + string.Join("|", terms) + @")(?![\p{L}\d])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return string.Join("\n", text.Split('\n').Select(line =>
            Regex.IsMatch(line,Receipt)
                ? line : pattern.Replace(line, m => names.TryGetValue(Normalized(m.Value), out string value) ? value : "[скрыто]")));
    }
}
