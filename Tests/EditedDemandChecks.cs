using System;
using System.Runtime.InteropServices;
using KompasDrawingTools;

internal static partial class Program
{
    private enum EditedFrame { Fixed, Native, Manual }

    // Keep the same active document between the edit and Save: no Activate
    // notification or WinForms timer tick is guaranteed in this interval.
    private static void CheckEditedDemand()
    {
        using var app = KompasDrawing.ConnectApplication();
        using var docs = app.RequireObject("Documents");
        using var previous = app.GetObject("ActiveDocument");
        var library = app.GetTypeLibrary();
        Guid drawingId;
        try { drawingId = ComDispatch.FindInterface(library, "IDrawingDocument"); }
        finally { Marshal.ReleaseComObject(library); }

        // Exercise both ways KOMPAS paginates an insertion, plus a user's own placement.
        var manual = new SheetRectangle(210, 80, 385, 135);
        try
        {
            Verify(EditedFrame.Fixed);
            Verify(EditedFrame.Native);
            Verify(EditedFrame.Manual);
        }
        finally { previous?.Set("Active", true); }

        void Verify(EditedFrame scenario)
        {
            string file = CreateSheetCopy(4, true);
            var lines = new[] { "Технические требования", "QA first.", "QA inserted.", "QA last." };
            double top = 0;
            WithTestDrawing(docs, file, doc =>
            {
                using var drawing = doc.QueryInterface(drawingId);
                using var active = KompasDrawing.Connect();
                Check(active.PathName == file, "Active drawing changed");
                var result = active.Apply(new DrawingOptions
                {
                    HasTechnicalCharacteristic = true,
                    Template = DemandTemplate.FromEditor("Test", new[]
                    {
                        new DemandEntry(lines[1], 0, true), new DemandEntry(lines[3], 0, true)
                    })
                });
                Check(result.Errors.Count == 0 && result.DemandFrame != null, string.Join(" ", result.Errors));
                top = result.DemandFrame!.Rectangle.Top;
                using var monitor = new DemandFrameMonitor(message => throw new InvalidOperationException(message));
                monitor.Watch(active, result.DemandFrame);

                using var sheets = doc.RequireObject("LayoutSheets");
                using var sheet = sheets.RequireObject("Item", 0);
                using var format = sheet.RequireObject("Format");
                format.Set("Format", 3);
                format.Set("VerticalOrientation", false);
                KompasDrawing.RequireSuccess(sheet.Call("Update"), "смена формата тестовой копии");

                using var demand = drawing.RequireObject("TechnicalDemand");
                using var text = demand.RequireObject("Text");
                var original = TechnicalDemandLayout.ReadBounds(demand);
                using var row = (ComDispatch)text.Call("AddBefore", 2)!;
                using var item = (ComDispatch)row.Call("Add")!;
                item.Set("NewLine", true);
                item.Set("Str", lines[2]);
                KompasDrawing.RequireSuccess(item.Call("Update"), "вставка текста");
                row.Set("Level", 0);
                row.Set("Numbering", 1);
                row.Set("IndentedLine", 12.5);
                if (scenario == EditedFrame.Fixed) demand.Set("BlocksGabarits", original);
                if (scenario == EditedFrame.Manual) demand.Set("BlocksGabarits", manual.Coordinates);
                KompasDrawing.RequireSuccess(demand.Call("Update"), "вставка пункта");
                Console.WriteLine($"{scenario} before save: " + string.Join(" / ", TechnicalDemandLayout.ReadBounds(demand)));
                Check(doc.Get<string>("PathName") == file && doc.GetBool("Active"), "Save target changed");
                doc.Call("Save");
            });

            WithTestDrawing(docs, file, doc =>
            {
                using var drawing = doc.QueryInterface(drawingId);
                using var demand = drawing.RequireObject("TechnicalDemand");
                var bounds = TechnicalDemandLayout.ReadBounds(demand);
                Console.WriteLine("After reopening: " + string.Join(" / ", bounds));
                Check(!demand.GetBool("AutoPlacement"), "Lost manual placement mode");
                if (scenario == EditedFrame.Manual)
                    Check(manual.Matches(bounds), "The user's own position changed");
                else
                    Check(bounds.Length == 4 && SheetRectangle.Close(bounds[0], 235) && SheetRectangle.Close(bounds[1], 70)
                        && SheetRectangle.Close(bounds[2], 410) && bounds[3] > top, "Expected one taller frame above the A3 landscape stamp");
                using var text = demand.RequireObject("Text");
                Check(text.GetInt("Count") == lines.Length, "Unexpected row count");
                for (int i = 0; i < lines.Length; i++)
                {
                    using var row = text.RequireObject("TextLine", i);
                    using var item = row.RequireObject("TextItem", 0);
                    Check(item.GetBool("NewLine") && item.Get<string>("Str") == lines[i] && row.GetInt("Level") == 0 &&
                        (i == 0 ? row.GetInt("Numbering") is 0 or 3 : row.GetInt("Numbering") == 1) &&
                        SheetRectangle.Close(row.Get<double>("IndentedLine"), i == 0 ? 0 : 12.5), "Edited paragraph " + i);
                }
            });
            Console.WriteLine($"PASS: {scenario} frame, sheet change, middle insertion and immediate save, then reopen.");
        }
    }
}
