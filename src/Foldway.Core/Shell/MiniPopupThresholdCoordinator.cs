using Foldway.Core.Models;

namespace Foldway.Core.Shell;

public enum MiniPopupThresholdOutcome
{
    ProgressVisible,
    CompletedDirect,
    CompletedAfterProgress,
    FailedDirect,
    FailedAfterProgress
}

public sealed record MiniPopupBatchSnapshot(
    MiniPopupThresholdOutcome Outcome,
    double AverageProgress,
    string? Stage,
    IReadOnlyList<ConversionJob> Jobs);

/// <summary>
/// Implements the 500 ms smart threshold: fast conversions skip the progress window
/// and show the completion card directly; slower ones reveal progress once the threshold elapses.
/// </summary>
public sealed class MiniPopupThresholdCoordinator : IDisposable
{
    private readonly TimeSpan _threshold;
    private readonly Lock _lock = new();
    private readonly HashSet<Guid> _trackedIds = [];
    private readonly List<ConversionJob> _jobs = [];

    private Timer? _timer;
    private bool _progressShown;
    private bool _finished;
    private bool _disposed;

    public MiniPopupThresholdCoordinator(TimeSpan? threshold = null)
    {
        _threshold = threshold ?? TimeSpan.FromMilliseconds(500);
    }

    public event Action<MiniPopupBatchSnapshot>? StateChanged;

    public bool IsFinished
    {
        get { lock (_lock) return _finished; }
    }

    public bool ProgressWasShown
    {
        get { lock (_lock) return _progressShown; }
    }

    public void StartTracking(IReadOnlyList<ConversionJob> jobs, bool alreadyVisible = false)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        if (jobs.Count == 0)
            return;

        MiniPopupBatchSnapshot? immediate = null;

        lock (_lock)
        {
            if (_disposed)
                return;

            _timer?.Dispose();
            _timer = null;
            _trackedIds.Clear();
            _jobs.Clear();
            _finished = false;
            _progressShown = alreadyVisible;

            foreach (var job in jobs)
            {
                _trackedIds.Add(job.Id);
                _jobs.Add(job);
            }

            if (TryBuildFinishedSnapshotLocked(out var finishedSnap))
            {
                _finished = true;
                immediate = finishedSnap;
            }
            else if (alreadyVisible || _threshold <= TimeSpan.Zero)
            {
                _progressShown = true;
                immediate = BuildProgressSnapshotLocked();
            }
            else
            {
                _timer = new Timer(_ => OnThresholdElapsed(), null, _threshold, Timeout.InfiniteTimeSpan);
            }
        }

        if (immediate is not null)
            StateChanged?.Invoke(immediate);
    }

    public void HandleJobUpdated(ConversionJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        MiniPopupBatchSnapshot? emit = null;
        lock (_lock)
        {
            if (_disposed || _finished || !_trackedIds.Contains(job.Id))
                return;

            if (TryBuildFinishedSnapshotLocked(out var finishedSnap))
            {
                _finished = true;
                _timer?.Dispose();
                _timer = null;
                emit = finishedSnap;
            }
            else if (_progressShown)
            {
                emit = BuildProgressSnapshotLocked();
            }
        }

        if (emit is not null)
            StateChanged?.Invoke(emit);
    }

    private void OnThresholdElapsed()
    {
        MiniPopupBatchSnapshot? emit = null;
        lock (_lock)
        {
            if (_disposed || _finished || _progressShown)
                return;

            _progressShown = true;
            _timer?.Dispose();
            _timer = null;
            emit = BuildProgressSnapshotLocked();
        }

        if (emit is not null)
            StateChanged?.Invoke(emit);
    }

    private bool TryBuildFinishedSnapshotLocked(out MiniPopupBatchSnapshot snapshot)
    {
        var allDone = _jobs.All(j =>
            j.Status is ConversionJobStatus.Completed or ConversionJobStatus.Failed or ConversionJobStatus.Cancelled);

        if (!allDone)
        {
            snapshot = default!;
            return false;
        }

        var allSuccess = _jobs.All(j => j.Status == ConversionJobStatus.Completed);
        var outcome = allSuccess
            ? (_progressShown ? MiniPopupThresholdOutcome.CompletedAfterProgress : MiniPopupThresholdOutcome.CompletedDirect)
            : (_progressShown ? MiniPopupThresholdOutcome.FailedAfterProgress : MiniPopupThresholdOutcome.FailedDirect);

        snapshot = new MiniPopupBatchSnapshot(
            outcome,
            allSuccess ? 100.0 : ComputeAverageProgressLocked(),
            null,
            _jobs.ToArray());
        return true;
    }

    private MiniPopupBatchSnapshot BuildProgressSnapshotLocked()
    {
        var running = _jobs.FirstOrDefault(j => j.Status == ConversionJobStatus.Running);
        return new MiniPopupBatchSnapshot(
            MiniPopupThresholdOutcome.ProgressVisible,
            ComputeAverageProgressLocked(),
            running?.Stage,
            _jobs.ToArray());
    }

    private double ComputeAverageProgressLocked()
    {
        if (_jobs.Count == 0)
            return 0;

        var total = 0.0;
        foreach (var j in _jobs)
        {
            total += j.Status == ConversionJobStatus.Completed ? 100.0 : Math.Clamp(j.Progress, 0, 100);
        }

        return total / _jobs.Count;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _trackedIds.Clear();
            _jobs.Clear();
        }
    }
}
