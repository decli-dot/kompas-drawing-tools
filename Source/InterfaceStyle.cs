using System;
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

    internal static Color Canvas => Tone(0xF3F4F6, 0x202020, SystemColors.Control);
    internal static Color Surface => Tone(0xFDFDFE, 0x2B2B2B, SystemColors.Window);
    internal static Color Subtle => Tone(0xF6F7F9, 0x303030, SystemColors.Control);
    internal static Color Input => Tone(0xFFFFFF, 0x373737, SystemColors.Window);
    internal static Color Ink => Tone(0x1B1B1B, 0xF5F5F5, SystemColors.WindowText);
    internal static Color Muted => Tone(0x555B63, 0xC6C6C6, SystemColors.WindowText);
    internal static Color Disabled => Tone(0x70747B, 0xA4A4A4, SystemColors.GrayText);
    internal static Color Border => Tone(0xDDDFE2, 0x484848, SystemColors.WindowFrame);
    internal static Color InputBorder => Tone(0xBFC3C9, 0x606060, SystemColors.WindowText);
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : SystemAccent;
    internal static Color OnAccent => SystemInformation.HighContrast ? SystemColors.HighlightText : Dark ? Color.Black : Color.White;
    internal static Color Selection => Accent;
    internal static Color SelectionInk => OnAccent;
    internal static Color Error => Tone(0xA4262C, 0xFF99A4, SystemColors.WindowText);
    internal static Color Warning => Tone(0x925400, 0xFFCD80, SystemColors.WindowText);
    internal static Color Preview => Surface;

    private static readonly string TextFamily = FamilyOr("Segoe UI Variable Text", "Segoe UI");
    private static readonly string DisplayFamily = FamilyOr("Segoe UI Variable Display Semibold", "Segoe UI Semibold");
    private static readonly string IconFamily = FamilyOr("Segoe Fluent Icons", "Segoe MDL2 Assets");
    internal static readonly Font Body = new Font(TextFamily, 10.5f);
    internal static readonly Font Small = new Font(TextFamily, 9f);
    internal static readonly Font Strong = new Font("Segoe UI Semibold", 10.5f);
    internal static readonly Font Section = new Font("Segoe UI Semibold", 13.5f);
    internal static readonly Font Title = new Font(DisplayFamily, 21f);
    internal static readonly Font Icons = new Font(IconFamily, 12f);
    internal static readonly Icon? AppIcon = Icon.ExtractAssociatedIcon(typeof(InterfaceStyle).Assembly.Location);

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

    internal static int Dp(this Control control, int value) => (int)Math.Round(value * control.DeviceDpi / 96d);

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

    internal static TableLayoutPanel Grid(int columns, int rows) => new TableLayoutPanel
    {
        ColumnCount = columns, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty
    };

    internal static void Rows(TableLayoutPanel layout, params int[] heights)
    {
        foreach (int height in heights)
            layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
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
        form.AutoScaleDimensions = new SizeF(96, 96);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ClientSize = client;
        form.MinimumSize = minimum;
        form.HandleCreated += (_, _) =>
        {
            int value = Dark && !SystemInformation.HighContrast ? 1 : 0;
            DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(int));
        };
        form.Load += (_, _) =>
        {
            var area = Screen.FromControl(form.Owner ?? form).WorkingArea;
            form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, area.Width), Math.Min(form.MinimumSize.Height, area.Height));
            form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
            form.Location = new Point(Math.Max(area.Left, Math.Min(form.Left, area.Right - form.Width)),
                Math.Max(area.Top, Math.Min(form.Top, area.Bottom - form.Height)));
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

internal static class Glyph
{
    internal const string Document = "\uE7C3", Refresh = "\uE72C";
    internal const string Add = "\uE710", Edit = "\uE70F", Delete = "\uE74D", Apply = "\uE73E";
    internal const string Down = "\uE70D", Paste = "\uE77F";
}
