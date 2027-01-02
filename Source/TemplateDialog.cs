using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class TemplateDialog : Form
{
    private readonly TextBox name = new TextBox { MaxLength = 256 };
    private readonly DataGridView items;
    private readonly DataGridViewComboBoxColumn kind;

    internal DemandTemplate? Result { get; private set; }

    internal TemplateDialog(DemandTemplate? original, IReadOnlyCollection<DemandTemplate> existing,
        Action<DemandTemplate>? saveTemplate = null)
    {
        string title = original == null ? "Новый шаблон" : "Изменение шаблона";
        Configure(this, title, new Size(980, 585), new Size(650, 420));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;

        ProductFilter? scope = original?.Scope;
        var table = Grid(1, 7);
        table.Padding = new Padding(24, 8, 24, 0);
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        Controls.Add(table);
        table.Controls.Add(Caption(title, InterfaceStyle.Title), 0, 0);
        table.Controls.Add(Caption("Название шаблона", Body), 0, 1);
        name.Text = original?.Name ?? "";
        table.Controls.Add(new InputField(name, "Название шаблона"), 0, 2);

        var scopeRow = Grid(2, 1);
        scopeRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        scopeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var chooseScope = new CommandButton("Фильтры шаблона") { Anchor = AnchorStyles.Left };
        var scopeLabel = Caption(scope?.Title ?? "Без классификации", Small, Muted);
        scopeLabel.Margin = new Padding(10, 0, 0, 0);
        scopeRow.Controls.Add(chooseScope, 0, 0); scopeRow.Controls.Add(scopeLabel, 1, 0);
        table.Controls.Add(scopeRow, 0, 3);
        chooseScope.Click += (_, _) =>
        {
            using var dialog = new FilterDialog(new FilterPreset { Filter = scope ?? new ProductFilter() }, true);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            scope = dialog.Result.Filter.Product == null ? null : dialog.Result.Filter;
            scopeLabel.Text = scope?.Title ?? "Без классификации";
        };

        var toolbar = Grid(3, 1);
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.Controls.Add(Caption("Пункты требований", Strong), 0, 0);
        var paste = new CommandButton("Вставить строки", Glyph.Paste, CommandStyle.Quiet) { Anchor = AnchorStyles.Right };
        var delete = new CommandButton("Удалить строку", Glyph.Delete, CommandStyle.Quiet) { Anchor = AnchorStyles.Right };
        toolbar.Controls.Add(paste, 1, 0);
        toolbar.Controls.Add(delete, 2, 0);
        table.Controls.Add(toolbar, 0, 4);

        items = new WorkshopGrid
        {
            Dock = DockStyle.Fill, Margin = new Padding(0), AutoGenerateColumns = false,
            BackgroundColor = InterfaceStyle.Surface, BorderStyle = BorderStyle.None,
            GridColor = InterfaceStyle.Border, RowHeadersWidth = 28, AllowUserToResizeRows = false,
            AllowUserToResizeColumns = false, ColumnHeadersHeight = 32,
            EditMode = DataGridViewEditMode.EditOnEnter, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders,
            AccessibleName = "Пункты требований"
        };
        items.EnableHeadersVisualStyles = false;
        items.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        items.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        items.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        items.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Subtle, ForeColor = Ink,
            Font = Strong, Padding = new Padding(5, 0, 0, 0), SelectionBackColor = Subtle, SelectionForeColor = Ink };
        items.RowHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Subtle, ForeColor = Muted,
            SelectionBackColor = Selection, SelectionForeColor = SelectionInk };
        items.DefaultCellStyle.BackColor = Surface;
        items.DefaultCellStyle.ForeColor = Ink;
        items.DefaultCellStyle.SelectionBackColor = Selection;
        items.DefaultCellStyle.SelectionForeColor = SelectionInk;
        items.DefaultCellStyle.Padding = new Padding(5, 4, 5, 4);
        items.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Текст пункта",
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True }
        });

        kind = new WorkshopChoiceColumn
        {
            HeaderText = "Нумерация", FlatStyle = FlatStyle.Flat,
            DisplayStyleForCurrentCellOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        kind.Items.Add("Без номера");
        kind.Items.Add("Пункт");
        for (int level = 2; level <= 10; level++)
            kind.Items.Add($"Подпункт · уровень {level}");

        items.Columns.Add(kind);
        void ConditionColumn(string label, string[] values)
        {
            var column = new WorkshopChoiceColumn { HeaderText = label, FlatStyle = FlatStyle.Flat,
                DisplayStyleForCurrentCellOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
            column.Items.Add("Все"); column.Items.AddRange(values);
            column.DefaultCellStyle.NullValue = "Все";
            items.Columns.Add(column);
        }
        ConditionColumn("Материал", ProductFilter.SelectableSteels);
        ConditionColumn("Категория", ProductFilter.Categories.Concat(new[] { ProductFilter.OtherCategories }).ToArray());
        var vertical=items.Controls.OfType<VScrollBar>().Single();
        bool fitting=false;
        void FitColumns(object? sender,EventArgs args)
        {
            if (fitting || !items.IsHandleCreated || items.IsDisposed || items.Disposing) return;
            fitting=true;
            try
            {
                int D(int value)=>items.Dp(value);
                var header=items.UiFont(Strong);
                items.ColumnHeadersDefaultCellStyle.Font=header;
                items.ColumnHeadersDefaultCellStyle.Padding=new Padding(D(5),0,0,0);
                items.DefaultCellStyle.Padding=new Padding(D(5),D(4),D(5),D(4));
                items.ColumnHeadersHeight=Math.Max(D(32),header.Height+D(8));
                items.RowHeadersWidth=D(28);
                int Minimum(int index,int logical) => Math.Max(D(logical),
                    TextRenderer.MeasureText(items.Columns[index].HeaderText,header,Size.Empty,
                        TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine).Width+D(16));
                int available=items.ClientSize.Width-items.RowHeadersWidth-(vertical.Visible ? vertical.Width : 0);
                int text=Minimum(0,180),category=Minimum(3,93);
                // At minimum width share the reduction between the two long choices.
                // Their drop-downs still display every value in full.
                int reduction=Math.Max(0,text+D(172)+D(154)+category-available);
                int numbering=Math.Max(Minimum(1,118),D(172)-reduction/2);
                int material=Math.Max(Minimum(2,106),D(154)-(reduction+1)/2);
                items.Columns[1].Width=numbering;
                items.Columns[2].Width=material;
                items.Columns[3].Width=category;
                items.Columns[0].Width=Math.Max(text,available-numbering-material-category);
                foreach (var choice in items.Columns.OfType<DataGridViewComboBoxColumn>())
                    choice.DropDownWidth=Math.Max(choice.Width,choice.Items.Cast<string>().Max(value=>
                        TextRenderer.MeasureText(value,items.UiFont(Body)).Width)+D(26));
            }
            finally { fitting=false; }
        }
        Load+=FitColumns;
        items.SizeChanged+=FitColumns;
        items.DpiChangedAfterParent+=FitColumns;
        vertical.VisibleChanged+=FitColumns;
        items.DefaultValuesNeeded += (_, args) => args.Row.Cells[1].Value = kind.Items[1];
        items.KeyDown += PasteParagraphs;

        if (original != null)
        {
            foreach (DemandEntry line in original.Contents)
            {
                int level = line.Numbered ? line.Level + 1 : 0;
                items.Rows[items.Rows.Add(line.Text, kind.Items[level], line.Steel, line.Category)].Tag = line.Level;
            }
        }
        var list = new SurfacePanel(Surface, 4) { Dock = DockStyle.Fill, Padding = new Padding(2) };
        list.Controls.Add(items);
        table.Controls.Add(list, 0, 5);

        var actions = Grid(3, 1);
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var save = new CommandButton("Сохранить шаблон", style: CommandStyle.Accent) { Anchor = AnchorStyles.Right };
        var cancel = new CommandButton("Отмена") { Anchor = AnchorStyles.Right,
            Margin = new Padding(8, 0, 0, 0), DialogResult = DialogResult.Cancel };
        var error = Caption("", Small, Error);
        error.Margin = new Padding(0, 0, 8, 0);
        actions.Controls.Add(error, 0, 0);
        actions.Controls.Add(save, 1, 0);
        actions.Controls.Add(cancel, 2, 0);
        table.Controls.Add(actions, 0, 6);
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
                if (!items.EndEdit()) throw new UserInputException("Завершите редактирование текущего пункта.");
                var entries = items.Rows.Cast<DataGridViewRow>().Where(row => !row.IsNewRow)
                    .Select(row =>
                    {
                        int level = kind.Items.IndexOf(row.Cells[1].Value ?? kind.Items[1]);
                        int depth = level == 0 && row.Tag is int savedDepth ? savedDepth : Math.Max(0, level - 1);
                        string? Condition(int column) => row.Cells[column].Value is string text && text != "Все" ? text : null;
                        return new DemandEntry(row.Cells[0].Value as string ?? "", depth, level != 0)
                            { Steel = Condition(2), Category = Condition(3) };
                    });
                DemandTemplate parsed = DemandTemplate.FromEditor(name.Text, entries);
                if (saveTemplate == null && existing.Any(item => item != original &&
                    string.Equals(item.Name, parsed.Name, StringComparison.CurrentCultureIgnoreCase)))
                    throw new UserInputException("Шаблон с таким названием уже есть.");

                if (parsed.Contents.Any(row => row.Steel != null || row.Category != null) &&
                    (scope?.Product != ProductFilter.Assembly || scope.Type != null && !scope.IsWeld))
                    throw new UserInputException("Для условий по стали и категории выберите сборочную единицу и сварное соединение.");
                if (parsed.Contents.Any(row => row.Category != null) && scope?.Weld != null && !scope.IsPipe)
                    throw new UserInputException("Категории применяются к сварке трубопроводов.");
                parsed.Scope = scope;
                // Keep the grid, row conditions and original text alive until the write succeeds.
                saveTemplate?.Invoke(parsed);
                Result = parsed;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                SetLiveText(error, "Не сохранено. " + ex.Message, urgent: true);
            }
        };
        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK && error.Text.Length != 0 && e.CloseReason == CloseReason.UserClosing &&
                !ContentDialog.Ask(this, "Закрыть шаблон?", "Несохранённые изменения будут потеряны.", "Закрыть"))
                e.Cancel = true;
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
