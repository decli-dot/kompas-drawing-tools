using System;
using System.Globalization;
using System.Windows.Forms;

namespace KompasDrawingTools;

// NumericUpDown accepts thousands separators and coerces invalid input on focus loss.
// For cutting distances both decimal separators are common, and 2,5 must never become 25.
internal sealed class ExportDistanceBox : NumericUpDown
{
    internal ExportDistanceBox(string name,double initial)
    {
        AccessibleName=name;
        TextAlign=HorizontalAlignment.Right;
        DecimalPlaces=1;
        Increment=.1m;
        Minimum=0;
        Maximum=1000;
        Value=(decimal)Math.Min(1000,Math.Max(0,initial));
    }

    private bool TryRead(out decimal mm) =>
        decimal.TryParse(Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out mm)
        && mm>=Minimum && mm<=Maximum && mm==Math.Round(mm,1);

    internal double Millimeters => TryRead(out decimal mm) ? (double)mm :
        throw new UserInputException("Раскрой · укажите от 0 до 1 000 мм с точностью до 0,1 мм.");

    protected override void OnTextBoxKeyPress(object source,KeyPressEventArgs e)
    {
        if(e.KeyChar is ',' or '.') e.KeyChar=CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator[0];
        base.OnTextBoxKeyPress(source,e);
    }

    protected override void ValidateEditText()
    {
        if(!TryRead(out decimal mm)) return;
        UserEdit=false;
        Value=mm;
        base.UpdateEditText();
    }

    protected override void UpdateEditText()
    {
        if(UserEdit) ValidateEditText();
        else base.UpdateEditText();
    }

    public override void UpButton()
    {
        ValidateEditText();
        if(!UserEdit) base.UpButton();
    }

    public override void DownButton()
    {
        ValidateEditText();
        if(!UserEdit) base.DownButton();
    }
}
