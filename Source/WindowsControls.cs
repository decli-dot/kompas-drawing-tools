using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal class WorkshopGrid : DataGridView
{
    // Retain the identifying suffix of a designation, or both ends of
    // a filename or operation name. Only the displayed cell is shortened.
    internal static string ShortenCell(string name, Func<string,bool> fits, bool suffixOnly=false)
    {
        string Trim(int keep)
        {
            int end = suffixOnly ? keep : Math.Min(keep, Math.Max(4, keep / 3));
            int first = keep - end, last = name.Length - end;
            if (first > 0 && char.IsHighSurrogate(name[first - 1])) first--;
            if (last < name.Length && char.IsLowSurrogate(name[last])) last++;
            return name.Substring(0, first) + "…" + name.Substring(last);
        }
        int lo = 0, hi = name.Length;
        while (lo + 1 < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (fits(Trim(mid))) lo = mid;
            else hi = mid;
        }
        if (suffixOnly && lo>0)
        {
            // Start on a complete group of the designation when possible.
            int dot=name.IndexOf('.',name.Length-lo-1);
            if (dot>=0 && dot<=name.Length-4) lo=name.Length-dot-1;
        }
        return Trim(lo);
    }

    internal WorkshopGrid()
    {
        DoubleBuffered = true;
        EnableHeadersVisualStyles = false;
        ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = InterfaceStyle.Subtle, ForeColor = InterfaceStyle.Ink, Font = InterfaceStyle.Strong,
            SelectionBackColor = InterfaceStyle.Subtle, SelectionForeColor = InterfaceStyle.Ink,
            WrapMode = DataGridViewTriState.True
        };
        InterfaceStyle.ThemeScrollBar(VerticalScrollBar);
        InterfaceStyle.ThemeScrollBar(HorizontalScrollBar);
    }

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        base.OnCellPainting(e);
        if (e.Handled || e.RowIndex < 0 || e.ColumnIndex < 0 || !InterfaceStyle.DarkControls ||
            Columns[e.ColumnIndex] is not WorkshopChoiceColumn ||
            Rows[e.RowIndex].Cells[e.ColumnIndex] is not DataGridViewComboBoxCell cell ||
            cell.IsInEditMode || cell.DisplayStyle == DataGridViewComboBoxDisplayStyle.Nothing ||
            cell.DisplayStyleForCurrentCellOnly && CurrentCell != cell) return;
        // Keep the native hit target, keyboard editing and list. Its flat button
        // otherwise uses the light system palette even on a dark row.
        e.Paint(e.ClipBounds, e.PaintParts & ~(DataGridViewPaintParts.ContentBackground |
            DataGridViewPaintParts.ContentForeground));
        bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
        var ink = selected ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;
        var pad = e.CellStyle.Padding;
        var box = e.CellBounds;
        int size = Math.Min(this.Dp(17), box.Height);
        int button = this.Dp(26);
        var caption = new Rectangle(box.X + pad.Left, box.Y + pad.Top,
            Math.Max(0, box.Width - pad.Horizontal - button), Math.Max(0, box.Height - pad.Vertical));
        TextRenderer.DrawText(e.Graphics, Convert.ToString(e.FormattedValue), e.CellStyle.Font, caption, ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
            (e.CellStyle.WrapMode == DataGridViewTriState.True ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine));
        if (!cell.ReadOnly)
            WorkshopIcons.Draw(e.Graphics, Symbol.Down, new Rectangle(box.Right - (button + size) / 2,
                box.Y + (box.Height - size) / 2, size, size), ink);
        e.Handled = true;
    }

    // AllCells recomputes the height of every off-screen row for each width change.
    // Keep exact eager measurement for short lists and wrap larger lists as they scroll.
    internal void SizeContent() => AutoSizeRowsMode = Rows.Count <= 100
        ? DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders
        : DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // WinForms fills the intersection with SystemColors.Control even
        // when the two scroll bars are already using the dark theme.
        if (!VerticalScrollBar.Visible || !HorizontalScrollBar.Visible || SystemInformation.HighContrast) return;
        using var corner=new SolidBrush(InterfaceStyle.Canvas);
        e.Graphics.FillRectangle(corner,VerticalScrollBar.Left,HorizontalScrollBar.Top,
            VerticalScrollBar.Width,HorizontalScrollBar.Height);
    }
}

// Preserve the grid's native choice editor, hit testing, list and keyboard.
// The editing window is a separate HWND covering the painted cell.
internal sealed class WorkshopChoiceColumn : DataGridViewComboBoxColumn
{
    public WorkshopChoiceColumn() => CellTemplate=new ChoiceCell();

    private sealed class ChoiceCell : DataGridViewComboBoxCell
    {
        public override Type EditType => typeof(ChoiceEditor);
    }

    private sealed class ChoiceEditor : DataGridViewComboBoxEditingControl
    {
        public ChoiceEditor()
        {
            DropDown+=ChoicePopup.ThemeList;
            DropDownClosed+=(_,_)=>Invalidate();
            SelectedIndexChanged+=(_,_)=>Invalidate();
        }

        // WinForms sends the font to the native combo only outside UserPaint.
        // Its native font sets both the edit height and the popup's line height.
        protected override void OnHandleCreated(EventArgs e)
        {
            SetStyle(ControlStyles.UserPaint,false);
            base.OnHandleCreated(e);
            SetStyle(ControlStyles.UserPaint,InterfaceStyle.DarkControls);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            SetStyle(ControlStyles.UserPaint,false);
            base.OnFontChanged(e);
            SetStyle(ControlStyles.UserPaint,InterfaceStyle.DarkControls);
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            SetStyle(ControlStyles.UserPaint,InterfaceStyle.DarkControls);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (!InterfaceStyle.DarkControls) { base.OnPaint(e); return; }
            var g=e.Graphics;
            g.Clear(InterfaceStyle.Input);
            int size=this.Dp(17), button=this.Dp(26);
            TextRenderer.DrawText(g,Text,Font,new Rectangle(this.Dp(4),0,Math.Max(0,Width-button-this.Dp(4)),Height),
                InterfaceStyle.Ink,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|
                    TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
            WorkshopIcons.Draw(g,Symbol.Down,new Rectangle(Width-(button+size)/2,(Height-size)/2,size,size),InterfaceStyle.Ink);
            using var border=new Pen(InterfaceStyle.Blue,this.Dp(1));
            g.DrawRectangle(border,0,0,Width-1,Height-1);
        }
    }
}

// Use the Windows tab control for keyboard navigation, accessibility and page
// lifetime. Only the strip is painted to match the application's theme.
internal sealed class WorkspaceTabs : TabControl
{
    internal event Action? TabsFitted;

    internal WorkspaceTabs()
    {
        Dock = DockStyle.Fill;
        AccessibleName = "Инструменты";
        Font = InterfaceStyle.Section;
        SizeMode = TabSizeMode.Fixed;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FitTabs();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsHandleCreated) FitTabs();
    }

    private void FitTabs()
    {
        int room = Math.Max(1, (Width - this.Dp(52)) / Math.Max(1, TabCount));
        // Decide from the full title, even when expanding a compact window.
        // Keep the full accessible names for keyboard and screen reader users.
        const string drawing = "Заполнение чертежа", product = AssemblyPage.PageTitle;
        if (TabCount >= 2 && TabPages[1] is AssemblyPage)
        {
            bool compact = TextRenderer.MeasureText(product, this.UiFont(InterfaceStyle.Small)).Width + this.Dp(12) > room;
            TabPages[0].AccessibleName = drawing;
            TabPages[1].AccessibleName = product;
            TabPages[0].Text = compact ? "Чертёж" : drawing;
            TabPages[1].Text = compact ? "Технология" : product;
        }
        Font target = this.UiFont(InterfaceStyle.Section);
        foreach (var design in new[] { InterfaceStyle.Section, InterfaceStyle.Strong, InterfaceStyle.Small })
        {
            target = this.UiFont(design);
            if (TabPages.Cast<TabPage>().All(p => TextRenderer.MeasureText(p.Text, target).Width + this.Dp(6) <= room))
                break;
        }
        if (!Font.Equals(target)) Font = target;
        int width = 0;
        foreach (TabPage page in TabPages)
            width = Math.Max(width, TextRenderer.MeasureText(page.Text, Font).Width);
        int iconSpace = room >= width + Font.Height + this.Dp(28) ? Font.Height + this.Dp(8) : 0;
        var size = new Size(Math.Min(room, width + this.Dp(20) + iconSpace), Math.Max(this.Dp(42),Font.Height+this.Dp(12)));
        if (ItemSize != size) ItemSize = size;
        TabsFitted?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(InterfaceStyle.Canvas);
        int y = DisplayRectangle.Top - 1;
        using var divider = new Pen(InterfaceStyle.Border);
        g.DrawLine(divider, 0, y, Width, y);
        using var marker = new SolidBrush(InterfaceStyle.Blue);
        for (int i = 0; i < TabCount; i++)
        {
            var tab = GetTabRect(i);
            bool selected = SelectedIndex == i;
            var ink = selected ? InterfaceStyle.Blue : InterfaceStyle.Muted;
            var caption=tab;
            int size=Math.Min(tab.Height-this.Dp(6),Font.Height);
            int needed=TextRenderer.MeasureText(TabPages[i].Text,Font).Width+size+this.Dp(7);
            if (size>0 && tab.Width>=needed)
            {
                int x=tab.Left+(tab.Width-needed)/2;
                WorkshopIcons.Draw(g,TabPages[i].Tag is Symbol icon ? icon : TabPages[i] is AssemblyPage ? Symbol.Assembly :
                    TabPages[i] is AssemblyPackagePage ? Symbol.Copy : Symbol.Drawing,
                    new Rectangle(x,tab.Top+(tab.Height-size)/2,size,size),ink);
                caption.X+=size+this.Dp(7);
                caption.Width-=size+this.Dp(7);
            }
            TextRenderer.DrawText(g, TabPages[i].Text, Font, caption, ink, TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (!selected) continue;
            int h = this.Dp(3);
            g.FillRectangle(marker, tab.Left + this.Dp(4), y - h + 1, tab.Width - this.Dp(8), h);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(tab, -2, -2), ink, InterfaceStyle.Canvas);
        }
        base.OnPaint(e);
    }
}

internal sealed class SurfacePanel : Panel
{
    private readonly int radius;

    internal SurfacePanel(Color color, int radius = 8)
    {
        this.radius = radius;
        BackColor = color;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(InterfaceStyle.Behind(this));
        if (Width < 2 || Height < 2) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = InterfaceStyle.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), this.Dp(radius));
        using var fill = new SolidBrush(BackColor);
        using var border = new Pen(InterfaceStyle.Border);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }
}

internal enum CommandStyle { Standard, Accent, Quiet }

internal sealed partial class CommandButton : Button
{
    internal static CommandButton Remember(string caption) => new CommandButton(caption)
        { Icon = Symbol.Bookmark, IconColor = InterfaceStyle.Blue };

    internal static CommandButton DeletePreset() => new CommandButton("Удалить набор", Glyph.Delete, CommandStyle.Quiet);

    private bool currentTab;
    internal bool CurrentTab
    {
        get => currentTab;
        set
        {
            if (currentTab==value) return;
            currentTab=value;
            Invalidate();
            if(IsHandleCreated && AccessibleRole is AccessibleRole.RadioButton or AccessibleRole.CheckButton)
                AccessibilityNotifyClients(AccessibleEvents.StateChange,-1);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => AccessibleRole is AccessibleRole.RadioButton or AccessibleRole.CheckButton
        ? new ModeAccessibleObject(this) : base.CreateAccessibilityInstance();

    private sealed class ModeAccessibleObject : ControlAccessibleObject
    {
        private readonly CommandButton button;
        internal ModeAccessibleObject(CommandButton owner) : base(owner) => button=owner;
        public override AccessibleRole Role => button.AccessibleRole;
        public override AccessibleStates State => (base.State & ~AccessibleStates.Checked) |
            (button.CurrentTab ? AccessibleStates.Checked : AccessibleStates.None);
        public override string DefaultAction => Role==AccessibleRole.RadioButton ? "Выбрать" :
            button.CurrentTab ? "Выключить" : "Включить";
        public override void DoDefaultAction() => button.PerformClick();
    }

    internal static CommandButton SheetArrow(bool next, string name) => new CommandButton("")
        { Icon = next ? Symbol.Arrow : Symbol.Back, AccessibleName = name };

    internal static void UpdateArrows(CommandButton previous, CommandButton next, int index, int count, bool available = true)
    {
        previous.Enabled = available && index > 0 && index < count;
        next.Enabled = available && index >= 0 && index + 1 < count;
    }
    internal bool Highlight { get; set; }
    internal Symbol Icon { get; set; }
    internal Color? IconColor { get; set; }
    internal bool HasSymbol => Icon!=Symbol.None || !string.IsNullOrEmpty(glyph);
    internal string? CompactGlyph { get; set; }
    private CommandStyle style;
    internal CommandStyle Style
    {
        get => style;
        set { if (style != value) { style = value; Invalidate(); } }
    }
    private readonly string glyph;
    private bool hovered, pressed;

    internal CommandButton(string text, string glyph = "", CommandStyle style = CommandStyle.Standard)
    {
        this.style = style;
        this.glyph = glyph;
        Text = text;
        Font = InterfaceStyle.Body;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Margin = Padding.Empty;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.ResizeRedraw, true);
        Size = GetPreferredSize(Size.Empty);
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        // Layout panels should measure the label at its current DPI, even if a
        // smaller cell clipped the button before the form's first scale pass.
        if (Dock == DockStyle.None && Parent is TableLayoutPanel or FlowLayoutPanel)
        {
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            AutoSize = true;
        }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        return new Size(text + this.Dp((style == CommandStyle.Quiet ? 18 : 28) + (Icon==Symbol.Down ? 14 : HasSymbol ? 24 : 0)), this.Dp(34));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color bg = InterfaceStyle.Behind(this);
        g.Clear(bg);
        if (Width < 4 || Height < 4) return;
        bool primary = style == CommandStyle.Accent;
        Color fill = primary ? InterfaceStyle.Primary : style == CommandStyle.Quiet ? bg : InterfaceStyle.Input;
        Color ink = primary ? InterfaceStyle.OnPrimary : InterfaceStyle.Ink;
        if (CurrentTab || Highlight)
        {
            ink=InterfaceStyle.Blue;
            fill=InterfaceStyle.Blend(InterfaceStyle.Surface,ink,CurrentTab ? .09f : .12f);
            if (SystemInformation.HighContrast) { fill=InterfaceStyle.SelectedRow; ink=InterfaceStyle.SelectedInk; }
        }
        if (!Enabled)
        {
            ink = InterfaceStyle.Disabled;
            fill = style == CommandStyle.Quiet ? bg : InterfaceStyle.Subtle;
        }
        else if ((hovered || pressed) && !SystemInformation.HighContrast)
            fill = style == CommandStyle.Accent
                ? InterfaceStyle.ActiveAccent(fill, ink == Color.Black, pressed)
                : InterfaceStyle.Blend(fill, ink, pressed ? .12f : .06f);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = InterfaceStyle.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), this.Dp(6));
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (style != CommandStyle.Quiet || SystemInformation.HighContrast)
        {
            using var pen = new Pen(style == CommandStyle.Accent && Enabled ? fill :
                Highlight && Enabled ? InterfaceStyle.Blend(bg,ink,.5f) : InterfaceStyle.InputBorder);
            g.DrawPath(pen, path);
        }

        if (Detail != null) DrawWrapped(g, ink);
        else
        {
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            bool compact = CompactGlyph != null && Width < GetPreferredSize(Size.Empty).Width;
            string label = compact ? CompactGlyph! : Text;
            Font font = compact ? this.UiFont(InterfaceStyle.Icons) : Font;
            int text = TextRenderer.MeasureText(label, font, Size.Empty, TextFormatFlags.NoPadding).Width;
            int glyphSpan = HasSymbol ? this.Dp(24) : 0;
            int x = TextAlign == ContentAlignment.MiddleLeft ? this.Dp(12) :
                Math.Max(this.Dp(5), (Width - glyphSpan - text) / 2);
            if (Icon!=Symbol.None)
            {
                int size=Math.Min(this.Dp(18),Height-this.Dp(2));
                WorkshopIcons.Draw(g,Icon,new Rectangle(text==0?(Width-size)/2:x,(Height-size)/2,size,size),
                    !Enabled || primary || SystemInformation.HighContrast ? ink : IconColor??ink);
            }
            else if (glyph.Length != 0)
                TextRenderer.DrawText(g, glyph, this.UiFont(InterfaceStyle.Icons), new Rectangle(x, 0, this.Dp(18), Height), ink, flags | TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, label, font, new Rectangle(x + glyphSpan, 0, Math.Max(0, Width - x - glyphSpan - this.Dp(4)), Height),
                ink, flags | TextFormatFlags.EndEllipsis);
        }
        if (CurrentTab)
        {
            using var marker=new SolidBrush(!Enabled || SystemInformation.HighContrast ? ink : InterfaceStyle.Blue);
            g.FillRectangle(marker,this.Dp(6),Height-this.Dp(3),Width-this.Dp(12),this.Dp(3));
        }
        int inset = this.Dp(3);
        if (Focused && ShowFocusCues && Width > 2 * inset && Height > 3 * inset)
        {
            using var ring = InterfaceStyle.Rounded(new RectangleF(inset, inset, Width - 2 * inset,
                Height - 2 * inset - (CurrentTab ? inset : 0)), this.Dp(2));
            using var pen = new Pen(ink, this.Dp(2));
            g.DrawPath(pen, ring);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { pressed = true; Invalidate(); } }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); pressed = false; Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed = false; Invalidate(); }
}

internal sealed class OptionCheck : CheckBox
{
    private readonly bool toggle, rowChoice;
    internal Symbol RowIcon { get; set; }
    internal Color RowIconColor { get; set; }
    private bool hovered;

    internal OptionCheck(string label, bool toggle = false, bool rowChoice = false)
    {
        this.toggle = toggle;
        this.rowChoice = rowChoice;
        Text = toggle ? "" : label;
        AccessibleName = label;
        Font = InterfaceStyle.Body;
        Margin = Padding.Empty;
        Dock = DockStyle.Fill;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var bg = InterfaceStyle.Behind(this);
        g.Clear(bg);
        var ink = Enabled ? InterfaceStyle.Ink : InterfaceStyle.Disabled;
        int indent = this.Dp(rowChoice ? 26 : 40);
        if (rowChoice)
            ChoiceMarks.Square(g, new Rectangle(0,0,this.Dp(20),Height), this.Dp(16), Checked,
                CheckState == CheckState.Indeterminate, Enabled);
        else
            ChoiceMarks.Switch(g, toggle ? ClientRectangle : new Rectangle(0,0,this.Dp(34),Height),
                this.Dp(toggle ? 19 : 16), Checked, CheckState == CheckState.Indeterminate, Enabled, hovered && Enabled);
        if(rowChoice && RowIcon!=Symbol.None)
        {
            int size=this.Dp(25);
            WorkshopIcons.Draw(g,RowIcon,new Rectangle(indent,(Height-size)/2,size,size),
                Enabled && !SystemInformation.HighContrast ? RowIconColor : ink);
            indent+=size+this.Dp(9);
        }
        if (!toggle)
            TextRenderer.DrawText(g, Text, Font, new Rectangle(indent, 0, Math.Max(1, Width - indent), Height), ink,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1), ink, bg);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
}

// The inner controls retain the native Windows editor, IME, drop-down and UI Automation roles.
internal sealed class InputField : Panel
{
    private readonly Control input;
    private readonly ComboBox? combo;
    private readonly NumericUpDown? number;
    private readonly StepButton? up, down;
    private bool hovered;
    private readonly Panel viewport;
    private readonly string placeholder;
    private readonly Label? displayValue;
    private ChoicePopup? popup;
    internal Func<ComboBox,int>? MeasureListText { get; set; }
    internal bool KeepValueEnd { get; set; }

    internal InputField(Control input, string name, string placeholder = "")
    {
        this.input = input;
        this.placeholder = placeholder;
        combo = input as ComboBox;
        number = input as NumericUpDown;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ResizeRedraw = true;
        input.AccessibleName = name;
        input.Font = InterfaceStyle.Body;
        input.ForeColor = InterfaceStyle.Ink;
        viewport = new Panel { Margin = Padding.Empty, TabStop = false };
        Controls.Add(viewport);
        viewport.Controls.Add(input);
        // A disabled native numeric editor ignores ForeColor. Show its value using
        // the same themed label as resting editable combos, retaining the native editor.
        if (number != null || combo?.DropDownStyle == ComboBoxStyle.DropDown ||
            input is TextBox { Multiline:false,UseSystemPasswordChar:false,PasswordChar:'\0' } && placeholder.Length>0)
        {
            displayValue = new FieldLabel { Dock = DockStyle.Fill, Margin = Padding.Empty, UseMnemonic = false,
                TextAlign = number?.TextAlign == HorizontalAlignment.Right ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft,
                Font = input.Font, AccessibleRole = AccessibleRole.None };
            viewport.Controls.Add(displayValue);
            displayValue.BringToFront();
            displayValue.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && input.Enabled) input.Focus(); };
            input.TextChanged += (_, _) => UpdateDisplayValue();
        }
        if (combo != null)
        {
            combo.FlatStyle = FlatStyle.Flat;
            combo.DrawMode = DrawMode.OwnerDrawFixed;
            combo.DrawItem += DrawItem;
            combo.HandleCreated += (_, _) => PerformLayout();
            combo.DpiChangedAfterParent += (_, _) => PerformLayout();
            combo.DropDown += (_, _) =>
            {
                popup?.Detach();
                popup = ChoicePopup.Open(this, combo);
                SetColors();
            };
            combo.DropDownClosed += (_, _) =>
            {
                popup?.Detach();
                popup = null;
                SetColors();
            };
            combo.HandleDestroyed += (_, _) => { popup?.Detach(); popup = null; };
        }
        else if (number != null)
        {
            number.Dock = DockStyle.None;
            number.BorderStyle = BorderStyle.None;
            up = new StepButton(number, true);
            down = new StepButton(number, false);
            Controls.AddRange(new Control[] { up, down });
        }
        else if (input is TextBox box) box.BorderStyle = BorderStyle.None;
        foreach (var part in new Control[] { this, viewport, input }.Concat(input.Controls.Cast<Control>()))
        {
            part.MouseEnter += (_, _) => { hovered = true; Invalidate(); };
            part.MouseLeave += (_, _) => { hovered = false; Invalidate(); };
        }
        input.GotFocus += (_, _) => SetColors();
        input.LostFocus += (_, _) => SetColors();
        input.EnabledChanged += (_, _) => SetColors();
        viewport.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) Open(); };
        SetColors();
    }

    // A standard Label adds glyph padding. The underlying editor does not,
    // so its text would jump sideways on focus and again on blur.
    private sealed class FieldLabel : Label
    {
        private ToolTip? overflow;

        protected override void OnPaint(PaintEventArgs e)
        {
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
            if (TextAlign == ContentAlignment.MiddleRight) flags |= TextFormatFlags.Right;
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, flags);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (ChoicePopup.TextWidth(Text, Font) > ClientSize.Width)
                (overflow ??= new ToolTip()).SetToolTip(this, Text);
            else overflow?.SetToolTip(this, "");
            base.OnMouseEnter(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) overflow?.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class StepButton : Button
    {
        private readonly NumericUpDown editor;
        private readonly bool increase;
        private bool hot;
        internal StepButton(NumericUpDown editor, bool increase)
        {
            this.editor = editor;
            this.increase = increase;
            TabStop = false;
            AccessibleName = (increase ? "Увеличить · " : "Уменьшить · ") + editor.AccessibleName;
        }
        protected override void OnClick(EventArgs e)
        {
            editor.Focus();
            if (increase) editor.UpButton(); else editor.DownButton();
            base.OnClick(e);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            bool active = hot && Enabled;
            g.Clear(active ? InterfaceStyle.SelectedRow : editor.BackColor);
            var saved = g.Save();
            g.TranslateTransform(Width / 2f, Height / 2f);
            if (increase) g.RotateTransform(180);
            int size = this.Dp(16);
            WorkshopIcons.Draw(g, Symbol.Down, new Rectangle(-size/2,-size/2,size,size),
                !Enabled ? InterfaceStyle.Disabled : active ? InterfaceStyle.SelectedInk : InterfaceStyle.Ink);
            g.Restore(saved);
        }
    }

    private void SetColors()
    {
        BackColor = viewport.BackColor = input.BackColor = input.Enabled ? InterfaceStyle.Input : InterfaceStyle.Subtle;
        input.ForeColor = input.Enabled ? InterfaceStyle.Ink : InterfaceStyle.Disabled;
        if (up != null && down != null) up.Enabled = down.Enabled = input.Enabled;
        UpdateDisplayValue();
        Invalidate(true);
    }

    private void UpdateDisplayValue()
    {
        if (displayValue==null) return;
        bool hint=input is TextBox && input.Text.Length==0;
        displayValue.BackColor=viewport.BackColor;
        displayValue.Text=hint ? placeholder : input.Text;
        displayValue.ForeColor=!input.Enabled ? InterfaceStyle.Disabled : hint ? InterfaceStyle.Muted : InterfaceStyle.Ink;
        displayValue.Visible=input is TextBox ? hint && !input.ContainsFocus :
            !input.Enabled || combo!=null && !input.ContainsFocus && !combo.DroppedDown;
    }

    private void Open()
    {
        if (!input.Enabled) return;
        input.Focus();
        if (combo != null) combo.DroppedDown = !combo.DroppedDown;
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Open(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (viewport == null) return;
        int h = Math.Min(Math.Max(1, Height - this.Dp(5)), input.Font.Height + (number != null || displayValue == null ? this.Dp(4) : 0));
        int left = this.Dp(number == null ? 10 : 6);
        viewport.SetBounds(left, (Height - h) / 2, Math.Max(1, Width - left - this.Dp(combo == null && number == null ? 8 : 30)), h);
        if (number != null && up != null && down != null)
        {
            // Keep the native edit, keyboard and wheel. Clip only the system-coloured
            // spin buttons at the edge of the viewport, as we do for combo arrows.
            int buttons = number.Controls.Cast<Control>().FirstOrDefault(c => c is not TextBoxBase)?.Width ?? 0;
            number.SetBounds(0, (h - number.Height) / 2, viewport.Width + buttons, number.Height);
            int w = this.Dp(23), x = Width - w - this.Dp(3), pad = this.Dp(2);
            up.SetBounds(x, pad, w, Math.Max(1,Height / 2 - pad));
            down.SetBounds(x, Height / 2, w, Math.Max(1,Height - Height / 2 - pad));
        }
        else if (combo == null) input.SetBounds(0, (h - input.PreferredSize.Height) / 2, viewport.Width, input.PreferredSize.Height);
        else
        {
            bool icons = combo.Items.Count > 0 && combo.Items[0] is IconChoice;
            combo.ItemHeight = Math.Max(input.Font.Height + this.Dp(12), this.Dp(icons ? 39 : 34));
            var (leftInset, rightInset) = ChoicePopup.TextInsets(combo);
            // The native edit control draws at the top of the row. Center its
            // single line independently of the taller popup items.
            int offset = (h - (displayValue == null ? combo.Height : combo.PreferredHeight)) / 2;
            combo.SetBounds(-leftInset, offset, viewport.Width + leftInset + rightInset, combo.Height);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(InterfaceStyle.Behind(this));
        if (Width < 4 || Height < 4) return;
        bool expanded = popup != null || combo?.DroppedDown == true;
        bool active = input.ContainsFocus || expanded;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = InterfaceStyle.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), this.Dp(combo == null ? 4 : 6));
        using var fill = new SolidBrush(BackColor);
        bool focus = combo != null && active && input.Enabled;
        using var edge = new Pen(focus ? InterfaceStyle.Blue : !input.Enabled ? InterfaceStyle.Border : hovered ? InterfaceStyle.Muted : InterfaceStyle.InputBorder,
            focus ? this.Dp(1) : 1) { Alignment = PenAlignment.Inset };
        g.FillPath(fill, shape); g.DrawPath(edge, shape);
        if (combo == null && input.Enabled)
        {
            using var bar = new Pen(active ? InterfaceStyle.Accent : InterfaceStyle.Muted, this.Dp(active ? 2 : 1));
            g.DrawLine(bar, this.Dp(3), Height - bar.Width / 2, Width - this.Dp(3), Height - bar.Width / 2);
        }
        if (combo != null)
        {
            var state = g.Save();
            g.TranslateTransform(Width - this.Dp(17), Height / 2f);
            if (expanded) g.RotateTransform(180);
            int size = this.Dp(18);
            WorkshopIcons.Draw(g, Symbol.Down, new Rectangle(-size / 2, -size / 2, size, size),
                !input.Enabled ? InterfaceStyle.Disabled : expanded ? InterfaceStyle.Blue : InterfaceStyle.Muted);
            g.Restore(state);
        }
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (combo == null || e.Bounds.Width <= 0) return;
        bool face = (e.State & DrawItemState.ComboBoxEdit) != 0;
        int index = face && popup != null ? popup.Current : e.Index;
        if (index >= combo.Items.Count) return;
        bool hot = !face && (e.State & DrawItemState.Selected) != 0;
        bool current = !face && index >= 0 && index == (popup?.Current ?? combo.SelectedIndex);
        var bg = face ? BackColor : ChoicePopup.Background;
        var fg = !combo.Enabled || index < 0 ? InterfaceStyle.Disabled : InterfaceStyle.Ink;
        using var fill = new SolidBrush(bg);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var rect = e.Bounds;
        if (face) rect.Width = Math.Max(1, Math.Min(rect.Width, viewport.Width - combo.Left - rect.X - this.Dp(2)));
        else
        {
            if (hot || current)
            {
                bool high = SystemInformation.HighContrast;
                Color tint = high ? (hot ? SystemColors.Highlight : bg) : current
                    ? InterfaceStyle.Blend(bg, InterfaceStyle.Blue, hot ? .19f : .13f)
                    : InterfaceStyle.Blend(bg, InterfaceStyle.Ink, .075f);
                if (high && hot) fg = SystemColors.HighlightText;
                var state = e.Graphics.Save();
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var highlight = new SolidBrush(tint);
                using var row = InterfaceStyle.Rounded(Rectangle.Inflate(rect, -this.Dp(1), -this.Dp(1)), this.Dp(5));
                e.Graphics.FillPath(highlight, row);
                e.Graphics.Restore(state);
            }
            if (current)
                ChoiceMarks.Square(e.Graphics, new Rectangle(rect.Right - this.Dp(28), rect.Top, this.Dp(20), rect.Height),
                    this.Dp(14), true, ink: SystemInformation.HighContrast ? fg : InterfaceStyle.Blue);
            rect.X += this.Dp(ChoicePopup.TextInset);
            rect.Width = Math.Max(1, rect.Width - this.Dp(ChoicePopup.TextInset + ChoicePopup.MarkSpace));
        }
        var item = index < 0 ? null : combo.Items[index];
        string value = item == null ? placeholder : combo.GetItemText(item);
        if (face && KeepValueEnd && item != null && ChoicePopup.TextWidth(value, combo.Font) > rect.Width)
            value = WorkshopGrid.ShortenCell(value, s => ChoicePopup.TextWidth(s, combo.Font) <= rect.Width);
        if (item is IconChoice choice)
        {
            int size = this.Dp(18), space = this.Dp(ChoicePopup.IconSpace);
            if (face && choice.ShortTitle != null && ChoicePopup.TextWidth(value, combo.Font) > rect.Width - space)
                value = choice.ShortTitle;
            if (!face || ChoicePopup.TextWidth(value, combo.Font) <= rect.Width - space)
            {
                WorkshopIcons.Draw(e.Graphics, choice.Icon,
                    new Rectangle(rect.Left, rect.Top + (rect.Height - size) / 2, size, size),
                    !combo.Enabled || SystemInformation.HighContrast ? fg :
                    current || face ? InterfaceStyle.Blue : InterfaceStyle.Muted);
                rect.X += space;
                rect.Width = Math.Max(1, rect.Width - space);
            }
        }
        TextRenderer.DrawText(e.Graphics, value, combo.Font, rect, fg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
