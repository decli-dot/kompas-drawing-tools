namespace KompasDrawingTools;

internal static class FastenerRules
{
    private const string Section = "Крепежные соединения";
    private const string Lubrication = "Смазка крепежных изделий";
    private const string Graphite = "пастой графитной ПГС-2 или аналог.";
    private const string Litol = "ЛИТОЛ-24 ГОСТ 21150-87 или аналог.";

    private static Condition Is(string field, string value = "yes") => new Condition { Field = field, Value = value };
    private static DemandFilter Toggle(string id, string name) => new DemandFilter
    {
        Id = id, Name = name, Section = Section, Toggle = true, Values = DemandFilter.BooleanValues(),
        When = id == "fasteners" ? Is("product", "assembly") : Is("fasteners")
    };

    private static FilterValue Size(int diameter, string moment) => new FilterValue
    {
        Id = "m" + diameter, Name = "M" + diameter, Output = "М" + diameter + " - (" + moment + ") Н*м"
    };

    private static string Clean(string lubricant, string material = "") =>
        "Поверхность " + material + "крепежных изделий перед сборкой очистить и смазать " + lubricant;

    private static DemandRule Preparation(string id, string title, bool stainless, bool highStrength, string text) =>
        new DemandRule
        {
            Id = id, Name = title, Text = text, Slot = Lubrication,
            Conditions = { Is("fastener-clean"), Is("fastener-stainless", stainless ? "yes" : "no"),
                Is("fastener-strong", highStrength ? "yes" : "no") }
        };

    internal static void Install(RuleBook book)
    {
        int position = book.Filters.FindLastIndex(f => f.Id is "thread" or "system" or "torque" or "thread-sizes");
        book.Filters.InsertRange(position < 0 ? book.Filters.Count : position + 1, new[]
        {
            Toggle("fasteners", Section),
            Toggle("fastener-stainless", "Нержавеющие крепежные изделия"),
            Toggle("fastener-strong", "Высокопрочные крепежные изделия"),
            Toggle("fastener-clean", "Очистка и смазка крепежных изделий"),
            Toggle("fastener-lock", "Применение фиксатора резьбы"),
            Toggle("metric-torque", "Контроль затяжки · " + Section),
            new DemandFilter
            {
                Id = "metric-sizes", Section = Section, Name = "Метрическая резьба", When = Is("metric-torque"),
                Required = true, Multiple = true,
                Values =
                {
                    Size(6, "9±1"), Size(8, "14±1"), Size(10, "19±1"), Size(12, "38±2"),
                    Size(16, "66±5"), Size(20, "370±10"), Size(24, "603±20")
                }
            }
        });
        int mark = book.Rules.FindIndex(r => r.Id == "mark");
        book.Rules.InsertRange(mark < 0 ? book.Rules.Count : mark, new[]
        {
            Preparation("clean-stainless", "Смазка нержавеющего крепежа", true, false, Clean(Graphite)),
            Preparation("clean-strong", "Смазка высокопрочного крепежа", false, true, Clean(Litol)),
            Preparation("clean-both", "Смазка двух видов крепежа", true, true,
                Clean(Graphite, "нержавеющих ") + "\r\n" + Clean(Litol, "высокопрочных ")),
            new DemandRule
            {
                Id = "need-fastener-kind", Name = "Проверка вида крепежа", Action = RuleAction.Require, Slot = Lubrication,
                Text = "Для очистки и смазки выберите хотя бы один вид крепежных изделий.", Conditions = { Is("fastener-clean") }
            },
            new DemandRule
            {
                Id = "fastener-lock", Name = "Применение фиксатора резьбы", Conditions = { Is("fastener-lock") },
                Text = "Для предотвращения саморазвинчивания следует применять анаэробный фиксатор резьбы LOCTITE 243 или аналог. " +
                    "Подготовка поверхности согласно инструкции."
            },
            new DemandRule
            {
                Id = "metric-torque", Name = "Затяжка крепежных соединений", Conditions = { Is("metric-torque") },
                Text = "Затяжку крепежных соединений производить динамометрическим ключом с моментами затяжки:"
            },
            new DemandRule
            {
                Id = "metric-item", Name = "Моменты затяжки метрической резьбы", Action = RuleAction.ListItem,
                Parent = "metric-torque", Text = "- {{metric-sizes}}"
            },
            new DemandRule
            {
                Id = "metric-alignment", Name = "Проверка после затяжки", Action = RuleAction.FollowingPoint,
                Parent = "metric-torque", Text = "После затяжки соединений проверить отсутствие перекосов сопрягаемых деталей."
            }
        });
        book.Validate();
    }

    internal static RuleBook Upgrade(RuleBook previous)
    {
        // Apply the entire section or leave an administrator's existing filters and rules intact.
        var next = previous.Copy();
        try { Install(next); return next; }
        catch (UserInputException) { return previous; }
    }
}
