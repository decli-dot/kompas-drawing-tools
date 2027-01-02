using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class SupportSelectionDialog : Form
{
    private readonly SupportSelection selection;
    private readonly HashSet<ComponentNode> manual = new();
    private readonly CommandButton automatic = new("Автоматически") { Icon = Symbol.Filter, CurrentTab = true };
    private readonly CommandButton custom = new("Выбрать вручную") { Icon = Symbol.Pen, Name = "manualSelection" };
    private readonly OptionCheck warnings = new("Включить предупреждения");
    private readonly TextBox search = new() { Name = "componentSearch" };
    private readonly Label summary = Caption("", Strong);
    private readonly Label notice = Caption("", Small, Muted);
    private readonly OperationMeter meter = new();
    private readonly CommandButton prepare = new("Подготовить комплект", style: CommandStyle.Accent) { Icon = Symbol.Layers };
    private readonly SquareListView list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false,
        BackColor = Input, ForeColor = Ink, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        AccessibleName = "Позиции сборки", Margin = Padding.Empty, CanCheck=item=>item.Tag is ComponentNode
    };
    private readonly TableLayoutPanel body = Grid(1, 6);
    private CancellationTokenSource? pending;
    private bool filling;
    private int skipped;
    internal string Details { get; private set; } = "";
    internal SupportText Names { get; } = new();

    internal SupportSelectionDialog(AssemblyAnalysis report)
    {
        selection = new SupportSelection(report);
        Configure(this, "Передать только компоненты с ошибками", new Size(966, 658), new Size(748, 548));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        var root = Grid(1, 2);
        Rows(root, 0, 64);
        Controls.Add(root);
        body.Padding = new Padding(18, 8, 18, 2);
        Rows(body, 50, 46, 0, 40, 56, 44);
        root.Controls.Add(body, 0, 0);
        var modes = Grid(3, 1);
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        custom.Margin = new Padding(8, 0, 20, 0);
        modes.Controls.Add(automatic, 0, 0);
        modes.Controls.Add(custom, 1, 0);
        modes.Controls.Add(warnings, 2, 0);
        body.Controls.Add(modes, 0, 0);
        var filter = new InputField(search, "Поиск компонентов", "Обозначение, наименование, подсборка или замечание")
            { Margin = new Padding(0, 2, 0, 8) };
        body.Controls.Add(filter, 0, 1);
        list.Columns.Add("Компонент");
        list.Columns.Add("В составе");
        list.Columns.Add("Проверка");
        list.SizeChanged += (_, _) =>
        {
            int width = Math.Max(1, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 3);
            list.Columns[0].Width = width * 38 / 100;
            list.Columns[1].Width = width / 4;
            list.Columns[2].Width = width - list.Columns[0].Width - list.Columns[1].Width;
        };
        body.Controls.Add(list, 0, 2);
        body.Controls.Add(summary, 0, 3);
        body.Controls.Add(notice, 0, 4);
        body.Controls.Add(meter, 0, 5);
        var cancel = new CommandButton("Отмена");
        root.Controls.Add(AboutDialog.Actions(prepare, cancel), 0, 1);
        CancelButton = cancel;
        cancel.Click += (_, _) => Close();
        automatic.Click += (_, _) => ChangeMode(true);
        custom.Click += (_, _) => ChangeMode(false);
        warnings.CheckedChanged += (_, _) => Populate();
        search.TextChanged += (_, _) => Populate();
        list.ItemCheck += (_, e) =>
        {
            if (filling) return;
            if (!custom.CurrentTab || pending != null || list.Items[e.Index].Tag is not ComponentNode n)
            {
                e.NewValue = e.CurrentValue;
                return;
            }
            if (e.NewValue == CheckState.Checked) manual.Add(n);
            else manual.Remove(n);
            Summary();
        };
        prepare.Click += async (_, _) => await PrepareAsync();
        FormClosing += (_, e) =>
        {
            if (pending == null) return;
            e.Cancel = true;
            meter.CancelPending();
            pending.Cancel();
        };
        Disposed += (_, _) => pending?.Cancel();
        Shown += (_, _) => Populate();
    }

    private void ChangeMode(bool auto)
    {
        automatic.CurrentTab = warnings.Visible = auto;
        custom.CurrentTab = !auto;
        automatic.Invalidate();
        custom.Invalidate();
        Populate();
    }

    private bool Candidate(ComponentNode node) => selection.Automatic(node, warnings.Checked);

    private IEnumerable<ComponentNode> Chosen() => custom.CurrentTab ? manual :
        selection.Positions.Where(n => Candidate(n) && selection.Unavailable(n) == "" && !selection.Outside(n));

    private void Populate()
    {
        filling = true;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            list.CheckBoxes = custom.CurrentTab;
            skipped = 0;
            foreach (var n in selection.Positions)
            {
                if (automatic.CurrentTab && !Candidate(n)) continue;
                string why = selection.Unavailable(n);
                if (why == "" && automatic.CurrentTab && selection.Outside(n)) why = "Вне папки сборки. Выберите вручную";
                if (why != "") skipped++;
                string issue = selection.Problem(n);
                string note = why != "" ? why : selection.Outside(n) ? "Вне папки сборки · " + n.Item.FileName :
                    issue == "" ? "Без замечаний" : issue.Replace('\n', ' ');
                string label = (n.Item.NoDrawing ? "БЧ · " : "") + n.Item.Description +
                    (n.InParent > 1 ? $" × {n.InParent}" : "");
                string tip = n.Path + "\n" + note + (why != "" && issue != "" ? "\n" + issue : "");
                if (tip.IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) < 0 &&
                    label.IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                list.Items.Add(new ListViewItem(new[] { label, n.Parent!.Item.Description, note })
                {
                    Tag = why == "" ? n : null, Checked = custom.CurrentTab && manual.Contains(n),
                    ForeColor = why == "" ? Ink : Muted, ToolTipText = tip
                });
            }
        }
        finally { list.EndUpdate(); filling = false; }
        Summary();
    }

    private void Summary()
    {
        var chosen = Chosen().ToArray();
        int hidden = chosen.Length - list.Items.Cast<ListViewItem>().Count(i => i.Tag is ComponentNode n &&
            (automatic.CurrentTab || manual.Contains(n)));
        summary.Text = $"Выбрано позиций {chosen.Length}   ·   БЧ {chosen.Count(n => n.Item.NoDrawing)}" +
            (hidden > 0 ? $"   ·   вне поиска {hidden}" : "") + (skipped > 0 ? $"   ·   недоступно {skipped}" : "");
        notice.ForeColor = Muted;
        notice.Text = chosen.Length == 0 ? automatic.CurrentTab ?
            "Нет доступных позиций с ошибками. Проверьте предупреждения или выберите детали вручную." :
            "Отметьте детали или тела. Для каждой позиции будут сохранены все её вхождения внутри выбранной ветви." :
            "Используются только сохранённые файлы с диска. Сборки и отдельные тела будут без истории. Перед загрузкой вы увидите список файлов.";
        prepare.Enabled = pending == null && chosen.Length != 0 && selection.Report.Worker != null;
    }

    private async Task PrepareAsync()
    {
        var worker = selection.Report.Worker;
        if (pending != null || worker == null) return;
        using var job = pending = new CancellationTokenSource();
        body.Enabled = prepare.Enabled = false;
        meter.Start("Проверка сохранённых моделей");
        var progress = new Progress<string>(s => { if (!IsDisposed && pending == job) meter.Report(s); });
        try
        {
            selection.Select(Chosen());
            using var package = await worker.InvokeAsync(() => worker.Connect().PrepareSubset(selection, progress, job.Token));
            if (IsDisposed || job.IsCancellationRequested) return;
            meter.Stop();
            using var review = new SupportTransferDialog(selection.Report, subset: package);
            if (review.ShowDialog(this) == DialogResult.OK)
            {
                Details = review.Details;
                Names.Include(review.Names);
                pending = null;
                DialogResult = DialogResult.OK;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SessionDiagnostics.Note($"Выборочный комплект · {ex.GetType().Name} 0x{ex.HResult:X8}");
            if (IsDisposed) return;
            notice.ForeColor = Error;
            notice.Text = ex is UserInputException ? ex.Message : "Не удалось собрать копии. Проверьте модели и связь с КОМПАСом.";
        }
        finally
        {
            pending = null;
            if (!IsDisposed)
            {
                meter.Stop();
                body.Enabled = prepare.Enabled = true;
                if (job.IsCancellationRequested) Close();
            }
        }
    }
}
