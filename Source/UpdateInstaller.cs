using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

// The running EXE cannot replace itself on Windows. A temporary copy of the
// installed release waits for this instance to finish its normal shutdown.
internal sealed class UpdateInstaller : IDisposable
{
    private const string Prefix = ".kdt-update-";
    private const string Payload = "package.tmp";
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
        Directory.CreateDirectory(directory);
        var update = new UpdateInstaller(target, directory, version, digest);
        try
        {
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
        string? error = null;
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
            using var started = new EventWaitHandle(false, EventResetMode.ManualReset, Signal + ticket);
            string backup = target + "." + SupportMail.Version + "." + ticket.Substring(0,8) + ".bak";
            try
            {
                update.Replace(backup, () =>
                {
                    using var app = Process.Start(StartInfo(target, Updated + " " + ticket));
                    if (app == null) return false;
                    for (int i = 0; i < 240; i++)
                    {
                        if (started.WaitOne(250)) return true;
                        if (app.HasExited) return started.WaitOne(0);
                    }
                    // Never kill or roll back a live process waiting for a user or KOMPAS.
                    return !app.HasExited;
                });
            }
            catch
            {
                if (File.Exists(target) && SameFile(target, helper))
                    Process.Start(StartInfo(target, Updated + " " + ticket))?.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            error = "Не удалось завершить обновление. Проверьте доступ к папке и закройте другие экземпляры программы.\r\n\r\n" + ex.Message;
        }
        if (error != null) ContentDialog.Inform(null, "Обновление программы", error);
    }

    // Both files and the backup live on the same volume. Recheck the actual
    // destination before launching it, even if staging succeeded earlier.
    internal void Replace(string backup, Func<bool> launch)
    {
        Verify();
        if (File.Exists(backup) || (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Нельзя безопасно заменить файл.");
        File.Replace(Package, target, backup);
        try
        {
            using var guard = File.OpenRead(target);
            ReleaseUpdates.InspectFile(target, Version, digest);
            if (!launch()) throw new IOException("Новая версия не запустилась.");
        }
        catch
        {
            File.Replace(backup, target, null);
            throw;
        }
    }

    internal static void ConfirmStartup(string ticket)
    {
        if (!Guid.TryParseExact(ticket, "N", out _)) return;
        try
        {
            using var started = EventWaitHandle.OpenExisting(Signal + ticket);
            started.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return; }
        catch (UnauthorizedAccessException) { return; }
        string dir = Path.Combine(Path.GetDirectoryName(Executable)!, Prefix + ticket);
        _ = Task.Run(async () =>
        {
            // Allow the helper time to release its own image. Only remove the
            // two known files, never recursively delete a directory.
            for (int i = 0; i < 20 && Directory.Exists(dir); i++)
            {
                await Task.Delay(500).ConfigureAwait(false);
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
                    File.Delete(Path.Combine(dir, Path.GetFileName(Executable)));
                    File.Delete(Path.Combine(dir, Payload));
                    Directory.Delete(dir);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { return; }
            }
        });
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
