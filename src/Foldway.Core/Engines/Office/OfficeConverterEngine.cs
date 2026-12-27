using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Office;

public sealed partial class OfficeConverterEngine : IBatchConverterEngine
{
    private static readonly HashSet<string> Inputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "docx", "doc", "rtf", "txt", "odt", "html", "htm",
        "pptx", "ppt", "ppsx", "pps", "pptm", "ppsm", "odp",
        "xlsx", "xls", "ods", "csv",
        "pdf"
    };

    private static readonly HashSet<string> Outputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "docx", "rtf", "txt", "odt", "pptx", "ppsx", "odp", "xlsx", "csv"
    };

    private static readonly HashSet<string> WordInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "docx", "doc", "rtf", "txt", "odt", "html", "htm", "pdf"
    };

    private static readonly HashSet<string> WordOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "docx", "rtf", "txt", "odt"
    };

    private static readonly HashSet<string> PowerPointInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pptx", "ppt", "ppsx", "pps", "pptm", "ppsm", "odp"
    };

    private static readonly HashSet<string> PowerPointOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "pptx", "ppsx", "odp"
    };

    private static readonly HashSet<string> ExcelInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "xlsx", "xls", "ods", "csv"
    };

    private static readonly HashSet<string> ExcelOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "xlsx", "csv"
    };

    private readonly JobObjectProcessRunner _runner = new();
    private readonly Func<OfficeInstallationInfo> _locator;

    public OfficeConverterEngine(AppSettings settings)
        : this(() => OfficeLocator.Locate(settings))
    {
    }

    public OfficeConverterEngine(Func<OfficeInstallationInfo> locator)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
    }

    public string Id => "office";
    public string DisplayName => "MS Office / LibreOffice";
    public string Category => "office";
    public ExecutionLane Lane => ExecutionLane.Cpu;
    public IReadOnlySet<string> SupportedInputExtensions => Inputs;
    public IReadOnlySet<string> SupportedOutputExtensions => Outputs;

    public OfficeInstallationInfo Locate() => _locator();

    public bool IsAvailable() => Locate().HasAny;

    public bool SupportsBatch(string targetExtension)
    {
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        return Outputs.Contains(dst);
    }

    public bool CanConvert(string sourceExtension, string targetExtension)
    {
        var info = Locate();
        if (!info.HasAny)
            return false;

        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            return false;

        if (src == "pdf" && dst is "pptx" or "ppsx" or "odp")
            return info.LibreOfficePath is not null;

        if (WordInputs.Contains(src) && WordOutputs.Contains(dst))
            return info.WinWordPath is not null || info.LibreOfficePath is not null;

        if (PowerPointInputs.Contains(src) && PowerPointOutputs.Contains(dst))
            return info.PowerPointPath is not null || info.LibreOfficePath is not null;

        if (ExcelInputs.Contains(src) && ExcelOutputs.Contains(dst))
            return info.ExcelPath is not null || info.LibreOfficePath is not null;

        return false;
    }

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var results = await ConvertBatchAsync(
            [request],
            progress is null
                ? null
                : new Progress<(int Index, ConversionProgress Progress)>(u => progress.Report(u.Progress)),
            ct).ConfigureAwait(false);

        return results[0];
    }

    public async Task<IReadOnlyList<ConversionResult>> ConvertBatchAsync(
        IReadOnlyList<ConversionRequest> requests,
        IProgress<(int Index, ConversionProgress Progress)>? progress,
        CancellationToken ct)
    {
        var info = Locate();
        if (!info.HasAny)
            return requests.Select(_ => new ConversionResult(false, null, "Neither MS Office nor LibreOffice was found.")).ToArray();

        var results = new ConversionResult[requests.Count];
        List<(int Index, ConversionRequest Request)> wordBatch = [];
        List<(int Index, ConversionRequest Request)> pptBatch = [];
        List<(int Index, ConversionRequest Request)> excelBatch = [];
        List<(int Index, ConversionRequest Request)> libreBatch = [];

        for (var i = 0; i < requests.Count; i++)
        {
            var req = requests[i];
            var src = EngineRegistry.NormalizeExtension(req.SourceExtension);
            var dst = EngineRegistry.NormalizeExtension(req.TargetExtension);

            if (!CanConvert(src, dst))
            {
                results[i] = new ConversionResult(false, null, $"Office conversion {src} -> {dst} is not available.");
                continue;
            }

            if (ShouldPreferLibreOffice(src, dst, info))
                libreBatch.Add((i, req));
            else if (WordInputs.Contains(src) && WordOutputs.Contains(dst) && info.WinWordPath is not null)
                wordBatch.Add((i, req));
            else if (PowerPointInputs.Contains(src) && PowerPointOutputs.Contains(dst) && info.PowerPointPath is not null)
                pptBatch.Add((i, req));
            else if (ExcelInputs.Contains(src) && ExcelOutputs.Contains(dst) && info.ExcelPath is not null)
                excelBatch.Add((i, req));
            else if (info.LibreOfficePath is not null)
                libreBatch.Add((i, req));
            else
                results[i] = new ConversionResult(false, null, $"No handler for {src} -> {dst}.");
        }

        if (wordBatch.Count > 0)
            await RunMsOfficeGroupWithFallbackAsync(wordBatch, "Word", info, results, progress, ct).ConfigureAwait(false);

        if (pptBatch.Count > 0)
            await RunMsOfficeGroupWithFallbackAsync(pptBatch, "PowerPoint", info, results, progress, ct).ConfigureAwait(false);

        if (excelBatch.Count > 0)
            await RunMsOfficeGroupWithFallbackAsync(excelBatch, "Excel", info, results, progress, ct).ConfigureAwait(false);

        if (libreBatch.Count > 0 && info.LibreOfficePath is not null)
            await RunLibreOfficeBatchesAsync(info.LibreOfficePath, libreBatch, results, progress, ct).ConfigureAwait(false);

        return results;
    }

    public static List<string> BuildLibreOfficeArguments(
        string userProfileDir,
        string outDir,
        string targetExtension,
        IReadOnlyList<string> inputPaths,
        string? inFilter = null)
    {
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        var profileUri = new Uri(Path.GetFullPath(userProfileDir)).AbsoluteUri;

        List<string> args =
        [
            "--headless",
            "--nologo",
            "--nodefault",
            "--nofirststartwizard",
            $"-env:UserInstallation={profileUri}"
        ];

        if (!string.IsNullOrWhiteSpace(inFilter))
            args.Add($"--infilter={inFilter}");

        var convertToSpec = dst == "ppsx"
            ? "ppsx:Impress MS PowerPoint 2007 XML AutoPlay"
            : dst;

        args.Add("--convert-to");
        args.Add(convertToSpec);
        args.Add("--outdir");
        args.Add(outDir);

        foreach (var path in inputPaths)
            args.Add(path);

        return args;
    }

    private static bool ShouldPreferLibreOffice(string src, string dst, OfficeInstallationInfo info)
    {
        if (info.LibreOfficePath is null)
            return false;

        // OpenDocument sources/targets and PDF->presentation are native to LibreOffice.
        if (src is "odt" or "odp" or "ods" || dst is "odt" or "odp" || (src == "pdf" && dst is "pptx" or "ppsx" or "odp"))
            return true;

        if (WordInputs.Contains(src) && WordOutputs.Contains(dst))
            return info.WinWordPath is null;

        if (PowerPointInputs.Contains(src) && PowerPointOutputs.Contains(dst))
            return info.PowerPointPath is null;

        if (ExcelInputs.Contains(src) && ExcelOutputs.Contains(dst))
            return info.ExcelPath is null;

        return true;
    }

    private async Task RunMsOfficeGroupWithFallbackAsync(
        List<(int Index, ConversionRequest Request)> group,
        string appKind,
        OfficeInstallationInfo info,
        ConversionResult[] results,
        IProgress<(int Index, ConversionProgress Progress)>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(Math.Clamp(60 + (group.Count * 30), 90, 600));
        var guardedProcesses = appKind switch
        {
            "Word" => new[] { "WINWORD" },
            "PowerPoint" => new[] { "POWERPNT" },
            _ => new[] { "EXCEL" }
        };

        try
        {
            foreach (var (idx, _) in group)
                progress?.Report((idx, new ConversionProgress(15, $"MS {appKind}")));

            var groupResults = await NativeComDispatch.RunOnStaThreadAsync(
                () => ExecuteMsOfficeComBatch(appKind, group, progress, ct),
                timeout,
                guardedProcesses,
                ct).ConfigureAwait(false);

            sw.Stop();
            for (var i = 0; i < group.Count; i++)
                results[group[i].Index] = groupResults[i];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (info.LibreOfficePath is not null)
            {
                await RunLibreOfficeBatchesAsync(info.LibreOfficePath, group, results, progress, ct).ConfigureAwait(false);
                return;
            }

            sw.Stop();
            foreach (var (idx, _) in group)
            {
                if (results[idx] is null)
                    results[idx] = new ConversionResult(false, null, ex.Message, sw.Elapsed);
            }
        }
    }

    private static ConversionResult[] ExecuteMsOfficeComBatch(
        string appKind,
        List<(int Index, ConversionRequest Request)> group,
        IProgress<(int Index, ConversionProgress Progress)>? progress,
        CancellationToken ct)
    {
        var outputs = new ConversionResult[group.Count];
        var progId = appKind switch
        {
            "Word" => "Word.Application",
            "PowerPoint" => "PowerPoint.Application",
            _ => "Excel.Application"
        };

        var needsPdfWarningSuppression =
            appKind == "Word" &&
            group.Any(g => string.Equals(
                EngineRegistry.NormalizeExtension(g.Request.SourceExtension),
                "pdf",
                StringComparison.OrdinalIgnoreCase));

        using var pdfWarningGuard = needsPdfWarningSuppression ? WordPdfWarningSuppressor.Acquire() : null;
        using var app = NativeComDispatch.ComDispatchObject.CreateFromProgId(progId);
        if (appKind is "Word" or "Excel")
        {
            TrySetProperty(app, "Visible", NativeComDispatch.ComArg.FromBool(false));
            TrySetProperty(app, "DisplayAlerts",
                appKind == "Word"
                    ? NativeComDispatch.ComArg.FromInt(0)
                    : NativeComDispatch.ComArg.FromBool(false));
        }
        else if (appKind == "PowerPoint")
        {
            TrySetProperty(app, "DisplayAlerts", NativeComDispatch.ComArg.FromInt(1)); // ppAlertsNone
            TrySetProperty(app, "AutomationSecurity", NativeComDispatch.ComArg.FromInt(3)); // msoAutomationSecurityForceDisable
        }
        if (appKind == "Excel")
            TrySetProperty(app, "ScreenUpdating", NativeComDispatch.ComArg.FromBool(false));

        try
        {
            using var collectionVal = app.GetProperty(appKind switch
            {
                "Word" => "Documents",
                "PowerPoint" => "Presentations",
                _ => "Workbooks"
            });
            using var collection = collectionVal.AsDispatch();

            for (var i = 0; i < group.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (jobIdx, req) = group[i];
                var sw = Stopwatch.StartNew();

                try
                {
                    var outDir = Path.GetDirectoryName(req.OutputPath);
                    if (!string.IsNullOrEmpty(outDir))
                        Directory.CreateDirectory(outDir);

                    var src = EngineRegistry.NormalizeExtension(req.SourceExtension);
                    var dst = EngineRegistry.NormalizeExtension(req.TargetExtension);
                    var tempOut = Path.Combine(outDir ?? Path.GetTempPath(), $".foldway_office_{Guid.NewGuid():N}.{dst}");

                    progress?.Report((jobIdx, new ConversionProgress(45, $"MS {appKind}")));

                    if (appKind == "Word")
                        ConvertWithWord(collection, req.InputPath, src, tempOut, dst);
                    else if (appKind == "PowerPoint")
                        ConvertWithPowerPoint(collection, req.InputPath, tempOut, dst);
                    else
                        ConvertWithExcel(collection, req.InputPath, tempOut, dst);

                    if (!File.Exists(tempOut))
                    {
                        outputs[i] = new ConversionResult(false, null, $"MS {appKind} produced no output file.");
                        continue;
                    }

                    File.Move(tempOut, req.OutputPath, overwrite: true);
                    sw.Stop();
                    progress?.Report((jobIdx, new ConversionProgress(100, "Done")));
                    outputs[i] = new ConversionResult(true, req.OutputPath, null, sw.Elapsed, new FileInfo(req.OutputPath).Length);
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    outputs[i] = new ConversionResult(false, null, ex.Message, sw.Elapsed);
                }
            }
        }
        finally
        {
            try
            {
                using var _ = appKind == "Word"
                    ? app.InvokeMethod("Quit", NativeComDispatch.ComArg.FromBool(false))
                    : app.InvokeMethod("Quit");
            }
            catch
            {
                // Ignore Quit errors during cleanup.
            }
        }

        return outputs;
    }

    private static void ConvertWithWord(
        NativeComDispatch.ComDispatchObject documents,
        string inputPath,
        string srcExt,
        string tempOutputPath,
        string dstExt)
    {
        const int msoEncodingUtf8 = 65001;
        var useUtf8Input = srcExt is "txt" or "html" or "htm" && IsUtf8TextFile(inputPath);

        using var docVal = useUtf8Input
            ? documents.InvokeMethod(
                "Open",
                NativeComDispatch.ComArg.FromString(inputPath),
                NativeComDispatch.ComArg.FromBool(false), // ConfirmConversions
                NativeComDispatch.ComArg.FromBool(true),  // ReadOnly
                NativeComDispatch.ComArg.FromBool(false), // AddToRecentFiles
                NativeComDispatch.ComArg.Missing(),       // PasswordDocument
                NativeComDispatch.ComArg.Missing(),       // PasswordTemplate
                NativeComDispatch.ComArg.Missing(),       // Revert
                NativeComDispatch.ComArg.Missing(),       // WritePasswordDocument
                NativeComDispatch.ComArg.Missing(),       // WritePasswordTemplate
                NativeComDispatch.ComArg.Missing(),       // Format
                NativeComDispatch.ComArg.FromInt(msoEncodingUtf8)) // Encoding = msoEncodingUTF8
            : documents.InvokeMethod(
                "Open",
                NativeComDispatch.ComArg.FromString(inputPath),
                NativeComDispatch.ComArg.FromBool(false), // ConfirmConversions
                NativeComDispatch.ComArg.FromBool(true),  // ReadOnly
                NativeComDispatch.ComArg.FromBool(false)); // AddToRecentFiles
        using var doc = docVal.AsDispatch();

        try
        {
            switch (dstExt)
            {
                case "docx":
                {
                    using var _ = doc.InvokeMethod(
                        "SaveAs2",
                        NativeComDispatch.ComArg.FromString(tempOutputPath),
                        NativeComDispatch.ComArg.FromInt(16)); // wdFormatDocumentDefault
                    break;
                }
                case "rtf":
                {
                    using var _ = doc.InvokeMethod(
                        "SaveAs2",
                        NativeComDispatch.ComArg.FromString(tempOutputPath),
                        NativeComDispatch.ComArg.FromInt(6)); // wdFormatRTF
                    break;
                }
                case "odt":
                {
                    using var _ = doc.InvokeMethod(
                        "SaveAs2",
                        NativeComDispatch.ComArg.FromString(tempOutputPath),
                        NativeComDispatch.ComArg.FromInt(23)); // wdFormatOpenDocumentText
                    break;
                }
                case "txt":
                {
                    using var _ = doc.InvokeMethod(
                        "SaveAs2",
                        NativeComDispatch.ComArg.FromString(tempOutputPath),
                        NativeComDispatch.ComArg.FromInt(7),      // wdFormatEncodedText
                        NativeComDispatch.ComArg.Missing(),       // LockComments
                        NativeComDispatch.ComArg.Missing(),       // Password
                        NativeComDispatch.ComArg.FromBool(false), // AddToRecentFiles
                        NativeComDispatch.ComArg.Missing(),       // WritePassword
                        NativeComDispatch.ComArg.Missing(),       // ReadOnlyRecommended
                        NativeComDispatch.ComArg.Missing(),       // EmbedTrueTypeFonts
                        NativeComDispatch.ComArg.Missing(),       // SaveNativePictureFormat
                        NativeComDispatch.ComArg.Missing(),       // SaveFormsData
                        NativeComDispatch.ComArg.Missing(),       // SaveAsAOCELetter
                        NativeComDispatch.ComArg.FromInt(msoEncodingUtf8)); // Encoding = msoEncodingUTF8
                    break;
                }
                default:
                {
                    using var _ = doc.InvokeMethod(
                        "ExportAsFixedFormat",
                        NativeComDispatch.ComArg.FromString(tempOutputPath),
                        NativeComDispatch.ComArg.FromInt(17)); // wdExportFormatPDF
                    break;
                }
            }
        }
        finally
        {
            try
            {
                using var _ = doc.InvokeMethod("Close", NativeComDispatch.ComArg.FromInt(0)); // wdDoNotSaveChanges
            }
            catch
            {
                // Ignore close error.
            }
        }

        if (dstExt == "txt" && File.Exists(tempOutputPath))
        {
            var text = File.ReadAllText(tempOutputPath, Encoding.UTF8);
            File.WriteAllText(tempOutputPath, text, new UTF8Encoding(false));
        }
    }

    private static bool IsUtf8TextFile(string filePath)
    {
        try
        {
            var bytes = File.ReadAllBytes(filePath);
            if (bytes.Length >= 2 &&
                ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
                return false; // UTF-16 BOM

            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            _ = strictUtf8.GetString(bytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ConvertWithPowerPoint(
        NativeComDispatch.ComDispatchObject presentations,
        string inputPath,
        string tempOutputPath,
        string dstExt)
    {
        using var presVal = presentations.InvokeMethod(
            "Open",
            NativeComDispatch.ComArg.FromString(inputPath),
            NativeComDispatch.ComArg.FromInt(-1), // ReadOnly = msoTrue
            NativeComDispatch.ComArg.FromInt(0),  // Untitled = msoFalse
            NativeComDispatch.ComArg.FromInt(0)); // WithWindow = msoFalse
        using var pres = presVal.AsDispatch();

        try
        {
            var saveFormat = dstExt switch
            {
                "pptx" => 24, // ppSaveAsOpenXMLPresentation
                "ppsx" => 28, // ppSaveAsOpenXMLShow
                "odp" => 35,  // ppSaveAsOpenDocumentPresentation
                _ => 32       // ppSaveAsPDF
            };
            using var _ = pres.InvokeMethod(
                "SaveAs",
                NativeComDispatch.ComArg.FromString(tempOutputPath),
                NativeComDispatch.ComArg.FromInt(saveFormat));
        }
        finally
        {
            try
            {
                using var _ = pres.InvokeMethod("Close");
            }
            catch
            {
                // Ignore close error.
            }
        }
    }

    private static void ConvertWithExcel(
        NativeComDispatch.ComDispatchObject workbooks,
        string inputPath,
        string tempOutputPath,
        string dstExt)
    {
        using var wbVal = workbooks.InvokeMethod(
            "Open",
            NativeComDispatch.ComArg.FromString(inputPath),
            NativeComDispatch.ComArg.FromInt(0),     // UpdateLinks
            NativeComDispatch.ComArg.FromBool(true)); // ReadOnly
        using var wb = wbVal.AsDispatch();

        try
        {
            switch (dstExt)
            {
                case "xlsx":
                {
                    using var _ = wb.InvokeMethod(
                        "SaveAs",
                        NativeComDispatch.ComArg.FromString(tempOutputPath),
                        NativeComDispatch.ComArg.FromInt(51)); // xlOpenXMLWorkbook
                    break;
                }
                case "csv":
                {
                    using var _ = wb.InvokeMethod(
                        "SaveAs",
                        NativeComDispatch.ComArg.FromString(tempOutputPath),
                        NativeComDispatch.ComArg.FromInt(62)); // xlCSVUTF8
                    break;
                }
                default:
                {
                    using var _ = wb.InvokeMethod(
                        "ExportAsFixedFormat",
                        NativeComDispatch.ComArg.FromInt(0), // xlTypePDF
                        NativeComDispatch.ComArg.FromString(tempOutputPath));
                    break;
                }
            }
        }
        finally
        {
            try
            {
                using var _ = wb.InvokeMethod("Close", NativeComDispatch.ComArg.FromBool(false));
            }
            catch
            {
                // Ignore close error.
            }
        }
    }

    private async Task RunLibreOfficeBatchesAsync(
        string sofficeExe,
        List<(int Index, ConversionRequest Request)> items,
        ConversionResult[] results,
        IProgress<(int Index, ConversionProgress Progress)>? progress,
        CancellationToken ct)
    {
        // Group by (TargetExtension, InFilter) so one headless LibreOffice call handles all matching files.
        var groups = items.GroupBy(item =>
        {
            var src = EngineRegistry.NormalizeExtension(item.Request.SourceExtension);
            var dst = EngineRegistry.NormalizeExtension(item.Request.TargetExtension);
            var inFilter = (src, dst) switch
            {
                ("pdf", "docx" or "rtf" or "txt" or "odt") => "writer_pdf_import",
                ("pdf", "pptx" or "ppsx" or "odp") => "impress_pdf_import",
                _ => null
            };
            return (dst, inFilter);
        });

        foreach (var group in groups)
        {
            var groupList = group.ToList();
            var targetExt = group.Key.dst;
            var inFilter = group.Key.inFilter;

            var sw = Stopwatch.StartNew();
            var tempRoot = Path.Combine(Path.GetTempPath(), "Foldway", $"lo_{Guid.NewGuid():N}");
            var profileDir = Path.Combine(tempRoot, "profile");
            var stageInDir = Path.Combine(tempRoot, "in");
            var stageOutDir = Path.Combine(tempRoot, "out");
            Directory.CreateDirectory(profileDir);
            Directory.CreateDirectory(stageInDir);
            Directory.CreateDirectory(stageOutDir);

            try
            {
                // Copy inputs to unique names so duplicate file stems never collide in --outdir.
                var stagedInputs = new List<string>(groupList.Count);
                var expectedOutputs = new List<string>(groupList.Count);
                for (var i = 0; i < groupList.Count; i++)
                {
                    var (idx, req) = groupList[i];
                    var srcExt = EngineRegistry.NormalizeExtension(req.SourceExtension);
                    var uniqueStem = $"item_{i:D4}";
                    var stagedIn = Path.Combine(stageInDir, $"{uniqueStem}.{srcExt}");
                    File.Copy(req.InputPath, stagedIn, overwrite: true);
                    stagedInputs.Add(stagedIn);
                    expectedOutputs.Add(Path.Combine(stageOutDir, $"{uniqueStem}.{targetExt}"));
                    progress?.Report((idx, new ConversionProgress(20, "LibreOffice")));
                }

                var args = BuildLibreOfficeArguments(profileDir, stageOutDir, targetExt, stagedInputs, inFilter);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(60 + (groupList.Count * 30), 90, 600)));

                var run = await _runner.RunAsync(sofficeExe, args, tempRoot, ct: timeoutCts.Token).ConfigureAwait(false);
                sw.Stop();

                for (var i = 0; i < groupList.Count; i++)
                {
                    var (idx, req) = groupList[i];
                    var produced = expectedOutputs[i];
                    if (run.ExitCode == 0 && File.Exists(produced))
                    {
                        var outDir = Path.GetDirectoryName(req.OutputPath);
                        if (!string.IsNullOrEmpty(outDir))
                            Directory.CreateDirectory(outDir);

                        File.Move(produced, req.OutputPath, overwrite: true);
                        progress?.Report((idx, new ConversionProgress(100, "Done")));
                        results[idx] = new ConversionResult(true, req.OutputPath, null, sw.Elapsed, new FileInfo(req.OutputPath).Length);
                    }
                    else
                    {
                        var err = string.IsNullOrWhiteSpace(run.StandardError)
                            ? $"LibreOffice conversion failed (exit code {run.ExitCode})."
                            : run.StandardError;
                        results[idx] = new ConversionResult(false, null, err, sw.Elapsed);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                sw.Stop();
                foreach (var (idx, _) in groupList)
                    results[idx] = new ConversionResult(false, null, "LibreOffice process timed out.", sw.Elapsed);
            }
            finally
            {
                TryDeleteDirectory(tempRoot);
            }
        }
    }

    private static void TrySetProperty(NativeComDispatch.ComDispatchObject target, string propertyName, NativeComDispatch.ComArg value)
    {
        try
        {
            target.SetProperty(propertyName, value);
        }
        catch
        {
            // Some Office editions disallow setting specific UI properties.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed partial class WordPdfWarningSuppressor : IDisposable
    {
        private static readonly nint HkeyCurrentUser = unchecked((nint)0x80000001);
        private const uint KeyQueryValue = 0x0001;
        private const uint KeySetValue = 0x0002;
        private const uint KeyWrite = 0x20006;
        private const uint RegDword = 4;
        private const uint RrfRtRegDword = 0x00000010;
        private const string ValueName = "DisableConvertPdfWarning";

        private readonly List<(string SubKey, bool Existed, uint PreviousValue)> _backups = [];

        private WordPdfWarningSuppressor()
        {
        }

        public static WordPdfWarningSuppressor Acquire()
        {
            var suppressor = new WordPdfWarningSuppressor();
            if (!OperatingSystem.IsWindows())
                return suppressor;

            suppressor.ApplyToKey(@"Software\Microsoft\Office\16.0\Word\Options", createIfMissing: true);
            suppressor.ApplyToKey(@"Software\Microsoft\Office\15.0\Word\Options", createIfMissing: false);
            return suppressor;
        }

        private void ApplyToKey(string subKey, bool createIfMissing)
        {
            nint keyHandle = nint.Zero;
            var status = createIfMissing
                ? RegCreateKeyExW(HkeyCurrentUser, subKey, 0, null, 0, KeyQueryValue | KeySetValue, nint.Zero, out keyHandle, out _)
                : RegOpenKeyExW(HkeyCurrentUser, subKey, 0, KeyQueryValue | KeySetValue, out keyHandle);

            if (status != 0 || keyHandle == nint.Zero)
                return;

            try
            {
                var existed = TryReadDword(keyHandle, out var prev);
                if (existed && prev == 1)
                    return;

                if (WriteDword(keyHandle, 1))
                    _backups.Add((subKey, existed, prev));
            }
            finally
            {
                _ = RegCloseKey(keyHandle);
            }
        }

        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
                return;

            foreach (var (subKey, existed, prev) in _backups)
            {
                if (RegOpenKeyExW(HkeyCurrentUser, subKey, 0, KeyWrite, out var keyHandle) != 0 || keyHandle == nint.Zero)
                    continue;

                try
                {
                    if (existed)
                        _ = WriteDword(keyHandle, prev);
                    else
                        _ = RegDeleteValueW(keyHandle, ValueName);
                }
                finally
                {
                    _ = RegCloseKey(keyHandle);
                }
            }
        }

        private static bool TryReadDword(nint keyHandle, out uint value)
        {
            uint data = 0;
            uint size = sizeof(uint);
            int status;
            unsafe
            {
                status = RegGetValueW(keyHandle, null, ValueName, RrfRtRegDword, out _, (nint)(&data), ref size);
            }

            value = data;
            return status == 0;
        }

        private static bool WriteDword(nint keyHandle, uint value)
        {
            unsafe
            {
                return RegSetValueExW(keyHandle, ValueName, 0, RegDword, (nint)(&value), sizeof(uint)) == 0;
            }
        }

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegCreateKeyExW(
            nint hKey,
            string lpSubKey,
            uint reserved,
            string? lpClass,
            uint dwOptions,
            uint samDesired,
            nint lpSecurityAttributes,
            out nint phkResult,
            out uint lpdwDisposition);

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegOpenKeyExW(
            nint hKey,
            string lpSubKey,
            uint ulOptions,
            uint samDesired,
            out nint phkResult);

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegGetValueW(
            nint hkey,
            string? lpSubKey,
            string? lpValue,
            uint dwFlags,
            out uint pdwType,
            nint pvData,
            ref uint pcbData);

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegSetValueExW(
            nint hKey,
            string? lpValueName,
            uint reserved,
            uint dwType,
            nint lpData,
            uint cbData);

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegDeleteValueW(nint hKey, string lpValueName);

        [LibraryImport("advapi32.dll")]
        private static partial int RegCloseKey(nint hKey);
    }
}
