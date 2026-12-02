using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Foldway.App.ViewModels;
using Foldway.App.Views;
using Foldway.Core.Engines;
using Foldway.Core.Engines.Archive;
using Foldway.Core.Engines.Data;
using Foldway.Core.Engines.Document;
using Foldway.Core.Engines.Image;
using Foldway.Core.Engines.Media;
using Foldway.Core.Engines.Office;
using Foldway.Core.Engines.Pdf;
using Foldway.Core.Engines.Subtitle;
using Foldway.Core.Localization;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Foldway.Core.Settings;
using Foldway.Core.Shell;
using Foldway.Core.Updates;

namespace Foldway.App;

public sealed class App : Application
{
    private static Mutex? _startupMutex;
    private static bool _startHidden;
    private static ShellIpcMessage? _startupMessage;

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private ConversionQueue? _queue;
    private SingleInstanceIpcServer? _ipcServer;
    private MiniPopupViewModel? _miniPopupVm;
    private MiniPopupWindow? _miniPopupWindow;
    private MainWindow? _mainWindow;
    private MainWindowViewModel? _mainVm;
    private TrayIcon? _trayIcon;
    private Timer? _backgroundIdleTimer;

    private EngineRegistry? _registry;
    private PresetRegistry? _presets;
    private LocalizationService? _loc;

    internal static void ConfigureStartup(Mutex mutex, bool startHidden, ShellIpcMessage? initialMessage)
    {
        _startupMutex = mutex;
        _startHidden = startHidden;
        _startupMessage = initialMessage;
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var settingsStore = new SettingsStore();
            var settings = settingsStore.Load();

            var loc = new LocalizationService();
            loc.SetLanguage(settings.Language);
            _loc = loc;

            var engineManager = new EngineManager(settings, settingsStore);
            var dataEngine = new NativeDataConverterEngine();
            var subtitleEngine = new NativeSubtitleEngine();
            var sevenZipEngine = new SevenZipArchiveEngine(() =>
                settings.ManualEnginePaths.TryGetValue("7zip", out var p) ? p : null);
            var ffmpegEngine = new FfmpegConverterEngine(engineManager);
            var libvipsEngine = new LibvipsConverterEngine(engineManager);
            var officeEngine = new OfficeConverterEngine(settings);
            var pandocEngine = new PandocConverterEngine(engineManager);
            var pdfEngine = new PdfConverterEngine(engineManager, libvipsEngine);

            var registry = new EngineRegistry();
            registry.Register(dataEngine);
            registry.Register(subtitleEngine);
            registry.Register(sevenZipEngine);
            registry.Register(ffmpegEngine);
            registry.Register(libvipsEngine);
            registry.Register(officeEngine);
            registry.Register(pandocEngine);
            registry.Register(pdfEngine);
            _registry = registry;

            var presets = new PresetRegistry();
            _presets = presets;
            _queue = new ConversionQueue(registry, settings.CpuConcurrency, settings.GpuConcurrency);
            var updateService = new AppUpdateService(settings, settingsStore);

            var mainVm = new MainWindowViewModel(
                settingsStore,
                settings,
                loc,
                registry,
                presets,
                _queue,
                engineManager,
                updateService,
                dataEngine,
                sevenZipEngine,
                ffmpegEngine,
                libvipsEngine,
                officeEngine,
                pandocEngine,
                pdfEngine);
            mainVm.RequestAppShutdown = () => Dispatcher.UIThread.Post(() => desktop.Shutdown());
            mainVm.OnStartupInitialized = WriteShellCache;
            _mainVm = mainVm;

            var miniPopupVm = new MiniPopupViewModel(
                settings,
                loc,
                registry,
                presets,
                _queue,
                engineManager);
            miniPopupVm.ShowPopupRequested = ShowMiniPopup;
            miniPopupVm.ClosePopupRequested = HideMiniPopupAndMaybeShutdown;
            _miniPopupVm = miniPopupVm;

            _ipcServer = new SingleInstanceIpcServer();
            _ipcServer.MessageReceived += msg => Dispatcher.UIThread.Post(() => HandleIncomingIpc(msg));
            _ipcServer.Start();

            loc.LanguageChanged += WriteShellCache;
            engineManager.EngineChanged += _ => WriteShellCache();
            InitializeTrayIcon(desktop, loc);

            if (!_startHidden)
            {
                ShowMainWindow();
            }
            else if (_startupMessage is null)
            {
                _backgroundIdleTimer = new Timer(
                    _ => Dispatcher.UIThread.Post(ShutdownIfIdle),
                    null,
                    TimeSpan.FromSeconds(15),
                    Timeout.InfiniteTimeSpan);
            }

            _ = InitializeServicesAsync(engineManager);

            desktop.ShutdownRequested += (_, _) =>
            {
                _trayIcon?.Dispose();
                _trayIcon = null;
                _backgroundIdleTimer?.Dispose();
                _mainVm?.Dispose();
                _miniPopupVm?.Dispose();
                if (_ipcServer is not null)
                    _ipcServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
                if (_queue is not null)
                    _queue.DisposeAsync().AsTask().GetAwaiter().GetResult();
                _startupMutex?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeServicesAsync(EngineManager engineManager)
    {
        if (_startupMessage is not null)
        {
            await engineManager.LoadManifestAsync(preferRemote: false).ConfigureAwait(false);
            var startupMsg = _startupMessage;
            _startupMessage = null;
            Dispatcher.UIThread.Post(() => HandleIncomingIpc(startupMsg));
        }

        if (!_startHidden || !File.Exists(ShellCacheBuilder.GetDefaultCachePath()))
            await Task.Run(WriteShellCache).ConfigureAwait(false);
    }

    private void HandleIncomingIpc(ShellIpcMessage msg)
    {
        _backgroundIdleTimer?.Dispose();
        _backgroundIdleTimer = null;

        if (string.Equals(msg.Command, "open", StringComparison.OrdinalIgnoreCase))
        {
            ShowMainWindow();
            return;
        }

        if (string.Equals(msg.Command, "ping", StringComparison.OrdinalIgnoreCase))
            return;

        _miniPopupVm?.HandleShellMessage(msg);
    }

    private void ShowMainWindow()
    {
        if (_desktop is null || _mainVm is null)
            return;

        _backgroundIdleTimer?.Dispose();
        _backgroundIdleTimer = null;

        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow { DataContext = _mainVm };
            _mainWindow.Closed += (_, _) =>
            {
                _mainWindow = null;
                if (_miniPopupWindow is not { IsVisible: true })
                    _desktop?.Shutdown();
            };
            _desktop.MainWindow = _mainWindow;
            _mainWindow.Show();
            _mainVm.NotifyMainWindowOpened();
        }
        else
        {
            if (!_mainWindow.IsVisible)
                _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            _mainVm.NotifyMainWindowOpened();
        }
    }

    private void ShowMiniPopup()
    {
        if (_miniPopupVm is null)
            return;

        if (_miniPopupWindow is null)
        {
            _miniPopupWindow = new MiniPopupWindow { DataContext = _miniPopupVm };
            _miniPopupWindow.Closed += (_, _) =>
            {
                _miniPopupWindow = null;
                if (_mainWindow is not { IsVisible: true })
                    _desktop?.Shutdown();
            };
        }

        _miniPopupWindow.ShowNearTray();
    }

    private void HideMiniPopupAndMaybeShutdown()
    {
        if (_miniPopupWindow is not null)
        {
            _miniPopupWindow.Close();
            _miniPopupWindow = null;
        }

        if (_mainWindow is not { IsVisible: true })
            _desktop?.Shutdown();
    }

    private void ShutdownIfIdle()
    {
        if (_mainWindow is { IsVisible: true } || _miniPopupWindow is { IsVisible: true })
            return;

        _desktop?.Shutdown();
    }

    private void WriteShellCache()
    {
        if (_registry is null || _presets is null || _loc is null)
            return;

        try
        {
            var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Foldway.App.exe");
            var doc = ShellCacheBuilder.Build(_registry, _presets, _loc, exePath, _ipcServer?.PipeName);
            ShellCacheBuilder.WriteAtomic(doc);
        }
        catch
        {
            // Non-fatal: cache write failure should never crash the app.
        }
    }

    private void InitializeTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, LocalizationService loc)
    {
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://Foldway.App/Assets/foldway.ico"));
            var openItem = new NativeMenuItem(loc["shell.open_app"]);
            openItem.Click += (_, _) => Dispatcher.UIThread.Post(ShowMainWindow);

            var exitItem = new NativeMenuItem(loc["popup.close"]);
            exitItem.Click += (_, _) => Dispatcher.UIThread.Post(() => desktop.Shutdown());

            var menu = new NativeMenu();
            menu.Items.Add(openItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            loc.LanguageChanged += () => Dispatcher.UIThread.Post(() =>
            {
                openItem.Header = loc["shell.open_app"];
                exitItem.Header = loc["popup.close"];
            });

            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "Foldway",
                Menu = menu,
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => Dispatcher.UIThread.Post(ShowMainWindow);

            TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
        }
        catch
        {
            // Non-fatal if platform tray is unavailable.
        }
    }
}
