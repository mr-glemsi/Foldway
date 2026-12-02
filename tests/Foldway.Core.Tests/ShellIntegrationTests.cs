using System.Text;
using System.Text.Json;
using Foldway.Core.Engines;
using Foldway.Core.Engines.Data;
using Foldway.Core.Engines.Image;
using Foldway.Core.Engines.Media;
using Foldway.Core.Engines.Pdf;
using Foldway.Core.Engines.Subtitle;
using Foldway.Core.Localization;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Foldway.Core.Settings;
using Foldway.Core.Shell;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class ShellIntegrationTests
{
    [Fact]
    public void ShellCacheBuilder_Filters_Unsupported_And_Marks_Missing_Downloadable_Engines()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"foldway-cache-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var settingsStore = new SettingsStore(Path.Combine(tempDir, "settings.json"));
            var settings = new AppSettings();
            var engineManager = new EngineManager(settings, settingsStore, enginesRootDir: Path.Combine(tempDir, "engines"));

            var data = new NativeDataConverterEngine();
            var subtitle = new NativeSubtitleEngine();
            var ffmpegMissing = new FfmpegConverterEngine(() => null, () => null);
            var libvipsMissing = new LibvipsConverterEngine(() => null);
            var pdfEngine = new PdfConverterEngine(() => null, libvipsMissing);

            var registry = new EngineRegistry();
            registry.Register(data);
            registry.Register(subtitle);
            registry.Register(ffmpegMissing);
            registry.Register(libvipsMissing);
            registry.Register(pdfEngine);

            var presets = new PresetRegistry();
            var loc = new LocalizationService(Path.Combine(AppContext.BaseDirectory, "locales"));
            loc.SetLanguage("en");

            var cacheDoc = ShellCacheBuilder.Build(
                registry,
                presets,
                loc,
                @"C:\Program Files\Foldway\Foldway.App.exe",
                "Foldway.IPC.Test");

            Assert.False(cacheDoc.Extensions.ContainsKey("exe"));
            Assert.False(cacheDoc.Extensions.ContainsKey("dll"));
            Assert.True(cacheDoc.Extensions.ContainsKey("json"));
            Assert.True(cacheDoc.Extensions.ContainsKey("mp4"));
            Assert.True(cacheDoc.Extensions.ContainsKey("png"));
            Assert.True(cacheDoc.Extensions.ContainsKey("pdf"));

            var jsonTargets = cacheDoc.Extensions["json"];
            Assert.Contains(jsonTargets, t => t.TargetExtension == "yaml" && t.IsEngineAvailable);
            Assert.Contains(jsonTargets, t => t.TargetExtension == "tsv" && t.IsEngineAvailable);
            Assert.Contains(jsonTargets, t => t.TargetExtension == "ini" && t.IsEngineAvailable);
            Assert.Contains(jsonTargets, t => t.TargetExtension == "jsonl" && t.IsEngineAvailable);
            Assert.DoesNotContain(jsonTargets, t => t.TargetExtension == "yml");
            Assert.DoesNotContain(jsonTargets, t => t.TargetExtension == "ndjson");

            var mp4Targets = cacheDoc.Extensions["mp4"];
            Assert.Contains(mp4Targets, t => t.PresetId == "discord-10mb-mp4" && !t.IsEngineAvailable && t.EngineId == "ffmpeg");
            Assert.Contains(mp4Targets, t => t.PresetId == "whatsapp-mp4" && !t.IsEngineAvailable);
            Assert.Contains(mp4Targets, t => t.TargetExtension == "webm" && !t.IsEngineAvailable);
            Assert.Contains(mp4Targets, t => t.TargetExtension == "opus" && !t.IsEngineAvailable);
            Assert.DoesNotContain(mp4Targets, t => t.TargetExtension == "mp4" && t.PresetId is null);

            var pngTargets = cacheDoc.Extensions["png"];
            Assert.Contains(pngTargets, t => t.TargetExtension == "pdf" && t.IsEngineAvailable);
            Assert.Contains(pngTargets, t => t.TargetExtension == "webp" && !t.IsEngineAvailable && t.EngineId == "libvips");
            Assert.Contains(pngTargets, t => t.TargetExtension == "jxl" && !t.IsEngineAvailable && t.EngineId == "libvips");
            Assert.Contains(pngTargets, t => t.TargetExtension == "gif" && !t.IsEngineAvailable && t.EngineId == "libvips");

            var pdfTargets = cacheDoc.Extensions["pdf"];
            Assert.Contains(pdfTargets, t => t.PresetId == "pdf-compress" && !t.IsEngineAvailable && t.EngineId == "qpdf");
            Assert.Contains(pdfTargets, t => t.TargetExtension == "png" && t.PresetId is null && (!OperatingSystem.IsWindows() || t.IsEngineAvailable));
            Assert.Contains(pdfTargets, t => t.TargetExtension == "jpg" && t.PresetId is null && (!OperatingSystem.IsWindows() || t.IsEngineAvailable));

            Assert.True(cacheDoc.Extensions.ContainsKey("srt"));
            Assert.True(cacheDoc.Extensions.ContainsKey("vtt"));
            Assert.True(cacheDoc.Extensions.ContainsKey("ass"));
            Assert.True(cacheDoc.Extensions.ContainsKey("ssa"));
            Assert.Contains(cacheDoc.Extensions["srt"], t => t.TargetExtension == "vtt" && t.IsEngineAvailable);
            Assert.Contains(cacheDoc.Extensions["srt"], t => t.TargetExtension == "ass" && t.IsEngineAvailable);
            Assert.Contains(cacheDoc.Extensions["ssa"], t => t.TargetExtension == "srt" && t.IsEngineAvailable);

            var cachePath = Path.Combine(tempDir, "shell-cache.json");
            ShellCacheBuilder.WriteAtomic(cacheDoc, cachePath);
            var roundtrip = JsonSerializer.Deserialize(File.ReadAllText(cachePath, Encoding.UTF8), CoreJsonContext.Default.ShellCacheDocument);
            Assert.NotNull(roundtrip);
            Assert.Equal("Foldway.IPC.Test", roundtrip.PipeName);
            Assert.Equal(cacheDoc.Extensions.Count, roundtrip.Extensions.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task IpcBatchCoalescer_Merges_Rapid_Calls_And_Deduplicates_Special_Paths()
    {
        using var coalescer = new IpcBatchCoalescer(TimeSpan.FromMilliseconds(90));
        var batches = new List<ShellIpcMessage>();
        var firstReady = new TaskCompletionSource<ShellIpcMessage>();

        coalescer.BatchReady += msg =>
        {
            lock (batches)
            {
                batches.Add(msg);
                firstReady.TrySetResult(msg);
            }
        };

        var p1 = @"C:\Temp\türkçe öçşığü & (1).json";
        var p2 = @"C:\Temp\spaced ""quoted"" file.json";

        coalescer.Submit(new ShellIpcMessage { Command = "convert", TargetExtension = "yaml", Files = [p1] });
        coalescer.Submit(new ShellIpcMessage { Command = "convert", TargetExtension = "yaml", Files = [p1, p2] });

        var merged = await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("convert", merged.Command);
        Assert.Equal("yaml", merged.TargetExtension);
        Assert.Equal(2, merged.Files.Count);
        Assert.Equal(p1, merged.Files[0]);
        Assert.Equal(p2, merged.Files[1]);
        Assert.Single(batches);
    }

    [Fact]
    public async Task SingleInstanceIpcServer_Delivers_Unicode_And_Special_Char_Paths_Over_NamedPipe()
    {
        var pipeName = $"Foldway.Test.{Guid.NewGuid():N}";
        await using var server = new SingleInstanceIpcServer(pipeName, TimeSpan.FromMilliseconds(60));
        var tcs = new TaskCompletionSource<ShellIpcMessage>();
        server.MessageReceived += msg => tcs.TrySetResult(msg);
        server.Start();

        var expectedFiles = new List<string>
        {
            @"C:\Data\öçşığü ÖÇŞİĞÜ\dosya (1) & test.json",
            @"C:\Data\with space\report 'v2'.csv"
        };

        var sent = await SingleInstanceIpcServer.TrySendMessageAsync(
            new ShellIpcMessage
            {
                Command = "picker",
                Files = expectedFiles,
                TimestampMs = 123456
            },
            pipeName,
            connectTimeoutMs: 2000);

        Assert.True(sent);
        var received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("picker", received.Command);
        Assert.Equal(expectedFiles, received.Files);
    }

    [Fact]
    public async Task MiniPopupThresholdCoordinator_Skips_Progress_When_Fast_And_Shows_When_Slow()
    {
        // Fast (<threshold) -> CompletedDirect without ProgressVisible
        using (var fast = new MiniPopupThresholdCoordinator(TimeSpan.FromMilliseconds(250)))
        {
            var outcomes = new List<MiniPopupThresholdOutcome>();
            var doneTcs = new TaskCompletionSource<MiniPopupThresholdOutcome>();
            fast.StateChanged += snap =>
            {
                outcomes.Add(snap.Outcome);
                if (snap.Outcome is MiniPopupThresholdOutcome.CompletedDirect or MiniPopupThresholdOutcome.CompletedAfterProgress)
                    doneTcs.TrySetResult(snap.Outcome);
            };

            var job = new ConversionJob(new ConversionRequest("a.json", "a.yaml", "json", "yaml"), "native-data", ExecutionLane.Cpu);
            fast.StartTracking([job], alreadyVisible: false);

            await Task.Delay(25);
            job.Status = ConversionJobStatus.Completed;
            job.Progress = 100;
            fast.HandleJobUpdated(job);

            var outcome = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(MiniPopupThresholdOutcome.CompletedDirect, outcome);
            Assert.DoesNotContain(MiniPopupThresholdOutcome.ProgressVisible, outcomes);
        }

        // Slow (>threshold) -> ProgressVisible then CompletedAfterProgress
        using (var slow = new MiniPopupThresholdCoordinator(TimeSpan.FromMilliseconds(60)))
        {
            var outcomes = new List<MiniPopupThresholdOutcome>();
            var progressTcs = new TaskCompletionSource();
            var doneTcs = new TaskCompletionSource<MiniPopupThresholdOutcome>();
            slow.StateChanged += snap =>
            {
                outcomes.Add(snap.Outcome);
                if (snap.Outcome == MiniPopupThresholdOutcome.ProgressVisible)
                    progressTcs.TrySetResult();
                if (snap.Outcome is MiniPopupThresholdOutcome.CompletedDirect or MiniPopupThresholdOutcome.CompletedAfterProgress)
                    doneTcs.TrySetResult(snap.Outcome);
            };

            var job = new ConversionJob(new ConversionRequest("a.mp4", "a.mp3", "mp4", "mp3"), "ffmpeg", ExecutionLane.Cpu);
            slow.StartTracking([job], alreadyVisible: false);

            await progressTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
            job.Status = ConversionJobStatus.Completed;
            job.Progress = 100;
            slow.HandleJobUpdated(job);

            var outcome = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(MiniPopupThresholdOutcome.CompletedAfterProgress, outcome);
            Assert.Contains(MiniPopupThresholdOutcome.ProgressVisible, outcomes);
        }

        // Already visible (from Picker or MissingEngine) -> ProgressVisible immediately then CompletedAfterProgress
        using (var visible = new MiniPopupThresholdCoordinator(TimeSpan.FromMilliseconds(500)))
        {
            var outcomes = new List<MiniPopupThresholdOutcome>();
            visible.StateChanged += snap => outcomes.Add(snap.Outcome);

            var job = new ConversionJob(new ConversionRequest("a.json", "a.yaml", "json", "yaml"), "native-data", ExecutionLane.Cpu);
            visible.StartTracking([job], alreadyVisible: true);
            Assert.Contains(MiniPopupThresholdOutcome.ProgressVisible, outcomes);

            job.Status = ConversionJobStatus.Completed;
            job.Progress = 100;
            visible.HandleJobUpdated(job);
            Assert.Equal(MiniPopupThresholdOutcome.CompletedAfterProgress, outcomes.Last());
        }
    }
}
