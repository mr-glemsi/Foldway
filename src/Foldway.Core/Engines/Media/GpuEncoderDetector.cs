using System.Collections.Concurrent;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Media;

public enum VideoEncoderBackend
{
    CpuLibx264,
    NvidiaNvenc,
    AmdAmf,
    IntelQsv
}

public sealed class GpuEncoderDetector
{
    private static readonly (string Codec, VideoEncoderBackend Backend)[] HardwareCandidates =
    [
        ("h264_nvenc", VideoEncoderBackend.NvidiaNvenc),
        ("h264_amf", VideoEncoderBackend.AmdAmf),
        ("h264_qsv", VideoEncoderBackend.IntelQsv)
    ];

    private readonly JobObjectProcessRunner _runner = new();
    private readonly ConcurrentDictionary<string, VideoEncoderBackend> _cache = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGetCached(string ffmpegPath, out VideoEncoderBackend backend)
        => _cache.TryGetValue(ffmpegPath, out backend);

    public void Invalidate(string? ffmpegPath = null)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
            _cache.Clear();
        else
            _cache.TryRemove(ffmpegPath, out _);
    }

    public async Task<VideoEncoderBackend> DetectAsync(string ffmpegPath, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(ffmpegPath, out var cached))
            return cached;

        var detected = await ProbeBestBackendAsync(ffmpegPath, ct).ConfigureAwait(false);
        _cache[ffmpegPath] = detected;
        return detected;
    }

    public static string GetDisplayName(VideoEncoderBackend backend) => backend switch
    {
        VideoEncoderBackend.NvidiaNvenc => "NVIDIA NVENC",
        VideoEncoderBackend.AmdAmf => "AMD AMF",
        VideoEncoderBackend.IntelQsv => "Intel QSV",
        _ => "CPU (libx264)"
    };

    private async Task<VideoEncoderBackend> ProbeBestBackendAsync(string ffmpegPath, CancellationToken ct)
    {
        try
        {
            using var listCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            listCts.CancelAfter(TimeSpan.FromSeconds(5));

            var encodersResult = await _runner.RunAsync(
                ffmpegPath,
                ["-hide_banner", "-encoders"],
                ct: listCts.Token,
                captureStdOut: true).ConfigureAwait(false);

            if (encodersResult.ExitCode != 0 || string.IsNullOrWhiteSpace(encodersResult.StandardOutput))
                return VideoEncoderBackend.CpuLibx264;

            foreach (var (codec, backend) in HardwareCandidates)
            {
                if (!encodersResult.StandardOutput.Contains(codec, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (await ProbeEncoderAsync(ffmpegPath, codec, ct).ConfigureAwait(false))
                    return backend;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fall back to CPU encoding on probe failure.
        }

        return VideoEncoderBackend.CpuLibx264;
    }

    private async Task<bool> ProbeEncoderAsync(string ffmpegPath, string codec, CancellationToken ct)
    {
        try
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(TimeSpan.FromSeconds(5));

            var result = await _runner.RunAsync(
                ffmpegPath,
                [
                    "-hide_banner",
                    "-loglevel", "error",
                    "-f", "lavfi",
                    "-i", "color=c=black:s=256x256:d=0.1",
                    "-frames:v", "1",
                    "-c:v", codec,
                    "-f", "null",
                    "-"
                ],
                ct: probeCts.Token).ConfigureAwait(false);

            return result.ExitCode == 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
