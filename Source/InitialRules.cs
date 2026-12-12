using System;
using System.Linq;

namespace KompasDrawingTools;

internal static class InitialRules
{
    // These are the seed data for a new or pre-constructor catalog. Once edited,
    // the administrator's entire definition (including deletions) takes precedence.
    internal static RuleBook Create()
    {
        var book = Version7();
        CutRoughnessRules.Install(book);
        return book;
    }

    internal static RuleBook Version7()
    {
        var book = Version6();
        FastenerRules.Install(book);
        return book;
    }

    internal static RuleBook Version6()
    {
        var book = Version5();
        ConnectionRules.Install(book);
        return book;
    }

    internal static RuleBook Version5()
    {
        var book = Version4();
        WeldingStandards.Install(book);
        return book;
    }

    internal static RuleBook Version4()
    {
        var book = Build(legacyWelding: false);
        DimensionRules.Install(book);
        return book;
    }

    internal static RuleBook Legacy() => Build(legacyWelding: true);

    // The old definitions are also used to recognise untouched defaults in administrator catalogs.
    private static RuleBook Build(bool legacyWelding)
    {
        var book = new RuleBook();
        Condition Is(string field, string value = "yes") => new Condition { Field = field, Value = value };
        DemandFilter Choice(string id, string name, string section, Condition? when, params (string Key, string Label)[] values)
        {
            var filter = new DemandFilter { Id = id, Name = name, Section = section, When = when, Required = true,
                Values = values.Select(v => new FilterValue { Id = v.Key, Name = v.Label }).ToList() };
            book.Filters.Add(filter);
            return filter;
        }
        void Flag(string id, string name, string section, Condition when, bool repeat = false)
        {
            book.Filters.Add(new DemandFilter { Id = id, Name = name, Section = section, Toggle = true, Repeat = repeat,
                When = when, Values = DemandFilter.BooleanValues() });
        }
        const string main = "Изделие", weld = "Сварные соединения", thread = "Резьбовые соединения";
        Choice("product", "Вид изделия", main, null, ("assembly", ProductFilter.Assembly), ("part", ProductFilter.Part));
        Choice("part", "Тип детали", main, Is("product", "part"),
            ("sheet", ProductFilter.Sheet), ("turn", ProductFilter.Turning), ("tube", ProductFilter.Tube));
        Flag("bch", "Есть детали БЧ", main, Is("product", "assembly"));
        Flag("weld", "Сварка", weld, Is("product", "assembly"), true);
        Choice("object", "Что свариваем", weld, Is("weld"),
            ("pipe", "Трубопровод"), ("structure", "Металлоконструкцию"), ("vessel", "Ёмкость"));
        var categories = ProductFilter.Categories.Select(c => (c, c)).ToArray();
        if (legacyWelding)
            Choice("category", "Категория трубопровода", weld, Is("object", "pipe"), categories).Required = false;
        Choice("method", "Способ сварки", weld, Is("weld"), ("zn", "ЗН"), ("zp", "ЗП"));
        Choice("steel", "Материал", weld, Is("weld"), ("stainless", "Нержавеющая сталь"),
            ("carbon", "Углеродистая сталь"), ("low", "Низколегированная сталь"));
        Flag("quality", "Уровень качества В", weld, Is("weld"));
        if (legacyWelding) Flag("vik", "ВИК 100 % без категории", weld, Is("weld"));
        else
        {
            var control = Choice("inspection", "Контроль сварных соединений", weld, Is("weld"),
                ("vik", "ВИК 100 %"), ("by-category", "По категории трубопровода"));
            control.Required = false;
            control.Values.Single(v => v.Id == "by-category").When = Is("object", "pipe");
            Choice("category", "Категория трубопровода", weld, Is("inspection", "by-category"), categories);
        }
        Flag("thread", "Соединения с резьбой G", thread, Is("product", "assembly"), true);
        Choice("system", "Система", thread, Is("thread"), ("water", "Водяная"), ("other", "Другая"));

        DemandRule Add(string id, string name, string text, params Condition[] terms)
        {
            var r = new DemandRule { Id = id, Name = name, Text = text, Conditions = terms.ToList() };
            book.Rules.Add(r);
            return r;
        }
        void Append(string id, string name, string text, string slot, params Condition[] terms)
        {
            var r = Add(id, name, text, terms);
            r.Action = RuleAction.Append;
            r.Parent = "welding";
            r.Slot = slot;
        }
        DemandRule Require(string id, string slot, string message, string field)
        {
            var r = Add(id, "Проверка · " + slot, message, Is(field));
            r.Action = RuleAction.Require;
            r.Slot = slot;
            return r;
        }

        Add("reference", "Справочные размеры", "* Размеры для справок.");
        Add("part-text", "Общие требования к деталям",
            "Общие допуски по ГОСТ 30893.2-mК.\r\nЗаусенцы не допускаются, острые кромки притупить R0,5..1.", Is("product", "part"));
        Add("general", "Общие допуски сборки", "Общие допуски линейных размеров - ±1 мм, угловых размеров - ±30 ′.", Is("product", "assembly"));
        var bf = Add("bf", "Допуски сварных конструкций", "Общие допуски сварных конструкций – BF по ГОСТ Р ИСО 13920-2026.", Is("weld"));
        bf.Action = RuleAction.Append;
        bf.Parent = "general";
        Add("bch", "Детали БЧ", "Общие допуски линейных размеров деталей БЧ - ±1 мм, угловых размеров деталей БЧ - ±30 ′. " +
            "Шероховатость поверхности по контуру реза деталей БЧ – Ra 12,5.", Is("bch"));
        Add("quality", "Уровень качества", "Уровень качества сварных соединений – В по ГОСТ ISO 5817-2025.", Is("quality"));
        Add("welding", "Сварные соединения", "", Is("weld"));
        const string standard = "Стандарт сварки", process = "Способ сварки", gas = "Материалы и газ", seal = "Герметизация";
        Append("pipe", "Трубопровод", "Сварные соединения по ГОСТ 16037-80.", standard, Is("object", "pipe"));
        Append("structure", "Металлоконструкция", "Сварные соединения по ГОСТ 14771-76.", standard, Is("object", "structure"));
        if (!legacyWelding)
            Append("vessel", "Ёмкость", "Сварные соединения по ГОСТ 14771-76.", standard, Is("object", "vessel"));
        Append("zn", "Способ ЗН", "Способ сварки – ЗН.", process, Is("method", "zn"));
        Append("zp", "Способ ЗП", "Способ сварки – ЗП.", process, Is("method", "zp"));
        Append("stainless-zn", "Нержавеющая сталь · ЗН",
            "Сварочная проволока (пруток): ER 308LSi, ER 347Si, ER 309LSi, Weld T 308LSi, Weld T 347, Св-06Х19Н9Т, Св-04Х19Н19 или аналог. " +
            (legacyWelding ? "Защитный газ: Смесь газов К2 (98 % Ar + 2% CO₂)." : "Защитный газ – 100 % Ar."),
            gas, Is("steel", "stainless"), Is("method", "zn"));
        Require("need-standard", standard, "Для выбранного объекта не задан стандарт сварки.", "weld");
        Require("need-method", process, "Нет текста для выбранного способа сварки.", "weld");
        var needGas = Require("need-gas", gas, "Для этого сочетания материала и способа сварки не задан текст о проволоке и газе.", "weld");
        if (!legacyWelding)
            needGas.Conditions.AddRange(new[] { Is("steel", "stainless"), Is("method", "zn") });
        Add("other", "Неуказанные соединения", "Неуказанные сварные соединения выполнить аналогично указанным.", Is("weld"));

        var vik = Add("vik", "ВИК без категории", "Контроль 100% сварных соединений ВИК по ГОСТ Р ИСО 17637-2014.",
            legacyWelding ? Is("vik") : Is("inspection", "vik"));
        if (legacyWelding)
            foreach (var c in ProductFilter.Categories) vik.Conditions.Add(new Condition { Field = "category", Value = c, Exclude = true });
        Add("cat-i", "Контроль · I", "Контроль 100% ВИК.", Is("category", "I"));
        var inspection = Add("control", "Контроль · II–IV", "Контроль сварных соединений:",
            Is("category", "II"), Is("category", "III"), Is("category", "IV"));
        inspection.Any = true;
        foreach (var row in new (string? Category, string Text)[]
        {
            (null, "100% - ВИК."), ("II", "10% - УЗК (II категория трубопровода по ГОСТ 32569-2013)."),
            ("III", "2% - УЗК (III категория)."), ("IV", "1% - УЗК (IV категория).")
        })
        {
            // Retain the pre-v6 wording here to identify unedited catalogs.
            var r = Add("inspection-" + (row.Category ?? "common"), "Контроль · " + (row.Category ?? "ВИК"),
                row.Text);
            if (row.Category != null) r.Conditions.Add(Is("category", row.Category));
            r.Action = RuleAction.Child;
            r.Parent = inspection.Id;
        }
        Add("thread-water", "Очистка и герметизация водяной системы",
            "Резьбы перед сборкой очистить от загрязнений, окалины и влаги.\r\n" +
            "Герметизацию трубных резьбовых соединений выполнять фторопластовой лентой ФУМ-2 или аналогом. " +
            "Намотку уплотнительного материала выполнять равномерно по ходу резьбы, не менее чем на 3 витка от конца резьбы.",
            Is("thread"), Is("system", "water")).Slot = seal;
        Require("need-seal", seal, "Для этой системы не задано правило герметизации резьбы G.", "thread");
        Add("mark", "Маркировка", "Маркировать Ч.");
        book.Validate();
        return book;
    }
}
