using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Foldway.Core.Models;

namespace Foldway.Core.Shell;

public sealed class SingleInstanceIpcServer : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _pipeName;
    private readonly IpcBatchCoalescer _coalescer;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;

    public SingleInstanceIpcServer(string? pipeName = null, TimeSpan? coalescingWindow = null)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? ShellCacheBuilder.GetCurrentUserPipeName() : pipeName;
        _coalescer = new IpcBatchCoalescer(coalescingWindow);
        _coalescer.BatchReady += msg => MessageReceived?.Invoke(msg);
    }

    public string PipeName => _pipeName;

    public event Action<ShellIpcMessage>? MessageReceived;

    public static bool TryAcquirePrimaryInstance(out Mutex? mutex, string? mutexName = null)
    {
        var name = string.IsNullOrWhiteSpace(mutexName)
            ? $"Local\\Foldway.SingleInstance.{ShellCacheBuilder.GetCurrentUserSid()}"
            : mutexName;

        var candidate = new Mutex(initiallyOwned: true, name, out var createdNew);
        if (createdNew)
        {
            mutex = candidate;
            return true;
        }

        candidate.Dispose();
        mutex = null;
        return false;
    }

    public static async Task<bool> TrySendMessageAsync(
        ShellIpcMessage message,
        string? pipeName = null,
        int connectTimeoutMs = 1500,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var targetPipe = string.IsNullOrWhiteSpace(pipeName) ? ShellCacheBuilder.GetCurrentUserPipeName() : pipeName;

        try
        {
            await using var client = new NamedPipeClientStream(
                ".",
                targetPipe,
                PipeDirection.Out,
                PipeOptions.Asynchronous);

            await client.ConnectAsync(connectTimeoutMs, ct).ConfigureAwait(false);
            var json = JsonSerializer.Serialize(message, CompactJsonContext.Default.ShellIpcMessage) + "\n";
            var bytes = Utf8NoBom.GetBytes(json);
            await client.WriteAsync(bytes, ct).ConfigureAwait(false);
            await client.FlushAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Start()
    {
        if (_listenTask is not null)
            return;

        _listenTask = Task.Run(ListenLoopAsync);
    }

    private async Task ListenLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                var connectedServer = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connectedServer));
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch
            {
                server?.Dispose();
                try
                {
                    await Task.Delay(50, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server)
    {
        await using (server)
        {
            try
            {
                using var reader = new StreamReader(server, Utf8NoBom, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                while (!_cts.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (line is null)
                        break;

                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    var msg = JsonSerializer.Deserialize(line, CompactJsonContext.Default.ShellIpcMessage);
                    if (msg is not null)
                        _coalescer.Submit(msg);
                }
            }
            catch
            {
                // Ignore malformed or disconnected client streams.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_listenTask is not null)
        {
            try
            {
                await _listenTask.ConfigureAwait(false);
            }
            catch
            {
                // Normal teardown.
            }
        }

        _coalescer.Dispose();
        _cts.Dispose();
    }
}
