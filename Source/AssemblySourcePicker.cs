using System;
using System.Drawing;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Both assembly pages use the same source choices, including on a DPI change.
internal sealed class AssemblySourcePicker : Panel
{
    private readonly CommandButton? more;
    private readonly Label heading = Caption("Выберите исходную сборку", Section);
    internal CommandButton Active { get; } = new("Из активной сборки", style: CommandStyle.Accent)
        { Icon = Symbol.Refresh, TabIndex = 0 };
    internal CommandButton Browse { get; } = new("Открыть сборку…")
        { Icon = Symbol.Folder, TabIndex = 1 };

    internal AssemblySourcePicker(bool allowPart = false, CommandButton? more = null)
    {
        if (allowPart)
        {
            heading.Text = "Выберите исходный документ";
            Active.Text = "Из открытого документа";
            Browse.Text = "Открыть документ…";
        }
        BackColor = Surface;
        Margin = Padding.Empty;
        heading.Dock = DockStyle.None;
        heading.TextAlign = ContentAlignment.MiddleCenter;
        Controls.AddRange(new Control[] { heading, Active, Browse });
        this.more = more;
        if (more != null)
        {
            more.TabIndex = 2;
            Controls.Add(more);
        }
        Layout += (_, _) => Arrange();
        DpiChangedAfterParent += (_, _) => Arrange();
    }

    internal void OfferFolder(bool folder)
    {
        heading.Text = folder ? "Выберите сборку или папку с КД" : "Выберите исходную сборку";
        Browse.Text = folder ? "Папка с КД…" : "Открыть сборку…";
    }

    private void Arrange()
    {
        int w = ClientSize.Width, h = ClientSize.Height;
        int gap = this.Dp(8), row = this.Dp(34);
        int width = Math.Max(this.Dp(210), Math.Max(Active.GetPreferredSize(Size.Empty).Width,
            Browse.GetPreferredSize(Size.Empty).Width));
        if (w <= gap || h < row) return;
        int extra = more == null ? 0 : row + gap;
        bool stack = w < width * 2 + gap && h >= this.Dp(134) + extra;
        int top = Math.Max(0, (h - this.Dp(92) - (stack ? row + gap : 0) - extra) / 2);
        heading.SetBounds(0, top, w, this.Dp(38));
        int y = top + this.Dp(48);
        int button = Math.Min(width, stack ? w : (w - gap) / 2);
        int x = (w - (stack ? button : 2 * button + gap)) / 2;
        Active.SetBounds(x, y, button, row);
        Browse.SetBounds(stack ? x : x + button + gap, stack ? y + row + gap : y, button, row);
        if (more != null)
        {
            int size = Math.Min(w, more.GetPreferredSize(Size.Empty).Width);
            more.SetBounds((w - size) / 2, Browse.Bottom + gap, size, row);
        }
    }
}
