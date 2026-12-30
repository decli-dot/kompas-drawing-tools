using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using DISPPARAMS = System.Runtime.InteropServices.ComTypes.DISPPARAMS;
using EXCEPINFO = System.Runtime.InteropServices.ComTypes.EXCEPINFO;
using TYPEATTR = System.Runtime.InteropServices.ComTypes.TYPEATTR;

namespace KompasDrawingTools;

// Retains the exact interface returned by QueryInterface. An RCW can unify
// several KOMPAS dual interfaces into one object with a different default dispatch.
internal sealed class ComDispatch : IDisposable
{
    private const int VariantSize = 24; // Windows x64 VARIANT
    private const short Method = 1;
    private const short PropertyGet = 2;
    private const short PropertyPut = 4;
    private const int PropertyPutId = -3;
    private const int ObjectNotRunning = unchecked((int)0x800401E3);
    private const int ClassNotRegistered = unchecked((int)0x80040154);
    private const int InvalidClass = unchecked((int)0x800401F3);
    private static readonly Guid UnknownId = new Guid("00000000-0000-0000-C000-000000000046");
    private static readonly Guid DispatchId = new Guid("00020400-0000-0000-C000-000000000046");
    private const int LocaleId = 0;

    private IntPtr pointer;
    // Share only within the same dual interface or a single, homogeneous
    // drawing collection. Other IDispatch results can have unrelated IDs.
    private Dictionary<string, int>? memberIds;
    private Dictionary<string, int>? drawingItemIds;

    // ILineSegments, IArcs, ICircles and INurbses each return just one
    // drawing type. Avoid QueryInterface for every segment of the same view.
    internal void BindDrawingItem(ComDispatch item) =>
        item.memberIds = drawingItemIds ??= new Dictionary<string, int>();

    private ComDispatch(IntPtr pointer) => this.pointer = pointer;

    internal static ComDispatch? FromRunningObject(string progId)
    {
        int result = CLSIDFromProgID(progId, out Guid clsid);
        if (result < 0) SessionDiagnostics.Note($"COM · {progId} · регистрация 0x{result:X8}");
        if (result == InvalidClass || result == ClassNotRegistered)
            return null;
        Marshal.ThrowExceptionForHR(result);

        result = GetActiveObject(ref clsid, IntPtr.Zero, out IntPtr unknown);
        SessionDiagnostics.Note($"COM · {progId} · GetActiveObject 0x{result:X8}");
        if (result == ObjectNotRunning || result == ClassNotRegistered)
            return null;
        Marshal.ThrowExceptionForHR(result);
        try
        {
            return QueryInterface(unknown, DispatchId);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    internal ComDispatch QueryInterface(Guid id) => QueryInterface(pointer, id);

    internal ComDispatch QueryInterface(Guid id, Dictionary<string, int> members)
    {
        var typed = QueryInterface(pointer, id);
        typed.memberIds = members;
        return typed;
    }

    // A homogeneous collection can already supply its item's default
    // interface. For a secondary interface only use this path when every
    // member the reader needs is listed. Learn IDs from QueryInterface and
    // check each incoming object, never copy IDs from an unknown dispatch.
    internal ComDispatch BindReader(Guid id, Dictionary<string, int> members, string member, params string[] others)
    {
        bool Matches(string name) => members.TryGetValue(name, out int expected) &&
            LookupId(name, out int actual) == 0 && actual == expected;

        bool match = Matches(member);
        foreach (var other in others)
        {
            if (!match) break;
            match = Matches(other);
        }
        if (match)
        {
            var reader = Retain();
            reader.memberIds = members;
            return reader;
        }

        var typed = QueryInterface(id, members);
        try
        {
            void Learn(string name)
            {
                if (!members.ContainsKey(name) && typed.LookupId(name, out int value) == 0)
                    members.Add(name, value);
            }
            Learn(member);
            foreach (var other in others) Learn(other);
            return typed;
        }
        catch
        {
            typed.Dispose();
            throw;
        }
    }

    internal object RuntimeObject => Marshal.GetObjectForIUnknown(pointer);

    // Marshal supplies a proxy for the calling apartment. Raw interface pointers
    // retained by the WinForms thread cannot be used in a KOMPAS event callback.
    internal static ComDispatch FromRuntimeObject(object value) =>
        new ComDispatch(Marshal.GetIDispatchForObject(value));

    internal ComDispatch Retain()
    {
        Marshal.AddRef(pointer);
        return new ComDispatch(pointer) { memberIds = memberIds };
    }

    private static ComDispatch QueryInterface(IntPtr value, Guid id)
    {
        CheckResult(Marshal.QueryInterface(value, ref id, out IntPtr queried), "QueryInterface");
        return new ComDispatch(queried);
    }

    internal bool IsSameObject(ComDispatch other)
    {
        using var left = QueryInterface(UnknownId);
        using var right = other.QueryInterface(UnknownId);
        return left.pointer == right.pointer;
    }

    internal ITypeLib GetTypeLibrary()
    {
        Marshal.ThrowExceptionForHR(VTable<GetTypeInfoDelegate>(4)(pointer, 0, LocaleId, out IntPtr rawInfo));
        ITypeInfo info;
        try
        {
            info = (ITypeInfo)Marshal.GetObjectForIUnknown(rawInfo);
        }
        finally
        {
            Marshal.Release(rawInfo);
        }

        try
        {
            info.GetContainingTypeLib(out ITypeLib library, out _);
            return library;
        }
        finally
        {
            Marshal.ReleaseComObject(info);
        }
    }

    internal static Guid FindInterface(ITypeLib library, string interfaceName)
    {
        for (int i = 0; i < library.GetTypeInfoCount(); i++)
        {
            library.GetDocumentation(i, out string name, out _, out _, out _);
            if (!string.Equals(name, interfaceName, StringComparison.Ordinal))
                continue;

            library.GetTypeInfo(i, out ITypeInfo info);
            try
            {
                info.GetTypeAttr(out IntPtr attributes);
                try
                {
                    return Marshal.PtrToStructure<TYPEATTR>(attributes).guid;
                }
                finally
                {
                    info.ReleaseTypeAttr(attributes);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(info);
            }
        }

        throw new UserInputException("В установленной библиотеке API КОМПАСа отсутствует " + interfaceName + ".");
    }

    // Collection-valued VARIANT properties may return VT_EMPTY for an empty set.
    internal object? GetOptional(string name, params object?[] arguments) => Invoke(name, PropertyGet, arguments);

    internal T Get<T>(string name, params object?[] arguments) =>
        (T)(Invoke(name, PropertyGet, arguments) ?? throw new COMException("КОМПАС вернул пустое свойство " + name + "."));

    internal ComDispatch? GetObject(string name, params object?[] arguments) =>
        (ComDispatch?)Invoke(name, PropertyGet, arguments);

    internal ComDispatch RequireObject(string name, params object?[] arguments) =>
        GetObject(name, arguments) ?? throw new COMException("КОМПАС вернул пустой объект " + name + ".");

    internal void Set(string name, object value) => Invoke(name, PropertyPut, new[] { value });

    // Some v23 Automation names do not match their spelling in the type
    // library. Use the documented DISPID on the corresponding dual interface.
    internal object? GetById(int id, string name) => Invoke(id, name, PropertyGet, Array.Empty<object?>());

    // A result may be a single dispatch, an array or empty. The caller
    // must consume the result once via Objects, even on early return.
    internal object? GetObjectsById(int id, string name) =>
        Invoke(id, name, PropertyGet, Array.Empty<object?>(), dispatchArray: true);

    internal void SetById(int id, string name, object value) => Invoke(id, name, PropertyPut, new[] { value });

    internal object? Call(string name, params object?[] arguments) => Invoke(name, Method, arguments);

    internal object? CallById(int id, string name, params object?[] arguments) => Invoke(id, name, Method, arguments);

    internal bool GetBool(string name) => Convert.ToBoolean(Get<object>(name), CultureInfo.InvariantCulture);

    internal int GetInt(string name) => Convert.ToInt32(Get<object>(name), CultureInfo.InvariantCulture);

    private object? Invoke(string name, short flags, object?[] arguments) => Invoke(null, name, flags, arguments);

    // Only collection readers opt into direct SAFEARRAY handling. The iterator
    // acquires the result on first use and owns every entry, even on early exit.
    internal IEnumerable<ComDispatch> GetObjects(string name, params object?[] arguments) =>
        Collection(name, PropertyGet, arguments, optional: false);

    internal IEnumerable<ComDispatch> GetOptionalObjects(string name, params object?[] arguments) =>
        Collection(name, PropertyGet, arguments, optional: true);

    internal IEnumerable<ComDispatch> CallObjects(string name, params object?[] arguments) =>
        Collection(name, Method, arguments, optional: true);

    private IEnumerable<ComDispatch> Collection(string name, short flags, object?[] arguments, bool optional)
    {
        var result = Invoke(null, name, flags, arguments, dispatchArray: true);
        if (result == null && !optional)
            throw new COMException("КОМПАС вернул пустое свойство " + name + ".");
        foreach (var item in Objects(result)) yield return item;
    }

    // KOMPAS returns either one IDispatch or a SAFEARRAY of IDispatch.
    // Values yielded here are borrowed until the next iteration.
    internal static IEnumerable<ComDispatch> Objects(object? result)
    {
        if (result is ComDispatch single)
        {
            using (single) yield return single;
        }
        else if (result is ComDispatch[] items)
        {
            try
            {
                foreach (var item in items) yield return item;
            }
            finally { foreach (var item in items) item.Dispose(); }
        }
        else if (result is Array objects)
        {
            try
            {
                foreach (object? value in objects)
                {
                    if (value == null) throw new COMException("КОМПАС вернул пустой элемент коллекции.");
                    using var item = ComDispatch.FromRuntimeObject(value);
                    yield return item;
                }
            }
            finally
            {
                // A VARIANT array may contain an empty slot, including after
                // a caller stopped early. Still release all remaining RCWs.
                foreach (object? value in objects)
                    if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
            }
        }
    }

    private object? Invoke(int? knownId, string name, short flags, object?[] arguments, bool dispatchArray = false)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        using var call = CadActivity.Begin(name, start, arguments);
        try
        {
            int id = knownId ?? MemberId(name);
            var value = InvokeCore(id, name, flags, arguments, dispatchArray);
            SessionDiagnostics.Com(name, start, null, value == null && flags != PropertyPut);
            return value;
        }
        catch (Exception ex)
        {
            SessionDiagnostics.Com(name, start, ex, false);
            throw;
        }
    }

    private int LookupId(string name, out int id)
    {
        Guid iidNull = Guid.Empty;
        return VTable<GetIdsOfNamesDelegate>(5)(pointer, ref iidNull, new[] { name }, 1, LocaleId, out id);
    }

    private int MemberId(string name)
    {
        if (memberIds != null && memberIds.TryGetValue(name, out int cached))
            return cached;
        CheckResult(LookupId(name, out int id), name);
        // Unbound results get a private cache, scoped to this dispatch only.
        (memberIds ??= new Dictionary<string, int>())[name] = id;
        return id;
    }

    private object? InvokeCore(int id, string name, short flags, object?[] arguments, bool dispatchArray)
    {
        Guid iidNull = Guid.Empty;
        var parameters = new DISPPARAMS { cArgs = arguments.Length };
        IntPtr output = IntPtr.Zero;
        int initialized = 0;
        try
        {
            if (arguments.Length != 0)
            {
                parameters.rgvarg = Marshal.AllocCoTaskMem(VariantSize * arguments.Length);
                for (int index = arguments.Length - 1; index >= 0; index--)
                {
                    IntPtr variant = IntPtr.Add(parameters.rgvarg, initialized * VariantSize);
                    VariantInit(variant);
                    initialized++;
                    WriteVariant(arguments[index], variant);
                }
            }

            if (flags == PropertyPut)
            {
                parameters.cNamedArgs = 1;
                parameters.rgdispidNamedArgs = Marshal.AllocCoTaskMem(sizeof(int));
                Marshal.WriteInt32(parameters.rgdispidNamedArgs, PropertyPutId);
            }
            else
            {
                output = Marshal.AllocCoTaskMem(VariantSize);
                VariantInit(output);
            }

            int result = VTable<InvokeDelegate>(6)(pointer, id, ref iidNull, LocaleId, flags,
                ref parameters, output, out EXCEPINFO exception, IntPtr.Zero);
            CheckResult(result, name, exception.bstrDescription);

            if (output == IntPtr.Zero)
                return null;

            short type = Marshal.ReadInt16(output);
            if (type == (short)VarEnum.VT_DISPATCH || type == (short)VarEnum.VT_UNKNOWN)
            {
                IntPtr returned = Marshal.ReadIntPtr(output, 8);
                if (returned == IntPtr.Zero)
                    return null;
                if (type == (short)VarEnum.VT_UNKNOWN)
                    return QueryInterface(returned, DispatchId);
                Marshal.AddRef(returned);
                return new ComDispatch(returned);
            }

            if (dispatchArray && type == (short)(VarEnum.VT_ARRAY | VarEnum.VT_DISPATCH) &&
                TryReadDispatches(Marshal.ReadIntPtr(output, 8)) is { } items)
                return items;
            return Marshal.GetObjectForNativeVariant(output);
        }
        finally
        {
            for (int i = 0; i < initialized; i++)
                VariantClear(IntPtr.Add(parameters.rgvarg, i * VariantSize));
            Marshal.FreeCoTaskMem(parameters.rgvarg);
            Marshal.FreeCoTaskMem(parameters.rgdispidNamedArgs);

            if (output != IntPtr.Zero)
            {
                VariantClear(output);
                Marshal.FreeCoTaskMem(output);
            }
        }
    }

    // Avoid constructing an RCW for every face and edge only to turn it
    // back into IDispatch. SafeArrayGetElement copies (AddRefs) a dispatch.
    // The original array is still cleared by InvokeCore's VariantClear.
    private static ComDispatch[]? TryReadDispatches(IntPtr array)
    {
        if (array == IntPtr.Zero || SafeArrayGetDim(array) != 1 ||
            SafeArrayGetElemsize(array) != IntPtr.Size ||
            SafeArrayGetVartype(array, out var type) < 0 || type != (ushort)VarEnum.VT_DISPATCH ||
            SafeArrayGetLBound(array, 1, out int lo) < 0 || SafeArrayGetUBound(array, 1, out int hi) < 0)
            return null;

        long length = (long)hi - lo + 1;
        if (length < 0 || length > int.MaxValue) return null;
        var items = new ComDispatch[(int)length];
        int count = 0;
        try
        {
            while (count < items.Length)
            {
                int index = lo + count;
                CheckResult(SafeArrayGetElement(array, ref index, out var item), "SafeArrayGetElement");
                if (item == IntPtr.Zero) throw new COMException("КОМПАС вернул пустой элемент коллекции.");
                items[count] = new ComDispatch(item);
                count++;
            }
            return items;
        }
        catch
        {
            for (int i = 0; i < count; i++) items[i].Dispose();
            throw;
        }
    }

    private static void WriteVariant(object? value, IntPtr variant)
    {
        if (value is OutValue output)
        {
            Marshal.WriteInt16(variant, (short)(VarEnum.VT_BYREF | output.Type));
            Marshal.WriteIntPtr(variant, 8, output.Pointer);
        }
        else if (value is ComDispatch dispatch)
        {
            Marshal.AddRef(dispatch.pointer);
            Marshal.WriteInt16(variant, (short)VarEnum.VT_DISPATCH);
            Marshal.WriteIntPtr(variant, 8, dispatch.pointer);
        }
        else if (value == null)
        {
            // Optional KOMPAS interface parameters expect a null IDispatch pointer.
            Marshal.WriteInt16(variant, (short)VarEnum.VT_DISPATCH);
        }
        else
        {
            Marshal.GetNativeVariantForObject(value, variant);
        }
    }

    internal class OutValue : IDisposable
    {
        internal OutValue(VarEnum type = VarEnum.VT_VARIANT)
        {
            Type = type;
            Pointer = Marshal.AllocCoTaskMem(VariantSize);
            Marshal.WriteInt64(Pointer, 0);
            if (type == VarEnum.VT_VARIANT) VariantInit(Pointer);
        }

        internal VarEnum Type { get; }
        internal IntPtr Pointer { get; }
        internal object? Variant => Marshal.GetObjectForNativeVariant(Pointer);

        public void Dispose()
        {
            if (Type == VarEnum.VT_VARIANT) VariantClear(Pointer);
            Marshal.FreeCoTaskMem(Pointer);
        }
    }

    internal sealed class OutDouble : OutValue
    {
        internal OutDouble() : base(VarEnum.VT_R8) { }
        internal double Value => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(Pointer));
    }

    private static void CheckResult(int result, string member, string? description = null)
    {
        if (result < 0)
            throw new COMException(string.IsNullOrWhiteSpace(description)
                ? $"Вызов API КОМПАСа «{member}» завершился с ошибкой 0x{result:X8}."
                : $"КОМПАС, «{member}» — {description}", result);
    }

    private T VTable<T>(int index) where T : Delegate
    {
        if (pointer == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(ComDispatch));
        IntPtr table = Marshal.ReadIntPtr(pointer);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, index * IntPtr.Size));
    }

    public void Dispose()
    {
        if (pointer == IntPtr.Zero)
            return;
        Marshal.Release(pointer);
        pointer = IntPtr.Zero;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetTypeInfoDelegate(IntPtr self, int index, int locale, out IntPtr info);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIdsOfNamesDelegate(IntPtr self, ref Guid interfaceId,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] names,
        int count, int locale, out int id);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InvokeDelegate(IntPtr self, int id, ref Guid interfaceId, int locale, short flags,
        ref DISPPARAMS arguments, IntPtr result, out EXCEPINFO exception, IntPtr argumentError);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll")]
    private static extern int GetActiveObject(ref Guid clsid, IntPtr reserved, out IntPtr unknown);

    [DllImport("oleaut32.dll")]
    private static extern uint SafeArrayGetDim(IntPtr array);

    [DllImport("oleaut32.dll")]
    private static extern uint SafeArrayGetElemsize(IntPtr array);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayGetVartype(IntPtr array, out ushort type);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayGetLBound(IntPtr array, uint dimension, out int bound);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayGetUBound(IntPtr array, uint dimension, out int bound);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayGetElement(IntPtr array, ref int index, out IntPtr element);

    [DllImport("oleaut32.dll")]
    private static extern void VariantInit(IntPtr variant);

    [DllImport("oleaut32.dll")]
    private static extern int VariantClear(IntPtr variant);
}
