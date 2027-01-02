using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace KompasDrawingTools;

// Inspect registrations, not the running object table. A closed editor, an empty
// session or a document being edited says nothing about the installation.
internal sealed class ComponentReport
{
    internal enum Problem { None, Windows, Runtime, Registry, Editor, Version, Api, Pdf }

    internal readonly struct Server
    {
        internal readonly string? File;
        internal readonly int Major;
        internal Server(string? file, int major) => (File, Major) = (file, major);
        internal bool Unknown => Major < 0;
        internal bool Found => Major > 0;
    }

    internal readonly Problem Issue;
    internal readonly (Symbol Icon, string Name, string Status, bool Attention)[] Rows;
    internal bool Ready => Issue == Problem.None;
    internal bool Required => Issue is Problem.Windows or Problem.Runtime;

    internal bool PdfUnknown { get; }

    private static Server Editor(Server five, Server seven, Server installed) =>
        five.Major==23 ? five : seven.Major==23 ? seven : installed.Found ? installed : five.Found ? five : seven;

    internal ComponentReport(bool x64, int? release, Server five, Server seven, bool? pdf, Server installed=default)
    {
        bool connected = five.Major == 23 && seven.Major == 23 &&
            string.Equals(five.File, seven.File, StringComparison.OrdinalIgnoreCase);
        var editor = Editor(five,seven,installed);
        bool unknown = five.Unknown || seven.Unknown || (!editor.Found && installed.Unknown);
        bool wrong = editor.Found && editor.Major != 23;
        PdfUnknown = pdf == null;
        Issue = !x64 ? Problem.Windows :
            release == null ? Problem.Registry :
            !FrameworkCheck.Supported(release) ? Problem.Runtime :
            unknown ? Problem.Registry :
            !editor.Found ? Problem.Editor :
            wrong ? Problem.Version :
            !connected ? Problem.Api :
            pdf != true ? Problem.Pdf : Problem.None;

        string cad = !editor.Found ? (unknown ? "Не удалось проверить" : "Не найден") :
            wrong ? "Найдена версия " + editor.Major : "Установлен";
        string api = unknown ? "Не удалось проверить" :
            !five.Found && !seven.Found ? "Не найдены" : !five.Found ? "Не найден API 5" :
            !seven.Found ? "Не найден API 7" : five.Major != 23 || seven.Major != 23 ? "Другая версия КОМПАСа" :
            !connected ? "Разные установки" : "API 5 и 7 зарегистрированы";
        Rows = new[]
        {
            (Symbol.Windows, "Windows x64", x64 ? "Подходит" : "Нужна Windows x64", !x64),
            (Symbol.Layers, "Microsoft .NET Framework", FrameworkCheck.Describe(release), !FrameworkCheck.Supported(release)),
            (Symbol.Assembly, "КОМПАС-3D v23", cad, !editor.Found || wrong),
            (Symbol.Link, "Интерфейсы КОМПАСа", api, !connected),
            (Symbol.Drawing, "Конвертер чертежей в PDF",
                pdf == true ? "Найден" : pdf == false ? "Не найден" : "Не проверен", editor.Major == 23 && pdf != true)
        };
    }

    internal static ComponentReport Read()
    {
        var five = Inspect(5);
        var seven = Inspect(7);
        // A broken/missing COM registration does not mean the editor was removed.
        var installed = five.Major==23 || seven.Major==23 ? default : AppPath(RegistryHive.CurrentUser);
        if (five.Major!=23 && seven.Major!=23 && !installed.Found)
        {
            var machine=AppPath(RegistryHive.LocalMachine);
            if (machine.Found || !installed.Unknown) installed=machine;
        }
        var editor = Editor(five,seven,installed);
        bool? pdf = null;
        if (editor.Major == 23 && editor.File != null)
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(editor.File)!, "Pdf2d.dll");
                pdf = new FileInfo(path).Length > 0;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { pdf = false; }
            catch (Exception ex) when (Unavailable(ex)) { }
        }
        return new ComponentReport(Environment.Is64BitOperatingSystem && Environment.Is64BitProcess,
            FrameworkCheck.Read(), five, seven, pdf, installed);
    }

    private static bool Unavailable(Exception ex) => ex is IOException or SecurityException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception;

    private static Server AppPath(RegistryHive hive)
    {
        try
        {
            using var root=RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\KOMPAS.exe");
            return key==null ? default : InspectFile(key.GetValue(null) as string);
        }
        catch (Exception ex) when (Unavailable(ex)) { return new Server(null,-1); }
    }

    private static Server Inspect(int api)
    {
        try
        {
            using var classes = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Registry64);
            using var progId = classes.OpenSubKey(@"KOMPAS.Application." + api + @"\CLSID");
            if (!Guid.TryParse(progId?.GetValue(null) as string, out var id)) return default;
            using var server = classes.OpenSubKey(@"CLSID\" + id.ToString("B") + @"\LocalServer32");
            if (server == null) return default;
            return InspectFile((server.GetValue("ServerExecutable") ?? server.GetValue(null)) as string);
        }
        catch (Exception ex) when (Unavailable(ex)) { return new Server(null, -1); }
    }

    private static Server InspectFile(string? command)
    {
        try
        {
            string? file = ServerPath(command);
            if (file == null || !ComponentInspections.OnFixedDrive(file)) return new Server(null, -1);
            var info = FileVersionInfo.GetVersionInfo(file);
            return new Server(file, info.FileMajorPart > 0 ? info.FileMajorPart : -1);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return default; }
    }

    // LocalServer32 can include switches such as /Automation. Never run the
    // command, search PATH, or access a network server during this check.
    internal static string? ServerPath(string? command)
    {
        string line = (command ?? "").Trim();
        const string suffix = @"\KOMPAS.exe";
        if (line.StartsWith("\"", StringComparison.Ordinal))
        {
            int quote = line.IndexOf('"', 1);
            if (quote < 0) return null;
            line = line.Substring(1, quote - 1);
        }
        else
        {
            int end = line.IndexOf(suffix, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return null;
            end += suffix.Length;
            if (line.Length > end && !char.IsWhiteSpace(line[end])) return null;
            line = line.Substring(0, end);
        }
        return line.Length > 3 && char.IsLetter(line[0]) && line[1] == ':' && line[2] == '\\' &&
            line.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? line : null;
    }
}
