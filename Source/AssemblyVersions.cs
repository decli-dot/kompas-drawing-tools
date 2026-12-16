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
        IReadOnlyDictionary<ComponentRow,ExportOptions> options)
    {
        var snapshot = new AssemblyVersion { Product = ExportFiles.Stem(tree.Product), Created = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") };
        foreach (var row in tree.Rows.Skip(1))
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
                Quantity = row.Quantity, Current = row, Options = (int)flags, Cutting = row.CanDxf || row.CanIges
            };
            if (row.IsItem) e.Geometry = geometry(row);
            snapshot.Items.Add(e);
        }
        return snapshot;
    }

    internal List<Change> Compare(AssemblyVersion before)
    {
        if (!string.Equals(Product, before.Product, StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("Выбрана версия другого изделия.");
        var remaining = new List<Entry>(before.Items);
        var changes = new List<Change>();
        foreach (var item in Items)
        {
            var old = remaining.FirstOrDefault(e => e.Id == item.Id && e.Code == item.Code)
                ?? remaining.FirstOrDefault(e => e.Id == item.Id && e.Name == item.Name);
            // A revised file can have another name. Never pair two ambiguous alternatives.
            if (old == null && item.Code != "" && Items.Count(e => e.Code == item.Code) == 1 &&
                remaining.Count(e => e.Code == item.Code) == 1)
                old = remaining.First(e => e.Code == item.Code);
            if (old == null) { changes.Add(new Change(Kind.Added, item, "Новая позиция")); continue; }
            remaining.Remove(old);
            var notes = new List<string>();
            Kind type = Kind.Properties;
            if (old.Code != item.Code) notes.Add("Обозначение было " + old.Code);
            if (old.Name != item.Name) notes.Add("Наименование было " + old.Name);
            if (old.Material != item.Material) notes.Add("Изменён материал");
            if (old.Cutting != item.Cutting || old.Options != item.Options) notes.Add("Изменены параметры выгрузки");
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
            if (notes.Count > 0) changes.Add(new Change(type, item, string.Join(" · ", notes)));
        }
        changes.AddRange(remaining.Select(old => new Change(Kind.Removed, old, $"Было {old.Quantity} шт.")));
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
        }, options);
        // A cache-only capture used the walk above and made no further CAD calls.
        if (readGeometry) tree.CheckCurrent(Read(token, tree));
        token.ThrowIfCancellationRequested();
        return version;
    }
}
