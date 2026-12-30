using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace KompasDrawingTools;

// A read still walks the live occurrence tree and reads identity, fields, load
// state, validity and update stamps. Reuse only pre-aggregation inspections
// of saved single-body leaves and confirmed measurements of steel bodies.
internal sealed class ComponentInspections
{
    private readonly Dictionary<string, ComponentRow> inspected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime Time,string? Hash)> digests = new(StringComparer.OrdinalIgnoreCase);
    internal int Hits { get; private set; }
    internal bool Clean;

    // A steel body in an A3D has its own material and placement. Keep
    // only the measured section/cut. Read all catalogue values, allowances
    // and warnings again on every pass, before aggregating equal positions.
    internal sealed class BodyMeasure
    {
        internal readonly BeamStock? Beam;
        internal readonly double Length, Area;
        internal readonly bool Oblique;
        internal BodyMeasure(BeamStock beam) => Beam=beam;
        internal BodyMeasure(double length, bool oblique, double area) =>
            (Length,Oblique,Area)=(length,oblique,area);
    }
    private readonly Dictionary<string,BodyMeasure> bodies=new(StringComparer.Ordinal);

    private string? SolidIdentity(ComponentRow row, bool left, (double X,double Y,double Z) bounds)
    {
        if (!Clean || row.Kind!=ComponentKind.Body || !row.IsItem || row.Problem!="" ||
            row.AssemblyMachining || row.SourceChanged || row.MissingLink || row.PartiallyLoaded ||
            row.PartReference==0 || row.BodyId==0 || row.Stamp==0 || row.FileTime==default ||
            !row.Amount.M3.HasValue || !row.Amount.Kg.HasValue ||
            !(bounds.X>0 && bounds.Y>0 && bounds.Z>0 && bounds.X+bounds.Y+bounds.Z<double.PositiveInfinity) ||
            Digest(row.FileName,row.FileTime) is not string digest) return null;
        return string.Join("\0",row.SourceKey,row.BodyId,left,row.Stamp,row.FileTime.Ticks,digest,row.NoDrawing,
            FormattableString.Invariant($"{row.Amount.Kg:R}/{row.Amount.M3:R}/{row.Amount.DensityKgM3:R}/{bounds.X:R}/{bounds.Y:R}/{bounds.Z:R}"));
    }

    internal string? BodyIdentity(ComponentRow row, int reference, long bodyStamp, bool left,
        (double X,double Y,double Z) bounds)
    {
        if (!row.CreatedByEasySteel || reference==0 || !row.FileName.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase) ||
            SolidIdentity(row,left,bounds) is not string solid) return null;
        // UpdateStamp on a result body can be zero in v23. Require its
        // owner's stamp, file content and live mass properties as well.
        return string.Join("\0",solid,row.PartReference,string.Join(".",row.PartPath),reference,bodyStamp);
    }

    // Only for straight, unmachined copies in the SAME traversal. The part
    // and its solid may have different materials. Require both identities.
    internal string? ProfileIdentity(ComponentRow owner, ComponentRow body, bool left,
        (double X,double Y,double Z) bounds)
    {
        if (owner.Problem!="" || owner.SourceChanged || owner.PartiallyLoaded || owner.MissingLink ||
            owner.AssemblyMachining || owner.PartPath.Length==0 || owner.ConfirmedProfile!=null ||
            owner.FileName!=body.FileName || owner.FileTime!=body.FileTime || owner.Stamp!=body.Stamp ||
            owner.PartReference!=body.PartReference || owner.Embodiment!=body.Embodiment) return null;
        if (owner.Kind==ComponentKind.Part)
        {
            // Visit checks local machining for saved M3D occurrences with CheckBody.
            if (owner.Occurrence==null || !owner.Spec.CheckBody ||
                !owner.FileName.EndsWith(".m3d",StringComparison.OrdinalIgnoreCase)) return null;
        }
        else if (owner.Kind!=ComponentKind.Assembly || !body.CreatedByEasySteel ||
            !owner.FileName.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase)) return null;
        return SolidIdentity(body,left,bounds) is string solid
            ? string.Join("\0",owner.SourceKey,owner.NoDrawing,solid) : null;
    }

    private readonly Dictionary<string,BodyMeasure> profiles=new(StringComparer.Ordinal);

    internal void RememberBody(string? key,BodyMeasure value,string? profile=null)
    {
        if (!Clean) return;
        if (value.Beam==null && (value.Length is not (>0 and <double.PositiveInfinity) ||
            value.Area is not (>0 and <double.PositiveInfinity))) return;
        if (key!=null) bodies[key]=value;
        if (profile!=null && value.Beam==null && !value.Oblique) profiles[profile]=value;
    }

    internal BodyMeasure? ReuseBody(ComponentInspections? previous,string? key,string? profile=null)
    {
        if (!Clean) return null;
        if ((previous?.Clean!=true || key==null || !previous.bodies.TryGetValue(key,out var value)) &&
            (profile==null || !profiles.TryGetValue(profile,out value))) return null;
        Hits++;
        if (key!=null) bodies[key]=value;
        return value;
    }

    internal string? Digest(string name, DateTime modified)
    {
        if (!digests.TryGetValue(name, out var entry))
            digests.Add(name, entry = (modified, HashFile(name, modified)));
        return entry.Time == modified ? entry.Hash : null;
    }

    internal static bool OnFixedDrive(string name)
    {
        if (name.Length < 3 || name[1] != ':' || name[2] != '\\' && name[2] != '/') return false;
        try { return new DriveInfo(name.Substring(0, 3)).DriveType == DriveType.Fixed; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException) { return false; }
    }

    internal static string? HashFile(string name, DateTime modified)
    {
        if (!OnFixedDrive(name)) return null;
        try
        {
            var file = new FileInfo(name);
            if (!file.Exists || file.LastWriteTimeUtc != modified || file.Length > 256 * Workload.MiB) return null;
            using var hash = SHA256.Create();
            using var data = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                128 * 1024, FileOptions.SequentialScan);
            var digest = Convert.ToBase64String(hash.ComputeHash(data));
            return File.GetLastWriteTimeUtc(name) == modified ? digest : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or CryptographicException) { return null; }
    }

    internal static string? Identity(ComponentRow row)
    {
        if (row.Kind != ComponentKind.Part || row.SourceDigest == null || row.Problem.Length != 0 ||
            row.PartReference == 0 || row.SourceChanged || row.MissingLink || row.Purchased) return null;
        return string.Join("\0", row.SourceKey, row.PartReference, string.Join(".",row.PartPath),
            row.Stamp, row.FileTime.Ticks, row.SourceDigest, row.NoDrawing, row.ModelNumber, row.SectionName,
            row.NameFromFile,row.AssemblyMachining,row.Occurrence?.LeftHanded,row.Occurrence?.UnchangedWithoutCode);
    }

    internal void Remember(string? identity, ComponentRow row)
    {
        if (Clean && identity != null && !row.HasBodies && !row.SourceChanged && row.Problem == "" &&
            row.FeatureProblem == "" && row.FlatIssue == "")
            inspected[identity] = row.ForBranch(1);
    }

    internal ComponentRow? Reuse(ComponentInspections? previous, string? identity)
    {
        if (!Clean || previous == null || !previous.Clean || identity == null ||
            !previous.inspected.TryGetValue(identity, out var existing)) return null;
        Hits++;
        inspected[identity] = existing;
        return existing.ForBranch(1);
    }
}
