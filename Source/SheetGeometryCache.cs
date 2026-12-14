using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Owned by one composition, shared by its STA workers. Keep only completed
// managed results. A measured blank has neither bend data nor an isometric view.
internal sealed class SheetGeometryCache
{
    private const int Limit = 96;
    private const long Budget = 64L * 1024 * 1024;
    private readonly LinkedList<Entry> entries = new();
    private long size;
    internal int Hits { get; private set; }

    private sealed class Entry
    {
        internal readonly ComponentRow Row;
        internal readonly ExportOptions Flags;
        internal readonly bool Detailed;
        internal readonly ExportResult Result;
        internal readonly long Cost;
        private readonly (string Key, string Code, long Stamp, DateTime Modified, int Body, double? Thickness) version;

        internal Entry(ComponentRow row, ExportOptions flags, bool detailed, ExportResult result)
        {
            (Row,Flags,Detailed,Result)=(row,flags,detailed,result);
            version=Version(row);
            // Allow for DXF records, indices, strings and dictionaries in addition to vertex arrays.
            Cost=2048L + result.Preview!.Geometry.Sum(c=>2048L + 128L *
                (c.Points.Length + c.Knots.Length + c.Weights.Length)) +
                (result.Solid is PreviewMesh mesh ? 48L * mesh.Points.Count + 12L * mesh.Indices.Count : 0);
        }
        private static (string,string,long,DateTime,int,double?) Version(ComponentRow r) =>
            (r.Key,r.ExportMarking,r.Stamp,r.FileTime,r.BodyId,r.ModelThickness);
        internal bool Current => version==Version(Row);
    }

    internal static ExportOptions Flags(ExportOptions options) =>
        options & (ExportOptions.BendAngles | ExportOptions.RightAngles | ExportOptions.Mark | ExportOptions.Allowance);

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

    internal void Put(ComponentRow row, ExportOptions options, bool detailed, ExportResult result)
    {
        if (result.Preview==null || result.Errors.Count!=0 || result.Warnings.Count!=0) return;
        var next=new Entry(row,Flags(options),detailed,result);
        if (next.Cost>Budget) return;
        lock (entries)
        {
            var old=entries.FirstOrDefault(e=>e.Row==row && e.Flags==next.Flags && e.Detailed==detailed);
            if (old!=null) { entries.Remove(old); size-=old.Cost; }
            while (entries.Last!=null && (entries.Count>=Limit || size+next.Cost>Budget))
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
