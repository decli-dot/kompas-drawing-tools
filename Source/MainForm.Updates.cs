using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class MainForm
{
    private CancellationTokenSource? folderCheck;

    private async Task CheckUpdates(bool manual)
    {
        if (!manual) return;
        if (folderCheck != null)
        {
            folderCheck.Cancel();
            return;
        }

        string? folder = catalog.UpdateFolder;
        string installed = ReleaseUpdates.Installed.ToString(3);
        using var request = new CancellationTokenSource();
        void StopCheck(object? sender, FormClosedEventArgs args) => request.Cancel();
        bool Active() => !IsDisposed && !Disposing && !request.IsCancellationRequested && catalog.UpdateFolder == folder;
        try
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                if (ContentDialog.Ask(this, "Релизы на GitHub",
                    "Установлена версия " + installed + ". Открыть страницу релизов в браузере?" +
                    "\r\n\r\nНужен вход в GitHub с доступом к закрытому репозиторию decli-dot/kompas-drawing-tools." +
                    " Сравните версию и проверьте SHA-256 скачанного файла перед запуском.", "Открыть GitHub"))
                    Process.Start(new ProcessStartInfo(ReleaseUpdates.ReleasesUrl) { UseShellExecute = true })?.Dispose();
                return;
            }

            if (folder!.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal) &&
                !ContentDialog.Ask(this, "Проверка сетевой папки",
                    "Проверить версию приложения в этой сетевой папке?\r\n\r\n" + folder, "Проверить"))
                return;

            folderCheck = request;
            FormClosed += StopCheck;
            updates.Text = "Отменить проверку";
            updates.Size = updates.GetPreferredSize(Size.Empty);
            var version = await ReleaseUpdates.ReadVersionAsync(folder!, request.Token);
            if (!Active()) return;
            if (version <= ReleaseUpdates.Installed)
            {
                ContentDialog.Inform(this, "Обновления",
                    "Установлена версия " + installed + ". В папке версия " + version.ToString(3) +
                    ". Обновление не требуется.");
                return;
            }

            using var prompt = new ReleaseDigestDialog(folder!, version);
            if (prompt.ShowDialog(this) != DialogResult.OK || !Active()) return;
            await ReleaseUpdates.VerifyLocalAsync(folder!, version, prompt.Digest, request.Token);
            if (Active())
                ContentDialog.Inform(this, "Проверка завершена",
                    "Версия " + version.ToString(3) + ". SHA-256 совпадает с введённым значением." +
                    "\r\n\r\nПрограмма не заменяла и не запускала файл. Для установки закройте текущую версию." +
                    "\r\n\r\n" + Path.Combine(folder!, ReleaseUpdates.FileName));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (Active())
                ContentDialog.Inform(this, "Обновления", string.IsNullOrWhiteSpace(folder)
                    ? "Не удалось открыть браузер. Страница релизов — " + ReleaseUpdates.ReleasesUrl
                    : ex is UserInputException || ex is InvalidDataException || ex is TimeoutException
                        ? ex.Message
                        : "Не удалось прочитать KompasDrawingTools.exe. Проверьте доступ к папке и файл обновления.");
        }
        finally
        {
            FormClosed -= StopCheck;
            if (folderCheck == request)
            {
                folderCheck = null;
                if (!IsDisposed && !Disposing)
                {
                    updates.Text = "Проверить обновления";
                    updates.Size = updates.GetPreferredSize(Size.Empty);
                }
            }
        }
    }
}

internal sealed class ReleaseDigestDialog : Form
{
    private readonly TextBox input = new TextBox();
    internal string Digest => input.Text.Trim();

    internal ReleaseDigestDialog(string folder, Version version)
    {
        Configure(this, "Проверка обновления", new Size(660, 258), new Size(490, 295));
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        var grid = Grid(1, 6);
        grid.Padding = new Padding(20, 8, 20, 10);
        Rows(grid, 38, 32, 50, 34, 28, 0);
        grid.Controls.Add(Caption("Доступна версия " + version.ToString(3), Section), 0, 0);
        grid.Controls.Add(new TextBox
        {
            Text = Path.Combine(folder, ReleaseUpdates.FileName), AccessibleName = "Путь к файлу",
            ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Canvas, ForeColor = Ink,
            Dock = DockStyle.Fill
        }, 0, 1);
        grid.Controls.Add(Caption("Вставьте SHA-256 файла EXE от автора из независимого источника. " +
            "Не используйте контрольную сумму из той же папки.", Body), 0, 2);
        grid.Controls.Add(new InputField(input, "Ожидаемая контрольная сумма SHA-256"), 0, 3);
        var hint = Caption("Нужны 64 шестнадцатеричных знака.", Small, Muted);
        grid.Controls.Add(hint, 0, 4);
        grid.Controls.Add(AdminWindows.Actions(out var verify, out var cancel, "Проверить"), 0, 5);
        Controls.Add(grid);
        verify.DialogResult = DialogResult.OK;
        verify.Enabled = false;
        input.TextChanged += (_, _) =>
        {
            verify.Enabled = ReleaseUpdates.ValidDigest(Digest);
            hint.Text = verify.Enabled ? "Формат SHA-256 верный." : "Нужны 64 знака от 0 до 9 и от A до F.";
        };
        AcceptButton = verify;
        CancelButton = cancel;
        ActiveControl = input;
    }
}
