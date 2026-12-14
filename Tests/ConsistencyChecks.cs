using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using KompasDrawingTools;

internal static partial class Program
{
    // Explicit integration run only. Touch a fresh A4 copy, never the input
    // drawing or a document the user has switched to during verification.
    private static void CheckDrawingConsistencyCopy(string source)
    {
        if (!File.Exists(source) || !string.Equals(Path.GetExtension(source), ".cdw", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Supply an A4 .cdw sample.");
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KdtConsistency-" + Guid.NewGuid().ToString("N")));
        string file = Path.Combine(dir.FullName, "Check.cdw");
        File.Copy(source, file);
        new FileInfo(file).IsReadOnly = false;
        Console.WriteLine("Test copy: " + file);
        using var v5 = ComDispatch.FromRunningObject("KOMPAS.Application.5");
        using var app = ComDispatch.FromRunningObject("KOMPAS.Application.7") ??
            v5?.Call("ksGetApplication7") as ComDispatch ?? throw new InvalidOperationException("No KOMPAS instance.");
        using var documents = app.RequireObject("Documents");
        using var previous = app.GetObject("ActiveDocument");
        var library = app.GetTypeLibrary();
        Guid drawingId;
        try { drawingId = ComDispatch.FindInterface(library, "IDrawingDocument"); }
        finally { Marshal.ReleaseComObject(library); }

        void WithCopy(Action<ComDispatch, KompasDrawing> run, bool save, bool readOnly = false)
        {
            using var doc = documents.Call("Open", file, true, readOnly) as ComDispatch ??
                throw new InvalidOperationException("Cannot open the test drawing.");
            void VerifyTarget() => Check(doc.Get<string>("PathName") == file && doc.GetBool("Active"), "Not the test copy");
            try
            {
                VerifyTarget();
                using var drawing = KompasDrawing.Connect();
                Check(drawing.PathName == file, "Active drawing changed");
                run(doc, drawing);
                if (save) { VerifyTarget(); doc.Call("Save"); }
            }
            finally
            {
                if (doc.Get<string>("PathName") == file)
                    KompasDrawing.RequireSuccess(doc.Call("Close", 0), "закрытие тестовой копии");
            }
        }

        static DrawingOptions Sample(string code, string value) => new DrawingOptions
        {
            Author = code + "1", CheckedBy = code + "2", TechnicalControl = code + "3",
            NormControl = code + "4", ApprovedBy = code + "5", Company = code + "6",
            Roughness = new Roughness("Ra", value, RoughnessSign.WithRemoval, true),
            Template = DemandTemplate.FromEditor("Test", new[] { new DemandEntry(code + " t₂.", 0, true) })
        };
        static void Apply(KompasDrawing drawing, DrawingOptions options, int blocks, string step)
        {
            var result = drawing.Apply(options);
            Console.WriteLine($"{step} completed={result.Completed.Count} errors={result.Errors.Count} undo={result.UndoGrouped}");
            Check(result.Completed.Count == blocks && result.Errors.Count == 0 && !result.RecoveryUncertain &&
                (result.DemandFrame != null) == (options.Template != null), step + " " + string.Join(" ", result.Errors));
        }
        double[] ReadBack(ComDispatch doc, DrawingOptions expected)
        {
            using var sheets = doc.RequireObject("LayoutSheets");
            using var first = sheets.RequireObject("Item", 0);
            using var stamp = first.RequireObject("Stamp");
            foreach (var field in expected.StampFields())
            {
                using var cell = stamp.RequireObject("Text", field.Id);
                Check(cell.Get<string>("Str") == field.Value, "Changed stamp field " + field.Id);
            }
            using var drawing = doc.QueryInterface(drawingId);
            using var rough = drawing.RequireObject("SpecRough");
            Check(rough.GetBool("IsCreated") && rough.Get<string>("Text") == expected.Roughness!.Text &&
                rough.GetBool("AddSign") && rough.GetInt("SignType") == (int)RoughnessSign.WithRemoval,
                "Roughness readback");
            using var demand = drawing.RequireObject("TechnicalDemand");
            using var text = demand.RequireObject("Text");
            Check(demand.GetBool("IsCreated") && !demand.GetBool("AutoPlacement") && text.GetInt("Count") == 1,
                "Technical demands and frame");
            using var row = text.RequireObject("TextLine", 0);
            Check(row.GetInt("Numbering") == 1 && row.GetInt("Level") == 0 &&
                SheetRectangle.Close(row.Get<double>("IndentedLine"), 12.5), "Paragraph format");
            string content = "";
            int lower = 0;
            for (int i = 0; i < row.GetInt("Count"); i++)
            {
                using var item = row.RequireObject("TextItem", i);
                int kind = item.GetInt("ItemType");
                if (kind == 5) lower++;
                content += KompasTextRuns.Decode(kind, item.Get<string>("Str"));
            }
            Check(content == expected.Template!.Contents.Single().Text && lower == 1, "Text or native subscript changed");
            return TechnicalDemandLayout.ReadBounds(demand);
        }

        var firstSet = Sample("QA", "6,3");
        var second = Sample("QB", "12,5");
        var final = Sample("QC", "6,3");
        try
        {
            WithCopy((doc, drawing) =>
            {
                using var sheets = doc.RequireObject("LayoutSheets");
                using var sheet = sheets.RequireObject("Item", 0);
                using var stamp = sheet.RequireObject("Stamp");
                string Value(int field)
                {
                    using var cell = stamp.RequireObject("Text", field);
                    return cell.Get<string>("Str");
                }
                var original = firstSet.StampFields().ToDictionary(field => field.Id, field => Value(field.Id));
                var initial = drawing.Apply(firstSet, () => throw new UserInputException("Первичная проверка"));
                Console.WriteLine($"Initial rejection restored={initial.Restored.Count} uncertain={initial.RecoveryUncertain} " +
                    $"errors={string.Join(" ", initial.Errors)}");
                Check(initial.Restored.Count == 3 && initial.Errors.Count == 1 && initial.Errors[0].Contains("Первичная проверка")
                    && !initial.RecoveryUncertain && original.All(field => Value(field.Key) == field.Value),
                    "Rollback on a fresh copy must also restore previously blank fields");
            }, false);
            WithCopy((doc, drawing) =>
            {
                Apply(drawing, new DrawingOptions { Company = "QAseed" }, 1, "First stamp");
                Apply(drawing, firstSet, 3, "Seed");
                ReadBack(doc, firstSet);
            }, true);
            WithCopy((doc, drawing) =>
            {
                ReadBack(doc, firstSet);
                Apply(drawing, second, 3, "Replace all");
                ReadBack(doc, second);
                Apply(drawing, new DrawingOptions { Company = final.Company }, 1, "Stamp only");
                second.Company = final.Company;
                ReadBack(doc, second);
                Apply(drawing, new DrawingOptions { Template = final.Template }, 1, "Requirements only");
                second.Template = final.Template;
                ReadBack(doc, second);
                Apply(drawing, new DrawingOptions { Roughness = final.Roughness }, 1, "Roughness only");
                second.Roughness = final.Roughness;
                ReadBack(doc, second);
            }, true);
            WithCopy((doc, drawing) =>
            {
                var bounds = ReadBack(doc, second);
                var rejected = Sample("NO", "12,5");
                rejected.Template = DemandTemplate.FromEditor("Too long",
                    Enumerable.Range(1, 62).Select(i => new DemandEntry("QA " + i + ".", 0, true)));
                var report = drawing.Apply(rejected);
                Console.WriteLine($"Overflow completed={report.Completed.Count} restored={report.Restored.Count} " +
                    $"uncertain={report.RecoveryUncertain} errors={string.Join(" ", report.Errors)}");
                Check(report.Completed.Count == 0 && report.DemandFrame == null && !report.RecoveryUncertain &&
                    report.Restored.SequenceEqual(new[] { "Технические требования" }) &&
                    report.Errors.Count == 1 && report.Errors[0].Contains("не помещается"), "Expected verified rollback");
                Check(TechnicalDemandLayout.SameBounds(bounds, ReadBack(doc, second)), "Frame changed after overflow");
                var proposal = Sample("QD", "12,5");
                var late = drawing.Apply(proposal, () =>
                {
                    ReadBack(doc, proposal);
                    throw new UserInputException("Контрольный отказ после записи");
                });
                Console.WriteLine($"Late failure completed={late.Completed.Count} restored={late.Restored.Count} " +
                    $"uncertain={late.RecoveryUncertain} errors={string.Join(" ", late.Errors)}");
                Check(late.Completed.Count == 0 && late.DemandFrame == null && !late.RecoveryUncertain &&
                    late.Restored.SequenceEqual(new[] { "Неуказанная шероховатость", "Основная надпись", "Технические требования" }) &&
                    late.Errors.Count == 1 && late.Errors[0].Contains("Контрольный отказ"), "Expected rollback of all three blocks");
                Check(TechnicalDemandLayout.SameBounds(bounds, ReadBack(doc, second)), "Frame changed after late rejection");
            }, true);
            WithCopy((doc, drawing) =>
            {
                ReadBack(doc, second);
                Check(doc.GetBool("ReadOnly"), "Expected read-only test copy");
                Reject(() => drawing.Apply(firstSet));
                ReadBack(doc, second);
            }, false, true);
            Console.WriteLine("PASS: combined and separate writes, overflow and late rollback on A4, persisted fields, Ra, TT, subscript and read-only guard.");
        }
        finally { previous?.Set("Active", true); }
    }

    private static void CheckDrawingConsistency()
    {
        static void StampUpdate(object? result) => KompasDrawing.RequireSuccess(result, "обновление основной надписи");
        StampUpdate(true);
        Reject(() => StampUpdate(null));
        Reject(() => StampUpdate(false));

        var calls = new List<string>();
        DrawingResult Apply(int failAt, int restoreFailure = -1)
        {
            calls.Clear();
            var report = new DrawingResult();
            var changes = new DrawingChanges();
            for (int index = 0; index < 3; index++)
            {
                int step = index;
                changes.Add("Блок " + step, () =>
                {
                    calls.Add("+" + step);
                    if (step == 0)
                    {
                        report.Notes.Add("Проверка границ");
                        report.DemandFrame = new DemandFrame(new SheetRectangle(25, 70, 200, 85), 2);
                    }
                    if (step == failAt)
                    {
                        if (step == 0) throw new UserInputException("Переполнение");
                        if (step == 1) StampUpdate(false);
                        throw new InvalidCastException("Неверное свойство");
                    }
                }, () =>
                {
                    calls.Add("-" + step);
                    if (step == restoreFailure) throw new COMException("Ошибка восстановления");
                });
            }
            changes.Apply(report);
            return report;
        }

        var ok = Apply(-1);
        Check(ok.Completed.Count == 3 && ok.Errors.Count == 0 && ok.DemandFrame != null &&
            string.Join(" ", calls) == "+0 +1 +2", "All selected blocks are confirmed");
        var overflow = Apply(0);
        Check(overflow.Completed.Count == 0 && overflow.Restored.Count == 1 && overflow.Errors.Count == 1 &&
            overflow.DemandFrame == null && overflow.Notes.Count == 0 && string.Join(" ", calls) == "+0 -0",
            "Overflow must not touch stamp or roughness");
        var rejected = Apply(1);
        Check(rejected.Completed.Count == 0 && rejected.Restored.Count == 2 && rejected.Errors.Count == 1 &&
            !rejected.RecoveryUncertain && string.Join(" ", calls) == "+0 +1 -1 -0", "Stamp.Update=false must roll back");
        var dualFailure = Apply(2, 1);
        Check(dualFailure.Completed.Count == 0 && dualFailure.Restored.Count == 2 && dualFailure.RecoveryUncertain &&
            dualFailure.DemandFrame == null && string.Join(" ", calls) == "+0 +1 +2 -2 -1 -0",
            "All touched blocks must be offered recovery even after a second failure");
        dualFailure.Cleanup("Временный чертёж", () => throw new COMException("Ошибка закрытия"));
        Check(dualFailure.Errors.Count == 3 && dualFailure.Errors[0].Contains("Неверное свойство") &&
            dualFailure.Errors[1].Contains("Ошибка восстановления") && dualFailure.Errors[2].Contains("Ошибка закрытия"),
            "Retain primary and recovery errors across cleanup failure");

        var history = new DemandFrameHistory();
        var live = ok.DemandFrame!;
        history.Remember("A.cdw", live);
        live.Rows = 5;
        live.Rectangle = live.Rectangle.WithHeight(40);
        history.Remember("B.cdw", live);
        live.Rows = 8;
        var a = history.Find("a.CDW")!;
        var b = history.Find("B.cdw")!;
        Check(a.Rows == 2 && a.Rectangle.Top == 85 && b.Rows == 5 && b.Rectangle.Top == 110,
            "Save As cannot conflate saved frame histories");
        b.Rows = 12;
        Check(history.Find("B.cdw")!.Rows == 5 && history.Find("unknown.cdw") == null,
            "Unsaved changes cannot replace the saved snapshot");
        var bounds = a.Rectangle.Coordinates;
        Check(TechnicalDemandLayout.SameBounds(bounds, new double[] { 25, 70, 200, 85.001 }) &&
            !TechnicalDemandLayout.SameBounds(bounds, live.Rectangle.Coordinates) &&
            !TechnicalDemandLayout.SameBounds(bounds, new double[] { 25, 70, 200, 85, 25, 70, 200, 85 }),
            "Check restored frame tolerance and page count");
        var aligned = new SheetRectangle(235, 70, 410, 85);
        var detached = new double[] { 35, -262, 190, -20 };
        Check(a.CanRefit(aligned, bounds, 2) && a.CanRefit(aligned, aligned.Coordinates, 3) &&
            a.CanRefit(aligned, new double[] { 235, 70, 410, 85, 0, -244.5, 175, 0 }, 3) &&
            a.CanRefit(aligned, detached, 3), "Recognize translated, paginated and detached frames");
        Check(!a.CanRefit(aligned, detached, 2) && !a.CanRefit(aligned, detached, 1) &&
            !a.CanRefit(aligned, new double[] { 35, -262, 190, -21 }, 3) &&
            !a.CanRefit(aligned, new double[] { 35, -262, 190, -20, 25, 70, 200, 85 }, 3) &&
            !a.CanRefit(aligned, new double[] { 210, 80, 385, 135 }, 3), "Preserve manual placements");
        Console.WriteLine("PASS: stop on first failed COM block, stamp acknowledgement, rollback failures, bounds and Save As snapshots.");
    }
}
