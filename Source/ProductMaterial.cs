using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal sealed class ProductMaterial
{
    private static readonly Regex Prefix = new(@"^(Лист|Труба|Двутавр|Уголок|Швеллер|Круг|Пруток\s+круглый)(?!\p{L})", RegexOptions.IgnoreCase);
    private static readonly Regex BilletPrefix = new(@"^изделие(?:\s*[-‐‑–—]\s*|\s+)заготовка\b", RegexOptions.IgnoreCase);
    internal static bool BilletField(string name) => BilletPrefix.Match(name) is { Success:true } m && m.Length==name.Length;
    internal static string BilletMaterial(string description) =>
        BilletPrefix.IsMatch(description) ? description : ("Изделие-заготовка "+description).Trim();
    private static readonly Regex Size = new(
        @"(?<![\p{L}\d.,])\d+(?:[.,]\d+)?(?:\s*[хx×*]\s*\d+(?:[.,]\d+)?){0,2}(?![\p{L}\d])",
        RegexOptions.IgnoreCase);
    private const string StandardName = @"\b(?:ГОСТ|ТУ|ОСТ|DIN|EN)\b";
    private static readonly Regex Standard = new(@"\s*" + StandardName + @".*$", RegexOptions.IgnoreCase);
    private static readonly Regex StockFraction = new(
        @"(" + StandardName + @"\s+(?:Р\s+)?[\d.]+(?:[-–]\d+)+)\s*/\s*(?=[\p{L}\d])", RegexOptions.IgnoreCase);
    private static readonly Regex PlainFraction = new(
        @"\bГОСТ\s+(?:Р\s+)?[\d.]+[-–]\d+\s+(.+)$",RegexOptions.IgnoreCase);
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    // A material like МБС-1 has no stock section. Its digits are part of
    // the designation, never a source for sheet thickness or dimensions.
    private static readonly Regex Section = new(
        @"^(?:ПК\s*[-–—]|Круг|Пруток|Профиль|Швеллер|Уголок|Балка|Двутавр|Квадрат|Шестигранник|Проволока|Полоса|Лента|Шнур|Трубка|Шланг|Канат|Трос|Рельс|Арматура)(?!\p{L})",
        RegexOptions.IgnoreCase);
    internal bool FlatCandidate { get; }
    internal bool MeasuredSheet { get; }
    internal bool Billet { get; }
    internal bool CheckBody => Sheet || BarStock || RoundBar || FlatCandidate;
    internal BlankKind SectionKind { get; }
    internal bool Structural => SectionKind!=BlankKind.Unknown;
    internal bool BarStock => Pipe || Structural;
    internal string SectionName => SectionKind switch
    {
        BlankKind.Angle=>"Уголок",
        BlankKind.Channel=>"Швеллер",
        _=>"Двутавр"
    };
    internal bool Sheet { get; }
    internal bool Pipe { get; }
    internal bool RoundPipe { get; }
    internal bool RoundBar { get; }
    internal double? SectionAreaMm2 { get; }
    internal double? OuterDiameter { get; }
    internal double? WallThickness { get; }
    internal (double Width,double Height)? ProfileSection { get; }
    internal string Stock { get; } = "";
    internal string Grade { get; } = "";
    internal double? Thickness { get; }
    internal (double Width, double Length)? SheetSize { get; }
    internal string StockKey { get; } = "";
    internal string? LegacySheetKey { get; }
    internal string? SheetMaterial { get; }
    internal string ShortName => (Stock + " " + Grade).Trim();
    internal static string Mm(double value) => value.ToString("0.###", Ru);
    // Keep displayed dimensions and pipe length checks consistent at decimal midpoints.
    internal static double RoundDimension(double mm) =>
        (double)Math.Round((decimal)mm, 1, MidpointRounding.AwayFromZero);
    internal static string Dimension(double mm) => RoundDimension(mm).ToString("0.0", Ru);

    // For a straight, axis-aligned part without a profile property, identify
    // the two transverse dimensions. A short sleeve may be wider than it is long.
    internal string AxialLength(double x, double y, double z, bool turned = false) =>
        AxialMillimeters(x,y,z,turned) is double value ? Dimension(value) : "";

    internal double? AxialMillimeters(double x, double y, double z, bool turned = false)
    {
        if (RoundBar && OuterDiameter is double diameter)
            return RoundLength(x,y,z,diameter,true);
        if (!Pipe || !Stock.Contains("х")) return null;
        var size = Stock.Substring("Труба ".Length).Split('х');
        if (!double.TryParse(size[0], NumberStyles.AllowDecimalPoint, Ru, out double a) ||
            !double.TryParse(size.Length == 2 ? size[0] : size[1], NumberStyles.AllowDecimalPoint, Ru, out double b))
            return null;
        if (RoundPipe) return RoundLength(x,y,z,a,turned);
        bool Fits(double u, double v) => Math.Abs(u - a) < .001 && Math.Abs(v - b) < .001;
        var extents = new[] { x, y, z };
        for (int i = 0; i < 3; i++)
        {
            double u = extents[(i + 1) % 3], v = extents[(i + 2) % 3];
            if (extents[i] > 0 && (Fits(u, v) || Fits(v, u))) return extents[i];
        }
        return null;
    }

    // A short sleeve can be wider than it is long. A turned shaft can be
    // smaller than the nominal stock along its entire length.
    private static double? RoundLength(double x,double y,double z,double diameter,bool turned)
    {
        var extents = new[] { x,y,z };
        for (int i=0; i<3; i++)
        {
            double u=extents[(i+1)%3], v=extents[(i+2)%3];
            if (!(extents[i]>0 && u>0 && v>0)) continue;
            if (Math.Abs(u-diameter)<.001 && Math.Abs(v-diameter)<.001 ||
                turned && u<diameter && Math.Abs(u-v)<.001 && Math.Abs(extents[i]-u)>=.001)
                return extents[i];
        }
        return null;
    }

    private ProductMaterial(string raw,double depth,bool bent)
    {
        string token=Regex.Replace(raw.Replace("$d"," ").Replace("$","").Replace(';',' '),@"\s+"," ").Trim();
        string shortName=Standard.Replace(token,"").Trim();
        Grade=shortName.Length>0 ? shortName : token;
        MeasuredSheet=Sheet=true;
        if (bent) Stock="Лист "+Mm(depth);
        Thickness=depth;
        StockKey="КОНТУР|"+token.ToUpperInvariant()+"|"+depth.ToString("R",CultureInfo.InvariantCulture);
    }

    internal ProductMaterial Measured(string material,double depth,bool bent=false)
    {
        if (!FlatCandidate || !(depth>0 && depth<double.PositiveInfinity))
            throw new UserInputException("Не подтверждён материал плоской детали.");
        return new ProductMaterial(material,depth,bent);
    }

    // An occurrence may store the stock fraction as plain text even when its
    // M3D uses $d...;...$. Keep the original property for version and source checks.
    internal static string UnpackFraction(string material)
    {
        string text = material.Replace("$d", " ").Replace("$b", " ").Replace("$", "");
        // Only a slash after the stock standard is a separator. A grade may
        // itself contain a slash (e.g. AISI 304/304L).
        return text.Contains("/") && !text.Contains(";") && Prefix.IsMatch(text)
            ? StockFraction.Replace(text, "$1;", 1) : text;
    }

    internal bool MatchesSection(BeamStock beam)
    {
        if (!Structural) return beam.Kind==BlankKind.Beam;
        if (beam.Kind!=SectionKind) return false;
        if (SectionKind==BlankKind.Beam) return true;
        var code=Stock.Substring(SectionName.Length).Trim();
        static bool Same(double a,double b) => Math.Abs(a-b)<.001;
        if (SectionKind==BlankKind.Channel)
        {
            // A parallel-flange channel number gives the height in cm.
            var number=Regex.Match(code,@"^(\d+(?:[,.]\d+)?)\s*П$",RegexOptions.IgnoreCase);
            return number.Success && double.TryParse(number.Groups[1].Value.Replace('.',','),
                NumberStyles.AllowDecimalPoint,Ru,out double cm) && Same(10*cm,beam.Height);
        }
        var fields=Regex.Split(code,@"\s*[хx×*]\s*",RegexOptions.IgnoreCase);
        if (fields.Length is not (2 or 3)) return false;
        var size=new double[fields.Length];
        for (int i=0;i<fields.Length;i++)
            if (!double.TryParse(fields[i].Replace('.',','),NumberStyles.AllowDecimalPoint,Ru,out size[i])) return false;
        double b=fields.Length==2 ? size[0] : size[1];
        return Same(Math.Max(size[0],b),beam.Height) && Same(Math.Min(size[0],b),beam.Width) &&
            Same(size[size.Length-1],beam.Web);
    }

    internal ProductMaterial(string material, BeamStock beam)
    {
        var original=new ProductMaterial(material);
        string raw=Regex.Replace(UnpackFraction(material),@"\s+"," ").Trim();
        SectionKind=beam.Kind;
        Stock=original.Structural && original.Stock!=SectionName ? original.Stock : SectionName+" "+beam.Section;
        Grade=original.Structural ? original.Grade : Standard.Replace(raw,"").Trim();
        SectionAreaMm2=beam.Area;
        StockKey=SectionName.ToUpperInvariant()+"|"+beam.Key+"|"+raw.ToUpperInvariant();
    }

    // Square hollow sections from the steel catalogue use a single hyphenated
    // designation. Only normalize an unambiguous section, grade and standard.
    private static readonly Regex SquareProfile=new(
        @"^ПК\s*[-–—]\s*(?<side>\d+(?:[.,]\d+)?)\s*[хx×*]\s*\k<side>\s*[хx×*]\s*(?<t>\d+(?:[.,]\d+)?)" +
        @"\s*[-–—]\s*(?<grade>[\p{L}\d]+)\s*[-–—]\s*(?<std>ГОСТ\s+30245[-–]\d{2,4})$",
        RegexOptions.IgnoreCase);

    internal ProductMaterial(string material)
    {
        // KOMPAS stores a fraction as $d<stock and standard>;<grade and standard>$.
        // In plain material designations the grade can precede the dimensions.
        string raw = Regex.Replace(UnpackFraction(material), @"\s+", " ").Trim();
        // A purchased/previously made blank can itself be named "Лист…" or
        // "Труба…". Its caption must never trigger contour recognition.
        if (BilletPrefix.IsMatch(raw))
        {
            Billet=true;
            return;
        }
        if (raw.StartsWith("ПК",StringComparison.OrdinalIgnoreCase) && SquareProfile.Match(raw) is { Success:true } square)
        {
            var side=square.Groups["side"].Value;
            var t=square.Groups["t"].Value;
            if (!decimal.TryParse(side.Replace('.',','),NumberStyles.AllowDecimalPoint,Ru,out var width) ||
                !decimal.TryParse(t.Replace('.',','),NumberStyles.AllowDecimalPoint,Ru,out var wall) ||
                wall<=0 || width/2<=wall) return;
            raw=$"Труба {side}х{side}х{t} {square.Groups["std"].Value};{square.Groups["grade"].Value}";
        }
        var prefix = Prefix.Match(raw);
        if (!prefix.Success)
        {
            FlatCandidate = raw.Length>0 && !Section.IsMatch(raw);
            return;
        }
        Sheet = prefix.Value.Equals("Лист", StringComparison.OrdinalIgnoreCase);
        Pipe = prefix.Value.Equals("Труба", StringComparison.OrdinalIgnoreCase);
        SectionKind=prefix.Value.ToUpperInvariant() switch
        {
            "ДВУТАВР"=>BlankKind.Beam,
            "УГОЛОК"=>BlankKind.Angle,
            "ШВЕЛЛЕР"=>BlankKind.Channel,
            _=>BlankKind.Unknown
        };
        RoundBar = !Sheet && !Pipe && !Structural;
        string body = raw.Substring(prefix.Length).Trim();
        string[] parts = body.Split(';');
        string first = Standard.Replace(parts[0], "").Trim();
        if (Structural)
        {
            Stock=(SectionName+" "+first).Trim();
            Grade=parts.Length>1 ? Standard.Replace(parts[1],"").Trim() : "";
            StockKey=raw.ToUpperInvariant();
            return;
        }
        if (RoundBar)
        {
            Stock = "Круг";
            var match = Regex.Match(first, @"^[Ø⌀Фф]?\s*(\d+(?:[.,]\d+)?)(?![\d.,])");
            if (match.Success && double.TryParse(match.Groups[1].Value.Replace('.',','),NumberStyles.AllowDecimalPoint,
                Ru,out double diameter) && diameter>0 && diameter<double.PositiveInfinity)
            {
                OuterDiameter=diameter;
                SectionAreaMm2=Math.PI*diameter*diameter/4;
                Stock+=" "+Mm(diameter);
            }
            Grade=parts.Length>1 ? Standard.Replace(parts[1],"").Trim() : first.Substring(match.Length).Trim();
            return;
        }
        var matches = Size.Matches(first).Cast<Match>().ToList();
        var size = matches.FirstOrDefault(m => Regex.IsMatch(m.Value, "[хХxX×*]"))
            ?? (Sheet ? matches.FirstOrDefault() : null);
        Stock = Sheet ? "Лист" : "Труба";
        string profile="";
        if (size != null)
        {
            var dimensions = Regex.Split(size.Value, @"\s*[хХxX×*]\s*")
                .Select(x => x.Replace('.', ',')).ToArray();
            if (Sheet)
            {
                if (double.TryParse(dimensions[0], NumberStyles.AllowDecimalPoint, Ru, out double t) && t > 0)
                    Thickness = t;
                if (dimensions.Length == 3 &&
                    double.TryParse(dimensions[1], NumberStyles.AllowDecimalPoint, Ru, out double w) &&
                    double.TryParse(dimensions[2], NumberStyles.AllowDecimalPoint, Ru, out double l) &&
                    w > 0 && l > 0 && !double.IsInfinity(w+l))
                    SheetSize = (Math.Min(w,l),Math.Max(w,l));
                Stock += " " + dimensions[0];
            }
            else
            {
                // A tube can be specified as diameter × wall × stock length.
                // A profile's third value is its wall.
                bool Read(int i, out double value) =>
                    double.TryParse(dimensions[i], NumberStyles.AllowDecimalPoint, Ru, out value);
                bool hasDiameter=Read(0,out double diameter), hasWall=Read(1,out double wall);
                RoundPipe = hasDiameter && hasWall &&
                    wall > 0 && diameter > 2 * wall &&
                    (dimensions.Length == 2 || dimensions.Length == 3 && Read(2, out double length) && length > diameter);
                if (RoundPipe)
                {
                    (OuterDiameter,WallThickness)=(diameter,wall);
                    SectionAreaMm2=Math.PI*wall*(diameter-wall);
                }
                else if (dimensions.Length==3 && hasDiameter && hasWall && Read(2,out double tWall) &&
                    tWall>0 && Math.Min(diameter,wall)>2*tWall)
                {
                    // Nominal rectangular hollow section before corner radii.
                    SectionAreaMm2=2*tWall*(diameter+wall-2*tWall);
                    ProfileSection=(diameter,wall);
                    WallThickness=tWall;
                }
                if (RoundPipe && dimensions.Length == 3)
                {
                    dimensions = dimensions.Take(2).ToArray();
                    first = first.Substring(0, size.Index + size.Length) + Regex.Replace(
                        first.Substring(size.Index + size.Length), @"^\s*кр\.?\s*(?:[-–—]\s*|$)", "", RegexOptions.IgnoreCase);
                }
                Stock += " " + string.Join("х", dimensions);
            }
            first = first.Remove(size.Index, size.Length).Trim();
            // Keep both standards, finish and grade in the key. Sheet format
            // is handled separately, so an unambiguous missing size can be
            // recovered without merging dissimilar stock.
            profile = string.Join("х", dimensions.Take(Sheet ? 1 : dimensions.Length)
                .Select(d => decimal.TryParse(d, NumberStyles.AllowDecimalPoint, Ru, out decimal n)
                    ? n.ToString("0.################",Ru) : d));
            body = body.Remove(size.Index,size.Length).Insert(size.Index,profile);
        }
        string grade = parts.Length > 1 ? Standard.Replace(parts[1], "") : first;
        var plain=grade.Length==0 && parts.Length==1 ? PlainFraction.Match(body) : Match.Empty;
        if (plain.Success) grade = Standard.Replace(plain.Groups[1].Value,"");
        grade = Regex.Replace(grade, @"^рифл[её]ный(?:-квинтет)?\s+", "", RegexOptions.IgnoreCase);
        Grade = Regex.Replace(grade, @"\s*\(", " (").Trim(' ', '_', '-', 'Ø', '⌀');
        if (Sheet)
        {
            // Only for resolving old .kdtcut entries against their original rows.
            LegacySheetKey="ЛИСТ|"+Regex.Replace(body.ToUpperInvariant(),@"[\s;]+","");
            SheetMaterial="Лист "+Regex.Replace(body.Replace(';',' '),@"\s+"," ").Trim();
        }

        // Keep the section, stock specification and material specification in
        // separate fields. Even a literal separator in a grade cannot change
        // their boundaries. A plain fraction and the CAD fraction are equivalent.
        int split=plain.Success ? plain.Groups[1].Index : body.IndexOf(';');
        string stock=split<0 ? "" : body.Substring(0,split);
        string materialSpec=split<0 ? body : body.Substring(plain.Success ? split : split+1);
        if (size!=null)
        {
            if (split<0) materialSpec=materialSpec.Remove(size.Index,profile.Length);
            else stock=stock.Remove(size.Index,profile.Length);
        }
        static string Field(string value) => Regex.Replace(Regex.Replace(value.Trim(),@"\s+"," "),@"\s*\("," (")
            .ToUpperInvariant().Replace(@"\",@"\\").Replace("|",@"\|");
        StockKey=string.Join("|","V2",prefix.Value.ToUpperInvariant(),profile,Field(Grade),Field(stock),Field(materialSpec));
    }
}
