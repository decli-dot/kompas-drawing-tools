using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class SignatureDialog : Form
{
    internal static readonly string[] Labels = { "Проверил", "Техконтроль", "Нормоконтроль", "Утвердил" };
    internal string?[] Values { get; } = new string?[Labels.Length];

    internal SignatureDialog(IReadOnlyCollection<string> people, string?[] previous)
    {
        Configure(this, "Подписи основной надписи", new Size(510, 295), new Size(420, 300));
        StartPosition = FormStartPosition.CenterParent; MinimizeBox = MaximizeBox = false; ShowInTaskbar = false;
        var grid = Grid(2, 6); grid.Padding = new Padding(20, 8, 20, 6);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        InterfaceStyle.Rows(grid, 45, 41, 41, 41, 41, 0);
        Controls.Add(grid);
        var title = Caption("Подписи основной надписи", Section);
        grid.Controls.Add(title, 0, 0); grid.SetColumnSpan(title, 2);
        var boxes = new ComboBox[Labels.Length];
        for (int i = 0; i < boxes.Length; i++)
        {
            grid.Controls.Add(Caption(Labels[i], Body), 0, i + 1);
            var box = boxes[i] = InterfaceStyle.Choice();
            box.Items.Add("Не заполнять");
            foreach (string person in people) box.Items.Add(person);
            box.SelectedIndex = previous[i] != null && box.Items.Contains(previous[i]) ? box.Items.IndexOf(previous[i]) : 0;
            grid.Controls.Add(new InputField(box, Labels[i]) { Margin = new Padding(0, 4, 0, 4) }, 1, i + 1);
        }
        var actions = AdminWindows.Actions(out var ok, out var cancel, "Готово");
        grid.Controls.Add(actions, 0, 5); grid.SetColumnSpan(actions, 2);
        AcceptButton = ok; CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            for (int i = 0; i < boxes.Length; i++) Values[i] = boxes[i].SelectedIndex > 0 ? (string?)boxes[i].SelectedItem : null;
            DialogResult = DialogResult.OK;
        };
    }
}
