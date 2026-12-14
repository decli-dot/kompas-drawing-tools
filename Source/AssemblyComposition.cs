using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal enum ComponentKind { Product, Assembly, Part, Body }

// Section order follows ГОСТ Р 2.106-2019, 4.2.3, within each assembly.
internal enum SpecificationSection { Complexes, Assemblies, Parts, Standard, Other, Materials, Kits }

// Mass and volume belong to one occurrence. Round only after multiplying by
// the occurrence count. Both unit preferences in IMassInertiaParam7 are local.
internal readonly struct MaterialAmount
{
    internal readonly double? Kg, M3;
    internal MaterialAmount(double? kg, double? m3)
    {
        Kg = kg is > 0 and < double.PositiveInfinity ? kg : null;
        M3 = m3 is > 0 and < double.PositiveInfinity ? m3 : null;
    }

    internal static MaterialAmount FromModel(double? mass, int massUnits, double? volume, int lengthUnits)
    {
        double? kg = massUnits switch { 0 => mass / 1000, 1 => mass, 2 => mass * 1000, _ => null };
        double? m3 = lengthUnits switch
        {
            0 => volume / 1e6, 1 => volume / 1e9, 2 => volume / 1e3, 3 => volume, _ => null
        };
        return new MaterialAmount(kg, m3);
    }

    internal string Format(int count, bool volume)
    {
        if ((volume ? M3 : Kg) is not double value) return "н/д";
        double total = value * count;
        return (total < 1e-9 ? "<0,000000001" : total.ToString(total < .001 ? "0.#########" :
            volume ? "0.######" : "0.####", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")))
            + (volume ? " м³" : " кг");
    }
}

internal sealed class ComponentRow
{
    internal string SectionName = "", Variant = "";
    internal bool NoDrawing, NameFromFile, Rectangle, SourceChanged;
    internal PlateBlank? Plate;
    internal string? ProfileKey;
    internal RoundBlank? Blank;
    internal FlangeBlank? Flange;
    internal bool HasBends = true;
    internal bool FlangePart => Spec.Sheet && (!Sheet || !HasBends) &&
        Regex.IsMatch(Name, @"\bфлан(?:ец|цы)\b", RegexOptions.IgnoreCase);
    internal bool PrepareBlank;
    internal bool FromSolid => Rectangle || ProfileKey != null || Blank!=null && PrepareBlank;
    internal string BlankHint => Blank==null ? "" : "Для развёртки включите «"+Blank.Option+"». "+Blank.Description;
    internal ExportOptions Preparation => Blank!=null && PrepareBlank ? Blank.Flag : ExportOptions.None;
    internal string FlatIssue = "";
    internal string PurchaseIssue => NameFromFile && Name.StartsWith("PLib_", StringComparison.OrdinalIgnoreCase)
        ? "Нет наименования, показано имя файла. Уточните стандарт и типоразмер"
        : Purchased && Kind == ComponentKind.Body && Spec.Pipe ? "Профиль в разделе «" + SectionTitle + "». Уточните способ поставки" : "";
    internal bool MissingLink;
    internal bool ReportProblem => Problem.Length!=0 && (MissingLink || !Purchased && Section!=SpecificationSection.Materials);
    internal string Dimensions = "", PreviewProblem = "";
    internal double? TubeLengthMm;
    internal MaterialAmount Amount;
    internal int[] PartPath = Array.Empty<int>();
    internal int PartReference;
    internal SpecificationSection Section => SectionName.Trim().ToLowerInvariant() switch
    {
        "комплексы" => SpecificationSection.Complexes,
        "сборочные единицы" => SpecificationSection.Assemblies,
        "детали" => SpecificationSection.Parts,
        "стандартные изделия" => SpecificationSection.Standard,
        "прочие изделия" => SpecificationSection.Other,
        "материалы" => SpecificationSection.Materials,
        "комплекты" => SpecificationSection.Kits,
        _ when Standard => SpecificationSection.Standard,
        _ when Kind == ComponentKind.Assembly => SpecificationSection.Assemblies,
        _ => SpecificationSection.Parts
    };
    internal bool Purchased => Section is SpecificationSection.Standard or SpecificationSection.Other;
    internal string SectionTitle => Section switch
    {
        SpecificationSection.Complexes => "Комплексы",
        SpecificationSection.Assemblies => "Сборочные единицы",
        SpecificationSection.Parts => "Детали",
        SpecificationSection.Standard => "Стандартные изделия",
        SpecificationSection.Other => "Прочие изделия",
        SpecificationSection.Materials => "Материалы",
        _ => "Комплекты"
    };
    internal string FullMaterial => Purchased && !(Kind == ComponentKind.Body && Spec.Pipe) ? "" : Material.Replace("$d", " ").Replace("$", "").Replace(";", "\n");
    internal string MaterialKey => Regex.Replace(Material, @"\s+", " ").ToUpperInvariant();
    internal bool SameSupply(ComponentRow other) => Section == SpecificationSection.Materials &&
        (this == other || Material.Length != 0 && MaterialKey == other.MaterialKey);
    internal string CountText(int count, bool volume) =>
        Section == SpecificationSection.Materials ? Amount.Format(count, volume) : count.ToString();
    internal ComponentKind Kind;
    internal string FileName = "", Name = "", Problem = "", BodyName = "";
    private string marking = "";
    internal string Marking
    {
        get => marking;
        set => marking = ExportFiles.CleanMarking(value);
    }
    internal string? ModelNumber;
    internal string ExportMarking => ModelNumber ?? ExportFiles.WithoutCode(Marking);
    private string material = "";
    internal string Material
    {
        get => material;
        set { material = value.Trim(); Spec = new ProductMaterial(material); }
    }
    internal ProductMaterial Spec { get; private set; } = new("");
    internal void ConfirmFlatMaterial(double depth)
    {
        if (Spec.FlatCandidate) Spec=Spec.Measured(Material,depth);
        ModelThickness=depth;
    }
    internal bool Standard, Sheet, Unfold, HasBodies;
    internal double? ModelThickness;
    internal int BodyId;
    internal (int Chamfers, int Threads) TubeFeatures;
    internal string FeatureProblem = "";
    internal bool RoundPart => CanIges && Kind == ComponentKind.Part && Spec.RoundPipe;
    internal ExportOptions AvailableOptions => Blank!=null && BaseDxf ?
        Blank.Flag | ExportOptions.Mark | ExportOptions.DebugFragment :
        Flange!=null && CanDxf ? ExportOptions.Allowance | ExportOptions.Mark | ExportOptions.DebugFragment :
        (FromSolid || !HasBends) && CanDxf ? ExportOptions.Mark | ExportOptions.DebugFragment :
        CanDxf ? ExportOptions.Sheet :
        !RoundPart ? ExportOptions.None :
        (TubeFeatures.Chamfers > 0 ? ExportOptions.RemoveChamfers : 0) |
        (TubeFeatures.Threads > 0 ? ExportOptions.RemoveThreads : 0);
    internal string Warning
    {
        get
        {
            if (SourceChanged) return "Есть несохранённые изменения. Сохраните модель и обновите состав перед выгрузкой";
            if (PurchaseIssue != "") return PurchaseIssue;
            if (FeatureProblem.Length != 0) return FeatureProblem;
            if (IsItem && Name.IndexOf("нерж",StringComparison.OrdinalIgnoreCase)>=0 && Regex.IsMatch(Name,@"\bнерж",RegexOptions.IgnoreCase) &&
                Regex.IsMatch(Spec.Grade,@"^(09Г2С?|Ст[0-9]+|10|20|45)$",RegexOptions.IgnoreCase))
                return "В названии «нерж», в материале "+Spec.Grade+". Уточните марку.";
            if (Spec.Thickness is double t && ModelThickness is double actual && Math.Abs(t - actual) > 0.0001)
                return $"Материал {ProductMaterial.Mm(t)} мм, модель {ProductMaterial.Mm(actual)} мм";
            if (Blank!=null && !PrepareBlank) return BlankHint;
            if (FlatIssue != "") return FlatIssue;
            if (CanDxf && Spec.Thickness == null) return "Не определена толщина листа";
            if (CanIges && Spec.Stock == "Труба") return "Не определён размер трубы";
            if ((CanDxf || CanIges) && Spec.Grade.Length == 0) return "Не определена марка материала";
            return "";
        }
    }
    internal int Embodiment, Quantity = 1;
    internal long Stamp;
    internal DateTime FileTime;
    internal bool IsItem => !Purchased && Section != SpecificationSection.Materials &&
        (Kind == ComponentKind.Part && !HasBodies || Kind == ComponentKind.Body);
    internal bool CanIges => Problem.Length == 0 && IsItem && Spec.Pipe;
    internal bool BaseDxf => Problem.Length == 0 && IsItem && Spec.Sheet &&
        (Sheet && !FlangePart || Rectangle || ProfileKey!=null || Blank!=null);
    internal bool CanDxf => BaseDxf && (Blank==null || PrepareBlank);
    // Keep the original KOMPAS spelling in keys, snapshots and geometry checks.
    internal string DisplayName => Name.Contains("$d") ?
        Regex.Replace(Name, @"\s*\$d\s*([^;$]+);\s*([^$]+)\$", m=>
            " "+m.Groups[1].Value.Trim()+" / "+m.Groups[2].Value.Trim()).Trim() : Name;
    internal string Description => (Marking + " " + DisplayName).Trim();
    internal ComponentRow ForBranch(int quantity)
    {
        var copy=(ComponentRow)MemberwiseClone();
        copy.Quantity=quantity;
        copy.PreviewProblem="";
        return copy;
    }
    internal string TypeName => Kind switch
    {
        ComponentKind.Product => "Изделие",
        _ when Section == SpecificationSection.Other => "Прочее изделие",
        _ when Section == SpecificationSection.Standard => "Стандартное изделие",
        _ when Section == SpecificationSection.Materials => "Материал",
        ComponentKind.Assembly => "Подсборка",
        ComponentKind.Body => "Тело",
        _ when Sheet => "Листовая",
        _ => "Деталь"
    };
    internal string Status => ReportProblem ? Problem :
        Purchased ? PurchaseIssue : Section == SpecificationSection.Materials ? "" : HasBodies ? "Несколько тел" :
        Warning.Length != 0 ? Warning :
        Flange!=null ? Flange.Description :
        Blank!=null && PrepareBlank ? Blank.Description :
        Rectangle ? "Пластина БЧ · прямоугольник проверен" :
        Spec.MeasuredSheet && ProfileKey!=null ? $"Плоская деталь · толщина по модели {ProductMaterial.Mm(ModelThickness!.Value)} мм" :
        ProfileKey != null ? "Контур тела · проверены обе стороны" :
        Spec.Sheet && !Sheet ? "Нет развёртки" :
        CanDxf && !Unfold ? "Авторазвёртка" : "";

    // The same file can occur with different configurations. Local parts and
    // solid bodies are scoped to their parent, even when their names match.
    // Material quantities are per occurrence. A shared caption does not imply
    // that two stock bodies have equal lengths, mass or volume.
    internal string SourceKey => string.Join("\0", Kind, FileName, Embodiment, Marking, Name, Standard, Section, Material, BodyName);

    // Equal planar contours can come from different thicknesses of the same
    // material. Include the measured stock before aggregating occurrences.
    internal string Key => SourceKey + (Section == SpecificationSection.Materials
        ? FormattableString.Invariant($"\0{BodyId}\0{Amount.Kg:R}\0{Amount.M3:R}")
        : Spec.MeasuredSheet ? "\0" + Spec.StockKey : "");
}

// Occurrences under one parent form a branch. Different branches can point
// to the same export row, whose quantity belongs to the whole product.
internal sealed class ComponentNode
{
    internal ComponentNode(ComponentRow item, ComponentNode? parent)
    {
        Item = item;
        Parent = parent;
        Depth = parent == null ? 0 : parent.Depth + 1;
    }

    internal ComponentRow Item { get; }
    internal ComponentNode? Parent { get; }
    internal int Depth { get; }
    internal int Instances;
    internal int InParent => Instances / (Parent?.Instances ?? 1);
    internal readonly List<ComponentNode> Children = new();
    internal string Path => Parent == null ? Item.Description : Parent.Path + "  ›  " + Item.Description;
}

internal sealed partial class AssemblyComposition
{
    internal readonly SheetGeometryCache Flats = new();
    private readonly Dictionary<string, ComponentRow> byKey = new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<ComponentRow> Rows = new();
    internal ComponentRow Product => Rows[0];
    internal int Excluded;
    internal int Reference;

    // Identical stock can occur as different local solids (e.g. several
    // pieces of insulation). Keep their previews distinct, but sum the stock.
    internal MaterialAmount MaterialTotal(ComponentRow selected)
    {
        double? kg = 0, m3 = 0;
        foreach (var row in Rows.Where(r => r.Section == SpecificationSection.Materials))
        {
            if (!row.SameSupply(selected)) continue;
            kg += row.Amount.Kg * row.Quantity;
            m3 += row.Amount.M3 * row.Quantity;
        }
        return new MaterialAmount(kg, m3);
    }

    internal ComponentNode Root { get; private set; } = null!;
    private readonly Dictionary<(ComponentNode?, ComponentRow), ComponentNode> nodes = new();
    internal IEnumerable<ComponentNode> UniqueComponents => nodes.Values.Where(n => n.Parent != null)
        .GroupBy(n => n.Item).Select(group => group.First());

    internal ComponentNode Add(ComponentRow row, ComponentNode? parent = null)
    {
        int instances = row.Quantity;
        if (byKey.TryGetValue(row.Key, out var existing))
        {
            existing.Quantity += instances;
            if (row.Problem.Length > 0) existing.Problem = row.Problem;
            existing.MissingLink |= row.MissingLink;
            existing.Unfold &= row.Unfold;
            if (existing.Blank?.Key != row.Blank?.Key || existing.ProfileKey != row.ProfileKey || existing.Rectangle != row.Rectangle ||
                existing.NoDrawing != row.NoDrawing && (existing.Plate != null || row.Plate != null))
            {
                existing.Blank = null;
                existing.Flange = null;
                existing.PrepareBlank = false;
                existing.Rectangle = false;
                existing.ProfileKey = null;
                existing.FlatIssue = "Вхождения не подтверждают общий контур. Проверьте тела";
            }
            existing.NoDrawing &= row.NoDrawing;
            row = existing;
        }
        else
        {
            byKey.Add(row.Key, row);
            Rows.Add(row);
        }

        if (!nodes.TryGetValue((parent, row), out var node))
        {
            node = new ComponentNode(row, parent);
            nodes.Add((parent, row), node);
            if (parent == null) Root = node;
            else parent.Children.Add(node);
        }
        node.Instances += instances;
        return node;
    }

    internal void ExplainMissingLinks()
    {
        // Visit propagates the owner's error to its embedded bodies. Distinguish
        // this from a failed tube measurement without claiming the link is the only cause.
        var missing=Rows.Where(r=>r.MissingLink).ToArray();
        if (missing.Length==0) return;
        foreach (var item in missing)
        {
            string name=item.FileName.Split('\\','/').Last();
            item.Problem=name.Length==0 ? "Нет файла модели" : "Потеряна связь с "+name;
        }
        string[] Explain(ComponentNode node)
        {
            if (node.Item.MissingLink) return new[]{node.Item.ExportMarking=="" ? node.Item.Description : node.Item.ExportMarking};
            var links=node.Children.SelectMany(Explain).Distinct().ToArray();
            if (links.Length==0) return links;
            string hint=". Проверьте связи · "+string.Join(", ",links.Take(3));
            if (node.Item.Problem=="Ошибка в модели") node.Item.Problem+=hint;
            foreach (var child in node.Children)
                if (child.Item.Kind==ComponentKind.Body && child.Item.Problem=="Ошибка в модели")
                    child.Item.Problem="Ошибка родительской сборки или детали"+hint;
            return links;
        }
        Explain(Root);
    }

    internal void CheckCurrent(AssemblyComposition current)
    {
        if (Complete!=this)
        {
            Complete.CheckCurrent(current);
            current=current.ExceptBranches(Omitted);
        }
        if (Reference != current.Reference || Rows.Count != current.Rows.Count ||
            !Rows.All(row => current.byKey.TryGetValue(row.Key, out var other) &&
                row.Quantity == other.Quantity && row.Stamp == other.Stamp && row.FileTime == other.FileTime &&
                row.BodyId == other.BodyId && row.Section == other.Section && row.ModelThickness == other.ModelThickness &&
                row.TubeFeatures == other.TubeFeatures && row.FeatureProblem == other.FeatureProblem &&
                row.ExportMarking == other.ExportMarking && row.CanIges == other.CanIges &&
                row.NoDrawing == other.NoDrawing && row.Rectangle == other.Rectangle &&
                row.HasBends == other.HasBends && row.ProfileKey == other.ProfileKey && row.FlatIssue == other.FlatIssue &&
                row.BaseDxf == other.BaseDxf && row.Blank?.Key == other.Blank?.Key && row.Unfold == other.Unfold && row.TubeLengthMm == other.TubeLengthMm))
        {
            Flats.Forget();
            throw new UserInputException("Сборка или её компоненты изменились. Обновите состав и проверьте выбор.");
        }
    }
}

internal sealed class ExportChoice
{
    internal ExportChoice(ComponentRow row, bool iges, bool dxf, ExportOptions options = ExportOptions.None)
    {
        Row = row;
        Iges = iges && row.CanIges;
        Dxf = dxf && row.CanDxf;
        Options = Selected ? (options | row.Preparation) & row.AvailableOptions : ExportOptions.None;
    }

    internal ComponentRow Row { get; }
    internal bool Iges { get; }
    internal bool Dxf { get; }
    internal ExportOptions Options { get; }
    internal bool Selected => Iges || Dxf;
}

internal sealed class ExportResult
{
    internal CuttingDxf? Preview;
    internal string StockSummary = "", StockDetails = "";
    internal PreviewMesh? Solid, Changes;
    internal string TubeComparison = "";
    internal readonly List<KompasAssembly.BendLocation> Bends = new();
    internal string Dimensions = "";
    internal readonly List<string> Files = new(), Errors = new(), Notes = new(), Warnings = new();
    internal string Summary => string.Join(" · ", Files.Select(Path.GetExtension)
        .Select(e => ExportFiles.Label(e) + " ✓").Concat(Warnings).Concat(Errors));
    internal string Details => string.Join(Environment.NewLine, Files.Concat(Notes).Concat(Warnings).Concat(Errors));
}

internal static class ExportFiles
{
    // Body designations and free-form component properties can contain the
    // suffix as plain text. Keep unknown suffixes and execution numbers intact.
    private static readonly Regex DocumentCode = new(
        @"(?:\s+|(?<=\d))(?:Э?МД|Э?СБ|Э?МСЕ|Э?МС|ВО|ГЧ|МЧ|МЭ|ТЧ|ЭЧ|УЧ|СП|ВП|ПЗ|ТУ)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // KOMPAS field separators can repeat around an empty field or a document code.
    internal static string CleanMarking(string value) => Regex.Replace(value, @"(?:\s*\$\|)+\s*", " ").Trim();
    internal static string WithoutCode(string marking) => DocumentCode.Replace(CleanMarking(marking), "").TrimEnd();

    internal static string Label(string extension) => extension switch
    {
        ".igs" => "IGES", ".frw" => "FRW", ".json" => "Версия",
        ".xlsx" => "Ведомость", ".pdf" => "PDF", _ => "DXF"
    };
    internal static string Stem(ComponentRow row)
    {
        string name = row.IsItem ? string.Join(" _ ", new[]{row.Spec.Stock, row.Spec.Grade, row.ExportMarking,
            row.DisplayName, row.Quantity + " шт"}.Where(s=>!string.IsNullOrWhiteSpace(s))) :
            (row.ExportMarking + " " + row.DisplayName).Trim();
        if (name.Length == 0 && row.FileName.Length > 0) name = Path.GetFileNameWithoutExtension(row.FileName);
        return SafeName(name);
    }

    internal static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        name = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (name.Length == 0) name = "Компонент";
        string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" ||
            device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && char.IsDigit(device[3]))
            name = "_" + name;
        return name;
    }

    internal static string ProductFolder(string parent, ComponentRow product)
    {
        string name = Stem(product);
        return Path.GetFileName(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Equals(name, StringComparison.OrdinalIgnoreCase) ? parent : Path.Combine(parent, name);
    }

    internal static string AvailableBase(string folder, ComponentRow row)
    {
        string stem = Path.Combine(folder, Stem(row));
        string path = stem;
        for (int i = 2; File.Exists(path + ".igs") || File.Exists(path + ".dxf") || File.Exists(path + ".frw"); i++)
            path = stem + " (" + i + ")";
        return path;
    }

    // Never hand a user file to a converter. Publish only a completed file,
    // with an atomic no-replace move even if another export won the race.
    internal static void Write(ExportResult result, string path, Action<string> convert)
    {
        string ext = Path.GetExtension(path);
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ext);
        try
        {
            convert(temp);
            if (ext == ".igs") CheckIges(temp);
            if (new FileInfo(temp).Length == 0) throw new InvalidDataException("Получен пустой файл.");
            File.Move(temp, path);
            result.Files.Add(path);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            result.Errors.Add(Label(ext) + " — " + error.Message);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) { result.Errors.Add("Временный файл — " + ex.Message); }
        }
    }

    internal static void CheckIges(string path)
    {
        using var reader = new StreamReader(path, System.Text.Encoding.Default);
        const string sections = "SGDPT";
        int index = -1;
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length != 80) break;
            int next = sections.IndexOf(line[72]);
            if (next < 0 || next < index || next > index + 1) break;
            index = next;
            if (index == 4 && reader.EndOfStream) return;
        }
        throw new InvalidDataException("Конвертер не сформировал полный файл IGES.");
    }
}
