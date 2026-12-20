using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckUiFour(string dir)
    {
        using var window = TestWindow(480, 240);
        var number = new ExportLimitBox(0);
        var field = new InputField(number, "Длина имени") { Dock = DockStyle.Top, Height = window.Dp(34) };
        string copied = "";
        var copy = SupportMail.CopyAddress(text => copied = text);
        copy.Dock = DockStyle.Bottom;
        window.Controls.AddRange(new Control[] { field, copy });
        window.Show();

        for (int n = 16; n <= 251; n++)
        {
            number.UpButton();
            Check(number.TryRead(out int limit) && limit == n, "Increment skipped " + n);
        }
        number.UpButton();
        Check(number.Value == 251, "Limit above maximum");
        for (int n = 250; n >= 16; n--)
        {
            number.DownButton();
            Check(number.Value == n, "Decrement skipped " + n);
        }
        number.DownButton();
        number.DownButton();
        Check(number.Value == 0, "Automatic below 16");
        number.Enabled = false;
        var passive = number.Parent!.Controls.OfType<Label>().Single();
        Check(passive.Visible && passive.ForeColor == InterfaceStyle.Disabled && passive.Text == "0",
            "Disabled numeric palette");
        number.Enabled = true;
        Check(!passive.Visible, "Numeric input obscured by disabled text");
        var steps = field.Controls.OfType<Button>().OrderBy(b => b.Top).ToArray();
        steps[0].PerformClick();
        Check(number.Text == "16", "Increment arrow did not activate");
        steps[1].PerformClick();
        Check(number.Text == "0", "Decrement arrow did not restore automatic length");
        foreach (var text in new[] { "1", "15", "252", "-1", "17,2", "abc", "12345678912345" })
        {
            number.Focus();
            number.Controls.OfType<TextBoxBase>().Single().Text = text;
            copy.Focus();
            Check(number.Text == text && !number.TryRead(out _), "Invalid limit accepted: " + text);
        }
        number.SetLimit(0);
        Check(number.TryRead(out int reset) && reset == 0, "Reset from invalid text");
        foreach (var value in new[] { 0, 16, 17, 251 })
        {
            number.Text = value.ToString();
            Check(number.TryRead(out int parsed) && parsed == value, "Typed limit");
        }
        var store = new PreferencesStore(Path.Combine(dir,"names.json"));
        foreach (var value in new[] { 16, 17, 251, 0 })
        {
            var prefs = store.Load();
            prefs.ExportNamePattern = "{обозначение} - {наименование}";
            prefs.ExportNameLimit = value;
            store.Save(prefs);
            var restored = ExportNaming.Restore(store.Load());
            var example = restored.Stem(new ComponentRow { Kind=ComponentKind.Part, Marking="А.001", Name="Кронштейн опоры" });
            Check(restored.Pattern == prefs.ExportNamePattern && restored.Limit == value &&
                (value == 16 || value == 17 ? example.Length == value : example.EndsWith("опоры")), "Name preference and example");
        }
        Check(ExportNaming.Restore(new Preferences { ExportNameLimit = 1 }).Limit == 0, "Invalid saved limit");
        Check(copy.Text == "Копировать адрес" && copy.Icon == Symbol.Copy, "Copy address command");
        copy.PerformClick();
        Check(copied == SupportMail.Address && copy.Text == "Скопировано" && copy.Icon == Symbol.None, "Inline copy feedback");
        Console.WriteLine("PASS: UI-4 file name limits 0/16..251, invalid input, preference roundtrip, samples and copy feedback.");
    }
}
