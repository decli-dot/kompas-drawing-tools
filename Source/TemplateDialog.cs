using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed class TemplateDialog : Form
{
    private readonly TextBox name = MainForm.SingleLine();
    private readonly DataGridView items;
    private readonly DataGridViewComboBoxColumn kind;

    internal DemandTemplate? Result { get; private set; }

    internal TemplateDialog(DemandTemplate? original, IReadOnlyCollection<DemandTemplate> existing)
    {
        Text = original == null ? "Новый шаблон" : "Изменение шаблона";
        Font = new Font("Segoe UI", 10f);
        BackColor = InterfaceStyle.Canvas;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(750, 500);
        MinimumSize = new Size(625, 360);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;

        var table = MainForm.Grid(1, 5);
        table.Padding = new Padding(20, 17, 20, 10);
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        Controls.Add(table);

        table.Controls.Add(MainForm.Caption("Название шаблона", 10f, FontStyle.Bold), 0, 0);
        name.AccessibleName = "Название шаблона";
        name.Text = original?.Name ?? "";
        table.Controls.Add(name, 0, 1);

        var hint = MainForm.Caption("Вводи текст пункта. В соседнем столбце задаётся уровень списка.", 9f,
            color: InterfaceStyle.Muted);
        hint.Anchor = AnchorStyles.Left;
        table.Controls.Add(hint, 0, 2);

        items = new DataGridView
        {
            Dock = DockStyle.Fill, Margin = new Padding(0), AutoGenerateColumns = false,
            BackgroundColor = InterfaceStyle.Surface, BorderStyle = BorderStyle.None,
            GridColor = InterfaceStyle.Border, RowHeadersWidth = 28, AllowUserToResizeRows = false,
            AllowUserToResizeColumns = false, ColumnHeadersHeight = 32,
            EditMode = DataGridViewEditMode.EditOnEnter, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders,
            AccessibleName = "Пункты требований"
        };
        items.EnableHeadersVisualStyles = false;
        items.ColumnHeadersDefaultCellStyle.BackColor = InterfaceStyle.Preview;
        items.ColumnHeadersDefaultCellStyle.ForeColor = InterfaceStyle.Ink;
        items.DefaultCellStyle.ForeColor = InterfaceStyle.Ink;
        items.DefaultCellStyle.SelectionBackColor = InterfaceStyle.Preview;
        items.DefaultCellStyle.SelectionForeColor = InterfaceStyle.Ink;
        items.DefaultCellStyle.Padding = new Padding(5, 4, 5, 4);
        items.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Текст пункта", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True }
        });

        kind = new DataGridViewComboBoxColumn
        {
            HeaderText = "Нумерация", Width = 158, FlatStyle = FlatStyle.Flat,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        kind.Items.Add("Без номера");
        kind.Items.Add("Пункт");
        for (int level = 2; level <= 10; level++)
            kind.Items.Add($"Подпункт · уровень {level}");

        items.Columns.Add(kind);
        items.DefaultValuesNeeded += (_, args) => args.Row.Cells[1].Value = kind.Items[1];
        items.KeyDown += PasteParagraphs;

        if (original != null)
        {
            foreach (DemandEntry line in original.Contents)
            {
                int level = line.Numbered ? line.Level + 1 : 0;
                items.Rows[items.Rows.Add(line.Text, kind.Items[level])].Tag = line.Level;
            }
        }
        table.Controls.Add(items, 0, 3);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Padding = new Padding(0, 11, 0, 0), Margin = new Padding(0),
            BackColor = InterfaceStyle.Canvas };
        var save = MainForm.ActionButton("Сохранить шаблон", primary: true);
        var cancel = MainForm.ActionButton("Отмена");
        var delete = MainForm.ActionButton("Удалить строку");
        delete.Width = 124;
        var paste = MainForm.ActionButton("Вставить строки");
        paste.Width = 130;
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange(new Control[] { save, cancel, delete, paste });
        table.Controls.Add(actions, 0, 4);
        CancelButton = cancel;
        AcceptButton = save;
        ActiveControl = name;
        paste.Click += (_, _) => PasteFromClipboard();
        delete.Click += (_, _) =>
        {
            items.EndEdit();
            if (items.CurrentRow is DataGridViewRow row && !row.IsNewRow)
                items.Rows.Remove(row);
        };

        save.Click += (_, _) =>
        {
            try
            {
                items.EndEdit();
                var entries = items.Rows.Cast<DataGridViewRow>().Where(row => !row.IsNewRow)
                    .Select(row =>
                    {
                        int level = kind.Items.IndexOf(row.Cells[1].Value ?? kind.Items[1]);
                        int depth = level == 0 && row.Tag is int savedDepth ? savedDepth : Math.Max(0, level - 1);
                        return new DemandEntry(row.Cells[0].Value as string ?? "",
                            depth, level != 0);
                    });
                DemandTemplate parsed = DemandTemplate.FromEditor(name.Text, entries);
                if (existing.Any(item => item != original &&
                    string.Equals(item.Name, parsed.Name, StringComparison.CurrentCultureIgnoreCase)))
                    throw new UserInputException("Шаблон с таким названием уже есть.");

                Result = parsed;
                DialogResult = DialogResult.OK;
            }
            catch (UserInputException ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
    }

    private void PasteParagraphs(object? sender, KeyEventArgs args)
    {
        if (!args.Control || args.KeyCode != Keys.V || !Clipboard.ContainsText())
            return;
        string text = Clipboard.GetText();
        if (!text.Contains('\n'))
            return;

        PasteFromClipboard();
        args.SuppressKeyPress = true;
    }

    private void PasteFromClipboard()
    {
        if (!Clipboard.ContainsText())
            return;

        items.EndEdit();
        var lines = Clipboard.GetText().Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (DemandEntry row in DemandTemplate.ImportLines(lines))
        {
            int level = row.Numbered && row.Level < kind.Items.Count - 1 ? row.Level + 1 : 0;
            items.Rows[items.Rows.Add(row.Text, kind.Items[level])].Tag = row.Level;
        }
    }
}
