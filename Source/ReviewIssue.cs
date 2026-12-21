using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// The order also defines which level to keep when several stages report the same finding.
internal enum IssueLevel { Error, Warning, Recommendation }

internal readonly struct ReviewIssue
{
    internal readonly string Text;
    internal readonly IssueLevel Level;
    internal ReviewIssue(string text, IssueLevel level = IssueLevel.Warning) => (Text, Level) = (text, level);

    internal static ReviewIssue InspectionFailure(string text, Exception? failure) =>
        new(text, failure is UnresolvedMirrorException ? IssueLevel.Warning : IssueLevel.Error);

    internal string Caption => Level switch
    {
        IssueLevel.Error => "Ошибка",
        IssueLevel.Warning => "Предупреждение",
        _ => "Рекомендация"
    };
    internal string Description => Caption + " · " + Text;

    internal static string Counter(IssueLevel level, int count) => level switch
    {
        IssueLevel.Error => $"Ошибок {count}",
        IssueLevel.Warning => $"Предупреждений {count}",
        _ => $"Рекомендаций {count}"
    };
}

// Keep the original messages available to the geometry, export and diagnostic code.
internal sealed class ReviewIssues : IReadOnlyCollection<string>
{
    private readonly Dictionary<string,IssueLevel> levels = new(StringComparer.Ordinal);
    public int Count => levels.Count;
    public IEnumerator<string> GetEnumerator() => levels.Keys.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal void Add(string text, IssueLevel level = IssueLevel.Warning)
    {
        if (!string.IsNullOrWhiteSpace(text) && (!levels.TryGetValue(text,out var old) || level < old))
            levels[text] = level;
    }

    internal void AddRange(IEnumerable<string> messages, IssueLevel level = IssueLevel.Warning)
    {
        foreach (string message in messages) Add(message,level);
    }

    internal void AddRange(IEnumerable<ReviewIssue> issues)
    {
        foreach (var issue in issues) Add(issue.Text,issue.Level);
    }

    internal ReviewIssue[] Ordered() => levels.OrderBy(p=>p.Value)
        .Select(p=>new ReviewIssue(p.Key,p.Value)).ToArray();
}

internal readonly struct ReviewCounts
{
    internal readonly int Errors, Warnings, Recommendations;
    internal ReviewCounts(IEnumerable<ReviewIssue> issues)
    {
        Errors = Warnings = Recommendations = 0;
        foreach (var issue in issues)
            switch (issue.Level)
            {
                case IssueLevel.Error: Errors++; break;
                case IssueLevel.Warning: Warnings++; break;
                case IssueLevel.Recommendation: Recommendations++; break;
            }
    }

    internal string Summary => string.Join(" · ", ReviewIssue.Counter(IssueLevel.Error,Errors),
        ReviewIssue.Counter(IssueLevel.Warning,Warnings),ReviewIssue.Counter(IssueLevel.Recommendation,Recommendations));
}
