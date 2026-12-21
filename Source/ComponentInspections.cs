using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace KompasDrawingTools;

// A read still walks the live occurrence tree and reads identity, fields, load
// state, validity and update stamps. Reuse just the expensive interrogation of
// a saved, single-body leaf. Keep pre-aggregation copies, never editable rows.
internal sealed class ComponentInspections
{
    private readonly Dictionary<string, ComponentRow> inspected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> digests = new(StringComparer.OrdinalIgnoreCase);
    internal int Hits { get; private set; }
    internal bool Clean;

    internal string? Digest(string name, DateTime modified)
    {
        if (!digests.TryGetValue(name, out var hash))
            digests.Add(name, hash = HashFile(name, modified));
        return hash;
    }

    internal static string? HashFile(string name, DateTime modified)
    {
        try
        {
            if (name.Length < 3 || name[1] != ':' || new DriveInfo(name.Substring(0, 3)).DriveType != DriveType.Fixed)
                return null;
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
