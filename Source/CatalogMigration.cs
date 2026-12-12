using System;
using System.Collections.Generic;

namespace KompasDrawingTools;

// One deterministic upgrade path shared by reading, importing and editing a catalog.
// Only the explicit save operation in CatalogStore replaces the file on disk.
internal static class CatalogMigration
{
    internal static IReadOnlyList<string> Upgrade(CatalogData data)
    {
        var notes = new List<string>();
        if (data.Version < 7) ConnectionRules.RefreshStock(data.Templates);
        if (data.Version == 1)
        {
            notes.Add("Каталог 1 · доступны встроенные правила, шаблоны сохранены.");
            return notes;
        }

        void Step(int version, string name, Func<RuleBook, RuleBook> change)
        {
            var before = data.Builder!.Copy();
            data.Builder = change(data.Builder);
            data.Builder.Validate();
            string result = PortableFiles.Equal(before, data.Builder) ? "без изменений" : "обновлено";
            notes.Add($"{data.Version} → {version} · {name} · {result}");
            data.Version = version;
        }

        int original = data.Version;
        if (original == 2) Step(3, "Допуски и размеры", DimensionRules.Upgrade);
        if (original == 3) DimensionRules.LabelClasses(data.Builder!);
        if (data.Version == 3) Step(4, "Способы сварки", WeldingRules.Upgrade);
        if (data.Version == 4)
            Step(5, "Кромки и стандарты сварки", book =>
            {
                DimensionRules.InstallEdgeFilter(book);
                return WeldingStandards.Upgrade(book);
            });
        if (data.Version == 5) Step(6, "Контроль и резьба", ConnectionRules.Upgrade);
        if (data.Version == 6) Step(7, "Крепёж", FastenerRules.Upgrade);
        if (data.Version == 7) Step(8, "Шероховатость реза", CutRoughnessRules.Upgrade);
        if (data.Version != CatalogData.CurrentVersion)
            throw new UserInputException("Нет перехода к текущей версии каталога.");
        return notes;
    }
}
