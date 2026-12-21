using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace KompasDrawingTools;

// Optional, user-local, display-only cache of clean native M3D projections.
// DPAPI authenticates the record against the model identity and Windows user.
// No marshalled objects, filenames, labels, 3D meshes or executable payloads.
internal sealed class SheetPreviewStore
{
    private const long Capacity = 10L * 1024 * Workload.MiB;
    private const int MaxRecord = 16 * 1024 * 1024;
    private readonly string folder;
    private readonly long capacity;
    internal SheetPreviewStore(string folder, long capacity = Capacity)
        => (this.folder, this.capacity) = (folder, capacity);

    private (string File, byte[] Key)? Address(ComponentRow row)
    {
        if (row.Kind != ComponentKind.Part || !row.Sheet || row.FromSolid || !row.CanDxf ||
            row.SourceDigest == null || row.SourceChanged || row.HasBodies ||
            !string.Equals(Path.GetExtension(row.FileName), ".m3d", StringComparison.OrdinalIgnoreCase)) return null;
        var id = string.Join("\0", typeof(SheetPreviewStore).Module.ModuleVersionId, row.SourceDigest,
            row.Key, row.FileTime.Ticks, row.Stamp, row.ExportMarking, row.NoDrawing, row.Unfold,
            row.ModelThickness?.ToString("R", CultureInfo.InvariantCulture), row.RolledShell);
        using var sha = SHA256.Create();
        var key = sha.ComputeHash(Encoding.UTF8.GetBytes(id));
        return (Path.Combine(folder, BitConverter.ToString(key).Replace("-", "") + ".kdtflat"), key);
    }

    private static bool Unavailable(Exception ex) => ex is IOException or InvalidDataException or
        UnauthorizedAccessException or System.Security.SecurityException or CryptographicException or
        UserInputException or ArgumentException or NotSupportedException or OverflowException;

    internal ExportResult? Find(ComponentRow row)
    {
        try
        {
            if (Address(row) is not { } address) return null;
            var file = new FileInfo(address.File);
            if (!file.Exists || file.Length is < 1 or > MaxRecord ||
                ComponentInspections.HashFile(row.FileName, row.FileTime) != row.SourceDigest) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file.FullName), address.Key, DataProtectionScope.CurrentUser);
            using var input = new BinaryReader(new MemoryStream(bytes, false));
            return Read(input);
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    internal void Save(ComponentRow row, ExportResult result)
    {
        if (result.FromPreviewStore || result.FlatOptions != ExportOptions.None ||
            result.Errors.Count != 0 || result.Warnings.Count != 0 ||
            result.Preview is not CuttingDxf flat || !flat.Closed || flat.Geometry.Count > 100000 ||
            flat.Geometry.Any(c => c.Style != CuttingDxf.Cut && c.Style != CuttingDxf.Fold && !c.Chamfer) ||
            result.Bends.Count != flat.Geometry.Count(c => c.Style == CuttingDxf.Fold)) return;
        try
        {
            if (Address(row) is not { } address) return;
            var drive = new DriveInfo(Path.GetPathRoot(folder)!);
            if (drive.DriveType != DriveType.Fixed || drive.AvailableFreeSpace < 2L * 1024 * Workload.MiB) return;
            using var buffer = new MemoryStream();
            using (var output = new BinaryWriter(buffer, Encoding.UTF8, true))
            {
                output.Write(result.Dimensions);
                output.Write(flat.Geometry.Count);
                foreach (var curve in flat.Geometry)
                {
                    output.Write(curve.Kind);
                    output.Write(curve.Style);
                    output.Write(curve.EllipseArea ?? 0);
                    WriteArray(output, curve.Points);
                    WriteArray(output, curve.Weights);
                    WriteArray(output, curve.Knots);
                    if (buffer.Length > MaxRecord) return;
                }
                foreach (var bend in result.Bends)
                {
                    WriteArray(output, bend.Axis);
                    output.Write(bend.Inward);
                    output.Write(bend.Sweep);
                    output.Write(bend.InnerRadius ?? 0);
                    WriteVector(output, bend.From);
                    WriteVector(output, bend.To);
                }
            }
            if (buffer.Length > MaxRecord) return;
            var bytes = ProtectedData.Protect(buffer.ToArray(), address.Key, DataProtectionScope.CurrentUser);
            if (bytes.Length > MaxRecord || bytes.Length > capacity) return;
            var dir = Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(address.File)) File.Replace(temp, address.File, null);
                else File.Move(temp, address.File);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }

            long size = 0;
            foreach (var entry in dir.EnumerateFiles("*.kdtflat").Where(f => f.Name.Length == 72 &&
                f.Name.Take(64).All(Uri.IsHexDigit)).OrderByDescending(f => f.LastWriteTimeUtc))
            {
                size += entry.Length;
                if (size > capacity) entry.Delete();
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { /* Preview caching is optional. */ }
    }

    private static void WriteVector(BinaryWriter output, Vector3 p)
    {
        output.Write(p.X);
        output.Write(p.Y);
        output.Write(p.Z);
    }

    private static void WriteArray(BinaryWriter output, double[] values)
    {
        output.Write(values.Length);
        foreach (double value in values) output.Write(value);
    }

    private static double[] ReadArray(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > 1_000_000 || count * 8L > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException();
        if (count == 0) return Array.Empty<double>();
        var values = new double[count];
        for (int i = 0; i < count; i++) values[i] = reader.ReadDouble();
        return values;
    }

    private static ExportResult Read(BinaryReader input)
    {
        var flat = new CuttingDxf();
        var result = new ExportResult { Preview = flat, FromPreviewStore = true, Dimensions = input.ReadString() };
        int count = input.ReadInt32();
        if (count is < 1 or > 100000) throw new InvalidDataException();
        for (int i = 0; i < count; i++)
        {
            string kind = input.ReadString();
            int style = input.ReadInt32();
            double area = input.ReadDouble();
            var p = ReadArray(input);
            var weights = ReadArray(input);
            var knots = ReadArray(input);
            switch (kind, style, p.Length)
            {
                case ("LINE", CuttingDxf.Cut, 4): flat.Line(p[0],p[1],p[2],p[3]); break;
                case ("LINE", CuttingDxf.Fold, 4): flat.Bend(p[0],p[1],p[2],p[3]); break;
                // Chamfers are the only thin geometry allowed in this display-only cache.
                case ("LINE", CuttingDxf.Thin, 4): flat.Line(p[0],p[1],p[2],p[3],chamfer:true); break;
                case ("ARC", CuttingDxf.Thin, 5): flat.Arc(p[0],p[1],p[2],p[3],p[4],false,chamfer:true); break;
                case ("CIRCLE", CuttingDxf.Cut, 3): flat.Circle(p[0],p[1],p[2]); break;
                case ("ARC", CuttingDxf.Cut, 5): flat.Arc(p[0],p[1],p[2],p[3],p[4],false); break;
                case ("SPLINE", CuttingDxf.Cut, _): flat.Spline(p,weights,knots,ellipseArea:area==0 ? null : area); break;
                default: throw new InvalidDataException();
            }
        }
        if (!flat.Closed || flat.Geometry.Count != count) throw new InvalidDataException();
        Vector3 Point() => new(input.ReadSingle(),input.ReadSingle(),input.ReadSingle());
        foreach (var line in flat.Geometry.Where(c => c.Style == CuttingDxf.Fold))
        {
            var axis = ReadArray(input);
            if (!axis.SequenceEqual(line.Points)) throw new InvalidDataException();
            result.Bends.Add(new KompasAssembly.BendLocation(line.Points, input.ReadBoolean(),
                input.ReadDouble(), input.ReadDouble(), Point(), Point()));
        }
        if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException();
        return result;
    }
}
