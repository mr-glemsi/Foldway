using Foldway.Core.Engines.Media;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class FfmpegConverterEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayFfmpegTests", Guid.NewGuid().ToString("N"));

    public FfmpegConverterEngineTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CanConvert_And_ExecutionLane_Respect_Video_Vs_Audio_Rules()
    {
        var engine = new FfmpegConverterEngine(() => "ffmpeg.exe");

        Assert.True(engine.CanConvert("mp4", "mkv"));
        Assert.True(engine.CanConvert("mp4", "mov"));
        Assert.True(engine.CanConvert("mp4", "webm"));
        Assert.True(engine.CanConvert("mp4", "mp4")); // Preset re-encoding
        Assert.True(engine.CanConvert("flv", "mp4"));
        Assert.True(engine.CanConvert("mp4", "mp3"));
        Assert.True(engine.CanConvert("mp4", "m4a"));
        Assert.True(engine.CanConvert("mp4", "opus"));
        Assert.True(engine.CanConvert("mp4", "aiff"));
        Assert.True(engine.CanConvert("wav", "flac"));
        Assert.True(engine.CanConvert("wma", "mp3"));
        Assert.False(engine.CanConvert("mp3", "mp4"));
        Assert.False(engine.CanConvert("mp3", "gif"));
        Assert.False(engine.CanConvert("gif", "mp3"));
        Assert.False(engine.CanConvert("gif", "gif"));
        Assert.False(engine.CanConvert("mp3", "mp3"));

        Assert.Equal(ExecutionLane.Gpu, engine.GetExecutionLane("mp4", "mp4"));
        Assert.Equal(ExecutionLane.Gpu, engine.GetExecutionLane("mp4", "webm"));
        Assert.Equal(ExecutionLane.Cpu, engine.GetExecutionLane("mp4", "mp3"));
        Assert.Equal(ExecutionLane.Cpu, engine.GetExecutionLane("wav", "opus"));
    }

    [Theory]
    [InlineData(10.0)]
    [InlineData(120.0)]
    [InlineData(600.0)]
    public void Discord_10Mb_Bitrate_Budget_Stays_Under_10MB(double durationSeconds)
    {
        var (videoKbps, audioKbps, maxHeight) = FfmpegArgumentBuilder.CalculateDiscord10MbBitrates(durationSeconds);
        var estimatedBytes = (videoKbps + audioKbps) * 1000.0 / 8.0 * durationSeconds;

        Assert.True(videoKbps >= 48);
        Assert.True(estimatedBytes < 10 * 1024 * 1024, $"Estimated {estimatedBytes} bytes exceeded 10 MB for {durationSeconds}s");
        if (durationSeconds >= 600.0)
            Assert.NotNull(maxHeight);
    }

    [Fact]
    public void BuildArguments_Selects_Expected_Gpu_And_Cpu_Codecs()
    {
        var nvenc = FfmpegArgumentBuilder.BuildArguments("in.mp4", "out.mp4", "mp4", null, VideoEncoderBackend.NvidiaNvenc, 10);
        Assert.Contains("h264_nvenc", nvenc);

        var amf = FfmpegArgumentBuilder.BuildArguments("in.mp4", "out.mp4", "mp4", null, VideoEncoderBackend.AmdAmf, 10);
        Assert.Contains("h264_amf", amf);

        var qsv = FfmpegArgumentBuilder.BuildArguments("in.mp4", "out.mp4", "mp4", null, VideoEncoderBackend.IntelQsv, 10);
        Assert.Contains("h264_qsv", qsv);

        var cpu = FfmpegArgumentBuilder.BuildArguments("in.mp4", "out.mp4", "mp4", "whatsapp-mp4", VideoEncoderBackend.CpuLibx264, 10);
        Assert.Contains("libx264", cpu);
        Assert.Contains("yuv420p", cpu);
        Assert.Contains("+faststart", cpu);

        var webm = FfmpegArgumentBuilder.BuildArguments("in.mp4", "out.webm", "webm", null, VideoEncoderBackend.CpuLibx264, 10);
        Assert.Contains("libvpx-vp9", webm);
        Assert.Contains("libopus", webm);

        var m4a = FfmpegArgumentBuilder.BuildArguments("in.mp4", "out.m4a", "m4a", null, VideoEncoderBackend.CpuLibx264, 10);
        Assert.Contains("-vn", m4a);
        Assert.Contains("aac", m4a);
    }

    [Fact]
    public void TryParseProgressLine_Parses_Microseconds_TimeSpan_And_End()
    {
        Assert.True(FfmpegArgumentBuilder.TryParseProgressLine("out_time_us=5000000", 10.0, out var p1));
        Assert.Equal(50.0, p1, 1);

        Assert.True(FfmpegArgumentBuilder.TryParseProgressLine("out_time_ms=2500000", 10.0, out var p2));
        Assert.Equal(25.0, p2, 1);

        Assert.True(FfmpegArgumentBuilder.TryParseProgressLine("out_time=00:00:07.500000", 10.0, out var p3));
        Assert.Equal(75.0, p3, 1);

        Assert.True(FfmpegArgumentBuilder.TryParseProgressLine("progress=end", 10.0, out var p4));
        Assert.Equal(100.0, p4, 1);
    }

    [Fact]
    public async Task Real_Ffmpeg_Converts_Presets_Audio_And_Gif_When_Available()
    {
        var ffmpegPath = FindLocalExecutable("ffmpeg.exe");
        if (ffmpegPath is null)
            return;

        var engine = new FfmpegConverterEngine(() => ffmpegPath);
        var runner = new JobObjectProcessRunner();
        var inputMp4 = Path.Combine(_tempDir, "sample.mp4");

        var gen = await runner.RunAsync(
            ffmpegPath,
            [
                "-hide_banner", "-y",
                "-f", "lavfi", "-i", "testsrc=duration=2:size=320x240:rate=24",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                "-c:v", "libx264", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-shortest",
                inputMp4
            ]);
        Assert.Equal(0, gen.ExitCode);
        Assert.True(File.Exists(inputMp4));

        // 1. WhatsApp MP4 preset
        var whatsappOut = Path.Combine(_tempDir, "whatsapp.mp4");
        var rWa = await engine.ConvertAsync(
            new ConversionRequest(inputMp4, whatsappOut, "mp4", "mp4", "whatsapp-mp4"),
            null,
            CancellationToken.None);
        Assert.True(rWa.Success, rWa.ErrorMessage);
        Assert.True(File.Exists(whatsappOut));
        Assert.True(new FileInfo(whatsappOut).Length > 0);

        // 2. Discord <10 MB MP4 preset
        var discordOut = Path.Combine(_tempDir, "discord.mp4");
        var rDc = await engine.ConvertAsync(
            new ConversionRequest(inputMp4, discordOut, "mp4", "mp4", "discord-10mb-mp4"),
            null,
            CancellationToken.None);
        Assert.True(rDc.Success, rDc.ErrorMessage);
        Assert.True(new FileInfo(discordOut).Length < 10 * 1024 * 1024);

        // 3. Extract MP3 audio
        var mp3Out = Path.Combine(_tempDir, "audio.mp3");
        var rMp3 = await engine.ConvertAsync(
            new ConversionRequest(inputMp4, mp3Out, "mp4", "mp3"),
            null,
            CancellationToken.None);
        Assert.True(rMp3.Success, rMp3.ErrorMessage);
        Assert.True(new FileInfo(mp3Out).Length > 0);

        // 4. Convert to animated GIF
        var gifOut = Path.Combine(_tempDir, "clip.gif");
        var rGif = await engine.ConvertAsync(
            new ConversionRequest(inputMp4, gifOut, "mp4", "gif"),
            null,
            CancellationToken.None);
        Assert.True(rGif.Success, rGif.ErrorMessage);
        var gifHeader = (await File.ReadAllBytesAsync(gifOut)).Take(6).ToArray();
        Assert.Equal("GIF89a"u8.ToArray(), gifHeader);

        // 5. WebM, M4A, OPUS, AIFF
        foreach (var ext in new[] { "webm", "m4a", "opus", "aiff" })
        {
            var outFile = Path.Combine(_tempDir, $"sample.{ext}");
            var rFmt = await engine.ConvertAsync(
                new ConversionRequest(inputMp4, outFile, "mp4", ext),
                null,
                CancellationToken.None);
            Assert.True(rFmt.Success, $"{ext}: {rFmt.ErrorMessage}");
            Assert.True(new FileInfo(outFile).Length > 0);
        }
    }

    private static string? FindLocalExecutable(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), exeName);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
