using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class FilterDialog : Form
{
    private readonly string[] labels = { "Изделие", "Тип", "Сварка", "Материал", "Категория" };
    private readonly ComboBox[] choices = new ComboBox[5];
    private readonly Control[] captions = new Control[5], inputs = new Control[5];
    private readonly TableLayoutPanel layout;
    private readonly TableLayoutPanel fields = Grid(2, 5);
    private readonly ComboBox saved = Choice();
    private readonly bool editingScope;
    private bool loading;
    private readonly CommandButton chooseParts = new CommandButton("Состав сборки…");
    private List<CatalogComponent>? components;
    private FilterPreset current;
    internal FilterPreset Result { get; private set; }

    internal FilterDialog(FilterPreset initial, bool editingScope, IReadOnlyList<FilterPreset>? presets = null,
        Action<FilterPreset, bool>? persist = null, IReadOnlyList<DemandTemplate>? catalog = null)
    {
        this.editingScope = editingScope;
        current = Result = initial;
        components = initial.Components;
        Configure(this, editingScope ? "Применимость шаблона" : "Подбор технических требований", new Size(610, 415), new Size(475, 400));
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        var root = Grid(1, 5);
        layout = root;
        root.Padding = new Padding(20, 12, 20, 6);
        Rows(root, 42, editingScope ? 1 : 36, 0, editingScope ? 1 : 38, 48);
        Controls.Add(root);
        root.Controls.Add(Caption(editingScope ? "Для каких изделий подходит шаблон" : "Фильтры изделия", Section), 0, 0);
        if (!editingScope) root.Controls.Add(new InputField(saved, "Сохранённые наборы фильтров", "Сохранённые фильтры"), 0, 1);
        fields.Padding = new Padding(0, 10, 0, 0);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(fields, 0, 2);
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            fields.Controls.Add(captions[i] = Caption(labels[i], Body), 0, i);
            var combo = choices[i] = Choice();
            var input = new InputField(combo, labels[i]) { Margin = new Padding(0, 2, 0, 2) };
            fields.Controls.Add(inputs[i] = input, 1, i);
            combo.SelectedIndexChanged += (_, _) =>
            {
                if (loading) return;
                var filter = Read();
                if (index == 0) filter.Type = null;
                if (index <= 1) filter.Weld = null;
                if (index <= 2) { filter.Steel = null; filter.Category = null; }
                Display(filter);
            };
        }
        if (!editingScope && catalog != null)
        {
            fields.RowCount = 6; fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            chooseParts.Anchor = AnchorStyles.Left;
            fields.Controls.Add(chooseParts, 1, 5);
            chooseParts.Click += (_, _) =>
            {
                using var dialog = new ComponentDialog(catalog, components);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                components = dialog.Result; Display(Read());
            };
        }
        var list = presets?.ToList() ?? new List<FilterPreset>();
        var status = Caption("", Small, Muted);
        void ReloadPresets()
        {
            saved.Items.Clear();
            saved.Items.AddRange(list.ToArray());
        }
        ReloadPresets();
        saved.SelectionChangeCommitted += (_, _) =>
        {
            if (saved.SelectedItem is FilterPreset preset) { current = preset; components = preset.Components; Display(preset.Filter); }
        };
        if (!editingScope && persist != null)
        {
            var favorites = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var remember = CommandButton.Remember("Запомнить и выбрать");
            var forget = CommandButton.DeletePreset();
            forget.Enabled = false;
            saved.SelectedIndexChanged += (_, _) => forget.Enabled = saved.SelectedItem is FilterPreset;
            favorites.Controls.AddRange(new Control[] { remember, forget });
            root.Controls.Add(favorites, 0, 3);
            remember.Click += (_, _) =>
            {
                var preset = GetPreset();
                if (!preset.Filter.Complete) { ContentDialog.Warn(this, "Запомнить фильтры", "Завершите выбор типа изделия и его параметров."); return; }
                try
                {
                    persist(preset, true);
                    list.RemoveAll(p => p.Label == preset.Label);
                    list.Add(preset);
                    ReloadPresets(); saved.SelectedItem = current = preset;
                    Result = preset; DialogResult = DialogResult.OK;
                }
                catch (Exception ex) { ContentDialog.Fail(this, "Сохранение фильтров", ex); }
            };
            forget.Click += (_, _) =>
            {
                if (!(saved.SelectedItem is FilterPreset preset)) return;
                if (!ContentDialog.Ask(this,"Удалить набор?",
                    "Набор исчезнет из сохранённых фильтров. Шаблоны останутся в каталоге.","Удалить набор",
                    new DialogSubject(preset.Label,"Набор фильтров",Symbol.Bookmark))) return;
                try
                {
                    persist(preset, false);
                    list.Remove(preset);
                    ReloadPresets();
                    forget.Enabled = false;
                    SetLiveText(status, "Набор удалён. Можно запомнить заново.");
                }
                catch (Exception ex) { ContentDialog.Fail(this, "Сохранение фильтров", ex); }
            };
        }
        var actions = AdminWindows.Actions(out var accept, out var cancel, editingScope ? "Готово" : "Подобрать");
        if (!editingScope)
        {
            cancel.Text = "Закрыть";
            cancel.Size = cancel.GetPreferredSize(Size.Empty);
        }
        ((TableLayoutPanel)actions).Controls.Add(status, 0, 0);
        root.Controls.Add(actions, 0, 4);
        AcceptButton = accept; CancelButton = cancel;
        accept.Click += (_, _) =>
        {
            var preset = GetPreset();
            if (!editingScope && preset.Filter.Product != null && !preset.Filter.Complete)
            { ContentDialog.Warn(this, "Подбор требований", "Выберите значение в каждом открытом фильтре."); return; }
            Result = preset; DialogResult = DialogResult.OK;
        };
        DpiChanged += (_, _) => BeginInvoke(new Action(() =>
        {
            if (!IsDisposed) FitVisibleFields();
        }));
        Load += (_, _) =>
        {
            Display(initial.Filter);
            saved.SelectedItem = list.Find(p => p.Label == initial.Label);
        };
    }

    private FilterPreset GetPreset()
    {
        var filter = Read();
        bool same = current.Filter.Title == filter.Title;
        return new FilterPreset
        {
            Filter = filter, Components = filter.Type == ProductFilter.Combined ? components : null,
            Variant = same || current.Filter.Includes(filter) ? current.Variant : null,
            VariantFingerprint = same ? current.VariantFingerprint : null,
            InsertDemand = same ? current.InsertDemand : null
        };
    }

    private ProductFilter Read()
    {
        string? Get(int i) => choices[i].SelectedIndex > 0 ? (string?)choices[i].SelectedItem : null;
        return new ProductFilter { Product = Get(0), Type = Get(1), Weld = Get(2), Steel = Get(3), Category = Get(4) };
    }

    private void Display(ProductFilter filter)
    {
        loading = true;
        try
        {
            Fill(0, ProductFilter.Products, filter.Product, true);
            Fill(1, filter.Types, filter.Type, filter.Product != null);
            Fill(2, ProductFilter.Welds, filter.Weld, filter.IsWeld);
            Fill(3, ProductFilter.SelectableSteels, filter.Steel, filter.IsWeld && filter.Weld != null);
            Fill(4, ProductFilter.Categories, filter.Category, filter.IsPipe);
            if (fields.RowCount == 6)
            {
                bool combined = filter.Type == ProductFilter.Combined;
                fields.RowStyles[5].Height = combined ? this.Dp(42) : 0;
                chooseParts.Visible = combined;
                chooseParts.Text = components?.Count > 0 ? "Состав сборки (" + components.Count + ")…" : "Выбрать состав сборки…";
                chooseParts.Size = chooseParts.GetPreferredSize(Size.Empty);
            }
        }
        finally { loading = false; }
        FitVisibleFields();
    }

    private void FitVisibleFields()
    {
        if (!IsHandleCreated) return;
        int fixedRows = layout.RowStyles.Cast<RowStyle>().Where(row => row.SizeType == SizeType.Absolute)
            .Sum(row => (int)Math.Ceiling(row.Height));
        int inputsHeight = fields.RowStyles.Cast<RowStyle>().Sum(row => (int)Math.Ceiling(row.Height));
        int height = Height - ClientSize.Height + layout.Padding.Vertical + fixedRows +
            fields.Padding.Vertical + inputsHeight + this.Dp(5);
        var screen = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(MinimumSize.Width, Math.Min(screen.Height, Math.Max(this.Dp(400), height)));
    }

    private void Fill(int index, string[] options, string? selected, bool shown)
    {
        var combo = choices[index];
        combo.BeginUpdate();
        combo.Items.Clear();
        combo.Items.Add(index == 0 ? (editingScope ? "Без классификации" : "Все шаблоны") : editingScope ? "Любой вариант" : "Выберите…");
        if (shown) combo.Items.AddRange(options);
        combo.SelectedIndex = shown && selected != null && combo.Items.Contains(selected) ? combo.Items.IndexOf(selected) : 0;
        combo.EndUpdate();
        fields.RowStyles[index].Height = shown ? this.Dp(36) : 0;
        captions[index].Visible = shown;
        inputs[index].Visible = shown;
    }
}
