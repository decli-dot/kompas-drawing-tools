using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

// An A3D opened on its own may have a different specification section than
// its occurrence in the parent. Keep references in this window only. Never
// infer a purchase from the filename, skip parts or change their sections.
internal sealed class AssemblySupplies
{
    private sealed class Use
    {
        internal readonly string Parent,ParentVersion,File,Version,Label;
        internal readonly DateTime ParentTime,FileTime;
        internal readonly bool Purchased;
        internal Use(ComponentRow parent,ComponentRow row)
        {
            Parent=parent.FileName;
            ParentVersion=parent.EmbodimentKey;
            ParentTime=parent.FileTime;
            File=row.FileName;
            FileTime=row.FileTime;
            Version=row.EmbodimentKey;
            Purchased=row.Purchased && row.Problem=="" && !row.MissingLink && !row.PartiallyLoaded && !row.SourceChanged;
            Label="Ранее в сборке «"+parent.Description+"» · "+row.SectionTitle+
                (parent.SourceChanged ? ". При чтении родительской сборки были несохранённые изменения" : "");
        }
    }

    private readonly List<Use> uses=new();
    private static bool Same(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private static bool Current(string file,DateTime stamp) =>
        stamp!=default && File.Exists(file) && File.GetLastWriteTimeUtc(file)==stamp;

    internal void Observe(AssemblyComposition data)
    {
        var root=data.Product;
        SetContext(data);
        if (root.Kind!=ComponentKind.Product || root.FileTime==default || !File.Exists(root.FileName)) return;
        uses.RemoveAll(u=>Same(root.FileName,u.Parent) &&
            (root.EmbodimentKey==u.ParentVersion || root.FileTime!=u.ParentTime));
        if (!root.Purchased && !root.SourceChanged && root.Problem=="" && Current(root.FileName,root.FileTime))
        {
            var parents=uses.Where(u=>Same(root.FileName,u.File) && root.EmbodimentKey==u.Version &&
                root.FileTime==u.FileTime && Current(u.Parent,u.ParentTime)).ToArray();
            // A mixed role or a broken reference is never a purchase decision.
            if (parents.Length>0 && parents.All(u=>u.Purchased))
                SetContext(data,parents[0].Label);
        }
        foreach (var row in data.Positions.Where(r=>r.Kind==ComponentKind.Assembly && r.FileName!=""))
            uses.Add(new Use(root,row));
    }

    internal static void SetContext(AssemblyComposition data,string parent="")
    {
        var root=data.Product;
        string label=root.Kind==ComponentKind.Product && root.Purchased
            ? "Раздел изделия · "+root.SectionTitle : parent;
        foreach (var row in data.Positions.Where(r=>r.IsItem))
            row.SupplyContext=label;
    }
}
