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

    internal void SetById(int id, string name, object value) => Invoke(id, name, PropertyPut, new[] { value });

    internal object? Call(string name, params object?[] arguments) => Invoke(name, Method, arguments);

    internal object? CallById(int id, string name, params object?[] arguments) => Invoke(id, name, Method, arguments);

    internal bool GetBool(string name) => Convert.ToBoolean(Get<object>(name), CultureInfo.InvariantCulture);

    internal int GetInt(string name) => Convert.ToInt32(Get<object>(name), CultureInfo.InvariantCulture);

    private object? Invoke(string name, short flags, object?[] arguments) => Invoke(null, name, flags, arguments);

    private object? Invoke(int? knownId, string name, short flags, object?[] arguments)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            int id = knownId ?? MemberId(name);
            var value = InvokeCore(id, name, flags, arguments);
            SessionDiagnostics.Com(name, start, null, value == null && flags != PropertyPut);
            return value;
        }
        catch (Exception ex)
        {
            SessionDiagnostics.Com(name, start, ex, false);
            throw;
        }
    }

    private int MemberId(string name)
    {
        if (memberIds != null && memberIds.TryGetValue(name, out int cached))
            return cached;
        Guid iidNull = Guid.Empty;
        int result = VTable<GetIdsOfNamesDelegate>(5)(pointer, ref iidNull, new[] { name }, 1, LocaleId, out int id);
        CheckResult(result, name);
        if (memberIds != null) memberIds[name] = id;
        return id;
    }

    private object? InvokeCore(int id, string name, short flags, object?[] arguments)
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
    private static extern void VariantInit(IntPtr variant);

    [DllImport("oleaut32.dll")]
    private static extern int VariantClear(IntPtr variant);
}
