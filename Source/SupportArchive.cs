using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip;

namespace KompasDrawingTools;

internal static class SupportArchive
{
    private static readonly Dictionary<string, Assembly> Libraries = new();
    internal static Assembly? Resolve(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name;
        if (name is not ("ICSharpCode.SharpZipLib" or "System.Memory" or "System.Buffers" or
            "System.Numerics.Vectors" or "System.Runtime.CompilerServices.Unsafe" or "System.Threading.Tasks.Extensions"))
            return null;
        lock (Libraries)
        {
            if (!Libraries.TryGetValue(name, out var result))
            {
                using var stream = typeof(SupportArchive).Assembly.GetManifestResourceStream(name + ".dll")!;
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                Libraries.Add(name, result = Assembly.Load(buffer.ToArray()));
            }
            return result;
        }
    }

    internal static string Write(Stream destination, SupportModels.Model[] models, IProgress<int>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long size = SupportModels.Validate(models);
        byte[] bytes = new byte[24];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        string password = Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_');
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try { Encrypt(destination, models, size, password, progress, token); }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= Resolve; }
        token.ThrowIfCancellationRequested();
        foreach (var file in models) file.Verify();
        return password;
    }

    // WinZip AES leaves entry names visible. Wrap the entire inner ZIP,
    // including its directory, in a single encrypted entry with a fixed name.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Encrypt(Stream destination, SupportModels.Model[] models, long size, string password,
        IProgress<int>? progress, CancellationToken token)
    {
        using var encrypted = new ZipOutputStream(destination) { IsStreamOwner = false, Password = password };
        encrypted.SetLevel(0);
        encrypted.PutNextEntry(new ZipEntry("Assembly.zip") { AESKeySize = 256 });
        // Track offsets in the unencrypted byte stream. Framework ZipArchive
        // can use the backing stream's encrypted position for the central directory.
        using var bundle = new ZipOutputStream(encrypted) { IsStreamOwner = false, UseZip64 = UseZip64.Off };
        bundle.SetLevel(1);
        long written = 0;
        int prior = -1;
        var block = new byte[81920];
        foreach (var model in models)
        {
            token.ThrowIfCancellationRequested();
            model.Verify();
            using var input = new FileStream(model.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length != model.Size) throw new UserInputException("Изменился размер файла. Проверьте состав.");
            bundle.PutNextEntry(new ZipEntry(model.Entry) { IsUnicodeText = true, Size = model.Size });
            long remaining = model.Size;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                int n = input.Read(block, 0, (int)Math.Min(block.Length, remaining));
                if (n == 0) throw new EndOfStreamException();
                bundle.Write(block, 0, n);
                remaining -= n;
                written += n;
                int value = (int)(written * 40 / Math.Max(size, 1));
                if (value != prior) progress?.Report(prior = value);
            }
            bundle.CloseEntry();
        }
    }
}
