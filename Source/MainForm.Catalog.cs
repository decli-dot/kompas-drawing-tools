using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class MainForm
{
    private CatalogData catalog = new CatalogData();
    private FilterPreset active = new FilterPreset();
    private BuilderPreset? builderSelection;
    private readonly CommandButton templateFilters = new("Шаблоны…", style: CommandStyle.Quiet)
        { Icon = Symbol.Layers, IconColor = Blue, CompactGlyph = "", AccessibleName = "Шаблоны технических требований" };
    private readonly Label filterSummary = Caption("Все шаблоны", Small, Muted);
    private readonly CommandButton rememberFilters = new("Запомнить", style: CommandStyle.Quiet)
        { Icon = Symbol.Bookmark, IconColor = Blue, CompactGlyph = "", AccessibleName = "Запомнить фильтры" };
    private readonly SignatureFields signatures=new();
    private readonly OptionCheck autoRough = new OptionCheck("Общая шероховатость на основе типа изделия", toggle: true);
    private string manualParameter = "Ra", manualValue = "6,3";
    private int manualSign;
    private bool loadingPeople;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F1) { ShowAbout(); return true; }
        if (keyData == Keys.Escape && notice.View.Visible) { DismissNotice(); return true; }
        if (keyData == (Keys.Control | Keys.I) && tabs.SelectedTab == drawingPage && shownDrawing != null)
        {
            ShowDrawingInfo();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Shift | Keys.D))
        {
            if (tabs.SelectedTab is AssemblyPage assembly) assembly.ShowStatus();
            else if (tabs.SelectedTab is AssemblyPackagePage package) package.ShowStatus();
            else ShowDiagnostics();
            return true;
        }
        if (keyData != (Keys.Control | Keys.Shift | Keys.A)) return base.ProcessCmdKey(ref msg, keyData);
        AdminWindows.Open(this, catalogStore, () => CatalogData.FromLegacy(preferences), false);
        RefreshCatalog();
        return true;
    }

    private void LoadCatalog()
    {
        try
        {
            var latest = store.ReadCatalog(catalogStore);
            updateSession.SetCatalog(latest);
            catalog = latest ?? CatalogData.FromLegacy(preferences);
        }
        catch (Exception ex)
        {
            updateSession.SourceUnavailable();
            catalog = new CatalogData();
            preferencesError=("Не удалось открыть каталог ТТ",
                "Проверьте расположение каталога и доступ к файлу.",catalogStore.FilePath,ex.Message);
        }
        LoadPeople(preferences.RememberAuthor ? preferences.RememberedDeveloper : null);
    }

    private void LoadPeople(string? selected)
    {
        loadingPeople = true;
        try
        {
            bool hasPeople = catalog.Developers.Count > 0;
            authorHint.Visible = !hasPeople;
            authorField.Visible = hasPeople;
            rememberAuthor.Visible = hasPeople;
            author.Enabled = fillAuthor.Enabled = rememberAuthor.Enabled = hasPeople;
            if (!hasPeople) { fillAuthor.Checked = false; rememberAuthor.Checked = false; }
            author.Items.Clear();
            author.Items.AddRange(catalog.Developers.ToArray());
            if (selected != null) author.SelectedItem = selected;
            signatures.Bind(catalog.Developers,authorField);
        }
        finally { loadingPeople = false; }
    }

    private void EnsureCurrentCatalog()
    {
        if (!preferencesAvailable) throw new UserInputException("Проверьте файл личных настроек и перезапустите программу.");
        store.EnsureCurrent(preferences);
        if ((store.ReadCatalog(catalogStore)?.Revision ?? "") == catalog.Revision) return;
        RefreshCatalog();
        throw new UserInputException("Каталог изменён. Проверьте подписи, условия и текст перед применением.");
    }

    private bool RefreshCatalog()
    {
        try
        {
            var latest = store.ReadCatalog(catalogStore);
            updateSession.SetCatalog(latest);
            if ((latest?.Revision ?? "") == catalog.Revision) return true;
            var selected = author.SelectedItem as string;
            var current = CurrentFilter();
            bool insert = fillDemand.Checked;
            catalog = latest ?? CatalogData.FromLegacy(preferences);
            LoadPeople(selected);
            if (author.SelectedIndex < 0) fillAuthor.Checked = false;
            if (builderSelection != null) SetBuilder(builderSelection);
            else SetFilter(current);
            if (!insert) fillDemand.Checked = false;
            return true;
        }
        catch (Exception ex)
        {
            updateSession.SourceUnavailable();
            const string title="Не удалось обновить каталог ТТ";
            SetStatus(title,true);
            ContentDialog.Fail(this,title,"Проверьте расположение каталога и доступ к файлу.",
                ex.Message,DialogSubject.File(catalogStore.FilePath));
            return false;
        }
    }

    private void SavePreferences(Action<Preferences> change)
    {
        if (!preferencesAvailable) throw new UserInputException("Файл личных настроек недоступен.");
        var next = preferences.Copy();
        change(next);
        store.Save(next);
        preferences = next;
    }

    private void SaveIdentity()
    {
        if (loadingPeople) return;
        string? person = author.SelectedItem as string;
        if (rememberAuthor.Checked && person == null)
        {
            loadingPeople = true; rememberAuthor.Checked = false; loadingPeople = false;
            SetStatus("Сначала выберите фамилию.", true);
            return;
        }
        try
        {
            SavePreferences(p => { p.RememberAuthor = rememberAuthor.Checked; p.RememberedDeveloper = p.RememberAuthor ? person : null; });
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private bool NeedsConditions(DemandTemplate selected) => !active.Filter.Complete &&
        selected.Contents.Any(e => e.Steel != null || e.Category != null);

    private void CommitTemplateChoice()
    {
        if (template.SelectedItem is ReadyVariant choice && choice.Preset != null)
        {
            SetBuilder(choice.Preset);
            if (SelectedTemplate != null && preferences.BuilderPresets.Any(p => SameName(p.Name, choice.Preset.Name)))
            {
                try { SavePreferences(p => { p.LastBuilder = builderSelection!.Copy(); p.LastPreset = null; p.EnableInsertion(); }); }
                catch (Exception ex) { ShowError(ex); }
            }
            return;
        }
        if (builderSelection != null && SelectedTemplate != null)
            SetFilter(new FilterPreset { Variant = SelectedTemplate.Name });
        var selected = SelectedTemplate;
        if (selected == null) { fillDemand.Checked = false; return; }
        var scope = selected.Scope;
        if (active.Filter.Product == null && scope != null)
        {
            if (scope.Complete)
            {
                BeginInvoke((Action)(() => { if (ReferenceEquals(SelectedTemplate, selected))
                    SetFilter(new FilterPreset { Filter = scope, Variant = selected.Name }); }));
                return;
            }
            if (NeedsConditions(selected))
            {
                fillDemand.Checked = false;
                BeginInvoke((Action)(() => { if (ReferenceEquals(SelectedTemplate, selected)) ChooseFilter(); }));
                return;
            }
        }
        fillDemand.Checked = true;
    }

    private void ChooseFilter()
    {
        var initial = builderSelection != null ? new FilterPreset() : CurrentFilter();
        if (builderSelection == null && active.Filter.Product == null && SelectedTemplate?.Scope?.IsWeld == true)
            initial.Filter = SelectedTemplate.Scope;
        using var dialog = new FilterDialog(initial, false, preferences.Presets, PersistPreset, catalog.Templates);
        if (dialog.ShowDialog(this) == DialogResult.OK) SetFilter(dialog.Result);
    }

    private FilterPreset CurrentFilter() => new FilterPreset
    {
        Filter = active.Filter, Components = active.Components,
        Variant = SelectedTemplate?.Name ?? active.Variant,
        VariantFingerprint = SelectedTemplate is { } chosen ? ReadyVariant.Fingerprint(chosen) : active.VariantFingerprint,
        InsertDemand = fillDemand.Checked
    };

    private void PersistPreset(FilterPreset preset, bool add)
    {
        if (add)
        {
            preset.InsertDemand = fillDemand.Checked;
            var selected = ReadyVariant.Select(catalog, preset).Selected;
            if (selected != null)
            {
                preset.Variant = selected.Name;
                preset.VariantFingerprint = ReadyVariant.Fingerprint(selected);
            }
        }
        SavePreferences(p =>
        {
            p.Presets = p.Presets.Where(i => i.Label != preset.Label).ToList();
            if (add)
            {
                p.Presets.Add(preset);
                p.LastPreset = preset;
                p.LastBuilder = null;
                if (p.Drawing != null)
                {
                    p.Drawing = p.Drawing.Copy();
                    p.Drawing.InsertDemand = preset.InsertDemand;
                }
            }
            else if (p.LastPreset?.Label == preset.Label) p.LastPreset = null;
        });
    }

    private void RememberFilters()
    {
        try
        {
            PersistPreset(CurrentFilter(), true);
            SetStatus(fillDemand.Checked ? "Фильтры и готовый вариант сохранены." :
                "Фильтры и вариант сохранены. Вставка ТТ выключена.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ChooseBuilder()
    {
        if (!RefreshCatalog()) return;
        using var dialog = new BuilderDialog(catalog.Rules, builderSelection, preferences.BuilderPresets,
            preferencesAvailable ? PersistBuilder : null);
        if (dialog.ShowDialog(this) == DialogResult.OK) SetBuilder(dialog.Result);
    }

    internal void PersistBuilder(BuilderPreset preset, bool add)
    {
        SavePreferences(p =>
        {
            bool Same(BuilderPreset item) => SameName(item.Name, preset.Name);
            p.BuilderPresets = p.BuilderPresets.Where(i => !Same(i)).ToList();
            if (add)
            {
                p.BuilderPresets.Add(preset.Copy());
                p.LastBuilder = preset.Copy();
                p.EnableInsertion();
                p.LastPreset = null;
            }
            else if (p.LastBuilder != null && Same(p.LastBuilder)) p.LastBuilder = null;
        });
        // Saving and forgetting take effect even if the dialog is later closed with Cancel.
        if (add) { SetBuilder(preset); return; }
        bool insert = fillDemand.Checked;
        if (builderSelection != null)
        {
            if (SameName(builderSelection.Name, preset.Name)) SetFilter(new FilterPreset());
            else SetBuilder(builderSelection);
        }
        else SetFilter(CurrentFilter());
        if (!insert) fillDemand.Checked = false;
    }

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

    private void ShowReadyVariants(IEnumerable<DemandTemplate> templates, DemandTemplate? selected)
    {
        var (items, current) = ReadyVariant.Combine(preferences.BuilderPresets, builderSelection, templates, selected);
        template.BeginUpdate();
        try
        {
            template.Items.Clear();
            template.Items.AddRange(items.ToArray());
            template.Enabled = items.Count > 0;
            template.SelectedItem = current;
            // Measuring every row individually blocks the UI for large personal catalogs.
            int width = items.Count > 100 ? this.Dp(780) : items.Select(t =>
                TextRenderer.MeasureText(t.Name, template.Font).Width + this.Dp(38)).DefaultIfEmpty(0).Max();
            template.DropDownWidth = Math.Max(template.Width, Math.Min(width, Screen.FromControl(this).WorkingArea.Width));
            fillDemand.Checked = selected != null && !NeedsConditions(selected) && active.InsertDemand != false;
        }
        finally { template.EndUpdate(); }
        UpdateDemandPreview();
        ConfigureRoughness();
    }

    private void SetBuilder(BuilderPreset preset)
    {
        preset = preset.ForCatalog(catalog.Rules);
        builderSelection = preset.Copy();
        var generated = DemandGenerator.Generate(catalog.Rules, preset);
        bool ready = generated.Ready && !DemandGenerator.HasMissingValues(preset, generated);
        active = new FilterPreset { Filter = ready ? generated.Active.Product() : new ProductFilter() };
        filterSummary.Text = ready ? (active.Filter.Title.Length == 0 ? "Конструктор ТТ" : active.Filter.Title) : "Проверьте набор условий";
        ShowReadyVariants(catalog.Templates.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            ready ? generated.Template : null);
    }

    private void SetFilter(FilterPreset preset)
    {
        builderSelection = null;
        active = preset;
        var filter = preset.Filter;
        filterSummary.Text = filter.Product == null ? "Сохранённые наборы и шаблоны" : filter.Title;
        var (templates, selected) = ReadyVariant.Select(catalog, preset);
        ShowReadyVariants(templates, selected);
    }

    private void ToggleAutomaticRoughness()
    {
        if (autoRough.Checked)
        {
            manualParameter = parameter.Text; manualValue = value.Text; manualSign = sign.SelectedIndex;
            fillRoughness.Checked = true;
        }
        else
        {
            parameter.SelectedItem = manualParameter; value.Text = manualValue; sign.SelectedIndex = manualSign;
        }
        ConfigureRoughness();
    }

    private void ConfigureRoughness()
    {
        bool automatic = autoRough.Checked;
        if (automatic)
        {
            parameter.SelectedItem = "Ra"; value.Text = active.Filter.AutoRa ?? "";
            sign.SelectedIndex = (int)RoughnessSign.WithRemoval;
        }
        parameter.Enabled = value.Enabled = sign.Enabled = fillRoughness.Checked && !automatic;
        brackets.Enabled = fillRoughness.Checked && (!automatic || active.Filter.AutoRa != null);
        UpdateRoughnessPreview();
    }

    private Roughness? ReadRoughness()
    {
        if (!fillRoughness.Checked) return null;
        if (autoRough.Checked) return active.Filter.AutoRa is string ra ?
            new Roughness("Ra", ra, RoughnessSign.WithRemoval, brackets.Checked) :
            throw new UserInputException(AutomaticHint);
        return new Roughness(parameter.Text, value.Text, (RoughnessSign)sign.SelectedIndex, brackets.Checked);
    }
}
