using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

[DataContract]
internal sealed class DesignationTemplate
{
    internal static readonly string[] Formats =
        { "{Основа}.{1}{2}.{3}{4}.{№}", "{Основа}-{1}{2}{3}{4}-{№}", "{Основа}.{1}.{2}.{3}.{4}.{№}" };
    internal static readonly string[] Tokens = { "{Основа}", "{1}", "{2}", "{3}", "{4}", "{№}" };
    [DataMember] internal string Name = "Основной";
    [DataMember] internal string Mask = Formats[0];
    [DataMember] internal bool ByAssembly;
    [DataMember] internal bool SkipZero = true;
    [DataMember] internal bool BodiesLast = true;
    [DataMember] internal int Start = 1;

    public override string ToString() => Name;
    internal DesignationTemplate Copy() => (DesignationTemplate)MemberwiseClone();

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80)
            throw new UserInputException("Укажите название шаблона длиной до 80 символов.");
        if (Start < 1 || Start > 999) throw new UserInputException("Укажите начальный номер от 001 до 999.");
        string rest = Mask ?? "";
        foreach (string token in Tokens)
        {
            int index = rest.IndexOf(token, StringComparison.Ordinal);
            if (index < 0 || index != rest.LastIndexOf(token, StringComparison.Ordinal))
                throw new UserInputException("Добавьте в шаблон одно поле " + token + ".");
            rest = rest.Replace(token, "");
        }
        if (!Mask!.EndsWith("{№}", StringComparison.Ordinal) || rest.IndexOfAny(new[] { '{', '}' }) >= 0 ||
            rest.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new UserInputException("Проверьте символы шаблона. Последним должно быть поле {№}.");
    }

    internal string Format(string prefix, string branch, int number)
    {
        string result = Mask.Replace("{№}", number.ToString("000"));
        for (int i = 0; i < 4; i++)
            result = result.Replace(Tokens[i + 1], i < branch.Length ? branch[i].ToString() : "0");
        return result.Replace("{Основа}", prefix.Trim());
    }

    internal static string SuggestPrefix(string code) =>
        Regex.Replace(code, @"[.\- ](?:\d{2}\.\d{2}|\d{4}|\d\.\d\.\d\.\d)[.\- ]000$", "");
}

internal enum DesignationScope { All, Selected, Bodies }

internal sealed class DesignationItem
{
    internal readonly ComponentRow Source;
    internal readonly List<ComponentNode> Occurrences = new();
    internal ComponentNode Owner;
    internal int Digit;
    internal bool Selected, Loan, RequiredParent, Omit;
    internal string? Manual, Renamed;
    internal string Branch = "", Automatic = "", Code = "", Name = "";
    internal bool Target, Borrowed, Inherited, Excluded;
    internal DesignationItem(ComponentNode node) { Owner = node; Source = node.Item; }
    internal bool Root => Source.Kind == ComponentKind.Product;
    internal bool Assembly => Source.Kind is ComponentKind.Product or ComponentKind.Assembly;
    internal bool Library => !Root && (Source.Standard || Source.Purchased || Source.Section == SpecificationSection.Materials);
    internal bool Local => Owner.ModelOwner != Owner;
    internal bool Body => Source.Kind == ComponentKind.Body && Source.CreatedByEasySteel && !Library &&
        Owner.Parent?.Item.Kind is ComponentKind.Product or ComponentKind.Assembly;
    internal bool CanBorrow => !Root && !Library && !Local && !Body && !Source.MissingLink;
    // Only independent insertions in the Parts collection can be removed.
    // Solids (including EasySteel) travel with their owning assembly.
    internal bool CanExclude => Source.Kind is ComponentKind.Part or ComponentKind.Assembly &&
        Owner.Parent != null && Owner.Parent == Owner.Parent.ModelOwner && !Source.MissingLink;
    internal bool Custom => Target && Manual != null && Code != Automatic;
    internal string Original => Source.ExportMarking;
    internal bool Changed => !Excluded && !Library && !Inherited && (Code != Original || Name != Source.DisplayName);
    internal string Stem => Code + " - " + Name;
    internal string FileName => Stem + Path.GetExtension(Source.FileName);
}

// The draft is independent of both the COM model and the composition page.
// One component can have several occurrences but has a single target file.
internal sealed class DesignationPlan
{
    internal readonly AssemblyComposition Data;
    internal readonly List<DesignationItem> Items = new();
    private readonly Dictionary<ComponentRow, DesignationItem> byRow = new();
    internal readonly bool Replace;
    internal DesignationScope Scope;
    internal DesignationTemplate Template;
    internal string Prefix;
    internal string Error = "";
    internal DesignationItem Root => Items[0];
    internal DesignationItem this[ComponentNode node] => byRow[node.Item];
    internal IEnumerable<DesignationItem> Loans => Items.Where(i => i.Borrowed && !i.Inherited);
    internal IEnumerable<DesignationItem> Exclusions => Items.Where(i => i.Omit);
    internal bool CopiedWithAssembly(ComponentNode node)
    {
        if (Replace || !this[node].Body || UnderExclusion(node)) return false;
        for (var n = node.Parent; n != null; n = n.Parent)
            if (this[n].Borrowed || this[n].Library) return false;
        return true;
    }
    internal readonly HashSet<DesignationItem> Needed = new();

    internal DesignationPlan(AssemblyComposition data, DesignationTemplate template, bool replace = false)
    {
        Data = data;
        Replace = replace;
        Template = template;
        Prefix = DesignationTemplate.SuggestPrefix(data.Product.ExportMarking);
        Add(data.Root, 0);
        Calculate();
    }

    private void Add(ComponentNode node, int digit)
    {
        if (!byRow.TryGetValue(node.Item, out var item))
        {
            item = new DesignationItem(node) { Digit = digit };
            byRow.Add(node.Item, item);
            Items.Add(item);
        }
        item.Occurrences.Add(node);
        int next = 0;
        foreach (var child in node.Children)
            Add(child, child.Item.Kind == ComponentKind.Assembly && !child.Item.Purchased && !child.Item.Standard ? ++next : 0);
    }

    internal DesignationPlan Preview()
    {
        var preview = new DesignationPlan(Data, Template.Copy(), Replace) { Prefix = Prefix, Scope = Scope };
        foreach (var item in Items)
        {
            var other = preview[item.Owner];
            other.Digit = item.Digit;
            other.Owner = item.Owner;
            other.Selected = item.Selected;
            other.Loan = item.Loan;
            other.Omit = item.Omit;
            other.RequiredParent = item.RequiredParent;
            other.Manual = item.Manual;
            other.Renamed = item.Renamed;
        }
        preview.Calculate();
        return preview;
    }

    internal bool UnderLoan(ComponentNode node)
    {
        for (var n = node.Parent; n != null; n = n.Parent)
            if (this[n].Loan || this[n].Library) return true;
        return false;
    }

    internal bool UnderExclusion(ComponentNode node)
    {
        for (var n = node.Parent; n != null; n = n.Parent)
            if (this[n].Omit) return true;
        return false;
    }

    // Excluding a whole branch leaves a shared file in its other parents.
    // Keep the chosen owner so restoring the branch restores the numbering.
    internal ComponentNode NumberingOwner(DesignationItem item) => !UnderExclusion(item.Owner) ? item.Owner :
        item.Occurrences.FirstOrDefault(n => !UnderExclusion(n) && !UnderLoan(n)) ?? item.Owner;

    internal void ToggleExclusion(DesignationItem item)
    {
        if (Replace || !item.CanExclude || !item.Omit && (item.Inherited || item.Excluded)) return;
        item.Omit = !item.Omit;
        Calculate();
    }

    internal void ToggleLoan(DesignationItem item)
    {
        if (Replace || !item.CanBorrow || item.Inherited || item.Excluded) return;
        if (!item.Borrowed)
            item.Loan = true;
        else
        {
            if (!item.Loan || item.Manual == item.Original) item.Manual = null;
            item.Loan = false;
            item.Selected = true;
            item.RequiredParent = true;
        }
        Calculate();
    }

    private string Branch(ComponentNode node)
    {
        var digits = "";
        for (var n = node; n.Parent != null; n = n.Parent)
            if (this[n].Assembly) digits = this[n].Digit + digits;
        return digits;
    }

    internal void IncludeParents()
    {
        foreach (var item in Needed)
        {
            item.Loan = false;
            item.RequiredParent = item.Selected = true;
            item.Manual = null;
        }
        Calculate();
    }

    internal void Calculate()
    {
        Error = "";
        Needed.Clear();
        void Issue(string text) { if (Error.Length == 0) Error = text; }
        if (!Replace)
        {
            try { Template.Validate(); }
            catch (UserInputException ex) { Error = ex.Message; return; }
            if (string.IsNullOrWhiteSpace(Prefix)) Issue("Укажите основу обозначения.");
        }
        var numbers = new Dictionary<DesignationItem, int>();
        var codes = new Dictionary<string, DesignationItem>(StringComparer.OrdinalIgnoreCase);
        var branches = new HashSet<string>();
        // Allocate before filtering so a loan or a selection never shifts other positions.
        foreach (var item in Items.OrderBy(i => Template.BodiesLast && i.Body))
        {
            item.Excluded = !Replace && (item.Omit || item.Occurrences.All(UnderExclusion));
            item.Inherited = !item.Excluded && item.Occurrences.All(n => UnderExclusion(n) || UnderLoan(n));
            item.Target = !item.Excluded && !item.Library && !item.Inherited && !item.Loan && (Replace ? !item.Root :
                Scope == DesignationScope.All || item.RequiredParent ||
                (Scope == DesignationScope.Selected ? item.Selected : item.Body));
            var owner = NumberingOwner(item);
            item.Branch = Branch(owner);
            int number = 0;
            if (!Replace && !item.Library)
            {
                if (item.Assembly)
                {
                    if (item.Target && (item.Branch.Length > 4 || !item.Root && (item.Digit < 1 || item.Digit > 9)))
                        Issue("Шаблон рассчитан на четыре уровня и номера подсборок от 1 до 9. Проверьте «" + item.Source.DisplayName + "».");
                    if (item.Target && !branches.Add(item.Branch))
                        Issue("Номер узла повторяется. Проверьте «" + item.Source.DisplayName + "» в настройках шаблона.");
                }
                else
                {
                    var group = Template.ByAssembly ? this[owner.Parent!] : Root;
                    if (!numbers.TryGetValue(group, out number)) number = Template.Start;
                    if (Template.SkipZero && number % 10 == 0) number++;
                    numbers[group] = number + 1;
                    if (item.Target && number > 999) Issue("Не хватает трёх цифр для деталей. Выберите нумерацию по сборкам.");
                }
            }
            item.Automatic = Replace || item.Library ? item.Original : Template.Format(Prefix, item.Branch, number);
            item.Code = item.Target ? item.Manual ?? item.Automatic : item.Original;
            item.Name = item.Target ? item.Renamed ?? item.Source.DisplayName : item.Source.DisplayName;
            item.Borrowed = !Replace && !item.Excluded && item.CanBorrow && string.Equals(item.Code, item.Original, StringComparison.OrdinalIgnoreCase);
            if (item.Excluded || item.Library || item.Inherited) continue;
            if (!Replace && item.Root && item.Target && string.Equals(item.Code, item.Original, StringComparison.OrdinalIgnoreCase))
                Issue("Введите новое обозначение главной сборки.");
            if (item.Borrowed && item.Name != item.Source.DisplayName)
                Issue("Для нового наименования «" + item.Name + "» измените обозначение или верните исходное имя.");
            if ((item.Changed || !Replace && item.Root) && (item.Code.Length == 0 || item.Name.Length == 0 ||
                !item.Local && ExportFiles.SafeName(item.Stem) != item.Stem))
                Issue("Проверьте обозначение и наименование «" + item.Source.DisplayName + "».");
            if (item.Code.Length == 0) continue;
            if (codes.TryGetValue(item.Code, out var existing) && (item.Changed || existing.Changed))
                Issue("Повторяется обозначение " + item.Code + " у «" + existing.Name + "» и «" + item.Name + "».");
            codes[item.Code] = item;
        }
        if (Replace)
        {
            if (!Items.Any(i => i.Changed)) Issue("Измените обозначение или наименование компонента в таблице.");
            return;
        }
        foreach (var item in Items.Where(i => i.Changed || i.Omit))
            foreach (var node in item.Occurrences.Where(n => !UnderExclusion(n) && (item.Omit || !UnderLoan(n))))
                for (var parent = node.Parent; parent != null; parent = parent.Parent)
                    if (this[parent].Borrowed || this[parent].Loan) Needed.Add(this[parent]);
        if (Needed.Count > 0) Issue("Для изменений нужны копии родительских узлов. " +
            string.Join(", ", Needed.Select(i => i.Name)));
    }
}
