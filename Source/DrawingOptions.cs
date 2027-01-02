using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal enum RoughnessSign
{
    AnyMethod = 0,
    WithRemoval = 1,
    WithoutRemoval = 2
}

internal sealed class Roughness
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    internal static readonly string[] Parameters = { "Ra", "Rz" };

    private static readonly string[] RaValues =
        "0,008 0,010 0,012 0,016 0,020 0,025 0,032 0,040 0,050 0,063 0,080 0,100 0,125 0,160 0,20 0,25 0,32 0,40 0,50 0,63 0,80 1,00 1,25 1,60 2,0 2,5 3,2 4,0 5,0 6,3 8,0 10,0 12,5 16,0 20 25 32 40 50 63 80 100".Split(' ');

    private static readonly string[] RzValues =
        "0,025 0,032 0,040 0,050 0,063 0,080 0,100 0,125 0,160 0,20 0,25 0,32 0,40 0,50 0,63 0,80 1,00 1,25 1,60 2,0 2,5 3,2 4,0 5,0 6,3 8,0 10,0 12,5 16,0 20,0 25,0 32 40 50 63 80 100 125 160 200 250 320 400 500 630 800 1000 1250 1600".Split(' ');

    internal static string[] Values(string parameter) =>
        parameter == "Ra" ? RaValues : RzValues;

    internal static bool TryText(string parameter, string input, out string text, out string error)
    {
        text = "";
        string normalized = input.Trim().Replace('.', ',');
        if (!Parameters.Contains(parameter) ||
            !decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, Russian, out decimal value))
        {
            error = "Укажите числовое значение шероховатости.";
            return false;
        }
        // Decimal.TryParse can round digits beyond its precision. Reject nonzero
        // digits past the finest standard value before formatting the preview.
        int separator = normalized.IndexOf(',');
        if (separator >= 0 && normalized.TrimEnd('0').Length - separator > 4 ||
            !Values(parameter).Any(candidate => decimal.Parse(candidate, Russian) == value))
        {
            error = "Выберите значение из ряда " + parameter + " по ГОСТ 2789-73.";
            return false;
        }
        text = parameter + " " + value.ToString("0.###", Russian);
        error = "";
        return true;
    }

    internal Roughness(string parameter, string input, RoughnessSign sign, bool brackets)
    {
        if (!TryText(parameter, input, out string text, out string error))
            throw new UserInputException(error);
        Text = text;
        Sign = sign;
        Brackets = brackets;
    }

    internal string Text { get; }
    internal RoughnessSign Sign { get; }
    internal bool Brackets { get; }
}

[DataContract]
internal sealed class DemandTemplate
{
    private static readonly Regex ManualNumber = new Regex(
        @"^(?<number>\d+(?:\.\d+)+)[.)]?\s+|^(?<number>\d+)[.)]\s+");

    [DataMember(Order = 0)]
    public string Name { get; set; } = "";

    [DataMember(Order = 1, EmitDefaultValue = false)]
    private string[]? Items { get; set; }

    [DataMember(Order = 2, EmitDefaultValue = false)]
    public DemandEntry[]? Entries { get; set; }

    [DataMember(Order = 3, EmitDefaultValue = false)]
    public ProductFilter? Scope { get; set; }

    internal DemandEntry[] Contents => Entries ??
        throw new IOException("В шаблоне отсутствуют пункты.");

    internal static DemandEntry[] ImportLines(IEnumerable<string> lines)
    {
        var import = new DemandTemplate { Items = lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray() };
        import.Migrate(allNumbered: false);
        return import.Contents;
    }

    internal static DemandTemplate FromEditor(string name, IEnumerable<DemandEntry> rows)
    {
        name = name.Trim();
        var entries = rows.Where(row => !string.IsNullOrWhiteSpace(row.Text))
            .Select(row => row.WithText(row.Text.Trim()))
            .Select(row => row.WithSentenceEnding())
            .ToArray();
        if (name.Length == 0 || entries.Length == 0)
            throw new UserInputException("Укажи название шаблона и добавь хотя бы один пункт.");

        if (entries.Any(row => row.Text.Equals("Технические требования", StringComparison.OrdinalIgnoreCase) ||
                               row.Text.Equals("Техническая характеристика", StringComparison.OrdinalIgnoreCase)))
            throw new UserInputException("Заголовок технических требований задаётся отдельно.");

        var template = new DemandTemplate { Name = name, Entries = entries };
        _ = template.GetParagraphs().ToArray();
        return template;
    }

    internal void Migrate(bool allNumbered)
    {
        if (Entries != null)
            return;
        if (Items == null)
            throw new IOException("В шаблоне отсутствуют пункты.");

        var entries = new List<DemandEntry>();
        int previousLevel = -1;
        foreach (string value in Items)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new IOException("В шаблоне есть пустой пункт.");

            string line = value.Trim();
            Match match = ManualNumber.Match(line);
            bool numbered = allNumbered || match.Success || !IsUnnumbered(line, previousLevel >= 0);
            int level = allNumbered ? 0 : match.Success ? match.Groups["number"].Value.Count(c => c == '.') :
                numbered ? 0 : Math.Max(0, previousLevel + 1);

            entries.Add(new DemandEntry(match.Success ? line.Substring(match.Length) : line, level, numbered));
            if (numbered)
                previousLevel = level;
        }

        Entries = entries.ToArray();
        Items = null;
    }

    internal void AddSentenceEndings()
    {
        Entries = Contents.Select(entry => entry?.WithSentenceEnding() ??
            throw new IOException("В шаблоне есть пустой пункт.")).ToArray();
    }

    private static bool IsUnnumbered(string text, bool hasNumberedEntry) =>
        text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("– ", StringComparison.Ordinal) ||
        text.StartsWith("• ", StringComparison.Ordinal) || (hasNumberedEntry && text.StartsWith("*", StringComparison.Ordinal));

    internal IEnumerable<DemandParagraph> GetParagraphs()
    {
        var levels = new List<int>();
        foreach (DemandEntry entry in Contents)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Text) || entry.Level < 0 || entry.Level > 9)
                throw new UserInputException("Проверь текст и уровень пунктов в шаблоне.");

            KompasTextRuns.ValidateRoughness(entry.Text);
            if (!entry.Numbered)
            {
                yield return new DemandParagraph(entry.Text, null, entry.Level);
                continue;
            }

            int level = entry.Level;
            if (level > levels.Count)
                throw new UserInputException("Для подпункта сначала добавь родительский пункт.");

            if (levels.Count > level + 1)
                levels.RemoveRange(level + 1, levels.Count - level - 1);
            if (levels.Count == level)
                levels.Add(0);
            levels[level]++;

            yield return new DemandParagraph(entry.Text, string.Join(".", levels), level);
        }
    }

    internal string MarkedPreview => string.Join(Environment.NewLine, GetParagraphs().Select(line =>
        new string(' ', line.Level * 3) + line.MarkedText));
    internal string Preview => KompasTextRuns.PlainText(MarkedPreview);
}

[DataContract]
internal sealed class DemandEntry
{
    internal DemandEntry(string text, int level, bool numbered)
    {
        Text = text;
        Level = level;
        Numbered = numbered;
    }

    [DataMember(Order = 0)]
    public string Text { get; private set; }

    [DataMember(Order = 1)]
    public int Level { get; private set; }

    [DataMember(Order = 2)]
    public bool Numbered { get; private set; }

    [DataMember(Order = 3, EmitDefaultValue = false)]
    public string? Steel { get; set; }

    [DataMember(Order = 4, EmitDefaultValue = false)]
    public string? Category { get; set; }

    internal DemandEntry WithText(string text) => new DemandEntry(text, Level, Numbered) { Steel = Steel, Category = Category };

    internal DemandEntry WithSentenceEnding()
    {
        if (!Numbered || string.IsNullOrWhiteSpace(Text))
            return this;

        string text = Text.TrimEnd();
        if (".!?…:;".IndexOf(text[text.Length - 1]) >= 0)
            return this;
        return WithText(text + ".");
    }
}

internal sealed class DemandParagraph
{
    internal DemandParagraph(string text, string? number, int level)
    {
        Text = text;
        Number = number;
        Level = level;
    }

    internal string Text { get; }
    internal string? Number { get; }
    internal int Level { get; }
    internal string MarkedText => Number == null ? Text : Number + " " + Text;
    internal string DisplayText => KompasTextRuns.PlainText(MarkedText);
}

internal sealed class DrawingOptions
{
    internal string? Author { get; set; }
    internal string? Company { get; set; }
    internal string? CheckedBy { get; set; }
    internal string? TechnicalControl { get; set; }
    internal string? NormControl { get; set; }
    internal string? ApprovedBy { get; set; }

    internal IEnumerable<(int Id, string Label, string Value)> StampFields()
    {
        if (!string.IsNullOrWhiteSpace(Author)) yield return (110, "Разраб.", Author!);
        if (!string.IsNullOrWhiteSpace(CheckedBy)) yield return (111, "Пров.", CheckedBy!);
        if (!string.IsNullOrWhiteSpace(TechnicalControl)) yield return (112, "Т.контр.", TechnicalControl!);
        if (!string.IsNullOrWhiteSpace(NormControl)) yield return (114, "Н.контр.", NormControl!);
        if (!string.IsNullOrWhiteSpace(ApprovedBy)) yield return (115, "Утв.", ApprovedBy!);
        if (!string.IsNullOrWhiteSpace(Company)) yield return (9, "Организация", Company!);
    }
    internal Roughness? Roughness { get; set; }
    internal DemandTemplate? Template { get; set; }
    internal bool HasTechnicalCharacteristic { get; set; }

    internal bool IsEmpty => !StampFields().Any() && Roughness == null && Template == null;
}

[DataContract]
internal sealed class Preferences
{
    internal const int CurrentVersion = 8;

    [DataMember(Order = 0)]
    public int Version { get; set; } = CurrentVersion;

    [DataMember(Order = 1)]
    public string Author { get; set; } = "";

    [DataMember(Order = 2)]
    public string Company { get; set; } = "";

    [DataMember(Order = 3)]
    public List<DemandTemplate> Templates { get; set; } = new List<DemandTemplate>();

    [DataMember(Order = 4)] public bool RememberAuthor { get; set; }
    [DataMember(Order = 5)] public List<FilterPreset> Presets { get; set; } = new List<FilterPreset>();
    [DataMember(Order = 6, EmitDefaultValue = false)] public FilterPreset? LastPreset { get; set; }
    [DataMember(Order = 7, EmitDefaultValue = false)] public string? RememberedDeveloper { get; set; }
    [DataMember(Order = 8)] public List<BuilderPreset> BuilderPresets { get; set; } = new List<BuilderPreset>();
    [DataMember(Order = 9, EmitDefaultValue = false)] public BuilderPreset? LastBuilder { get; set; }
    [DataMember(Order = 10)] public List<string> Developers { get; set; } = new List<string>();
    [DataMember(Order = 11, EmitDefaultValue = false)] public RuleBook? LocalRules { get; set; }
    [DataMember(Order = 12, EmitDefaultValue = false)] public DrawingPreferences? Drawing { get; set; }
    [DataMember(Order = 13, EmitDefaultValue = false)] public int PreviewWidth { get; set; }
    [DataMember(Order = 14, EmitDefaultValue = false)] public bool? LayoutAutosave { get; set; }
    [DataMember(Order = 15, EmitDefaultValue = false)] public bool HideExportColumns { get; set; }
    [DataMember(Order = 16, EmitDefaultValue = false)] public bool AssemblySummary { get; set; }
    [DataMember(Order = 17, EmitDefaultValue = false)] public bool AssemblyVolume { get; set; }
    [DataMember(Order = 18, EmitDefaultValue = false)] public bool AssemblyDetails { get; set; }
    [DataMember(Order = 19, EmitDefaultValue = false)] public bool? AssemblyPreview { get; set; }
    [DataMember(Order = 20, EmitDefaultValue = false)] public string? AssemblyParameters { get; set; }
    [DataMember(Order = 21, EmitDefaultValue = false)] public List<DesignationTemplate>? Designations { get; set; }
    [DataMember(Order = 22, EmitDefaultValue = false)] public string? ExportNamePattern { get; set; }
    [DataMember(Order = 23, EmitDefaultValue = false)] public int ExportNameLimit { get; set; }
    [DataMember(Order = 24, EmitDefaultValue = false)] public bool ShortDxf { get; set; }
    [DataMember(Order = 25, EmitDefaultValue = false)] public string? DxfStainless { get; set; }
    [DataMember(Order = 26, EmitDefaultValue = false)] public string? DxfCarbon { get; set; }
    [DataMember(Order = 27, EmitDefaultValue = false)] public string? DxfLentil { get; set; }
    [DataMember(Order = 28, EmitDefaultValue = false)] public Dictionary<string, string>? ExportMaterialNames { get; set; }
    [DataMember(Order = 29, EmitDefaultValue = false)] public bool ShortIges { get; set; }
    [DataMember(Order = 30, EmitDefaultValue = false)] public int[]? ExportFolderLevels { get; set; }
    [DataMember(Order = 31, EmitDefaultValue = false)] public double? ExportSheetGap { get; set; }
    [DataMember(Order = 32, EmitDefaultValue = false)] public double? ExportKerf { get; set; }
    [DataMember(Order = 33, EmitDefaultValue = false)] public bool ExportUseCutouts { get; set; }
    [DataMember(Order = 34, EmitDefaultValue = false)] public bool ExportSheetDxf { get; set; }
    [DataMember(Order = 35, EmitDefaultValue = false)] public ReportDestination[]? ReportFolders { get; set; }
    [DataMember(Order = 36, EmitDefaultValue = false)] public bool? FillCompany { get; set; }
    // Local only. An imported profile cannot confirm this computer's installation.
    [DataMember(Order = 37, EmitDefaultValue = false)] public bool ComponentsChecked { get; set; }
    // Fingerprint of the file we read. Never serialized or transferred.
    internal string Snapshot { get; set; } = "";
    internal void EnableInsertion()
    {
        if (Drawing == null) return;
        Drawing = Drawing.Copy();
        Drawing.InsertDemand = true;
    }
    internal Preferences Copy() => (Preferences)MemberwiseClone();
}

internal class UserInputException : Exception
{
    internal UserInputException(string message) : base(message) { }
}
