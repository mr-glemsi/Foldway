using System.Globalization;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Media;

public static class FfmpegArgumentBuilder
{
    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mkv", "mov", "webm", "avi", "flv", "wmv", "m4v", "ts", "mpeg", "mpg", "3gp"
    };

    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "wav", "flac", "aac", "m4a", "ogg", "opus", "aiff", "wma", "amr", "mka"
    };

    public static bool IsVideoExtension(string ext)
        => VideoExtensions.Contains(EngineRegistry.NormalizeExtension(ext));

    public static bool IsAudioExtension(string ext)
        => AudioExtensions.Contains(EngineRegistry.NormalizeExtension(ext));

    public static (int VideoKbps, int AudioKbps, int? MaxHeight) CalculateDiscord10MbBitrates(double durationSeconds)
    {
        var duration = Math.Max(1.0, durationSeconds);
        const double targetBytes = 9.5 * 1024 * 1024 * 0.94;
        var totalKbps = (int)(targetBytes * 8.0 / duration / 1000.0);

        var audioKbps = duration <= 120.0 ? 96 : (duration <= 360.0 ? 64 : (duration <= 720.0 ? 48 : 32));
        var videoKbps = Math.Clamp(totalKbps - audioKbps, 48, 8000);
        int? maxHeight = videoKbps < 220 ? 360 : (videoKbps < 600 ? 480 : (videoKbps < 1400 ? 720 : null));

        return (videoKbps, audioKbps, maxHeight);
    }

    public static List<string> BuildArguments(
        string inputPath,
        string outputPath,
        string targetExtension,
        string? presetId,
        VideoEncoderBackend backend,
        double? durationSeconds)
    {
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        List<string> args =
        [
            "-hide_banner",
            "-y",
            "-progress", "pipe:1",
            "-nostats",
            "-i", inputPath
        ];

        if (string.Equals(presetId, "discord-10mb-mp4", StringComparison.OrdinalIgnoreCase) && dst == "mp4")
        {
            var (videoKbps, audioKbps, maxHeight) = CalculateDiscord10MbBitrates(durationSeconds ?? 30.0);
            AppendH264Codec(args, backend, isRateControlled: true);
            args.Add("-b:v");
            args.Add($"{videoKbps}k");
            args.Add("-maxrate");
            args.Add($"{(int)(videoKbps * 1.15)}k");
            args.Add("-bufsize");
            args.Add($"{videoKbps * 2}k");
            args.Add("-pix_fmt");
            args.Add("yuv420p");

            if (maxHeight.HasValue)
            {
                args.Add("-vf");
                args.Add($"scale=-2:'min({maxHeight.Value},ih)'");
            }

            args.Add("-c:a");
            args.Add("aac");
            args.Add("-b:a");
            args.Add($"{audioKbps}k");
            args.Add("-ac");
            args.Add("2");
            args.Add("-movflags");
            args.Add("+faststart");
            args.Add(outputPath);
            return args;
        }

        if (string.Equals(presetId, "whatsapp-mp4", StringComparison.OrdinalIgnoreCase) && dst == "mp4")
        {
            AppendH264Codec(args, backend, isRateControlled: false);
            args.Add("-profile:v");
            args.Add("main");
            args.Add("-pix_fmt");
            args.Add("yuv420p");
            args.Add("-vf");
            args.Add("scale='min(1280,iw)':-2");
            AppendQualityArgs(args, backend, crf: 24, gpuQuality: 25);
            args.Add("-c:a");
            args.Add("aac");
            args.Add("-b:a");
            args.Add("128k");
            args.Add("-ac");
            args.Add("2");
            args.Add("-ar");
            args.Add("44100");
            args.Add("-movflags");
            args.Add("+faststart");
            args.Add(outputPath);
            return args;
        }

        switch (dst)
        {
            case "mp4":
            case "mkv":
            case "mov":
                AppendH264Codec(args, backend, isRateControlled: false);
                AppendQualityArgs(args, backend, crf: 23, gpuQuality: 23);
                args.Add("-pix_fmt");
                args.Add("yuv420p");
                args.Add("-c:a");
                args.Add("aac");
                args.Add("-b:a");
                args.Add("192k");
                if (dst is "mp4" or "mov")
                {
                    args.Add("-movflags");
                    args.Add("+faststart");
                }
                break;

            case "webm":
                args.Add("-c:v");
                args.Add("libvpx-vp9");
                args.Add("-b:v");
                args.Add("0");
                args.Add("-crf");
                args.Add("33");
                args.Add("-row-mt");
                args.Add("1");
                args.Add("-c:a");
                args.Add("libopus");
                args.Add("-b:a");
                args.Add("128k");
                break;

            case "avi":
                args.Add("-c:v");
                args.Add("mpeg4");
                args.Add("-q:v");
                args.Add("4");
                args.Add("-c:a");
                args.Add("libmp3lame");
                args.Add("-b:a");
                args.Add("192k");
                break;

            case "gif":
                args.Add("-vf");
                args.Add("fps=15,scale='min(640,iw)':-1:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse");
                break;

            case "mp3":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("libmp3lame");
                args.Add("-b:a");
                args.Add("192k");
                break;

            case "wav":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("pcm_s16le");
                break;

            case "aiff":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("pcm_s16be");
                break;

            case "flac":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("flac");
                break;

            case "aac":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("aac");
                args.Add("-b:a");
                args.Add("192k");
                break;

            case "m4a":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("aac");
                args.Add("-b:a");
                args.Add("192k");
                args.Add("-movflags");
                args.Add("+faststart");
                break;

            case "ogg":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("libvorbis");
                args.Add("-q:a");
                args.Add("5");
                break;

            case "opus":
                args.Add("-vn");
                args.Add("-c:a");
                args.Add("libopus");
                args.Add("-b:a");
                args.Add("128k");
                break;
        }

        args.Add(outputPath);
        return args;
    }

    public static bool TryParseProgressLine(string line, double? totalDurationSeconds, out double percentage)
    {
        percentage = 0;
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var trimmed = line.Trim();
        if (string.Equals(trimmed, "progress=end", StringComparison.OrdinalIgnoreCase))
        {
            percentage = 100;
            return true;
        }

        if (totalDurationSeconds is not > 0)
            return false;

        var totalMicros = totalDurationSeconds.Value * 1_000_000.0;

        if (trimmed.StartsWith("out_time_us=", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(trimmed["out_time_us=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) &&
            us >= 0)
        {
            percentage = Math.Clamp((us / totalMicros) * 100.0, 0, 99);
            return true;
        }

        if (trimmed.StartsWith("out_time_ms=", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(trimmed["out_time_ms=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) &&
            ms >= 0)
        {
            // FFmpeg -progress reports out_time_ms in microseconds despite the key suffix.
            percentage = Math.Clamp((ms / totalMicros) * 100.0, 0, 99);
            return true;
        }

        if (trimmed.StartsWith("out_time=", StringComparison.OrdinalIgnoreCase) &&
            TimeSpan.TryParse(trimmed["out_time=".Length..], CultureInfo.InvariantCulture, out var ts))
        {
            percentage = Math.Clamp((ts.TotalSeconds / totalDurationSeconds.Value) * 100.0, 0, 99);
            return true;
        }

        return false;
    }

    private static void AppendH264Codec(List<string> args, VideoEncoderBackend backend, bool isRateControlled)
    {
        switch (backend)
        {
            case VideoEncoderBackend.NvidiaNvenc:
                args.Add("-c:v");
                args.Add("h264_nvenc");
                args.Add("-preset");
                args.Add("p4");
                break;

            case VideoEncoderBackend.AmdAmf:
                args.Add("-c:v");
                args.Add("h264_amf");
                args.Add("-quality");
                args.Add("balanced");
                break;

            case VideoEncoderBackend.IntelQsv:
                args.Add("-c:v");
                args.Add("h264_qsv");
                args.Add("-preset");
                args.Add("medium");
                break;

            default:
                args.Add("-c:v");
                args.Add("libx264");
                args.Add("-preset");
                args.Add(isRateControlled ? "faster" : "medium");
                break;
        }
    }

    private static void AppendQualityArgs(List<string> args, VideoEncoderBackend backend, int crf, int gpuQuality)
    {
        switch (backend)
        {
            case VideoEncoderBackend.NvidiaNvenc:
                args.Add("-cq");
                args.Add(gpuQuality.ToString(CultureInfo.InvariantCulture));
                break;

            case VideoEncoderBackend.AmdAmf:
                args.Add("-qp_i");
                args.Add(gpuQuality.ToString(CultureInfo.InvariantCulture));
                args.Add("-qp_p");
                args.Add(gpuQuality.ToString(CultureInfo.InvariantCulture));
                break;

            case VideoEncoderBackend.IntelQsv:
                args.Add("-global_quality");
                args.Add(gpuQuality.ToString(CultureInfo.InvariantCulture));
                break;

            default:
                args.Add("-crf");
                args.Add(crf.ToString(CultureInfo.InvariantCulture));
                break;
        }
    }
}
