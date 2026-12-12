using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

internal static class ConnectionRules
{
    private const string Inspection = "Контроль 100% сварных соединений ВИК по ГОСТ Р ИСО 17637-2024.";
    private const string Cleaning = "Резьбы перед сборкой очистить от загрязнений, окалины и влаги.\r\n";
    private const string Seal = "Герметизацию трубных резьбовых соединений выполнять ";
    private const string Winding = " Намотку уплотнительного материала выполнять равномерно по ходу резьбы, не менее чем на 3 витка от конца резьбы.";
    private const string Water = Cleaning + Seal + "льном с уплотнительной пастой УН-25, ФУМ-лентой или анаэробным герметиком LOCTITE 577 или аналогом." + Winding;
    private const string Oil = Cleaning + Seal + "фторопластовой лентой ФУМ-2 или аналогом." + Winding;
    private const string Tightening = "Резьбовые соединения затягивать равномерно, без перекосов с моментами затяжки (при применении смазки - масло индустриальное И-20А):";
    private static readonly string[] InspectionIds = { "vik", "cat-i", "inspection-common" };
    private static Condition Is(string field, string value = "yes") => new Condition { Field = field, Value = value };

    // In older installations the settings file also contains a copy of each
    // built-in template. Only update a complete match, retaining its metadata.
    internal static void RefreshStock(IEnumerable<DemandTemplate> templates)
    {
        static string Updated(string text) => text switch
        {
            "100% - ВИК." or "Контроль 100% ВИК." or "Контроль сварных соединений 100% ВИК." => Inspection,
            _ => text.Replace("Locktite 577", "LOCTITE 577").Replace("Locktite 243", "LOCTITE 243")
        };
        foreach (var template in templates)
        {
            if (!template.Contents.Any(e => Updated(e.Text) != e.Text)) continue;
            var rows = template.Contents.Select(e => e.WithText(Updated(e.Text))).ToArray();
            if (LegacyTemplates.IsStock(new DemandTemplate { Name = template.Name, Entries = rows, Scope = template.Scope }))
                template.Entries = rows;
        }
    }

    private static void Quality(RuleBook book)
    {
        var level = book.Filters.Single(f => f.Id == "quality");
        level.Toggle = false;
        level.Name = "Уровень качества";
        level.Values = new[] { "B", "C", "D" }.Select(code => new FilterValue { Id = code, Name = code }).ToList();
        var rule = book.Rules.Single(r => r.Id == "quality");
        rule.Text = "Уровень качества сварных соединений – {{quality}} по ГОСТ ISO 5817-2025.";
        rule.Any = true;
        rule.Conditions = level.Values.Select(v => Is(level.Id, v.Id)).ToList();
    }

    private static void OilSystem(RuleBook book)
    {
        var system = book.Filters.Single(f => f.Id == "system");
        system.Values.Insert(system.Values.FindIndex(v => v.Id == "water") + 1,
            new FilterValue { Id = "oil", Name = "Нефтепродукты и агрессивные среды" });
        book.Rules.Insert(book.Rules.FindIndex(r => r.Id == "thread-water") + 1, new DemandRule
        {
            Id = "thread-oil", Name = "Очистка и герметизация для нефтепродуктов и агрессивных сред",
            Text = Oil, Conditions = { Is("thread"), Is("system", "oil") }, Slot = "Герметизация"
        });
    }

    private static void Torque(RuleBook book)
    {
        var system = book.Filters.Single(f => f.Id == "system");
        var sizes = new DemandFilter { Id = "thread-sizes", Name = "Трубная цилиндрическая резьба",
            Section = system.Section, Multiple = true, Required = true, When = Is("torque") };
        void Add(string key, string size, string moment) => sizes.Values.Add(new FilterValue
        {
            Id = key, Name = "G " + size, Output = "G " + size + " - (" + moment + ") Н*м"
        });
        Add("g1-8", "1/8", "8±1");
        Add("g1-4", "1/4", "20±1");
        Add("g3-8", "3/8", "30±1");
        Add("g1-2", "1/2", "45±5");
        Add("g3-4", "3/4", "90±10");
        Add("g1", "1", "130±15");
        Add("g1-1-4", "1 1/4", "200±20");
        Add("g1-1-2", "1 1/2", "270±25");
        Add("g2", "2", "450±40");
        book.Filters.InsertRange(book.Filters.IndexOf(system) + 1, new[]
        {
            new DemandFilter { Id = "torque", Name = "Контроль затяжки", Section = system.Section,
                When = Is("thread"), Toggle = true, Values = DemandFilter.BooleanValues() },
            sizes
        });
        int after = book.Rules.FindLastIndex(r => r.Id is "thread-water" or "thread-oil" or "need-seal");
        book.Rules.InsertRange(after + 1, new[]
        {
            new DemandRule { Id = "torque", Name = "Контроль затяжки", Text = Tightening, Conditions = { Is("torque") } },
            new DemandRule { Id = "torque-item", Name = "Моменты затяжки резьбы G", Action = RuleAction.ListItem,
                Parent = "torque", Text = "- {{thread-sizes}}" }
        });
    }

    internal static void Install(RuleBook book)
    {
        Quality(book);
        foreach (var r in book.Rules.Where(r => InspectionIds.Contains(r.Id))) r.Text = Inspection;
        book.Rules.Single(r => r.Id == "thread-water").Text = Water;
        OilSystem(book);
        Torque(book);
        book.Validate();
    }

    internal static RuleBook Upgrade(RuleBook previous)
    {
        var old = InitialRules.Version5();
        var next = previous.Copy();
        // Migrate independent sections separately. An administrator may have
        // renamed a field, added a rule that depends on the old checkbox, etc.
        void TryChange(Action<RuleBook> change)
        {
            var candidate = next.Copy();
            change(candidate);
            try { candidate.Validate(); next = candidate; }
            catch (UserInputException) { /* Keep the existing section. */ }
        }
        foreach (var rule in next.Rules.Where(r => InspectionIds.Contains(r.Id)))
            if (rule.Text == old.Rules.Single(r => r.Id == rule.Id).Text) rule.Text = Inspection;
        var quality = next.Filters.Find(f => f.Id == "quality");
        if (quality?.Toggle == true && !quality.Required && !quality.Repeat && quality.Name == "Уровень качества В" &&
            next.Rules.Find(r => r.Id == "quality")?.SameDefinition(old.Rules.Single(r => r.Id == "quality")) == true)
            TryChange(Quality);
        var water = next.Rules.Find(r => r.Id == "thread-water");
        if (water?.Text == Oil) water.Text = Water;
        var system = next.Filters.Find(f => f.Id == "system");
        if (system?.When?.Field == "thread" && system.When.Value == "yes" && !system.Toggle && !system.Numeric &&
            !system.Multiple && system.Values.Any(v => v.Id == "water") && water != null)
        {
            if (system.Values.All(v => v.Id != "oil")) TryChange(OilSystem);
            TryChange(Torque);
        }
        return next;
    }
}
