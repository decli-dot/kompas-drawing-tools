using System;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class MainForm
{
    private readonly UpdateSession updateSession = new();
    private bool installOnClose;
    private Version? notifiedVersion;
    private NotifyIcon? notification;
    private readonly System.Windows.Forms.Timer updateClock = new() { Interval = 4000 };
    private readonly System.Windows.Forms.Timer hideNotice = new() { Interval = 30000 };
    private readonly System.Windows.Forms.Timer ticketClock = new() { Interval = 12000 };
    private readonly System.Threading.CancellationTokenSource ticketLifetime = new();

    private void ScheduleUpdates()
    {
        updateClock.Tick += async (_, _) =>
        {
            updateClock.Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds;
            if (preferencesError == null) await updateSession.CheckAsync();
        };
        updateClock.Start();
        ticketClock.Tick += async (_, _) =>
        {
            ticketClock.Interval = (int)TimeSpan.FromHours(1).TotalMilliseconds;
            if (!TicketClient.Shared.Configured || OwnedForms.Any(f => f is AboutDialog)) return;
            try { await TicketStore.Current.RefreshAsync(TicketClient.Shared, ticketLifetime.Token); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { SessionDiagnostics.Note($"Фоновая проверка обращений · {ex.GetType().Name}"); }
            catch (OperationCanceledException) { }
        };
        ticketClock.Start();
    }

    private void BindUpdates(CommandButton about, ToolTip hints)
    {
        void RefreshNotice()
        {
            var version = updateSession.Available;
            bool show = version != null && (updateSession.Ready || updateSession.Error);
            int unread = TicketStore.Current.Unread;
            string suffix = unread > 0 ? $" · Обращения ({unread})" : "";
            string title = (show ? "Доступна версия " + version!.ToString(3) : "О программе, обновления и связь с автором") + suffix;
            if (title == about.AccessibleName) return;
            about.Text = (show ? "О программе · " + version!.ToString(3) : "О программе") + suffix;
            about.Highlight = show || unread > 0;
            about.Icon = show ? Symbol.Refresh : unread > 0 ? Symbol.List : Symbol.Info;
            about.AccessibleName = title;
            hints.SetToolTip(about, title + " (F1)");
            about.Parent?.PerformLayout();
            if (!show || notifiedVersion == version || !IsHandleCreated) return;
            notifiedVersion = version;
            if (OwnedForms.Any(f => f is AboutDialog) || AppIcon == null) return;
            try
            {
                notification?.Dispose();
                notification = new NotifyIcon { Icon = AppIcon, Text = "Инструменты для КОМПАС-3D", Visible = true };
                notification.BalloonTipClicked += (_, _) =>
                {
                    if (IsDisposed || !Enabled) return;
                    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    Activate();
                    ShowAbout();
                };
                notification.ShowBalloonTip(10000, title, updateSession.Ready
                    ? "Обновление скачано. Нажмите, чтобы установить и перезапустить программу."
                    : "Откройте «О программе», чтобы повторить загрузку.", ToolTipIcon.Info);
                hideNotice.Stop();
                hideNotice.Start();
            }
            catch (System.ComponentModel.Win32Exception) { /* The in-app notice is still available. */ }
        }

        hideNotice.Tick += (_, _) => { hideNotice.Stop(); notification?.Dispose(); notification = null; };
        updateSession.Changed += RefreshNotice;
        TicketStore.Current.Changed += RefreshNotice;
        TicketStore.Current.All();
        RefreshNotice();
        Disposed += (_, _) =>
        {
            updateClock.Dispose();
            ticketClock.Dispose();
            if (!ticketLifetime.IsCancellationRequested) ticketLifetime.Cancel();
            ticketLifetime.Dispose();
            TicketStore.Current.Changed -= RefreshNotice;
            hideNotice.Dispose();
            notification?.Dispose();
            updateSession.Dispose();
        };
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || !installOnClose || e.CloseReason != CloseReason.UserClosing) return;
        try { updateSession.Install(); }
        catch (Exception ex)
        {
            e.Cancel = true;
            ContentDialog.Inform(this, "Не удалось начать обновление", ex.Message);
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
