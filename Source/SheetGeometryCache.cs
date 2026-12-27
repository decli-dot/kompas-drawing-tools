using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Owned by one composition, shared by its STA workers. Keep only completed
// managed results. Both views have the same flat and bends. Only the
// detailed view needs an isometric mesh.
internal sealed class SheetGeometryCache
{
    internal const int Limit = 512;
    private readonly long budget = Workload.MemoryBudget();
    private readonly LinkedList<Entry> entries = new();
    private long size;
    internal int Hits { get; private set; }
    internal SheetPreviewStore? Storage;
    internal bool ReadStoredPreviews = true;

    private sealed class Entry
    {
        internal readonly ComponentRow Row;
        internal readonly ExportOptions Flags;
        internal readonly bool Detailed;
        internal readonly ExportResult Result;
        internal readonly long Cost;
        private readonly string version;

        internal Entry(ComponentRow row, ExportOptions flags, bool detailed, ExportResult result)
        {
            (Row,Flags,Detailed,Result)=(row,flags,detailed,result);
            version=AssemblyGeometryCache.Key(row);
            // Allow for DXF records, indices, strings and dictionaries in addition to vertex arrays.
            Cost=2048L + result.Preview!.Geometry.Sum(c=>2048L + 128L *
                (c.Points.Length + c.Knots.Length + c.Weights.Length)) +
                (result.Solid is PreviewMesh mesh ? 48L * mesh.Points.Count + 12L * mesh.Indices.Count : 0);
        }
        internal bool Current => version==AssemblyGeometryCache.Key(Row) && Result.Preview?.Selection==Row.CutChoice;
    }

    internal const ExportOptions ProjectionFlags = ExportOptions.BendAngles | ExportOptions.RightAngles |
        ExportOptions.Mark | ExportOptions.Allowance | ExportOptions.MaxThickness | ExportOptions.RemoveChamfers |
        ExportOptions.HideChamferLines;

    internal static ExportOptions Flags(ExportOptions options) => options & ProjectionFlags;

    internal ExportResult? Find(ComponentRow row, ExportOptions options, bool detailed)
    {
        lock (entries)
        {
            for (var p=entries.First; p!=null; p=p.Next)
            {
                var e=p.Value;
                if (e.Row!=row || e.Flags!=Flags(options) || e.Detailed!=detailed) continue;
                if (!e.Current) { Forget(row); return null; }
                entries.Remove(p);
                entries.AddFirst(p);
                return e.Result;
            }
            return null;
        }
    }

    internal void RecordHit() => Hits++;

    // Never attach a solid, export warnings or file names to a cached result.
    // The native curves and bend locations are read-only after construction.
    internal static ExportResult CopyFlat(ExportResult source)
    {
        var flat = new ExportResult { Preview = source.Preview, Dimensions = source.Dimensions,
            VerifiedEmbodiment = source.VerifiedEmbodiment,
            PlateWarning = source.PlateWarning, FromPreviewStore = source.FromPreviewStore,
            FlatOptions = source.FlatOptions, SourceUnfolded = source.SourceUnfolded };
        flat.Bends.AddRange(source.Bends);
        flat.Notes.AddRange(source.Notes);
        return flat;
    }

    internal void Put(ComponentRow row, ExportOptions options, bool detailed, ExportResult result)
    {
        if (result.Preview==null || result.Errors.Count!=0 || result.Warnings.Count!=0) return;
        var next=new Entry(row,Flags(options),detailed,result);
        if (next.Cost>budget) return;
        lock (entries)
        {
            var old=entries.FirstOrDefault(e=>e.Row==row && e.Flags==next.Flags && e.Detailed==detailed);
            if (old!=null) { entries.Remove(old); size-=old.Cost; }
            while (entries.Last!=null && (entries.Count>=Limit || size+next.Cost>budget))
            {
                size-=entries.Last.Value.Cost;
                entries.RemoveLast();
            }
            entries.AddFirst(next);
            size+=next.Cost;
        }
    }

    internal void Forget(ComponentRow? row=null)
    {
        lock (entries)
        {
            if (row==null) { entries.Clear(); size=0; return; }
            for (var p=entries.First; p!=null;)
            {
                var next=p.Next;
                if (p.Value.Row==row) { size-=p.Value.Cost; entries.Remove(p); }
                p=next;
            }
        }
    }
}
