using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckDrawingFlow()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static T Field<T>(MainForm form, string name) =>
            (T)typeof(MainForm).GetField(name, hidden)!.GetValue(form)!;
        static void Call(MainForm form, string name, params object[] args) =>
            typeof(MainForm).GetMethod(name, hidden)!.Invoke(form, args);

        var filter = new ProductFilter { Product = ProductFilter.Part, Type = ProductFilter.Sheet };
        DemandTemplate Variant(string name, string text) => new()
        {
            Name = name, Scope = filter, Entries = new[] { new DemandEntry(text, 0, true) }
        };
        var first = Variant("А", "Снять заусенцы.");
        var second = Variant("Б", "Притупить кромки.");
        var saved = new FilterPreset { Filter = filter, Variant = first.Name };
        var data = new CatalogData { Templates = { first, second } };
        Check(ReadyVariant.Select(data, saved).Selected?.Name == first.Name, "Legacy preset lost its exact match");
        data.Templates.Remove(first);
        Check(ReadyVariant.Select(data, saved).Selected == null &&
            ReadyVariant.Select(data, new FilterPreset { Filter = filter }).Selected?.Name == second.Name,
            "A deleted saved variant fell through to the default");
        saved.VariantFingerprint = ReadyVariant.Fingerprint(first);
        data.Templates.Add(Variant(first.Name, "Удалить покрытие."));
        Check(ReadyVariant.Select(data, saved).Selected == null, "An edited variant was restored without review");

        var source = new DrawingTarget(101, @"C:\Example\One\Part.cdw", "Part.cdw", "ТЕСТ-1");
        var other = new DrawingTarget(102, @"C:\Example\Two\Part.cdw", "Part.cdw", "ТЕСТ-2");
        string Compact(DrawingTarget target) => MainForm.DrawingHeaderText(target,part=>part.Length<=21);
        Check(Compact(source).Contains("Part.cdw") && Compact(source).Contains("One") &&
            Compact(other).Contains("Part.cdw") && Compact(other).Contains("Two") &&
            MainForm.DrawingHeaderText(source,_=>true)==source.Caption,
            "The compact drawing header lost the file or its containing directory");
        Check(!source.SameDrawing(other) && !source.Matches(other.Reference, source.PathName) &&
            !source.Matches(source.Reference, other.PathName) && source.Matches(101, source.PathName.ToLowerInvariant()) &&
            source.Caption.Contains("ТЕСТ-1") && source.Description.Contains(source.PathName) &&
            other.Caption.Contains("Two") && source.Caption != other.Caption, "Ambiguous drawing name or identity");
        var changes = new DrawingChanges();
        var calls = new List<int>();
        changes.Add("ТТ", () => calls.Add(1), () => calls.Add(-1));
        changes.Add("Подписи", () => calls.Add(2), () => calls.Add(-2));
        var report = new DrawingResult();
        changes.Apply(report, beforeWrite: () =>
        {
            if (calls.Count > 0) throw new UserInputException("Документ изменился.");
        });
        Check(calls.SequenceEqual(new[] { 1, -1 }) && report.Completed.Count == 0 &&
            report.Restored.Count == 1 && report.Errors.Count == 1, "Writes continued after a document change");

        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KdtFlow-" + Guid.NewGuid().ToString("N")));
        try
        {
            var store = new PreferencesStore(Path.Combine(dir.FullName, "settings.json"));
            var catalog = new CatalogStore(Path.Combine(dir.FullName, "catalog.json"));
            using (var form = new MainForm(store, catalog))
            {
                var hint = Field<Label>(form, "emptyPreview").Text;
                Check(hint.Contains("Выбрать ТТ") && hint.IndexOf("Выбрать ТТ", StringComparison.Ordinal) <
                    hint.IndexOf("Запомнить как", StringComparison.Ordinal), "One-off use missing from the empty preview");
                var disconnected = DrawingConnectionException.Disconnected();
                var empty = DrawingConnectionException.ForDocument(null)!;
                var model = DrawingConnectionException.ForDocument(4)!;
                Check(DrawingConnectionException.ForDocument(1) == null &&
                    DrawingConnectionException.ForDocument(5)!.Caption == model.Caption &&
                    model.Message.Contains("Технологическую проработку") &&
                    new[] { disconnected.Caption, empty.Caption, model.Caption }.Distinct().Count() == 3,
                    "Drawing connection states are indistinguishable");
                var caption = Field<Label>(form, "drawingName");
                var status = Field<Label>(form, "status");
                foreach (var error in new[] { disconnected, empty, model })
                {
                    Call(form, "DisplayConnectionError", error, true);
                    Check(caption.Text == error.Caption && status.Text == error.Message, "Inconsistent drawing status");
                }
                Call(form, "DisplayDrawing", source, true);
                Call(form, "DisplayDrawing", other, false);
                Call(form, "DisplayDrawing", other, true);
                Check(caption.AccessibleName == other.Caption && caption.TabStop &&
                    caption.AccessibleDescription.Contains("Ctrl+I") && Field<DrawingTarget>(form, "preparedDrawing").SameDrawing(source)
                    && status.Text.Contains("изменился"), "Refresh silently adopted a new drawing");
                Call(form, "DisplayConnectionError", model, true);
                Check(!caption.TabStop && caption.AccessibleName==model.Caption &&
                    !caption.AccessibleDescription.Contains(other.PathName),"A stale drawing remained accessible");
                Call(form, "DisplayDrawing", other, true);
                foreach (var note in new[] { "", "ТТ · 175 мм", "Графы сверены по строкам." })
                {
                    var result = new DrawingResult { Completed = { "Блок" } };
                    if (note != "") result.Notes.Add(note);
                    Call(form, "ShowDrawingSuccess", result);
                    Check(status.Text.Contains("сохраните чертёж в КОМПАСе") &&
                        Field<string>(form, "drawingNotes") == note, "Details hid the manual save reminder");
                }
                var rough = Field<OptionCheck>(form, "fillRoughness");
                var parameter = Field<ComboBox>(form, "parameter");
                var value = Field<ComboBox>(form, "value");
                var apply = Field<CommandButton>(form, "applyDrawing");
                var preview = Field<RoughnessPreview>(form, "symbolPreview");
                rough.Checked = true;
                parameter.SelectedItem = "Rz";
                value.Text = "125";
                Check(apply.Enabled && ReadDrawingOptions(form).Roughness?.Text == "Rz 125", "Valid Rz rejected");
                parameter.SelectedItem = "Ra";
                Check(value.Text == "125" && !apply.Enabled && Field<Label>(form, "roughnessHint").Text.Contains("Ra"),
                    "Switching to Ra rewrote or accepted an incompatible Rz");
                foreach (var input in new[] { "125", "6,3004", "6.30000000000000000000000000000000001" })
                {
                    value.Text = input;
                    Check(!apply.Enabled && value.Text == input && !preview.AccessibleDescription.Contains("6,3"),
                        "Invalid roughness appeared ready");
                    RejectOptions(form, "Ra");
                }
                rough.Checked = false;
                Check(apply.Enabled, "An unused field blocked the drawing");
                rough.Checked = true;
                foreach (var input in new[] { "6,3", "6.3", "6.3000" })
                {
                    value.Text = input;
                    Check(apply.Enabled && ReadDrawingOptions(form).Roughness?.Text == "Ra 6,3" &&
                        preview.AccessibleDescription.Contains("Ra 6,3"), "Preview does not match accepted roughness");
                }
            }

            store.Save(new Preferences { Company = "Пример", LastPreset = saved, Templates = { first, second } });
            using (var form = new MainForm(store, catalog))
            {
                var organization = Field<OptionCheck>(form, "fillCompany");
                Check(organization.Checked && ReadDrawingOptions(form).Template?.Name == first.Name, "Lost legacy options");
                organization.Checked = false;
                Field<OptionCheck>(form, "fillDemand").Checked = false;
                Call(form, "RememberFilters");
            }
            using (var form = new MainForm(store, catalog))
            {
                Check(!Field<OptionCheck>(form, "fillCompany").Checked && form.CurrentProfile().Company == "Пример" &&
                    ReadyList(form).SelectedIndex >= 0 && !Field<OptionCheck>(form, "fillDemand").Checked,
                    "A saved text or filter enabled a disabled action after restart");
                Call(form, "CommitTemplateChoice");
                Check(ReadDrawingOptions(form).Company == null && ReadDrawingOptions(form).Template?.Name == first.Name,
                    "An explicit variant choice failed to enable insertion independently");
                form.CommitProfile(new OrganizationProfile { Company = "Изменённый пример" }, null, null);
                Check(!Field<OptionCheck>(form, "fillCompany").Checked, "Editing a profile discarded the disabled choice");
            }
            var edited = store.Load();
            edited.Templates.RemoveAt(0);
            edited.LastPreset!.InsertDemand = true;
            store.Save(edited);
            using (var form = new MainForm(store, catalog))
            {
                var insert = Field<OptionCheck>(form, "fillDemand");
                Check(ReadyList(form).SelectedIndex < 0 && !insert.Enabled && !insert.Checked &&
                    Field<Label>(form, "emptyPreview").Text.Contains("недоступен"), "Silently substituted another template");
                ReadyList(form).SelectedIndex = 0;
                Call(form, "CommitTemplateChoice");
                Check(ReadDrawingOptions(form).Template?.Name == second.Name, "Cannot explicitly accept a replacement");
            }
        }
        finally { dir.Delete(true); }
        Console.WriteLine("PASS: drawing target, connection, consent, variant identity, roughness and save reminder.");
    }
}
