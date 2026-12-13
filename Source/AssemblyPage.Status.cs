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
    private readonly LinkLabel warningLink = new(), errorLink = new();

    private TableLayoutPanel BuildFeedback()
    {
        var panel = Grid(3, 1);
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
        return panel;
    }

    private void ClearIssues()
    {
        errors.Clear();
        warnings.Clear();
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
        if (onlyIssues.Checked && !HasIssue(item)) onlyIssues.Checked = false;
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
        detail.Text = item.Description + "  ·  " + string.Join("  ·  ",
            errors.Concat(warnings).Where(x => x.Item == item).Select(x => x.Text));
    }

    private void ShowResult(DataGridViewRow row, ExportResult result)
    {
        var component = Node(row).Item;
        var cell = row.Cells["result"];
        cell.Value = result.Summary + (component.Warning.Length > 0 ? "  ·  " + component.Warning : "");
        cell.ToolTipText = (component.Warning + "\r\n" + result.Details).Trim();
        cell.Style.ForeColor = result.Errors.Count > 0 ? Error :
            result.Warnings.Count > 0 || component.Warning.Length > 0 ? Warning : Accent;
    }

    private void UpdateActions()
    {
        int total = composition?.Rows.Count(r => r.CanDxf || r.CanIges) ?? 0;
        bool hasSelection = selected.Count > 0;
        export.Style = hasSelection ? CommandStyle.Accent : CommandStyle.Standard;
        exportAll.Style = hasSelection && !Busy ? CommandStyle.Standard : CommandStyle.Accent;
        string label = Width < this.Dp(495) ? "Выбранное" : "Выгрузить выбранное";
        export.Text = hasSelection ? $"{label} ({selected.Count})" : label;
        exportAll.Text = Busy ? "Остановить" : total == 0 ? "Выгрузить всё" : $"Выгрузить всё ({total})";
        export.Size = export.GetPreferredSize(Size.Empty);
        exportAll.Size = exportAll.GetPreferredSize(Size.Empty);
        export.Enabled = !Busy && hasSelection;
        found.Enabled = !Busy && FoundItems().Any(r => Eligible(r, "select"));
    }

    private void ShowSelection()
    {
        UpdateActions();
        if (Busy || composition == null) return;
        bool some = selected.Count != 0;
        var items = some ? selected.ToList() : composition.Rows.Where(r => r.CanDxf || r.CanIges).ToList();
        var text = new List<string> { some ? $"Выбрано {items.Count}" : $"Вся сборка · {items.Count}" };
        int hidden = filtering ? selected.Except(FoundItems()).Count() : 0;
        if (hidden > 0) text.Add($"скрыто поиском {hidden}");
        if (items.Any(r => r.CanDxf)) text.Add($"DXF {items.Count(r => r.CanDxf)}");
        int frw = items.Count(r => Checked(r, "frw"));
        if (frw > 0) text.Add($"FRW {frw}");
        if (items.Any(r => r.CanIges)) text.Add($"IGES {items.Count(r => r.CanIges)}");
        Message(string.Join("  ·  ", text));
    }
}
