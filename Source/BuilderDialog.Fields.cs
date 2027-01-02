using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class BuilderDialog
{
    private void Dimensions(BuilderDraft d)
    {
        bool part = d.Area == "bch";
        var keys = part ? new[] { "bch-cut", "bch-mode" } :
            d.IsVisible("bch") ? new[] { "mode", "bch-mode", "weld-tol" } : new[] { "mode", "weld-tol" };
        string NameOf(string id) => id switch
        {
            "mode" => "Изделие", "bch-mode" => part ? "Допуски деталей БЧ" : "Детали БЧ",
            "bch-cut" => "Шероховатость реза", _ => "Сварные конструкции"
        };
        string Hint(string id) => id switch
        {
            "mode" => "ГОСТ, вал и отверстие или числовые значения",
            "bch-mode" => "Отдельно для деталей без чертежа", "bch-cut" => "Параметр Ra или Rz и значение",
            _ => "Размеры и форма по ГОСТ Р ИСО 13920"
        };
        string SummaryOf(string id)
        {
            var prefix = id == "bch-mode" ? "bch-" : "";
            if (id == "bch-cut") return Join(d.Label("bch-parameter"), d.Label("bch-ra") + d.Label("bch-rz") + " мкм");
            if (id == "weld-tol") return Join("ИСО 13920", d.Value("weld-size") + (d.Value("weld-form") == "none" ? "" : d.Value("weld-form")));
            return d.Value(id) switch
            {
                "gost" => Join(d.Label(id), d.Value(prefix + "class") + d.Value(prefix + "geometry")),
                "fits" => Join(d.Label(prefix + "fits"), d.Label(prefix + "fit-form")),
                "manual" => "±" + d.Value(prefix + "mm") + " мм · ±" + d.Value(prefix + "minutes") + "′",
                _ => d.Label(id)
            };
        }
        var active = keys.Where(k => d.Value(k) is not ("" or "no") || k == d.Open).ToList();
        if (active.Count == 0)
        {
            page.Add(Caption(part ? "Что указать для деталей БЧ?" : "Для чего задать допуски?", Section));
            Extras(d, keys.Select(k => (k, NameOf(k), Hint(k))).ToArray());
            return;
        }
        var missing = d.Result.Issues.Where(x => x.Field != "tols" && d.Local(x.Field))
            .Select(x => BuilderDraft.DimensionKey(x.Field)).ToList();
        string open = d.Open.Length != 0 ? d.Open : missing.FirstOrDefault() ?? "";
        foreach (var key in active.Where(k => k != open))
            SummaryRow(d, key, NameOf(key), missing.Contains(key) ? "Выберите значения" : SummaryOf(key));
        if (active.Contains(open))
        {
            SectionHeading(d, open, NameOf(open));
            if (open == "bch-cut") RoughnessEditor(d);
            else if (open == "weld-tol")
            {
                Choices(d, "weld-size", catalog["weld-size"].Name);
                Choices(d, "weld-form", "Форма и положение");
            }
            else
            {
                Choices(d, open);
                string prefix = open == "bch-mode" ? "bch-" : "";
                switch (d.Value(open))
                {
                    case "gost":
                        Choices(d, prefix + "class", "Линейные и угловые размеры");
                        Choices(d, prefix + "geometry", "Форма и расположение");
                        break;
                    case "fits":
                        Choices(d, prefix + "fits", "Вал и отверстие", 2);
                        Choices(d, prefix + "fit-form", "Форма и расположение");
                        break;
                    case "manual":
                        var numbers = Grid(2,2);
                        numbers.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                        numbers.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                        Rows(numbers,this.Dp(24),this.Dp(34));
                        numbers.Controls.Add(Caption("Линейный допуск, ± мм", Small, Muted),0,0);
                        numbers.Controls.Add(Caption("Угловой допуск, ± мин", Small, Muted),1,0);
                        var length = Numeric(d, prefix + "mm", d.Raw(prefix + "mm"));
                        length.Margin = new Padding(0,0,this.Dp(10),0);
                        numbers.Controls.Add(length,0,1);
                        numbers.Controls.Add(Numeric(d, prefix + "minutes", d.Raw(prefix + "minutes")),1,1);
                        page.Add(numbers,58);
                        break;
                }
            }
        }
        if (open == "" || d.Value(open) != "" &&
            (!missing.Contains(open) || open == "bch-cut" || d.Value(open) == "manual"))
            Extras(d, keys.Where(k => !active.Contains(k)).Select(k => (k, NameOf(k), "")).ToArray());
    }

    private void RoughnessEditor(BuilderDraft d)
    {
        var parameter = Grid(2,1);
        parameter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        parameter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        parameter.AccessibleName = catalog["bch-parameter"].Name;
        int i = 0;
        foreach (var option in d.Options("bch-parameter"))
        {
            var button = ChoiceButton(d, "bch-parameter", option);
            button.Detail = null;
            button.Dock = DockStyle.Fill;
            if (i == 0) button.Margin = new Padding(0,0,this.Dp(6),0);
            parameter.Controls.Add(button, i++, 0);
        }
        bool ra = d.Value("bch-parameter") == "Ra";
        string key = ra ? "bch-ra" : "bch-rz";
        bool chosen = d.IsVisible(key);
        InputField amount = chosen ? Numeric(d, key, d.RoughInput ?? d.Value(key)) :
            new InputField(new TextBox { Enabled = false }, "Значение шероховатости БЧ в микрометрах", "Сначала Ra или Rz");
        page.Add(RoughnessFields(parameter, amount, this.Dp(96)), 56);
        if (!chosen) return;
        var values = d.Options(key);
        int Band(string id)
        {
            decimal n = BuilderDraft.DecimalValue(id);
            return n < 0.1m ? 0 : n < 1 ? 1 : n < 10 ? 2 : n < 100 ? 3 : 4;
        }
        var shortcuts = ra ? new[] { "3,2", "6,3", "12,5", "25" } : new[] { "10,0", "20,0", "40", "80" };
        if (d.Band >= 0)
        {
            var labels = new[] { "< 0,1", "0,1–0,99", "1–9,9", "10–99", "от 100" };
            page.GridRow(labels.Select((text, band) =>
            {
                var b = Button("band:" + band, text, Symbol.None, () =>
                {
                    d.Band = band;
                    EditView("band:" + band, true);
                });
                b.CurrentTab = d.Band == band;
                b.AccessibleRole = AccessibleRole.RadioButton;
                return b;
            }), 5, 74);
        }
        var shown = values.Where(v => d.Band < 0 ? shortcuts.Contains(v.Id) : Band(v.Id) == d.Band);
        page.GridRow(shown.Select(v => ChoiceButton(d, key, v)), d.Band < 0 ? 4 : 7, 76);
        page.Add(Button("values", d.Band >= 0 ? "Скрыть ряд" : "Все значения · " + values.Count, Symbol.List, () =>
        {
            d.Band = d.Band >= 0 ? -1 : d.Value(key) == "" ? 3 : Band(d.Value(key));
            EditView(d.Band == -1 ? "values" : "band:" + d.Band, true);
        }), gap:3);
    }

    private bool Core(BuilderDraft d, params (string Key, string Label, string Prompt)[] fields)
    {
        string? pending = fields.Any(f => f.Key == d.Open && d.Options(f.Key).Count > 0)
            ? d.Open : fields.FirstOrDefault(f => d.Value(f.Key) == "").Key;
        foreach (var f in fields.Where(f => f.Key != pending && d.Value(f.Key) != ""))
            SummaryRow(d, f.Key, f.Label, d.Label(f.Key), false);
        if (pending == null) return true;
        Choices(d, pending, fields.First(f => f.Key == pending).Prompt);
        return false;
    }

    private void Welding(BuilderDraft d)
    {
        bool ready = Core(d, ("object", "Объект", "Что свариваем?"), ("method", "Способ сварки", "Способ сварки"),
            ("steel", "Материал", "Материал"));
        bool pipe = d.Value("object") == "pipe";
        bool category = d.Value("inspection") == "by-category";
        bool missing = category && d.Value("category") == "";
        string open = d.Open is "quality" or "inspection" ? d.Open : missing ? "inspection" : "";
        if (ready || open != "")
        {
            if (d.Value("quality") != "" && open != "quality")
                SummaryRow(d, "quality", "Уровень качества", d.Label("quality"));
            if (d.Value("inspection") != "" && open != "inspection")
                SummaryRow(d, "inspection", "Контроль", Join(d.Label("inspection"), d.Label("category")), edit:pipe);
        }
        if (d.Value("other-standards") == "yes")
            SummaryRow(d, "other-standards", "Другие стандарты", "Кроме указанных особо", edit:false);
        if (open == "quality")
        {
            SectionHeading(d, open, "Уровень качества");
            Choices(d, open);
        }
        if (open == "inspection")
        {
            SectionHeading(d, open, "Контроль сварных соединений");
            Choices(d, open);
            if (category) Choices(d, "category", "Категория трубопровода");
        }
        if (!ready || missing || open != "" && d.Value(open) == "") return;
        var extra = new List<(string, string, string)>();
        if (d.Value("quality") == "") extra.Add(("quality", "Уровень качества", ""));
        if (d.Value("inspection") == "") extra.Add(("inspection", pipe ? "Контроль" : "ВИК 100 %", ""));
        if (d.Value("other-standards") != "yes") extra.Add(("other-standards", "Другие стандарты", ""));
        Extras(d, extra.ToArray());
    }

    private void Thread(BuilderDraft d)
    {
        bool ready = Core(d, ("system", "Система", "Для какой системы?"));
        if (d.Value("torque") == "yes")
        {
            if (d.Open == "torque" || d.Value("thread-sizes") == "")
            {
                SectionHeading(d, "torque", "Контроль затяжки");
                Multi(d, "thread-sizes");
            }
            else SummaryRow(d, "torque", "Контроль затяжки", d.Label("thread-sizes"));
        }
        else if (ready && d.Value("system") != "other") Extras(d, ("torque", "Контроль затяжки", ""));
    }

    private static bool NoKind(BuilderDraft d) =>
        d.Value("fastener-stainless") != "yes" && d.Value("fastener-strong") != "yes";

    private void Fasteners(BuilderDraft d)
    {
        bool clean = d.Value("fastener-clean") == "yes", locked = d.Value("fastener-lock") == "yes";
        bool torque = d.Value("metric-torque") == "yes";
        string open = d.Open;
        if (open == "" && clean && NoKind(d)) open = "fastener-clean";
        if (open == "" && torque && d.Value("metric-sizes") == "") open = "metric-torque";
        bool empty = !(clean || locked || torque) && NoKind(d) && open != "kinds";
        if (empty) page.Add(Caption("Что добавить для крепежа?", Section));
        if (open is "fastener-clean" or "kinds")
        {
            SectionHeading(d, open, open == "kinds" ? "Вид крепежа" : "Очистка и смазка");
            page.GridRow(new[] { Mark(d,"fastener-stainless","yes","Нержавеющий"),
                Mark(d,"fastener-strong","yes","Высокопрочный") }, 2, 185);
        }
        else if (clean || !NoKind(d))
            SummaryRow(d, clean ? "fastener-clean" : "kinds", clean ? "Очистка и смазка" : "Вид крепежа",
                NoKind(d) ? "Выберите вид крепежа" : Join(d.Value("fastener-stainless") == "yes" ? "Нержавеющий" : "",
                    d.Value("fastener-strong") == "yes" ? "Высокопрочный" : ""));
        if (locked) SummaryRow(d, "fastener-lock", "Фиксатор резьбы", "", edit:false);
        if (open == "metric-torque")
        {
            SectionHeading(d, open, "Контроль затяжки");
            Multi(d, "metric-sizes");
        }
        else if (torque) SummaryRow(d, "metric-torque", "Контроль затяжки",
            d.Value("metric-sizes") == "" ? "Выберите размеры" : d.Label("metric-sizes"));
        var extra = new List<(string, string, string)>();
        if (!clean) extra.Add(("fastener-clean", "Очистка и смазка", empty ? "По виду крепежа" : ""));
        if (!locked) extra.Add(("fastener-lock", "Фиксатор резьбы", empty ? "Предотвращение саморазвинчивания" : ""));
        if (!torque) extra.Add(("metric-torque", "Контроль затяжки", empty ? "Метрическая резьба" : ""));
        Extras(d, extra.ToArray());
    }
}
