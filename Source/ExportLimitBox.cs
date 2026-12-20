using System.Globalization;
using System.Windows.Forms;

namespace KompasDrawingTools;

// Keep the text of an unfinished edit. NumericUpDown normally clamps it on
// focus loss, which would silently turn an invalid paste into a valid limit.
internal sealed class ExportLimitBox : NumericUpDown
{
    internal ExportLimitBox(int limit)
    {
        AccessibleName = "Длина имени";
        AccessibleDescription = ExportNaming.LimitHint;
        Maximum = ExportNaming.Longest;
        SetLimit(limit);
    }

    internal bool TryRead(out int limit) =>
        int.TryParse(Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out limit) &&
        ExportNaming.ValidLimit(limit);

    internal void SetLimit(int value)
    {
        UserEdit = false;
        Value = value;
        UpdateEditText();
    }

    protected override void ValidateEditText()
    {
        if (TryRead(out _)) base.ValidateEditText();
    }

    protected override void UpdateEditText()
    {
        // WinForms also asks for formatting on focus loss, independently of validation.
        if (!UserEdit || TryRead(out _)) base.UpdateEditText();
    }

    public override void UpButton() => Step(1);
    public override void DownButton() => Step(-1);

    private void Step(int direction)
    {
        if (!int.TryParse(Text.Trim(), out int value)) value = (int)Value;
        if (value < ExportNaming.Shortest)
            SetLimit(direction > 0 ? ExportNaming.Shortest : 0);
        else if (value > ExportNaming.Longest)
            SetLimit(ExportNaming.Longest);
        else if (value == ExportNaming.Shortest && direction < 0)
            SetLimit(0);
        else
            SetLimit(System.Math.Min(ExportNaming.Longest, value + direction));
    }
}
