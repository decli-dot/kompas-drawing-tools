using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using static KompasDrawingTools.SheetNester;

namespace KompasDrawingTools;

// A project contains placements and undo commands. All cutting geometry is
// obtained from KOMPAS again. COM references, timestamps and row numbers
// are session-local and cannot identify a part after a restart.
[DataContract]
internal sealed class SheetLayoutFile
{
    internal const string Extension=".kdtcut";
    internal const string Filter="Раскрой листов (*.kdtcut)|*.kdtcut";
    private const int MaxBytes=16*1024*1024;
    internal const ExportOptions Flags = SheetGeometryCache.ProjectionFlags;

    [DataContract]
    internal sealed class Item
    {
        [DataMember] internal string Id="",Label="",Material="",Geometry="";
        [DataMember] internal int Quantity,Options;
        [DataMember] internal double? Thickness;
        [DataMember] internal bool Unfold;
        [DataMember(EmitDefaultValue=false)] internal bool ReviewedCut;
    }

    [DataContract]
    internal sealed class Blank
    {
        [DataMember] internal int Item;
        [DataMember] internal double X,Y,Angle;
    }

    [DataContract]
    internal sealed class Sheet
    {
        [DataMember] internal double Width,Length;
        [DataMember] internal Blank[] Blanks=Array.Empty<Blank>();
    }

    [DataContract]
    internal sealed class Edit
    {
        [DataMember] internal bool Reset;
        [DataMember] internal int From,To;
        [DataMember] internal int[] Parts=Array.Empty<int>();
        [DataMember] internal double X,Y,Angle;
    }

    [DataMember] internal int Format=1;
    [DataMember(EmitDefaultValue=false)] internal SheetFormat[]? Formats;
    [DataMember] internal string Product="",ProductId="";
    [DataMember] internal bool Subset,AutomaticCutouts,ManualCutouts,Manual;
    [DataMember] internal double Gap,Edge=StockPlan.Edge;
    [DataMember] internal decimal AngleStep;
    [DataMember] internal int ActiveSheet,Cursor;
    [DataMember] internal int[] Selected=Array.Empty<int>();
    [DataMember] internal Item[] Items=Array.Empty<Item>();
    [DataMember] internal Sheet[] Original=Array.Empty<Sheet>();
    [DataMember] internal Edit[] History=Array.Empty<Edit>();
    [DataMember(EmitDefaultValue=false)] private string? checksum;

    private string? sourcePath;
    internal string Revision { get; private set; }="";

    internal bool MatchesFile(string path)
    {
        try { return Revision==SheetLayoutStorage.Revision(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UserInputException)
        {
            return false;
        }
    }

    internal static UserInputException Invalid() => new("Файл раскроя повреждён или имеет неверный формат.");

    private static string Hash(byte[] bytes)
    {
        using var sha=SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(bytes));
    }

    internal static string Id(ComponentRow row)
    {
        // Use the file's leaf name so moving the assembly folder is safe.
        // Embedded components may have virtual (non-Win32) file names.
        string file=row.FileName.Replace('/','\\');
        file=file.Substring(file.LastIndexOf('\\')+1);
        string key=string.Join("\0",row.Kind,file,row.Embodiment,row.Marking,row.ExportMarking,row.Name,
            row.BodyName,row.Kind==ComponentKind.Body ? row.BodyId : 0);
        return Hash(Encoding.UTF8.GetBytes(key.ToUpperInvariant()));
    }

    // Curve order and the traversal direction of a straight edge can change
    // when a model is reopened. Include internal holes, arcs and bend axes,
    // even when bounding dimensions are unchanged. Text is regenerated.
    internal static string Geometry(ProductionItem item) =>
        item.Layout?.Preview is CuttingDxf flat ? Geometry(flat.Geometry) : "";

    internal static string Geometry(IEnumerable<CuttingDxf.Curve> source)
    {
        string Number(double n) => Math.Round(n,6).ToString("0.######",CultureInfo.InvariantCulture);
        string Vector(double[] v) => string.Join(",",v.Select(Number));
        string Curve(CuttingDxf.Curve c)
        {
            string points=Vector(c.Points);
            if (c.Kind=="LINE")
            {
                string reverse=Vector(new[]{c.Points[2],c.Points[3],c.Points[0],c.Points[1]});
                if (string.CompareOrdinal(reverse,points)<0) points=reverse;
            }
            return string.Join("|",c.Kind,c.Style,points,Vector(c.Weights),Vector(c.Knots));
        }
        var curves=source.Where(c=>c.Style!=CuttingDxf.Thin || c.Engraving)
            .Select(c=>c.Engraving ? "E|"+Curve(c) : Curve(c)).OrderBy(s=>s,StringComparer.Ordinal);
        return Hash(Encoding.UTF8.GetBytes(string.Join("\n",curves)));
    }

    internal static IEnumerable<ProductionItem> Positions(IEnumerable<StockGroup> groups,StockPlan plan) =>
        groups.Where(g=>g.Sheet).SelectMany(g=>g.Items)
            .Concat(plan.Notes.Where(n=>n.Omitted && n.Item.Row.CanDxf).Select(n=>n.Item)).Distinct();

    internal bool FormatsChanged { get; private set; }

    private static UserInputException MixedSheet(int number) =>
        new($"Лист {number} содержит разные материалы или толщины. Рассчитайте раскрой заново.");

    internal Dictionary<ComponentRow,ExportOptions> Resolve(AssemblyComposition data,
        Func<ComponentRow[],SheetFormat[]?>? askFormats=null)
    {
        if (ProductId!=Id(data.Product))
            throw new UserInputException("Раскрой относится к другой сборке или исполнению. Откройте "+Product+".");
        var choices=new Dictionary<ComponentRow,ExportOptions>();
        var rows=data.Rows.Where(r=>r.BaseDxf).ToLookup(Id);
        foreach (var entry in Items)
        {
            var matches=rows[entry.Id];
            if (matches.Count()!=1)
                throw new UserInputException(entry.Label+" · деталь не найдена в сборке или её нельзя определить однозначно.");
            var row=matches.Single();
            if (entry.ReviewedCut && row.CutChoice==null)
                throw new UserInputException(entry.Label+" · подтвердите обработку в «Раскрой → Контуры реза» и снова откройте раскрой.");
            if (!row.CanDxf) throw new UserInputException(entry.Label+" · "+row.BlankHint);
            if (((ExportOptions)entry.Options & ExportOptions.SheetPreparation)!=row.Preparation)
                throw new UserInputException(entry.Label+" · изменился способ подготовки заготовки.");
            if (entry.Quantity!=row.Quantity)
                throw new UserInputException(entry.Label+$" · количество изменилось с {entry.Quantity} до {row.Quantity} шт.");
            if (entry.Material!=row.Material || entry.Thickness!=row.ModelThickness)
                throw new UserInputException(entry.Label+" · изменился материал, толщина или формат листа.");
            if (entry.Unfold!=row.Unfold)
                throw new UserInputException(entry.Label+" · изменился способ получения развёртки.");
            if (((ExportOptions)entry.Options & ExportOptions.Allowance)!=0 && row.Flange==null)
                throw new UserInputException(entry.Label+" · не подтверждена заготовка фланца.");
            choices.Add(row,(ExportOptions)entry.Options & row.AvailableOptions);
        }
        if (!Subset)
        {
            var added=data.Rows.FirstOrDefault(r=>r.CanDxf && !choices.ContainsKey(r));
            if (added!=null) throw new UserInputException("В сборке появилась новая листовая деталь. "+added.Description);
            foreach (var row in data.Rows.Where(r=>r.IsItem && r.Spec.Sheet && !r.CanDxf))
                choices.Add(row,ExportOptions.None);
        }
        // A mixed board cannot be recovered by choosing another sheet size.
        // Reject it before asking the user or obtaining new geometry.
        var parts=Items.Select(entry=>rows[entry.Id].Single()).ToArray();
        var placed=new HashSet<ComponentRow>();
        for (int i=0;i<Original.Length;i++)
        {
            string? stock=null;
            foreach (var blank in Original[i].Blanks)
            {
                var part=parts[blank.Item];
                stock??=part.Spec.StockKey;
                if (part.Spec.StockKey!=stock) throw MixedSheet(i+1);
                placed.Add(part);
            }
        }
        var original=Formats ?? Array.Empty<SheetFormat>();
        var updated=SheetFormat.Upgrade(original,data.Rows,placed,askFormats);
        if (!ReferenceEquals(updated,original))
        {
            FormatsChanged=true;
            Formats=updated;
        }
        return choices;
    }

    // Bind every instance to the newly calculated stock group. Recreate
    // the original layout independently of the current optimizer's ordering.
    internal void BindBase(StockPlan plan,CancellationToken token)
    {
        if (plan.Gap!=Gap || plan.UseCutouts!=AutomaticCutouts || Edge!=StockPlan.Edge ||
            !SheetFormat.Same(plan.Formats,Formats ?? Array.Empty<SheetFormat>()))
            throw new UserInputException("Изменились параметры раскроя. Откройте файл раскроя заново.");
        var fresh=Positions(plan.Groups,plan).ToLookup(p=>Id(p.Row));
        var items=new ProductionItem[Items.Length];
        for (int i=0;i<Items.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var entry=Items[i];
            var found=fresh[entry.Id];
            if (found.Count()!=1) throw new UserInputException(entry.Label+" · изменилась позиция в составе.");
            var part=items[i]=found.Single();
            if (part.Row.Material!=entry.Material || part.Row.ModelThickness!=entry.Thickness ||
                part.Row.Quantity!=entry.Quantity || part.Row.Unfold!=entry.Unfold || Geometry(part)!=entry.Geometry)
                throw new UserInputException(entry.Label+" · изменилась развёртка или её не удалось проверить. Рассчитайте раскрой заново.");
        }
        var byItem=plan.Groups.Where(g=>g.Sheet).SelectMany(g=>g.Items.Select(p=>(Part:p,Group:g)))
            .ToDictionary(p=>p.Part,p=>p.Group);
        var remaining=byItem.Keys.ToDictionary(p=>p,p=>p.Row.Quantity);
        var restored=new List<(StockGroup Group,Board Board)>();
        var shapes=new Dictionary<(int,double),Shape>();
        foreach (var sheet in Original)
        {
            token.ThrowIfCancellationRequested();
            StockGroup? group=null;
            var pieces=new Placed[sheet.Blanks.Length];
            for (int i=0;i<pieces.Length;i++)
            {
                var blank=sheet.Blanks[i];
                var part=items[blank.Item];
                if (!byItem.TryGetValue(part,out var stock) || --remaining[part]<0 ||
                    stock.Width!=sheet.Width || stock.Length!=sheet.Length)
                    throw new UserInputException(part.Row.Description+" · изменился формат проката или состав листа.");
                if (group!=null && group!=stock) throw MixedSheet(restored.Count+1);
                group=stock;
                var key=(blank.Item,blank.Angle);
                if (!shapes.TryGetValue(key,out var shape)) shapes[key]=shape=new Shape(part,blank.Angle);
                pieces[i]=new Placed(shape,blank.X,blank.Y);
            }
            var board=Rebuild(pieces,pieces.ToList(),group!,Gap,AutomaticCutouts,out string error);
            if (board==null) throw new UserInputException($"Лист {restored.Count+1} · "+error);
            restored.Add((group!,board));
        }
        if (remaining.Values.Any(q=>q!=0) || fresh.Count!=Items.Length)
            throw new UserInputException("Сохранённый раскрой не соответствует количеству заготовок в сборке.");
        foreach (var group in plan.Groups.Where(g=>g.Sheet)) group.Boards.Clear();
        foreach (var pair in restored) pair.Group.Boards.Add(pair.Board);
        // Some material descriptions sort differently on different systems.
        // Keep sheet numbers exactly as saved for all following operations.
        var sequence=restored.Select(p=>p.Group).Distinct().Concat(plan.Groups.Where(g=>!g.Sheet)).ToList();
        plan.Groups.Clear();
        plan.Groups.AddRange(sequence);
    }

    private byte[] Serialize()
    {
        using var stream=new MemoryStream();
        new DataContractJsonSerializer(typeof(SheetLayoutFile)).WriteObject(stream,this);
        return stream.ToArray();
    }

    internal void Write(string path)
    {
        string full=Path.GetFullPath(path);
        Write(full,string.Equals(full,sourcePath,StringComparison.OrdinalIgnoreCase)
            ? Revision : SheetLayoutStorage.Revision(full));
    }

    internal void Write(string path,string? expectedRevision)
    {
        if (!string.Equals(Path.GetExtension(path),Extension,StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("Укажите файл раскроя с расширением "+Extension+".");
        Validate();
        checksum=null;
        checksum=Hash(Serialize());
        var bytes=Serialize();
        if (bytes.Length>MaxBytes) throw new UserInputException("Файл раскроя превышает 16 МБ.");
        string full=Path.GetFullPath(path);
        Revision=SheetLayoutStorage.Write(full,bytes,expectedRevision);
        sourcePath=full;
    }

    internal static SheetLayoutFile Read(string path) => SheetLayoutStorage.Retry(()=>ReadFile(path),"чтение файла");

    private static SheetLayoutFile ReadFile(string path)
    {
        using var input=SheetLayoutStorage.OpenRead(path);
        if (input.Length>MaxBytes) throw new UserInputException("Файл раскроя превышает 16 МБ.");
        try
        {
            var reader=new DataContractJsonSerializer(typeof(SheetLayoutFile));
            if (reader.ReadObject(input) is not SheetLayoutFile data) throw Invalid();
            if (data.Format!=1) throw new UserInputException("Неподдерживаемая версия файла раскроя.");
            data.Validate();
            var expected=data.checksum;
            data.checksum=null;
            if (expected!=Hash(data.Serialize())) throw Invalid();
            data.checksum=expected;
            input.Position=0;
            data.Revision=SheetLayoutStorage.Digest(input);
            data.sourcePath=Path.GetFullPath(path);
            return data;
        }
        catch (Exception ex) when (ex is SerializationException or System.Xml.XmlException or FormatException or OverflowException or ArgumentException)
        { throw Invalid(); }
    }

    private void Validate()
    {
        bool Finite(double n) => !double.IsNaN(n) && !double.IsInfinity(n);
        if (string.IsNullOrWhiteSpace(Product) || string.IsNullOrEmpty(ProductId) ||
            Formats!=null && !SheetFormat.Valid(Formats) ||
            !(Gap>=0 && Gap<=1000) || Edge!=StockPlan.Edge || AngleStep<.1m || AngleStep>359.9m ||
            Items==null || Items.Length==0 || Original==null || Original.Length==0 || Selected==null ||
            History==null || Cursor<0 || Cursor>History.Length || ActiveSheet<0 || ActiveSheet>=Original.Length ||
            Items.Any(i=>i==null || string.IsNullOrEmpty(i.Id) || i.Quantity<=0 || i.Geometry==null ||
                i.Material==null || i.Label==null || (i.Options&~(int)Flags)!=0) ||
            Items.Select(i=>i.Id).Distinct().Count()!=Items.Length ||
            Original.Any(s=>s==null || s.Blanks==null || s.Blanks.Length==0 || s.Blanks.Any(b=>b==null ||
                b.Item<0 || b.Item>=Items.Length || !Finite(b.X) || !Finite(b.Y) || !(Math.Abs(b.Angle)<=360))) ||
            History.Any(h=>h==null || h.Parts==null || !Finite(h.X) || !Finite(h.Y) || !(Math.Abs(h.Angle)<=360)))
            throw Invalid();
    }
}
