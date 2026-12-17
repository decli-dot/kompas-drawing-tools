using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class DesignationTree : WorkshopGrid
{
    private readonly HashSet<ComponentNode> collapsed = new();
    private readonly ContextMenuStrip commands = new();
    private DesignationPlan? draft;
    private bool filling;
    private bool compact;
    private int expanded = -1;
    internal event Action? Changed;
    internal ComponentNode? CurrentNode => CurrentRow?.Tag as ComponentNode;
    private int NormalHeight => Math.Max(this.Dp(36), Font.Height + this.Dp(12)) + (compact ? this.Dp(18) : 0);
    private int Indent => this.Dp(compact ? 14 : 21);
    private int Offset(ComponentNode node) => this.Dp(8) + node.Depth * Indent;
    private bool SelectMode => draft is { Replace: false, Scope: DesignationScope.Selected };

    internal DesignationTree()
    {
        AccessibleName = "Дерево компонентов сборки";
        Margin = Padding.Empty;
        Dock = DockStyle.Fill;
        BackgroundColor = Surface;
        GridColor = Border;
        BorderStyle = BorderStyle.None;
        EnableHeadersVisualStyles = RowHeadersVisible = AllowUserToAddRows = AllowUserToDeleteRows =
            AllowUserToResizeRows = MultiSelect = false;
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Subtle, ForeColor = Muted, SelectionBackColor = Subtle, SelectionForeColor = Muted,
            Padding = new Padding(8,0,2,0)
        };
        DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = Ink,
            SelectionBackColor = SelectedRow, SelectionForeColor = SelectedInk };
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        EditMode = DataGridViewEditMode.EditProgrammatically;
        foreach (string title in new[] { "Наименование", "Обозначение оригинала", "Обозначение копии" })
            Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MaxInputLength = 180 });
        Columns[0].FillWeight = 47;
        Columns[1].FillWeight = 26;
        Columns[1].ReadOnly = true;
        Columns[2].FillWeight = 27;
        HandleCreated += (_, _) => Fit();
        SizeChanged += (_, _) =>
        {
            if (IsHandleCreated && compact != (Width < this.Dp(684))) Fit();
        };
        DpiChangedAfterParent += (_, _) => Fit();
        Disposed += (_, _) => commands.Dispose();
        CellPainting += PaintRow;
        CurrentCellChanged += (_, _) => ExpandCurrent();
        CellMouseClick += ClickCell;
        CellMouseDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex != 1 && e.Y < NormalHeight) Edit(e.ColumnIndex);
        };
        CellEndEdit += (_, e) =>
        {
            if (filling || draft == null || e.RowIndex < 0) return;
            var line = draft[(ComponentNode)Rows[e.RowIndex].Tag];
            string value = (Convert.ToString(Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? "").Trim();
            if (e.ColumnIndex == 0) line.Renamed = value == line.Source.DisplayName ? null : value;
            else line.Manual = value == line.Automatic ? null : value;
            Recalculate();
        };
        KeyDown += (_, e) =>
        {
            if (IsCurrentCellInEditMode || CurrentNode is not { } node || draft == null) return;
            switch (e.KeyCode)
            {
                case Keys.F2: Edit(CurrentCell.ColumnIndex == 0 ? 0 : 2); break;
                case Keys.Delete when e.Modifiers == Keys.None && ExclusionAction(node): ToggleExclusion(node); break;
                case Keys.Space when SelectMode: SelectItem(node); break;
                case Keys.Right when collapsed.Contains(node): Toggle(node); break;
                case Keys.Left when node.Children.Count > 0 && !collapsed.Contains(node): Toggle(node); break;
                case Keys.Apps: MenuFor(node, PointToClient(Cursor.Position)); break;
                default: return;
            }
            e.Handled = e.SuppressKeyPress = true;
        };
    }

    private void Fit()
    {
        compact = Width < this.Dp(684);
        ColumnHeadersHeight = this.Dp(36);
        Columns[0].MinimumWidth = this.Dp(compact ? 183 : 234);
        Columns[1].MinimumWidth = this.Dp(201);
        Columns[2].MinimumWidth = this.Dp(compact ? 157 : 225);
        Columns[1].Visible = !compact;
        Columns[0].HeaderText = compact ? "Наименование / оригинал" : "Наименование";
        Columns[0].FillWeight = compact ? 35 : 47;
        SetHeading();
        ColumnHeadersDefaultCellStyle.Font = this.UiFont(Strong);
        expanded = -1;
        foreach (DataGridViewRow row in Rows) row.Height = NormalHeight;
        ExpandCurrent();
    }

    private void SetHeading() => Columns[2].HeaderText = draft?.Replace == true ?
        (compact ? "Новое" : "Новое обозначение") : (compact ? "Копия" : "Обозначение копии");

    internal void ShowPlan(DesignationPlan? plan, ComponentNode? focus = null)
    {
        EndEdit();
        filling = true;
        try
        {
            if (draft?.Data != plan?.Data)
            {
                collapsed.Clear();
                if (plan != null)
                    foreach (var i in plan.Items.Where(i => i.Assembly))
                        foreach (var n in i.Occurrences.Where(n => n.Depth >= 3)) collapsed.Add(n);
            }
            draft = plan;
            expanded = -1;
            Rows.Clear();
            SetHeading();
            if (plan == null) return;
            int index = 0;
            void Visit(ComponentNode node)
            {
                int n = Rows.Add();
                var row = Rows[n];
                row.Tag = node;
                row.Height = NormalHeight;
                if (node == focus) index = n;
                if (!collapsed.Contains(node)) foreach (var child in node.Children) Visit(child);
            }
            Visit(plan.Data.Root);
            CurrentCell = Rows[index].Cells[0];
            RefreshValues();
        }
        finally { filling = false; ExpandCurrent(); }
    }

    internal void RefreshValues()
    {
        if (draft == null) return;
        foreach (DataGridViewRow row in Rows)
        {
            var node = (ComponentNode)row.Tag;
            var i = draft[node];
            bool under = draft.UnderLoan(node);
            bool branch = draft.UnderExclusion(node);
            row.Cells[0].Value = under || branch ? i.Source.DisplayName : i.Name;
            row.Cells[1].Value = i.Library ? "Библиотечный компонент" : i.Original;
            row.Cells[2].Value = branch ? "Вне копии" : i.Omit ? "Исключено" :
                i.Library ? "" : under || i.Borrowed ? i.Original : i.Code;
            row.Cells[0].ToolTipText = node.Path + (i.Local ? "  ·  Внутри модели\n" + i.Source.Material : "\n" + i.Source.FileName);
            if (ExclusionAction(node)) row.Cells[0].ToolTipText += "\nDel — " + ExclusionText(i) +
                (i.Occurrences.Count > 1 || node.InParent > 1 ? " (все вхождения)" : "");
            if (branch || i.Omit)
            {
                row.Cells[2].ToolTipText = branch ? "Исключено вместе с родительской сборкой" :
                    "Все вхождения и связанные документы исключены из копии. Del — вернуть.";
                continue;
            }
            row.Cells[2].ToolTipText = under ? "Входит в заимствованную сборку" :
                i.Borrowed ? "Используется исходный файл\n" + i.Source.FileName :
                i.Custom ? "Вне шаблона. По шаблону — " + i.Automatic :
                i.Target ? "Двойной щелчок или F2 для правки" : "";
            if (!draft.Replace && i.Body)
            {
                string placement = draft.CopiedWithAssembly(node) ? "БЧ переносится автоматически вместе со сборкой." :
                    "БЧ находится внутри исходной подсборки. Для переноса нужна копия подсборки.";
                row.Cells[2].ToolTipText = placement + (i.Custom || i.Target ? "\n" + row.Cells[2].ToolTipText : "");
            }
        }
        ExpandCurrent();
        Invalidate();
    }

    private void Toggle(ComponentNode node)
    {
        if (!collapsed.Add(node)) collapsed.Remove(node);
        int top = FirstDisplayedScrollingRowIndex;
        ShowPlan(draft, node);
        if (top >= 0 && top < RowCount) FirstDisplayedScrollingRowIndex = top;
    }

    private void Recalculate()
    {
        draft!.Calculate();
        RefreshValues();
        Changed?.Invoke();
    }

    private bool BorrowAction(ComponentNode node) => draft != null && !draft.Replace && draft[node].CanBorrow &&
        !draft[node].Excluded && !draft.UnderExclusion(node) && !draft.UnderLoan(node) &&
        (draft[node].Target || draft[node].Loan);

    private bool ExclusionAction(ComponentNode node) => draft != null && !draft.Replace && draft[node].CanExclude &&
        !draft.UnderExclusion(node) && (!draft.UnderLoan(node) || draft[node].Omit);

    private void ToggleExclusion(ComponentNode node)
    {
        draft!.ToggleExclusion(draft[node]);
        RefreshValues();
        Changed?.Invoke();
    }

    private void ExpandCurrent()
    {
        if (filling || IsDisposed) return;
        int next = CurrentNode is { } node && (ExclusionAction(node) || BorrowAction(node) || draft?.CopiedWithAssembly(node) == true)
            ? CurrentRow.Index : -1;
        if (expanded == next) return;
        if (expanded >= 0 && expanded < RowCount) Rows[expanded].Height = NormalHeight;
        expanded = next;
        if (next >= 0) Rows[next].Height = NormalHeight + this.Dp(28);
    }

    private void Edit(int column)
    {
        if (draft == null || CurrentNode is not { } node || column is not (0 or 2)) return;
        var item = draft[node];
        if (item.Library || draft.UnderLoan(node) || item.Loan || item.Excluded || draft.UnderExclusion(node) ||
            item.Root && (draft.Replace || column == 2)) return;
        if (!item.Target)
        {
            if (!SelectMode) return;
            item.Selected = true;
            Recalculate();
        }
        CurrentCell = CurrentRow.Cells[column];
        BeginEdit(true);
    }

    private void SelectItem(ComponentNode node)
    {
        var item = draft![node];
        if (item.Library || item.Loan || draft.UnderLoan(node) || item.Excluded || draft.UnderExclusion(node)) return;
        item.Selected = !item.Selected;
        item.RequiredParent = false;
        Recalculate();
    }

    private void MenuFor(ComponentNode node, Point position)
    {
        var item = draft![node];
        if (draft.UnderExclusion(node)) return;
        commands.Items.Clear();
        bool editable = !item.Library && !draft.UnderLoan(node) && !item.Excluded;
        if (editable && !item.Loan && (item.Target || SelectMode))
        {
            if (!item.Root) commands.Items.Add("Изменить обозначение", null, (_, _) => Edit(2));
            commands.Items.Add("Изменить наименование", null, (_, _) => Edit(0));
        }
        if (editable && (item.Manual != null || item.Renamed != null))
            commands.Items.Add("Сбросить правки", null, (_, _) => { item.Manual = item.Renamed = null; Recalculate(); });
        if (editable && !draft.Replace && item.CanBorrow)
            commands.Items.Add(LoanText(item), null, (_, _) => { draft.ToggleLoan(item); Recalculate(); });
        if (ExclusionAction(node))
            commands.Items.Add(ExclusionText(item) + "    Del", null, (_, _) => ToggleExclusion(node));
        if (commands.Items.Count > 0) commands.Show(this, position);
    }

    private static string LoanText(DesignationItem i) => i.Borrowed ? "Вернуть в копию" : "Заимствовать из оригинала";
    private static string ExclusionText(DesignationItem i) => i.Omit ? "Вернуть в состав" : "Исключить из копии";

    private void ClickCell(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (draft == null || e.RowIndex < 0 || e.ColumnIndex < 0) return;
        var node = (ComponentNode)Rows[e.RowIndex].Tag;
        var i = draft[node];
        if (e.Button == MouseButtons.Right)
        {
            CurrentCell = Rows[e.RowIndex].Cells[e.ColumnIndex];
            MenuFor(node, PointToClient(Cursor.Position));
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (expanded == e.RowIndex && e.Y >= NormalHeight)
        {
            if (e.ColumnIndex == 0 && ExclusionAction(node) &&
                ExclusionBounds(node, Columns[0].Width).Contains(e.X, e.Y)) ToggleExclusion(node);
            else if (e.ColumnIndex == 2 && BorrowAction(node))
            {
                draft.ToggleLoan(i);
                Recalculate();
            }
            return;
        }
        if (e.ColumnIndex == 0 && node.Children.Count > 0 && e.X < Offset(node) + Indent)
        {
            Toggle(node);
            return;
        }
        if (SelectMode && e.ColumnIndex != 2) SelectItem(node);
    }

    private Rectangle ExclusionBounds(ComponentNode node, int width)
    {
        int w = Math.Min(this.Dp(compact ? 112 : 165), width - this.Dp(14));
        int x = Math.Min(Offset(node) + Indent, width - w - this.Dp(7));
        return new Rectangle(x, NormalHeight, w, this.Dp(24));
    }

    private const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis |
        TextFormatFlags.PreserveGraphicsClipping;

    private void PaintRow(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (draft == null || e.RowIndex < 0 || e.ColumnIndex < 0 || Rows[e.RowIndex].Tag is not ComponentNode node) return;
        var g = e.Graphics;
        var i = draft[node];
        bool under = draft.UnderLoan(node);
        bool outside = i.Omit || draft.UnderExclusion(node);
        var bounds = e.CellBounds;
        bool active = CurrentRow?.Index == e.RowIndex;
        bool expandedRow = expanded == e.RowIndex;
        bool marked = SelectMode && i.Target && !under && !outside;
        var bg = marked || active && !SelectMode ? SelectedRow : Surface;
        var ink = i.Library || under || outside ? Muted : active || marked ? SelectedInk : Ink;
        using var fill = new SolidBrush(bg);
        var state = g.Save();
        g.SetClip(Rectangle.Intersect(bounds, e.ClipBounds));
        g.FillRectangle(fill, bounds);
        using var line = new Pen(Border);
        g.DrawLine(line, bounds.Right - 1, bounds.Top, bounds.Right - 1, bounds.Bottom);
        g.DrawLine(line, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
        var text = Rectangle.Inflate(bounds, -this.Dp(10), 0);
        if (expandedRow) text.Height = NormalHeight;
        Font label = this.UiFont(i.Assembly ? Strong : Body);
        int cy = bounds.Top + text.Height / 2;
        int icon = this.Dp(21);
        if (e.ColumnIndex == 0)
        {
            if (compact)
            {
                cy -= this.Dp(10);
                text.Height -= this.Dp(20);
                var original = new Rectangle(bounds.X + this.Dp(18), cy + this.Dp(11), bounds.Width - this.Dp(22), this.Dp(20));
                if (i.Library) TextRenderer.DrawText(g, "Библиотечный компонент", this.UiFont(Small), original, Muted, Flags);
                else PaintOriginal(g, original, i.Original, under || outside ? i.Original : i.Code);
            }
            if (active || marked)
            {
                using var stripe = new SolidBrush(Blue);
                g.FillRectangle(stripe, bounds.X, bounds.Y, this.Dp(3), bounds.Height - 1);
            }
            int x = bounds.X + Offset(node);
            using var guide = new Pen(InputBorder);
            for (var n = node; n.Parent != null; n = n.Parent)
            {
                int stem = bounds.X + Offset(n.Parent) + Indent / 2;
                bool last = n == n.Parent.Children.Last();
                if (n == node || !last) g.DrawLine(guide, stem, bounds.Top, stem, last ? cy : bounds.Bottom);
                if (n == node) g.DrawLine(guide, stem, cy, x + (node.Children.Count == 0 ? Indent - 3 : 0), cy);
            }
            if (node.Children.Count > 0)
                WorkshopIcons.Draw(g, collapsed.Contains(node) ? Symbol.Arrow : Symbol.Down,
                    new Rectangle(x + this.Dp(2), cy - this.Dp(8), this.Dp(16), this.Dp(16)), Muted);
            x += Indent;
            DrawSymbol(g, i, new Rectangle(x, cy - icon/2, icon, icon), bg);
            text.X = x + icon + this.Dp(7);
            string suffix = (node.InParent > 1 ? " ×" + node.InParent : "") + (i.Body ? "  БЧ" : "");
            bool shared = i.Occurrences.Count > 1 && !i.Library && !i.Local;
            var small = this.UiFont(Small);
            int extra = WidthOf(suffix, small) + (shared ? icon : 0);
            text.Width = Math.Max(1, bounds.Right - text.X - this.Dp(8) - extra);
            string title = (string)e.Value;
            TextRenderer.DrawText(g, title, label, text, ink, Flags);
            int end = text.Left + Math.Min(text.Width, WidthOf(title, label));
            TextRenderer.DrawText(g, suffix, small, new Rectangle(end, text.Y, extra, text.Height), i.Body ? Warning : Muted, Flags);
            if (shared) WorkshopIcons.Draw(g, Symbol.Link,
                new Rectangle(end + extra - icon + this.Dp(5), cy - this.Dp(7), this.Dp(15), this.Dp(15)), Muted);
            if (expandedRow && ExclusionAction(node))
            {
                var action = ExclusionBounds(node, bounds.Width);
                action.Offset(bounds.Location);
                string titleText = compact ? (i.Omit ? "Вернуть" : "Исключить") : ExclusionText(i);
                PaintAction(g, action, i.Omit ? Symbol.Back : Symbol.Exclude, titleText, i.Omit ? Blue : Muted);
            }
        }
        else if (e.ColumnIndex == 1)
            PaintOriginal(g, text, (string)e.Value, under || outside || i.Library ? (string)e.Value : i.Code);
        else if (outside)
        {
            Color color = i.Omit ? Warning : Muted;
            WorkshopIcons.Draw(g, Symbol.Exclude, new Rectangle(text.X, cy - icon / 2, icon, icon), color);
            text.X += icon + this.Dp(5);
            text.Width -= icon + this.Dp(5);
            TextRenderer.DrawText(g, (string)e.Value, Font, text, color, Flags);
        }
        else if (!i.Library)
        {
            if (i.Borrowed || under && !i.Body)
            {
                WorkshopIcons.Draw(g, Symbol.Link, new Rectangle(text.X, text.Top + (text.Height - icon)/2, icon, icon), Positive);
                text.X += icon + this.Dp(5);
                text.Width -= icon + this.Dp(5);
                TextRenderer.DrawText(g, under ? "В составе оригинала" : "Заимствовано", Font, text, Positive, Flags);
            }
            else
            {
                if (i.Custom && !draft.Replace)
                {
                    int badge = this.Dp(compact ? 20 : 88);
                    text.Width -= badge;
                    TextRenderer.DrawText(g, compact ? "✎" : "Вне шаблона", this.UiFont(Small),
                        new Rectangle(text.Right, text.Top, badge, text.Height), Warning, Flags | TextFormatFlags.Right);
                }
                TextRenderer.DrawText(g, i.Code, this.UiFont(Strong), text, i.Changed ? ink : Muted, Flags);
            }
            if (expandedRow && i.Body)
            {
                var note = new Rectangle(text.X, bounds.Top + NormalHeight - this.Dp(3),
                    bounds.Right - text.X - this.Dp(5), this.Dp(24));
                TextRenderer.DrawText(g, compact ? "Вместе со сборкой" : "Переносится автоматически",
                    this.UiFont(Small), note, Muted, Flags);
            }
            else if (expandedRow && BorrowAction(node))
            {
                var r = new Rectangle(bounds.X + this.Dp(10), bounds.Y + NormalHeight,
                    Math.Min(this.Dp(i.Borrowed ? 152 : 203), bounds.Width - this.Dp(14)), this.Dp(24));
                PaintAction(g, r, Symbol.Link, compact && !i.Borrowed ? "Заимствовать" : LoanText(i), Blue);
            }
        }
        g.Restore(state);
        e.Handled = true;
    }

    private void PaintAction(Graphics g, Rectangle r, Symbol symbol, string title, Color color)
    {
        using var shape = Rounded(r, this.Dp(5));
        using var brush = new SolidBrush(Surface);
        g.FillPath(brush, shape);
        using var pen = new Pen(InputBorder);
        g.DrawPath(pen, shape);
        int inset = this.Dp(4);
        WorkshopIcons.Draw(g, symbol, new Rectangle(r.X + inset, r.Y + inset, r.Height - 2*inset, r.Height - 2*inset), color);
        r.X += r.Height + this.Dp(2);
        r.Width -= r.Height + this.Dp(4);
        TextRenderer.DrawText(g, title, this.UiFont(Small), r, color, Flags);
    }

    private static int WidthOf(string value, Font font) =>
        TextRenderer.MeasureText(value, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;

    private void PaintOriginal(Graphics g, Rectangle box, string old, string next)
    {
        int suffix = 0;
        while (suffix < Math.Min(old.Length, next.Length) && old[old.Length-1-suffix] == next[next.Length-1-suffix]) suffix++;
        if (old == next || WidthOf(old, Font) > box.Width)
        {
            TextRenderer.DrawText(g, old, Font, box, Muted, Flags);
            return;
        }
        int Pixel(int n) => box.Left + TextRenderer.MeasureText(g, old.Substring(0, n), Font,
            new Size(32000, box.Height), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
        using var highlight = new SolidBrush(Blend(Surface, Warning, .2f));
        for (int n = 0; n < old.Length - suffix; n++)
        {
            if (n < next.Length - suffix && old[n] == next[n]) continue;
            int x = Pixel(n);
            g.FillRectangle(highlight, x, box.Y + (box.Height - Font.Height)/2, Pixel(n+1)-x, Font.Height);
        }
        TextRenderer.DrawText(g, old, Font, box, Muted, Flags);
    }

    internal static void DrawSymbol(Graphics g, DesignationItem item, Rectangle area, Color bg)
    {
        if (item.Library)
        {
            var kind = BlankTypes.Position(item.Source);
            if (kind != BlankKind.Unknown) BlankIcons.Draw(g, kind, area, bg, false);
            else WorkshopIcons.Draw(g, Symbol.Layers, area, Muted);
            return;
        }
        bool profile(string value) => item.Source.Material.StartsWith(value, StringComparison.OrdinalIgnoreCase) ||
            item.Name.StartsWith(value, StringComparison.OrdinalIgnoreCase);
        if (item.Body)
        {
            var kind = BlankTypes.For(item.Source);
            if (kind == BlankKind.Unknown && (profile("Пластин") || profile("Лист"))) kind = BlankKind.PlainPlate;
            if (kind == BlankKind.Unknown && (profile("ПК-") || profile("ПП-") || profile("Труба профильная")))
                kind = BlankKind.ProfileTube;
            if (kind == BlankKind.Unknown && profile("Труба")) kind = BlankKind.RoundTube;
            if (kind == BlankKind.Unknown && !(profile("Уголок") || profile("Двутавр") || profile("Швеллер")))
                kind = BlankKind.Part;
            if (kind != BlankKind.Unknown) { BlankIcons.Draw(g, kind, area, bg, false); return; }
        }
        var state = g.Save();
        g.TranslateTransform(area.X, area.Y);
        g.ScaleTransform(area.Width / 24f, area.Height / 24f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color edge = item.Assembly ? Blue : item.Body ? Warning : Positive;
        using var pen = new Pen(edge, 1.5f) { LineJoin = LineJoin.Round };
        using var top = new SolidBrush(Blend(bg, edge, .17f));
        using var side = new SolidBrush(Blend(bg, edge, .56f));
        if (item.Body)
        {
            Point[] section = profile("Швеллер") ?
                new Point[] { new(4,3),new(20,3),new(20,6),new(8,6),new(8,18),new(20,18),new(20,21),new(4,21) } :
                profile("Двутавр") ?
                new Point[] { new(3,3),new(21,3),new(21,6),new(14,6),new(14,18),new(21,18),new(21,21),new(3,21),
                    new(3,18),new(10,18),new(10,6),new(3,6) } :
                new Point[] { new(4,3),new(8,3),new(8,17),new(21,17),new(21,21),new(4,21) };
            g.FillPolygon(side, section);
            g.DrawPolygon(pen, section);
        }
        else
        {
            int y = item.Assembly ? 3 : 0;
            Point[] face = { new(2,12), new(14-y,5+y), new(22,9+y), new(10+y,17) };
            Point[] wall = { face[0],face[3],face[2],new(22,13+y),new(10+y,21),new(2,16) };
            g.FillPolygon(side, wall); g.DrawPolygon(pen, wall);
            g.FillPolygon(top, face); g.DrawPolygon(pen, face);
            g.DrawLine(pen, 10+y,17,10+y,21);
            if (item.Assembly)
            {
                using var ring = new SolidBrush(Color.FromArgb(255,193,91));
                using var outline = new Pen(Color.FromArgb(140,76,10), 1.25f);
                g.FillEllipse(ring, 6,6,12,7); g.DrawEllipse(outline, 6,6,12,7);
                g.FillRectangle(ring, 6,5,12,5);
                g.DrawLine(outline,6,5,6,10); g.DrawLine(outline,18,5,18,10);
                g.FillEllipse(ring,6,2,12,7); g.DrawEllipse(outline,6,2,12,7); g.DrawEllipse(outline,10,4,4,3);
            }
            else g.DrawEllipse(pen,11,8,6,4);
        }
        g.Restore(state);
    }
}
