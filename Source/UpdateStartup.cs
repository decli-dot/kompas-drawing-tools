using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class UpdateInstaller
{
    // The only persistent pointer is beside this EXE. It carries a GUID, versions
    // and hashes, never a path to run or remove. All paths are derived locally.
    internal sealed class FirstStart
    {
        private const string Suffix = ".kdt-startup";
        private const string Magic = "KDT.Startup.1";
        private const string Shown = "\nShown";
        private readonly string target, directory, record, previousDigest;
        internal readonly string Ticket;
        internal readonly Version Previous, Current;
        internal bool Confirmed { get; private set; }
        internal bool Restored { get; private set; }
        private string Marker => target + Suffix;
        internal string Backup => Path.Combine(directory, Rollback);

        private FirstStart(string target, string ticket, Version current, string digest,
            Version previous, string previousDigest)
        {
            this.target = target;
            Ticket = ticket;
            Current = current;
            Previous = previous;
            this.previousDigest = previousDigest;
            directory = Path.Combine(Path.GetDirectoryName(target)!, Prefix + ticket);
            record = string.Join("\n", Magic, ticket, current, digest, previous, previousDigest);
        }

        private void CheckHelper()
        {
            string helper = Path.Combine(directory, Path.GetFileName(target));
            if (!File.Exists(helper)) return;
            CheckLocal(helper);
            ReleaseUpdates.InspectFile(helper, Previous, previousDigest);
        }

        private static void CheckLocal(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Для восстановления нужна обычная локальная копия.");
        }

        private static string Hash(string file)
        {
            using var stream = File.OpenRead(file);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal static FirstStart Create(string target, string directory, string previous, Version current, string digest)
        {
            CheckLocal(directory);
            CheckLocal(previous);
            using var guard = File.OpenRead(previous);
            var version = ReleaseUpdates.InspectFile(previous, null, null);
            string ticket = Path.GetFileName(directory).Substring(Prefix.Length);
            var state = new FirstStart(target, ticket, current, digest, version, Hash(previous));
            if (version >= current || !Guid.TryParseExact(ticket, "N", out _) ||
                !directory.Equals(state.directory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Не удалось подтвердить предыдущую версию.");
            state.CheckHelper();
            state.WriteRecord(false);
            return state;
        }

        // Never append in place. A loss of power during acknowledgment must leave
        // either the original recovery choice or the complete Shown receipt.
        private void WriteRecord(bool confirm)
        {
            CheckLocal(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    byte[] data = Encoding.UTF8.GetBytes(confirm ? record + Shown : record);
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (!confirm) File.Move(temporary, Marker);
                else
                {
                    if (ReadMarker(Marker) != record) return;
                    File.Replace(temporary, Marker, null);
                    Confirmed = true;
                }
            }
            finally { if (created) TryDelete(temporary); }
        }

        private static string ReadMarker(string path)
        {
            CheckLocal(path);
            using var stream = File.OpenRead(path);
            if (stream.Length > 512) throw new InvalidDataException("Повреждена запись о запуске обновления.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        internal static FirstStart? Read(string target)
        {
            if (target.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(target)!).DriveType == DriveType.Network || !File.Exists(target + Suffix))
                return null;
            string text = ReadMarker(target + Suffix);
            string[] fields = text.Split('\n');
            if (fields.Length is not (6 or 7) || fields[0] != Magic ||
                !Guid.TryParseExact(fields[1], "N", out _) || !Version.TryParse(fields[2], out var current) ||
                !Version.TryParse(fields[4], out var previous) || previous >= current || previous.Build < 0 || current.Build < 0 ||
                !ReleaseUpdates.ValidDigest(fields[3]) || !ReleaseUpdates.ValidDigest(fields[5]) ||
                fields.Length == 7 && fields[6] != "Shown")
                throw new InvalidDataException("Не удалось прочитать запись о запуске обновления.");
            var state = new FirstStart(target, fields[1], current, fields[3], previous, fields[5]);
            if (text != state.record && text != state.record + Shown)
                throw new InvalidDataException("Неверный формат записи о запуске обновления.");
            CheckLocal(target);
            CheckLocal(state.directory);
            state.CheckHelper();
            state.Confirmed = text == state.record + Shown;
            state.Restored = ReleaseUpdates.InspectFile(target, null, null) == previous;
            string package = Path.Combine(state.directory, Payload);
            if (File.Exists(package))
            {
                CheckLocal(package);
                ReleaseUpdates.InspectFile(package, current, fields[3]);
            }
            if (state.Restored)
            {
                ReleaseUpdates.InspectFile(target, previous, fields[5]);
                if (File.Exists(state.Backup)) state.VerifyPrevious();
            }
            else
            {
                ReleaseUpdates.InspectFile(target, current, fields[3]);
                if (!state.Confirmed || File.Exists(state.Backup)) state.VerifyPrevious();
            }
            return state;
        }

        internal void VerifyPrevious()
        {
            CheckLocal(directory);
            CheckLocal(Backup);
            ReleaseUpdates.InspectFile(Backup, Previous, previousDigest);
        }

        internal void SavePrevious(string destination)
        {
            string path = Path.GetFullPath(destination);
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network)
                throw new UserInputException("Для копии EXE выберите отдельную локальную папку.");
            using var guard = File.OpenRead(Backup);
            VerifyPrevious();
            string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    guard.CopyTo(output);
                    output.Flush(true);
                }
                ReleaseUpdates.InspectFile(temp, Previous, previousDigest);
                File.Move(temp, path); // Never replace the running EXE or a user's other copy.
            }
            finally { if (created) TryDelete(temp); }
        }

        // The durable acknowledgment also covers losing the helper immediately
        // after Shown, before it receives the in-memory event.
        internal void Confirm()
        {
            if (Confirmed) return;
            try { WriteRecord(true); }
            catch (Exception ex) when (Unavailable(ex)) { }
        }

        internal void Forget()
        {
            try
            {
                string text = ReadMarker(Marker);
                if (text == record || text == record + Shown) TryDelete(Marker);
            }
            catch (Exception ex) when (Unavailable(ex)) { }
        }

        internal Task CleanupAsync() => UpdateInstaller.CleanupAsync(target, Guid.ParseExact(Ticket, "N"), this);
    }

    internal static bool ReviewStartup(ref string ticket)
    {
        FirstStart? startup;
        try
        {
            startup = FirstStart.Read(Executable);
            if (Guid.TryParseExact(ticket, "N", out _) && (startup == null || startup.Ticket == ticket) &&
                EventWaitHandle.TryOpenExisting(Signal + ticket, out var active))
            {
                using var started = active;
                // A previous release may have started this version without a record.
                // Capture its verified backup before the potentially long MainForm constructor.
                if (startup == null) CaptureLegacyStart(ticket);
                return true;
            }
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            ContentDialog.Warn(null, "Не удалось проверить состояние обновления",
                "Служебные файлы оставлены на месте. Проверьте копию прежней версии перед использованием.", ex.Message);
            return true;
        }
        if (startup == null) return true;
        ticket = startup.Ticket;
        if (startup.Confirmed || startup.Restored) return true;
        using var review = new ContentDialog("Первый запуск не завершён",
            "Окно версии " + startup.Current.ToString(3) + " не открылось. Сохраните проверенную версию " +
            startup.Previous.ToString(3) + " отдельным файлом или повторите запуск новой версии.\r\n\r\n" +
            "После открытия рабочего окна программа удалит служебную копию. При отмене она останется на месте.",
            "Сохранить копию…", "Повторить запуск", details: startup.Backup);
        var choice = review.ShowDialog();
        if (choice != DialogResult.OK) return choice == DialogResult.No;
        using var save = new SaveFileDialog { Title = "Сохранить предыдущую версию", RestoreDirectory = true, OverwritePrompt = false,
            Filter = "Программа (*.exe)|*.exe", AddExtension = true, DefaultExt = "exe",
            FileName = Path.GetFileNameWithoutExtension(Executable) + "-v" + startup.Previous.ToString(3) + ".exe" };
        while (save.ShowDialog() == DialogResult.OK)
        {
            if (File.Exists(save.FileName))
            {
                ContentDialog.Warn(null, "Это имя занято", "Укажите другое имя для копии программы.");
                continue;
            }
            try
            {
                startup.SavePrevious(save.FileName);
                ContentDialog.Inform(null, "Предыдущая версия сохранена", "Откройте проверенную копию вручную.\r\n" + save.FileName);
            }
            catch (Exception ex) { ContentDialog.Fail(null, "Не удалось сохранить предыдущую версию", ex); }
            break;
        }
        return false;
    }

    private static void CaptureLegacyStart(string ticket)
    {
        string folder = Path.Combine(Path.GetDirectoryName(Executable)!, Prefix + ticket);
        string backup = Path.Combine(folder, Rollback);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 || !File.Exists(backup) ||
            !File.Exists(Path.Combine(folder, Path.GetFileName(Executable)))) return;
        using var stream = File.OpenRead(Executable);
        using var sha = SHA256.Create();
        FirstStart.Create(Executable, folder, backup, ReleaseUpdates.Installed,
            BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""));
    }
}
