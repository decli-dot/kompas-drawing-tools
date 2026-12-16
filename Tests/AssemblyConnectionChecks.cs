using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckAssemblyConnection()
    {
        using var page = new AssemblyPage(autosave: false);
        var preview = PageField<AssemblyPreview>(page, "preview");
        var worker = preview.Worker;
        int order = 0;
        int Step(int expected)
        {
            Check(++order == expected && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
                "CAD operations must run in order on an STA");
            return Thread.CurrentThread.ManagedThreadId;
        }
        var read = worker.InvokeAsync(() => Step(1));
        int thread = read.GetAwaiter().GetResult();
        var failure = worker.InvokeAsync<int>(() =>
        {
            Check(Step(2) == thread, "Measurement switched STA after read");
            throw new COMException("Lost connection", unchecked((int)0x80010108));
        });
        var previewThread = worker.InvokeAsync(() => Step(3));
        var exportThread = worker.InvokeAsync(() => Step(4));
        Exception lost;
        try { failure.GetAwaiter().GetResult(); throw new Exception("Missing failure"); }
        catch (COMException ex) { lost = ex; }
        Check(thread != Thread.CurrentThread.ManagedThreadId && previewThread.GetAwaiter().GetResult() == thread &&
            exportThread.GetAwaiter().GetResult() == thread && AssemblyUnavailableException.Shared(lost) &&
            AssemblyUnavailableException.Shared(new AssemblyUnavailableException("Сменилась сборка")) &&
            !AssemblyUnavailableException.Shared(new UserInputException("Не замкнут контур")),
            "Lost session must be distinct from a single bad contour");

        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Сборка" });
        ComponentNode Sheet(string code, string size = "") => data.Add(new ComponentRow {
            Kind=ComponentKind.Part, Name="Пластина", Marking=code, Material="Лист 2;Ст3",
            Sheet=true, Unfold=true, FileName=code+".m3d", Dimensions=size }, root);
        var measured = Sheet("А.01", "110,0 × 200,0");
        var one = Sheet("А.02");
        var two = Sheet("А.03");
        page.Display(data, false);
        var grid = PageField<AssemblyGrid>(page,"table");
        DataGridViewRow Row(ComponentNode node) => grid.Rows.Cast<DataGridViewRow>().Single(r => r.Tag == node);
        page.PauseMeasurements(lost);
        Check(PageField<Label>(page, "status").Text.Contains("Обновить состав") &&
            Row(measured).Cells["size"].Value.Equals(measured.Item.Dimensions) &&
            new[] { one, two }.All(n => n.Item.Dimensions.Length == 0 &&
                Equals(Row(n).Cells["size"].Value, "—") && Equals(Row(n).Cells["result"].Value, "")),
            "A connection failure must not mark unmeasured parts as defective");
        page.Display(data, false);
        Check(Equals(Row(one).Cells["size"].Value,"…") && !PageField<bool>(page,"measurementPaused"),
            "A successful refresh must resume background measurement");
        Console.WriteLine("PASS: shared CAD STA, ordered work, session interruption, intact rows and refresh.");
    }
}
