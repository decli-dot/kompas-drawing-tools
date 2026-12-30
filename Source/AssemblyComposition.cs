using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal enum ComponentKind { Product, Assembly, Part, Body }

// Section order follows ГОСТ Р 2.106-2019, 4.2.3, within each assembly.
internal enum SpecificationSection { Complexes, Assemblies, Parts, Standard, Other, Materials, Kits }
internal enum MaterialUnit { Kilograms, CubicMetres, Metres }

// Mass and volume belong to one occurrence. Round only after multiplying by
// the occurrence count. Both unit preferences in IMassInertiaParam7 are local.
internal readonly struct MaterialAmount
{
    internal readonly double? Kg, M3, DensityKgM3, Metres;
    internal MaterialAmount(double? kg, double? m3, double? densityKgM3 = null, double? metres = null)
    {
        Kg = kg is > 0 and < double.PositiveInfinity ? kg : null;
        M3 = m3 is > 0 and < double.PositiveInfinity ? m3 : null;
        DensityKgM3 = densityKgM3 is > 0 and < double.PositiveInfinity ? densityKgM3 : null;
        Metres = metres is > 0 and < double.PositiveInfinity ? metres : null;
    }

    // Automation can return a numeric VARIANT of another width or no
    // computed value. Do not interpret status flags or text as measurements.
    internal static double? Number(object? value) => value is double or float or int or long or short or decimal
        ? Convert.ToDouble(value) : null;

    internal static MaterialAmount FromModel(double? mass, int massUnits, double? volume, int lengthUnits,
        double? density = null)
    {
        double? kg = massUnits switch { 0 => .001, 1 => 1, 2 => 1000, _ => null };
        double? m3 = lengthUnits switch
        {
            0 => 1e-6, 1 => 1e-9, 2 => .001, 3 => 1, _ => null
        };
        return new MaterialAmount(mass * kg, volume * m3, density * kg / m3);
    }

    // Rebuilding a projection can change the last digits of a calculated
    // density without changing the material or the solid.
    internal bool SameDensity(MaterialAmount other) => DensityKgM3==other.DensityKgM3 ||
        DensityKgM3 is double a && other.DensityKgM3 is double b && Math.Abs(a-b)<.000001;

    internal double? Value(MaterialUnit unit) => unit switch
    {
        MaterialUnit.Metres => Metres,
        MaterialUnit.CubicMetres => M3,
        _ => Kg
    };

    internal static string Label(MaterialUnit unit) => unit switch
    {
        MaterialUnit.Metres => "м",
        MaterialUnit.CubicMetres => "м³",
        _ => "кг"
    };

    internal static string Number(double? total, string unit) => total is not double value ? "н/д" :
        value is >0 and <1e-9 ? "<0,000000001" : value.ToString(value < .001 ? "0.#########" :
            unit=="кг" ? "0.####" : "0.######", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));

    internal string Format(int count, bool volume) => Format(count,volume ? MaterialUnit.CubicMetres : MaterialUnit.Kilograms);

    internal string Format(int count, MaterialUnit unit)
    {
        string label = Label(unit);
        return Value(unit) is double value ? Number(value*count,label)+" "+label : "н/д";
    }
}

// In a review, an ambiguous mirror needs the designer's attention. An actual file
// export must still stop for that position and report a failed file.
internal sealed class UnresolvedMirrorException : UserInputException
{
    internal UnresolvedMirrorException(string message) : base(message) { }
}

// An occurrence can be mirrored in the assembly while still referencing the
// base M3D embodiment. Its local designation is independent of that reference.
internal readonly struct PartOccurrence
{
    internal readonly string Number;
    // Keep the actual orientation for locating the occurrence in the assembly.
    internal readonly bool LeftHanded;
    internal readonly bool UnchangedWithoutCode;
    internal bool SeparateSide => LeftHanded && !UnchangedWithoutCode;

    internal PartOccurrence(string number, bool leftHanded, bool unchangedWithoutCode = false) =>
        (Number, LeftHanded, UnchangedWithoutCode) = (number, leftHanded, unchangedWithoutCode);

    // IPart7.Marking may spell the same execution as "001 - 02" while the
    // embodiment manager returns "001-02". Keep the base and additional number intact.
    internal static string NumberKey(string value) => value.IndexOf('-') < 0 ? value :
        Regex.Replace(value, @"(?<=\S)[\p{Zs}\t]*-[\p{Zs}\t]*(?=[0-9]{2}(?:\.[0-9]+)?\z)", "-");

    private static bool SameNumber(string marking, string number) =>
        string.Equals(marking, number, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(NumberKey(marking), NumberKey(number), StringComparison.OrdinalIgnoreCase);

    internal static bool SameUncodedMarking(string marking, string? number, string? code) =>
        number != null && code != null && ExportFiles.CleanMarking(code).Length == 0 &&
        SameNumber(marking, number) && ExportFiles.WithoutCode(marking) == marking;

    internal int Resolve(int inserted, int count, Func<int,string> number, Func<int,bool> leftHanded,
        Func<int,int,bool> isChild)
    {
        const string conflict = "Обозначение и зеркальность детали не совпадают с исполнениями M3D. Проверьте вставку в сборке.";
        if (inserted < 0 || inserted >= count) throw new UserInputException(conflict);
        // A reflection of the same uncoded part changes only its placement.
        // Recheck the source number before using that exception in a private M3D.
        if (UnchangedWithoutCode)
        {
            if (!SameNumber(number(inserted), Number))
                throw new UserInputException(conflict);
            return inserted;
        }
        bool sameSide = leftHanded(inserted) == LeftHanded;
        if (sameSide && (count == 1 || Number.Length == 0)) return inserted;
        int match = -1;
        if (Number.Length != 0)
        {
            if (string.Equals(number(inserted), Number, StringComparison.OrdinalIgnoreCase))
            {
                if (sameSide) return inserted;
                throw new UnresolvedMirrorException(conflict);
            }
            for (int i = 0; i < count; i++)
            {
                if (i == inserted || !string.Equals(number(i), Number, StringComparison.OrdinalIgnoreCase)) continue;
                if (match >= 0)
                {
                    string message = "В M3D несколько исполнений с обозначением «" + Number + "».";
                    if (!sameSide) throw new UnresolvedMirrorException(message);
                    throw new UserInputException(message);
                }
                match = i;
            }
        }
        // A free local name is allowed. Only a unique, opposite-handed child
        // of the actual insertion may substitute for it in a private M3D.
        if (sameSide && match < 0) return inserted;
        if (sameSide) throw new UserInputException(conflict);
        if (match < 0 || leftHanded(match) != LeftHanded || !isChild(match, inserted))
            throw new UnresolvedMirrorException("Зеркальное размещение · не удалось определить исполнение. Проверьте обозначение вставки и исполнение в M3D.");
        return match;
    }
}

internal sealed class ComponentRow
{
    internal string SectionName = "", Variant = "";
    internal bool NoDrawing, NameFromFile, Rectangle, SourceChanged;
    internal AssemblyChangeApproval? ChangeApproval;
    internal bool ChangeApproved => SourceChanged && ChangeApproval is { Granted: true } approval &&
        approval.Files.Contains(FileName);
    // The KOMPAS format field (NoDrawing) does not identify the generating operation.
    internal bool CreatedByEasySteel;
    internal PlateBlank? Plate;
    internal string? ProfileKey;
    internal RoundBlank? Blank;
    internal FlangeBlank? Flange;
    internal bool HasBends = true;
    internal bool HasSheetChamfers;
    // The first flat distinguishes internal strokes from chamfers cut into the perimeter.
    internal bool? ProjectedChamfers;
    internal bool FlangePart => !RolledShell && Spec.Sheet && (!Sheet || !HasBends) &&
        Regex.IsMatch(Name, @"\bфлан(?:ец|цы)\b", RegexOptions.IgnoreCase);
    internal bool HasLouvers, PrepareBlank;
    internal int RollHoles;
    internal bool Preform => HasLouvers || RollHoles>0;
    internal bool NeedsPreparation => Blank!=null || Preform;
    internal ExportOptions PreformFlag => HasLouvers ? ExportOptions.BeforeLouvers :
        RollHoles>0 ? ExportOptions.BeforeDrilling : ExportOptions.None;
    internal string PreformMode => HasLouvers ? "До формовки жалюзи" : "До сверления";
    internal string PreparationNote => HasLouvers ? "Без просечек · выполнить после резки" :
        RollHoles>0 ? $"Без отверстий · сверлить после вальцовки ({RollHoles})" : Blank?.Description ?? "";
    internal bool FromSolid => Rectangle || ProfileKey != null || Blank!=null && PrepareBlank;
    internal string BlankHint => Preform ?
        $"Раскрой → Подготовка заготовок… → «{PreformMode}». {PreparationNote}." :
        Blank==null ? "" : "Для развёртки включите «"+Blank.Option+"». "+Blank.Description;
    internal ExportOptions Preparation => !PrepareBlank ? ExportOptions.None :
        Preform ? PreformFlag : Blank?.Flag ?? ExportOptions.None;
    internal string FlatIssue = "";
    internal string GaugeIssue = "", DensityIssue = "";
    internal string ThicknessIssue => GaugeIssue.Length!=0 ? GaugeIssue :
        Spec.Sheet && Spec.Thickness is double t && ModelThickness is double actual && Math.Abs(t-actual)>.0001
        ? $"Материал {ProductMaterial.Mm(t)} мм, модель {ProductMaterial.Mm(actual)} мм. Сверьте толщину по КД. DXF и раскрой остановлены" : "";
    internal string SheetIssue => ThicknessIssue.Length==0 ? FlatIssue : ThicknessIssue;
    internal CutSelection? CutChoice;
    internal string PurchaseIssue => NameFromFile && Name.StartsWith("PLib_", StringComparison.OrdinalIgnoreCase)
        ? "Нет наименования, показано имя файла. Уточните стандарт и типоразмер"
        : Purchased && Kind == ComponentKind.Body && Spec.Pipe ? "Профиль в разделе «" + SectionTitle + "». Уточните способ поставки" : "";
    internal bool MissingLink, PartiallyLoaded;
    internal bool ReportProblem => Problem.Length!=0 && (MissingLink || !Purchased && Section!=SpecificationSection.Materials);
    internal string Dimensions = "";
    internal ReviewIssue PreviewIssue = new("",IssueLevel.Error);
    internal string PreviewProblem
    {
        get => PreviewIssue.Text;
        set => PreviewIssue = new ReviewIssue(value,IssueLevel.Error);
    }
    internal ReviewIssue[] SheetIssues = Array.Empty<ReviewIssue>();
    internal double? TubeLengthMm;
    internal double? MeasuredLengthMm, DeclaredLengthMm;
    internal double? TubeAreaMm2;
    internal bool SweptTube;
    internal string LengthIssue = "", LengthSource = "";
    internal double? BarLengthMm;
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
    internal string FullMaterial => Purchased && !(Kind == ComponentKind.Body && Spec.Pipe) ? "" :
        Beam!=null && !ProductMaterial.UnpackFraction(Material).TrimStart().StartsWith(Spec.SectionName,StringComparison.OrdinalIgnoreCase)
            ? Spec.Stock+"\n"+Material :
        ProductMaterial.UnpackFraction(ConfirmedProfile ?? Material).Replace(";", "\n");
    internal string MaterialKey => Regex.Replace(Material, @"\s+", " ").ToUpperInvariant();
    internal BlankKind SupplyKind => Section == SpecificationSection.Materials
        ? BlankTypes.MaterialKind(Name,Material,BodyName) : BlankKind.Unknown;
    internal MaterialUnit Measure(bool volume) => SupplyKind switch
    {
        BlankKind.Hose => MaterialUnit.Metres,
        BlankKind.Insulation => MaterialUnit.CubicMetres,
        _ => volume ? MaterialUnit.CubicMetres : MaterialUnit.Kilograms
    };
    internal string SupplyKey => SupplyKind + "\0" + (Material.Length != 0 ? MaterialKey :
        SupplyKind != BlankKind.Unknown && Name.Length != 0 ? Name.Trim().ToUpperInvariant() : Key);
    internal bool SameSupply(ComponentRow other) => Section == SpecificationSection.Materials &&
        other.Section == SpecificationSection.Materials && (this == other || SupplyKey == other.SupplyKey);
    internal string CountText(int count, bool volume) =>
        Section == SpecificationSection.Materials ? Amount.Format(count, Measure(volume)) : count.ToString();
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
    // Active workpieces replace the finished part's stock and mass together.
    internal void ApplyBillets(IReadOnlyList<string> names, double? totalKg)
    {
        if (names.Count == 0) return;
        Plate = null;
        Material = ProductMaterial.BilletMaterial(string.Join(" + ", names));
        Amount = new MaterialAmount(totalKg, null);
    }

    internal string Material
    {
        get => material;
        set
        {
            material = value.Trim();
            Spec = new ProductMaterial(material);
            ConfirmedProfile = null;
            CuttingTube = null;
            TubeAreaMm2 = null;
            SweptTube = false;
            Seal = null;
            Turned = null;
            Manual = null;
            StockReason = "";
            Beam = null;
            BeamIssue = "";
            ProfileIssue = "";
        }
    }
    internal ProductMaterial Spec { get; private set; } = new("");
    internal string? ConfirmedProfile { get; private set; }
    internal string ProfileIssue { get; private set; } = "";
    internal string CaptionIssue = "";
    internal bool ObliqueTubeCut;
    internal BeamStock? Beam { get; private set; }
    internal string BeamIssue = "";
    internal bool BeamCandidate => Spec.Structural || Spec.FlatCandidate &&
        Regex.IsMatch(Name,@"\bдвутавр(?:ная|ный|ное)?\b",RegexOptions.IgnoreCase) &&
        BendRules.IdentifiedMetal(Material);

    internal void SetBeam(BeamStock? beam)
    {
        if (beam==null)
        {
            BeamIssue=Spec.SectionName+" · не подтверждены сечение и торцы. Проверьте геометрию профиля";
            return;
        }
        if (!Spec.MatchesSection(beam))
        {
            Beam=null;
            BeamIssue=$"Сечение «{Spec.Stock}» расходится с моделью ({beam.Section}). Проверьте сортамент";
            return;
        }
        Beam=beam;
        BeamIssue="";
        Spec=new ProductMaterial(Material,beam);
        Dimensions=ProductMaterial.Dimension(beam.Length);
        LengthSource="по крайним точкам вдоль оси профиля";
        if (Spec.Grade.Length==0) BeamIssue="Укажите марку металла профиля в модели";
    }
    internal TubeStock? CuttingTube;
    internal SealProfile? Seal;
    internal RoundBlank? Turned;
    internal ManualStock? Manual;
    internal string SupplyContext = "";
    // An unsupported contour is not a failed sheet or a model error.
    internal string StockReason = "";
    internal string MissingTubeStock = "";
    internal string TubeVolumeIssue = "";
    internal bool AssemblyMachining;
    internal string StockIssue = "";
    internal string InvalidOperation = "";
    internal bool CanRebuild => Kind is ComponentKind.Assembly or ComponentKind.Product &&
        InvalidOperation.Length!=0 && !MissingLink && FileName.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase);
    internal void UseConfirmedProfile(ComponentRow body)
    {
        ProfileIssue = $"Труба · в детали {Spec.Stock}, геометрия подтверждает материал тела {body.Spec.Stock}. Проверьте свойства детали";
        ConfirmedProfile = body.Material;
        Spec = body.Spec;
    }
    internal bool RolledShell;
    internal double? RollDiameter;
    // A real bent sheet body supplies its own gauge even if the material
    // property gives only a grade. Do not infer stock dimensions or a grade.
    internal void ConfirmBentSheet()
    {
        if (Kind==ComponentKind.Part && IsItem && Problem=="" && Sheet && HasBends && !FromSolid &&
            Spec.FlatCandidate && ModelThickness is double t && t>0 && t<double.PositiveInfinity)
            Spec=Spec.Measured(Material,t,bent:true);
    }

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
    internal bool TubePart => RoundPart || CanIges && Kind == ComponentKind.Part && Spec.ProfileSection.HasValue;
    internal ExportOptions AvailableOptions => Preform && BaseDxf ?
        PreformFlag | ExportOptions.Mark | ExportOptions.DebugFragment :
        Blank!=null && BaseDxf ?
        Blank.Flag | ExportOptions.Mark | ExportOptions.DebugFragment :
        Flange!=null && CanDxf ? ExportOptions.Allowance | ExportOptions.Mark | ExportOptions.DebugFragment :
        CanDxf ? (FromSolid || !HasBends ? ExportOptions.Mark | ExportOptions.DebugFragment : ExportOptions.Sheet) |
            ((ProjectedChamfers ?? HasSheetChamfers) && Sheet && !FromSolid && !RolledShell && Kind == ComponentKind.Part
                ? ExportOptions.HideChamferLines : ExportOptions.None) :
        !TubePart ? ExportOptions.None :
        (TubeFeatures.Chamfers > 0 ? ExportOptions.RemoveChamfers : 0) |
        (TubeFeatures.Threads > 0 ? ExportOptions.RemoveThreads : 0);
    internal string Warning
    {
        get
        {
            if (ChangeApproved) return "Изменения разрешено игнорировать. Сверьте геометрию с сохранённым файлом";
            if (SourceChanged) return "При чтении были несохранённые изменения. Проверьте модель и обновите состав";
            if (SupplyKind == BlankKind.Hose && !Amount.Metres.HasValue)
                return "Не определена длина рукава или шланга. Проверьте свойство «Длина профиля».";
            if (SupplyKind == BlankKind.Insulation && !Amount.M3.HasValue)
                return "Не определён объём утеплителя. Проверьте свойства модели.";
            if (PurchaseIssue != "") return PurchaseIssue;
            if (FeatureProblem.Length != 0) return FeatureProblem;
            if (IsItem && Name.IndexOf("нерж",StringComparison.OrdinalIgnoreCase)>=0 && Regex.IsMatch(Name,@"\bнерж",RegexOptions.IgnoreCase) &&
                Regex.IsMatch(Spec.Grade,@"^(09Г2С?|Ст[0-9]+|10|20|45)$",RegexOptions.IgnoreCase))
                return "В названии «нерж», в материале "+Spec.Grade+". Уточните марку.";
            if (ThicknessIssue.Length>0) return ThicknessIssue;
            if (DensityIssue.Length>0) return DensityIssue;
            if (StockIssue.Length>0) return StockIssue;
            if (TubeVolumeIssue.Length>0) return TubeVolumeIssue;
            if (NeedsPreparation && !PrepareBlank) return BlankHint;
            if (FlatIssue != "") return FlatIssue;
            if (CanDxf && Spec.Thickness == null) return "Не определена толщина листа";
            if (CanIges && Spec.Stock == "Труба") return "Не определён размер трубы";
            if ((CanDxf || CanIges) && Spec.Grade.Length == 0) return "Не определена марка материала";
            return "";
        }
    }
    internal int Embodiment, Quantity = 1;
    internal PartOccurrence? Occurrence;
    internal string EmbodimentKey => Embodiment + (Occurrence?.SeparateSide == true ? "L" : "") +
        (Kind == ComponentKind.Body && Occurrence.HasValue ? "\0" + Occurrence.Value.Number : "");
    internal long Stamp;
    internal string? SourceDigest;
    internal DateTime FileTime;
    internal bool IsItem => !Purchased && Section != SpecificationSection.Materials &&
        (Kind == ComponentKind.Part && !HasBodies || Kind == ComponentKind.Body);
    internal bool CanIges => Problem.Length == 0 && IsItem && Spec.Pipe;
    internal bool BaseDxf => Problem.Length == 0 && IsItem && Spec.Sheet && ThicknessIssue.Length==0 &&
        (Sheet && !FlangePart || Rectangle || ProfileKey!=null || Blank!=null);
    internal bool CanDxf => BaseDxf && (!NeedsPreparation || PrepareBlank);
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
        _ when RolledShell => "Обечайка",
        ComponentKind.Body => "Тело",
        _ when Sheet => "Листовая",
        _ => "Деталь"
    };
    internal string Status => ReportProblem ? Problem :
        Purchased ? PurchaseIssue : Section == SpecificationSection.Materials ? Warning : HasBodies ? "Несколько тел" :
        Warning.Length != 0 ? Warning :
        RolledShell ? RollDiameter is double d ? "Обечайка · внутренний Ø" + ProductMaterial.Mm(d) + " мм" : "Обечайка" :
        Flange!=null ? Flange.Description :
        NeedsPreparation && PrepareBlank ? PreparationNote :
        Rectangle ? "Пластина БЧ · прямоугольник проверен" :
        Spec.MeasuredSheet && ProfileKey!=null ? $"Плоская деталь · толщина по модели {ProductMaterial.Mm(ModelThickness!.Value)} мм" :
        ProfileKey != null ? "Контур тела · проверены обе стороны" :
        BeamIssue.Length!=0 ? BeamIssue :
        Beam!=null ? Spec.SectionName+" · "+Beam.Section :
        Spec.Sheet && !Sheet ? "Нет развёртки" :
        CanDxf && !Unfold ? "Авторазвёртка" : "";

    // The same file can occur with different configurations. Local parts and
    // solid bodies are scoped to their parent, even when their names match.
    // Material quantities are per occurrence. A shared caption does not imply
    // that two stock bodies have equal lengths, mass or volume.
    private string SourceKeyFor(string designation) =>
        string.Join("\0", Kind, FileName, EmbodimentKey, designation, Name, Standard, Section, Material, BodyName);
    internal string SourceKey => SourceKeyFor(Marking);

    // Only approved uncoded occurrences share a row across spelling variants.
    // Keep the original marking for inspection, display and the file name.
    private string GroupMarking => Kind == ComponentKind.Part && Occurrence?.UnchangedWithoutCode == true
        ? PartOccurrence.NumberKey(Marking) : Marking;

    // Equal planar contours can come from different thicknesses of the same
    // material. Include the measured stock before aggregating occurrences.
    internal string Key => SourceKeyFor(GroupMarking) + (CreatedByEasySteel ? "\0EasySteel" : "") + (Section == SpecificationSection.Materials
        ? FormattableString.Invariant($"\0{BodyId}\0{Amount.Kg:R}\0{Amount.M3:R}") +
            (Amount.Metres.HasValue ? FormattableString.Invariant($"\0{Amount.Metres:R}") : "")
        : Turned!=null ? "\0Turned\0" + Turned.Key :
            Seal!=null ? "\0Seal\0" + Seal.Key :
            CuttingTube!=null ? FormattableString.Invariant($"\0{CuttingTube.Material}\0{CuttingTube.LocalProfile}\0{TubeLengthMm:R}") :
            Beam!=null ? FormattableString.Invariant($"\0{Spec.StockKey}\0{Beam.Length:R}") :
            Spec.MeasuredSheet ? "\0" + Spec.StockKey : "");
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
    // Several solids can share one specification row. Preserve every native
    // ID before Add folds repeated names, so edits address the actual bodies.
    internal HashSet<int>? BodyIds;
    // A row is shared even across different subassemblies. Keep the local
    // insertion indices on the branch, before occurrence aggregation.
    internal HashSet<int>? PartIndices;
    internal readonly List<ComponentNode> Children = new();
    internal string Path => Parent == null ? Item.Description : Parent.Path + "  ›  " + Item.Description;

    // Bodies and local components have no independent file. The latter use
    // "owner|local name" as an internal key, never as a path passed to CAD.
    internal ComponentNode ModelOwner => Parent != null && (Item.Kind == ComponentKind.Body || Item.FileName.Contains("|"))
        ? Parent.ModelOwner : this;
    internal string OpenModelCaption => ModelOwner != this ? "Открыть исходную модель в КОМПАСе" :
        Item.Kind == ComponentKind.Part ? "Открыть деталь в КОМПАСе" :
        Item.Kind == ComponentKind.Assembly ? "Открыть подсборку в КОМПАСе" : "Перейти к сборке в КОМПАСе";
}

internal sealed partial class AssemblyComposition
{
    internal readonly SheetGeometryCache Flats = new();
    internal readonly ComponentInspections Inspections = new();
    private readonly Dictionary<string, ComponentRow> byKey = new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<ComponentRow> Rows = new();
    internal ComponentRow Product => Rows[0];
    // A standalone M3D is both the source document and a real position.
    // An A3D product is only the container for its component positions.
    internal bool StandalonePart => Rows.Count != 0 && Product.Kind == ComponentKind.Part;
    internal int PositionCount => StandalonePart ? Rows.Count : Math.Max(0, Rows.Count - 1);
    internal IEnumerable<ComponentRow> Positions => Rows.Skip(StandalonePart ? 0 : 1);
    internal int Excluded;
    internal int Reference;

    // Identical stock can occur as different local solids (e.g. several
    // pieces of insulation). Keep their previews distinct, but sum the stock.
    internal MaterialAmount MaterialTotal(ComponentRow selected)
    {
        double? kg = 0, m3 = 0, metres = 0;
        foreach (var row in Rows.Where(r => r.Section == SpecificationSection.Materials))
        {
            if (!row.SameSupply(selected)) continue;
            kg += row.Amount.Kg * row.Quantity;
            m3 += row.Amount.M3 * row.Quantity;
            metres += row.Amount.Metres * row.Quantity;
        }
        return new MaterialAmount(kg, m3, metres:metres);
    }

    internal ComponentNode Root { get; private set; } = null!;
    private readonly Dictionary<(ComponentNode?, ComponentRow), ComponentNode> nodes = new();
    internal IEnumerable<ComponentNode> UniqueComponents => nodes.Values.Where(n => n.Parent != null || StandalonePart)
        .GroupBy(n => n.Item).Select(group => group.First());

    internal ComponentNode Add(ComponentRow row, ComponentNode? parent = null)
    {
        int bodyId = row.BodyId;
        int slot = row.PartPath.Length == 0 ? -1 : row.PartPath[row.PartPath.Length - 1];
        int instances = row.Quantity;
        if (byKey.TryGetValue(row.Key, out var existing))
        {
            existing.Quantity += instances;
            if (row.Problem.Length > 0) existing.Problem = row.Problem;
            existing.MissingLink |= row.MissingLink;
            existing.AssemblyMachining |= row.AssemblyMachining;
            if (existing.StockIssue.Length==0) existing.StockIssue=row.StockIssue;
            existing.Unfold &= row.Unfold;
            existing.HasSheetChamfers |= row.HasSheetChamfers;
            existing.HasLouvers |= row.HasLouvers;
            if (existing.RollHoles!=row.RollHoles) existing.Problem="Вхождения не подтверждают отверстия обечайки. Обновите состав.";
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
            if (existing.GaugeIssue.Length==0 && row.ThicknessIssue.Length>0) existing.GaugeIssue=row.ThicknessIssue;
            existing.ObliqueTubeCut |= row.ObliqueTubeCut;
            if (existing.MissingTubeStock=="") existing.MissingTubeStock=row.MissingTubeStock;
            if (existing.TubeVolumeIssue=="") existing.TubeVolumeIssue=row.TubeVolumeIssue;
            if (existing.LengthIssue.Length==0) existing.LengthIssue=row.LengthIssue;
            if (row.Spec.Pipe && existing.CaptionIssue.Length==0) existing.CaptionIssue=row.CaptionIssue;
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
        if (row.Kind == ComponentKind.Body) (node.BodyIds ??= new HashSet<int>()).Add(bodyId);
        else if (parent != null && slot >= 0) (node.PartIndices ??= new HashSet<int>()).Add(slot);
        return node;
    }

    internal bool AllowsRebuild(ComponentNode node) =>
        !Complete.FromDisk && (node.Item.CanRebuild || node==Root && !StandalonePart &&
        Product.SourceChanged && Product.FileName.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase));

    internal void ExplainMissingLinks()
    {
        foreach (var owner in Rows.Where(r=>r.CanRebuild))
            owner.Problem="Ошибка в модели · "+owner.InvalidOperation+". Проверить → Перестроить сборку";
        foreach (var node in UniqueComponents)
        {
            if (node.Parent?.Item is { CanRebuild: true } owner &&
                node.Item.Kind==ComponentKind.Body && node.Item.Problem=="Ошибка в модели")
                node.Item.Problem="Ошибка родительской сборки "+owner.ExportMarking+" · "+owner.InvalidOperation+
                    ". Выгрузка приостановлена до перестроения";
        }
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
            if (node.Item.Problem=="Ошибка в модели" || node.Item.CanRebuild) node.Item.Problem+=hint;
            foreach (var child in node.Children)
                if (child.Item.Kind==ComponentKind.Body && child.Item.Problem=="Ошибка в модели")
                    child.Item.Problem="Ошибка родительской сборки или детали"+hint;
            return links;
        }
        Explain(Root);
    }

    internal void CheckCurrent(AssemblyComposition current)
    {
        if (IgnoringAssemblyChanges && !Complete.changes.Files.SetEquals(current.Complete.changes.Files))
            throw new AssemblySourceException("Изменился перечень файлов с несохранёнными правками. Обновите состав.");
        if (Complete!=this)
        {
            try { Complete.CheckCurrent(current); }
            catch { ForgetGeometry(); throw; }
            current=current.ExceptBranches(Omitted);
        }
        if (!current.Inspections.Clean) ForgetGeometry();
        if (Reference != current.Reference || Rows.Count != current.Rows.Count ||
            !Rows.All(row => current.byKey.TryGetValue(row.Key, out var other) &&
                row.Quantity == other.Quantity && row.Stamp == other.Stamp && row.FileTime == other.FileTime &&
                (row.SourceDigest == null || other.SourceDigest == null || row.SourceDigest == other.SourceDigest) &&
                row.BodyId == other.BodyId && row.Section == other.Section && row.ModelThickness == other.ModelThickness &&
                row.TubeFeatures == other.TubeFeatures && row.FeatureProblem == other.FeatureProblem &&
                row.ConfirmedProfile == other.ConfirmedProfile && row.CaptionIssue == other.CaptionIssue &&
                row.ObliqueTubeCut == other.ObliqueTubeCut && row.LengthIssue == other.LengthIssue && row.LengthSource==other.LengthSource &&
                row.AssemblyMachining == other.AssemblyMachining && row.StockIssue == other.StockIssue &&
                row.MissingTubeStock == other.MissingTubeStock && row.TubeVolumeIssue==other.TubeVolumeIssue &&
                row.BeamIssue==other.BeamIssue &&
                row.Beam?.Oblique==other.Beam?.Oblique &&
                row.RolledShell == other.RolledShell && row.RollDiameter == other.RollDiameter &&
                row.ExportMarking == other.ExportMarking && row.CanIges == other.CanIges &&
                row.NoDrawing == other.NoDrawing && row.Rectangle == other.Rectangle &&
                row.HasSheetChamfers == other.HasSheetChamfers && row.HasLouvers == other.HasLouvers && row.RollHoles == other.RollHoles &&
                row.HasBends == other.HasBends && row.ProfileKey == other.ProfileKey && row.FlatIssue == other.FlatIssue &&
                row.GaugeIssue==other.GaugeIssue && row.DensityIssue==other.DensityIssue &&
                row.BaseDxf == other.BaseDxf && row.Blank?.Key == other.Blank?.Key && row.Unfold == other.Unfold &&
                row.TubeLengthMm == other.TubeLengthMm && row.BarLengthMm == other.BarLengthMm &&
                row.SweptTube==other.SweptTube && row.TubeAreaMm2==other.TubeAreaMm2 &&
                (!row.Spec.Billet || row.Amount.Kg == other.Amount.Kg) &&
                row.Amount.SameDensity(other.Amount)))
        {
            ForgetGeometry();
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
    // Selected in the private M3D and checked against the occurrence's designation.
    // The index stored by the assembly may still point at the base embodiment.
    internal (int Index, bool LeftHanded)? VerifiedEmbodiment;
    internal bool? HasFolds => Preview?.Geometry.Any(c => c.Style == CuttingDxf.Fold);
    internal string StockSummary = "", StockDetails = "";
    internal PreviewMesh? Solid, Changes;
    internal string TubeComparison = "";
    internal readonly List<KompasAssembly.BendLocation> Bends = new();
    private BendRules.Report? bendReport;
    internal BendRules.Report BendReport(ComponentRow row) => bendReport ??= new BendRules.Report(row, this);
    internal string[] CheckBends(ComponentRow row) => BendReport(row).Messages;
    internal string PlateWarning = "";
    internal bool FromPreviewStore, SourceUnfolded;
    internal ExportOptions FlatOptions;
    internal ReviewIssue[] CheckSheet(ComponentRow row)
    {
        var issues = BendReport(row).Issues.Select(i => new ReviewIssue(i.Message,i.Level));
        if (Preview?.CutIssue is { Length: >0 } problem)
            issues=issues.Append(new ReviewIssue(problem,IssueLevel.Error));
        return PlateWarning.Length == 0 ? issues.ToArray() : issues.Append(new ReviewIssue(PlateWarning)).ToArray();
    }
    internal string Dimensions = "";
    internal readonly List<string> Files = new(), Errors = new(), Notes = new(), Warnings = new();
    internal string Summary => string.Join(" · ", Files.Select(Path.GetExtension)
        .Select(e => ExportFiles.Label(e) + " готов").Concat(Warnings).Concat(Errors));
    internal string Details => string.Join(Environment.NewLine, Files.Concat(Notes).Concat(Warnings).Concat(Errors));
}

internal static class ExportFiles
{
    // Body designations and free-form component properties can contain the
    // suffix as plain text. Keep unknown suffixes and execution numbers intact.
    private static readonly Regex DocumentCode = new(
        @"(?:\s+|(?<=\d))(?:Э?МД|Э?СБ|Э?МСЕ|Э?МС|ВО|ГЧ|МЧ|МЭ|ТЧ|ЭЧ|УЧ|СП|ВП|ПЗ|ТУ)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static string CleanMarking(string value)
    {
        if (!value.Contains("$|")) return value.Trim();
        // With EnablesAddSystemDelimersInMarking, IPart7 returns the base plus
        // three (visible separator, value) pairs. "$|" itself is never a space.
        var fields = value.Split(new[] { "$|" }, StringSplitOptions.None);
        if (fields.Length == 7)
        {
            string display = fields[0];
            for (int i = 2; i < fields.Length; i += 2)
                if (fields[i].Length != 0) display += fields[i-1] + fields[i];
            return display.Trim();
        }
        // Older and partial property strings can omit fields around the code.
        return Regex.Replace(value, @"(?:\s*\$\|)+\s*", " ").Trim();
    }
    internal static string WithoutCode(string marking) => DocumentCode.Replace(CleanMarking(marking), "").TrimEnd();

    internal static string Label(string extension) => extension switch
    {
        ".igs" => "IGES", ".frw" => "FRW", ".json" => "Версия",
        ".xlsx" => "Ведомость", ".pdf" => "PDF", _ => "DXF"
    };
    internal static string Stem(ComponentRow row,string? grade=null)
    {
        string name = row.IsItem ? string.Join(" _ ", new[]{row.Spec.Stock, grade ?? row.Spec.Grade, row.ExportMarking,
            row.DisplayName, row.Quantity + " шт"}.Where(s=>!string.IsNullOrWhiteSpace(s))) :
            (row.ExportMarking + " " + row.DisplayName).Trim();
        if (name.Length == 0 && row.FileName.Length > 0) name = Path.GetFileNameWithoutExtension(row.FileName);
        return SafeName(name);
    }

    private static readonly char[] InvalidNameChars=Path.GetInvalidFileNameChars();
    internal static string SafeName(string name)
    {
        if (name.IndexOfAny(InvalidNameChars)>=0)
        {
            var safe=name.ToCharArray();
            for (int i=0;i<safe.Length;i++)
                if (Array.IndexOf(InvalidNameChars,safe[i])>=0) safe[i]='_';
            name=new string(safe);
        }
        name=name.Trim().TrimEnd('.', ' ');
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
        for (int i = 1; File.Exists(path + ".igs") || File.Exists(path + ".dxf") || File.Exists(path + ".frw"); i++)
            path = stem + " (" + i + ")";
        return path;
    }

    // Never hand a user file to a converter. Publish only a completed file,
    // with an atomic no-replace move even if another export won the race.
    internal static void Write(ExportResult result, string path, Action<string> convert, Action? beforePublish = null)
    {
        string ext = Path.GetExtension(path);
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ext);
        try
        {
            convert(temp);
            if (ext == ".igs") CheckIges(temp);
            if (new FileInfo(temp).Length == 0) throw new InvalidDataException("Получен пустой файл.");
            beforePublish?.Invoke();
            File.Move(temp, path);
            result.Files.Add(path);
        }
        catch (Exception error) when (error is not (OperationCanceledException or AssemblySourceException))
        {
            result.Errors.Add(Label(ext) + " — " + error.Message);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) { result.Errors.Add("Временный файл — " + ex.Message); }
        }
    }

    // Verify the uncompressed, ordered records emitted by the KOMPAS solid
    // converter. Every pair of directory records owns one range of parameters.
    internal static void CheckIges(string path)
    {
        // Column offsets are bytes. Comments can use a different code page.
        using var reader = new StreamReader(path, System.Text.Encoding.ASCII, false);
        const string sections = "SGDPT";
        var counts = new int[sections.Length];
        var ends = new List<int>();
        int index = -1, type = 0, owner = 0, last = 0;
        bool surface = false;
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length != 80) break;
            int next = sections.IndexOf(line[72]);
            if (next < 0 || next < index || next > index + 1) break;
            index = next;
            int number = ++counts[index];
            if (Positive(line, 73, 7) != number) break;
            if (line[72] == 'D')
            {
                if ((number & 1) != 0)
                {
                    type = Positive(line, 0, 8);
                    if (type == 0 || Positive(line, 8, 8) != last + 1) break;
                    surface |= type is 108 or 114 or 118 or 120 or 122 or 128 or 140 or 143 or 144
                        or 186 or 190 or 192 or 194 or 196 or 198 or 510;
                }
                else
                {
                    int count = Positive(line, 24, 8);
                    if (Positive(line, 0, 8) != type || count == 0 || count > 9999999 - last) break;
                    last += count;
                    ends.Add(last);
                }
            }
            else if (line[72] == 'P')
            {
                if ((counts[2] & 1) != 0 || owner >= ends.Count ||
                    Positive(line, 64, 8) != owner * 2 + 1) break;
                if (number == ends[owner]) owner++;
            }
            else if (line[72] == 'T')
            {
                if (!surface || number != 1 || !reader.EndOfStream || owner != ends.Count) break;
                for (int i = 0; i < 4; i++)
                    if (line[8 * i] != sections[i] || Positive(line, 8 * i + 1, 7) != counts[i])
                        throw new InvalidDataException("В IGES расходятся размеры разделов.");
                return;
            }
        }
        throw new InvalidDataException("Конвертер не сформировал полный файл IGES с поверхностями.");

        static int Positive(string row, int start, int width)
        {
            int end = start + width, value = 0;
            while (start < end && row[start] == ' ') start++;
            for (; start < end; start++)
            {
                int digit = row[start] - '0';
                if (digit < 0 || digit > 9) return 0;
                value = value * 10 + digit;
            }
            return value;
        }
    }
}
