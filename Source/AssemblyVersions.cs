using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;

namespace KompasDrawingTools;

[DataContract]
internal sealed class AssemblyVersion
{
    [DataContract]
    internal sealed class Entry
    {
        [DataMember] internal string Id = "", Code = "", Name = "", Geometry = "", Material = "";
        [DataMember] internal int Quantity, Options;
        [DataMember] internal bool Cutting;
        [DataMember(EmitDefaultValue=false)] internal string? CutSelectionKey;
        [DataMember(EmitDefaultValue=false)] internal string? ManualStock;
        // Absent on old snapshots. Never infer the cutting shape from the folded one.
        [DataMember(EmitDefaultValue=false)] internal int? BlankIndex;
        [DataMember(EmitDefaultValue=false)] internal double? BlankLength;
        [DataMember(EmitDefaultValue=false)] internal string? BlankGeometry;
        internal ComponentRow? Current;
    }

    internal enum Kind { Added, Geometry, Quantity, Removed, Properties, Unknown }
    internal sealed class Change
    {
        internal readonly Kind Type;
        internal readonly Entry Entry;
        internal readonly string Details;
        internal Change(Kind type, Entry entry, string details) => (Type, Entry, Details) = (type, entry, details);
        internal string Label => Type switch
        {
            Kind.Added => "Добавлено", Kind.Removed => "Удалено", Kind.Geometry => "Геометрия",
            Kind.Quantity => "Количество", Kind.Properties => "Свойства", _ => "Нет сравнения"
        };
    }

    [DataMember] internal int Format = 1;
    [DataMember] internal string Product = "";
    [DataMember] internal string Created = "";
    [DataMember] internal List<Entry> Items = new();

    internal static AssemblyVersion Capture(AssemblyComposition tree, Func<ComponentRow,string> geometry,
        IReadOnlyDictionary<ComponentRow,ExportOptions> options,Func<ComponentRow,string>? blankGeometry=null)
    {
        var snapshot = new AssemblyVersion { Product = ExportFiles.Stem(tree.Product), Created = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") };
        foreach (var row in tree.Positions)
        {
            options.TryGetValue(row, out var flags);
            // Embedded components may use a virtual name with <...> rather
            // than a legal Win32 path. Never pass that string to File/Path.
            string source = row.FileName.Replace('/','\\');
            source = source.Substring(source.LastIndexOf('\\')+1);
            var e = new Entry
            {
                Id = string.Join("|", row.Kind, source, row.Embodiment,
                    row.Kind == ComponentKind.Body ? row.BodyId : 0),
                Code = row.ExportMarking, Name = row.Name, Material = row.Material,
                Quantity = row.Quantity, Current = row, Options = (int)flags, Cutting = row.CanDxf || row.CanIges,
                CutSelectionKey = row.CutChoice?.Key, ManualStock = row.Manual?.Description
            };
            if (row.IsItem)
            {
                e.Geometry=geometry(row);
                if (row.TubeBlank is { } blank)
                {
                    e.BlankIndex=blank.Index;
                    e.BlankLength=blank.Length;
                    e.BlankGeometry=row.CanIges ? blankGeometry?.Invoke(row) : null;
                }
                else if (row.CheckTubeBlank && row.CanIges) e.BlankGeometry="direct";
            }
            snapshot.Items.Add(e);
        }
        return snapshot;
    }

    internal List<Change> Compare(AssemblyVersion before, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!string.Equals(Product, before.Product, StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("Выбрана версия другого изделия.");

        // Id includes only the file name, not the directory. Reserve exact matches across
        // the whole assembly before matching a renamed part or a revised designation.
        var previous = new Entry?[Items.Count];
        var used = new bool[before.Items.Count];
        int matched = 0;
        void Match<TKey>(Func<Entry, TKey> key, bool identical = false, bool requireCode = false)
        {
            if (identical)
            {
                // Most snapshots keep their order. Skip unchanged positions before grouping.
                for (int i = 0; i < Math.Min(Items.Count, before.Items.Count); i++)
                {
                    if (!EqualityComparer<TKey>.Default.Equals(key(Items[i]), key(before.Items[i]))) continue;
                    previous[i] = before.Items[i];
                    used[i] = true;
                    matched++;
                }
            }
            if (matched == Items.Count || matched == before.Items.Count) return;
            token.ThrowIfCancellationRequested();
            var candidates = Enumerable.Range(0, before.Items.Count)
                .Where(i => !used[i] && (!requireCode || before.Items[i].Code.Length != 0))
                .ToLookup(i => key(before.Items[i]));
            var groups = Enumerable.Range(0, Items.Count)
                .Where(i => previous[i] == null && (!requireCode || Items[i].Code.Length != 0))
                .GroupBy(i => key(Items[i]));
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                var prior = candidates[group.Key];
                // Only identical copies are interchangeable. Leave other ambiguous
                // positions as additions/removals instead of guessing which one changed.
                if (!identical && (group.Count() != 1 || prior.Count() != 1)) continue;
                using var indices = prior.GetEnumerator();
                foreach (int i in group)
                {
                    if (!indices.MoveNext()) break;
                    previous[i] = before.Items[indices.Current];
                    used[indices.Current] = true;
                    matched++;
                }
            }
        }

        Match(e => (e.Id, e.Code, e.Name, e.Material, e.Quantity, e.Geometry, e.Options, e.Cutting, e.CutSelectionKey, e.ManualStock,
            e.BlankIndex, e.BlankLength, e.BlankGeometry), identical: true);
        Match(e => (e.Id, e.Code, e.Name));
        Match(e => (e.Id, e.Code));
        Match(e => (e.Id, e.Name));
        Match(e => e.Code, requireCode: true);

        var changes = new List<Change>();
        for (int i = 0; i < Items.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = Items[i];
            var old = previous[i];
            if (old == null) { changes.Add(new Change(Kind.Added, item, "Новая позиция")); continue; }
            var notes = new List<string>();
            Kind type = Kind.Properties;
            if (old.Code != item.Code) notes.Add("Обозначение было " + old.Code);
            if (old.Name != item.Name) notes.Add("Наименование было " + old.Name);
            if (old.Material != item.Material) notes.Add("Изменён материал");
            if (old.Cutting != item.Cutting || old.Options != item.Options) notes.Add("Изменены параметры выгрузки");
            if (old.ManualStock != item.ManualStock) notes.Add("Изменён ручной выбор заготовки");
            if (old.CutSelectionKey != item.CutSelectionKey) notes.Add("Изменена обработка контуров реза");
            if (old.Quantity != item.Quantity)
            {
                notes.Add($"{old.Quantity} → {item.Quantity} шт.");
                type = Kind.Quantity;
            }
            if (item.Cutting && (old.Geometry.Length == 0 || item.Geometry.Length == 0))
            {
                notes.Add("Геометрия не проверена");
                type = Kind.Unknown;
            }
            else if (old.Geometry != item.Geometry)
            {
                notes.Add("Изменена форма детали");
                type = Kind.Geometry;
            }
            // Older versions made no distinction between a directly exported
            // tube and an uninspected straight execution.
            static bool HasBlankData(Entry e) => e.BlankIndex!=null || e.BlankLength!=null || e.BlankGeometry!=null;
            if (HasBlankData(item) || HasBlankData(old))
            {
                if (!HasBlankData(item) || !HasBlankData(old))
                {
                    notes.Add("В одной из версий нет данных о развёртке трубы");
                    if (type!=Kind.Geometry) type=Kind.Unknown;
                }
                else if (item.BlankLength!=old.BlankLength || item.BlankIndex!=old.BlankIndex ||
                    !string.IsNullOrEmpty(item.BlankGeometry) && !string.IsNullOrEmpty(old.BlankGeometry) &&
                    item.BlankGeometry!=old.BlankGeometry)
                {
                    string length=old.BlankLength is double was && item.BlankLength is double now && now!=was
                        ? $" · {ProductMaterial.Mm(was)} → {ProductMaterial.Mm(now)} мм" : "";
                    notes.Add("Изменена развёртка трубы"+length);
                    type=Kind.Geometry;
                }
                else if (string.IsNullOrEmpty(item.BlankGeometry) || string.IsNullOrEmpty(old.BlankGeometry))
                {
                    notes.Add("Геометрия развёртки трубы не проверена");
                    if (type!=Kind.Geometry) type=Kind.Unknown;
                }
            }
            if (notes.Count > 0) changes.Add(new Change(type, item, string.Join(" · ", notes)));
        }
        for (int i = 0; i < used.Length; i++)
        {
            if (used[i]) continue;
            var old = before.Items[i];
            changes.Add(new Change(Kind.Removed, old, $"Было {old.Quantity} шт."));
        }
        return changes;
    }

    internal static string DirectoryName(string target) => Path.Combine(target, "Версии");
    internal static string? Latest(string target)
    {
        string dir = DirectoryName(target);
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.kdt.json")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).FirstOrDefault() : null;
    }
    internal void Save(string target, ExportResult output, Action? beforePublish = null)
    {
        string path = ProductionOptions.Next(DirectoryName(target), DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff"), ".kdt.json");
        ExportFiles.Write(output, path, temp =>
        {
            using var stream = File.Create(temp);
            new DataContractJsonSerializer(typeof(AssemblyVersion)).WriteObject(stream, this);
        }, beforePublish);
    }

    internal static AssemblyVersion Open(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 32*1024*1024) throw new UserInputException("Слишком большой файл версии.");
        var data = new DataContractJsonSerializer(typeof(AssemblyVersion)).ReadObject(stream) as AssemblyVersion;
        if (data?.Format != 1 || data.Items == null || string.IsNullOrEmpty(data.Product) ||
            data.Items.Any(e => e == null || e.Id == null || e.Name == null || e.Code == null ||
                e.Geometry == null || e.Quantity < 1))
            throw new UserInputException("Не удалось прочитать версию изделия.");
        return data;
    }
}

internal sealed partial class KompasAssembly
{
    private string Signature(AssemblyComposition tree, ComponentRow row, bool verified,
        CancellationToken token, out PreviewMesh? model)
    {
        model = null;
        if (verified && tree.Geometry.Signature(row) is string known) return known;
        model = ReadPreview(tree,row,token);
        var signature = model.Signature();
        if (verified) tree.Geometry.Remember(row,signature);
        return signature;
    }

    private string BlankSignature(AssemblyComposition tree, ComponentRow row, CancellationToken token)
    {
        using var original=ActiveAssembly(token,tree);
        using var docs=application.RequireObject("Documents");
        var flat=new PreviewMesh();
        WithComponentModel(docs,original,row,(doc,model,part,_,path,owned)=>
        {
            var blank=SelectTubeBlank(doc,model,part,path,owned,row,token,body=>
                ReadBodyFacets(body,token,(_,xyz,indices,normals)=>
                    flat.Append(xyz,indices,normals,System.Numerics.Matrix4x4.Identity)));
            if (row.TubeBlank!=blank)
                throw new AssemblySourceException("Изменилась развёртка трубы. Обновите состав.");
        },token:token);
        return flat.Signature();
    }

    internal AssemblyVersion Snapshot(AssemblyComposition tree, Dictionary<ComponentRow,ExportOptions> options,
        CancellationToken token, Action<string> status)
    {
        var current = Read(token, tree);
        tree.CheckCurrent(current);
        bool readGeometry = false;
        var version = AssemblyVersion.Capture(tree, row =>
        {
            token.ThrowIfCancellationRequested();
            status("Сравнение геометрии · " + row.Description);
            if (row.Problem.Length > 0) return "";
            try
            {
                var signature = Signature(tree,row,tree.VerifiedSource(row,current),token,out var model);
                readGeometry |= model != null;
                return signature;
            }
            catch (Exception ex) when (!row.CanDxf && !row.CanIges && ex is not OperationCanceledException)
            {
                readGeometry = true;
                return "";
            }
        }, options, row =>
        {
            token.ThrowIfCancellationRequested();
            readGeometry=true;
            status("Сравнение развёртки трубы · "+row.Description);
            return BlankSignature(tree,row,token);
        });
        // A cache-only capture used the walk above and made no further CAD calls.
        if (readGeometry) tree.CheckCurrent(Read(token, tree));
        token.ThrowIfCancellationRequested();
        return version;
    }
}
