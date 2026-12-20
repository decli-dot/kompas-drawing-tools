using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private readonly Dictionary<ComponentRow, ExportResult> results = new();
    private readonly List<(ComponentRow Item, string Text)> warnings = new(), errors = new();
    private readonly Dictionary<ComponentRow, (bool Error, string[] Messages)> operationIssues = new();
    private readonly Dictionary<ComponentRow, string> sizeErrors = new();
    private readonly LinkLabel warningLink = new(), errorLink = new();

    private TableLayoutPanel BuildFeedback()
    {
        var panel = Grid(4, 1);
        Rows(panel, 0);
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.Controls.Add(status, 0, 0);
        void Add(LinkLabel link, int column, Color color, List<(ComponentRow Item, string Text)> list)
        {
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = color;
            link.Font = Small;
            link.AutoSize = true;
            link.Anchor = AnchorStyles.Right;
            link.Margin = new Padding(6, 0, 8, 0);
            link.Visible = false;
            link.LinkClicked += (_, _) =>
            {
                if (Busy || list.Count == 0) return;
                if (list.Count == 1) { GoToIssue(list[0].Item); return; }
                var menu = PrepareMenu();
                foreach (var issue in list)
                {
                    string label = (issue.Item.Description + "  ·  " + issue.Text).Replace("&", "&&");
                    menu.Items.Add(label, null, (_, _) => GoToIssue(issue.Item));
                }
                menu.Show(link, 0, link.Height);
            };
            panel.Controls.Add(link, column, 0);
        }
        Add(warningLink, 1, Warning, warnings);
        Add(errorLink, 2, Error, errors);
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.Controls.Add(backToProduct, 3, 0);
        backToProduct.LinkClicked += (_, _) =>
        {
            if (composition != null) OpenInKompas(composition.Root, resume: true);
        };
        return panel;
    }

    private void ClearIssues()
    {
        errors.Clear();
        warnings.Clear();
        operationIssues.Clear();
        errorLink.Visible = warningLink.Visible = false;
    }

    private void ShowIssues()
    {
        warningLink.Text = $"⚠ Предупреждений {warnings.Count}";
        warningLink.Visible = warnings.Count > 0;
        errorLink.Text = $"Ошибок {errors.Count}";
        errorLink.Visible = errors.Count > 0;
    }

    private void GoToIssue(ComponentRow item)
    {
        if (Busy) return;
        if (SpecificGroup && !InGroup(item)) ChangeParameters(ParameterView.Off);
        if (onlyIssues.Checked && !Occurrences(item).Any(HasIssue)) onlyIssues.Checked = false;
        if (filtering && !FoundItems().Contains(item)) search.Clear();
        var row = RowsInTable.Where(r => Node(r).Item == item).OrderByDescending(r => r.Visible).FirstOrDefault();
        if (row == null) return;
        if (!row.Visible)
        {
            for (var n = Node(row).Parent; n != null; n = n.Parent) collapsed.Remove(n);
            UpdateTree();
        }
        table.CurrentCell = row.Cells["result"];
        table.Focus();
        ShowDetail(false);
    }

    private static bool HasIssue(DataGridViewRow row) => row.Cells["result"].Value is string { Length: > 0 };

    private void RefreshChecks()
    {
        // Reports and cutting plans can add messages without producing an export file.
        operationIssues.Clear();
        var failed = new HashSet<ComponentRow>(errors.Select(x => x.Item));
        foreach (var group in errors.Concat(warnings).GroupBy(x => x.Item, x => x.Text))
            operationIssues[group.Key] = (failed.Contains(group.Key), group.ToArray());
        foreach (var row in RowsInTable) ShowPartCheck(row);
        UpdateIssueCount();
    }

    private void ShowPartCheck(DataGridViewRow row)
    {
        var item = Node(row).Item;
        var messages = new List<string>();
        if (results.TryGetValue(item, out var result)) messages.AddRange(result.Errors);
        if (sizeErrors.TryGetValue(item, out var sizeError)) messages.Add(sizeError);
        if (item.PreviewProblem.Length != 0) messages.Add(item.PreviewProblem);
        bool failure = messages.Count != 0 || item.ReportProblem;
        if (operationIssues.TryGetValue(item, out var latest))
        {
            failure |= latest.Error;
            messages.AddRange(latest.Messages);
        }
        messages.AddRange(ProductionItem.ModelIssues(item));
        messages.AddRange(item.SheetIssues);
        if (review.TryGetValue(item, out var found)) messages.AddRange(found);
        if (result != null) messages.AddRange(result.Warnings);

        var cell = row.Cells["result"];
        string text = string.Join("\n", messages.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        if (!Equals(cell.Value, text)) cell.Value = text;
        cell.ToolTipText = text.Length==0 && verified.Contains(item) ? "Проверено без замечаний" : text;
        cell.Style.SelectionForeColor = cell.Style.ForeColor = failure ? Error : Warning;

        // Keep successful files and regular dimensions out of the diagnostics column.
        string details = result?.Details ?? "";
        row.Cells["select"].ToolTipText = details.Length != 0 ? details :
            item.CanDxf || item.CanIges ? production.Naming.Stem(item) + (item.CanDxf ? ".dxf" : ".igs") : item.BlankHint;
        if (sizeError != null) row.Cells["size"].ToolTipText = sizeError;
        else if (item.Flange != null) row.Cells["size"].ToolTipText = item.Flange.Summary(Checked(item,"allowance"));
        else if (item.Blank != null && item.PrepareBlank) row.Cells["size"].ToolTipText = item.Blank.Description;
    }

    private void RefreshPartCheck(ComponentRow item)
    {
        foreach (var row in Occurrences(item)) ShowPartCheck(row);
        if (table.CurrentRow?.Tag is ComponentNode current && current.Item == item) ShowDetail(false);
    }

    private bool ReviewOnly => composition is { StandalonePart: true, PositionCount: 1 } part &&
        !part.Product.CanDxf && !part.Product.CanIges;

    private void UpdateActions()
    {
        int total = composition?.Rows.Count(r => r.CanDxf || r.CanIges) ?? 0;
        bool hasSelection = selected.Count > 0;
        export.Icon=Symbol.Download;
        exportAll.Icon=Busy?Symbol.Stop:Symbol.Download;
        bool folderMenu = InReports || ReviewOnly;
        exportMenu.Icon=folderMenu?Symbol.Folder:Symbol.Down;
        exportMenu.Style=folderMenu?CommandStyle.Standard:CommandStyle.Accent;
        exportMenu.IconColor=Blue;
        export.Style = hasSelection ? CommandStyle.Accent : CommandStyle.Standard;
        exportAll.Style = hasSelection && !Busy ? CommandStyle.Standard : CommandStyle.Accent;
        string label = Width < this.Dp(495) ? "Выбранное" : "Выгрузить выбранное";
        export.Text = hasSelection ? $"{label} ({selected.Count})" : label;
        bool single = composition is { StandalonePart: true, PositionCount: 1 };
        exportAll.Text = Busy ? "Остановить" :
            single && total == 1 ? (composition!.Product.CanDxf ? "Выгрузить DXF" : "Выгрузить IGES") :
            total == 0 ? "Выгрузить всё" : $"Выгрузить всё ({total})";
        export.Size = export.GetPreferredSize(Size.Empty);
        exportAll.Size = exportAll.GetPreferredSize(Size.Empty);
        export.Enabled = !Busy && hasSelection;
        markMenu.Visible = composition != null && !Busy && !folderMenu;
        export.Visible = hasSelection && !Busy && !folderMenu;
        exportAll.Visible = Busy || composition != null && !hasSelection && !folderMenu;
        CaptionButton(exportMenu,folderMenu ? "Папка и настройки ▾" : "");
        exportMenu.AccessibleName = folderMenu ? "Папка и настройки" : "Варианты выгрузки и папки";
        exportMenu.Enabled = !Busy && composition != null;
        exportMenu.Visible = composition != null && !Busy;
        report.Visible = !Busy && log.Count != 0 && Width >= this.Dp(580);
        exportMenu.Parent?.PerformLayout();
        UpdateIssueCount();
    }

    private void UpdateIssueCount()
    {
        int count = rowsByItem.Count(p => p.Value.Any(HasIssue));
        string label = Width < this.Dp(600) ? "Замечания" : "С замечаниями";
        onlyIssues.Text = count > 0 ? label + " (" + count + ")" : label;
        onlyIssues.Size = new Size(TextRenderer.MeasureText(onlyIssues.Text,this.UiFont(Small)).Width+this.Dp(43),this.Dp(32));
    }

    private void ShowSelection()
    {
        UpdateActions();
        if (Busy || composition == null) return;
        if (ReviewOnly) { Message("Для этой детали нет DXF или IGES."); return; }
        bool some = selected.Count != 0;
        var items = some ? selected.ToList() : composition.Rows.Where(r => r.CanDxf || r.CanIges).ToList();
        var text = new List<string> { some ? $"Выбрано {items.Count}" :
            composition.StandalonePart ? "Деталь · 1 шт." : $"Вся сборка · {items.Count}" };
        int hidden = filtering ? selected.Except(FoundItems()).Count() : 0;
        if (hidden > 0) text.Add(SpecificGroup ? $"вне списка {hidden}" : $"скрыто поиском {hidden}");
        if (items.Any(r => r.CanDxf)) text.Add($"DXF {items.Count(r => r.CanDxf)}");
        int frw = items.Count(r => Checked(r, "frw"));
        if (frw > 0) text.Add($"FRW {frw}");
        if (items.Any(r => r.CanIges)) text.Add($"IGES {items.Count(r => r.CanIges)}");
        Message(string.Join("  ·  ", text));
    }
}
