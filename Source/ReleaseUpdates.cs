using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

internal static class ReleaseUpdates
{
    internal const string ProjectUrl = "https://github.com/decli-dot/kompas-drawing-tools";
    internal const string ReleasesUrl = ProjectUrl + "/releases";
    internal const string FileName = "KompasDrawingTools.exe";
    internal static readonly Version Installed = typeof(ReleaseUpdates).Assembly.GetName().Version!;
    private const int MaxPackageBytes = 16 * 1024 * 1024;

    internal static bool ValidDigest(string digest) => digest.Length == 64 && digest.All(Uri.IsHexDigit);

    internal static Task<Version> ReadVersionAsync(string folder, CancellationToken token) =>
        ReadWithDeadline(() => Inspect(folder, null, null), token);

    internal static Task<Version> VerifyLocalAsync(string folder, Version expectedVersion,
        string expectedSha256, CancellationToken token)
    {
        if (!ValidDigest(expectedSha256)) throw new UserInputException("Введите 64 знака SHA-256.");
        return ReadWithDeadline(() => Inspect(folder, expectedVersion, expectedSha256), token);
    }

    // The first read is only for comparing versions. A recommendation to install
    // requires a fresh read with an independently obtained digest. Never load
    // executable code, open a network folder in the shell, or replace an EXE.
    private static Version Inspect(string folder, Version? expectedVersion, string? expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder) ||
            !string.Equals(Path.GetFullPath(folder), folder, StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("Выберите полный путь к папке обновлений.");
        var path = Path.Combine(folder, FileName);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length == 0 || input.Length > MaxPackageBytes)
            throw new InvalidDataException("Файл обновления пуст или больше 16 МБ.");
        if (expectedSha256 != null)
        {
            using var sha = SHA256.Create();
            string actual = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 не совпадает. Не запускайте этот файл.");
        }
        var assembly = AssemblyName.GetAssemblyName(path);
        if (assembly.Name != "KompasDrawingTools" || assembly.Version == null)
            throw new InvalidDataException("В папке обновлений находится другое приложение.");
        if (expectedVersion != null && assembly.Version != expectedVersion)
            throw new InvalidDataException("Версия файла изменилась. Повторите проверку.");
        return assembly.Version;
    }

    // Synchronous SMB reads may outlive cancellation. Let the UI retry without
    // queuing unbounded background work or publishing a late result.
    private static readonly SemaphoreSlim Readers = new SemaphoreSlim(2, 2);

    internal static async Task<Version> ReadWithDeadline(Func<Version> read, CancellationToken token,
        int timeoutMs = 8000)
    {
        token.ThrowIfCancellationRequested();
        if (!Readers.Wait(0))
            throw new UserInputException("Предыдущие запросы к папке ещё не завершены. Повторите проверку позже.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task timer = Task.Delay(timeoutMs, deadline.Token);
        var worker = Task.Run(() =>
        {
            try { token.ThrowIfCancellationRequested(); return read(); }
            finally { Readers.Release(); }
        });
        if (await Task.WhenAny(worker, timer).ConfigureAwait(false) == worker)
        {
            deadline.Cancel();
            var value = await worker.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return value;
        }

        _ = worker.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        token.ThrowIfCancellationRequested();
        throw new TimeoutException("Папка не ответила вовремя. Проверьте подключение и повторите проверку.");
    }
}
