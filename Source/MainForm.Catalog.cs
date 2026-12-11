using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class MainForm
{
    private CatalogData catalog = new CatalogData();
    private FilterPreset active = new FilterPreset();
    private readonly Label filterSummary = Caption("Все шаблоны", Small, Muted);
    private readonly CommandButton rememberFilters = new CommandButton("Запомнить набор", style: CommandStyle.Quiet);
    private readonly CommandButton signatures = new CommandButton("Подписи…");
    private readonly OptionCheck autoRough = new OptionCheck("Общая шероховатость на основе типа изделия", toggle: true);
    private readonly CommandButton updates = new CommandButton("Проверить обновления", style: CommandStyle.Quiet);
    private readonly CancellationTokenSource updateLifetime = new CancellationTokenSource();
    private Task<ReleaseUpdates.Release>? checking;
    private string? checkingSource;
    private string?[] signers = new string?[4];
    private string manualParameter = "Ra", manualValue = "6,3";
    private int manualSign;
    private bool loadingPeople;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.Shift | Keys.A)) return base.ProcessCmdKey(ref msg, keyData);
        AdminWindows.Open(this, catalogStore, () => CatalogData.FromLegacy(preferences), false);
        RefreshCatalog();
        return true;
    }

    private void LoadCatalog()
    {
        try { catalog = catalogStore.Read() ?? CatalogData.FromLegacy(preferences); }
        catch (Exception ex)
        {
            catalog = new CatalogData();
            preferencesError = "Не удалось открыть каталог ТТ." + Environment.NewLine + ex.Message;
        }
        LoadPeople(preferences.RememberAuthor ? preferences.RememberedDeveloper : null);
    }

    private void LoadPeople(string? selected)
    {
        loadingPeople = true;
        try
        {
            bool hasPeople = catalog.Developers.Count > 0;
            author.Enabled = fillAuthor.Enabled = rememberAuthor.Enabled = signatures.Enabled = hasPeople;
            if (!hasPeople) { fillAuthor.Checked = false; rememberAuthor.Checked = false; }
            author.Items.Clear();
            author.Items.AddRange(catalog.Developers.ToArray());
            if (selected != null) author.SelectedItem = selected;
            for (int i = 0; i < signers.Length; i++)
                if (signers[i] != null && !catalog.Developers.Contains(signers[i]!)) signers[i] = null;
            ShowSignerCount();
        }
        finally { loadingPeople = false; }
    }

    private void RefreshCatalog()
    {
        try
        {
            var latest = catalogStore.Read();
            if ((latest?.Revision ?? "") == catalog.Revision) return;
            var selected = author.SelectedItem as string;
            string? variant = SelectedTemplate?.Name;
            bool insert = fillDemand.Checked;
            catalog = latest ?? CatalogData.FromLegacy(preferences);
            LoadPeople(selected);
            if (author.SelectedIndex < 0) fillAuthor.Checked = false;
            SetFilter(new FilterPreset { Filter = active.Filter, Components = active.Components, Variant = variant });
            if (!insert) fillDemand.Checked = false;
        }
        catch (Exception ex) { ShowError("Не удалось обновить каталог ТТ." + Environment.NewLine + ex.Message); }
    }

    private void ShowSignerCount()
    {
        int count = signers.Count(s => s != null);
        signatures.Text = count == 0 ? "Подписи…" : "Подписи (" + count + ")…";
        signatures.Size = signatures.GetPreferredSize(Size.Empty);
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
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private bool NeedsConditions(DemandTemplate selected) => !active.Filter.Complete &&
        selected.Contents.Any(e => e.Steel != null || e.Category != null);

    private void CommitTemplateChoice()
    {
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
        var initial = new FilterPreset { Filter = active.Filter.Product == null && SelectedTemplate?.Scope?.IsWeld == true ?
            SelectedTemplate.Scope : active.Filter, Variant = SelectedTemplate?.Name, Components = active.Components };
        using var dialog = new FilterDialog(initial, false, preferences.Presets, PersistPreset, catalog.Templates);
        if (dialog.ShowDialog(this) == DialogResult.OK) SetFilter(dialog.Result);
    }

    private void PersistPreset(FilterPreset preset, bool add)
    {
        SavePreferences(p =>
        {
            p.Presets = p.Presets.Where(i => i.Label != preset.Label).ToList();
            if (add) { p.Presets.Add(preset); p.LastPreset = preset; }
            else if (p.LastPreset?.Label == preset.Label) p.LastPreset = null;
        });
    }

    private void RememberFilters()
    {
        try
        {
            PersistPreset(new FilterPreset { Filter = active.Filter, Components = active.Components, Variant = SelectedTemplate?.Name }, true);
            SetStatus("Фильтры и вариант шаблона сохранены.");
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void SetFilter(FilterPreset preset)
    {
        active = preset;
        var filter = preset.Filter;
        filterSummary.Text = filter.Product == null ? "Все шаблоны" : filter.Title;
        var list = catalog.Templates.Where(t => filter.Product == null || t.Scope?.Includes(filter) == true)
            .Select(t => DemandSelection.Build(t, filter)).OfType<DemandTemplate>()
            .OrderByDescending(t => t.Scope?.Type != null)
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var composite = CompositeSelection.Build(preset, catalog.Templates);
        if (composite != null) list.Insert(0, composite);
        var exact = list.Where(t => t.Scope?.Type == filter.Type).ToArray();
        DemandTemplate? defaultVariant = null;
        if (filter.Product != null && exact.Length > 0 && exact.All(t => t.Preview == exact[0].Preview))
        {
            defaultVariant = exact[0];
            if (filter.Product == ProductFilter.Part && exact.Length > 1)
            {
                defaultVariant = new DemandTemplate { Name = filter.Type + " деталь", Scope = filter, Entries = exact[0].Contents };
                list.Insert(0, defaultVariant);
            }
        }
        template.BeginUpdate();
        try
        {
            template.Items.Clear(); template.Items.AddRange(list.ToArray());
            var selected = list.Find(t => t.Name == preset.Variant) ?? composite ?? defaultVariant;
            template.SelectedItem = selected;
            template.DropDownWidth = Math.Max(template.Width, list.Select(t =>
                TextRenderer.MeasureText(t.Name, template.Font).Width + this.Dp(38)).DefaultIfEmpty(0).Max());
            fillDemand.Checked = selected != null;
        }
        finally { template.EndUpdate(); }
        UpdateDemandPreview();
        ConfigureRoughness();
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
            new Roughness("Ra", ra, RoughnessSign.WithRemoval, brackets.Checked) : null;
        return new Roughness(parameter.Text, value.Text, (RoughnessSign)sign.SelectedIndex, brackets.Checked);
    }

    private async Task CheckUpdates(bool manual)
    {
        string? folder = catalog.UpdateFolder;
        if (checking == null || checkingSource != folder)
        {
            checkingSource = folder;
            checking = ReleaseUpdates.CheckAsync(folder, updateLifetime.Token);
        }
        var task = checking;
        if (manual) updates.Enabled = false;
        try
        {
            var release = await task;
            if (IsDisposed || Disposing || catalog.UpdateFolder != folder) return;
            bool newer = release.NewerThan(ReleaseUpdates.Installed);
            updates.Text = newer ? "Доступна " + release.Tag : "Проверить обновления";
            updates.Size = updates.GetPreferredSize(Size.Empty);
            if (!manual) return;
            string installed = ReleaseUpdates.Installed.ToString(3);
            string source = release.Folder == null ? "на GitHub" : "в папке обновлений";
            if (newer)
            {
                if (ContentDialog.Ask(this, "Доступно обновление", "Установлена версия " + installed +
                    ". Доступна " + release.Tag + " " + source + ".", release.Folder == null ? "Скачать EXE" : "Открыть папку"))
                {
                    if (release.Folder != null)
                        Process.Start(new ProcessStartInfo(release.Folder) { UseShellExecute = true });
                    else
                    {
                        using var dialog = new SaveFileDialog
                        {
                            Title = "Сохранить обновление", Filter = "Программа (*.exe)|*.exe", DefaultExt = "exe",
                            FileName = "KompasDrawingTools-" + release.Version.ToString(3) + ".exe"
                        };
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        await ReleaseUpdates.DownloadAsync(release, dialog.FileName, updateLifetime.Token);
                        if (!IsDisposed && !Disposing)
                            ContentDialog.Inform(this, "Обновление сохранено", "Закройте текущую программу и запустите файл" +
                                Environment.NewLine + dialog.FileName);
                    }
                }
            }
            else ContentDialog.Inform(this, "Обновления", "Установлена версия " + installed +
                ". Последняя версия " + source + " — " + release.Tag + ". Более новой версии нет.");
        }
        catch (Exception ex)
        {
            if (manual && !IsDisposed && !Disposing)
                ContentDialog.Inform(this, "Проверка обновлений", "Не удалось проверить источник обновлений." +
                    Environment.NewLine + (ex is OperationCanceledException ? "Истекло время ожидания." : ex.Message));
        }
        finally
        {
            if (ReferenceEquals(checking, task)) checking = null;
            if (manual && !IsDisposed && !Disposing) updates.Enabled = true;
        }
    }
}
