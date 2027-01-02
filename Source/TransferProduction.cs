using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace KompasDrawingTools;

// Explicit list of portable settings. Project paths, sheet layouts, export history and
// report destinations belong to a particular computer or assembly.
[DataContract]
internal sealed class TransferProduction
{
    [DataMember(IsRequired = true)] public string NamePattern { get; set; } = "";
    [DataMember(IsRequired = true)] public int NameLimit { get; set; }
    [DataMember(IsRequired = true)] public bool ShortDxf { get; set; }
    [DataMember(IsRequired = true)] public bool ShortIges { get; set; }
    [DataMember(IsRequired = true)] public string Stainless { get; set; } = "";
    [DataMember(IsRequired = true)] public string Carbon { get; set; } = "";
    [DataMember(IsRequired = true)] public string Lentil { get; set; } = "";
    [DataMember(IsRequired = true)] public Dictionary<string,string> Materials { get; set; } = new();
    [DataMember(IsRequired = true)] public int[] FolderLevels { get; set; } = Array.Empty<int>();
    [DataMember(IsRequired = true)] public double SheetGapMm { get; set; }
    [DataMember(IsRequired = true)] public double KerfMm { get; set; }
    [DataMember(IsRequired = true)] public bool UseCutouts { get; set; }
    [DataMember(IsRequired = true)] public bool SheetDxf { get; set; }
    [DataMember(IsRequired = true)] public bool LayoutAutosave { get; set; }

    internal static TransferProduction From(ProductionOptions options)
    {
        var naming = options.Naming;
        return new TransferProduction
        {
            NamePattern = naming.Pattern, NameLimit = naming.Limit,
            ShortDxf = naming.ShortDxf, ShortIges = naming.ShortIges,
            Stainless = naming.Aliases.Stainless, Carbon = naming.Aliases.Carbon, Lentil = naming.Aliases.Lentil,
            Materials = naming.CopyMaterials(),
            FolderLevels = options.Levels.ToArray(), SheetGapMm = options.SheetGap, KerfMm = options.Kerf,
            UseCutouts = options.UseCutouts, SheetDxf = options.SheetDxf, LayoutAutosave = options.LayoutAutosave
        };
    }

    // Personal preferences tolerate obsolete values on load. An explicit transfer must
    // either reproduce the complete selection or reject it, never substitute defaults.
    internal void Validate() => _ = ReadNaming();

    private ExportNaming ReadNaming()
    {
        if (!(SheetGapMm >= 0 && SheetGapMm <= 1000 && KerfMm >= 0 && KerfMm <= 1000))
            throw new InvalidDataException("Зазор и ширина пропила должны быть от 0 до 1000 мм.");
        if (FolderLevels?.Length != 3 || FolderLevels.Any(n => n < 0 || n >= ProductionOptions.Names.Length))
            throw new InvalidDataException("Проверьте уровни папок выгрузки.");
        if (NamePattern == null || Stainless == null || Carbon == null || Lentil == null || Materials == null ||
            Materials.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Key.Any(char.IsControl) ||
                p.Key.Contains("\\") || p.Key.Contains(":") || p.Key.StartsWith("/", StringComparison.Ordinal) ||
                p.Value == null))
            throw new InvalidDataException("Проверьте шаблон имени и сокращения материалов.");
        return new ExportNaming(NamePattern, NameLimit, ShortDxf, Stainless, Carbon, Lentil, ShortIges, Materials);
    }

    internal void Apply(Preferences next)
    {
        var options = new ProductionOptions();
        Apply(options);
        options.SavePreferences(next);
    }

    internal void Apply(ProductionOptions options)
    {
        options.Naming = ReadNaming();
        options.Levels = FolderLevels.ToArray();
        options.SheetGap = SheetGapMm;
        options.Kerf = KerfMm;
        options.UseCutouts = UseCutouts;
        options.SheetDxf = SheetDxf;
        options.LayoutAutosave = LayoutAutosave;
    }

    private static string Mm(double value) => value.ToString("G", CultureInfo.GetCultureInfo("ru-RU")) + " мм";
    internal string Sizes => $"зазор {Mm(SheetGapMm)}, пропил {Mm(KerfMm)}";

    internal string ChangesFrom(TransferProduction current)
    {
        var lines = new List<string>();
        void Change(string label, string before, string after)
        {
            if (before != after) lines.Add($"{label} · {before} → {after}");
        }
        string Name(string text) => text.Length == 0 ? "стандартное" : text;
        string Limit(int value) => value == 0 ? "авто" : value.ToString();
        string Folders(int[] levels) => string.Join(" / ", levels.Select(n => ProductionOptions.Names[n]));
        string State(bool value) => value ? "да" : "нет";
        string Alias(Dictionary<string,string> map, string key) =>
            !map.TryGetValue(key, out string value) ? "по группе" : value == "" ? "без сокращения" : value;
        Change("Зазор", Mm(current.SheetGapMm), Mm(SheetGapMm));
        Change("Ширина пропила", Mm(current.KerfMm), Mm(KerfMm));
        Change("Имя файла", Name(current.NamePattern), Name(NamePattern));
        Change("Длина имени", Limit(current.NameLimit), Limit(NameLimit));
        Change("Уровни папок", Folders(current.FolderLevels), Folders(FolderLevels));
        Change("Размещение в вырезах", State(current.UseCutouts), State(UseCutouts));
        Change("DXF листов", State(current.SheetDxf), State(SheetDxf));
        Change("Автосохранение раскроя", State(current.LayoutAutosave), State(LayoutAutosave));
        Change("Сокращения групп в DXF", State(current.ShortDxf), State(ShortDxf));
        Change("Сокращения в IGES", State(current.ShortIges), State(ShortIges));
        Change("Нержавеющая сталь", current.Stainless, Stainless);
        Change("Углеродистая сталь", current.Carbon, Carbon);
        Change("Чечевичный лист", current.Lentil, Lentil);
        foreach (var key in Materials.Keys.Union(current.Materials.Keys).OrderBy(k => k))
            Change(key, Alias(current.Materials, key), Alias(Materials, key));
        return lines.Count == 0 ? "Параметры производства совпадают." :
            "Изменения параметров производства\r\n" + string.Join("\r\n", lines);
    }
}
