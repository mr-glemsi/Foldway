using Foldway.Core.Abstractions;
using Foldway.Core.Engines.Data;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class ConversionQueueTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayQueueTests", Guid.NewGuid().ToString("N"));

    public ConversionQueueTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Queue_Executes_Jobs_In_Parallel_And_Reports_Completion()
    {
        var registry = new EngineRegistry();
        registry.Register(new NativeDataConverterEngine());

        await using var queue = new ConversionQueue(registry, cpuConcurrency: 2, gpuConcurrency: 1);
        var tcs1 = new TaskCompletionSource<ConversionJobStatus>();
        var tcs2 = new TaskCompletionSource<ConversionJobStatus>();

        var in1 = Path.Combine(_tempDir, "a.json");
        var out1 = Path.Combine(_tempDir, "a.yaml");
        var in2 = Path.Combine(_tempDir, "b.json");
        var out2 = Path.Combine(_tempDir, "b.yaml");
        await File.WriteAllTextAsync(in1, "{\"k\":1}");
        await File.WriteAllTextAsync(in2, "{\"k\":2}");

        Guid id1 = default;
        Guid id2 = default;

        queue.JobUpdated += job =>
        {
            if (job.Status is ConversionJobStatus.Completed or ConversionJobStatus.Failed or ConversionJobStatus.Cancelled)
            {
                if (job.Id == id1) tcs1.TrySetResult(job.Status);
                if (job.Id == id2) tcs2.TrySetResult(job.Status);
            }
        };

        id1 = queue.Enqueue(new ConversionRequest(in1, out1, "json", "yaml")).Id;
        id2 = queue.Enqueue(new ConversionRequest(in2, out2, "json", "yaml")).Id;

        Assert.Equal(ConversionJobStatus.Completed, await tcs1.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ConversionJobStatus.Completed, await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(File.Exists(out1));
        Assert.True(File.Exists(out2));
    }

    [Fact]
    public async Task Queue_Cancels_Running_Job_Cleanly()
    {
        var registry = new EngineRegistry();
        registry.Register(new SlowStubEngine());

        await using var queue = new ConversionQueue(registry, cpuConcurrency: 1, gpuConcurrency: 1);
        var started = new TaskCompletionSource();
        var finished = new TaskCompletionSource<ConversionJobStatus>();

        queue.JobUpdated += job =>
        {
            if (job.Status == ConversionJobStatus.Running)
                started.TrySetResult();
            else if (job.Status is ConversionJobStatus.Cancelled or ConversionJobStatus.Completed or ConversionJobStatus.Failed)
                finished.TrySetResult(job.Status);
        };

        var job = queue.Enqueue(new ConversionRequest("a.stub", "a.out", "stub", "out"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Cancel(job.Id);

        var finalStatus = await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ConversionJobStatus.Cancelled, finalStatus);
    }

    [Fact]
    public void ResolveOutputPath_Renames_When_Target_Exists()
    {
        var input = Path.Combine(_tempDir, "doc.json");
        var existing = Path.Combine(_tempDir, "doc.yaml");
        File.WriteAllText(input, "{}");
        File.WriteAllText(existing, "a: 1");

        var resolved = ConversionQueue.ResolveOutputPath(input, "yaml", "same_folder", null, "rename");
        Assert.Equal(Path.Combine(_tempDir, "doc (1).yaml"), resolved);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private sealed class SlowStubEngine : IConverterEngine
    {
        public string Id => "stub";
        public string DisplayName => "Stub";
        public string Category => "test";
        public ExecutionLane Lane => ExecutionLane.Cpu;
        public IReadOnlySet<string> SupportedInputExtensions { get; } = new HashSet<string> { "stub" };
        public IReadOnlySet<string> SupportedOutputExtensions { get; } = new HashSet<string> { "out" };
        public bool IsAvailable() => true;
        public bool CanConvert(string sourceExtension, string targetExtension) => sourceExtension == "stub" && targetExtension == "out";

        public async Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionProgress>? progress, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new ConversionResult(true, request.OutputPath);
        }
    }
}
