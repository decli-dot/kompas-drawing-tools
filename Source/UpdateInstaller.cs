using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KompasDrawingTools;

// The running EXE cannot replace itself on Windows. A temporary copy of the
// installed release waits for this instance to finish its normal shutdown.
internal sealed class UpdateInstaller : IDisposable
{
    private const string Prefix = ".kdt-update-";
    private const string Payload = "package.tmp";
    private const string Rollback = "previous.tmp";
    private static readonly Version FirstAutoUpdate = new(0, 8, 0, 0);
    private const string Signal = @"Local\KompasDrawingTools.Started.";
    internal const string Apply = "--apply-update";
    internal const string Updated = "--updated";

    internal static string Executable => typeof(UpdateInstaller).Assembly.Location;
    private readonly string target, directory, digest;
    internal readonly Version Version;
    private bool handedOff;
    private string Helper => Path.Combine(directory, Path.GetFileName(target));
    private string Package => Path.Combine(directory, Payload);

    private UpdateInstaller(string target, string directory, Version version, string digest) =>
        (this.target, this.directory, Version, this.digest) = (target, directory, version, digest);

    internal static UpdateInstaller Stage(string executable, Version version, string digest, byte[] bytes)
    {
        if (version <= ReleaseUpdates.Installed || !ReleaseUpdates.ValidDigest(digest) ||
            bytes.Length is 0 or > ReleaseUpdates.MaxPackageBytes)
            throw new InvalidDataException("Файл не подходит для обновления.");
        string target = Path.GetFullPath(executable);
        if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(target)!).DriveType == DriveType.Network ||
            (File.GetAttributes(target) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
            throw new UserInputException("Для автоустановки поместите EXE в доступную для записи локальную папку.");
        var directory = Path.Combine(Path.GetDirectoryName(target)!, Prefix + Guid.NewGuid().ToString("N"));
        var staging = Directory.CreateDirectory(directory);
        var update = new UpdateInstaller(target, directory, version, digest);
        try
        {
            staging.Attributes |= FileAttributes.Hidden;
            using (var file = new FileStream(update.Package, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
            update.Verify();
            return update;
        }
        catch { update.Dispose(); throw; }
    }

    private void Verify()
    {
        if (Version <= ReleaseUpdates.Installed || !ReleaseUpdates.ValidDigest(digest) ||
            (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(Package) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Не удалось подтвердить файл обновления.");
        ReleaseUpdates.InspectFile(Package, Version, digest);
    }

    private static ProcessStartInfo StartInfo(string exe, string arguments) => new(exe, arguments)
    {
        WorkingDirectory = Path.GetDirectoryName(exe)!,
        UseShellExecute = false,
        CreateNoWindow = true
    };

    // Called only after the user explicitly requests a restart and all normal
    // close guards have accepted. No shell, elevation or command-line paths.
    internal void Start()
    {
        Verify();
        if (!string.Equals(target, Executable, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Запущен другой экземпляр программы.");
        File.Copy(target, Helper, false);
        try
        {
            using var current = Process.GetCurrentProcess();
            var start = StartInfo(Helper, Apply);
            start.RedirectStandardInput = true;
            using var helper = Process.Start(start) ?? throw new IOException("Не удалось запустить установку.");
            using (var pipe = helper.StandardInput)
                pipe.WriteLine(current.Id + " " + Version + " " + digest);
            handedOff = true;
        }
        catch { TryDelete(Helper); throw; }
    }

    private static bool SameFile(string first, string second)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        if (a.Length != b.Length) return false;
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(a)) == Convert.ToBase64String(sha.ComputeHash(b));
    }

    internal static void RunHelper()
    {
        string helper = Executable;
        string dir = Path.GetDirectoryName(helper)!;
        string name = Path.GetFileName(dir);
        if (!name.StartsWith(Prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name.Substring(Prefix.Length), "N", out var id) || !Console.IsInputRedirected)
            return;
        string target = Path.Combine(Path.GetDirectoryName(dir)!, Path.GetFileName(helper));
        try
        {
            string[]? fields = Console.ReadLine()?.Split(' ');
            if (fields == null || fields.Length != 3 || !int.TryParse(fields[0], out int pid) ||
                !Version.TryParse(fields[1], out var version)) return;
            using var update = new UpdateInstaller(target, dir, version, fields[2]) { handedOff = true };
            try
            {
                using var parent = Process.GetProcessById(pid);
                if (!parent.WaitForExit(60000)) throw new IOException("Приложение ещё работает.");
            }
            catch (ArgumentException) { /* The parent has already exited. */ }

            if (!SameFile(target, helper)) throw new IOException("Установленный файл уже изменился.");
            string ticket = id.ToString("N");
            try { update.Replace(() => Launch(target, ticket)); }
            catch (Exception ex)
            {
                // Dismiss the helper's dialog before restarting. The restored app
                // needs the same startup handshake to release the staging folder.
                ReportError(ex);
                if (File.Exists(target) && SameFile(target, helper)) Launch(target, ticket);
            }
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private static void ReportError(Exception ex) => ContentDialog.Inform(null, "Обновление программы",
        "Не удалось завершить обновление. Проверьте доступ к папке и закройте другие экземпляры программы.\r\n\r\n" + ex.Message);

    private static bool? Launch(string target, string ticket)
    {
        using var started = new EventWaitHandle(false, EventResetMode.ManualReset, Signal + ticket);
        using var app = Process.Start(StartInfo(target, Updated + " " + ticket));
        if (app == null) return false;
        for (int i = 0; i < 240; i++)
        {
            if (started.WaitOne(250)) return true;
            if (app.HasExited) return started.WaitOne(0);
        }
        // A live process may still be waiting for the user or KOMPAS.
        return app.HasExited ? started.WaitOne(0) : null;
    }

    // Keep the rollback image in this transaction's directory on the same volume.
    internal void Replace(Func<bool?> launch)
    {
        Verify();
        string backup = Path.Combine(directory, Rollback);
        if (File.Exists(backup) || (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Нельзя безопасно заменить файл.");
        File.Replace(Package, target, backup);
        try
        {
            using var guard = File.OpenRead(target);
            ReleaseUpdates.InspectFile(target, Version, digest);
            bool? ready = launch();
            if (ready == null) return; // Leave the rollback image until the window actually opens.
            if (!ready.Value) throw new IOException("Новая версия не запустилась.");
        }
        catch
        {
            File.Replace(backup, target, null);
            throw;
        }
        // Cleanup errors must never roll back an already running application.
        TryDelete(backup);
    }

    internal static void TrackStartup(Form form, string ticket, string? executable = null)
    {
        if (!Guid.TryParseExact(ticket, "N", out var id)) return;
        // Hold the signal across slow Shown handlers, even if the helper times out.
        EventWaitHandle started;
        try { started = EventWaitHandle.OpenExisting(Signal + ticket); }
        catch (WaitHandleCannotBeOpenedException) { return; }
        catch (UnauthorizedAccessException) { return; }
        Task cleanup = Task.CompletedTask;
        form.Shown += (_, _) =>
        {
            if (form.IsDisposed) return;
            started.Set();
            cleanup = Task.Run(() => CleanupAsync(executable ?? Executable, id));
        };
        form.Disposed += (_, _) =>
        {
            started.Dispose();
            // A quick close must give the helper time to exit and release its image.
            if (!cleanup.IsCompleted) Task.WaitAny(new[] { cleanup }, 2000);
        };
    }

    private static async Task CleanupAsync(string executable, Guid id)
    {
        string ticket = id.ToString("N");
        string dir = Path.Combine(Path.GetDirectoryName(executable)!, Prefix + ticket);
        string helper = Path.Combine(dir, Path.GetFileName(executable));
        // Windows may still be using the helper image. Only remove known files.
        for (int i = 0; i < 20 && Directory.Exists(dir); i++)
        {
            if (i > 0) await Task.Delay(500).ConfigureAwait(false);
            try
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
                if (i == 0 && File.Exists(helper))
                {
                    try { RemoveLegacyBackups(executable, helper); }
                    catch (Exception ex) when (Unavailable(ex)) { /* Always finish staging cleanup. */ }
                }
                File.Delete(helper);
                File.Delete(Path.Combine(dir, Payload));
                File.Delete(Path.Combine(dir, Rollback));
                Directory.Delete(dir);
                return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidDataException or BadImageFormatException or System.Security.SecurityException;

    // Older installers used <running EXE>.<version>.<first 8 GUID digits>.bak.
    // They kept no history of the GUIDs, so also verify the assembly without running it.
    private static void RemoveLegacyBackups(string executable, string helper)
    {
        var folder = Directory.GetParent(executable)!;
        if (((folder.Attributes | File.GetAttributes(helper)) & FileAttributes.ReparsePoint) != 0) return;
        var previous = ReleaseUpdates.InspectFile(helper, null, null);
        if (previous >= ReleaseUpdates.Installed) return; // Also called when restarting after rollback.

        string prefix = Path.GetFileName(executable) + ".";
        foreach (var file in folder.EnumerateFiles(prefix + "*.bak", SearchOption.TopDirectoryOnly))
        {
            if (!file.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var match = Regex.Match(file.Name.Substring(prefix.Length),
                @"\A([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})\.[0-9a-f]{8}\.bak\z");
            if (!match.Success) continue;
            try
            {
                if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0) continue;
                var version = ReleaseUpdates.InspectFile(file.FullName, null, null);
                if (version < FirstAutoUpdate || version > previous || version.Revision != 0 ||
                    version.ToString(3) != match.Groups[1].Value) continue;
                if (version == previous)
                {
                    if (!SameFile(helper, file.FullName)) continue;
                }
                else if (FileVersionInfo.GetVersionInfo(file.FullName).OriginalFilename != ReleaseUpdates.FileName)
                    continue;
                file.Delete();
            }
            catch (Exception ex) when (Unavailable(ex)) { /* Skip this file and check the others. */ }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (handedOff) return;
        TryDelete(Package);
        try { Directory.Delete(directory); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
