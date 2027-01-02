using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class SupportRecoveryDialog : Form
{
    private readonly TextBox key = new() { ReadOnly = true };
    private readonly TextBox map = new() { ReadOnly = true };
    private readonly TextBox password = new() { UseSystemPasswordChar = true };
    private readonly Label passwordLabel = Caption("",Strong);
    private readonly CommandButton current = new("Текущий ключ") { Icon=Symbol.Back };
    private readonly Label status = Caption("", Body, Muted);
    private readonly OperationMeter meter = new();
    private readonly CommandButton restore = new("Восстановить копии", style: CommandStyle.Accent) { Icon = Symbol.Layers };
    private readonly CommandButton backup = new("Экспорт ключа…") { Icon = Symbol.Download };
    private readonly CommandButton close = new("Закрыть");
    private readonly TableLayoutPanel fields = Grid(1, 9);
    private readonly bool local;
    private CancellationTokenSource? pending;

    internal SupportRecoveryDialog() : this(File.Exists(SupportOwner.LocalKey)) { }

    internal SupportRecoveryDialog(bool local)
    {
        this.local=local;
        Configure(this, "Восстановить имена моделей", new Size(714, 506), new Size(650, 508));
        StartPosition = FormStartPosition.CenterScreen;
        var root = Grid(1, 2);
        Rows(root, 0, 64);
        Controls.Add(root);
        fields.Padding = new Padding(20, 8, 20, 0);
        Rows(fields, 56, 28, 42, 28, 42, 32, 40, 0, 46);
        root.Controls.Add(fields, 0, 0);
        fields.Controls.Add(Caption("Распакуйте комплект в отдельную папку. Выберите файл .kdtmap рядом с моделями. Программа сверит файлы и создаст копии в новой папке.", Body), 0, 0);
        void FileRow(int row, TextBox input, string label, string filter, string placeholder)
        {
            fields.Controls.Add(Caption(label, Strong), 0, row);
            var bar = Grid(3, 1);
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var select = new CommandButton("Выбрать…") { Icon = Symbol.Folder, Margin = new Padding(10, 0, 0, 0) };
            bar.Controls.Add(new InputField(input, label, placeholder) { Margin = new Padding(0, 3, 0, 3) }, 0, 0);
            bar.Controls.Add(select, 1, 0);
            if (input==key && local)
            {
                current.Margin=new Padding(8,0,0,0);
                bar.Controls.Add(current,2,0);
                current.Click+=(_,_)=>key.Clear();
            }
            fields.Controls.Add(bar, 0, row + 1);
            select.Click += (_, _) =>
            {
                using var picker = new OpenFileDialog { Title = label, Filter = filter, RestoreDirectory = true };
                if (picker.ShowDialog(this) == DialogResult.OK) input.Text = picker.FileName;
            };
            input.TextChanged += (_, _) => RefreshButtons();
        }
        FileRow(1, map, "Зашифрованная таблица имён", "Таблица имён|*.kdtmap", "Из полученного комплекта");
        FileRow(3, key, "Закрытый ключ", "Закрытый ключ|*.kdtkey", local ? "Ключ текущего пользователя Windows" : "Выберите файл .kdtkey");
        fields.Controls.Add(passwordLabel,0,5);
        fields.Controls.Add(new InputField(password, "Пароль ключа") { Margin = new Padding(0, 2, 0, 2) }, 0, 6);
        fields.Controls.Add(status, 0, 7);
        fields.Controls.Add(meter, 0, 8);
        root.Controls.Add(AboutDialog.Actions(restore, backup, close), 0, 1);
        void KeyMode()
        {
            bool useCurrent=local && key.TextLength==0;
            password.Clear();
            current.Visible=local && !useCurrent;
            backup.Visible=useCurrent;
            passwordLabel.Text=password.AccessibleName=useCurrent
                ? "Пароль только для экспорта ключа · от 14 символов"
                : "Пароль файла .kdtkey · обязателен для восстановления";
            status.ForeColor=Muted;
            SetLiveText(status,useCurrent
                ? "Для восстановления на этом ПК пароль не нужен. Задайте пароль для переноса ключа на другой компьютер."
                : "Выберите файл ключа и введите его пароль. Программа не сохраняет их на этом компьютере.");
            RefreshButtons();
        }
        key.TextChanged+=(_,_)=>KeyMode();
        KeyMode();
        password.TextChanged += (_, _) => RefreshButtons();
        restore.Click += async (_, _) => await Execute(false);
        backup.Click += async (_, _) => await Execute(true);
        close.Click += (_, _) => Close();
        CancelButton = close;
        FormClosing += (_, e) =>
        {
            if (pending == null) return;
            e.Cancel = true;
            meter.CancelPending();
            pending.Cancel();
        };
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        restore.Enabled = pending == null && map.Text != "" && (key.Text != "" ? password.Text.Length > 0 : local);
        backup.Enabled = pending == null && local && key.Text == "" && password.Text.Trim().Length >= 14;
    }

    private async Task Execute(bool export)
    {
        if (pending != null) return;
        string table = map.Text, source = key.Text, pass = password.Text, target = "";
        if (export)
        {
            using var picker = new SaveFileDialog { Title = "Сохранить ключ в новом файле", Filter = "Закрытый ключ|*.kdtkey",
                FileName = "SupportOwner.kdtkey", RestoreDirectory = true, DefaultExt = "kdtkey" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            target = picker.FileName;
        }
        using var job = pending = new CancellationTokenSource();
        password.Clear();
        fields.Enabled = false;
        close.Text = "Остановить";
        status.Text = "";
        meter.Start(export ? "Защита ключа паролем" : "Проверка таблицы и моделей");
        var progress = new Progress<string>(s => { if (pending == job && !IsDisposed) meter.Report(s); });
        try
        {
            if (export)
            {
                await Task.Run(() => SupportOwner.Export(target, pass));
                status.Text = "Ключ сохранён в " + target;
            }
            else
            {
                using var worker = new AssemblyWorker();
                string result = await worker.InvokeAsync(() => SupportPrivacy.Recover(table, source, pass, progress, job.Token));
                status.Text = "Готово. " + result;
                Process.Start(new ProcessStartInfo(result) { UseShellExecute = true })?.Dispose();
            }
            status.ForeColor = Ink;
        }
        catch (Exception ex)
        {
            status.ForeColor = Error;
            status.Text = ex is CryptographicException ? "Проверьте пароль, ключ получателя и целостность таблицы." :
                ex is UserInputException ? ex.Message : ex is OperationCanceledException ? "Остановлено." :
                "Проверьте доступ к файлам и КОМПАСу. Для экспорта выберите новое имя файла.";
        }
        finally
        {
            pending = null;
            meter.Stop();
            fields.Enabled = true;
            close.Text = "Закрыть";
            RefreshButtons();
        }
    }
}
