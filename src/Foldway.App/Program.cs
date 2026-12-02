using Avalonia;
using Foldway.Core.Shell;

namespace Foldway.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var parsed = ParseStartupArgs(args);

        if (!SingleInstanceIpcServer.TryAcquirePrimaryInstance(out var instanceMutex))
        {
            if (!parsed.BackgroundOnly)
            {
                var msg = parsed.InitialMessage ?? new ShellIpcMessage
                {
                    Command = "open",
                    TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                _ = SingleInstanceIpcServer.TrySendMessageAsync(msg).GetAwaiter().GetResult();
            }

            return 0;
        }

        try
        {
            App.ConfigureStartup(instanceMutex!, parsed.StartHidden, parsed.InitialMessage);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        finally
        {
            instanceMutex?.Dispose();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    private sealed record StartupOptions(
        bool StartHidden,
        bool BackgroundOnly,
        ShellIpcMessage? InitialMessage);

    private static StartupOptions ParseStartupArgs(string[] args)
    {
        if (args.Length == 0)
            return new StartupOptions(false, false, null);

        var startHidden = false;
        var backgroundOnly = false;
        string? command = null;
        string? targetExt = null;
        string? presetId = null;
        var files = new List<string>();
        var parsingOptions = true;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (parsingOptions)
            {
                if (arg == "--")
                {
                    parsingOptions = false;
                    continue;
                }

                if (string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase))
                {
                    startHidden = true;
                    backgroundOnly = true;
                    continue;
                }

                if (string.Equals(arg, "--shell-picker", StringComparison.OrdinalIgnoreCase))
                {
                    startHidden = true;
                    command = "picker";
                    continue;
                }

                if (string.Equals(arg, "--shell-convert", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    startHidden = true;
                    command = "convert";
                    targetExt = args[++i];
                    continue;
                }

                if (string.Equals(arg, "--preset", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    presetId = args[++i];
                    continue;
                }
            }

            if (!string.IsNullOrWhiteSpace(arg))
                files.Add(arg);
        }

        if (command is not null && files.Count > 0)
        {
            return new StartupOptions(
                StartHidden: true,
                BackgroundOnly: false,
                InitialMessage: new ShellIpcMessage
                {
                    Command = command,
                    TargetExtension = targetExt,
                    PresetId = presetId,
                    Files = files,
                    TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
        }

        if (files.Count > 0)
        {
            return new StartupOptions(
                StartHidden: true,
                BackgroundOnly: false,
                InitialMessage: new ShellIpcMessage
                {
                    Command = "picker",
                    Files = files,
                    TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
        }

        return new StartupOptions(startHidden, backgroundOnly, null);
    }
}
