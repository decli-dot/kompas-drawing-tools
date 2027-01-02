using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using Microsoft.Win32;

namespace KompasDrawingTools;

internal static class InterfaceStyle
{
    private static readonly bool Dark = Setting(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        "AppsUseLightTheme", 1) == 0;
    private static readonly Color SystemAccent = ReadAccent();
    internal static bool DarkControls => Dark && !SystemInformation.HighContrast;

    internal static Color Canvas => Tone(0xF6F8FA, 0x202124, SystemColors.Control);
    internal static Color Surface => Tone(0xFFFFFF, 0x252629, SystemColors.Window);
    internal static Color Subtle => Tone(0xEFF3F7, 0x303237, SystemColors.Control);
    internal static Color Input => Tone(0xFFFFFF, 0x34383F, SystemColors.Window);
    internal static Color Ink => Tone(0x172331, 0xF1F3F7, SystemColors.WindowText);
    internal static Color Muted => Tone(0x526376, 0xBAC4CF, SystemColors.WindowText);
    internal static Color Disabled => Tone(0x70747B, 0xA4A4A4, SystemColors.GrayText);
    internal static Color Border => Tone(0xDCE2E9, 0x41454B, SystemColors.WindowFrame);
    internal static Color InputBorder => Tone(0xC0CAD5, 0x555E67, SystemColors.WindowText);
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : SystemAccent;
    internal static Color OnAccent => SystemInformation.HighContrast ? SystemColors.HighlightText : Dark ? Color.Black : Color.White;
    internal static Color Selection => Accent;
    internal static Color SelectionInk => OnAccent;
    internal static Color Error => Tone(0xA4262C, 0xFF99A4, SystemColors.WindowText);
    internal static Color BendError => Tone(0xCE202A, 0xFF636D, SystemColors.WindowText);
    internal static Color Warning => Tone(0x925400, 0xFFCD80, SystemColors.WindowText);
    internal static Color Preview => Surface;
    internal static Color Blue => Tone(0x0564BA, 0x86C6FF, SystemColors.Highlight);
    internal static Color Primary => Tone(0x0868BC, 0x186ABB, SystemColors.Highlight);
    internal static Color OnPrimary => SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White;
    internal static Color SelectedRow => Tone(0xEAF4FF, 0x193D5C, SystemColors.Highlight);
    internal static Color SelectedInk => SystemInformation.HighContrast ? SystemColors.HighlightText : Ink;
    internal static Color Positive => Tone(0x057354, 0x68DBB3, SystemColors.WindowText);
    internal static Color Tube => Tone(0x006C86, 0x61D6F3, SystemColors.WindowText);
    internal static Color Shell => Tone(0xAA376B, 0xF499C6, SystemColors.WindowText);
    internal static Color Violet => Tone(0x7041BE, 0xC0AAFF, SystemColors.WindowText);

    private static readonly string TextFamily = FamilyOr("Segoe UI Variable Text", "Segoe UI");
    private static readonly string DisplayFamily = FamilyOr("Segoe UI Variable Display Semibold", "Segoe UI Semibold");
    private static readonly string IconFamily = FamilyOr("Segoe Fluent Icons", "Segoe MDL2 Assets");
    internal static readonly Font Body = new Font(TextFamily, 10.5f);
    internal static readonly Font Small = new Font(TextFamily, 9f);
    internal static readonly Font Strong = new Font("Segoe UI Semibold", 10.5f);
    internal static readonly Font Section = new Font("Segoe UI Semibold", 13.5f);
    internal static readonly Font Title = new Font(DisplayFamily, 21f);
    internal static readonly Font Icons = new Font(IconFamily, 12f);
    // Keep all icon frames so the window, tray and About select the correct size at each DPI.
    internal static readonly Icon AppIcon = new Icon(typeof(InterfaceStyle), "DrawingTools.ico");

    // A point font on Framework 4.8 is measured at the desktop DPI. Keep a
    // shared set of the six UI fonts per monitor scale, including custom paint.
    private static readonly Font[] DesktopFonts = { Body, Small, Strong, Section, Title, Icons };
    private static readonly int DesktopDpi = ReadDesktopDpi();
    private static readonly Dictionary<int, Font[]> Fonts = new() { [DesktopDpi] = DesktopFonts };

    private static int ReadDesktopDpi()
    {
        using var graphics = Graphics.FromHwnd(IntPtr.Zero);
        return (int)Math.Round(graphics.DpiY);
    }

    private static Font[] FontsFor(int dpi)
    {
        if (!Fonts.TryGetValue(dpi, out var fonts))
            Fonts[dpi] = fonts = Array.ConvertAll(DesktopFonts, font =>
                new Font(font.FontFamily, font.SizeInPoints * dpi / 72f, font.Style, GraphicsUnit.Pixel));
        return fonts;
    }

    internal static Font UiFont(this Control control, Font design) => ScaledFont(design,control.Dp(96));

    internal static Font ScaledFont(Font design, int dpi)
    {
        if (dpi == DesktopDpi) return design;
        int index = Array.IndexOf(DesktopFonts, design);
        return index < 0 ? design : FontsFor(dpi)[index];
    }

    internal static void FitFonts(Control root, bool initial = false)
    {
        int dpi = root.Dp(96);
        if (initial && dpi == DesktopDpi) return;
        var target = FontsFor(dpi);
        Font Match(Font font)
        {
            foreach (var set in Fonts.Values)
                for (int i = 0; i < set.Length; ++i)
                    if (ReferenceEquals(set[i], font)) return target[i];
            return font;
        }
        void Apply(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                // Only retarget fonts explicitly supplied by our theme. The
                // framework manages inherited and already rescaled fonts.
                var font = Match(child.Font);
                if (!ReferenceEquals(child.Font, font)) child.Font = font;
                if (child is DataGridView grid)
                {
                    // WinForms can return a merged copy of the style.
                    var cells = grid.DefaultCellStyle;
                    cells.Font = Match(cells.Font);
                    grid.DefaultCellStyle = cells;
                    var header = grid.ColumnHeadersDefaultCellStyle;
                    header.Font = Match(header.Font);
                    grid.ColumnHeadersDefaultCellStyle = header;
                }
                if (child.HasChildren) Apply(child);
            }
        }
        Apply(root);
        root.PerformLayout();
        root.Invalidate(true);
    }

    private static string FamilyOr(string name, string fallback)
    {
        using var sample = new Font(name, 10f);
        return sample.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? name : fallback;
    }

    private static int Setting(string subkey, string name, int fallback)
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\" + subkey, name, fallback) is int value ? value : fallback; }
        catch (Exception ex) when (ex is SecurityException || ex is UnauthorizedAccessException || ex is IOException) { return fallback; }
    }

    private static Color ReadAccent()
    {
        int bgr = Setting(@"Software\Microsoft\Windows\DWM", "AccentColor", 0xD77800);
        return AdjustAccent(Color.FromArgb(bgr & 255, (bgr >> 8) & 255, (bgr >> 16) & 255), Dark);
    }

    internal static Color AdjustAccent(Color color, bool dark)
    {
        double Linear(byte c) => c <= 10 ? c / 3294.6 : Math.Pow((c / 255d + .055) / 1.055, 2.4);
        double Luminance(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        // Maintain contrast for the primary action even with a very light or dark user accent.
        while (dark ? Luminance(color) < .40 : Luminance(color) > .18)
            color = Blend(color, dark ? Color.White : Color.Black, .10f);
        return color;
    }

    // Keep contrast with the label when the button changes state.
    internal static Color ActiveAccent(Color accent, bool dark, bool pressed) =>
        Blend(accent, dark ? Color.White : Color.Black, pressed ? .22f : .10f);

    private static Color Tone(int light, int dark, Color highContrast) => SystemInformation.HighContrast
        ? highContrast : Color.FromArgb((Dark ? dark : light) | unchecked((int)0xFF000000));

    internal static Color Blend(Color background, Color foreground, float amount)
    {
        int Mix(int a, int b) => (int)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(Mix(background.R, foreground.R), Mix(background.G, foreground.G), Mix(background.B, foreground.B));
    }

    internal static int Dp(this Control control, int value) => DisplayScale.Pixels(value, DisplayScale.Dpi(control));

    internal static Color Behind(Control control)
    {
        for (var parent = control.Parent; parent != null; parent = parent.Parent)
            if (parent.BackColor.A == 255) return parent.BackColor;
        return Canvas;
    }

    internal static GraphicsPath Rounded(RectangleF box, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(2 * radius, Math.Min(box.Width, box.Height));
        if (d <= 0) return path;
        path.AddArc(box.Left, box.Top, d, d, 180, 90);
        path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
        path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static TableLayoutPanel Grid(int columns, int rows)
    {
        var grid = new TableLayoutPanel
        {
            ColumnCount = columns, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        // An implicit AutoSize track can retain the previous layout's size after scaling.
        if (columns == 1) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (rows == 1) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return grid;
    }

    // The drawing form is scaled on load. Dynamic builder cards are created at the current DPI.
    internal static TableLayoutPanel RoughnessFields(Control parameter, InputField value, int dpi = 96)
    {
        var fields = Grid(2, 2);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        Rows(fields, DisplayScale.Pixels(24, dpi), DisplayScale.Pixels(32, dpi));
        fields.Controls.Add(Caption("Параметр", Small, Muted), 0, 0);
        fields.Controls.Add(Caption("Значение, мкм", Small, Muted), 1, 0);
        parameter.Margin = new Padding(0, 0, DisplayScale.Pixels(10, dpi), 0);
        fields.Controls.Add(parameter, 0, 1);
        fields.Controls.Add(value, 1, 1);
        return fields;
    }

    internal static void Rows(TableLayoutPanel layout, params int[] heights)
    {
        layout.RowStyles.Clear();
        foreach (int height in heights)
            layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
    }

    // .NET Framework scales the last absolute column from the space left by
    // the other columns. Preserve its design width even in a narrow window.
    internal static void FixedLastColumn(TableLayoutPanel layout, int width)
    {
        var style = new ColumnStyle(SizeType.Absolute, width);
        layout.ColumnStyles.Add(style);
        void Fit(object? sender, EventArgs args) => style.Width = layout.Dp(width);
        layout.SizeChanged += Fit;
        layout.DpiChangedAfterParent += Fit;
    }

    internal static ComboBox Choice(bool editable = false) => new ComboBox
    {
        DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
        IntegralHeight = false, MaxDropDownItems = 12, DropDownHeight = 324
    };

    internal static void SetLiveText(Label label, string text, bool urgent = false)
    {
        label.LiveSetting = urgent ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite;
        if (label.Text != text) label.Text = text;
    }

    internal static Label Caption(string text, Font font, Color? ink = null) => new Label
    {
        Text = text, Font = font, ForeColor = ink ?? Ink, Dock = DockStyle.Fill, Margin = Padding.Empty,
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false
    };

    internal static void Configure(Form form, string title, Size client, Size minimum)
    {
        form.Text = title;
        form.Font = Body;
        form.BackColor = Canvas;
        form.ForeColor = Ink;
        form.Icon = AppIcon;
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ClientSize = client;
        form.MinimumSize = minimum;
        form.HandleCreated += (_, _) =>
        {
            int value = Dark && !SystemInformation.HighContrast ? 1 : 0;
            DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(int));
        };
        form.Load += ScaleLayout;
        void ScaleLayout(object? sender, EventArgs e)
        {
            form.Load -= ScaleLayout;
            // The constructor builds the entire layout in 96 DPI units. Setting
            // this earlier scales the empty form and leaves fixed rows unscaled.
            form.AutoScaleDimensions = new SizeF(96, 96);
            form.PerformAutoScale();
            FitWindow(true);
            // WinForms applies the suggested rectangle after DpiChanged returns.
            form.DpiChanged += (_, _) => form.BeginInvoke(new Action(() => FitWindow(false)));
        }
        void FitWindow(bool initial)
        {
            if (form.IsDisposed || form.Disposing) return;
            FitFonts(form, initial);
            var area = Screen.FromControl(initial ? form.Owner ?? form : form).WorkingArea;
            form.MinimumSize = new Size(Math.Min(form.Dp(minimum.Width), area.Width), Math.Min(form.Dp(minimum.Height), area.Height));
            if (form.WindowState != FormWindowState.Normal) return;
            form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
            if (initial && form.StartPosition is FormStartPosition.CenterScreen or FormStartPosition.CenterParent)
            {
                var bounds = form.StartPosition == FormStartPosition.CenterParent && form.Owner != null ? form.Owner.Bounds : area;
                form.Location = new Point(bounds.Left + (bounds.Width - form.Width) / 2, bounds.Top + (bounds.Height - form.Height) / 2);
            }
            form.Location = new Point(Math.Max(area.Left, Math.Min(form.Left, area.Right - form.Width)),
                Math.Max(area.Top, Math.Min(form.Top, area.Bottom - form.Height)));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // DataGridView owns two separate native windows. The form's dark title
    // bar and the grid's background colour do not theme those scroll bars.
    internal static void ThemeScrollBar(Control bar)
    {
        if (!Dark) return;
        void Apply(object? sender, EventArgs args)
        {
            if (bar.IsHandleCreated) ThemeScrollBar(bar.Handle);
        }
        bar.HandleCreated += Apply;
        bar.SystemColorsChanged += Apply;
        Apply(null, EventArgs.Empty);
    }

    internal static void ThemeScrollBar(IntPtr window)
    {
        if (Dark) SetWindowTheme(window, SystemInformation.HighContrast ? null : "DarkMode_Explorer", null);
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string? app, string? classes);
}

internal static class Glyph
{
    internal const string Document = "\uE7C3", Refresh = "\uE72C";
    internal const string Add = "\uE710", Edit = "\uE70F", Delete = "\uE74D";
    internal const string Down = "\uE70D", Paste = "\uE77F";
}
