using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace KompasDrawingTools;

// History belongs only to this workstation's personal settings. Never serialize a
// source document path or reuse an export from a different file or embodiment.
[DataContract]
internal sealed class ReportDestination
{
    [DataMember(Order=0)] public string Product { get; set; }="";
    [DataMember(Order=1,EmitDefaultValue=false)] public string? Export { get; set; }
    [DataMember(Order=2,EmitDefaultValue=false)] public string? Manual { get; set; }

    internal string Current(string fallback) => Manual ?? Export ?? fallback;
}

internal sealed class ReportDestinations
{
    private const int Limit=12;
    private List<ReportDestination> records;
    internal ReportDestinations(Preferences? preferences)
    {
        records=(preferences?.ReportFolders ?? Array.Empty<ReportDestination>())
            .Where(r=>r?.Product?.Length==64).Take(Limit).ToList();
    }

    internal ReportDestination For(ComponentRow product)
    {
        using var sha=SHA256.Create();
        string key=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(product.Key.ToUpperInvariant()))).Replace("-","");
        if(product.FileName.IndexOfAny(Path.GetInvalidPathChars())>=0 || !Path.IsPathRooted(product.FileName))
            key="session-"+key;
        var entry=records.FirstOrDefault(r=>r.Product==key);
        string? Valid(string? value)
        {
            if(string.IsNullOrEmpty(value)) return null;
            try
            {
                string verified=ExportDestination.Resolve(value!,product);
                return string.Equals(value,verified,StringComparison.OrdinalIgnoreCase) ? verified : null;
            }
            catch(Exception ex) when(ex is UserInputException or IOException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            { return null; }
        }
        return new ReportDestination {Product=key,Export=Valid(entry?.Export),Manual=Valid(entry?.Manual)};
    }

    internal bool Set(ComponentRow product,string path,bool successfulExport,Action<Action<Preferences>>? persist=null)
    {
        var value=For(product);
        string current=ExportDestination.Resolve(path,product);
        string? export=successfulExport ? current : value.Export;
        string? manual=string.Equals(current,export,StringComparison.OrdinalIgnoreCase) ? null : current;
        if(value.Export==export && value.Manual==manual) return false;
        value.Export=export;
        value.Manual=manual;
        // Keep the previous selection and allow a retry when settings cannot be saved.
        var next=new List<ReportDestination> {value};
        next.AddRange(records.Where(r=>r.Product!=value.Product).Take(Limit-1));
        persist?.Invoke(p=>Save(p,next));
        records=next;
        return true;
    }

    internal void Save(Preferences preferences) => Save(preferences,records);

    private static void Save(Preferences preferences,IEnumerable<ReportDestination> folders) =>
        preferences.ReportFolders=folders.Where(r=>r.Product.Length==64).ToArray();
}
