using System;
using System.Drawing;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ContentDialog : Form
{
    internal ContentDialog(string title, string message, string? action, string? alternative = null,
        string? closeText = null, int? dialogWidth = null)
    {
        // A multiline Win32 edit control only displays CRLF as a line break.
        message = message.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
        int width = dialogWidth ?? (alternative == null ? 465 : 530);
        var measured = TextRenderer.MeasureText(message, Body, new Size(this.Dp(width - 60), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
        int bodyHeight = Math.Max(38, Math.Min(240, (int)Math.Ceiling(measured.Height * 96d / this.Dp(96)) + 12));
        Configure(this, title, new Size(width, 63 + bodyHeight + 68), new Size(310, 160));
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Surface;
        var grid = Grid(1, 3);
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 57));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 59));
        Controls.Add(grid);
        var heading = Caption(title, Section);
        heading.Margin = new Padding(24, 8, 24, 0);
        grid.Controls.Add(heading, 0, 0);
        var body = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, TabStop = false, WordWrap = true,
            Margin = new Padding(24, 0, 20, 10), BorderStyle = BorderStyle.None, BackColor = Surface,
            ForeColor = Ink, Font = Body, Text = message, AccessibleName = title
        };
        // Keep the safe initial button. Tab must also reach the end of long messages.
        body.TabStop = measured.Height > this.Dp(bodyHeight - 8);
        body.ScrollBars = body.TabStop ? ScrollBars.Vertical : ScrollBars.None;
        if (body.TabStop) body.BorderStyle = BorderStyle.FixedSingle;
        body.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.A) { body.SelectAll(); e.SuppressKeyPress = true; }
        };
        grid.Controls.Add(body, 0, 1);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
            BackColor = Subtle, ColumnCount = action == null ? 1 : alternative == null ? 2 : 3,
            RowCount = 1, Padding = new Padding(20, 12, 20, 12) };
        // An implicit AutoSize row can keep the button's pre-scaled height at high DPI.
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(footer, 0, 2);
        var close = new CommandButton(closeText ?? (action == null ? "Закрыть" : "Отмена"),
            style: action == null ? CommandStyle.Accent : CommandStyle.Standard)
            { DialogResult = DialogResult.Cancel, Dock = DockStyle.Fill };
        if (action != null)
        {
            var confirm = new CommandButton(action, style: CommandStyle.Accent) { Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 6, 0), DialogResult = DialogResult.OK };
            footer.Controls.Add(confirm, 0, 0);
            if (alternative != null)
                footer.Controls.Add(new CommandButton(alternative) { Dock = DockStyle.Fill,
                    Margin = new Padding(0, 0, 6, 0), DialogResult = DialogResult.No }, 1, 0);
        }
        for (int i = 0; i < footer.ColumnCount; i++)
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / footer.ColumnCount));
        footer.Controls.Add(close, footer.ColumnCount - 1, 0);
        CancelButton = AcceptButton = close;
        ActiveControl = close;
    }

    internal static bool Ask(IWin32Window owner, string title, string message, string action)
    {
        using var dialog = new ContentDialog(title, message, action);
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }

    internal static void Inform(IWin32Window? owner, string title, string message)
    {
        using var dialog = new ContentDialog(title, message, null);
        if (owner == null) { dialog.StartPosition = FormStartPosition.CenterScreen; dialog.ShowDialog(); }
        else dialog.ShowDialog(owner);
    }
}
