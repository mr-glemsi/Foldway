using System.Runtime.InteropServices;

namespace Foldway.Core.Engines.Pdf;

/// <summary>
/// Zero-reflection, Native AOT-compatible bridge to the built-in Windows 10/11
/// <c>Windows.Data.Pdf</c> WinRT API via raw COM/WinRT vtables and <c>shcore.dll</c>.
/// </summary>
internal static unsafe partial class WindowsPdfRenderer
{
    private const int RoInitMultithreaded = 1;
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    private const uint FileAccessModeRead = 0;
    private const uint FileAccessModeReadWrite = 1;

    private const int AsyncStatusStarted = 0;
    private const int AsyncStatusCompleted = 1;
    private const int AsyncStatusCanceled = 2;

    private static readonly Guid IidIRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid IidIClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    private static readonly Guid IidIPdfDocumentStatics = new("433a0b5f-c007-4788-90f2-08143d922599");
    private static readonly Guid IidIPdfPageRenderOptions = new("3c98056f-b7cf-4c29-9a04-52d90267f425");

    // Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId / JpegEncoderId (CLSID_WICPngEncoder / CLSID_WICJpegEncoder)
    private static readonly Guid PngEncoderId = new("27949969-876a-41d7-9447-568f6a35a4dc");
    private static readonly Guid JpegEncoderId = new("1a34f5c1-4a5a-46dc-b644-1f4567e7a676");

    private static readonly Lazy<bool> SupportedLazy = new(() =>
        OperatingSystem.IsWindows() &&
        File.Exists(Path.Combine(Environment.SystemDirectory, "Windows.Data.Pdf.dll")));

    public static bool IsSupported() => SupportedLazy.Value;

    public readonly record struct RenderSummary(
        string PrimaryOutputPath,
        IReadOnlyList<string> OutputFiles,
        int PageCount,
        long TotalBytes);

    public static Task<RenderSummary> RenderPdfAsync(
        string inputPdfPath,
        string requestedOutputPath,
        string targetExtension,
        int dpi,
        Action<int, int>? onPageRendered,
        CancellationToken ct)
    {
        if (!IsSupported())
            return Task.FromException<RenderSummary>(new PlatformNotSupportedException("Windows.Data.Pdf is unavailable."));

        var tcs = new TaskCompletionSource<RenderSummary>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            var hrInit = RoInitialize(RoInitMultithreaded);
            var shouldUninit = hrInit >= 0;
            if (hrInit < 0 && hrInit != RpcEChangedMode)
            {
                tcs.TrySetException(Marshal.GetExceptionForHR(hrInit) ?? new COMException("RoInitialize failed.", hrInit));
                return;
            }

            try
            {
                var summary = RenderOnMtaThread(
                    inputPdfPath,
                    requestedOutputPath,
                    targetExtension,
                    dpi,
                    onPageRendered,
                    ct);
                tcs.TrySetResult(summary);
            }
            catch (OperationCanceledException oce)
            {
                tcs.TrySetCanceled(oce.CancellationToken);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                if (shouldUninit)
                    RoUninitialize();
            }
        })
        {
            IsBackground = true
        };

        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return tcs.Task;
    }

    private static RenderSummary RenderOnMtaThread(
        string inputPdfPath,
        string requestedOutputPath,
        string targetExtension,
        int dpi,
        Action<int, int>? onPageRendered,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var isPng = string.Equals(targetExtension, "png", StringComparison.OrdinalIgnoreCase);
        var encoderId = isPng ? PngEncoderId : JpegEncoderId;

        nint inputStream = nint.Zero;
        nint pdfStatics = nint.Zero;
        nint pdfDoc = nint.Zero;

        try
        {
            var streamIid = IidIRandomAccessStream;
            CheckHr(
                CreateRandomAccessStreamOnFile(inputPdfPath, FileAccessModeRead, in streamIid, out inputStream),
                "CreateRandomAccessStreamOnFile(input)");

            pdfStatics = GetActivationFactory("Windows.Data.Pdf.PdfDocument", IidIPdfDocumentStatics);

            // IPdfDocumentStatics::LoadFromStreamAsync (vtable slot 8)
            var loadFn = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)GetVtableSlot(pdfStatics, 8);
            nint loadAsyncOp = nint.Zero;
            CheckHr(loadFn(pdfStatics, inputStream, &loadAsyncOp), "IPdfDocumentStatics.LoadFromStreamAsync");

            try
            {
                WaitForAsync(loadAsyncOp, ct, "LoadFromStreamAsync");

                // IAsyncOperation<PdfDocument>::GetResults (vtable slot 8)
                var getResultsFn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetVtableSlot(loadAsyncOp, 8);
                CheckHr(getResultsFn(loadAsyncOp, &pdfDoc), "IAsyncOperation<PdfDocument>.GetResults");
            }
            finally
            {
                CloseAsyncAndRelease(loadAsyncOp);
            }

            if (pdfDoc == nint.Zero)
                throw new InvalidOperationException("Windows.Data.Pdf returned a null document.");

            // IPdfDocument::get_PageCount (vtable slot 7)
            var getPageCountFn = (delegate* unmanaged[Stdcall]<nint, uint*, int>)GetVtableSlot(pdfDoc, 7);
            uint pageCount = 0;
            CheckHr(getPageCountFn(pdfDoc, &pageCount), "IPdfDocument.get_PageCount");

            if (pageCount == 0)
                throw new InvalidOperationException("PDF document contains no pages.");

            var outDir = Path.GetDirectoryName(requestedOutputPath) ?? Path.GetDirectoryName(inputPdfPath) ?? Environment.CurrentDirectory;
            Directory.CreateDirectory(outDir);

            var baseName = Path.GetFileNameWithoutExtension(requestedOutputPath);
            var targetDir = pageCount == 1
                ? outDir
                : Path.Combine(outDir, $"{baseName}_pages");
            Directory.CreateDirectory(targetDir);

            var outputFiles = new List<string>((int)pageCount);
            long totalBytes = 0;

            var getPageFn = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)GetVtableSlot(pdfDoc, 6);

            for (uint pageIndex = 0; pageIndex < pageCount; pageIndex++)
            {
                ct.ThrowIfCancellationRequested();

                var finalPath = pageCount == 1
                    ? requestedOutputPath
                    : Path.Combine(targetDir, $"{baseName}_sayfa-{pageIndex + 1:D3}.{targetExtension}");

                var tempPath = Path.Combine(targetDir, $".foldway_pdf_{Guid.NewGuid():N}.{targetExtension}");

                nint pdfPage = nint.Zero;
                nint optionsInspectable = nint.Zero;
                nint options = nint.Zero;
                nint outStream = nint.Zero;

                try
                {
                    CheckHr(getPageFn(pdfDoc, pageIndex, &pdfPage), "IPdfDocument.GetPage");

                    // IPdfPage::get_Size (vtable slot 10) -> Windows.Foundation.Size (float Width, float Height) at 96 DIPs/inch
                    var getSizeFn = (delegate* unmanaged[Stdcall]<nint, WinRtSize*, int>)GetVtableSlot(pdfPage, 10);
                    WinRtSize pageSize = default;
                    CheckHr(getSizeFn(pdfPage, &pageSize), "IPdfPage.get_Size");

                    var destWidth = (uint)Math.Clamp(Math.Round(pageSize.Width * dpi / 96.0), 1, 16384);
                    var destHeight = (uint)Math.Clamp(Math.Round(pageSize.Height * dpi / 96.0), 1, 16384);

                    optionsInspectable = ActivateInstance("Windows.Data.Pdf.PdfPageRenderOptions");
                    options = QueryInterface(optionsInspectable, IidIPdfPageRenderOptions);

                    // IPdfPageRenderOptions::put_DestinationWidth (slot 9)
                    var putWidthFn = (delegate* unmanaged[Stdcall]<nint, uint, int>)GetVtableSlot(options, 9);
                    CheckHr(putWidthFn(options, destWidth), "IPdfPageRenderOptions.put_DestinationWidth");

                    // IPdfPageRenderOptions::put_DestinationHeight (slot 11)
                    var putHeightFn = (delegate* unmanaged[Stdcall]<nint, uint, int>)GetVtableSlot(options, 11);
                    CheckHr(putHeightFn(options, destHeight), "IPdfPageRenderOptions.put_DestinationHeight");

                    // IPdfPageRenderOptions::put_BackgroundColor (slot 13) -> opaque white (A=255, R=255, G=255, B=255)
                    var putBgFn = (delegate* unmanaged[Stdcall]<nint, WinRtColor, int>)GetVtableSlot(options, 13);
                    CheckHr(putBgFn(options, new WinRtColor(255, 255, 255, 255)), "IPdfPageRenderOptions.put_BackgroundColor");

                    // IPdfPageRenderOptions::put_IsIgnoringHighContrast (slot 15)
                    var putIgnoreHcFn = (delegate* unmanaged[Stdcall]<nint, byte, int>)GetVtableSlot(options, 15);
                    CheckHr(putIgnoreHcFn(options, 1), "IPdfPageRenderOptions.put_IsIgnoringHighContrast");

                    // IPdfPageRenderOptions::put_BitmapEncoderId (slot 17)
                    var putEncoderFn = (delegate* unmanaged[Stdcall]<nint, Guid, int>)GetVtableSlot(options, 17);
                    CheckHr(putEncoderFn(options, encoderId), "IPdfPageRenderOptions.put_BitmapEncoderId");

                    // CreateRandomAccessStreamOnFile requires the destination file to already exist.
                    using (File.Create(tempPath))
                    {
                    }

                    var outStreamIid = IidIRandomAccessStream;
                    CheckHr(
                        CreateRandomAccessStreamOnFile(tempPath, FileAccessModeReadWrite, in outStreamIid, out outStream),
                        "CreateRandomAccessStreamOnFile(output)");

                    // IPdfPage::RenderWithOptionsToStreamAsync (vtable slot 7)
                    var renderFn = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)GetVtableSlot(pdfPage, 7);
                    nint renderAction = nint.Zero;
                    CheckHr(renderFn(pdfPage, outStream, options, &renderAction), "IPdfPage.RenderWithOptionsToStreamAsync");

                    try
                    {
                        WaitForAsync(renderAction, ct, "RenderWithOptionsToStreamAsync");
                        // IAsyncAction::GetResults (vtable slot 8)
                        var actionResultsFn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtableSlot(renderAction, 8);
                        CheckHr(actionResultsFn(renderAction), "IAsyncAction.GetResults");
                    }
                    finally
                    {
                        CloseAsyncAndRelease(renderAction);
                    }

                    CloseAndRelease(ref outStream);
                    CloseAndRelease(ref pdfPage);

                    File.Move(tempPath, finalPath, overwrite: true);
                    outputFiles.Add(finalPath);
                    totalBytes += new FileInfo(finalPath).Length;
                    onPageRendered?.Invoke((int)pageIndex + 1, (int)pageCount);
                }
                catch
                {
                    CloseAndRelease(ref outStream);
                    CloseAndRelease(ref pdfPage);
                    TryDeleteFile(tempPath);
                    throw;
                }
                finally
                {
                    Release(options);
                    Release(optionsInspectable);
                    CloseAndRelease(ref outStream);
                    CloseAndRelease(ref pdfPage);
                }
            }

            return new RenderSummary(outputFiles[0], outputFiles, (int)pageCount, totalBytes);
        }
        finally
        {
            Release(pdfDoc);
            Release(pdfStatics);
            CloseAndRelease(ref inputStream);
        }
    }

    private static void WaitForAsync(nint asyncObj, CancellationToken ct, string opName)
    {
        var asyncInfo = QueryInterface(asyncObj, IidIAsyncInfo);
        try
        {
            var getStatusFn = (delegate* unmanaged[Stdcall]<nint, int*, int>)GetVtableSlot(asyncInfo, 7);
            var getErrorFn = (delegate* unmanaged[Stdcall]<nint, int*, int>)GetVtableSlot(asyncInfo, 8);
            var cancelFn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtableSlot(asyncInfo, 9);

            var spins = 0;
            while (true)
            {
                int status = 0;
                CheckHr(getStatusFn(asyncInfo, &status), $"IAsyncInfo.get_Status({opName})");

                if (status == AsyncStatusCompleted)
                    return;

                if (status == AsyncStatusCanceled)
                    throw new OperationCanceledException(ct);

                if (status != AsyncStatusStarted)
                {
                    int errorHr = 0;
                    _ = getErrorFn(asyncInfo, &errorHr);
                    var hr = errorHr < 0 ? errorHr : unchecked((int)0x80004005);
                    throw new COMException($"{opName} async failed (0x{hr:X8}).", hr);
                }

                if (ct.IsCancellationRequested)
                {
                    _ = cancelFn(asyncInfo);
                    ct.ThrowIfCancellationRequested();
                }

                if (spins < 16)
                {
                    spins++;
                    Thread.Sleep(1);
                }
                else
                {
                    Thread.Sleep(5);
                }
            }
        }
        finally
        {
            Release(asyncInfo);
        }
    }

    private static void CloseAsyncAndRelease(nint asyncObj)
    {
        if (asyncObj == nint.Zero)
            return;

        try
        {
            var qiFn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtableSlot(asyncObj, 0);
            var infoIid = IidIAsyncInfo;
            nint asyncInfo = nint.Zero;
            if (qiFn(asyncObj, &infoIid, &asyncInfo) >= 0 && asyncInfo != nint.Zero)
            {
                try
                {
                    var closeFn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtableSlot(asyncInfo, 10);
                    _ = closeFn(asyncInfo);
                }
                finally
                {
                    Release(asyncInfo);
                }
            }
        }
        catch
        {
            // Ignore close errors during cleanup.
        }
        finally
        {
            Release(asyncObj);
        }
    }

    private static nint GetActivationFactory(string className, Guid iid)
    {
        var hstr = CreateHString(className);
        try
        {
            CheckHr(RoGetActivationFactory(hstr, in iid, out var factory), $"RoGetActivationFactory({className})");
            return factory;
        }
        finally
        {
            _ = WindowsDeleteString(hstr);
        }
    }

    private static nint ActivateInstance(string className)
    {
        var hstr = CreateHString(className);
        try
        {
            CheckHr(RoActivateInstance(hstr, out var instance), $"RoActivateInstance({className})");
            return instance;
        }
        finally
        {
            _ = WindowsDeleteString(hstr);
        }
    }

    private static nint CreateHString(string value)
    {
        fixed (char* ptr = value)
        {
            CheckHr(WindowsCreateString(ptr, (uint)value.Length, out var hstr), "WindowsCreateString");
            return hstr;
        }
    }

    private static nint QueryInterface(nint obj, Guid iid)
    {
        var qiFn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtableSlot(obj, 0);
        nint result = nint.Zero;
        CheckHr(qiFn(obj, &iid, &result), $"QueryInterface({iid})");
        return result;
    }

    private static void CloseAndRelease(ref nint obj)
    {
        if (obj == nint.Zero)
            return;

        var current = obj;
        obj = nint.Zero;

        try
        {
            var qiFn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtableSlot(current, 0);
            var closableIid = IidIClosable;
            nint closable = nint.Zero;
            if (qiFn(current, &closableIid, &closable) >= 0 && closable != nint.Zero)
            {
                try
                {
                    var closeFn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtableSlot(closable, 6);
                    _ = closeFn(closable);
                }
                finally
                {
                    Release(closable);
                }
            }
        }
        catch
        {
            // Ignore close errors during cleanup.
        }
        finally
        {
            Release(current);
        }
    }

    private static void Release(nint obj)
    {
        if (obj == nint.Zero)
            return;

        var releaseFn = (delegate* unmanaged[Stdcall]<nint, uint>)GetVtableSlot(obj, 2);
        _ = releaseFn(obj);
    }

    private static nint GetVtableSlot(nint comObj, int index)
    {
        var vtable = *(nint**)comObj;
        return vtable[index];
    }

    private static void CheckHr(int hr, string context)
    {
        if (hr < 0)
            throw new COMException($"{context} failed (0x{hr:X8}).", hr);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRtSize
    {
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct WinRtColor(byte a, byte r, byte g, byte b)
    {
        public readonly byte A = a;
        public readonly byte R = r;
        public readonly byte G = g;
        public readonly byte B = b;
    }

    [LibraryImport("combase.dll")]
    private static partial int RoInitialize(int initType);

    [LibraryImport("combase.dll")]
    private static partial void RoUninitialize();

    [LibraryImport("combase.dll")]
    private static partial int WindowsCreateString(char* sourceString, uint length, out nint hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint hstring);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint activatableClassId, in Guid iid, out nint factory);

    [LibraryImport("combase.dll")]
    private static partial int RoActivateInstance(nint activatableClassId, out nint instance);

    [LibraryImport("shcore.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CreateRandomAccessStreamOnFile(
        string filePath,
        uint accessMode,
        in Guid riid,
        out nint stream);
}
