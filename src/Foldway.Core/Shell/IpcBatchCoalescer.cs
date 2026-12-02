namespace Foldway.Core.Shell;

/// <summary>
/// Coalesces rapid multi-file Explorer invocations arriving within a short time window
/// into a single batch <see cref="ShellIpcMessage"/>.
/// </summary>
public sealed class IpcBatchCoalescer : IDisposable
{
    private readonly TimeSpan _window;
    private readonly Lock _lock = new();

    private ShellIpcMessage? _pending;
    private Timer? _timer;
    private bool _disposed;

    public IpcBatchCoalescer(TimeSpan? window = null)
    {
        _window = window ?? TimeSpan.FromMilliseconds(150);
    }

    public event Action<ShellIpcMessage>? BatchReady;

    public void Submit(ShellIpcMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Files.Count == 0 &&
            (string.Equals(message.Command, "open", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(message.Command, "ping", StringComparison.OrdinalIgnoreCase)))
        {
            Flush();
            BatchReady?.Invoke(CloneMessage(message));
            return;
        }

        if (_window <= TimeSpan.Zero)
        {
            BatchReady?.Invoke(CloneMessage(message));
            return;
        }

        ShellIpcMessage? flushImmediately = null;
        lock (_lock)
        {
            if (_disposed)
                return;

            if (_pending is not null && !CanMerge(_pending, message))
            {
                flushImmediately = _pending;
                _pending = null;
            }

            if (_pending is null)
            {
                _pending = CloneMessage(message);
            }
            else
            {
                MergeFiles(_pending.Files, message.Files);
            }

            _timer?.Dispose();
            _timer = new Timer(_ => Flush(), null, _window, Timeout.InfiniteTimeSpan);
        }

        if (flushImmediately is not null)
            BatchReady?.Invoke(flushImmediately);
    }

    public void Flush()
    {
        ShellIpcMessage? ready;
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            ready = _pending;
            _pending = null;
        }

        if (ready is not null)
            BatchReady?.Invoke(ready);
    }

    private static bool CanMerge(ShellIpcMessage a, ShellIpcMessage b)
        => string.Equals(a.Command, b.Command, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(a.TargetExtension ?? string.Empty, b.TargetExtension ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(a.PresetId ?? string.Empty, b.PresetId ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private static void MergeFiles(List<string> destination, IReadOnlyList<string> incoming)
    {
        var seen = new HashSet<string>(destination, StringComparer.OrdinalIgnoreCase);
        foreach (var path in incoming)
        {
            if (!string.IsNullOrWhiteSpace(path) && seen.Add(path))
                destination.Add(path);
        }
    }

    private static ShellIpcMessage CloneMessage(ShellIpcMessage src)
    {
        var files = new List<string>(src.Files.Count);
        MergeFiles(files, src.Files);
        return new ShellIpcMessage
        {
            Command = src.Command,
            Files = files,
            TargetExtension = src.TargetExtension,
            PresetId = src.PresetId,
            TimestampMs = src.TimestampMs
        };
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _pending = null;
        }
    }
}
