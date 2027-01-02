using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckCollectionDispatch()
    {
        var members = new System.Collections.Generic.Dictionary<string,int>();
        var id = typeof(ITestSolid).GUID;
        using var raw = ComDispatch.FromRuntimeObject(new TestSolid());
        using (var first = raw.BindReader(id, members, "BodyId"))
            Check(first.GetInt("BodyId")==7 && members["BodyId"]==12, "Learn the typed member ID");
        using (var next = raw.BindReader(id, members, "BodyId"))
            Check(next.GetInt("BodyId")==7, "A matching default dispatch can be retained");
        using var other = ComDispatch.FromRuntimeObject(new TestAlternateSolid());
        Check(other.GetInt("BodyId")==9 && Convert.ToInt32(other.GetById(12,"Other"))==5,
            "An unrelated default dispatch can use the same member name and a different ID");
        using (var typed = other.BindReader(id, members, "BodyId"))
            Check(typed.GetInt("BodyId")==9, "Different member ID requires the typed interface");
        using (var pair = other.BindReader(id, members, "Visible", "BodyId"))
            Check(pair.GetInt("BodyId")==9 && pair.GetBool("Visible"), "A matching first member is insufficient");
        using (var pair = other.BindReader(id, members, "Visible", "BodyId"))
            Check(pair.GetInt("BodyId")==9, "Check the second member on every dispatch");
        using (var firstThree = raw.BindReader(id,members,"Visible","State","BodyId"))
            Check(firstThree.GetInt("State")==1, "Learn three typed members");
        using (var triple = other.BindReader(id,members,"Visible","State","BodyId"))
            Check(triple.GetInt("BodyId")==9, "Check all requested members before using the default interface");

        using var source = ComDispatch.FromRuntimeObject(new TestSolids());
        Check(source.GetObjects("Items").Select(x=>x.GetInt("BodyId")).SequenceEqual(new[]{7,9}),
            "Typed dispatch array preserves each element and its own interface");
        Check(ComDispatch.Objects(source.GetObjectsById(1, "Items")).Select(x=>x.GetInt("BodyId")).SequenceEqual(new[]{7,9}) &&
            ComDispatch.Objects(source.GetObjectsById(3, "One")).Select(x=>x.GetInt("BodyId")).Single()==7 &&
            !ComDispatch.Objects(source.GetObjectsById(4, "Absent")).Any(),
            "Typed result bodies by DISPID must preserve order, single dispatch and empty VARIANT");
        Check(source.GetObjects("One").Select(x=>x.GetInt("BodyId")).Single()==7 &&
            source.GetObjects("Empty").Count()==0, "Single and empty collections");
        Check(!source.GetOptionalObjects("Absent").Any() &&
            source.GetObjects("Variants").Select(x=>x.GetInt("BodyId")).SequenceEqual(new[]{9,7}) &&
            source.CallObjects("At",1).Select(x=>x.GetInt("BodyId")).Single()==9,
            "Optional properties, VARIANT arrays and method results");
        bool emptyRejected=false, failureReported=false;
        try { _=source.GetObjects("Absent").Any(); }
        catch (COMException) { emptyRejected=true; }
        try { _=source.GetOptionalObjects("Broken").Any(); }
        catch (COMException) { failureReported=true; }
        Check(emptyRejected && failureReported, "Only an optional empty result can be ignored");
        var mixed = new object?[] { new TestSolid(), null, new TestAlternateSolid() };
        Check(ComDispatch.Objects(mixed).Select(x=>x.GetInt("BodyId")).First()==7,
            "Cleaning up an unvisited empty slot must not mask the result");
        bool slotRejected=false;
        try { _=ComDispatch.Objects(mixed).Count(); }
        catch (COMException) { slotRejected=true; }
        Check(slotRejected, "Reject an empty VARIANT slot rather than silently omitting a component");
        using var retained = source.GetObjects("Items").Select(x=>x.Retain()).First();
        var borrowed = source.GetObjects("Items").First();
        bool released = false;
        try { borrowed.GetInt("BodyId"); }
        catch (ObjectDisposedException) { released = true; }
        Check(released && retained.GetInt("BodyId")==7 && source.GetObjects("Items").Count()==2,
            "Early stop releases borrowed references but retained objects remain valid");

        using var missing = ComDispatch.FromRuntimeObject(new DocumentSlots());
        try { using var wrong = missing.BindReader(id, members, "BodyId"); }
        catch (COMException ex) when (ex.ErrorCode==unchecked((int)0x80004002)) { return; }
        throw new Exception("Missing interface must not borrow a collection's member IDs");
    }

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
        int requests=0,fallbacks=0;
        PrivateKompas.RequestExit(()=>requests++,()=>fallbacks++);
        Check(requests==1 && fallbacks==0,"Do not query the closing server after a successful Quit");
        PrivateKompas.RequestExit(()=>throw new COMException("Gone",unchecked((int)0x80010108)),()=>fallbacks++);
        Check(fallbacks==0,"Do not query an already disconnected editor");
        PrivateKompas.RequestExit(()=>throw new COMException("Failed",unchecked((int)0x80004005)),()=>fallbacks++);
        Check(fallbacks==1,"Keep the guarded window fallback for a failed Quit");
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
        CheckCollectionDispatch();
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
[ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface ITestSolid
{
    [DispId(20)] bool Visible { get; }
    [DispId(21)] int State { get; }
    [DispId(12)] int BodyId { get; }
}

[ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IAlternateSolid
{
    [DispId(20)] bool Visible { get; }
    [DispId(21)] int State { get; }
    [DispId(12)] int Other { get; }
    [DispId(25)] int BodyId { get; }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(ITestSolid))]
public sealed class TestSolid : ITestSolid
{
    public bool Visible => true;
    public int State => 1;
    public int BodyId => 7;
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(IAlternateSolid))]
public sealed class TestAlternateSolid : IAlternateSolid, ITestSolid
{
    public bool Visible => true;
    public int State => 1;
    public int Other => 5;
    public int BodyId => 9;
}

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

[ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface ITestSolids
{
    [DispId(1)] object[] Items { [return: MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_DISPATCH)] get; }
    [DispId(2)] object[] Empty { [return: MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_DISPATCH)] get; }
    [DispId(3)] object One { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    [DispId(4)] object? Absent { get; }
    [DispId(5)] object[] Variants { [return: MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_VARIANT)] get; }
    [DispId(6)] [return: MarshalAs(UnmanagedType.IDispatch)] object At(int index);
    [DispId(7)] object Broken { get; }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(ITestSolids))]
public sealed class TestSolids : ITestSolids
{
    public object[] Items => new object[] { new TestSolid(),new TestAlternateSolid() };
    public object[] Empty => Array.Empty<object>();
    public object One => new TestSolid();
    public object? Absent => null;
    public object[] Variants => new object[] { new TestAlternateSolid(),new TestSolid() };
    public object At(int index) => Items[index];
    public object Broken => throw new COMException("Test failure",unchecked((int)0x80004005));
}
