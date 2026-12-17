using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace KompasDrawingTools;

internal static class DocumentAlbum
{
    private static readonly Lazy<Assembly> Pdf = new(() =>
    {
        using var dll = typeof(DocumentAlbum).Assembly.GetManifestResourceStream("PdfSharp.dll")!;
        using var buffer = new MemoryStream();
        dll.CopyTo(buffer);
        return Assembly.Load(buffer.ToArray());
    });

    private static Assembly? Resolve(object sender, ResolveEventArgs args) =>
        new AssemblyName(args.Name).Name == "PdfSharp" ? Pdf.Value : null;

    // Accept only the PDFs just produced by our own KOMPAS converter.
    internal static int Write(IEnumerable<string> files, string path, CancellationToken token)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try { return Merge(files, path, token); }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= Resolve; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Merge(IEnumerable<string> files, string path, CancellationToken token)
    {
        using var album = new PdfDocument();
        foreach (string file in files)
        {
            token.ThrowIfCancellationRequested();
            using var input = PdfReader.Open(file, PdfDocumentOpenMode.Import);
            if (input.PageCount == 0) throw new UserInputException("В PDF нет листов. " + Path.GetFileName(file));
            foreach (PdfPage page in input.Pages) album.AddPage(page);
        }
        token.ThrowIfCancellationRequested();
        if (album.PageCount == 0) throw new UserInputException("В комплекте нет листов.");
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        album.Save(output, false);
        return album.PageCount;
    }
}
