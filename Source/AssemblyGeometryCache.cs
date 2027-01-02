using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

internal sealed partial class AssemblyComposition
{
    // Owned by the assembly STA. A fresh occurrence walk is required before
    // looking up results. In particular a missing digest is never a match.
    internal readonly AssemblyGeometryCache Geometry = new();

    internal bool VerifiedSource(ComponentRow row, AssemblyComposition current) =>
        Complete.Inspections.Clean && current.Inspections.Clean && Reference == current.Reference &&
        row.IsItem && row.Problem == "" && !row.SourceChanged && !row.MissingLink &&
        row.PartReference != 0 && row.SourceDigest != null &&
        current.byKey.TryGetValue(row.Key, out var live) && !live.SourceChanged && !live.MissingLink &&
        live.Problem == "" && live.IsItem && live.SourceDigest == row.SourceDigest &&
        live.FileTime == row.FileTime && live.Stamp == row.Stamp && live.BodyId == row.BodyId && row.SameSheetVolume(live) &&
        live.PartReference == row.PartReference && live.PartPath.SequenceEqual(row.PartPath);

    // A checked rectangular body has the same four lines in the report as
    // in InspectFlatBody. Never infer a rectangle from the caption alone.
    internal ExportResult? ReportRectangle(ComponentRow row,AssemblyComposition current,ExportOptions options)
    {
        if(row.Kind!=ComponentKind.Body || !row.Rectangle || row.Plate is not { } plate ||
            row.CutChoice!=null || SheetGeometryCache.Flags(options)!=ExportOptions.None ||
            row.AssemblyMachining || row.UsesCheckedBody || row.PartiallyLoaded || row.BodyId<=0 ||
            !VerifiedSource(row,current)) return null;
        var live=current.byKey[row.Key];
        if(!live.Rectangle || live.PartiallyLoaded || live.AssemblyMachining || live.UsesCheckedBody ||
            live.Plate is not { } measured || row.ModelThickness!=live.ModelThickness ||
            measured.Length!=plate.Length || measured.Width!=plate.Width || measured.Thickness!=plate.Thickness ||
            !row.Amount.SameVolume(live.Amount)) return null;
        var flat=measured.Outline();
        if(StockChecks.PlateIssue(row,new SheetLayout(flat))!="") return null;
        return new ExportResult { Preview=flat,Dimensions=measured.Size };
    }

    internal (int Index,double Length)? PreviousTubeBlank(ComponentRow row, AssemblyComposition? previous)
    {
        var tree=previous?.Complete;
        if (tree==null || !tree.byKey.TryGetValue(row.Key,out var prior) ||
            !prior.CheckTubeBlank || prior.TubeBlank==null || !tree.VerifiedSource(prior,this) ||
            prior.Embodiment!=row.Embodiment || prior.Occurrence?.LeftHanded!=row.Occurrence?.LeftHanded ||
            prior.ModelThickness!=row.ModelThickness || prior.Spec.StockKey!=row.Spec.StockKey ||
            prior.AssemblyMachining!=row.AssemblyMachining) return null;
        return prior.TubeBlank;
    }

    internal void ForgetGeometry()
    {
        Flats.Forget();
        Geometry.Clear();
    }
}

// Only managed data, scoped to the original tree. Signatures describe the
// actual occurrence, never the unfolded or simplified copy used for output.
internal sealed class AssemblyGeometryCache
{
    private readonly Dictionary<ComponentRow,(string Key,string Signature)> signatures = new();
    private readonly Dictionary<ComponentRow,IgesFile> tubes = new();
    private readonly Dictionary<ComponentRow,(string Key,ExportOptions Options,string[] Warnings)> sections = new();
    private readonly long budget = Math.Min(64 * Workload.MiB, Workload.MemoryBudget() / 8);
    private long bytes;
    internal int SignatureHits { get; private set; }
    internal int IgesHits { get; private set; }
    internal int SectionHits { get; private set; }

    internal static string Key(ComponentRow row) => string.Join("\0",row.Key,row.ExportMarking,
        row.PartReference,string.Join(".",row.PartPath),row.Stamp,row.FileTime.Ticks,row.SourceDigest,
        row.BodyId,row.ModelThickness,row.ConfirmedProfile,row.TubeLengthMm,row.NeedsIgesTopology,row.TubeBlank?.Index,
        row.Sheet ? row.Amount.M3 : null);

    internal string? Signature(ComponentRow row)
    {
        if (!signatures.TryGetValue(row,out var saved) || saved.Key != Key(row)) return null;
        SignatureHits++;
        return saved.Signature;
    }

    internal void Remember(ComponentRow row,string signature)
    {
        if (signature.Length != 0) signatures[row]=(Key(row),signature);
    }

    // Only unmodified, single-part IGES. A body selected in an assembly or
    // a simplified pipe must pass the converter's independent checks again.
    internal static bool PlainTube(ExportChoice choice) => choice.Iges && !choice.Dxf &&
        choice.Options == ExportOptions.None && choice.Row.Kind == ComponentKind.Part &&
        !choice.Row.HasBodies && choice.Row.FeatureProblem.Length == 0;

    internal sealed class IgesFile
    {
        private readonly byte[] data;
        private readonly string[] warnings, notes;
        private readonly string comparison, dimensions;
        private readonly bool requireSolid;
        internal readonly string Key;
        internal int Size => data.Length;

        internal IgesFile(ComponentRow row, ExportResult result, byte[] content)
        {
            Key = AssemblyGeometryCache.Key(row);
            requireSolid = row.NeedsIgesTopology;
            data = content;
            warnings = result.Warnings.ToArray();
            notes = result.Notes.ToArray();
            comparison = result.TubeComparison;
            dimensions = result.Dimensions;
        }

        internal void Write(string stage,ExportResult result)
        {
            result.Warnings.AddRange(warnings);
            result.Notes.AddRange(notes);
            result.TubeComparison = comparison;
            result.Dimensions = dimensions;
            ExportFiles.Write(result,stage + ".igs",path => File.WriteAllBytes(path,data),requireSolid:requireSolid);
        }
    }

    // Capture the checked private staging file, never an editable output.
    internal IgesFile? Capture(ComponentRow row, ExportResult result, string path)
    {
        if (result.Errors.Count != 0 || result.Files.Count != 1 || result.Files[0] != path) return null;
        try
        {
            if (new FileInfo(path).Length > Math.Min(budget, 16 * Workload.MiB)) return null;
            return new IgesFile(row, result, File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal void Remember(ComponentRow row,IgesFile file)
    {
        if (tubes.TryGetValue(row,out var old)) bytes -= old.Size;
        if (bytes + file.Size > budget) { tubes.Clear(); bytes = 0; }
        tubes[row] = file;
        bytes += file.Size;
    }

    internal IgesFile? Tube(ComponentRow row)
    {
        if (!tubes.TryGetValue(row,out var file) || file.Key != Key(row)) return null;
        IgesHits++;
        return file;
    }

    // The completed conversion has already measured the cross-section and
    // checked the passage. Preserve exactly those diagnostics, before adding
    // publication notices or stock warnings. No simplified solid is cached.
    internal void RememberSection(ExportChoice choice,ExportResult result)
    {
        if (!choice.Iges || !choice.Row.RoundPart || result.Errors.Count != 0 ||
            result.Files.Count != 1 || result.TubeComparison.Length == 0) return;
        sections[choice.Row] = (Key(choice.Row),choice.Options,result.Warnings.ToArray());
    }

    internal IReadOnlyList<string>? Section(ComponentRow row,ExportOptions options)
    {
        if (!sections.TryGetValue(row,out var check) || check.Key != Key(row) ||
            check.Options != (options & row.AvailableOptions)) return null;
        SectionHits++;
        return check.Warnings;
    }

    internal void Clear()
    {
        signatures.Clear();
        sections.Clear();
        tubes.Clear();
        bytes=0;
    }
}
