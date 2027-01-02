using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KompasDrawingTools;

// One session per main window. Closing About detaches the view, not the download.
internal sealed class UpdateSession : IDisposable
{
    private const string AutomaticStatus = "Автопроверка каждые 6 часов";
    private readonly HttpClient client;
    private readonly string executable;
    private readonly Func<CatalogData?>? readCatalog;
    private CancellationTokenSource? current;
    private UpdateInstaller? staged;
    private string? folder;
    private string revision = "";
    private bool catalogExpected;
    private bool disposed;

    internal UpdateSession(HttpClient? client = null, string? executable = null, Func<CatalogData?>? readCatalog = null)
    {
        this.client = client ?? GitHubRelease.Client;
        this.executable = executable ?? UpdateInstaller.Executable;
        this.readCatalog = readCatalog;
    }

    internal event Action? Changed;
    internal bool Busy => current != null;
    internal bool Local => folder != null;
    internal bool SourceAvailable { get; private set; } = true;
    internal string SourceDescription => !SourceAvailable ? "Каталог не прочитан · проверка заблокирована" :
        (revision != "" ? "Каталог прочитан" : "Личные настройки") + " · " + (folder ?? "GitHub");
    internal Version? Available { get; private set; }
    internal string Notes { get; private set; } = "";
    internal bool DownloadCancelled { get; private set; }
    internal bool Ready => staged != null;
    internal bool Error { get; private set; }
    internal bool UpToDate { get; private set; }
    internal string Status { get; private set; } = AutomaticStatus;
    internal int Percent { get; private set; } = -1;
    internal void Cancel() => current?.Cancel();

    private void ResetSource()
    {
        Cancel();
        current = null;
        staged?.Dispose();
        staged = null;
        Available = null;
        Notes = "";
        DownloadCancelled = false;
    }

    internal void SourceUnavailable()
    {
        catalogExpected = true;
        SourceAvailable = false;
        ResetSource();
        SetStatus("Проверьте доступ к каталогу и повторите проверку.", true);
    }

    internal void SetSource(string? value, string catalogRevision = "")
    {
        string? next = string.IsNullOrWhiteSpace(value) ? null : value;
        if (SourceAvailable && revision == catalogRevision && string.Equals(folder, next, StringComparison.OrdinalIgnoreCase)) return;
        bool discarded = Ready || Busy;
        folder = next;
        revision = catalogRevision;
        SourceAvailable = true;
        ResetSource();
        if (discarded) { SetStatus("Источник изменён. Повторите проверку.", true); return; }
        SetStatus(Local ? "Вручную, с проверкой SHA-256" : AutomaticStatus);
    }

    internal void SetCatalog(CatalogData? catalog)
    {
        if (catalog == null && catalogExpected) { SourceUnavailable(); return; }
        catalogExpected = catalog != null;
        SetSource(catalog?.UpdateFolder, catalog?.Revision ?? "");
    }

    // Every entry point, including tickets and closing the main window, must use
    // the same successfully read revision. Never fall back to another provider.
    internal bool RefreshSource()
    {
        if (disposed || readCatalog == null) return !disposed && SourceAvailable;
        string oldRevision = revision;
        string? oldFolder = folder;
        bool wasAvailable = SourceAvailable;
        CatalogData? latest;
        try { latest = readCatalog(); }
        catch (Exception) { SourceUnavailable(); return false; }
        SetCatalog(latest);
        if (!SourceAvailable) return false;
        if (wasAvailable && oldRevision == revision && string.Equals(oldFolder, folder, StringComparison.OrdinalIgnoreCase))
            return true;
        SetStatus("Каталог обновлён. Проверьте источник и повторите проверку.", true);
        return false;
    }

    private void SetStatus(string text, bool error = false, int percent = -1, bool upToDate = false)
    {
        Status = text;
        Error = error;
        UpToDate = upToDate;
        Percent = percent;
        Changed?.Invoke();
    }

    internal async Task CheckAsync(Form? owner = null)
    {
        if (disposed || Busy || !RefreshSource() || Ready || (Local && owner == null)) return;
        string? source = folder;
        if (source != null && source.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal) &&
            (!ContentDialog.Ask(owner!, "Проверка сетевой папки", "Проверить версию в сетевой папке?",
                "Проверить",new DialogSubject("Источник обновлений",source,Symbol.Folder,source),source) ||
                !RefreshSource() || source != folder)) return;
        using var request = new CancellationTokenSource();
        current = request;
        var token = request.Token;
        bool Active() => !disposed && current == request && !token.IsCancellationRequested;
        // Keep a known release visible through a retry, even if the second
        // request loses its connection. Changing the source clears it separately.
        DownloadCancelled = false;
        try
        {
            SetStatus(source == null ? "Проверяем выпуски GitHub…" : "Проверяем папку обновлений…");
            byte[] bytes;
            string digest;
            Version version;
            if (source == null)
            {
                var release = await Task.Run(() => GitHubRelease.CheckAsync(client, token), token);
                token.ThrowIfCancellationRequested();
                if (!RefreshSource()) return;
                if (release == null)
                {
                    Available = null;
                    Notes = "";
                    SetStatus("Установлена актуальная версия.", upToDate: true);
                    return;
                }
                Available = version = release.Version;
                Notes = release.Notes;
                digest = release.Digest;
                string label = "Скачиваем версию " + version.ToString(3);
                SetStatus(label, percent: 0);
                var progress = new Progress<int>(p =>
                {
                    if (Active() && Percent >= 0) SetStatus(label, percent: p);
                });
                bytes = await release.DownloadAsync(client, progress, token);
            }
            else
            {
                version = await ReleaseUpdates.ReadVersionAsync(source, token);
                token.ThrowIfCancellationRequested();
                if (!RefreshSource()) return;
                if (version <= ReleaseUpdates.Installed) { SetStatus("В папке нет более новой версии.", upToDate: true); return; }
                if (owner == null || owner.IsDisposed || !owner.Visible) throw new OperationCanceledException();
                using var prompt = new ReleaseDigestDialog(source, version);
                if (prompt.ShowDialog(owner) != DialogResult.OK) throw new OperationCanceledException();
                token.ThrowIfCancellationRequested();
                if (!RefreshSource()) return;
                digest = prompt.Digest;
                SetStatus("Проверяем файл из папки организации…");
                bytes = await ReleaseUpdates.ReadPackageAsync(source, version, digest, token);
            }
            token.ThrowIfCancellationRequested();
            SetStatus("Сверяем SHA-256 и версию файла…");
            var result = await Task.Run(() => UpdateInstaller.Stage(executable, version, digest, bytes), token);
            if (!Active() || !RefreshSource()) { result.Dispose(); throw new OperationCanceledException(); }
            staged = result;
            Available = version;
            SetStatus("Версия " + version.ToString(3) + " проверена и готова к установке.");
        }
        catch (Exception ex)
        {
            if (disposed || current != request) return;
            if (token.IsCancellationRequested || ex is OperationCanceledException && source != null)
            {
                DownloadCancelled = Available != null && source == null;
                SetStatus(DownloadCancelled ? "Загрузка отменена." : "Проверка отменена.");
            }
            else SetStatus(ex switch
            {
                UserInputException or InvalidDataException or TimeoutException => ex.Message,
                UnauthorizedAccessException => "Нет доступа для записи рядом с EXE. Выберите локальную папку с правом записи.",
                BadImageFormatException => "Загруженный файл не является приложением для Windows.",
                OperationCanceledException => "Сервер не ответил вовремя. Повторите проверку.",
                _ when source != null => "Не удалось прочитать или сохранить файл. Проверьте доступ к папкам.",
                _ => "Не удалось получить обновление. Проверьте подключение и доступ к папке программы."
            }, true);
        }
        finally
        {
            if (!disposed && current == request)
            {
                current = null;
                Changed?.Invoke();
            }
        }
    }

    internal void Install()
    {
        if (!RefreshSource()) throw new UserInputException(Status);
        if (disposed || Busy || staged == null) throw new InvalidOperationException("Обновление не готово.");
        try { staged.Start(); }
        catch
        {
            staged.Dispose();
            staged = null;
            SetStatus("Не удалось начать установку. Повторите проверку.", true);
            throw;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Changed = null;
        ResetSource();
    }
}
