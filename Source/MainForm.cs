using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed class MainForm : Form
{
    private static readonly Color Background = InterfaceStyle.Canvas;
    private static readonly Color Ink = InterfaceStyle.Ink;
    private static readonly Color Muted = InterfaceStyle.Muted;
    private static readonly Color Error = Color.FromArgb(157, 42, 38);

    private readonly PreferencesStore store = new PreferencesStore(PreferencesStore.DefaultPath);
    private readonly DemandFrameMonitor frameMonitor;
    private Preferences preferences = new Preferences();
    private bool preferencesAvailable = true;
    private string? preferencesError;

    private readonly TextBox author = SingleLine();
    private readonly TextBox company = SingleLine();
    private readonly CheckBox fillAuthor = Check("Разраб. · фамилия");
    private readonly CheckBox fillCompany = Check("Организация-разработчик");
    private readonly CheckBox fillRoughness = Check("Нанести обозначение");
    private readonly ComboBox parameter = List();
    private readonly ComboBox value = List(editable: true);
    private readonly ComboBox sign = List();
    private readonly CheckBox brackets = Check("Знак в скобках");
    private readonly CheckBox fillDemand = Check("Вставить технические требования");
    private readonly ComboBox template = List();
    private readonly CheckBox technicalCharacteristic = Check("На чертеже есть техническая характеристика");
    private readonly TextBox demandPreview = new TextBox
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BackColor = InterfaceStyle.Preview, ForeColor = Ink, BorderStyle = BorderStyle.None,
        AccessibleName = "Предпросмотр технических требований"
    };

    private readonly Label drawingName = new Label
    {
        AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Muted, Text = "Активный чертёж · подключение"
    };
    private readonly Label status = new Label
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        ForeColor = Muted
    };

    private readonly RoughnessPreview symbolPreview = new RoughnessPreview
    {
        Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0)
    };

    private Button editTemplate = null!;
    private Button deleteTemplate = null!;
    private Button newTemplate = null!;
    private DemandTemplate? SelectedTemplate => template.SelectedItem as DemandTemplate;

    internal MainForm()
    {
        frameMonitor = new DemandFrameMonitor(message => SetStatus(message, isError: true));
        FormClosed += (_, _) => frameMonitor.Dispose();
        Text = "Инструменты для КОМПАС‑3D";
        BackColor = Background;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 10f);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(800, 675);
        ClientSize = new Size(1000, 695);
        StartPosition = FormStartPosition.CenterScreen;

        LoadPreferences();
        var root = Grid(1, 3);
        root.Padding = new Padding(24, 16, 24, 12);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        Controls.Add(root);
        root.Controls.Add(BuildHeader(), 0, 0);

        var tabs = new TabControl
        {
            Dock = DockStyle.Fill, Margin = new Padding(0), DrawMode = TabDrawMode.OwnerDrawFixed,
            SizeMode = TabSizeMode.Fixed, ItemSize = new Size(229, 31), Appearance = TabAppearance.FlatButtons
        };
        tabs.DrawItem += (_, args) =>
        {
            using var tabColor = new SolidBrush(InterfaceStyle.Preview);
            using var lineColor = new Pen(InterfaceStyle.Accent, 2);
            args.Graphics.FillRectangle(tabColor, args.Bounds);
            args.Graphics.DrawLine(lineColor, args.Bounds.Left, args.Bounds.Bottom - 1,
                args.Bounds.Right, args.Bounds.Bottom - 1);
            TextRenderer.DrawText(args.Graphics, tabs.TabPages[args.Index].Text, tabs.Font,
                args.Bounds, Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
        var page = new TabPage("Заполнение основной надписи") { BackColor = Background, Padding = new Padding(4, 8, 4, 4) };
        page.Controls.Add(BuildDrawingPage());
        tabs.TabPages.Add(page);
        root.Controls.Add(tabs, 0, 1);
        root.Controls.Add(BuildFooter(), 0, 2);

        author.Text = preferences.Author ?? "";
        company.Text = preferences.Company ?? "";
        fillAuthor.Checked = author.TextLength > 0;
        fillCompany.Checked = company.TextLength > 0;
        BindToggle(fillAuthor, author);
        BindToggle(fillCompany, company);
        ReloadTemplates();
        WireRoughnessPreview();

        Shown += (_, _) =>
        {
            RefreshDrawing();
            if (preferencesError != null)
                ShowError(preferencesError);
        };
    }

    private Control BuildHeader()
    {
        var layout = Grid(2, 2);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        var title = Caption("Оформление чертежа", 24f, FontStyle.Bold);
        title.Dock = DockStyle.Fill;
        title.Margin = new Padding(0);
        layout.Controls.Add(title, 0, 0);
        layout.SetColumnSpan(title, 2);
        drawingName.Margin = new Padding(0);
        layout.Controls.Add(drawingName, 0, 1);
        var refresh = ActionButton("Обновить");
        refresh.Dock = DockStyle.Fill;
        refresh.Margin = new Padding(0, 0, 0, 3);
        refresh.Click += (_, _) => RefreshDrawing();
        layout.Controls.Add(refresh, 1, 1);
        return layout;
    }

    private Control BuildDrawingPage()
    {
        var items = Grid(2, 2);
        items.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        items.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        items.RowStyles.Add(new RowStyle(SizeType.Absolute, 182));
        items.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var stamp = BuildStamp();
        stamp.Margin = new Padding(0, 0, 8, 8);
        items.Controls.Add(stamp, 0, 0);
        var rough = BuildRoughness();
        rough.Margin = new Padding(0, 0, 8, 0);
        items.Controls.Add(rough, 0, 1);
        var demands = BuildDemands();
        demands.Margin = new Padding(8, 0, 0, 0);
        items.Controls.Add(demands, 1, 0);
        items.SetRowSpan(demands, 2);
        return items;
    }

    private Control BuildStamp()
    {
        var card = Card(1, 5);
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        card.Controls.Add(Caption("Основная надпись", 14f, FontStyle.Bold), 0, 0);
        card.Controls.Add(fillAuthor, 0, 1);
        author.AccessibleName = "Фамилия разработчика";
        card.Controls.Add(author, 0, 2);
        card.Controls.Add(fillCompany, 0, 3);
        company.AccessibleName = "Организация-разработчик";
        card.Controls.Add(company, 0, 4);
        return card;
    }

    private Control BuildRoughness()
    {
        var card = Card(2, 7);
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        AddFullRow(card, Caption("Общая шероховатость", 14f, FontStyle.Bold), 0);
        AddFullRow(card, fillRoughness, 1);
        card.Controls.Add(Caption("Параметр", 9f, color: Muted), 0, 2);
        card.Controls.Add(Caption("Значение, мкм", 9f, color: Muted), 1, 2);

        parameter.AccessibleName = "Параметр шероховатости";
        value.AccessibleName = "Значение шероховатости в микрометрах";
        sign.AccessibleName = "Способ образования поверхности";
        parameter.Margin = new Padding(0, 0, 8, 3);
        card.Controls.Add(parameter, 0, 3);
        card.Controls.Add(value, 1, 3);
        AddFullRow(card, sign, 4);
        AddFullRow(card, brackets, 5);
        AddFullRow(card, symbolPreview, 6);
        return card;
    }

    private Control BuildDemands()
    {
        var card = Card(1, 8);
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        card.Controls.Add(Caption("Технические требования", 14f, FontStyle.Bold), 0, 0);
        card.Controls.Add(fillDemand, 0, 1);
        card.Controls.Add(Caption("Шаблон", 9f, color: Muted), 0, 2);
        template.AccessibleName = "Шаблон технических требований";
        template.DisplayMember = nameof(DemandTemplate.Name);
        card.Controls.Add(template, 0, 3);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        newTemplate = ActionButton("Создать…");
        editTemplate = ActionButton("Изменить…");
        deleteTemplate = ActionButton("Удалить");
        actions.Controls.AddRange(new Control[] { newTemplate, editTemplate, deleteTemplate });
        card.Controls.Add(actions, 0, 4);
        card.Controls.Add(technicalCharacteristic, 0, 5);
        card.Controls.Add(Caption("Предпросмотр", 9f, color: Muted), 0, 6);
        var previewFrame = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0),
            Padding = new Padding(12), BackColor = InterfaceStyle.Preview };
        previewFrame.Controls.Add(demandPreview);
        card.Controls.Add(previewFrame, 0, 7);

        newTemplate.Click += (_, _) => EditTemplate(null);
        editTemplate.Click += (_, _) => EditTemplate(SelectedTemplate);
        deleteTemplate.Click += (_, _) => DeleteTemplate();
        template.SelectedIndexChanged += (_, _) => UpdateDemandPreview();
        template.SelectionChangeCommitted += (_, _) => fillDemand.Checked = SelectedTemplate != null;
        fillDemand.CheckedChanged += (_, _) => UpdateDemandPreview();
        technicalCharacteristic.CheckedChanged += (_, _) => UpdateDemandPreview();
        return card;
    }

    private Control BuildFooter()
    {
        var footer = Grid(2, 1);
        footer.Padding = new Padding(0, 11, 0, 4);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 194));
        footer.Controls.Add(status, 0, 0);
        var apply = ActionButton("Применить к чертежу", primary: true);
        apply.Dock = DockStyle.Fill;
        apply.Margin = new Padding(0, 2, 0, 3);
        apply.Click += (_, _) => Apply();
        footer.Controls.Add(apply, 1, 0);
        return footer;
    }

    private void WireRoughnessPreview()
    {
        parameter.Items.AddRange(Roughness.Parameters);
        sign.Items.AddRange(new object[]
        {
            "Способ обработки не задан", "Со снятием материала", "Без снятия материала"
        });
        parameter.SelectedIndexChanged += (_, _) =>
        {
            string input = value.Text;
            value.BeginUpdate();
            value.Items.Clear();
            value.Items.AddRange(Roughness.Values(parameter.Text));
            value.EndUpdate();
            value.Text = input;
            UpdateRoughnessPreview();
        };

        parameter.SelectedIndex = 0;
        sign.SelectedIndex = 0;
        value.Text = "6,3";
        BindToggle(fillRoughness, parameter, value, sign, brackets);
        sign.SelectedIndexChanged += (_, _) => UpdateRoughnessPreview();
        value.SelectedIndexChanged += (_, _) => UpdateRoughnessPreview();
        value.TextChanged += (_, _) => UpdateRoughnessPreview();
        brackets.CheckedChanged += (_, _) => UpdateRoughnessPreview();
        UpdateRoughnessPreview();
    }

    private void UpdateRoughnessPreview() =>
        symbolPreview.SetSymbol(Roughness.PreviewText(parameter.Text, value.Text),
            (RoughnessSign)sign.SelectedIndex, brackets.Checked);

    private void LoadPreferences()
    {
        try { preferences = store.Load(); }
        catch (Exception ex)
        {
            preferencesAvailable = false;
            preferencesError = "Не удалось прочитать настройки. Файл оставлен для восстановления." +
                Environment.NewLine + PreferencesStore.DefaultPath + Environment.NewLine + ex.Message;
        }
    }

    private void ReloadTemplates(DemandTemplate? selection = null)
    {
        template.Items.Clear();
        template.Items.AddRange(preferences.Templates
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        template.SelectedItem = selection;
        template.DropDownWidth = Math.Max(template.Width, preferences.Templates
            .Select(item => TextRenderer.MeasureText(item.Name, template.Font).Width + 42)
            .DefaultIfEmpty(0).Max());
        fillDemand.Checked = selection != null;
        UpdateDemandPreview();
    }

    private void UpdateDemandPreview()
    {
        DemandTemplate? selected = SelectedTemplate;
        newTemplate.Enabled = preferencesAvailable;
        editTemplate.Enabled = preferencesAvailable && selected != null;
        deleteTemplate.Enabled = editTemplate.Enabled;
        fillDemand.Enabled = selected != null;
        technicalCharacteristic.Enabled = selected != null && fillDemand.Checked;
        demandPreview.Text = selected == null
            ? (template.Items.Count > 0 ? "Выбери готовый шаблон или создай свой." :
                "Создай шаблон и добавь пункты технических требований.")
            : (technicalCharacteristic.Checked && fillDemand.Checked
                ? "Технические требования" + Environment.NewLine + Environment.NewLine : "") + selected.Preview;
    }

    private void EditTemplate(DemandTemplate? original)
    {
        using var dialog = new TemplateDialog(original, preferences.Templates);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        var next = preferences.Templates.ToList();
        if (original != null)
            next.Remove(original);
        next.Add(dialog.Result!);
        SaveTemplates(next, dialog.Result);
    }

    private void DeleteTemplate()
    {
        DemandTemplate? selected = SelectedTemplate;
        if (selected == null || MessageBox.Show(this, $"Удалить шаблон «{selected.Name}»?", "Удаление шаблона",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        SaveTemplates(preferences.Templates.Where(item => item != selected).ToList(), null);
    }

    private void SaveTemplates(List<DemandTemplate> next, DemandTemplate? selection)
    {
        var changed = new Preferences { Author = author.Text.Trim(), Company = company.Text.Trim(), Templates = next };
        try
        {
            store.Save(changed);
            preferences = changed;
            ReloadTemplates(selection);
            SetStatus("Шаблоны сохранены.");
        }
        catch (Exception ex) { ShowError("Не удалось сохранить шаблоны." + Environment.NewLine + ex.Message); }
    }

    private void RefreshDrawing()
    {
        try
        {
            using var doc = KompasDrawing.Connect();
            drawingName.Text = "Активный чертёж · " + doc.Name;
            SetStatus("Выбери данные для первого листа.");
        }
        catch (Exception ex)
        {
            drawingName.Text = "Активный чертёж · нет подключения";
            SetStatus(ex.Message, isError: true);
        }
    }

    private void Apply()
    {
        try
        {
            var options = ReadOptions();
            using var doc = KompasDrawing.Connect();
            string name = doc.Name;
            drawingName.Text = "Активный чертёж · " + name;
            if (!Confirm(name, options))
                return;

            DrawingResult result = doc.Apply(options);
            if (result.DemandFrame != null)
                frameMonitor.Watch(doc, result.DemandFrame);
            if (result.Errors.Count > 0)
                ShowResult(result);

            if (result.Completed.Count == 0)
                return;

            try
            {
                if (preferencesAvailable)
                    store.Save(new Preferences
                    {
                        Author = author.Text.Trim(), Company = company.Text.Trim(), Templates = preferences.Templates
                    });
                if (result.Errors.Count == 0)
                    SetStatus(result.Notes.Count > 0 ? string.Join(" ", result.Notes) : options.Template == null
                        ? "Изменения внесены. Сохрани чертёж в КОМПАСе."
                        : "Проверь размещение требований на первом листе и сохрани чертёж.");
            }
            catch (Exception ex)
            {
                SetStatus("Чертёж обновлён. Не удалось запомнить поля основной надписи.", isError: true);
                MessageBox.Show(this, ex.Message, "Сохранение настроек", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private DrawingOptions ReadOptions()
    {
        var options = new DrawingOptions
        {
            Author = fillAuthor.Checked ? RequiredText(author, "Укажи фамилию разработчика.") : null,
            Company = fillCompany.Checked ? RequiredText(company, "Укажи организацию-разработчика.") : null,
            Roughness = fillRoughness.Checked ? new Roughness(parameter.Text, value.Text,
                (RoughnessSign)sign.SelectedIndex, brackets.Checked) : null,
            Template = fillDemand.Checked ? SelectedTemplate : null,
            HasTechnicalCharacteristic = technicalCharacteristic.Checked
        };

        if (options.IsEmpty)
            throw new UserInputException("Отметь хотя бы один блок для заполнения.");
        return options;
    }

    private bool Confirm(string name, DrawingOptions options)
    {
        var lines = new List<string> { $"Первый лист чертежа «{name}»", "" };
        if (options.Author != null)
            lines.Add("Разраб. · " + options.Author);
        if (options.Company != null)
            lines.Add("Организация · " + options.Company);
        if (options.Roughness != null)
            lines.Add("Общая шероховатость · " + options.Roughness.Text + ", " +
                sign.Text.ToLowerInvariant() + (options.Roughness.Brackets ? ", со знаком в скобках" : ""));
        if (options.Template != null)
        {
            lines.Add($"Технические требования · {options.Template.Name}");
            lines.Add("Шаблон заменит текущие технические требования, если они есть.");
        }
        lines.Add("");
        lines.Add("Внести изменения?");
        return MessageBox.Show(this, string.Join(Environment.NewLine, lines),
            "Применение к чертежу", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void ShowResult(DrawingResult result)
    {
        var lines = new List<string>();
        if (result.Completed.Count > 0)
            lines.Add("Записано: " + string.Join(", ", result.Completed) + ".");
        if (result.Errors.Count > 0)
        {
            lines.AddRange(result.Errors);
            if (result.UndoGrouped)
                lines.Add("Проверь чертёж. Внесённые правки можно отменить в КОМПАСе командой Ctrl+Z.");
        }
        bool hasErrors = result.Errors.Count > 0;
        SetStatus(hasErrors ? "Проверь результат применения к чертежу." : "Изменения внесены.", hasErrors);
        MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, lines),
            "Результат заполнения чертежа", MessageBoxButtons.OK,
            hasErrors ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    }

    private static string RequiredText(TextBox field, string message)
    {
        string text = field.Text.Trim();
        if (text.Length == 0)
        {
            field.Focus();
            throw new UserInputException(message);
        }
        return text;
    }

    private void ShowError(string message)
    {
        SetStatus(message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0], isError: true);
        MessageBox.Show(this, message, "Инструменты для КОМПАС‑3D", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void SetStatus(string message, bool isError = false)
    {
        status.ForeColor = isError ? Error : Muted;
        status.Text = message;
    }

    private static void BindToggle(CheckBox toggle, params Control[] controls)
    {
        void Update()
        {
            foreach (Control control in controls)
                control.Enabled = toggle.Checked;
        }

        toggle.CheckedChanged += (_, _) => Update();
        Update();
    }

    private static void AddFullRow(TableLayoutPanel table, Control control, int row)
    {
        table.Controls.Add(control, 0, row);
        table.SetColumnSpan(control, table.ColumnCount);
    }

    internal static TableLayoutPanel Grid(int columns, int rows) =>
        new TableLayoutPanel { ColumnCount = columns, RowCount = rows, Dock = DockStyle.Fill, Margin = new Padding(0) };

    private static TableLayoutPanel Card(int columns, int rows)
    {
        return new DrawingCard { ColumnCount = columns, RowCount = rows,
            Dock = DockStyle.Fill, Padding = new Padding(17, 13, 17, 13) };
    }

    internal static Label Caption(string text, float size, FontStyle style = FontStyle.Regular, Color? color = null) =>
        new Label { Text = text, Font = new Font("Segoe UI", size, style), ForeColor = color ?? Ink,
            AutoSize = true, Margin = new Padding(0), TextAlign = ContentAlignment.MiddleLeft };

    private static CheckBox Check(string text) => new CheckBox
    {
        Text = text, AutoSize = true, Margin = new Padding(0), ForeColor = Ink, Anchor = AnchorStyles.Left
    };

    internal static TextBox SingleLine() => new TextBox
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 0, 3),
        ForeColor = Ink, MaxLength = 256
    };

    private static ComboBox List(bool editable = false) => new ComboBox
    {
        Dock = DockStyle.Fill, DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
        IntegralHeight = false, MaxDropDownItems = 12, Margin = new Padding(0, 0, 0, 3), ForeColor = Ink
    };

    internal static Button ActionButton(string label, bool primary = false)
    {
        return new DrawingButton(label, primary, primary ? 154 : 98);
    }
}
