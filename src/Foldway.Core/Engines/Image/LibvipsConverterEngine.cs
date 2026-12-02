using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Image;

public sealed class LibvipsConverterEngine : IConverterEngine
{
    private static readonly HashSet<string> Inputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "webp", "avif", "heic", "heif", "gif", "jxl", "jp2", "ico", "bmp", "svg", "tiff", "tif"
    };

    private static readonly HashSet<string> Outputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "webp", "avif", "gif", "jxl", "jp2", "ico", "bmp", "tiff", "tif"
    };

    private readonly JobObjectProcessRunner _runner = new();
    private readonly Func<string?> _vipsResolver;

    public LibvipsConverterEngine(EngineManager engineManager)
        : this(() => engineManager.ResolveExecutable("libvips", "vips.exe"))
    {
    }

    public LibvipsConverterEngine(Func<string?> vipsResolver)
    {
        _vipsResolver = vipsResolver ?? throw new ArgumentNullException(nameof(vipsResolver));
    }

    public string Id => "libvips";
    public string DisplayName => "libvips (Image)";
    public string Category => "image";
    public ExecutionLane Lane => ExecutionLane.Cpu;
    public IReadOnlySet<string> SupportedInputExtensions => Inputs;
    public IReadOnlySet<string> SupportedOutputExtensions => Outputs;

    public string? ResolvedExecutablePath => _vipsResolver();

    public bool IsAvailable() => ResolvedExecutablePath is not null;

    public bool CanConvert(string sourceExtension, string targetExtension)
        => IsAvailable() && SupportsFormatPair(sourceExtension, targetExtension);

    public bool SupportsFormatPair(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        return Inputs.Contains(src) && Outputs.Contains(dst);
    }

    public static List<string> BuildVipsArguments(
        string inputPath,
        string tempOutputPath,
        string targetExtension,
        int scalePercent,
        int quality,
        bool strip)
    {
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        var clampedScale = Math.Clamp(scalePercent, 10, 400);
        var clampedQuality = Math.Clamp(quality, 1, 100);
        var suffix = BuildSaveOptionsSuffix(dst, clampedQuality, strip);
        var targetSpec = tempOutputPath + suffix;

        if (clampedScale == 100)
            return ["copy", inputPath, targetSpec];

        var scaleFactor = (clampedScale / 100.0).ToString("0.####", CultureInfo.InvariantCulture);
        return ["resize", inputPath, targetSpec, scaleFactor];
    }

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var exe = ResolvedExecutablePath;
        if (exe is null)
            return new ConversionResult(false, null, "vips.exe could not be located.");

        var sw = Stopwatch.StartNew();
        var dstExt = EngineRegistry.NormalizeExtension(request.TargetExtension);
        var scalePercent = ParseIntOption(request.Options, "scalePercent", 100, 10, 400);
        var quality = ParseIntOption(request.Options, "quality", 85, 1, 100);
        var strip = string.Equals(request.PresetId, "web-webp-80", StringComparison.OrdinalIgnoreCase) ||
                    (request.Options is not null &&
                     request.Options.TryGetValue("strip", out var stripRaw) &&
                     string.Equals(stripRaw, "true", StringComparison.OrdinalIgnoreCase));

        if (string.Equals(request.PresetId, "web-webp-80", StringComparison.OrdinalIgnoreCase))
            quality = 80;

        var outDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var tempDir = Path.Combine(Path.GetTempPath(), "Foldway", $"vips_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            progress?.Report(new ConversionProgress(15, "Converting"));

            var effectiveInput = request.InputPath;
            var srcExt = EngineRegistry.NormalizeExtension(request.SourceExtension);
            if (srcExt == "ico" &&
                ImageContainerWriters.TryExtractLargestIcoLayer(request.InputPath, tempDir, out var stagedIcoInput) &&
                stagedIcoInput is not null)
            {
                effectiveInput = stagedIcoInput;
            }

            if (dstExt == "ico")
            {
                var error = await ConvertToIcoAsync(exe, effectiveInput, request.OutputPath, tempDir, scalePercent, ct)
                    .ConfigureAwait(false);
                if (error is not null)
                    return new ConversionResult(false, null, error);
            }
            else if (dstExt == "bmp")
            {
                var error = await ConvertToBmpAsync(exe, effectiveInput, request.OutputPath, tempDir, scalePercent, quality, strip, ct)
                    .ConfigureAwait(false);
                if (error is not null)
                    return new ConversionResult(false, null, error);
            }
            else
            {
                var tempOut = Path.Combine(tempDir, $"out.{dstExt}");
                var args = BuildVipsArguments(effectiveInput, tempOut, dstExt, scalePercent, quality, strip);
                var result = await _runner.RunAsync(exe, args, tempDir, ct: ct).ConfigureAwait(false);

                if (result.ExitCode != 0 || !File.Exists(tempOut))
                {
                    return new ConversionResult(false, null,
                        string.IsNullOrWhiteSpace(result.StandardError)
                            ? $"libvips failed (exit code {result.ExitCode})."
                            : result.StandardError);
                }

                File.Move(tempOut, request.OutputPath, overwrite: true);
            }

            sw.Stop();
            progress?.Report(new ConversionProgress(100, "Done"));
            var size = new FileInfo(request.OutputPath).Length;
            return new ConversionResult(true, request.OutputPath, null, sw.Elapsed, size);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private async Task<string?> ConvertToIcoAsync(
        string exe,
        string inputPath,
        string outputIcoPath,
        string tempDir,
        int scalePercent,
        CancellationToken ct)
    {
        var pngPath = Path.Combine(tempDir, "ico_stage.png");
        var args = BuildVipsArguments(inputPath, pngPath, "png", scalePercent, 90, strip: true);
        var result = await _runner.RunAsync(exe, args, tempDir, ct: ct).ConfigureAwait(false);
        if (result.ExitCode != 0 || !File.Exists(pngPath))
            return string.IsNullOrWhiteSpace(result.StandardError) ? "libvips PNG stage for ICO failed." : result.StandardError;

        var pngBytes = await File.ReadAllBytesAsync(pngPath, ct).ConfigureAwait(false);
        if (pngBytes.Length >= 24)
        {
            var width = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4));
            var height = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4));
            if (width > 256 || height > 256)
            {
                var clampedPngPath = Path.Combine(tempDir, "ico_clamped.png");
                var thumbResult = await _runner.RunAsync(
                    exe,
                    ["thumbnail", pngPath, clampedPngPath, "256", "--height", "256"],
                    tempDir,
                    ct: ct).ConfigureAwait(false);

                if (thumbResult.ExitCode != 0 || !File.Exists(clampedPngPath))
                {
                    return string.IsNullOrWhiteSpace(thumbResult.StandardError)
                        ? "libvips thumbnail stage for ICO failed."
                        : thumbResult.StandardError;
                }

                pngBytes = await File.ReadAllBytesAsync(clampedPngPath, ct).ConfigureAwait(false);
            }
        }

        ImageContainerWriters.WritePngAsIco(pngBytes, outputIcoPath);
        return null;
    }

    private async Task<string?> ConvertToBmpAsync(
        string exe,
        string inputPath,
        string outputBmpPath,
        string tempDir,
        int scalePercent,
        int quality,
        bool strip,
        CancellationToken ct)
    {
        var directBmp = Path.Combine(tempDir, "out.bmp");
        var directArgs = BuildVipsArguments(inputPath, directBmp, "bmp", scalePercent, quality, strip);
        var directResult = await _runner.RunAsync(exe, directArgs, tempDir, ct: ct).ConfigureAwait(false);
        if (directResult.ExitCode == 0 && File.Exists(directBmp))
        {
            File.Move(directBmp, outputBmpPath, overwrite: true);
            return null;
        }

        // Fallback for libvips builds without ImageMagick saver: export P6 PPM and wrap as 24-bit BMP.
        var ppmPath = Path.Combine(tempDir, "out.ppm");
        var ppmArgs = BuildVipsArguments(inputPath, ppmPath, "ppm", scalePercent, quality, strip: false);
        var ppmResult = await _runner.RunAsync(exe, ppmArgs, tempDir, ct: ct).ConfigureAwait(false);
        if (ppmResult.ExitCode != 0 || !File.Exists(ppmPath))
        {
            return string.IsNullOrWhiteSpace(ppmResult.StandardError)
                ? (string.IsNullOrWhiteSpace(directResult.StandardError) ? "libvips BMP conversion failed." : directResult.StandardError)
                : ppmResult.StandardError;
        }

        ImageContainerWriters.ConvertPpmToBmp(ppmPath, outputBmpPath);
        return null;
    }

    private static string BuildSaveOptionsSuffix(string dstExt, int quality, bool strip)
    {
        var stripPart = strip ? ",strip" : string.Empty;
        return dstExt switch
        {
            "jpg" or "jpeg" or "webp" or "jxl" or "jp2" => $"[Q={quality}{stripPart}]",
            "avif" => $"[Q={quality},compression=av1{stripPart}]",
            "png" => $"[compression=6{stripPart}]",
            "tiff" or "tif" => $"[compression=deflate,Q={quality}{stripPart}]",
            _ => string.Empty
        };
    }

    private static int ParseIntOption(
        IReadOnlyDictionary<string, string>? options,
        string key,
        int defaultValue,
        int min,
        int max)
    {
        if (options is not null &&
            options.TryGetValue(key, out var raw) &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return Math.Clamp(parsed, min, max);
        }

        return defaultValue;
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
}
