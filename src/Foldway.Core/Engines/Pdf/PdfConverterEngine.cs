using System.Diagnostics;
using System.Globalization;
using Foldway.Core.Abstractions;
using Foldway.Core.Engines.Image;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Pdf;

public sealed class PdfConverterEngine : IConverterEngine
{
    private static readonly HashSet<string> NativeImageInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "bmp"
    };

    private static readonly HashSet<string> VipsBridgeImageInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "webp", "avif", "heic", "heif", "gif", "jxl", "jp2", "ico", "svg", "tiff", "tif"
    };

    private static readonly HashSet<string> AllInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "png", "jpg", "jpeg", "bmp", "webp", "avif", "heic", "heif", "gif", "jxl", "jp2", "ico", "svg", "tiff", "tif"
    };

    private static readonly HashSet<string> PdfImageOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg"
    };

    private static readonly HashSet<string> Outputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "png", "jpg"
    };

    private readonly JobObjectProcessRunner _runner = new();
    private readonly Func<string?> _qpdfResolver;
    private readonly LibvipsConverterEngine? _libvipsEngine;

    public PdfConverterEngine(EngineManager engineManager, LibvipsConverterEngine? libvipsEngine = null)
        : this(() => engineManager.ResolveExecutable("qpdf", "qpdf.exe"), libvipsEngine)
    {
    }

    public PdfConverterEngine(Func<string?> qpdfResolver, LibvipsConverterEngine? libvipsEngine = null)
    {
        _qpdfResolver = qpdfResolver ?? throw new ArgumentNullException(nameof(qpdfResolver));
        _libvipsEngine = libvipsEngine;
    }

    public string Id => "qpdf";
    public string DisplayName => "qpdf & Native Image→PDF";
    public string Category => "pdf";
    public ExecutionLane Lane => ExecutionLane.Cpu;
    public IReadOnlySet<string> SupportedInputExtensions => AllInputs;
    public IReadOnlySet<string> SupportedOutputExtensions => Outputs;

    public string? ResolvedQpdfPath => _qpdfResolver();
    public bool IsQpdfAvailable => ResolvedQpdfPath is not null;

    // Native Image-to-PDF writer has zero external dependencies and is always ready.
    public bool IsAvailable() => true;

    public bool CanConvert(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);

        if (src == "pdf" && PdfImageOutputs.Contains(dst))
            return WindowsPdfRenderer.IsSupported() || _libvipsEngine?.IsAvailable() == true;

        if (dst != "pdf")
            return false;

        if (src == "pdf")
            return IsQpdfAvailable;

        if (NativeImageInputs.Contains(src))
            return true;

        if (VipsBridgeImageInputs.Contains(src))
            return _libvipsEngine?.IsAvailable() == true;

        return false;
    }

    public bool SupportsFormatPair(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);

        if (src == "pdf" && PdfImageOutputs.Contains(dst))
            return true;

        return dst == "pdf" &&
               (src == "pdf" || NativeImageInputs.Contains(src) || VipsBridgeImageInputs.Contains(src));
    }

    public string? GetRequiredDownloadableEngineId(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);

        if (src == "pdf" && PdfImageOutputs.Contains(dst))
            return WindowsPdfRenderer.IsSupported() || _libvipsEngine?.IsAvailable() == true ? null : "libvips";

        if (dst != "pdf")
            return null;

        if (src == "pdf" && !IsQpdfAvailable)
            return "qpdf";

        if (VipsBridgeImageInputs.Contains(src) && _libvipsEngine?.IsAvailable() != true)
            return "libvips";

        return null;
    }

    public static List<string> BuildCompressArguments(string inputPath, string outputPath)
        =>
        [
            "--object-streams=generate",
            "--compress-streams=y",
            "--recompress-flate",
            "--compression-level=9",
            "--linearize",
            inputPath,
            outputPath
        ];

    public static List<string> BuildMergeArguments(IReadOnlyList<string> inputPaths, string outputPath)
    {
        List<string> args = ["--empty", "--pages"];
        args.AddRange(inputPaths);
        args.Add("--");
        args.Add(outputPath);
        return args;
    }

    public static List<string> BuildSplitRangeArguments(string inputPath, string pageRange, string outputPath)
        => [inputPath, "--pages", ".", pageRange.Trim(), "--", outputPath];

    public static List<string> BuildSplitAllArguments(string inputPath, string outputPattern)
        => ["--split-pages=1", inputPath, outputPattern];

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var srcExt = EngineRegistry.NormalizeExtension(request.SourceExtension);
        var dstExt = EngineRegistry.NormalizeExtension(request.TargetExtension);
        var operation = request.Options is not null &&
                        request.Options.TryGetValue("pdfOperation", out var op)
            ? op.Trim().ToLowerInvariant()
            : string.Empty;

        if (srcExt == "pdf" && PdfImageOutputs.Contains(dstExt))
            return await ConvertPdfToImagesAsync(request, dstExt, progress, sw, ct).ConfigureAwait(false);

        if (srcExt != "pdf" && operation != "merge")
            return await ConvertImagesToPdfAsync(request, progress, sw, ct).ConfigureAwait(false);

        var qpdf = ResolvedQpdfPath;
        if (qpdf is null)
            return new ConversionResult(false, null, "qpdf.exe could not be located.");

        var outDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        if (operation == "merge")
        {
            var inputs = ParseInputPaths(request);
            if (inputs.Count < 2)
                return new ConversionResult(false, null, "At least two PDF files are required to merge.");

            return await RunQpdfSingleOutputAsync(qpdf, BuildMergeArguments, inputs, request.OutputPath, "Merging PDFs", progress, sw, ct)
                .ConfigureAwait(false);
        }

        if (string.Equals(request.PresetId, "pdf-split", StringComparison.OrdinalIgnoreCase) || operation == "split")
        {
            var pageRange = request.Options is not null &&
                            request.Options.TryGetValue("pageRange", out var rawRange)
                ? rawRange.Trim()
                : string.Empty;

            if (!string.IsNullOrWhiteSpace(pageRange))
            {
                return await RunQpdfSingleOutputAsync(
                    qpdf,
                    (list, outFile) => BuildSplitRangeArguments(list[0], pageRange, outFile),
                    [request.InputPath],
                    request.OutputPath,
                    "Splitting PDF",
                    progress,
                    sw,
                    ct).ConfigureAwait(false);
            }

            return await SplitAllPagesAsync(qpdf, request.InputPath, request.OutputPath, progress, sw, ct)
                .ConfigureAwait(false);
        }

        // Default PDF -> PDF operation: compress/optimize.
        return await RunQpdfSingleOutputAsync(
            qpdf,
            (list, outFile) => BuildCompressArguments(list[0], outFile),
            [request.InputPath],
            request.OutputPath,
            "Compressing PDF",
            progress,
            sw,
            ct).ConfigureAwait(false);
    }

    private async Task<ConversionResult> ConvertPdfToImagesAsync(
        ConversionRequest request,
        string dstExt,
        IProgress<ConversionProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var dpi = ParseClampedInt(request.Options, "dpi", defaultValue: 150, min: 72, max: 600);
        var hasExplicitQuality = request.Options is not null && request.Options.ContainsKey("quality");
        var quality = ParseClampedInt(request.Options, "quality", defaultValue: 90, min: 1, max: 100);
        var vipsExe = _libvipsEngine?.ResolvedExecutablePath;

        Exception? winRtError = null;

        if (WindowsPdfRenderer.IsSupported())
        {
            try
            {
                progress?.Report(new ConversionProgress(10, "Rendering PDF"));

                // When an explicit JPEG quality is requested and libvips is installed, render lossless PNG first
                // via Windows.Data.Pdf then encode JPEG at the exact requested quality without double lossy compression.
                if (dstExt == "jpg" && hasExplicitQuality && vipsExe is not null)
                {
                    var tempStageDir = Path.Combine(Path.GetTempPath(), "Foldway", $"pdfimg_{Guid.NewGuid():N}");
                    try
                    {
                        Directory.CreateDirectory(tempStageDir);
                        var baseName = Path.GetFileNameWithoutExtension(request.OutputPath);
                        var stagedReqOut = Path.Combine(tempStageDir, $"{baseName}.png");

                        var rendered = await WindowsPdfRenderer.RenderPdfAsync(
                            request.InputPath,
                            stagedReqOut,
                            "png",
                            dpi,
                            (done, total) =>
                            {
                                var pct = 10 + (done * 55.0 / Math.Max(1, total));
                                progress?.Report(new ConversionProgress(pct, $"Page {done}/{total}"));
                            },
                            ct).ConfigureAwait(false);

                        return await EncodeStagedPngsToJpegAsync(
                            vipsExe,
                            rendered.OutputFiles,
                            request.OutputPath,
                            quality,
                            progress,
                            sw,
                            ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        TryDeleteDirectory(tempStageDir);
                    }
                }

                var summary = await WindowsPdfRenderer.RenderPdfAsync(
                    request.InputPath,
                    request.OutputPath,
                    dstExt,
                    dpi,
                    (done, total) =>
                    {
                        var pct = 10 + (done * 85.0 / Math.Max(1, total));
                        progress?.Report(new ConversionProgress(pct, $"Page {done}/{total}"));
                    },
                    ct).ConfigureAwait(false);

                sw.Stop();
                progress?.Report(new ConversionProgress(100, "Done"));
                return new ConversionResult(true, summary.PrimaryOutputPath, null, sw.Elapsed, summary.TotalBytes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                winRtError = ex;
            }
        }

        if (vipsExe is not null)
        {
            return await ConvertPdfToImagesWithLibvipsAsync(
                vipsExe,
                request.InputPath,
                request.OutputPath,
                dstExt,
                dpi,
                quality,
                progress,
                sw,
                ct).ConfigureAwait(false);
        }

        return new ConversionResult(
            false,
            null,
            winRtError is not null
                ? $"Windows PDF rendering failed ({winRtError.Message}) and libvips is not installed."
                : "Windows.Data.Pdf is unavailable and libvips is not installed.");
    }

    private async Task<ConversionResult> EncodeStagedPngsToJpegAsync(
        string vipsExe,
        IReadOnlyList<string> stagedPngs,
        string requestedOutputPath,
        int quality,
        IProgress<ConversionProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var outDir = Path.GetDirectoryName(requestedOutputPath) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(outDir);

        var baseName = Path.GetFileNameWithoutExtension(requestedOutputPath);
        var targetDir = stagedPngs.Count == 1 ? outDir : Path.Combine(outDir, $"{baseName}_pages");
        Directory.CreateDirectory(targetDir);

        string? primaryOutput = null;
        long totalBytes = 0;

        for (var i = 0; i < stagedPngs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var finalPath = stagedPngs.Count == 1
                ? requestedOutputPath
                : Path.Combine(targetDir, $"{baseName}_sayfa-{i + 1:D3}.jpg");
            var tempPath = Path.Combine(targetDir, $".foldway_pdfjpg_{Guid.NewGuid():N}.jpg");

            try
            {
                var run = await _runner.RunAsync(
                    vipsExe,
                    ["copy", stagedPngs[i], $"{tempPath}[Q={quality}]"],
                    targetDir,
                    ct: ct).ConfigureAwait(false);

                if (run.ExitCode != 0 || !File.Exists(tempPath))
                {
                    return new ConversionResult(false, null,
                        string.IsNullOrWhiteSpace(run.StandardError)
                            ? $"libvips JPEG encoding failed (exit code {run.ExitCode})."
                            : run.StandardError);
                }

                File.Move(tempPath, finalPath, overwrite: true);
                primaryOutput ??= finalPath;
                totalBytes += new FileInfo(finalPath).Length;

                var pct = 65 + ((i + 1) * 30.0 / Math.Max(1, stagedPngs.Count));
                progress?.Report(new ConversionProgress(pct, $"Encoding {i + 1}/{stagedPngs.Count}"));
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        sw.Stop();
        progress?.Report(new ConversionProgress(100, "Done"));
        return new ConversionResult(true, primaryOutput, null, sw.Elapsed, totalBytes);
    }

    private async Task<ConversionResult> ConvertPdfToImagesWithLibvipsAsync(
        string vipsExe,
        string inputPdfPath,
        string requestedOutputPath,
        string dstExt,
        int dpi,
        int quality,
        IProgress<ConversionProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        progress?.Report(new ConversionProgress(10, "Inspecting PDF (libvips)"));

        var pageCount = await TryGetPdfPageCountWithVipsHeaderAsync(vipsExe, inputPdfPath, ct).ConfigureAwait(false);
        var outDir = Path.GetDirectoryName(requestedOutputPath) ?? Path.GetDirectoryName(inputPdfPath) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(outDir);

        var baseName = Path.GetFileNameWithoutExtension(requestedOutputPath);
        var saveSuffix = dstExt == "jpg" ? $"[Q={quality}]" : string.Empty;
        var dpiArg = dpi.ToString(CultureInfo.InvariantCulture);

        if (pageCount == 1)
        {
            var tempPath = Path.Combine(outDir, $".foldway_vips_pdf_{Guid.NewGuid():N}.{dstExt}");
            try
            {
                var run = await _runner.RunAsync(
                    vipsExe,
                    ["pdfload", inputPdfPath, $"{tempPath}{saveSuffix}", "--page", "0", "--dpi", dpiArg],
                    outDir,
                    ct: ct).ConfigureAwait(false);

                if (run.ExitCode != 0 || !File.Exists(tempPath))
                {
                    return new ConversionResult(false, null,
                        string.IsNullOrWhiteSpace(run.StandardError)
                            ? $"libvips pdfload failed (exit code {run.ExitCode})."
                            : run.StandardError);
                }

                File.Move(tempPath, requestedOutputPath, overwrite: true);
                sw.Stop();
                progress?.Report(new ConversionProgress(100, "Done"));
                return new ConversionResult(true, requestedOutputPath, null, sw.Elapsed, new FileInfo(requestedOutputPath).Length);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        // Known multi-page (>1) or unknown page count (0): render sequentially into a staging folder first,
        // then place directly at requestedOutputPath if only 1 page existed, or into {baseName}_pages/ if >1.
        var tempStageDir = Path.Combine(Path.GetTempPath(), "Foldway", $"vipspdf_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStageDir);

        try
        {
            var renderedPages = new List<string>();
            var maxPages = pageCount > 0 ? pageCount : 10000;

            for (var i = 0; i < maxPages; i++)
            {
                ct.ThrowIfCancellationRequested();

                var stagedPage = Path.Combine(tempStageDir, $"page_{i + 1:D4}.{dstExt}");
                var run = await _runner.RunAsync(
                    vipsExe,
                    ["pdfload", inputPdfPath, $"{stagedPage}{saveSuffix}", "--page", i.ToString(CultureInfo.InvariantCulture), "--dpi", dpiArg],
                    tempStageDir,
                    ct: ct).ConfigureAwait(false);

                if (run.ExitCode != 0 || !File.Exists(stagedPage))
                {
                    if (i == 0)
                    {
                        return new ConversionResult(false, null,
                            string.IsNullOrWhiteSpace(run.StandardError)
                                ? $"libvips pdfload failed (exit code {run.ExitCode})."
                                : run.StandardError);
                    }

                    break;
                }

                renderedPages.Add(stagedPage);

                if (pageCount > 0)
                {
                    var pct = 15 + ((i + 1) * 80.0 / pageCount);
                    progress?.Report(new ConversionProgress(pct, $"Page {i + 1}/{pageCount}"));
                }
            }

            if (renderedPages.Count == 0)
                return new ConversionResult(false, null, "PDF contains no renderable pages.");

            if (renderedPages.Count == 1)
            {
                File.Move(renderedPages[0], requestedOutputPath, overwrite: true);
                sw.Stop();
                progress?.Report(new ConversionProgress(100, "Done"));
                return new ConversionResult(true, requestedOutputPath, null, sw.Elapsed, new FileInfo(requestedOutputPath).Length);
            }

            var pagesDir = Path.Combine(outDir, $"{baseName}_pages");
            Directory.CreateDirectory(pagesDir);
            string? firstPath = null;
            long totalBytes = 0;

            for (var i = 0; i < renderedPages.Count; i++)
            {
                var finalPath = Path.Combine(pagesDir, $"{baseName}_sayfa-{i + 1:D3}.{dstExt}");
                File.Move(renderedPages[i], finalPath, overwrite: true);
                firstPath ??= finalPath;
                totalBytes += new FileInfo(finalPath).Length;
            }

            sw.Stop();
            progress?.Report(new ConversionProgress(100, "Done"));
            return new ConversionResult(true, firstPath, null, sw.Elapsed, totalBytes);
        }
        finally
        {
            TryDeleteDirectory(tempStageDir);
        }
    }

    private async Task<int> TryGetPdfPageCountWithVipsHeaderAsync(string vipsExe, string inputPdfPath, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(vipsExe);
        if (string.IsNullOrEmpty(dir))
            return 0;

        var vipsHeader = Path.Combine(dir, "vipsheader.exe");
        if (!File.Exists(vipsHeader))
            return 0;

        var run = await _runner.RunAsync(vipsHeader, ["-f", "n-pages", inputPdfPath], dir, ct: ct).ConfigureAwait(false);
        if (run.ExitCode == 0 && int.TryParse(run.StandardOutput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pages) && pages > 0)
            return pages;

        return 0;
    }

    private static int ParseClampedInt(IReadOnlyDictionary<string, string>? options, string key, int defaultValue, int min, int max)
    {
        if (options is not null &&
            options.TryGetValue(key, out var raw) &&
            int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return Math.Clamp(parsed, min, max);
        }

        return defaultValue;
    }

    private async Task<ConversionResult> ConvertImagesToPdfAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var inputPaths = ParseInputPaths(request);
        var tempStageDir = Path.Combine(Path.GetTempPath(), "Foldway", $"imgpdf_{Guid.NewGuid():N}");
        var preparedPaths = new List<string>(inputPaths.Count);

        try
        {
            progress?.Report(new ConversionProgress(15, "Preparing images"));

            for (var i = 0; i < inputPaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var path = inputPaths[i];
                var ext = EngineRegistry.NormalizeExtension(Path.GetExtension(path));

                if (NativeImageInputs.Contains(ext))
                {
                    preparedPaths.Add(path);
                    continue;
                }

                if (_libvipsEngine is null || !_libvipsEngine.IsAvailable())
                    return new ConversionResult(false, null, $"Image format '.{ext}' requires libvips to embed into PDF.");

                Directory.CreateDirectory(tempStageDir);
                var stagedPng = Path.Combine(tempStageDir, $"img_{i:D4}.png");
                var conv = await _libvipsEngine.ConvertAsync(
                    new ConversionRequest(path, stagedPng, ext, "png"),
                    null,
                    ct).ConfigureAwait(false);

                if (!conv.Success || !File.Exists(stagedPng))
                    return new ConversionResult(false, null, conv.ErrorMessage ?? $"Failed to stage '{Path.GetFileName(path)}' to PNG.");

                preparedPaths.Add(stagedPng);
            }

            progress?.Report(new ConversionProgress(70, "Writing PDF"));
            await Task.Run(() => NativeImageToPdfWriter.WriteImagesToPdf(preparedPaths, request.OutputPath), ct)
                .ConfigureAwait(false);

            sw.Stop();
            progress?.Report(new ConversionProgress(100, "Done"));
            return new ConversionResult(true, request.OutputPath, null, sw.Elapsed, new FileInfo(request.OutputPath).Length);
        }
        finally
        {
            TryDeleteDirectory(tempStageDir);
        }
    }

    private async Task<ConversionResult> RunQpdfSingleOutputAsync(
        string qpdf,
        Func<IReadOnlyList<string>, string, List<string>> buildArgs,
        IReadOnlyList<string> inputs,
        string outputPath,
        string stage,
        IProgress<ConversionProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var outDir = Path.GetDirectoryName(outputPath);
        var tempOutput = Path.Combine(outDir ?? Path.GetTempPath(), $".foldway_qpdf_{Guid.NewGuid():N}.pdf");

        try
        {
            progress?.Report(new ConversionProgress(20, stage));
            var args = buildArgs(inputs, tempOutput);
            var run = await _runner.RunAsync(qpdf, args, outDir, ct: ct).ConfigureAwait(false);

            // qpdf exit codes: 0 = success, 3 = success with warnings.
            if ((run.ExitCode != 0 && run.ExitCode != 3) || !File.Exists(tempOutput))
            {
                return new ConversionResult(false, null,
                    string.IsNullOrWhiteSpace(run.StandardError)
                        ? $"qpdf failed (exit code {run.ExitCode})."
                        : run.StandardError);
            }

            File.Move(tempOutput, outputPath, overwrite: true);
            sw.Stop();
            progress?.Report(new ConversionProgress(100, "Done"));
            return new ConversionResult(true, outputPath, null, sw.Elapsed, new FileInfo(outputPath).Length);
        }
        finally
        {
            try
            {
                if (File.Exists(tempOutput))
                    File.Delete(tempOutput);
            }
            catch
            {
                // Ignore cleanup failure.
            }
        }
    }

    private async Task<ConversionResult> SplitAllPagesAsync(
        string qpdf,
        string inputPath,
        string requestedOutputPath,
        IProgress<ConversionProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var outDir = Path.GetDirectoryName(requestedOutputPath) ?? Path.GetDirectoryName(inputPath) ?? Environment.CurrentDirectory;
        var baseName = Path.GetFileNameWithoutExtension(inputPath);
        var splitFolder = Path.Combine(outDir, $"{baseName}_pages");
        Directory.CreateDirectory(splitFolder);

        var pattern = Path.Combine(splitFolder, $"{baseName}_page_%d.pdf");
        progress?.Report(new ConversionProgress(20, "Splitting PDF"));

        var run = await _runner.RunAsync(qpdf, BuildSplitAllArguments(inputPath, pattern), splitFolder, ct: ct)
            .ConfigureAwait(false);

        if (run.ExitCode != 0 && run.ExitCode != 3)
        {
            return new ConversionResult(false, null,
                string.IsNullOrWhiteSpace(run.StandardError)
                    ? $"qpdf split failed (exit code {run.ExitCode})."
                    : run.StandardError);
        }

        var firstFile = Directory.GetFiles(splitFolder, "*.pdf").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        sw.Stop();
        progress?.Report(new ConversionProgress(100, "Done"));
        return new ConversionResult(true, firstFile ?? splitFolder, null, sw.Elapsed, firstFile is not null ? new FileInfo(firstFile).Length : 0);
    }

    private static IReadOnlyList<string> ParseInputPaths(ConversionRequest request)
    {
        if (request.Options is not null &&
            request.Options.TryGetValue("inputPaths", out var raw) &&
            !string.IsNullOrWhiteSpace(raw))
        {
            var list = raw
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(File.Exists)
                .ToArray();

            if (list.Length > 0)
                return list;
        }

        return [request.InputPath];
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
            // Ignore cleanup failure.
        }
    }
}
