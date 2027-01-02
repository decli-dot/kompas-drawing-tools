using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class MainForm
{
    private DrawingPreferences DrawingSetup() => new DrawingPreferences
    {
        InsertDemand = fillDemand.Checked,
        TechnicalCharacteristic = technicalCharacteristic.Checked,
        RoughnessEnabled = fillRoughness.Checked,
        Automatic = autoRough.Checked,
        Parameter = autoRough.Checked ? manualParameter : parameter.Text,
        Value = autoRough.Checked ? manualValue : value.Text,
        Sign = autoRough.Checked ? manualSign : sign.SelectedIndex,
        Brackets = brackets.Checked,
        SelectedTemplate = builderSelection == null ? SelectedTemplate?.Name ?? active.Variant : null,
        VariantFingerprint = builderSelection == null ? CurrentFilter().VariantFingerprint : null
    };

    private void RestoreDrawingOptions(DrawingPreferences? setup)
    {
        if (setup == null) return;
        autoRough.Checked = false;
        parameter.SelectedItem = setup.Parameter;
        value.Text = setup.Value;
        sign.SelectedIndex = setup.Sign;
        brackets.Checked = setup.Brackets;
        autoRough.Checked = setup.Automatic;
        fillRoughness.Checked = setup.RoughnessEnabled;
        technicalCharacteristic.Checked = setup.TechnicalCharacteristic;
        if (setup.InsertDemand.HasValue)
            fillDemand.Checked = setup.InsertDemand.Value && fillDemand.Enabled;
        ConfigureRoughness();
    }

    private void RestoreVariant()
    {
        if (preferences.LastBuilder != null) SetBuilder(preferences.LastBuilder);
        else SetFilter(preferences.LastPreset ?? new FilterPreset
        {
            Variant = preferences.Drawing?.SelectedTemplate,
            VariantFingerprint = preferences.Drawing?.VariantFingerprint
        });
        RestoreDrawingOptions(preferences.Drawing);
    }

    internal OrganizationProfile CurrentProfile() => new OrganizationProfile
    {
        Company = company.Text.Trim(), Developers = new List<string>(catalog.Developers)
    };

    private AssemblyPage ProductionPage => tabs.TabPages.OfType<AssemblyPage>().Single();

    internal TransferSettings CurrentSettings() => new TransferSettings
    {
        Templates = catalog.Templates, Rules = catalog.Rules, BuilderPresets = preferences.BuilderPresets,
        Presets = preferences.Presets, LastBuilder = builderSelection?.Copy(),
        LastPreset = builderSelection == null && active.Filter.Complete ? CurrentFilter() : null,
        Drawing = DrawingSetup()
    }.WithProduction(ProductionPage.ProductionSettings);

    private void ShowProfile()
    {
        if (!RefreshCatalog()) return;
        using var dialog = new ProfileDialog(CurrentProfile(), CurrentSettings(), catalog.Revision.Length != 0,
            SaveProfile, store.FilePath, catalogStore.FilePath);
        dialog.ShowDialog(this);
    }

    private bool SaveProfile(IWin32Window owner, OrganizationProfile profile, TransferSettings? settings)
    {
        if (!preferencesAvailable) throw new UserInputException("Файл личных настроек недоступен.");
        profile.Validate();
        settings?.Validate();
        store.EnsureCurrent(preferences);
        var latest = store.ReadCatalog(catalogStore);
        if ((latest?.Revision ?? "") != catalog.Revision)
            throw new UserInputException("Каталог изменён. Закройте окно профиля и нажмите «Обновить».");
        bool shared = latest != null;
        bool changeCatalog = shared && (!catalog.Developers.SequenceEqual(profile.Developers) ||
            settings?.ChangesCatalog(catalog) == true);
        if (settings != null)
        {
            string changes = settings.Production?.ChangesFrom(ProductionPage.ProductionSettings) ??
                "Параметры производства останутся прежними.";
            if (!ContentDialog.Ask(owner, "Заменить настройки?",
                settings.Summary + "\r\nБудут заменены параметры заполнения, наборы, шаблоны, фильтры и правила. " +
                "Программа сохранит резервную копию." + (changeCatalog ? " Изменения коснутся общего каталога." : "") +
                "\r\n\r\n" + changes, "Импортировать")) return false;
        }

        CatalogStore.Session? session = null;
        if (changeCatalog)
        {
            using var login = new PasswordDialog(false);
            if (login.ShowDialog(owner) != DialogResult.OK) return false;
            try { session = CatalogStore.Session.Open(catalogStore, login.Password); }
            finally { login.Clear(); }
        }
        string? backup = null;
        using (session)
        {
            backup = ProfileBackups.Create(store, latest, profile, settings != null, settings?.Production != null);
            CommitProfile(profile, settings, session);
        }
        if (backup != null && !ProfileBackups.Prune(store, backup))
        {
            SetStatus("Изменения сохранены. Проверьте старые копии в папке Backups.", true);
            return true;
        }
        SetStatus(backup == null ? "Профиль организации сохранён." :
            "Изменения сохранены. Резервная копия в папке " + backup);
        return true;
    }

    internal void CommitProfile(OrganizationProfile profile, TransferSettings? settings, CatalogStore.Session? session)
    {
        profile.Validate();
        bool managed = catalog.Revision.Length != 0;
        if (managed && session == null && (!catalog.Developers.SequenceEqual(profile.Developers) ||
            settings?.ChangesCatalog(catalog) == true))
            throw new UserInputException("Для изменения каталога требуется пароль администратора.");

        string? selected = author.SelectedItem as string;
        bool useAuthor = fillAuthor.Checked;
        var next = preferences.Copy();
        next.Company = profile.Company;
        next.FillCompany = profile.Company.Length != 0 &&
            (fillCompany.Checked || company.TextLength == 0 && !preferences.FillCompany.HasValue);
        if (!managed) next.Developers = new List<string>(profile.Developers);
        if (!profile.Developers.Contains(next.Author)) next.Author = "";
        if (next.RememberedDeveloper != null && !profile.Developers.Contains(next.RememberedDeveloper))
        {
            next.RememberAuthor = false;
            next.RememberedDeveloper = null;
        }
        settings?.Apply(next, managed);
        if (session == null)
        {
            EnsureCurrentCatalog();
            store.Save(next);
        }
        else store.SaveWithCatalog(next, catalogStore, catalog.Revision,
            revision => session.Import(catalog.Revision, profile.Developers, settings, revision));
        preferences = next;
        catalog = session?.Data ?? (managed ? catalog : CatalogData.FromLegacy(next));
        updateSession.SetCatalog(managed ? catalog : null);
        LoadPeople(selected);
        fillAuthor.Checked = useAuthor && author.SelectedIndex >= 0;
        loadingPeople = true;
        try { rememberAuthor.Checked = next.RememberAuthor && author.SelectedIndex >= 0; }
        finally { loadingPeople = false; }
        fillCompany.Checked = next.FillCompany.Value;
        company.Text = profile.Company;
        if (settings?.Production is { } production) ProductionPage.RestoreProduction(production);
        if (settings != null) RestoreVariant();
    }
}
