using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;

namespace Foldway.Core.Pipeline;

public sealed class ConversionQueue : IAsyncDisposable
{
    private readonly EngineRegistry _registry;
    private readonly Channel<ConversionJob> _cpuChannel = Channel.CreateUnbounded<ConversionJob>();
    private readonly Channel<ConversionJob> _gpuChannel = Channel.CreateUnbounded<ConversionJob>();
    private readonly ConcurrentDictionary<Guid, ConversionJob> _jobs = new();
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<ConversionJob>> _batchGroups = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Lock _workerLock = new();
    private readonly List<Task> _allWorkerTasks = [];

    private int _targetCpuWorkers;
    private int _activeCpuWorkers;
    private int _targetGpuWorkers;
    private int _activeGpuWorkers;

    public ConversionQueue(EngineRegistry registry, int cpuConcurrency = 0, int gpuConcurrency = 1)
    {
        _registry = registry;
        _targetCpuWorkers = cpuConcurrency > 0
            ? Math.Clamp(cpuConcurrency, 1, 16)
            : Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
        _targetGpuWorkers = Math.Clamp(gpuConcurrency, 1, 2);

        EnsureWorkers();
    }

    public int CpuConcurrency
    {
        get => Volatile.Read(ref _targetCpuWorkers);
        set
        {
            Volatile.Write(ref _targetCpuWorkers, Math.Clamp(value, 1, 16));
            EnsureWorkers();
        }
    }

    public int GpuConcurrency
    {
        get => Volatile.Read(ref _targetGpuWorkers);
        set
        {
            Volatile.Write(ref _targetGpuWorkers, Math.Clamp(value, 1, 2));
            EnsureWorkers();
        }
    }

    public event Action<ConversionJob>? JobUpdated;

    public ConversionJob Enqueue(ConversionRequest request)
    {
        var engine = _registry.FindEngine(request.SourceExtension, request.TargetExtension)
            ?? throw new InvalidOperationException(
                $"No available engine supports {request.SourceExtension} -> {request.TargetExtension}.");

        var lane = engine.GetExecutionLane(request.SourceExtension, request.TargetExtension);
        var job = new ConversionJob(request, engine.Id, lane);
        _jobs[job.Id] = job;
        Notify(job);

        var targetChannel = lane == ExecutionLane.Gpu ? _gpuChannel : _cpuChannel;
        targetChannel.Writer.TryWrite(job);
        return job;
    }

    public IReadOnlyList<ConversionJob> EnqueueBatch(IReadOnlyList<ConversionRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
            return [];

        if (requests.Count == 1)
            return [Enqueue(requests[0])];

        var firstEngine = _registry.FindEngine(requests[0].SourceExtension, requests[0].TargetExtension);
        if (firstEngine is not IBatchConverterEngine batchEngine ||
            !batchEngine.SupportsBatch(requests[0].TargetExtension) ||
            requests.Any(r => !ReferenceEquals(_registry.FindEngine(r.SourceExtension, r.TargetExtension), batchEngine) ||
                              !batchEngine.SupportsBatch(r.TargetExtension)))
        {
            return requests.Select(Enqueue).ToArray();
        }

        var jobs = new List<ConversionJob>(requests.Count);
        foreach (var req in requests)
        {
            var lane = batchEngine.GetExecutionLane(req.SourceExtension, req.TargetExtension);
            var job = new ConversionJob(req, batchEngine.Id, lane);
            _jobs[job.Id] = job;
            jobs.Add(job);
            Notify(job);
        }

        _batchGroups[jobs[0].Id] = jobs;
        var targetChannel = batchEngine.Lane == ExecutionLane.Gpu ? _gpuChannel : _cpuChannel;
        targetChannel.Writer.TryWrite(jobs[0]);
        return jobs;
    }

    public bool Cancel(Guid jobId)
    {
        if (!_jobs.TryGetValue(jobId, out var job))
            return false;

        job.CancellationTokenSource.Cancel();
        if (job.Status == ConversionJobStatus.Queued)
        {
            job.Status = ConversionJobStatus.Cancelled;
            Notify(job);
        }

        return true;
    }

    public void CancelAll()
    {
        foreach (var job in _jobs.Values)
        {
            if (job.Status is ConversionJobStatus.Queued or ConversionJobStatus.Running)
                Cancel(job.Id);
        }
    }

    public static string ResolveOutputPath(
        string inputPath,
        string targetExtension,
        string outputMode,
        string? customDirectory,
        string conflictPolicy)
    {
        var ext = "." + EngineRegistry.NormalizeExtension(targetExtension);
        var baseName = Path.GetFileNameWithoutExtension(inputPath);
        var dir = string.Equals(outputMode, "custom_folder", StringComparison.OrdinalIgnoreCase) &&
                  !string.IsNullOrWhiteSpace(customDirectory)
            ? customDirectory
            : Path.GetDirectoryName(inputPath) ?? Environment.CurrentDirectory;

        Directory.CreateDirectory(dir);
        var candidate = Path.Combine(dir, baseName + ext);

        if (string.Equals(conflictPolicy, "overwrite", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(candidate, inputPath, StringComparison.OrdinalIgnoreCase))
        {
            return candidate;
        }

        var index = 1;
        while (File.Exists(candidate) || string.Equals(candidate, inputPath, StringComparison.OrdinalIgnoreCase))
        {
            candidate = Path.Combine(dir, $"{baseName} ({index}){ext}");
            index++;
        }

        return candidate;
    }

    private void EnsureWorkers()
    {
        lock (_workerLock)
        {
            while (_activeCpuWorkers < _targetCpuWorkers)
            {
                _activeCpuWorkers++;
                _allWorkerTasks.Add(Task.Run(() => RunLaneAsync(ExecutionLane.Cpu, _cpuChannel.Reader)));
            }

            while (_activeGpuWorkers < _targetGpuWorkers)
            {
                _activeGpuWorkers++;
                _allWorkerTasks.Add(Task.Run(() => RunLaneAsync(ExecutionLane.Gpu, _gpuChannel.Reader)));
            }
        }
    }

    private async Task RunLaneAsync(ExecutionLane lane, ChannelReader<ConversionJob> reader)
    {
        try
        {
            while (!_shutdownCts.IsCancellationRequested)
            {
                if (ShouldRetireWorker(lane))
                    return;

                var job = await reader.ReadAsync(_shutdownCts.Token).ConfigureAwait(false);
                if (job.CancellationTokenSource.IsCancellationRequested || job.Status == ConversionJobStatus.Cancelled)
                {
                    job.Status = ConversionJobStatus.Cancelled;
                    Notify(job);
                    continue;
                }

                await ExecuteJobAsync(job).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (ChannelClosedException)
        {
            // Normal shutdown.
        }
    }

    private bool ShouldRetireWorker(ExecutionLane lane)
    {
        lock (_workerLock)
        {
            if (lane == ExecutionLane.Cpu && _activeCpuWorkers > _targetCpuWorkers)
            {
                _activeCpuWorkers--;
                return true;
            }

            if (lane == ExecutionLane.Gpu && _activeGpuWorkers > _targetGpuWorkers)
            {
                _activeGpuWorkers--;
                return true;
            }

            return false;
        }
    }

    private async Task ExecuteJobAsync(ConversionJob job)
    {
        if (_batchGroups.TryRemove(job.Id, out var batchJobs))
        {
            await ExecuteBatchJobsAsync(batchJobs).ConfigureAwait(false);
            return;
        }

        var engine = _registry.FindEngine(job.Request.SourceExtension, job.Request.TargetExtension);
        if (engine is null)
        {
            job.Status = ConversionJobStatus.Failed;
            job.ErrorMessage = "Engine is no longer available.";
            Notify(job);
            return;
        }

        var sw = Stopwatch.StartNew();
        job.Status = ConversionJobStatus.Running;
        job.Progress = 0;
        Notify(job);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            _shutdownCts.Token,
            job.CancellationTokenSource.Token);

        var progress = new Progress<ConversionProgress>(p =>
        {
            job.Progress = Math.Clamp(p.Percentage, 0, 100);
            job.Stage = p.Stage;
            Notify(job);
        });

        try
        {
            var result = await engine.ConvertAsync(job.Request, progress, linkedCts.Token).ConfigureAwait(false);
            sw.Stop();
            job.Elapsed = result.Elapsed > TimeSpan.Zero ? result.Elapsed : sw.Elapsed;

            if (result.Success)
            {
                job.Status = ConversionJobStatus.Completed;
                job.Progress = 100;
                if (!string.IsNullOrWhiteSpace(result.OutputPath))
                    job.OutputPath = result.OutputPath;
            }
            else
            {
                job.Status = ConversionJobStatus.Failed;
                job.ErrorMessage = result.ErrorMessage ?? "Conversion failed.";
            }
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            job.Elapsed = sw.Elapsed;
            job.Status = ConversionJobStatus.Cancelled;
        }
        catch (Exception ex)
        {
            sw.Stop();
            job.Elapsed = sw.Elapsed;
            job.Status = ConversionJobStatus.Failed;
            job.ErrorMessage = ex.Message;
        }

        Notify(job);
    }

    private async Task ExecuteBatchJobsAsync(IReadOnlyList<ConversionJob> batchJobs)
    {
        var activeJobs = new List<ConversionJob>(batchJobs.Count);
        foreach (var j in batchJobs)
        {
            if (j.CancellationTokenSource.IsCancellationRequested || j.Status == ConversionJobStatus.Cancelled)
            {
                j.Status = ConversionJobStatus.Cancelled;
                Notify(j);
            }
            else
            {
                activeJobs.Add(j);
            }
        }

        if (activeJobs.Count == 0)
            return;

        var firstReq = activeJobs[0].Request;
        if (_registry.FindEngine(firstReq.SourceExtension, firstReq.TargetExtension) is not IBatchConverterEngine batchEngine)
        {
            foreach (var j in activeJobs)
            {
                j.Status = ConversionJobStatus.Failed;
                j.ErrorMessage = "Engine is no longer available.";
                Notify(j);
            }
            return;
        }

        var sw = Stopwatch.StartNew();
        foreach (var j in activeJobs)
        {
            j.Status = ConversionJobStatus.Running;
            j.Progress = 0;
            Notify(j);
        }

        var tokens = new CancellationToken[activeJobs.Count + 1];
        tokens[0] = _shutdownCts.Token;
        for (var i = 0; i < activeJobs.Count; i++)
            tokens[i + 1] = activeJobs[i].CancellationTokenSource.Token;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(tokens);
        var progress = new Progress<(int Index, ConversionProgress Progress)>(update =>
        {
            if (update.Index >= 0 && update.Index < activeJobs.Count)
            {
                var target = activeJobs[update.Index];
                target.Progress = Math.Clamp(update.Progress.Percentage, 0, 100);
                target.Stage = update.Progress.Stage;
                Notify(target);
            }
        });

        try
        {
            var requests = activeJobs.Select(j => j.Request).ToArray();
            var results = await batchEngine.ConvertBatchAsync(requests, progress, linkedCts.Token).ConfigureAwait(false);
            sw.Stop();

            for (var i = 0; i < activeJobs.Count; i++)
            {
                var j = activeJobs[i];
                var res = i < results.Count
                    ? results[i]
                    : new ConversionResult(false, null, "Batch result missing.");

                j.Elapsed = res.Elapsed > TimeSpan.Zero ? res.Elapsed : sw.Elapsed;
                if (res.Success)
                {
                    j.Status = ConversionJobStatus.Completed;
                    j.Progress = 100;
                    if (!string.IsNullOrWhiteSpace(res.OutputPath))
                        j.OutputPath = res.OutputPath;
                }
                else
                {
                    j.Status = ConversionJobStatus.Failed;
                    j.ErrorMessage = res.ErrorMessage ?? "Conversion failed.";
                }

                Notify(j);
            }
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            foreach (var j in activeJobs)
            {
                j.Elapsed = sw.Elapsed;
                j.Status = ConversionJobStatus.Cancelled;
                Notify(j);
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            foreach (var j in activeJobs)
            {
                j.Elapsed = sw.Elapsed;
                j.Status = ConversionJobStatus.Failed;
                j.ErrorMessage = ex.Message;
                Notify(j);
            }
        }
    }

    private void Notify(ConversionJob job) => JobUpdated?.Invoke(job);

    public async ValueTask DisposeAsync()
    {
        _cpuChannel.Writer.TryComplete();
        _gpuChannel.Writer.TryComplete();
        await _shutdownCts.CancelAsync().ConfigureAwait(false);

        try
        {
            await Task.WhenAll(_allWorkerTasks).ConfigureAwait(false);
        }
        catch
        {
            // Ignore cancellation exceptions during teardown.
        }

        foreach (var job in _jobs.Values)
            job.CancellationTokenSource.Dispose();

        _shutdownCts.Dispose();
    }
}
