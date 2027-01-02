using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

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

    internal bool SameVolume(MaterialAmount other) => M3 is double a && other.M3 is double b &&
        Math.Abs(a-b) <= Math.Max(1e-13, Math.Max(a,b)*1e-9);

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
    internal bool ReportProblem => Problem.Length!=0 && (MissingLink ||
        !ChildModelProblem && !Purchased && Section!=SpecificationSection.Materials);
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
    internal (int Index,double Length)? TubeBlank;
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
        Section != SpecificationSection.Materials ? count.ToString() :
        MissingLink ? "н/д" : Amount.Format(count, Measure(volume));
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
    internal const string InvalidModel = "Ошибка в модели";
    internal string InvalidOperation = "";
    internal int ModelErrorCode;
    internal bool CheckedAssemblyBody, ChildModelProblem;
    internal bool HasBodyEvidence => CheckedAssemblyBody && Kind==ComponentKind.Body && IsItem &&
        !MissingLink && !PartiallyLoaded && BodyId>0 && Amount.M3.HasValue &&
        FileName.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase);
    internal bool UsesCheckedBody => HasBodyEvidence && Problem=="";
    // A parametric sheet can have different inputs in two occurrences of
    // the same file and execution. One cut must describe every counted item.
    internal bool HasSheetVolume => Kind==ComponentKind.Part && Sheet && !FromSolid &&
        Occurrence.HasValue && !HasBodies && !Preform && !RolledShell &&
        Amount.M3 is >0 and <double.PositiveInfinity;
    internal bool SameSheetVolume(ComponentRow other) =>
        HasSheetVolume==other.HasSheetVolume &&
        (!HasSheetVolume || FlatParameters.SameVolume(Amount.M3,other.Amount.M3));
    // Display only. A fault in a descendant cannot enable a rebuild on
    // this row or change the source used for export.
    internal (string Source,string Reason,bool Part)? ModelHint;

    // IFeature7.ObjectError follows ErrorType3d. Do not infer a cause from
    // the name of an operation, its position or a session-wide COM error.
    internal static string? ErrorMeaning(int code) => code switch
    {
        123 => "Пересечение объектов",
        130 => "Неверная топология",
        134 => "Сегмент нулевой длины",
        135 => "Нет исходной операции",
        145 => "Потеряна опора",
        146 => "Не все сгибы обработаны",
        185 => "Объект не найден",
        189 => "Неверное значение переменной",
        190 => "Фаска не построена",
        192 => "Конфликт сопряжений",
        202 => "Скругление грани не построено",
        304 => "Разрыв контура",
        305 => "Наложение сегментов",
        307 => "Листовое тело не построено",
        308 => "Недопустимое ребро сгиба",
        309 => "Неверное положение инструмента",
        505 => "Совпали точки",
        _ => null
    };

    internal static string OperationProblem(string name,int code,bool part)
    {
        string action=part ? "Перестройте деталь в КОМПАСе" : "Перестройте сборку в КОМПАСе";
        string reason=code==0 ? "" : ErrorMeaning(code) is { } text ? $"{text} (код КОМПАСа {code})" : $"Код ошибки КОМПАСа {code}";
        if (name.Length!=0)
            return (code==0 ? "" : reason+". ")+"Проверьте операцию «"+name+"» в КОМПАСе";
        return (code!=0 ? reason : "КОМПАС не указал операцию")+". "+action;
    }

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
    // A solid's shape is known before aggregation. A cross-file conflict
    // belongs to the inspected composition, never to a cached occurrence.
    internal const string DifferentGeometry = "Одинаковое обозначение, разная геометрия. Выгрузка и раскрой остановлены. " +
        "Задайте разные обозначения в модели и обновите состав";
    internal string BodyShape = "", BodyConflict = "", ReviewConflict = "";
    internal string GeometryConflict => BodyConflict.Length!=0 ? BodyConflict : ReviewConflict;
    internal void RequireExportableGeometry()
    {
        if (GeometryConflict.Length!=0) throw new UserInputException(GeometryConflict);
    }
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
    // A bent sheet can represent a tube with coincident faces along its seam.
    internal bool NeedsIgesTopology => Kind == ComponentKind.Part && Sheet && HasBends && Spec.Pipe;
    internal bool CheckTubeBlank => NeedsIgesTopology && Spec.ProfileSection.HasValue;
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
        copy.ReviewConflict="";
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
    internal string Key => SourceKeyFor(GroupMarking) + (CreatedByEasySteel ? "\0EasySteel" : "") +
        (Kind==ComponentKind.Body && IsItem
            ? FormattableString.Invariant($"\0{TubeLengthMm:R}\0{BarLengthMm:R}\0{BodyShape}") : "") +
        (Section == SpecificationSection.Materials
        ? FormattableString.Invariant($"\0{BodyId}\0{Amount.Kg:R}\0{Amount.M3:R}") +
            (Amount.Metres.HasValue ? FormattableString.Invariant($"\0{Amount.Metres:R}") : "")
        : Turned!=null ? "\0Turned\0" + Turned.Key :
            Seal!=null ? "\0Seal\0" + Seal.Key :
            CuttingTube!=null ? FormattableString.Invariant($"\0{CuttingTube.Material}\0{CuttingTube.LocalProfile}\0{TubeLengthMm:R}") :
            Beam!=null ? FormattableString.Invariant($"\0{Spec.StockKey}\0{Beam.Length:R}") :
            Spec.MeasuredSheet ? "\0" + Spec.StockKey : "") +
        // Keep the count requiring link recovery separate even for the same file.
        (MissingLink && (Purchased || Section==SpecificationSection.Materials) ? "\0MissingSupply" : "");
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
            if (row.MissingLink) return default;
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
            if (row.Problem.Length>0 && (row.Problem!=ComponentRow.InvalidModel || existing.ModelHint==null))
            {
                existing.Problem=row.Problem;
                existing.ModelHint=row.ModelHint;
            }
            if (row.Problem==ComponentRow.InvalidModel && existing.InvalidOperation.Length==0)
            {
                existing.InvalidOperation=row.InvalidOperation;
                if (row.ModelErrorCode!=0) existing.ModelErrorCode=row.ModelErrorCode;
            }
            if (existing.CheckedAssemblyBody)
                existing.CheckedAssemblyBody=row.CheckedAssemblyBody && existing.Amount.SameVolume(row.Amount);
            if (existing.Problem.Length==0 && !existing.SameSheetVolume(row))
                existing.Problem="Разный объём листовых деталей с одним обозначением. Проверьте переменные вхождений.";
            existing.MissingLink |= row.MissingLink;
            existing.PartiallyLoaded |= row.PartiallyLoaded;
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

    // Visit reads bodies before child components. Only the complete tree
    // can distinguish an unrelated child error from an unverified owner.
    internal void ExplainMissingLinks()
    {
        var invalid=new HashSet<ComponentRow>(Rows.Where(r=>r.Problem==ComponentRow.InvalidModel));
        var missing=Rows.Where(r=>r.MissingLink).ToArray();
        if (invalid.Count==0 && missing.Length==0) return;
        foreach (var item in missing)
        {
            string name=item.FileName.Split('\\','/').Last();
            item.Problem=name.Length==0 ? "Нет файла модели" : "Потеряна связь с "+name;
        }

        static string Title(ComponentRow row) => row.Marking.Length!=0 ? row.Marking :
            row.ExportMarking.Length!=0 ? row.ExportMarking : row.DisplayName.Length!=0 ? row.DisplayName : row.TypeName;

        var checkedBodies=new HashSet<ComponentRow>();
        (string[] Links,ComponentRow? Fault,bool Incomplete) Explain(ComponentNode node)
        {
            var item=node.Item;
            if (item.MissingLink) return (new[]{Title(item)},null,true);
            var children=node.Children.Where(c=>c.Item.Kind!=ComponentKind.Body).Select(Explain).ToArray();
            bool incomplete=item.PartiallyLoaded || children.Any(c=>c.Incomplete);
            var links=children.SelectMany(c=>c.Links).Distinct().ToArray();
            string linkHint=links.Length==0 ? "" : "Проверьте связи · "+string.Join(", ",links.Take(3));
            ComponentRow? source=null;
            string reason="";
            if (invalid.Contains(item))
            {
                // Prefer a named operation in the current document. Otherwise
                // follow only failed components of this branch, never a sibling
                // or an otherwise valid assembly with a warning.
                source=item.InvalidOperation.Length!=0 || item.ModelErrorCode!=0 ? item :
                    children.Select(c=>c.Fault).FirstOrDefault(r=>r!=null && r.InvalidOperation.Length!=0) ??
                    children.Select(c=>c.Fault).FirstOrDefault(r=>r!=null) ?? item;
                bool part=source.Kind==ComponentKind.Part;
                reason=source.InvalidOperation.Length!=0 ? source.InvalidOperation :
                    source.ModelErrorCode!=0 ? ComponentRow.ErrorMeaning(source.ModelErrorCode) ?? $"Код КОМПАСа {source.ModelErrorCode}" :
                    links.Length!=0 ? "Проверьте связи" : part ? "Перестройте деталь" : "Перестройте сборку";
                string problem=ComponentRow.OperationProblem(source.InvalidOperation,source.ModelErrorCode,part);
                if (item.CanRebuild && !FromDisk)
                    problem=(source.ModelErrorCode==0 ? source.InvalidOperation : problem)+". Проверить → Перестроить сборку";
                if (source!=item) problem=(part ? "Деталь " : "Сборка ")+Title(source)+" · "+problem;
                if (linkHint.Length!=0) problem=source.InvalidOperation.Length==0 && source.ModelErrorCode==0 ?
                    linkHint : problem+". "+linkHint;
                item.Problem=problem;
                item.ModelHint=(source==item ? "" : Title(source),reason,part);
            }
            bool separate=!incomplete && source!=null && source!=item &&
                item.Kind is ComponentKind.Product or ComponentKind.Assembly &&
                (source.InvalidOperation.Length!=0 || source.ModelErrorCode!=0) &&
                source.FileName.Length!=0 && !string.Equals(source.FileName,item.FileName,StringComparison.OrdinalIgnoreCase);
            bool blocked=false;
            foreach (var child in node.Children)
            {
                var body=child.Item;
                if (body.Kind!=ComponentKind.Body || !invalid.Contains(body) || body.MissingLink) continue;
                if (separate && body.HasBodyEvidence &&
                    body.FileName.Equals(item.FileName,StringComparison.OrdinalIgnoreCase))
                {
                    checkedBodies.Add(body);
                    continue;
                }
                body.CheckedAssemblyBody=false;
                blocked=true;
                if (source!=null)
                {
                    string kind=item.Kind==ComponentKind.Part ? "детали" : "сборки";
                    body.Problem=$"Ошибка родительской {kind} {Title(item)}. "+item.Problem;
                    body.ModelHint=(Title(source),reason,source.Kind==ComponentKind.Part);
                }
                else if (linkHint.Length!=0)
                    body.Problem="Ошибка родительской сборки или детали. "+linkHint;
            }
            // Do not count the child's own error again on every ancestor.
            if (separate && !blocked) item.ChildModelProblem=true;
            return (links,source,incomplete);
        }
        Explain(Root);
        foreach (var body in checkedBodies)
            if (body.CheckedAssemblyBody) body.Problem="";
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
                row.BodyId == other.BodyId && row.UsesCheckedBody == other.UsesCheckedBody &&
                (!row.UsesCheckedBody || row.Amount.SameVolume(other.Amount)) &&
                row.SameSheetVolume(other) &&
                row.Section == other.Section && row.ModelThickness == other.ModelThickness &&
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
                row.TubeLengthMm == other.TubeLengthMm && row.TubeBlank == other.TubeBlank &&
                row.BarLengthMm == other.BarLengthMm &&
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

internal sealed class ExportRecovery
{
    internal readonly string FileName;
    internal readonly string? Backup;
    internal readonly string Reason;
    internal string Format => ExportFiles.Label(Path.GetExtension(FileName));
    internal string Location => Backup ?? FileName;

    internal ExportRecovery(string path,string? backup,Exception error)
    {
        FileName=path;
        Backup=backup;
        string action=backup==null ? "убрать новый" : "вернуть прежний";
        Reason=error is UserInputException ? error.Message :
            (error.GetBaseException().HResult & 65535) is 32 or 33 or 1175
                ? $"Файл занят. Не удалось {action} {Format}."
                : $"Не удалось {action} {Format}. Проверьте доступ к папке.";
    }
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
    // Filled only during a staged publication. Keys are private output paths.
    internal Dictionary<string,byte[]>? Staged;
    internal readonly List<string> SkippedCards=new();
    internal readonly List<ExportRecovery> Recovery=new();
    internal void RequireRecovery(string path,string? backup,Exception error)
    {
        if (backup!=null && !File.Exists(backup))
        {
            backup=null;
            error=new UserInputException("Не удалось найти резервную копию. Проверьте папку.");
        }
        var issue=new ExportRecovery(path,backup,error);
        Recovery.Add(issue);
        // Keep paths in the local log and the recovery view, out of the issue column.
        Errors.Add(issue.Reason);
        Notes.Add("Файл выгрузки\r\n"+path+(backup==null ? "" : "\r\nРезервная копия\r\n"+backup));
    }

    internal string Summary => string.Join(" · ", Files.Select(Path.GetExtension)
        .Select(e => ExportFiles.Label(e) + " готов").Concat(Warnings).Concat(Errors));
    internal string Details => string.Join(Environment.NewLine, SkippedCards.Concat(Files).Concat(Notes).Concat(Warnings).Concat(Errors));
}

internal static class ExportFiles
{
    internal static byte[] Digest(string path,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        return Digest(stream,token);
    }

    internal static byte[] Digest(Stream stream,CancellationToken token)
    {
        using var hash=SHA256.Create();
        var buffer=new byte[(int)Math.Min(65536,Math.Max(1,stream.Length))];
        int n;
        while ((n=stream.Read(buffer,0,buffer.Length))!=0)
        {
            token.ThrowIfCancellationRequested();
            hash.TransformBlock(buffer,0,n,null,0);
        }
        hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
        return hash.Hash!;
    }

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
        if (!row.IsItem) return ProductName(row);
        return SafeName(string.Join(" _ ", new[]{row.Spec.Stock, grade ?? row.Spec.Grade, row.ExportMarking,
            row.DisplayName, row.Quantity + " шт"}.Where(s=>!string.IsNullOrWhiteSpace(s))));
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
        return IsDeviceName(name) ? "_" + name : name;
    }

    internal static bool IsDeviceName(string name)
    {
        string device=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return device is "CON" or "PRN" or "AUX" or "NUL" ||
            device.Length==4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && char.IsDigit(device[3]);
    }

    internal static string ProductName(ComponentRow product)
    {
        string name=(product.ExportMarking+" "+product.DisplayName).Trim();
        if(name.Length==0 && product.FileName.Length>0) name=Path.GetFileNameWithoutExtension(product.FileName);
        return SafeName(name);
    }

    internal static string ProductFolder(string parent, ComponentRow product)
    {
        string name = ProductName(product);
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

    internal static void RequireContent(string path,byte[] expected,CancellationToken token=default)
    {
        if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 ||
            !Digest(path,token).SequenceEqual(expected))
            throw new IOException("Файл изменён во время выгрузки. Проверьте его перед повтором.");
    }

    internal static void Discard(ExportResult result,string file,byte[]? expected)
    {
        try
        {
            if (expected!=null) RequireContent(file,expected);
            File.Delete(file);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { result.RequireRecovery(file,null,ex); }
    }

    // Never hand a user file to a converter. Publish only a completed file,
    // with an atomic no-replace move even if another export won the race.
    internal static void Write(ExportResult result, string path, Action<string> convert, Action? beforePublish = null,
        bool requireSolid = false)
    {
        string ext = Path.GetExtension(path);
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ext);
        bool moved=false;
        byte[]? original=null;
        try
        {
            convert(temp);
            if (ext == ".igs") IgesFile.Prepare(temp, requireSolid);
            if (new FileInfo(temp).Length == 0) throw new InvalidDataException("Получен пустой файл.");
            if (result.Staged!=null || beforePublish!=null) original=Digest(temp);
            if (beforePublish!=null)
            {
                beforePublish();
                RequireContent(temp,original!);
            }
            File.Move(temp, path);
            moved=true;
            if (result.Staged!=null) result.Staged[path]=original!;
            result.Files.Add(path);
        }
        catch (Exception error) when (error is not (OperationCanceledException or AssemblySourceException))
        {
            result.Errors.Add(Label(ext) + " — " + error.Message);
        }
        finally
        {
            if (!moved) Discard(result,temp,original);
        }
    }

    internal static void CheckIges(string path) => IgesFile.Check(path);
}
