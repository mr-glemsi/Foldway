using System.Diagnostics;
using System.Globalization;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Media;

public sealed class FfmpegConverterEngine : IConverterEngine
{
    private static readonly HashSet<string> SupportedInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mkv", "mov", "webm", "avi", "gif",
        "flv", "wmv", "m4v", "ts", "mpeg", "mpg", "3gp",
        "mp3", "wav", "flac", "aac", "m4a", "ogg", "opus", "aiff", "wma", "amr", "mka"
    };

    private static readonly HashSet<string> SupportedOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mkv", "mov", "webm", "avi", "gif",
        "mp3", "wav", "flac", "aac", "m4a", "ogg", "opus", "aiff"
    };

    private readonly JobObjectProcessRunner _runner = new();
    private readonly GpuEncoderDetector _gpuDetector = new();
    private readonly Func<string?> _ffmpegResolver;
    private readonly Func<string?> _ffprobeResolver;

    public FfmpegConverterEngine(EngineManager engineManager)
        : this(
            () => engineManager.ResolveExecutable("ffmpeg", "ffmpeg.exe"),
            () => engineManager.ResolveExecutable("ffmpeg", "ffprobe.exe"))
    {
    }

    public FfmpegConverterEngine(Func<string?> ffmpegResolver, Func<string?>? ffprobeResolver = null)
    {
        _ffmpegResolver = ffmpegResolver ?? throw new ArgumentNullException(nameof(ffmpegResolver));
        _ffprobeResolver = ffprobeResolver ?? (() => DeriveCompanionExecutable(_ffmpegResolver(), "ffprobe.exe"));
    }

    public string Id => "ffmpeg";
    public string DisplayName => "FFmpeg (Video & Audio)";
    public string Category => "media";
    public ExecutionLane Lane => ExecutionLane.Gpu;
    public IReadOnlySet<string> SupportedInputExtensions => SupportedInputs;
    public IReadOnlySet<string> SupportedOutputExtensions => SupportedOutputs;

    public string? ResolvedExecutablePath => _ffmpegResolver();

    public VideoEncoderBackend? DetectedBackend
    {
        get
        {
            var exe = ResolvedExecutablePath;
            return exe is not null && _gpuDetector.TryGetCached(exe, out var backend)
                ? backend
                : null;
        }
    }

    public bool IsAvailable() => ResolvedExecutablePath is not null;

    public ExecutionLane GetExecutionLane(string sourceExtension, string targetExtension)
        => FfmpegArgumentBuilder.IsVideoExtension(targetExtension)
            ? ExecutionLane.Gpu
            : ExecutionLane.Cpu;

    public bool CanConvert(string sourceExtension, string targetExtension)
        => IsAvailable() && SupportsFormatPair(sourceExtension, targetExtension);

    public bool SupportsFormatPair(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);

        if (!SupportedInputs.Contains(src) || !SupportedOutputs.Contains(dst))
            return false;

        var srcIsAudio = FfmpegArgumentBuilder.IsAudioExtension(src);
        var dstIsVideo = FfmpegArgumentBuilder.IsVideoExtension(dst);
        if (srcIsAudio && (dstIsVideo || dst == "gif"))
            return false;

        if (src == "gif" && !dstIsVideo)
            return false;

        // Allow same-extension video re-encoding/compression (e.g. MP4 -> Discord/WhatsApp MP4).
        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            return dst is "mp4" or "mkv" or "mov" or "webm" or "avi";

        return true;
    }

    public void InvalidateHardwareCache() => _gpuDetector.Invalidate();

    public async Task<VideoEncoderBackend?> EnsureGpuDetectedAsync(CancellationToken ct = default)
    {
        var exe = ResolvedExecutablePath;
        if (exe is null)
            return null;

        return await _gpuDetector.DetectAsync(exe, ct).ConfigureAwait(false);
    }

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var exe = ResolvedExecutablePath;
        if (exe is null)
            return new ConversionResult(false, null, "ffmpeg.exe could not be located.");

        var sw = Stopwatch.StartNew();
        var dstExt = EngineRegistry.NormalizeExtension(request.TargetExtension);
        var outDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var tempOutputPath = Path.Combine(
            outDir ?? Path.GetTempPath(),
            $".foldway_tmp_{Guid.NewGuid():N}.{dstExt}");

        try
        {
            progress?.Report(new ConversionProgress(2, "Probing"));
            var duration = await ProbeDurationSecondsAsync(exe, request.InputPath, ct).ConfigureAwait(false);

            var usesH264 = dstExt is "mp4" or "mkv" or "mov";
            var backend = usesH264
                ? await _gpuDetector.DetectAsync(exe, ct).ConfigureAwait(false)
                : VideoEncoderBackend.CpuLibx264;

            var stageLabel = usesH264 ? GpuEncoderDetector.GetDisplayName(backend) : "Encoding";
            progress?.Report(new ConversionProgress(5, stageLabel));

            var args = FfmpegArgumentBuilder.BuildArguments(
                request.InputPath,
                tempOutputPath,
                dstExt,
                request.PresetId,
                backend,
                duration);

            var result = await _runner.RunAsync(
                exe,
                args,
                outDir,
                line => ReportProgressLine(line, duration, stageLabel, progress),
                ct).ConfigureAwait(false);

            if (result.ExitCode != 0 && usesH264 && backend != VideoEncoderBackend.CpuLibx264 && !ct.IsCancellationRequested)
            {
                TryDeleteFile(tempOutputPath);
                progress?.Report(new ConversionProgress(5, "CPU Fallback"));

                var fallbackArgs = FfmpegArgumentBuilder.BuildArguments(
                    request.InputPath,
                    tempOutputPath,
                    dstExt,
                    request.PresetId,
                    VideoEncoderBackend.CpuLibx264,
                    duration);

                result = await _runner.RunAsync(
                    exe,
                    fallbackArgs,
                    outDir,
                    line => ReportProgressLine(line, duration, "CPU (libx264)", progress),
                    ct).ConfigureAwait(false);
            }

            if (result.ExitCode != 0 || !File.Exists(tempOutputPath))
            {
                return new ConversionResult(false, null,
                    string.IsNullOrWhiteSpace(result.StandardError)
                        ? $"FFmpeg failed (exit code {result.ExitCode})."
                        : result.StandardError);
            }

            File.Move(tempOutputPath, request.OutputPath, overwrite: true);
            sw.Stop();
            progress?.Report(new ConversionProgress(100, "Done"));

            var size = new FileInfo(request.OutputPath).Length;
            return new ConversionResult(true, request.OutputPath, null, sw.Elapsed, size);
        }
        finally
        {
            TryDeleteFile(tempOutputPath);
        }
    }

    private async Task<double?> ProbeDurationSecondsAsync(string ffmpegExe, string inputPath, CancellationToken ct)
    {
        var ffprobe = _ffprobeResolver() ?? DeriveCompanionExecutable(ffmpegExe, "ffprobe.exe");
        if (string.IsNullOrWhiteSpace(ffprobe) || !File.Exists(ffprobe))
            return null;

        try
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(TimeSpan.FromSeconds(5));

            var result = await _runner.RunAsync(
                ffprobe,
                [
                    "-v", "error",
                    "-show_entries", "format=duration",
                    "-of", "default=noprint_wrappers=1:nokey=1",
                    inputPath
                ],
                ct: probeCts.Token,
                captureStdOut: true).ConfigureAwait(false);

            if (result.ExitCode == 0 &&
                double.TryParse(result.StandardOutput.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds > 0)
            {
                return seconds;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ignore probe errors; conversion proceeds without exact percentage/bitrate duration.
        }

        return null;
    }

    private static string? DeriveCompanionExecutable(string? primaryExePath, string companionName)
    {
        if (string.IsNullOrWhiteSpace(primaryExePath))
            return null;

        var dir = Path.GetDirectoryName(primaryExePath);
        if (string.IsNullOrEmpty(dir))
            return null;

        var candidate = Path.Combine(dir, companionName);
        return File.Exists(candidate) ? candidate : null;
    }

    private static void ReportProgressLine(
        string line,
        double? duration,
        string stage,
        IProgress<ConversionProgress>? progress)
    {
        if (progress is not null && FfmpegArgumentBuilder.TryParseProgressLine(line, duration, out var pct))
            progress.Report(new ConversionProgress(pct, stage));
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
}
