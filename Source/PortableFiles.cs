using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace KompasDrawingTools;

// Transfer only the fields the user can exchange. In particular, the password
// verifier, update source, signed-in user and catalog revision stay on this PC.
[DataContract]
internal sealed class OrganizationProfile
{
    [DataMember(Order = 0)] public string Format { get; set; } = "KompasDrawingTools.Profile";
    [DataMember(Order = 1)] public int Version { get; set; } = 1;
    [DataMember(Order = 2)] public string Company { get; set; } = "";
    [DataMember(Order = 3)] public List<string> Developers { get; set; } = new List<string>();

    internal void Validate()
    {
        if (Format != "KompasDrawingTools.Profile" || Version != 1 || Company == null || Developers == null ||
            Company.Length > 256 || Company.Any(char.IsControl) ||
            Developers.Any(n => string.IsNullOrWhiteSpace(n) || n.Length > 256 || n.Any(char.IsControl)))
            throw new InvalidDataException("Выберите файл профиля организации поддерживаемой версии.");
        Company = Company.Trim();
        Developers = Developers.Select(s => s.Trim()).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

[DataContract]
internal sealed class DrawingPreferences
{
    [DataMember(EmitDefaultValue = false)] public bool? InsertDemand { get; set; }
    internal DrawingPreferences Copy() => (DrawingPreferences)MemberwiseClone();
    [DataMember] public bool TechnicalCharacteristic { get; set; }
    [DataMember] public bool RoughnessEnabled { get; set; }
    [DataMember] public bool Automatic { get; set; }
    [DataMember] public string Parameter { get; set; } = "Ra";
    [DataMember] public string Value { get; set; } = "6,3";
    [DataMember] public int Sign { get; set; }
    [DataMember] public bool Brackets { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? SelectedTemplate { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? VariantFingerprint { get; set; }

    internal void Validate()
    {
        bool inactive = !RoughnessEnabled || Automatic;
        if (Sign < 0 || Sign > 2 || !Roughness.Parameters.Contains(Parameter) || (!inactive && Value == null))
            throw new InvalidDataException("Проверьте настройки общей шероховатости.");
        try { _ = new Roughness(Parameter, Value ?? "", (RoughnessSign)Sign, Brackets); }
        catch (UserInputException) when (inactive) { Value = "6,3"; }
    }
}

[DataContract]
internal sealed class TransferSettings
{
    [DataMember(Order = 0)] public string Format { get; set; } = "KompasDrawingTools.Settings";
    [DataMember(Order = 1)] public int Version { get; set; } = 1;
    [DataMember(Order = 2)] public List<DemandTemplate> Templates { get; set; } = new List<DemandTemplate>();
    [DataMember(Order = 3)] public RuleBook Rules { get; set; } = null!;
    [DataMember(Order = 4)] public List<BuilderPreset> BuilderPresets { get; set; } = new List<BuilderPreset>();
    [DataMember(Order = 5)] public List<FilterPreset> Presets { get; set; } = new List<FilterPreset>();
    [DataMember(Order = 6, EmitDefaultValue = false)] public BuilderPreset? LastBuilder { get; set; }
    [DataMember(Order = 7, EmitDefaultValue = false)] public FilterPreset? LastPreset { get; set; }
    [DataMember(Order = 8)] public DrawingPreferences Drawing { get; set; } = new DrawingPreferences();
    [DataMember(Order = 9, EmitDefaultValue = false)] public TransferProduction? Production { get; set; }

    internal string Summary => $"Наборов ТТ — {BuilderPresets.Count}, шаблонов — {Templates.Count}, " +
        $"фильтров — {Rules.Filters.Count}, правил — {Rules.Rules.Count}.";

    internal void Validate()
    {
        if (Format != "KompasDrawingTools.Settings" || Version is not (1 or 2) || Rules == null ||
            Drawing == null || BuilderPresets == null || Presets == null)
            throw new InvalidDataException("Выберите файл настроек программы поддерживаемой версии.");
        bool Bad(BuilderPreset? p) => p?.Valid != true || p.Schema < 0 || p.Schema > BuilderPreset.CurrentSchema;
        if (BuilderPresets.Any(p => Bad(p) || string.IsNullOrWhiteSpace(p.Name) ||
                p.Name.Equals("Новый набор", StringComparison.CurrentCultureIgnoreCase)) ||
            BuilderPresets.GroupBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Any(g => g.Count() > 1) ||
            Presets.Any(p => p?.Valid != true) || LastPreset?.Valid == false ||
            LastBuilder != null && (Bad(LastBuilder) || LastPreset != null))
            throw new InvalidDataException("Проверьте названия и условия сохранённых наборов.");
        CatalogData.ValidateTemplates(Templates);
        Rules.Validate();
        Drawing.Validate();
        if ((Version == 2) != (Production != null))
            throw new InvalidDataException("Состав производственных параметров не соответствует версии файла настроек.");
        Production?.Validate();
    }

    // Older installations reject a file with production settings instead of silently dropping the group.
    internal TransferSettings WithProduction(TransferProduction? production)
    {
        var settings = (TransferSettings)MemberwiseClone();
        settings.Production = production;
        settings.Version = production == null ? 1 : 2;
        return settings;
    }

    internal bool ChangesCatalog(CatalogData catalog) =>
        !PortableFiles.Equal(Templates, catalog.Templates) || !PortableFiles.Equal(Rules, catalog.Rules);

    internal void Apply(Preferences next, bool managed)
    {
        Validate();
        next.BuilderPresets = BuilderPresets;
        next.Presets = Presets;
        next.LastBuilder = LastBuilder;
        next.LastPreset = LastPreset;
        next.Drawing = Drawing;
        Production?.Apply(next);
        if (!managed)
        {
            next.Templates = Templates;
            next.LocalRules = Rules;
        }
    }
}

internal static class PortableFiles
{
    internal const string ProfileName = "Организация.profile.json";
    internal const string SettingsName = "КОМПАС.settings.json";
    private const int MaxSize = 16 * 1024 * 1024;

    internal static OrganizationProfile ReadProfile(string path)
    {
        var profile = Read<OrganizationProfile>(path);
        profile.Validate();
        return profile;
    }

    internal static TransferSettings ReadSettings(string path)
    {
        var settings = Read<TransferSettings>(path);
        settings.Validate();
        return settings;
    }

    private static T Read<T>(string path) where T : class
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0 || stream.Length > MaxSize)
            throw new InvalidDataException("Файл обмена пуст или больше 16 МБ.");
        try
        {
            return new DataContractJsonSerializer(typeof(T)).ReadObject(stream) as T ??
                throw new InvalidDataException("Файл не содержит данных.");
        }
        catch (SerializationException ex)
        {
            throw new InvalidDataException("Не удалось прочитать JSON. Проверьте файл обмена.", ex);
        }
    }

    private static byte[] Encode<T>(T data)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(stream, data);
        return stream.ToArray();
    }

    internal static bool Equal<T>(T a, T b) => Encode(a).SequenceEqual(Encode(b));

    internal static void Write(string path, OrganizationProfile profile)
    {
        profile.Validate();
        WriteFile(path, Encode(profile));
    }

    internal static void Write(string path, TransferSettings settings)
    {
        settings.Validate();
        WriteFile(path, Encode(settings));
    }

    private static void WriteFile(string path, byte[] data)
    {
        if (data.Length > MaxSize) throw new InvalidDataException("Файл обмена больше 16 МБ.");
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, data);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
