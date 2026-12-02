using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Foldway.Core.Engines.Office;

public static partial class NativeComDispatch
{
    private const uint CoinitApartmentThreaded = 0x2;
    private const uint ClsctxAll = 0x17;
    private const uint LocaleUserDefault = 0x0400;

    private const ushort DispatchMethod = 1;
    private const ushort DispatchPropertyGet = 2;
    private const ushort DispatchPropertyPut = 4;
    private const int DispidPropertyPut = -3;

    private const ushort VtEmpty = 0;
    private const ushort VtI4 = 3;
    private const ushort VtBstr = 8;
    private const ushort VtDispatch = 9;
    private const ushort VtError = 10;
    private const ushort VtBool = 11;

    private const int DispEParamNotFound = unchecked((int)0x80020004);
    private const int DispEException = unchecked((int)0x80020009);

    private static readonly Guid IidNull = Guid.Empty;
    private static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IidIDispatch = new("00020400-0000-0000-C000-000000000046");

    public static Task<T> RunOnStaThreadAsync<T>(
        Func<T> action,
        TimeSpan timeout,
        string[] processNamesToGuard,
        CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromException<T>(new PlatformNotSupportedException("COM automation requires Windows."));

        var preExistingPids = SnapshotProcessIds(processNamesToGuard);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            var hr = CoInitializeEx(nint.Zero, CoinitApartmentThreaded);
            var shouldUninit = hr >= 0;
            try
            {
                var result = action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                if (shouldUninit)
                    CoUninitialize();
            }
        })
        {
            IsBackground = true
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return AwaitWithGuardAsync(tcs.Task, timeout, preExistingPids, processNamesToGuard, ct);
    }

    private static async Task<T> AwaitWithGuardAsync<T>(
        Task<T> staTask,
        TimeSpan timeout,
        HashSet<int> preExistingPids,
        string[] processNamesToGuard,
        CancellationToken ct)
    {
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timeoutTask = Task.Delay(timeout, delayCts.Token);
        var completed = await Task.WhenAny(staTask, timeoutTask).ConfigureAwait(false);

        if (ReferenceEquals(completed, staTask))
        {
            delayCts.Cancel();
            return await staTask.ConfigureAwait(false);
        }

        KillNewlySpawnedProcesses(preExistingPids, processNamesToGuard);

        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);

        throw new TimeoutException($"Office COM operation timed out after {timeout.TotalSeconds:F0}s.");
    }

    private static HashSet<int> SnapshotProcessIds(string[] processNames)
    {
        var set = new HashSet<int>();
        foreach (var name in processNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    set.Add(p.Id);
                }
                finally
                {
                    p.Dispose();
                }
            }
        }

        return set;
    }

    private static void KillNewlySpawnedProcesses(HashSet<int> preExistingPids, string[] processNames)
    {
        foreach (var name in processNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (!preExistingPids.Contains(p.Id))
                        p.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best-effort orphan cleanup.
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
    }

    public readonly struct ComArg
    {
        private ComArg(ushort vt, nint data, string? strValue = null)
        {
            Vt = vt;
            Data = data;
            StringValue = strValue;
        }

        public ushort Vt { get; }
        public nint Data { get; }
        public string? StringValue { get; }

        public static ComArg FromString(string value) => new(VtBstr, nint.Zero, value);
        public static ComArg FromInt(int value) => new(VtI4, value);
        public static ComArg FromBool(bool value) => new(VtBool, value ? -1 : 0);
        public static ComArg Missing() => new(VtError, DispEParamNotFound);
    }

    public readonly struct ComValue : IDisposable
    {
        private readonly VARIANT _variant;

        internal ComValue(VARIANT variant)
        {
            _variant = variant;
        }

        public bool IsNullOrEmpty => _variant.vt is VtEmpty or 1; // VT_EMPTY or VT_NULL

        public ComDispatchObject AsDispatch()
        {
            if (_variant.vt != VtDispatch || _variant.data1 == nint.Zero)
                throw new InvalidOperationException($"Expected COM IDispatch result, got VT={_variant.vt}.");

            AddRef(_variant.data1);
            return new ComDispatchObject(_variant.data1);
        }

        public int AsInt32() => _variant.vt == VtI4 ? unchecked((int)_variant.data1) : 0;

        public unsafe void Dispose()
        {
            var copy = _variant;
            _ = VariantClear(ref copy);
        }
    }

    public sealed class ComDispatchObject : IDisposable
    {
        private nint _ptr;

        internal ComDispatchObject(nint ptr)
        {
            _ptr = ptr;
        }

        public static unsafe ComDispatchObject CreateFromProgId(string progId)
        {
            var hr = CLSIDFromProgID(progId, out var clsid);
            if (hr < 0)
                Marshal.ThrowExceptionForHR(hr);

            var iidUnk = IidIUnknown;
            hr = CoCreateInstance(ref clsid, nint.Zero, ClsctxAll, ref iidUnk, out var unkPtr);
            if (hr < 0)
                Marshal.ThrowExceptionForHR(hr);

            try
            {
                _ = OleRun(unkPtr);

                var iidDisp = IidIDispatch;
                var vtable = *(nint**)unkPtr;
                var qiFn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtable[0];
                nint dispPtr = nint.Zero;
                hr = qiFn(unkPtr, &iidDisp, &dispPtr);
                if (hr < 0)
                    Marshal.ThrowExceptionForHR(hr);

                return new ComDispatchObject(dispPtr);
            }
            finally
            {
                ReleasePointer(unkPtr);
            }
        }

        public ComValue GetProperty(string name)
            => InvokeCore(name, DispatchPropertyGet, []);

        public void SetProperty(string name, ComArg value)
        {
            using var _ = InvokeCore(name, DispatchPropertyPut, [value]);
        }

        public unsafe ComValue InvokeMethod(string name, params ComArg[] args)
            => InvokeCore(name, DispatchMethod | DispatchPropertyGet, args);

        private unsafe ComValue InvokeCore(string memberName, ushort flags, ComArg[] args)
        {
            ObjectDisposedException.ThrowIf(_ptr == nint.Zero, this);

            var dispId = GetDispId(memberName);
            var variants = args.Length > 0 ? new VARIANT[args.Length] : [];
            var allocatedBstrs = new List<nint>();

            try
            {
                // IDispatch::Invoke expects positional arguments in reverse order.
                for (var i = 0; i < args.Length; i++)
                {
                    var arg = args[args.Length - 1 - i];
                    variants[i].vt = arg.Vt;
                    if (arg.Vt == VtBstr)
                    {
                        var bstr = SysAllocString(arg.StringValue ?? string.Empty);
                        allocatedBstrs.Add(bstr);
                        variants[i].data1 = bstr;
                    }
                    else
                    {
                        variants[i].data1 = arg.Data;
                    }
                }

                VARIANT result = default;
                EXCEPINFO excepInfo = default;
                var iid = IidNull;
                var namedDispId = DispidPropertyPut;

                fixed (VARIANT* pArgs = variants)
                {
                    var dispParams = new DISPPARAMS
                    {
                        rgvarg = args.Length > 0 ? (nint)pArgs : nint.Zero,
                        cArgs = (uint)args.Length,
                        rgdispidNamedArgs = flags == DispatchPropertyPut ? (nint)(&namedDispId) : nint.Zero,
                        cNamedArgs = flags == DispatchPropertyPut ? 1u : 0u
                    };

                    var vtable = *(nint**)_ptr;
                    var invokeFn = (delegate* unmanaged[Stdcall]<nint, int, Guid*, uint, ushort, DISPPARAMS*, VARIANT*, EXCEPINFO*, uint*, int>)vtable[6];
                    uint argErr = 0;
                    var hr = invokeFn(_ptr, dispId, &iid, LocaleUserDefault, flags, &dispParams, &result, &excepInfo, &argErr);

                    if (hr < 0)
                    {
                        _ = VariantClear(ref result);
                        var msg = ExtractExceptionMessage(ref excepInfo);
                        FreeExcepInfo(ref excepInfo);
                        if (hr == DispEException && !string.IsNullOrWhiteSpace(msg))
                            throw new COMException(msg, hr);

                        Marshal.ThrowExceptionForHR(hr);
                    }

                    FreeExcepInfo(ref excepInfo);
                    return new ComValue(result);
                }
            }
            finally
            {
                foreach (var bstr in allocatedBstrs)
                {
                    if (bstr != nint.Zero)
                        SysFreeString(bstr);
                }
            }
        }

        private unsafe int GetDispId(string name)
        {
            var vtable = *(nint**)_ptr;
            var getIdsFn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, uint, uint, int*, int>)vtable[5];
            var iid = IidNull;
            int dispId = 0;

            fixed (char* pName = name)
            {
                nint namePtr = (nint)pName;
                var hr = getIdsFn(_ptr, &iid, &namePtr, 1, LocaleUserDefault, &dispId);
                if (hr < 0)
                    Marshal.ThrowExceptionForHR(hr);
            }

            return dispId;
        }

        public unsafe void Dispose()
        {
            if (_ptr != nint.Zero)
            {
                var vtable = *(nint**)_ptr;
                var releaseFn = (delegate* unmanaged[Stdcall]<nint, uint>)vtable[2];
                _ = releaseFn(_ptr);
                _ptr = nint.Zero;
            }
        }
    }

    private static unsafe void AddRef(nint ptr)
    {
        var vtable = *(nint**)ptr;
        var addRefFn = (delegate* unmanaged[Stdcall]<nint, uint>)vtable[1];
        _ = addRefFn(ptr);
    }

    private static unsafe void ReleasePointer(nint ptr)
    {
        if (ptr == nint.Zero)
            return;

        var vtable = *(nint**)ptr;
        var releaseFn = (delegate* unmanaged[Stdcall]<nint, uint>)vtable[2];
        _ = releaseFn(ptr);
    }

    private static string? ExtractExceptionMessage(ref EXCEPINFO info)
    {
        if (info.bstrDescription != nint.Zero)
            return Marshal.PtrToStringBSTR(info.bstrDescription);
        return null;
    }

    private static void FreeExcepInfo(ref EXCEPINFO info)
    {
        if (info.bstrSource != nint.Zero) SysFreeString(info.bstrSource);
        if (info.bstrDescription != nint.Zero) SysFreeString(info.bstrDescription);
        if (info.bstrHelpFile != nint.Zero) SysFreeString(info.bstrHelpFile);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public nint data1;
        public nint data2;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPPARAMS
    {
        public nint rgvarg;
        public nint rgdispidNamedArgs;
        public uint cArgs;
        public uint cNamedArgs;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EXCEPINFO
    {
        public ushort wCode;
        public ushort wReserved;
        public nint bstrSource;
        public nint bstrDescription;
        public nint bstrHelpFile;
        public uint dwHelpContext;
        public nint pvReserved;
        public nint pfnDeferredFillIn;
        public int scode;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int OleRun(nint pUnknown);

    [LibraryImport("ole32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CLSIDFromProgID(string lpszProgID, out Guid lpclsid);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(
        ref Guid rclsid,
        nint pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out nint ppv);

    [LibraryImport("oleaut32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SysAllocString(string psz);

    [LibraryImport("oleaut32.dll")]
    private static partial void SysFreeString(nint bstrString);

    [LibraryImport("oleaut32.dll")]
    private static partial int VariantClear(ref VARIANT pvarg);
}
