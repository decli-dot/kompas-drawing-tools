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
    // File creation failures are kept separate from inspection errors. Only the former
    // can make an export incomplete.
    private readonly List<(ComponentRow Item, string Text)> errors = new();
    private readonly List<(ComponentRow Item, ReviewIssue Issue)> notices = new();
    private readonly Dictionary<ComponentRow, ReviewIssue[]> operationIssues = new();
    private readonly Dictionary<ComponentRow, ReviewIssue[]> partIssues = new();
    private readonly Dictionary<ComponentRow, string> sizeErrors = new();

    // A disabled native LinkLabel draws embossed system text, unreadable on dark panels.
    private sealed class IssueCounter : LinkLabel
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            // LinkLabel paints its own background in OnPaint. A disabled
            // counter must also clear the pixels of the previous count.
            e.Graphics.Clear(Behind(this));
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Disabled,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
        }
    }

    private readonly IssueCounter errorLink = new(), warningLink = new(), recommendationLink = new();
    private bool showCounts, splitCounts;
    private IssueLevel? issueFilter;
    private bool FilteringIssues => issueFilter.HasValue || onlyIssues.Checked;

    internal void ShowStatus()
    {
        var source = composition?.Complete;
        if (status.Text.Length==0) ContentDialog.Inform(this,PageTitle,"Сообщений о текущей операции нет.");
        else if (source is { CanIgnoreAssemblyChanges: true, IgnoringAssemblyChanges: false } &&
            (status.Text == source.SourceNotice || status.Text == SourceChoiceReminder))
            ChooseAssemblySource(source);
        else if (source != null && status.Text == source.SourceNotice)
            ShowBlockedSource(this,source);
        else if (status.ForeColor == Warning)
            ContentDialog.Warn(this,"Проверьте результат",status.Text);
        else if (status.LiveSetting==System.Windows.Forms.Automation.AutomationLiveSetting.Assertive)
            ContentDialog.Fail(this,"Проверьте результат",status.Text);
        else ContentDialog.Inform(this,PageTitle,status.Text);
    }

    private static Color IssueColor(IssueLevel level) => level switch
    {
        IssueLevel.Error => Error,
        IssueLevel.Warning => Warning,
        _ => SystemInformation.HighContrast ? Ink : Blue
    };

    private Panel BuildFeedback()
    {
        var panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        status.Dock = DockStyle.None;
        panel.Controls.Add(status);
        void Add(LinkLabel link, IssueLevel level)
        {
            link.Font = Small;
            link.AutoSize = true;
            link.Visible = false;
            link.LinkClicked += (_, _) => ToggleIssueFilter(level);
            link.KeyDown += (_, e) =>
            {
                if (e.KeyData != Keys.Space) return;
                e.SuppressKeyPress = true;
                ToggleIssueFilter(level);
            };
            panel.Controls.Add(link);
        }
        Add(errorLink, IssueLevel.Error);
        Add(warningLink, IssueLevel.Warning);
        Add(recommendationLink, IssueLevel.Recommendation);
        backToProduct.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        panel.Controls.Add(backToProduct);
        backToProduct.LinkClicked += (_, _) =>
        {
            if (composition != null) OpenInKompas(composition.Root, resume: true);
        };
        panel.VisibleChanged+=(_,_)=>{ if (panel.Visible) panel.PerformLayout(); };
        panel.Layout += (_,_) =>
        {
            int height = splitCounts ? panel.Height / 2 : panel.Height;
            int right = panel.ClientSize.Width, gap = this.Dp(12);
            void Place(LinkLabel link,int y)
            {
                if (!link.Visible) return;
                right -= link.Width;
                link.Location = new Point(right,y+(height-link.Height)/2);
                right -= gap;
            }
            Place(backToProduct,0);
            if (splitCounts) status.SetBounds(0,0,Math.Max(0,right),height);
            int top = splitCounts ? height : 0;
            if (splitCounts) right = panel.ClientSize.Width;
            Place(recommendationLink,top);
            Place(warningLink,top);
            Place(errorLink,top);
            if (!splitCounts) status.SetBounds(0,0,Math.Max(0,right),height);
        };
        return panel;
    }

    private void ClearIssues()
    {
        errors.Clear();
        notices.Clear();
        operationIssues.Clear();
    }

    private void ShowIssues()
    {
        bool show = partIssues.Count > 0 || verified.Count > 0 || issueFilter.HasValue;
        var counts = new ReviewCounts(partIssues.Values.SelectMany(list=>list));
        void Set(LinkLabel link,IssueLevel level,int n)
        {
            bool active = issueFilter == level;
            string title = ReviewIssue.Counter(level,n);
            string action = active ? "Снять фильтр" : n > 0 ? "Показать позиции этой категории" : "Нет замечаний этой категории";
            if (link.AccessibleName != title || link.AccessibleDescription != action)
            {
                link.Text = active ? title + "  ×" : title;
                link.AccessibleName = title;
                link.AccessibleDescription = action;
                link.LinkBehavior = active ? LinkBehavior.AlwaysUnderline : LinkBehavior.HoverUnderline;
                link.BackColor = active ? SelectedRow : Canvas;
                link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor =
                    active && SystemInformation.HighContrast ? SelectedInk : IssueColor(level);
                hints.SetToolTip(link,title + " · " + action + (n>0 ? "\nF8 · следующая позиция, Shift+F8 · предыдущая" : ""));
            }
            // Editing a position can remove the last issue while the filter is still on.
            link.Enabled = link.TabStop = n > 0 || active;
            link.Visible = show;
        }
        var panel=errorLink.Parent!;
        panel.SuspendLayout();
        try
        {
            Set(errorLink,IssueLevel.Error,counts.Errors);
            Set(warningLink,IssueLevel.Warning,counts.Warnings);
            Set(recommendationLink,IssueLevel.Recommendation,counts.Recommendations);
        }
        finally { panel.ResumeLayout(true); }
        panel.PerformLayout();
        if (showCounts != show)
        {
            showCounts = show;
            resizeTools();
        }
    }

    private void MoveToIssue(bool previous)
    {
        if (Busy || composition==null) return;
        if (InReports) SwitchReport(ReportTab.Details);
        if (expandedPreview) preview.ToggleExpand();
        table.EndEdit();
        var seen=new HashSet<ComponentRow>();
        var rows=(filtering ? matches : RowsInTable).Where(r=>
        {
            var item=Node(r).Item;
            return partIssues.ContainsKey(item) && MatchesIssues(item) && seen.Add(item);
        }).ToArray();
        if (rows.Length==0)
        {
            if (Summary && !filtering && partIssues.ContainsKey(composition.Product))
            {
                onlyIssues.Checked=true;
                if (table.CurrentRow!=null) table.Focus();
                return;
            }
            Message(filtering ? "В текущей выборке нет позиций с замечаниями." : "В списке нет позиций с замечаниями.");
            return;
        }

        // Follow the displayed order. Repeated occurrences share one set
        // of findings. An active filter must continue to limit navigation.
        int current=table.CurrentRow?.Index ?? (previous ? table.Rows.Count : -1);
        int index=table.CurrentRow?.Tag is ComponentNode active ?
            Array.FindIndex(rows,r=>Node(r).Item==active.Item) : -1;
        if (index>=0) index=(index+(previous ? -1 : 1)+rows.Length)%rows.Length;
        else
        {
            index=previous ? Array.FindLastIndex(rows,r=>r.Index<current) : Array.FindIndex(rows,r=>r.Index>current);
            if (index<0) index=previous ? rows.Length-1 : 0;
        }
        var row=rows[index];
        var node=Node(row);
        if (!row.Visible && !filtering)
        {
            for (var parent=node.Parent;parent!=null;parent=parent.Parent) collapsed.Remove(parent);
            UpdateTree();
        }
        if (!row.Visible) return;
        table.GoToPosition(row);
        table.Focus();
        var finding=partIssues[node.Item].First(i=>!issueFilter.HasValue || i.Level==issueFilter);
        Message($"Позиция с замечаниями {index+1} из {rows.Length} · {finding.Description}");
    }

    private void ToggleIssueFilter(IssueLevel level)
    {
        if (Busy || composition == null) return;
        if (InReports) SwitchReport(ReportTab.Details);
        if (expandedPreview) preview.ToggleExpand();
        table.EndEdit();
        issueFilter = issueFilter == level ? null : level;
        UpdateTree();
    }

    private bool MatchesIssues(ComponentRow item) => !FilteringIssues ||
        partIssues.TryGetValue(item, out var issues) &&
        (issueFilter is not IssueLevel level || issues.Any(i => i.Level == level));

    // A summary normally omits the product, but a report error can belong to the product itself.
    private void UpdateFilteredRoot()
    {
        if (!Summary || composition is not { StandalonePart: false } data) return;
        bool include = FilteringIssues && MatchesIssues(data.Product);
        if (rowsByItem.TryGetValue(data.Product, out var rows))
        {
            if (include) return;
            table.Rows.Remove(rows[0]);
            rowsByItem.Remove(data.Product);
        }
        else if (include)
        {
            var row=CreateRow(data.Root);
            table.Rows.Add(row);
            FormatNode(row);
            FitColumns("mark","qty");
        }
    }

    private void RefreshChecks()
    {
        operationIssues.Clear();
        foreach (var group in notices.Concat(errors.Select(e=>(e.Item,Issue:new ReviewIssue(e.Text,IssueLevel.Error))))
            .GroupBy(x=>x.Item,x=>x.Issue))
            operationIssues[group.Key] = group.ToArray();
        foreach (var row in RowsInTable) ShowPartCheck(row);
        CheckSummaryRoot();
        if (FilteringIssues) UpdateTree(keepMessage:true);
        else UpdateIssueCount();
    }

    // A failed report belongs to the product even when the summary hides its root row.
    private void CheckSummaryRoot()
    {
        if (Summary && composition is { StandalonePart: false } data) CollectIssues(data.Product);
    }

    private ReviewIssue[] CollectIssues(ComponentRow item)
    {
        var messages = new ReviewIssues();
        if (results.TryGetValue(item, out var result)) messages.AddRange(result.Errors,IssueLevel.Error);
        if (sizeErrors.TryGetValue(item, out var sizeError)) messages.Add(sizeError,IssueLevel.Error);
        messages.Add(item.PreviewIssue.Text,item.PreviewIssue.Level);
        if (operationIssues.TryGetValue(item, out var latest)) messages.AddRange(latest);
        messages.AddRange(ProductionItem.ModelIssues(item));
        messages.AddRange(item.SheetIssues);
        if (review.TryGetValue(item,out var found)) messages.AddRange(found);
        if (result != null) messages.AddRange(result.Warnings);

        var issues = messages.Ordered();
        if (issues.Length == 0) partIssues.Remove(item);
        else partIssues[item] = issues;
        return issues;
    }

    private void ShowPartCheck(DataGridViewRow row)
    {
        var item = Node(row).Item;
        var cell = row.Cells["result"];
        var issues = CollectIssues(item);
        string text = string.Join("\n", issues.Select(i=>i.Text));
        cell.ToolTipText = issues.Length == 0 && verified.Contains(item) ? "Проверено без замечаний" :
            string.Join("\n",issues.Select(i=>i.Description));
        if (!Equals(cell.Value, text)) cell.Value = text;
        cell.Style.ForeColor = issues.Length == 0 ? Ink : IssueColor(issues[0].Level);
        cell.Style.SelectionForeColor = SystemInformation.HighContrast ? SelectedInk : cell.Style.ForeColor;

        // Keep successful files and regular dimensions out of the diagnostics column.
        string details = results.TryGetValue(item,out var result) ? result.Details : "";
        row.Cells["select"].ToolTipText = details.Length != 0 ? details :
            item.CanDxf || item.CanIges ? production.Naming.Stem(item) + (item.CanDxf ? ".dxf" : ".igs") : item.BlankHint;
        if (sizeErrors.TryGetValue(item,out var sizeError)) row.Cells["size"].ToolTipText = sizeError;
        else if (item.Flange != null) row.Cells["size"].ToolTipText = item.Flange.Summary(Checked(item,"allowance"));
        else if (item.NeedsPreparation && item.PrepareBlank) row.Cells["size"].ToolTipText = item.PreparationNote;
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
        bool settingsOnly = InReports || ReviewOnly;
        markMenu.Visible = composition != null && !Busy && !settingsOnly;
        treeButton.Visible=markMenu.Visible && !Summary && !filtering && hasBranches;
        if (treeButton.Visible)
        {
            string label=collapsed.Count==0 ? "Свернуть дерево" : "Развернуть дерево";
            if (label!=treeButton.AccessibleName)
            {
                treeButton.AccessibleName=label;
                hints.SetToolTip(treeButton,label);
            }
            CaptionButton(treeButton,Width>=this.Dp(760) ? label : "");
        }
        export.Icon = Busy ? Symbol.Stop : settingsOnly ? Symbol.Folder : Symbol.Download;
        export.Style = settingsOnly && !Busy ? CommandStyle.Standard : CommandStyle.Accent;
        CaptionButton(export,Busy ? "Остановить" : settingsOnly ? "Папка и настройки" : "Экспорт");
        export.Enabled = Busy ? operation?.IsCancellationRequested!=true : composition!=null;
        export.Visible = Busy || composition!=null;
        export.Parent?.PerformLayout();
        UpdateIssueCount();
    }

    private void UpdateIssueCount()
    {
        ShowIssues();
        int count = partIssues.Count;
        string label = Width < this.Dp(600) ? "Замечания" : "С замечаниями";
        onlyIssues.Text = count > 0 ? label + " (" + count + ")" : label;
        onlyIssues.Size = new Size(TextRenderer.MeasureText(onlyIssues.Text,this.UiFont(Small)).Width+this.Dp(43),this.Dp(32));
    }

    private void ShowSelection()
    {
        UpdateActions();
        if (Busy || composition == null) return;
        if (ReviewOnly)
        {
            var item=composition.Product;
            Message(item.NeedsPreparation && item.BaseDxf ? item.BlankHint : item.Manual?.Description ?? (ManualStock.Available(item)
                ? "Способ поставки · Раскрой → Выбрать заготовку…" : "Для этой детали нет DXF или IGES."));
            return;
        }
        bool some = selected.Count != 0;
        var items = some ? selected.ToList() : composition.Rows.Where(r => r.CanDxf || r.CanIges).ToList();
        var text = new List<string> { some ? $"Выбрано {items.Count}" :
            composition.StandalonePart ? "Деталь · 1 шт." : $"Вся сборка · {items.Count}" };
        if (issueFilter.HasValue && !EditingParameters) text.Insert(0,totals.Text);
        int hidden = filtering ? selected.Except(FoundItems()).Count() : 0;
        if (hidden > 0) text.Add(SpecificGroup ? $"вне списка {hidden}" :
            FilteringIssues ? $"скрыто фильтром {hidden}" : $"скрыто поиском {hidden}");
        if (items.Any(r => r.CanDxf)) text.Add($"DXF {items.Count(r => r.CanDxf)}");
        int frw = items.Count(r => Checked(r, "frw"));
        if (frw > 0) text.Add($"FRW {frw}");
        if (items.Any(r => r.CanIges)) text.Add($"IGES {items.Count(r => r.CanIges)}");
        Message(string.Join("  ·  ", text));
    }
}
