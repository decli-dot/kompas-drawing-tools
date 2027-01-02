using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class IconChoice
{
    private readonly string title;
    internal Symbol Icon { get; }
    internal string? ShortTitle { get; }
    internal IconChoice(Symbol icon, string title, string? shortTitle = null)
    {
        Icon = icon;
        this.title = title;
        ShortTitle = shortTitle;
    }
    public override string ToString() => title;
}

// Keep the native ComboLBox for scrolling, type-ahead, keyboard navigation
// and accessibility. Only position and frame our own combo's list window.
internal sealed class ChoicePopup : NativeWindow
{
    private const int WindowPosChanging = 0x0046, NcCalcSize = 0x0083, NcPaint = 0x0085;
    private const int NoSize = 1, NoMove = 2, HideWindow = 0x80;
    private readonly Rectangle bounds;
    private readonly int pad, radius;
    internal int Current { get; }
    internal static Color Background => Blend(Surface, Input, .48f);

    internal const int TextInset = 11, MarkSpace = 34, IconSpace = 26;
    internal static int TextWidth(string text, Font font) => TextRenderer.MeasureText(text, font,
        Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;

    // One directory can feed several fields. Measure it once, on first use
    // with the final font, and invalidate the result on a monitor change.
    internal static Func<ComboBox,int> SharedTextWidth(IEnumerable<string> values)
    {
        Font? font = null;
        int dpi = 0, width = 0;
        return combo =>
        {
            int current = DisplayScale.Dpi(combo);
            if (dpi == current && combo.Font.Equals(font)) return width;
            font = combo.Font;
            dpi = current;
            width = 0;
            foreach (string value in values) width = Math.Max(width, TextWidth(value, font));
            return width;
        };
    }

    // The native edit rectangle and the arrow have different DPI behaviour.
    // Use the actual insets so the viewport clips only the chrome, not the caret.
    internal static (int Left,int Right) TextInsets(ComboBox combo)
    {
        var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
        if (combo.IsHandleCreated && GetComboBoxInfo(combo.Handle, ref info) &&
            info.Item.Left >= 0 && info.Item.Right > info.Item.Left && info.Item.Right <= combo.Width)
            return (info.Item.Left, combo.Width - info.Item.Right);
        // A first layout can precede HWND creation. HandleCreated measures again.
        return (0, SystemInformation.VerticalScrollBarWidth);
    }

    internal static ChoicePopup? Open(InputField field, ComboBox combo)
    {
        var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
        if (!GetComboBoxInfo(combo.Handle, ref info) || info.List == IntPtr.Zero) return null;
        return new ChoicePopup(field, combo, info.List);
    }

    internal static void ThemeList(object? sender, EventArgs args)
    {
        var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
        if (sender is ComboBox combo && GetComboBoxInfo(combo.Handle, ref info) && info.List != IntPtr.Zero)
            ThemeScrollBar(info.List);
    }

    private ChoicePopup(InputField field, ComboBox combo, IntPtr list)
    {
        Current = combo.SelectedIndex;
        pad = field.Dp(4);
        radius = field.Dp(9);
        var anchor = field.RectangleToScreen(field.ClientRectangle);
        var area = Screen.FromRectangle(anchor).WorkingArea;
        int count = combo.Items.Count;
        int width = combo.DropDownWidth > combo.Width ? combo.DropDownWidth : 0;
        int extra = 2 * pad + field.Dp(TextInset + MarkSpace + 6);
        if (field.MeasureListText != null)
            width = Math.Max(width, extra + field.MeasureListText(combo));
        // Catalogs with hundreds of ready variants supply their own width.
        else if (count <= 100)
        {
            foreach (object item in combo.Items)
                width = Math.Max(width, extra + (item is IconChoice ? field.Dp(IconSpace) : 0) +
                    TextWidth(combo.GetItemText(item), combo.Font));
        }
        bounds = Fit(anchor, area, width, combo.ItemHeight, count, combo.MaxDropDownItems,
            pad, field.Dp(5), SystemInformation.VerticalScrollBarWidth);
        if (bounds.Height < count * combo.ItemHeight + 2 * pad) ThemeScrollBar(list);
        AssignHandle(list);
        if (SystemInformation.HighContrast) SetWindowRgn(list, IntPtr.Zero, false);
        else
        {
            using var path = Rounded(new RectangleF(0, 0, bounds.Width, bounds.Height), radius);
            using var region = new Region(path);
            using var graphics = Graphics.FromHwnd(list);
            IntPtr shape = region.GetHrgn(graphics);
            // A successful SetWindowRgn transfers ownership to Windows.
            if (SetWindowRgn(list, shape, false) == 0) region.ReleaseHrgn(shape);
        }
    }

    internal static Rectangle Fit(Rectangle anchor, Rectangle area, int width, int rowHeight,
        int count, int limit, int pad, int gap, int scroll)
    {
        int below = area.Bottom - anchor.Bottom - gap;
        int above = anchor.Top - area.Top - gap;
        int rows = Math.Min(limit, Math.Max(1, count));
        int available = Math.Max(above, below);
        rows = Math.Max(1, Math.Min(rows, (available - 2 * pad) / rowHeight));
        int height = rows * rowHeight + 2 * pad;
        width = Math.Min(area.Width, Math.Max(anchor.Width, width + (count > rows ? scroll : 0)));
        int left = Math.Max(area.Left, Math.Min(anchor.Left, area.Right - width));
        int top = height <= below ? anchor.Bottom + gap : anchor.Top - gap - height;
        return new Rectangle(left, Math.Max(area.Top, Math.Min(top, area.Bottom - height)), width, height);
    }

    internal void Detach()
    {
        if (Handle != IntPtr.Zero) ReleaseHandle();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WindowPosChanging)
        {
            base.WndProc(ref m);
            var pos = Marshal.PtrToStructure<WindowPos>(m.LParam);
            if ((pos.Flags & HideWindow) != 0 || (pos.Flags & (NoMove | NoSize)) == (NoMove | NoSize)) return;
            pos.Flags &= ~(NoMove | NoSize);
            pos.X = bounds.X;
            pos.Y = bounds.Y;
            pos.Width = bounds.Width;
            pos.Height = bounds.Height;
            Marshal.StructureToPtr(pos, m.LParam, false);
            return;
        }
        if (m.Msg == NcCalcSize)
        {
            // The first RECT is the proposed client area for both forms of
            // WM_NCCALCSIZE. Preserve the native vertical scrollbar allocation.
            var box = Marshal.PtrToStructure<Rect>(m.LParam);
            base.WndProc(ref m);
            var client = Marshal.PtrToStructure<Rect>(m.LParam);
            int border = client.Left - box.Left;
            client.Left = box.Left + pad;
            client.Top = box.Top + pad;
            client.Right += border - pad;
            client.Bottom = box.Bottom - pad;
            Marshal.StructureToPtr(client, m.LParam, false);
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == NcPaint && Handle != IntPtr.Zero) PaintFrame();
    }

    private void PaintFrame()
    {
        IntPtr window = Handle;
        IntPtr dc = GetWindowDC(window);
        if (dc == IntPtr.Zero) return;
        try
        {
            using var g = Graphics.FromHdc(dc);
            var frame = new Rectangle(Point.Empty, bounds.Size);
            g.ExcludeClip(Rectangle.Inflate(frame, -pad, -pad));
            using var fill = new SolidBrush(Background);
            g.FillRectangle(fill, frame);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(InputBorder);
            if (SystemInformation.HighContrast) g.DrawRectangle(pen, 0, 0, bounds.Width - 1, bounds.Height - 1);
            else
            {
                using var path = Rounded(new RectangleF(.5f, .5f, bounds.Width - 1, bounds.Height - 1), radius);
                g.DrawPath(pen, path);
            }
        }
        finally { ReleaseDC(window, dc); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo
    {
        internal int Size;
        internal Rect Item, Button;
        internal int ButtonState;
        internal IntPtr Combo, Editor, List;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        internal IntPtr Window, After;
        internal int X, Y, Width, Height, Flags;
    }
    [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr combo, ref ComboInfo info);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool repaint);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
