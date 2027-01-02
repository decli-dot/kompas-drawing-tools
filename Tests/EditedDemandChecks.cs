using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private enum EditedFrame { Fixed, Native, Manual, Removal, Overflow, Format, Orientation, Subitem }

    // No Activate notification or WinForms tick between the edit and Save.
    private static void CheckEditedDemand(ComDispatch? owner = null)
    {
        using var app = owner?.Retain() ?? KompasDrawing.ConnectApplication();
        using var docs = app.RequireObject("Documents");
        using var previous = app.GetObject("ActiveDocument");
        var library = app.GetTypeLibrary();
        Guid drawingId;
        try { drawingId = ComDispatch.FindInterface(library, "IDrawingDocument"); }
        finally { Marshal.ReleaseComObject(library); }

        // The private suite already supplies each test document to Watch.
        // Never look up a different running editor, including during a UI tick.
        Func<KompasDrawing>? connect=owner==null ? null :
            () => throw new COMException("No additional document in this private test.");
        var manual = new SheetRectangle(210, 80, 385, 135);
        try
        {
            foreach (EditedFrame scenario in Enum.GetValues(typeof(EditedFrame)))
                Verify(scenario);
            if (owner!=null) VerifyReturnToFirst();
        }
        finally { previous?.Set("Active", true); }

        void VerifyReturnToFirst()
        {
            var first=CreateSheetCopy(4,true,app);
            var second=CreateSheetCopy(4,true,app);
            Check(first!=second && Path.GetFileName(first)==Path.GetFileName(second),"Need two independent namesakes");
            var notices=new List<string>();
            using var monitor=new DemandFrameMonitor(notices.Add,connect:connect);
            // Exercise the interval before the polling timer has run once.
            var timer=(System.Windows.Forms.Timer)typeof(DemandFrameMonitor).GetField("timer",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(monitor)!;
            double[] Fit(ComDispatch doc,string title)
            {
                using var active=FromTestCopy(doc);
                var result=active.Apply(new DrawingOptions
                {
                    HasTechnicalCharacteristic=true,
                    Template=DemandTemplate.FromEditor("Test",new[] {title,"Маркировать деталь."}
                        .Select(s=>new DemandEntry(s,0,true)))
                });
                Check(result.Errors.Count==0 && result.DemandFrame!=null,"Could not fit test drawing");
                monitor.Watch(active,result.DemandFrame!);
                monitor.Watch(active,result.DemandFrame!); // Reformatting must not leave duplicate handlers.
                timer.Stop();
                doc.Call("Save");
                Check(!doc.GetBool("Changed"),"Failed initial save");
                return result.DemandFrame!.Rectangle.Coordinates;
            }
            double[] saved=Array.Empty<double>(), initial=Array.Empty<double>();
            WithTestDrawing(docs,first,a=>
            {
                initial=Fit(a,"Снять заусенцы.");
                WithTestDrawing(docs,second,b=>
                {
                    var other=Fit(b,"Упаковать комплект.");
                    var untouched=File.ReadAllBytes(second);
                    a.Set("Active",true);
                    Check(a.GetBool("Active") && a.Get<string>("PathName")==first && b.Get<string>("PathName")==second,
                        "Unexpected target after returning to first drawing");
                    using var drawing=a.QueryInterface(drawingId);
                    using var demand=drawing.RequireObject("TechnicalDemand");
                    using var text=demand.RequireObject("Text");
                    InsertDemandRow(text,2,"Проверить размеры.",0);
                    demand.Set("BlocksGabarits",initial);
                    KompasDrawing.RequireSuccess(demand.Call("Update"),"правка ТТ");
                    a.Call("Save");
                    Check(!a.GetBool("Changed"),"Immediate save not confirmed");
                    using var current=drawing.RequireObject("TechnicalDemand");
                    saved=TechnicalDemandLayout.ReadBounds(current);
                    using var otherDrawing=b.QueryInterface(drawingId);
                    using var otherDemand=otherDrawing.RequireObject("TechnicalDemand");
                    Check(untouched.SequenceEqual(File.ReadAllBytes(second)) && !b.GetBool("Changed") &&
                        TechnicalDemandLayout.SameBounds(other,TechnicalDemandLayout.ReadBounds(otherDemand)),
                        "Other namesake was changed");
                });
            });
            WithTestDrawing(docs,first,a=>
            {
                using var drawing=a.QueryInterface(drawingId);
                using var demand=drawing.RequireObject("TechnicalDemand");
                var reopened=TechnicalDemandLayout.ReadBounds(demand);
                Console.WriteLine("Return to first · before "+string.Join("/",initial)+" · saved "+string.Join("/",saved)+
                    " · reopened "+string.Join("/",reopened));
                Check(notices.Count==0 && reopened.Length==4 && reopened[3]>initial[3] &&
                    SheetRectangle.Close(reopened[1],70) && TechnicalDemandLayout.SameBounds(saved,reopened),
                    "Frame lost on fast return to first drawing");
            });
            Console.WriteLine("PASS: two namesake drawings, immediate return and save before the timer, untouched second file.");
        }

        void Verify(EditedFrame scenario)
        {
            string file = CreateSheetCopy(4, true, app);
            Console.WriteLine($"{scenario} test copy: {file}");
            bool removal = scenario == EditedFrame.Removal;
            bool overflow = scenario == EditedFrame.Overflow;
            bool sheetOnly = scenario is EditedFrame.Format or EditedFrame.Orientation;
            bool nested = scenario == EditedFrame.Subitem;
            var items = new List<string> { "Снять заусенцы.", "Маркировать деталь." };
            if (removal) items.Insert(1, "Проверить размеры.");
            if (nested) items[0] = "Проверить:";
            var notices = new List<string>();
            double[] saved = Array.Empty<double>();
            WithTestDrawing(docs, file, doc =>
            {
                using var drawing = doc.QueryInterface(drawingId);
                using var active = owner == null ? KompasDrawing.Connect(app) : FromTestCopy(doc);
                Check(active.PathName == file, "Active drawing changed");
                var originalWrite = File.GetLastWriteTimeUtc(file);
                var result = active.Apply(new DrawingOptions
                {
                    HasTechnicalCharacteristic = true,
                    Template = DemandTemplate.FromEditor("Test", items.Select(s => new DemandEntry(s, 0, true)))
                });
                Check(result.Errors.Count == 0 && result.DemandFrame != null, string.Join(" ", result.Errors));
                var initial = result.DemandFrame!.Rectangle;
                Console.WriteLine("A4 before editing: " + string.Join(" / ", initial.Coordinates));
                using var monitor = new DemandFrameMonitor(notices.Add,connect:connect);
                monitor.Watch(active, result.DemandFrame);

                using var sheets = doc.RequireObject("LayoutSheets");
                using var sheet = sheets.RequireObject("Item", 0);
                using var format = sheet.RequireObject("Format");
                format.Set("Format", scenario == EditedFrame.Orientation ? 4 : 3);
                format.Set("VerticalOrientation", scenario == EditedFrame.Format);
                KompasDrawing.RequireSuccess(sheet.Call("Update"), "смена формата тестовой копии");

                using var demand = drawing.RequireObject("TechnicalDemand");
                using var text = demand.RequireObject("Text");
                var original = TechnicalDemandLayout.ReadBounds(demand);
                if (sheetOnly)
                {
                    // Also cover a format change where KOMPAS keeps the old coordinates.
                    if (scenario == EditedFrame.Format)
                        demand.Set("BlocksGabarits", initial.Coordinates);
                }
                else if (removal)
                {
                    using var middle = text.RequireObject("TextLine", 2);
                    KompasDrawing.RequireSuccess(middle.Call("Delete"), "удаление пункта");
                    items.RemoveAt(1);
                }
                else
                {
                    for (int i = overflow ? 40 : 1; i > 0; i--)
                    {
                        string value = overflow ? $"Контроль {i}." : "Проверить размеры.";
                        InsertDemandRow(text, 2, value, nested ? 1 : 0);
                        items.Insert(1, value);
                    }
                }
                if (scenario is EditedFrame.Fixed or EditedFrame.Overflow)
                    demand.Set("BlocksGabarits", original);
                if (scenario == EditedFrame.Manual) demand.Set("BlocksGabarits", manual.Coordinates);
                if (scenario != EditedFrame.Orientation)
                    KompasDrawing.RequireSuccess(demand.Call("Update"), "правка ТТ");
                var before = TechnicalDemandLayout.ReadBounds(demand);
                Console.WriteLine("Before save: " + string.Join(" / ", before));
                Check(doc.Get<string>("PathName") == file && doc.GetBool("Active"), "Save target changed");
                Check(doc.GetBool("Changed") && File.GetLastWriteTimeUtc(file) == originalWrite,
                    "The test copy was saved before the explicit Save");
                if (owner!=null && scenario is EditedFrame.Fixed or EditedFrame.Native)
                {
                    // Simulate an in-flight native edit. Ask the private editor to
                    // save for real, then retry once the background edit has left.
                    const System.Reflection.BindingFlags fields=System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic;
                    var watchState=typeof(DemandFrameMonitor).GetField("current",fields)!.GetValue(monitor)!;
                    var checking=watchState.GetType().GetField("checking",fields)!;
                    var untouched=File.ReadAllBytes(file);
                    checking.SetValue(watchState,1);
                    try
                    {
                        doc.Call("Save");
                        Check(doc.GetBool("Changed") && untouched.SequenceEqual(File.ReadAllBytes(file)),
                            "Concurrent save wrote an unfinished frame");
                        if (scenario==EditedFrame.Fixed)
                        {
                            var waitForNotice=Stopwatch.StartNew();
                            while (notices.Count==0 && waitForNotice.Elapsed<TimeSpan.FromSeconds(5))
                            {
                                Application.DoEvents();
                                Thread.Sleep(15);
                            }
                            Check(notices.Count==1 && notices[0].Contains("Повторите сохранение"),
                                "Missing notice for a deferred native save");
                            notices.Clear();
                        }
                    }
                    finally { checking.SetValue(watchState,0); }
                    if (scenario==EditedFrame.Fixed)
                        Console.WriteLine("PASS: in-flight refit preserved the unsaved drawing and requested an explicit retry.");
                }
                var watch = Stopwatch.StartNew();
                doc.Call("Save");
                Console.WriteLine($"Save took {watch.ElapsedMilliseconds} ms");
                Check(!doc.GetBool("Changed"), "Further changes after Save");
                if (owner!=null && scenario==EditedFrame.Native)
                {
                    // A retry can succeed before the UI timer delivers the first
                    // rejection. A stale warning must not follow the real save.
                    var wait=Stopwatch.StartNew();
                    while (wait.ElapsedMilliseconds<1100)
                    {
                        Application.DoEvents();
                        Thread.Sleep(15);
                    }
                    Check(!notices.Any(s=>s.Contains("Повторите сохранение")) && !doc.GetBool("Changed"),
                        "Saved drawing retained a stale retry notification");
                    Console.WriteLine("PASS: immediate saved retry cleared the delayed notice.");
                }
                using var current = drawing.RequireObject("TechnicalDemand");
                saved = TechnicalDemandLayout.ReadBounds(current);
                Console.WriteLine("After save: " + string.Join(" / ", saved));
                if (overflow)
                {
                    // Errors are delivered by the monitor's timer on the UI thread.
                    var wait = Stopwatch.StartNew();
                    while (notices.Count == 0 && wait.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        Thread.Sleep(25);
                        Application.DoEvents();
                    }
                    Console.WriteLine(string.Join(" ", notices));
                    Check(notices.Count == 1 && notices[0].Contains("не помещается") &&
                        !notices[0].Contains("Не подтверждено") && TechnicalDemandLayout.SameBounds(before, saved),
                        "Expected an overflow warning and unchanged original pages");
                }
                else if (scenario == EditedFrame.Manual)
                    Check(manual.Matches(saved), "The user's own position changed");
                else if (sheetOnly)
                    Check(new SheetRectangle(112, 70, 287, initial.Top).Matches(saved),
                        "Expected the existing height at the new stamp");
                else
                    Check(saved.Length == 4 && SheetRectangle.Close(saved[0], 235) && SheetRectangle.Close(saved[1], 70)
                        && SheetRectangle.Close(saved[2], 410) && (removal ? saved[3] < initial.Top : saved[3] > initial.Top),
                        "Expected one resized frame above the A3 landscape stamp");
                if (scenario == EditedFrame.Fixed)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        doc.Call("Save");
                        using var again = drawing.RequireObject("TechnicalDemand");
                        Check(!doc.GetBool("Changed") &&
                            TechnicalDemandLayout.SameBounds(saved, TechnicalDemandLayout.ReadBounds(again)),
                            "Unchanged save moved the frame");
                    }
                    Console.WriteLine($"Four consecutive saves took {watch.ElapsedMilliseconds} ms");
                }
            });

            WithTestDrawing(docs, file, doc =>
            {
                using var drawing = doc.QueryInterface(drawingId);
                using var demand = drawing.RequireObject("TechnicalDemand");
                var bounds = TechnicalDemandLayout.ReadBounds(demand);
                Console.WriteLine("After reopening: " + string.Join(" / ", bounds));
                Check(!demand.GetBool("AutoPlacement") && TechnicalDemandLayout.SameBounds(saved, bounds),
                    "Frame changed on reopen");
                using var text = demand.RequireObject("Text");
                items.Insert(0, "Технические требования");
                Check(text.GetInt("Count") == items.Count, "Unexpected row count");
                for (int i = 0; i < items.Count; i++)
                {
                    using var row = text.RequireObject("TextLine", i);
                    using var item = row.RequireObject("TextItem", 0);
                    Check(row.GetInt("Count") == 1 && item.GetBool("NewLine") && item.Get<string>("Str") == items[i] &&
                        row.GetInt("Level") == (nested && i == 2 ? 1 : 0) &&
                        (i == 0 ? row.GetInt("Numbering") is 0 or 3 : row.GetInt("Numbering") == 1) &&
                        SheetRectangle.Close(row.Get<double>("IndentedLine"), i == 0 ? 0 : 12.5), "Edited paragraph " + i);
                }
            });
            Console.WriteLine($"PASS: {scenario}, immediate save and reopen, {items.Count} exact paragraphs.");
        }
    }

    private static void InsertDemandRow(ComDispatch text, int index, string value, int level)
    {
        using var row = (ComDispatch)text.Call("AddBefore", index)!;
        using var item = (ComDispatch)row.Call("Add")!;
        item.Set("NewLine", true);
        item.Set("Str", value);
        KompasDrawing.RequireSuccess(item.Call("Update"), "вставка текста");
        row.Set("Level", level);
        row.Set("Numbering", 1);
        row.Set("IndentedLine", 12.5);
    }
}
