using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckActiveAssembly()
    {
        const string path = @"C:\Models\Main.a3d";
        var snapshot = new AssemblyComposition { Reference = 7 };
        snapshot.Add(new ComponentRow { Kind = ComponentKind.Product, FileName = path });
        var host = new AssemblyReadinessHost { File = path.ToUpperInvariant(), EmptyReads = 1 };
        using var app = ComDispatch.FromRuntimeObject(host);
        using (var background=KompasDrawing.VisibleEditor(app))
            Check(background==null && host.Reads==0,"A hidden editor cannot supply a startup document");
        host.Visible=true;
        using (var visible=KompasDrawing.VisibleEditor(app))
            Check(visible!=null && visible.IsSameObject(app),"Accept the visible interactive editor");
        Check(!PrivateKompas.CanOwn(0,false,false,0) && !PrivateKompas.CanOwn(1,true,false,0) &&
            !PrivateKompas.CanOwn(1,false,true,0) && !PrivateKompas.CanOwn(1,false,false,1) &&
            PrivateKompas.CanOwn(1,false,false,0),"Only new, empty and hidden instances can be owned");
        Console.WriteLine("PASS: skip hidden COM servers on startup and protect existing or interactive editors.");
        var slots = new DocumentSlots();
        using (var editor = ComDispatch.FromRuntimeObject(slots))
        {
            Check(!PrivateKompas.HasOpenDocuments(editor), "Empty slots after Close must allow Quit");
            slots.OpenIndex = 1;
            Check(PrivateKompas.HasOpenDocuments(editor), "A non-active document must block Quit");
            slots.OpenIndex = -1;
            slots.HasActive = true;
            Check(PrivateKompas.HasOpenDocuments(editor), "Active document alone must block Quit");
        }
        Console.WriteLine("PASS: closed 3D document slots allow exit, real documents prevent it.");
        using (var doc = KompasAssembly.WaitForAssembly(app, default, snapshot))
        {
            Check(host.Reads == 2 && doc.IsSameObject(app), "Transient null returns the same assembly on retry");
            KompasAssembly.RequireAssemblyMode(doc, doc);
        }

        void Rejected(Action action, string message)
        {
            try { action(); }
            catch (AssemblyUnavailableException ex) when (ex.Message.Contains(message)) { return; }
            throw new Exception("Missing assembly diagnostic: " + message);
        }
        void Read() { using var doc = KompasAssembly.WaitForAssembly(app, default, snapshot); }

        host.File = @"C:\Models\Other.a3d";
        host.Reads = 0;
        Rejected(Read, "сменилась");
        Check(host.Reads == 2, "Never accept a different path after a transient null");
        host.File = path;
        host.EmptyReads = 0;
        host.Document = 8;
        Rejected(Read, "сменилась");
        using (var other = KompasAssembly.WaitForAssembly(app, default, null))
            Check(other.GetInt("Reference") == 8, "Explicit refresh can read another active assembly");
        host.Document = snapshot.Reference;
        host.Reads = 0;
        host.Type = 4;
        Rejected(Read, "деталь");
        host.Type = 1;
        Rejected(Read, "тип документа");
        host.Type = 5;
        host.IsActive = false;
        Rejected(Read, "сменилась");
        Check(host.Reads == 3, "A wrong tab or an inactive document stops immediately");
        host.IsActive = true;
        host.Type = 4;
        host.File = @"C:\Models\Part.m3d";
        var part = new AssemblyComposition { Reference=host.Document };
        part.Add(new ComponentRow { Kind=ComponentKind.Part, FileName=host.File });
        using (var picked=KompasAssembly.WaitForAssembly(app, default, null, allowPart:true))
            Check(part.MatchesDocument(picked),"Explicit M3D read");
        using (var same=KompasAssembly.WaitForAssembly(app, default, part))
            Check(part.MatchesDocument(same),"Pinned M3D read");
        Rejected(()=>{using var _=KompasAssembly.WaitForAssembly(app, default, null);},"деталь");
        host.Type=5;
        Rejected(()=>{using var _=KompasAssembly.WaitForAssembly(app, default, part);},"сменился");
        host.File=path;
        Check(KompasAssembly.ModelType("x.A3D",false)==5 && KompasAssembly.ModelType("y.M3D",true)==4,
            "Native model types");
        Reject(()=>KompasAssembly.ModelType("x.m3d",false));
        Reject(()=>KompasAssembly.ModelType("x.cdw",true));
        host.Editing = true;
        Rejected(() => KompasAssembly.RequireAssemblyMode(app, app), "редактирование компонента");
        host.Editing = false;
        host.Reads = 0;
        host.EmptyReads = int.MaxValue;
        using (var cancel = new CancellationTokenSource())
        {
            host.OnRead = cancel.Cancel;
            try
            {
                using var doc = KompasAssembly.WaitForAssembly(app, cancel.Token, snapshot);
                throw new Exception("Wait ignored cancellation");
            }
            catch (OperationCanceledException) { }
            Check(host.Reads == 1, "Cancelled wait must not ask for another document");
        }
        host.OnRead = null;
        host.Reads = 0;
        Rejected(Read, "не вернул активный документ");
        Check(host.Reads == 5, "Stop polling after five empty responses");
        Console.WriteLine("PASS: transient active assembly, identity, editing mode and cancellation.");
    }

    private static void CheckAssemblyConnection()
    {
        CheckActiveAssembly();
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

// Exercise the same IDispatch calls as KOMPAS without opening a CAD session.
[ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)]
public sealed class DocumentSlots
{
    internal int OpenIndex = -1;
    internal bool HasActive;
    public object? ActiveDocument => HasActive ? this : null;
    public object Documents => this;
    public int Count => 3;
    public object? this[int index] => OpenIndex == index ? this : null;
}

[ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)]
public sealed class AssemblyReadinessHost
{
    public bool Visible { get; set; }
    internal int Reads, EmptyReads, Document = 7, Type = 5;
    internal string File = "";
    internal bool IsActive = true, Editing;
    internal Action? OnRead;
    public object? ActiveDocument
    {
        get
        {
            OnRead?.Invoke();
            return ++Reads <= EmptyReads ? null : this;
        }
    }
    public int Reference => Document;
    public string PathName => File;
    public bool Active => IsActive;
    public int DocumentType => Type;
    public object? EditObject => Editing ? this : null;
}
