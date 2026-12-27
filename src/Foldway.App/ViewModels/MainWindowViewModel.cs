using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using Foldway.Core.Abstractions;
using Foldway.Core.Engines;
using Foldway.Core.Engines.Archive;
using Foldway.Core.Engines.Data;
using Foldway.Core.Engines.Document;
using Foldway.Core.Engines.Image;
using Foldway.Core.Engines.Media;
using Foldway.Core.Engines.Office;
using Foldway.Core.Engines.Pdf;
using Foldway.Core.Localization;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Foldway.Core.Settings;
using Foldway.Core.Shell;
using Foldway.Core.Updates;

namespace Foldway.App.ViewModels;

public sealed class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly EngineRegistry _registry;
    private readonly PresetRegistry _presets;
    private readonly ConversionQueue _queue;
    private readonly EngineManager _engineManager;
    private readonly AppUpdateService _updateService;
    private readonly NativeDataConverterEngine _dataEngine;
    private readonly SevenZipArchiveEngine _sevenZipEngine;
    private readonly FfmpegConverterEngine _ffmpegEngine;
    private readonly LibvipsConverterEngine _libvipsEngine;
    private readonly OfficeConverterEngine _officeEngine;
    private readonly PandocConverterEngine _pandocEngine;
    private readonly PdfConverterEngine _pdfEngine;
    private readonly Dictionary<Guid, QueueItemViewModel> _jobMap = [];
    private readonly Dictionary<string, CancellationTokenSource> _activeDownloads = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _onboardingCts;
    private CancellationTokenSource? _updateDownloadCts;
    private CancellationTokenSource? _savedToastCts;
    private string _activeTab = "convert";
    private string? _selectedBatchTarget;
    private LanguageOption _selectedLanguageOption;
    private int _cpuConcurrency;
    private int _gpuConcurrency;
    private bool _isSameFolderOutput;
    private string _customOutputDirectory;
    private bool _isRenameConflict;
    private string _manualSevenZipPath;
    private bool _showSavedBanner;
    private bool _showOnboarding;
    private bool _isOnboardingInstalling;
    private double _onboardingProgress;
    private string _onboardingStatusText = string.Empty;
    private bool _isCheckingManifest;
    private string _manifestStatusText = string.Empty;
    private bool _isClassicMenuRegistered;
    private bool _isSparseMenuRegistered;
    private bool _isUpdatingShellRegistration;
    private bool _isSyncingShellToggles;
    private string _shellRegistrationMessage = string.Empty;
    private readonly ContextMenuDetectionResult _shellEnv;
    private bool _mainWindowOpenedTriggered;
    private bool _checkForUpdatesOnStartup;
    private bool _isCheckingAppUpdate;
    private AppUpdateInfo? _availableUpdate;
    private bool _isUpdateBannerDismissed;
    private bool _isDownloadingAppUpdate;
    private double _updateDownloadProgress;
    private string? _downloadedInstallerPath;
    private string _updateDownloadError = string.Empty;
    private string _settingsUpdateStatusText = string.Empty;

    public MainWindowViewModel(
        SettingsStore settingsStore,
        AppSettings settings,
        LocalizationService loc,
        EngineRegistry registry,
        PresetRegistry presets,
        ConversionQueue queue,
        EngineManager engineManager,
        AppUpdateService updateService,
        NativeDataConverterEngine dataEngine,
        SevenZipArchiveEngine sevenZipEngine,
        FfmpegConverterEngine ffmpegEngine,
        LibvipsConverterEngine libvipsEngine,
        OfficeConverterEngine officeEngine,
        PandocConverterEngine pandocEngine,
        PdfConverterEngine pdfEngine)
    {
        _settingsStore = settingsStore;
        _settings = settings;
        _loc = loc;
        _registry = registry;
        _presets = presets;
        _queue = queue;
        _engineManager = engineManager;
        _updateService = updateService;
        _dataEngine = dataEngine;
        _sevenZipEngine = sevenZipEngine;
        _ffmpegEngine = ffmpegEngine;
        _libvipsEngine = libvipsEngine;
        _officeEngine = officeEngine;
        _pandocEngine = pandocEngine;
        _pdfEngine = pdfEngine;
        _shellEnv = ShellRegistrationService.DetectContextMenuEnvironment();

        Strings = new StringsViewModel(_loc);

        ShowConvertTabCommand = new RelayCommand(() => ActiveTab = "convert");
        ShowEnginesTabCommand = new RelayCommand(() => ActiveTab = "engines");
        ShowSettingsTabCommand = new RelayCommand(() => ActiveTab = "settings");
        StartConvertCommand = new RelayCommand(StartPendingConversions, () => HasStartableItems);
        CancelAllCommand = new RelayCommand(CancelAllActive, () => HasActiveJobs);
        ClearDoneCommand = new RelayCommand(ClearFinishedItems, () => HasFinishedItems);
        ResetSevenZipPathCommand = new RelayCommand(() => ManualSevenZipPath = string.Empty);
        CheckUpdatesCommand = new RelayCommand(() => _ = CheckUpdatesAsync(), () => !IsCheckingManifest);
        InstallOnboardingCommand = new RelayCommand(() => _ = InstallOnboardingAsync(), () => !IsOnboardingInstalling);
        SkipOnboardingCommand = new RelayCommand(SkipOnboarding, () => !IsOnboardingInstalling);
        CancelOnboardingCommand = new RelayCommand(CancelOnboarding, () => IsOnboardingInstalling);
        MergeStagedPdfsCommand = new RelayCommand(MergeStagedPdfs, () => CanMergeStagedPdfs);
        CombineStagedImagesToPdfCommand = new RelayCommand(CombineStagedImagesToPdf, () => CanCombineStagedImagesToPdf);
        ToggleClassicMenuCommand = new RelayCommand(ToggleClassicContextMenu, () => !IsUpdatingShellRegistration);
        ToggleSparseMenuCommand = new RelayCommand(() => _ = ToggleSparseContextMenuAsync(), () => !IsUpdatingShellRegistration && CanUseModernContextMenu);
        CheckAppUpdateNowCommand = new RelayCommand(() => _ = CheckForAppUpdateAsync(force: true), () => !IsCheckingAppUpdate && !IsDownloadingAppUpdate);
        DownloadAppUpdateCommand = new RelayCommand(() => _ = DownloadAppUpdateAsync(), () => AvailableUpdate is not null && !IsDownloadingAppUpdate && !IsUpdateReadyToInstall);
        CancelAppUpdateDownloadCommand = new RelayCommand(CancelAppUpdateDownload, () => IsDownloadingAppUpdate);
        InstallAppUpdateCommand = new RelayCommand(InstallDownloadedUpdate, () => IsUpdateReadyToInstall);
        DismissUpdateBannerCommand = new RelayCommand(DismissUpdateBanner, () => !IsDownloadingAppUpdate);

        _cpuConcurrency = _settings.CpuConcurrency;
        _gpuConcurrency = _settings.GpuConcurrency;
        _isSameFolderOutput = !string.Equals(_settings.OutputMode, "custom_folder", StringComparison.OrdinalIgnoreCase);
        _customOutputDirectory = _settings.CustomOutputDirectory;
        _isRenameConflict = !string.Equals(_settings.ConflictPolicy, "overwrite", StringComparison.OrdinalIgnoreCase);
        _manualSevenZipPath = _settings.ManualEnginePaths.TryGetValue("7zip", out var szPath) ? szPath : string.Empty;
        _showOnboarding = !_settings.HasCompletedOnboarding;
        _checkForUpdatesOnStartup = _settings.CheckForUpdatesOnStartup;

        InitializeLanguageOptions();
        _selectedLanguageOption = LanguageOptions.FirstOrDefault(o =>
            string.Equals(o.Code, _settings.Language, StringComparison.OrdinalIgnoreCase)) ?? LanguageOptions[0];

        _queue.JobUpdated += OnQueueJobUpdated;
        _loc.LanguageChanged += OnLanguageChanged;
        _engineManager.EngineChanged += OnEngineChanged;

        RebuildEngineCards();
        RebuildOnboardingItems();
    }

    public StringsViewModel Strings { get; }
    public ObservableCollection<QueueItemViewModel> Items { get; } = [];
    public ObservableCollection<string> BatchTargets { get; } = [];
    public ObservableCollection<EngineCardViewModel> EngineCards { get; } = [];
    public ObservableCollection<OnboardingEngineItemViewModel> OnboardingItems { get; } = [];
    public ObservableCollection<LanguageOption> LanguageOptions { get; } = [];

    public RelayCommand ShowConvertTabCommand { get; }
    public RelayCommand ShowEnginesTabCommand { get; }
    public RelayCommand ShowSettingsTabCommand { get; }
    public RelayCommand StartConvertCommand { get; }
    public RelayCommand CancelAllCommand { get; }
    public RelayCommand ClearDoneCommand { get; }
    public RelayCommand ResetSevenZipPathCommand { get; }
    public RelayCommand CheckUpdatesCommand { get; }
    public RelayCommand InstallOnboardingCommand { get; }
    public RelayCommand SkipOnboardingCommand { get; }
    public RelayCommand CancelOnboardingCommand { get; }
    public RelayCommand MergeStagedPdfsCommand { get; }
    public RelayCommand CombineStagedImagesToPdfCommand { get; }
    public RelayCommand ToggleClassicMenuCommand { get; }
    public RelayCommand ToggleSparseMenuCommand { get; }
    public RelayCommand CheckAppUpdateNowCommand { get; }
    public RelayCommand DownloadAppUpdateCommand { get; }
    public RelayCommand CancelAppUpdateDownloadCommand { get; }
    public RelayCommand InstallAppUpdateCommand { get; }
    public RelayCommand DismissUpdateBannerCommand { get; }

    public bool CanUseModernContextMenu => _shellEnv.IsWindows11;
    public bool CanToggleModernMenu => CanUseModernContextMenu && !IsUpdatingShellRegistration;
    public bool CanToggleClassicMenu => !IsUpdatingShellRegistration;
    public string ModernMenuSubtitleText => CanUseModernContextMenu ? _loc["settings.shell_modern_desc"] : _loc["settings.shell_win10_note"];
    public string AppVersionText => $"v{AppUpdateService.CurrentVersion}";
    public string CurrentVersionLabel => _loc.Format("settings.updates_current_version", AppVersionText);

    public bool IsClassicMenuRegistered
    {
        get => _isClassicMenuRegistered;
        private set
        {
            if (SetProperty(ref _isClassicMenuRegistered, value))
            {
                OnPropertyChanged(nameof(IsClassicMenuEnabled));
                OnPropertyChanged(nameof(ClassicMenuStatusText));
                OnPropertyChanged(nameof(ClassicMenuActionText));
            }
        }
    }

    public bool IsClassicMenuEnabled
    {
        get => _isClassicMenuRegistered;
        set
        {
            if (_isSyncingShellToggles || value == _isClassicMenuRegistered)
                return;

            SetClassicContextMenu(value);
        }
    }

    public bool IsSparseMenuRegistered
    {
        get => _isSparseMenuRegistered;
        private set
        {
            if (SetProperty(ref _isSparseMenuRegistered, value))
            {
                OnPropertyChanged(nameof(IsModernMenuEnabled));
                OnPropertyChanged(nameof(SparseMenuStatusText));
                OnPropertyChanged(nameof(SparseMenuActionText));
            }
        }
    }

    public bool IsModernMenuEnabled
    {
        get => _isSparseMenuRegistered;
        set
        {
            if (_isSyncingShellToggles || value == _isSparseMenuRegistered)
                return;

            if (!CanUseModernContextMenu)
            {
                OnPropertyChanged(nameof(IsModernMenuEnabled));
                return;
            }

            _ = SetModernContextMenuAsync(value);
        }
    }

    public bool IsUpdatingShellRegistration
    {
        get => _isUpdatingShellRegistration;
        private set
        {
            if (SetProperty(ref _isUpdatingShellRegistration, value))
            {
                OnPropertyChanged(nameof(CanToggleClassicMenu));
                OnPropertyChanged(nameof(CanToggleModernMenu));
                ToggleClassicMenuCommand.NotifyCanExecuteChanged();
                ToggleSparseMenuCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool CheckForUpdatesOnStartup
    {
        get => _checkForUpdatesOnStartup;
        set
        {
            if (SetProperty(ref _checkForUpdatesOnStartup, value))
            {
                _settings.CheckForUpdatesOnStartup = value;
                PersistSettings();
            }
        }
    }

    public bool IsCheckingAppUpdate
    {
        get => _isCheckingAppUpdate;
        private set
        {
            if (SetProperty(ref _isCheckingAppUpdate, value))
                CheckAppUpdateNowCommand.NotifyCanExecuteChanged();
        }
    }

    public AppUpdateInfo? AvailableUpdate
    {
        get => _availableUpdate;
        private set
        {
            if (SetProperty(ref _availableUpdate, value))
                RaiseUpdateBannerChanged();
        }
    }

    public bool IsDownloadingAppUpdate
    {
        get => _isDownloadingAppUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingAppUpdate, value))
                RaiseUpdateBannerChanged();
        }
    }

    public double UpdateDownloadProgress
    {
        get => _updateDownloadProgress;
        private set
        {
            if (SetProperty(ref _updateDownloadProgress, value))
                OnPropertyChanged(nameof(UpdateDownloadPercentText));
        }
    }

    public string UpdateDownloadPercentText => $"{UpdateDownloadProgress:F0}%";

    public string? DownloadedInstallerPath
    {
        get => _downloadedInstallerPath;
        private set
        {
            if (SetProperty(ref _downloadedInstallerPath, value))
                RaiseUpdateBannerChanged();
        }
    }

    public string UpdateDownloadError
    {
        get => _updateDownloadError;
        private set
        {
            if (SetProperty(ref _updateDownloadError, value))
                RaiseUpdateBannerChanged();
        }
    }

    public string SettingsUpdateStatusText
    {
        get => _settingsUpdateStatusText;
        private set
        {
            if (SetProperty(ref _settingsUpdateStatusText, value))
                OnPropertyChanged(nameof(HasSettingsUpdateStatus));
        }
    }

    public bool HasSettingsUpdateStatus => !string.IsNullOrWhiteSpace(SettingsUpdateStatusText);
    public bool ShowUpdateBanner => AvailableUpdate is not null && !_isUpdateBannerDismissed;
    public bool IsUpdateReadyToInstall => !string.IsNullOrWhiteSpace(DownloadedInstallerPath) && File.Exists(DownloadedInstallerPath);
    public bool HasUpdateDownloadError => !string.IsNullOrWhiteSpace(UpdateDownloadError);
    public bool IsUpdateBannerAvailable => ShowUpdateBanner && !IsDownloadingAppUpdate && !IsUpdateReadyToInstall && !HasUpdateDownloadError;
    public bool ShowUpdateBannerInfoBar => ShowUpdateBanner && !IsDownloadingAppUpdate && !IsUpdateReadyToInstall && !HasUpdateDownloadError;
    public bool CanDownloadUpdateAsset => AvailableUpdate is { InstallerAssetUrl.Length: > 0 };

    public string UpdateBannerMessage
    {
        get
        {
            if (AvailableUpdate is null)
                return string.Empty;

            if (IsUpdateReadyToInstall)
                return _loc.Format("update.banner_ready", AvailableUpdate.Version);

            if (IsDownloadingAppUpdate)
                return _loc.Format("update.banner_downloading", AvailableUpdate.Version);

            return _loc.Format("update.banner_available", AvailableUpdate.Version);
        }
    }

    public string UpdateAssetSizeText
        => AvailableUpdate is { InstallerAssetSize: > 0 } info
            ? FormatBytesShort(info.InstallerAssetSize)
            : string.Empty;

    public bool HasUpdateAssetSize => !string.IsNullOrEmpty(UpdateAssetSizeText);

    public Action? RequestAppShutdown { get; set; }
    public Action? OnStartupInitialized { get; set; }

    public string ShellRegistrationMessage
    {
        get => _shellRegistrationMessage;
        private set
        {
            if (SetProperty(ref _shellRegistrationMessage, value))
                OnPropertyChanged(nameof(HasShellRegistrationMessage));
        }
    }

    public bool HasShellRegistrationMessage => !string.IsNullOrWhiteSpace(ShellRegistrationMessage);
    public string ClassicMenuStatusText => IsClassicMenuRegistered ? _loc["settings.shell_registered"] : _loc["settings.shell_not_registered"];
    public string ClassicMenuActionText => IsClassicMenuRegistered ? _loc["settings.shell_unregister"] : _loc["settings.shell_register"];
    public string SparseMenuStatusText => IsSparseMenuRegistered ? _loc["settings.shell_registered"] : _loc["settings.shell_not_registered"];
    public string SparseMenuActionText => IsSparseMenuRegistered ? _loc["settings.shell_unregister"] : _loc["settings.shell_register"];

    public Action<string>? OpenFolderRequested { get; set; }
    public Func<string, string, Task<string?>>? BrowseExecutableRequested { get; set; }

    public void NotifyMainWindowOpened()
    {
        if (_mainWindowOpenedTriggered)
            return;

        _mainWindowOpenedTriggered = true;
        _ = RunMainWindowStartupTasksAsync();
    }

    private async Task RunMainWindowStartupTasksAsync()
    {
        try
        {
            await _engineManager.LoadManifestAsync(preferRemote: true).ConfigureAwait(false);
            if (_ffmpegEngine.IsAvailable())
                await _ffmpegEngine.EnsureGpuDetectedAsync().ConfigureAwait(false);

            var classic = ShellRegistrationService.IsClassicContextMenuRegistered(out _);
            var modern = _shellEnv.IsWindows11 && await ShellRegistrationService.IsWin11SparsePackageRegisteredAsync().ConfigureAwait(false);

            if (!_settings.HasAutoDetectedShellMenu)
            {
                if (!classic && !modern)
                {
                    var applied = await ShellRegistrationService.ApplyRecommendedContextMenuAsync().ConfigureAwait(false);
                    classic = applied.ClassicActive;
                    modern = applied.ModernActive;
                }

                _settings.HasAutoDetectedShellMenu = true;
                _settingsStore.Save(_settings);
            }

            Dispatcher.UIThread.Post(() =>
            {
                SyncShellToggleStates(classic, modern);
                RebuildEngineCards();
                RebuildOnboardingItems();
                RefreshAllStagedItems();
            });

            OnStartupInitialized?.Invoke();
        }
        catch
        {
            // Never disrupt main window startup on background init failures.
        }

        if (_settings.CheckForUpdatesOnStartup)
        {
            try
            {
                await Task.Delay(1200).ConfigureAwait(false);
                await CheckForAppUpdateAsync(force: false).ConfigureAwait(false);
            }
            catch
            {
                // Silent background startup check.
            }
        }
    }

    public string ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsConvertTab));
                OnPropertyChanged(nameof(IsEnginesTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                if (value == "engines")
                    RefreshEngineCardsState();
                else if (value == "settings")
                    _ = RefreshShellRegistrationStateAsync();
            }
        }
    }

    public bool IsConvertTab => ActiveTab == "convert";
    public bool IsEnginesTab => ActiveTab == "engines";
    public bool IsSettingsTab => ActiveTab == "settings";

    public bool ShowOnboarding
    {
        get => _showOnboarding;
        private set => SetProperty(ref _showOnboarding, value);
    }

    public bool IsOnboardingInstalling
    {
        get => _isOnboardingInstalling;
        private set
        {
            if (SetProperty(ref _isOnboardingInstalling, value))
            {
                InstallOnboardingCommand.NotifyCanExecuteChanged();
                SkipOnboardingCommand.NotifyCanExecuteChanged();
                CancelOnboardingCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public double OnboardingProgress
    {
        get => _onboardingProgress;
        private set => SetProperty(ref _onboardingProgress, value);
    }

    public string OnboardingStatusText
    {
        get => _onboardingStatusText;
        private set => SetProperty(ref _onboardingStatusText, value);
    }

    public bool IsCheckingManifest
    {
        get => _isCheckingManifest;
        private set
        {
            if (SetProperty(ref _isCheckingManifest, value))
                CheckUpdatesCommand.NotifyCanExecuteChanged();
        }
    }

    public string ManifestStatusText
    {
        get => _manifestStatusText;
        private set
        {
            if (SetProperty(ref _manifestStatusText, value))
                OnPropertyChanged(nameof(HasManifestStatus));
        }
    }

    public bool HasManifestStatus => !string.IsNullOrWhiteSpace(ManifestStatusText);

    public bool IsQueueEmpty => Items.Count == 0;
    public bool HasQueueItems => Items.Count > 0;
    public bool HasBatchTargets => BatchTargets.Count > 0;
    public bool CanMergeStagedPdfs => StagedPdfCount >= 2 && _pdfEngine.IsQpdfAvailable;
    public bool CanCombineStagedImagesToPdf => StagedImageForPdfCount >= 2;
    public bool HasBatchToolbar => HasBatchTargets || CanMergeStagedPdfs || CanCombineStagedImagesToPdf;
    public string MergeStagedPdfsLabel => _loc.Format("convert.pdf_merge", StagedPdfCount);
    public string CombineStagedImagesToPdfLabel => _loc.Format("convert.pdf_combine_images", StagedImageForPdfCount);
    public bool HasStartableItems => Items.Any(i => i.IsSupported && i.IsStaged && !string.IsNullOrEmpty(i.SelectedTarget));
    public bool HasActiveJobs => Items.Any(i => i.CanCancel);
    public bool HasFinishedItems => Items.Any(i => !i.IsStaged && !i.CanCancel);

    private int StagedPdfCount
        => Items.Count(i => i.IsStaged && string.Equals(i.SourceExtension, "pdf", StringComparison.OrdinalIgnoreCase));

    private int StagedImageForPdfCount
        => Items.Count(i => i.IsStaged &&
                            !string.Equals(i.SourceExtension, "pdf", StringComparison.OrdinalIgnoreCase) &&
                            _pdfEngine.CanConvert(i.SourceExtension, "pdf"));

    public string CpuWorkersBadge => _loc.Format("nav.cpu_workers", CpuConcurrency);
    public string GpuWorkersBadge => _loc.Format("nav.gpu_workers", GpuConcurrency);

    public string? SelectedBatchTarget
    {
        get => _selectedBatchTarget;
        set
        {
            if (SetProperty(ref _selectedBatchTarget, value) && !string.IsNullOrEmpty(value))
            {
                foreach (var item in Items.Where(i => i.CanConfigure && i.AvailableTargets.Contains(value)))
                    item.SelectedTarget = value;
            }
        }
    }

    public LanguageOption SelectedLanguageOption
    {
        get => _selectedLanguageOption;
        set
        {
            if (value is null)
                return;

            if (SetProperty(ref _selectedLanguageOption, value))
            {
                _settings.Language = value.Code;
                _loc.SetLanguage(value.Code);
                PersistSettings();
            }
        }
    }

    public int CpuConcurrency
    {
        get => _cpuConcurrency;
        set
        {
            var clamped = Math.Clamp(value, 1, 16);
            if (SetProperty(ref _cpuConcurrency, clamped))
            {
                _settings.CpuConcurrency = clamped;
                _queue.CpuConcurrency = clamped;
                OnPropertyChanged(nameof(CpuConcurrencyValue));
                OnPropertyChanged(nameof(CpuWorkersBadge));
                PersistSettings();
            }
        }
    }

    public decimal? CpuConcurrencyValue
    {
        get => _cpuConcurrency;
        set
        {
            if (value.HasValue)
                CpuConcurrency = (int)value.Value;
        }
    }

    public int GpuConcurrency
    {
        get => _gpuConcurrency;
        set
        {
            var clamped = Math.Clamp(value, 1, 2);
            if (SetProperty(ref _gpuConcurrency, clamped))
            {
                _settings.GpuConcurrency = clamped;
                _queue.GpuConcurrency = clamped;
                OnPropertyChanged(nameof(GpuConcurrencyValue));
                OnPropertyChanged(nameof(GpuWorkersBadge));
                PersistSettings();
            }
        }
    }

    public decimal? GpuConcurrencyValue
    {
        get => _gpuConcurrency;
        set
        {
            if (value.HasValue)
                GpuConcurrency = (int)value.Value;
        }
    }

    public bool IsSameFolderOutput
    {
        get => _isSameFolderOutput;
        set
        {
            if (SetProperty(ref _isSameFolderOutput, value))
            {
                _settings.OutputMode = value ? "same_folder" : "custom_folder";
                OnPropertyChanged(nameof(IsCustomFolderOutput));
                PersistSettings();
            }
        }
    }

    public bool IsCustomFolderOutput
    {
        get => !IsSameFolderOutput;
        set => IsSameFolderOutput = !value;
    }

    public string CustomOutputDirectory
    {
        get => _customOutputDirectory;
        set
        {
            if (SetProperty(ref _customOutputDirectory, value ?? string.Empty))
            {
                _settings.CustomOutputDirectory = _customOutputDirectory;
                PersistSettings();
            }
        }
    }

    public bool IsRenameConflict
    {
        get => _isRenameConflict;
        set
        {
            if (SetProperty(ref _isRenameConflict, value))
            {
                _settings.ConflictPolicy = value ? "rename" : "overwrite";
                OnPropertyChanged(nameof(IsOverwriteConflict));
                PersistSettings();
            }
        }
    }

    public bool IsOverwriteConflict
    {
        get => !IsRenameConflict;
        set => IsRenameConflict = !value;
    }

    public string ManualSevenZipPath
    {
        get => _manualSevenZipPath;
        set
        {
            var normalized = value?.Trim() ?? string.Empty;
            if (SetProperty(ref _manualSevenZipPath, normalized))
            {
                _engineManager.SetManualPath("7zip", normalized);
                ShowSavedToast();
            }
        }
    }

    public bool ShowSavedBanner
    {
        get => _showSavedBanner;
        private set => SetProperty(ref _showSavedBanner, value);
    }

    public void AddFiles(IEnumerable<string> paths)
    {
        var added = false;
        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                continue;

            var fullPath = Path.GetFullPath(rawPath);
            if (Items.Any(i => i.IsStaged && string.Equals(i.InputPath, fullPath, StringComparison.OrdinalIgnoreCase)))
                continue;

            var size = new FileInfo(fullPath).Length;
            var vm = new QueueItemViewModel(
                fullPath,
                size,
                _registry,
                _presets,
                _loc,
                _ => RefreshQueueState(),
                RemoveItem,
                CancelItem,
                OpenOutputFolder);

            Items.Add(vm);
            added = true;
        }

        if (added)
        {
            ActiveTab = "convert";
            RefreshQueueState();
        }
    }

    public void StartPendingConversions()
    {
        var staged = Items.Where(i => i.IsSupported && i.IsStaged && !string.IsNullOrWhiteSpace(i.SelectedTarget)).ToList();
        var pending = new List<(QueueItemViewModel Item, ConversionRequest Request, IConverterEngine? Engine)>(staged.Count);

        foreach (var item in staged)
        {
            var targetExt = item.SelectedTarget!;
            var preset = _presets.FindById(item.SelectedPreset?.Id);
            IReadOnlyDictionary<string, string>? options = preset?.Options;

            if (item.IsImageEngine || item.ShowPdfSplitOptions)
            {
                var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (preset?.Options is not null)
                {
                    foreach (var kv in preset.Options)
                        merged[kv.Key] = kv.Value;
                }

                if (item.IsImageEngine)
                {
                    merged["scalePercent"] = item.ImageScalePercent.ToString(CultureInfo.InvariantCulture);
                    merged["quality"] = item.ImageQuality.ToString(CultureInfo.InvariantCulture);
                }

                if (item.ShowPdfSplitOptions)
                {
                    merged["pdfOperation"] = "split";
                    if (!string.IsNullOrWhiteSpace(item.PdfPageRange))
                        merged["pageRange"] = item.PdfPageRange.Trim();
                }

                options = merged;
            }

            var outPath = ConversionQueue.ResolveOutputPath(
                item.InputPath,
                targetExt,
                _settings.OutputMode,
                _settings.CustomOutputDirectory,
                _settings.ConflictPolicy);

            var request = new ConversionRequest(
                item.InputPath,
                outPath,
                item.SourceExtension,
                targetExt,
                preset?.Id,
                options);

            item.IsStaged = false;
            item.Status = ConversionJobStatus.Queued;

            var engine = _registry.FindEngine(item.SourceExtension, targetExt);
            pending.Add((item, request, engine));
        }

        // Group batch-capable engines (e.g. LibreOffice/Office) by (engineId, targetExt) so cold-start occurs once.
        var consumed = new HashSet<int>();
        for (var i = 0; i < pending.Count; i++)
        {
            if (consumed.Contains(i))
                continue;

            var entry = pending[i];
            if (entry.Engine is IBatchConverterEngine batchEngine && batchEngine.SupportsBatch(entry.Request.TargetExtension))
            {
                var groupIndices = new List<int> { i };
                for (var j = i + 1; j < pending.Count; j++)
                {
                    if (!consumed.Contains(j) &&
                        ReferenceEquals(pending[j].Engine, batchEngine) &&
                        string.Equals(pending[j].Request.TargetExtension, entry.Request.TargetExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        groupIndices.Add(j);
                    }
                }

                if (groupIndices.Count > 1)
                {
                    foreach (var idx in groupIndices)
                        consumed.Add(idx);

                    var requests = groupIndices.Select(idx => pending[idx].Request).ToArray();
                    var jobs = _queue.EnqueueBatch(requests);
                    for (var k = 0; k < groupIndices.Count; k++)
                    {
                        var item = pending[groupIndices[k]].Item;
                        var job = jobs[k];
                        item.ActiveJobId = job.Id;
                        _jobMap[job.Id] = item;
                    }

                    continue;
                }
            }

            consumed.Add(i);
            var singleJob = _queue.Enqueue(entry.Request);
            entry.Item.ActiveJobId = singleJob.Id;
            _jobMap[singleJob.Id] = entry.Item;
        }

        RefreshQueueState();
    }

    private void MergeStagedPdfs()
    {
        var pdfItems = Items
            .Where(i => i.IsStaged && string.Equals(i.SourceExtension, "pdf", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (pdfItems.Count < 2 || !_pdfEngine.IsQpdfAvailable)
            return;

        EnqueueCombinedPdfOperation(pdfItems, "merge", "_merged");
    }

    private void CombineStagedImagesToPdf()
    {
        var imageItems = Items
            .Where(i => i.IsStaged &&
                        !string.Equals(i.SourceExtension, "pdf", StringComparison.OrdinalIgnoreCase) &&
                        _pdfEngine.CanConvert(i.SourceExtension, "pdf"))
            .ToList();
        if (imageItems.Count < 2)
            return;

        EnqueueCombinedPdfOperation(imageItems, "combine-images", "_combined");
    }

    private void EnqueueCombinedPdfOperation(List<QueueItemViewModel> groupItems, string operation, string nameSuffix)
    {
        var leader = groupItems[0];
        var dir = Path.GetDirectoryName(leader.InputPath) ?? Environment.CurrentDirectory;
        var stem = Path.GetFileNameWithoutExtension(leader.InputPath);
        var syntheticInput = Path.Combine(dir, $"{stem}{nameSuffix}.pdf");
        var outPath = ConversionQueue.ResolveOutputPath(
            syntheticInput,
            "pdf",
            _settings.OutputMode,
            _settings.CustomOutputDirectory,
            _settings.ConflictPolicy);

        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["pdfOperation"] = operation,
            ["inputPaths"] = string.Join(Environment.NewLine, groupItems.Select(i => i.InputPath))
        };

        for (var i = 1; i < groupItems.Count; i++)
        {
            groupItems[i].Detach();
            Items.Remove(groupItems[i]);
        }

        leader.SelectedTarget = "pdf";
        leader.IsStaged = false;
        leader.Status = ConversionJobStatus.Queued;

        var request = new ConversionRequest(
            leader.InputPath,
            outPath,
            leader.SourceExtension,
            "pdf",
            null,
            options);

        var job = _queue.Enqueue(request);
        leader.ActiveJobId = job.Id;
        _jobMap[job.Id] = leader;
        RefreshQueueState();
    }

    private async Task CheckUpdatesAsync()
    {
        if (IsCheckingManifest)
            return;

        IsCheckingManifest = true;
        ManifestStatusText = _loc["engines.checking"];
        try
        {
            await _engineManager.LoadManifestAsync(preferRemote: true).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                RefreshEngineCardsState();
                ManifestStatusText = string.Empty;
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() => ManifestStatusText = ex.Message);
        }
        finally
        {
            Dispatcher.UIThread.Post(() => IsCheckingManifest = false);
        }
    }

    private async Task InstallOrUpdateEngineAsync(string engineId)
    {
        var card = EngineCards.FirstOrDefault(c => string.Equals(c.Id, engineId, StringComparison.OrdinalIgnoreCase));
        if (card is null || _activeDownloads.ContainsKey(engineId))
            return;

        if (_engineManager.CurrentManifest.Engines.Count == 0)
            await _engineManager.LoadManifestAsync(preferRemote: true).ConfigureAwait(false);

        var entry = _engineManager.GetManifestEntry(engineId);
        if (entry is null)
        {
            Dispatcher.UIThread.Post(() => card.ErrorMessage = $"Manifest entry not found for '{engineId}'.");
            return;
        }

        var cts = new CancellationTokenSource();
        _activeDownloads[engineId] = cts;

        Dispatcher.UIThread.Post(() =>
        {
            card.ErrorMessage = null;
            card.IsBusy = true;
            card.DownloadProgress = 0;
            card.BusyStageText = _loc.Format("engines.status_downloading", 0);
        });

        var progress = new Progress<EngineDownloadProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                card.DownloadProgress = p.Percentage;
                card.BusyStageText = p.Stage switch
                {
                    "verifying" => _loc["engines.status_verifying"],
                    "extracting" => _loc["engines.status_extracting"],
                    _ => _loc.Format("engines.status_downloading", p.Percentage)
                };
            });
        });

        try
        {
            var result = await _engineManager.InstallOrUpdateAsync(entry, progress, cts.Token).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (!result.Success)
                    card.ErrorMessage = result.ErrorMessage;
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly by user.
        }
        finally
        {
            _activeDownloads.Remove(engineId);
            cts.Dispose();
            Dispatcher.UIThread.Post(() =>
            {
                card.IsBusy = false;
                card.BusyStageText = string.Empty;
                RefreshEngineCardsState();
            });
        }
    }

    private void CancelEngineDownload(string engineId)
    {
        if (_activeDownloads.TryGetValue(engineId, out var cts))
            cts.Cancel();
    }

    private void UninstallEngine(string engineId)
    {
        _engineManager.Uninstall(engineId);
        RefreshEngineCardsState();
    }

    private async Task BrowseManualEnginePathAsync(string engineId, string exeFileName)
    {
        if (BrowseExecutableRequested is null)
            return;

        var chosen = await BrowseExecutableRequested(engineId, exeFileName).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            Dispatcher.UIThread.Post(() =>
            {
                _engineManager.SetManualPath(engineId, chosen);
                if (string.Equals(engineId, "7zip", StringComparison.OrdinalIgnoreCase))
                {
                    _manualSevenZipPath = chosen;
                    OnPropertyChanged(nameof(ManualSevenZipPath));
                }

                ShowSavedToast();
            });
        }
    }

    private void ResetManualEnginePath(string engineId)
    {
        _engineManager.SetManualPath(engineId, null);
        if (string.Equals(engineId, "7zip", StringComparison.OrdinalIgnoreCase))
        {
            _manualSevenZipPath = string.Empty;
            OnPropertyChanged(nameof(ManualSevenZipPath));
        }

        ShowSavedToast();
    }

    private async Task InstallOnboardingAsync()
    {
        if (IsOnboardingInstalling)
            return;

        var selected = OnboardingItems.Where(i => i.IsSelected && !i.IsAlreadyAvailable).ToList();
        if (selected.Count == 0)
        {
            SkipOnboarding();
            return;
        }

        if (_engineManager.CurrentManifest.Engines.Count == 0)
            await _engineManager.LoadManifestAsync(preferRemote: true).ConfigureAwait(false);

        _onboardingCts = new CancellationTokenSource();
        IsOnboardingInstalling = true;
        OnboardingProgress = 0;

        try
        {
            for (var idx = 0; idx < selected.Count; idx++)
            {
                var item = selected[idx];
                var entry = _engineManager.GetManifestEntry(item.Id);
                if (entry is null)
                    continue;

                var stepIndex = idx;
                Dispatcher.UIThread.Post(() =>
                    OnboardingStatusText = _loc.Format("onboarding.downloading", item.Name));

                var progress = new Progress<EngineDownloadProgress>(p =>
                {
                    var overall = ((stepIndex + (p.Percentage / 100.0)) / selected.Count) * 100.0;
                    Dispatcher.UIThread.Post(() => OnboardingProgress = overall);
                });

                var res = await _engineManager.InstallOrUpdateAsync(entry, progress, _onboardingCts.Token).ConfigureAwait(false);
                if (!res.Success)
                {
                    Dispatcher.UIThread.Post(() => OnboardingStatusText = res.ErrorMessage ?? "Install failed.");
                    return;
                }
            }

            Dispatcher.UIThread.Post(() =>
            {
                OnboardingProgress = 100;
                OnboardingStatusText = _loc["onboarding.done"];
                CompleteOnboarding();
            });
        }
        catch (OperationCanceledException)
        {
            Dispatcher.UIThread.Post(() => OnboardingStatusText = _loc["status.cancelled"]);
        }
        finally
        {
            _onboardingCts.Dispose();
            _onboardingCts = null;
            Dispatcher.UIThread.Post(() => IsOnboardingInstalling = false);
        }
    }

    private void CancelOnboarding() => _onboardingCts?.Cancel();

    private void SkipOnboarding() => CompleteOnboarding();

    private void CompleteOnboarding()
    {
        _settings.HasCompletedOnboarding = true;
        _settingsStore.Save(_settings);
        ShowOnboarding = false;
    }

    private void OnEngineChanged(string engineId)
    {
        if (string.Equals(engineId, "ffmpeg", StringComparison.OrdinalIgnoreCase))
        {
            _ffmpegEngine.InvalidateHardwareCache();
            if (_ffmpegEngine.IsAvailable())
            {
                _ = Task.Run(async () =>
                {
                    await _ffmpegEngine.EnsureGpuDetectedAsync().ConfigureAwait(false);
                    Dispatcher.UIThread.Post(RefreshEngineCardsState);
                });
            }
        }

        Dispatcher.UIThread.Post(() =>
        {
            RefreshEngineCardsState();
            RefreshAllStagedItems();
        });
    }

    private void RefreshAllStagedItems()
    {
        foreach (var item in Items)
            item.RefreshAvailability();

        RefreshQueueState();
    }

    private void CancelAllActive()
    {
        _queue.CancelAll();
        RefreshQueueState();
    }

    private void ClearFinishedItems()
    {
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            var item = Items[i];
            if (!item.IsStaged && !item.CanCancel)
            {
                if (item.ActiveJobId is { } id)
                    _jobMap.Remove(id);
                item.Detach();
                Items.RemoveAt(i);
            }
        }

        RefreshQueueState();
    }

    private void RemoveItem(QueueItemViewModel item)
    {
        if (item.ActiveJobId is { } id)
        {
            _queue.Cancel(id);
            _jobMap.Remove(id);
        }

        item.Detach();
        Items.Remove(item);
        RefreshQueueState();
    }

    private void CancelItem(QueueItemViewModel item)
    {
        if (item.ActiveJobId is { } id)
            _queue.Cancel(id);
        RefreshQueueState();
    }

    private void OpenOutputFolder(QueueItemViewModel item)
    {
        if (!string.IsNullOrWhiteSpace(item.OutputPath))
            OpenFolderRequested?.Invoke(item.OutputPath);
    }

    private void OnQueueJobUpdated(ConversionJob job)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_jobMap.TryGetValue(job.Id, out var item))
            {
                item.ApplyJobUpdate(job);
                RefreshQueueState();
            }
        });
    }

    private void RefreshQueueState()
    {
        RebuildBatchTargets();
        OnPropertyChanged(nameof(IsQueueEmpty));
        OnPropertyChanged(nameof(HasQueueItems));
        OnPropertyChanged(nameof(HasBatchTargets));
        OnPropertyChanged(nameof(CanMergeStagedPdfs));
        OnPropertyChanged(nameof(CanCombineStagedImagesToPdf));
        OnPropertyChanged(nameof(HasBatchToolbar));
        OnPropertyChanged(nameof(MergeStagedPdfsLabel));
        OnPropertyChanged(nameof(CombineStagedImagesToPdfLabel));
        OnPropertyChanged(nameof(HasStartableItems));
        OnPropertyChanged(nameof(HasActiveJobs));
        OnPropertyChanged(nameof(HasFinishedItems));
        StartConvertCommand.NotifyCanExecuteChanged();
        CancelAllCommand.NotifyCanExecuteChanged();
        ClearDoneCommand.NotifyCanExecuteChanged();
        MergeStagedPdfsCommand.NotifyCanExecuteChanged();
        CombineStagedImagesToPdfCommand.NotifyCanExecuteChanged();
    }

    private void RebuildBatchTargets()
    {
        var configurable = Items.Where(i => i.CanConfigure).ToList();
        BatchTargets.Clear();
        if (configurable.Count == 0)
        {
            _selectedBatchTarget = null;
            OnPropertyChanged(nameof(SelectedBatchTarget));
            return;
        }

        IEnumerable<string> intersection = configurable[0].AvailableTargets;
        for (var i = 1; i < configurable.Count; i++)
            intersection = intersection.Intersect(configurable[i].AvailableTargets, StringComparer.OrdinalIgnoreCase);

        foreach (var target in intersection)
            BatchTargets.Add(target);

        if (_selectedBatchTarget is not null && !BatchTargets.Contains(_selectedBatchTarget))
        {
            _selectedBatchTarget = null;
            OnPropertyChanged(nameof(SelectedBatchTarget));
        }
    }

    private void RebuildEngineCards()
    {
        EngineCards.Clear();

        EngineCards.Add(new EngineCardViewModel
        {
            Id = _dataEngine.Id,
            Name = _dataEngine.DisplayName,
            CategoryBadge = "JSON · JSONL · YAML · CSV · TSV · XML · TOML · INI",
            Description = _loc["engines.native_data_desc"],
            StatusText = _loc["engines.status_ready"],
            BadgeText = _loc["engines.bundled"],
            DetailPath = "Foldway.Core (AOT Native)",
            IsReady = true
        });

        EngineCards.Add(CreateManagedOrPathCard(
            "7zip",
            _sevenZipEngine.DisplayName,
            "ZIP · 7Z · RAR · TAR · GZ · BZ2 · XZ · ISO · CAB · WIM",
            _loc["engines.sevenzip_desc"],
            "7z.exe",
            supportsDownload: false));

        EngineCards.Add(CreateManagedOrPathCard(
            "ffmpeg",
            _ffmpegEngine.DisplayName,
            "MP4 · MKV · MOV · WebM · AVI · GIF · MP3 · M4A · WAV · FLAC · AAC · OGG · OPUS · AIFF",
            _loc["engines.ffmpeg_desc"],
            "ffmpeg.exe",
            supportsDownload: true));

        EngineCards.Add(CreateManagedOrPathCard(
            "libvips",
            _libvipsEngine.DisplayName,
            "PNG · JPG · WebP · AVIF · JXL · JP2 · GIF · HEIC · ICO · BMP · SVG · TIFF",
            _loc["engines.libvips_desc"],
            "vips.exe",
            supportsDownload: true));

        EngineCards.Add(CreateManagedOrPathCard(
            "pandoc",
            _pandocEngine.DisplayName,
            "TXT · MD · HTML · DOCX · ODT · RTF · EPUB · RST · ORG · LaTeX",
            _loc["engines.pandoc_desc"],
            "pandoc.exe",
            supportsDownload: true));

        EngineCards.Add(CreateManagedOrPathCard(
            "office",
            _officeEngine.DisplayName,
            "DOCX · DOC · RTF · TXT · ODT · PPTX · PPT · PPSX · PPS · ODP · XLSX · XLS · CSV ↔ PDF",
            _loc["engines.office_desc"],
            "soffice.exe",
            supportsDownload: false));

        EngineCards.Add(CreateManagedOrPathCard(
            "qpdf",
            _pdfEngine.DisplayName,
            "PDF Merge · Split · Compress · Images→PDF",
            _loc["engines.qpdf_desc"],
            "qpdf.exe",
            supportsDownload: true));

        RefreshEngineCardsState();
    }

    private EngineCardViewModel CreateManagedOrPathCard(
        string id,
        string name,
        string formats,
        string desc,
        string exeFileName,
        bool supportsDownload)
    {
        return new EngineCardViewModel
        {
            Id = id,
            Name = name,
            CategoryBadge = formats,
            Description = desc,
            BadgeText = exeFileName,
            ExecutableFileName = exeFileName,
            SupportsDownload = supportsDownload,
            SupportsManualPath = true,
            DownloadOrUpdateCommand = supportsDownload ? new RelayCommand(() => _ = InstallOrUpdateEngineAsync(id)) : null,
            CancelCommand = supportsDownload ? new RelayCommand(() => CancelEngineDownload(id)) : null,
            UninstallCommand = supportsDownload ? new RelayCommand(() => UninstallEngine(id)) : null,
            BrowseManualPathCommand = new RelayCommand(() => _ = BrowseManualEnginePathAsync(id, exeFileName)),
            ResetManualPathCommand = new RelayCommand(() => ResetManualEnginePath(id)),
            ManualPathChanged = path =>
            {
                _engineManager.SetManualPath(id, path);
                if (string.Equals(id, "7zip", StringComparison.OrdinalIgnoreCase))
                {
                    _manualSevenZipPath = path;
                    OnPropertyChanged(nameof(ManualSevenZipPath));
                }

                ShowSavedToast();
            }
        };
    }

    private void RefreshEngineCardsState()
    {
        foreach (var card in EngineCards)
        {
            if (card.IsPlanned || card.Id == _dataEngine.Id)
                continue;

            if (card.Id == "office")
            {
                var info = _officeEngine.Locate();
                var officeReady = info.HasAny;
                var officeManual = _settings.ManualEnginePaths.TryGetValue("office", out var omp) ? omp : string.Empty;
                if (!string.Equals(card.ManualPath, officeManual, StringComparison.Ordinal))
                    card.ManualPath = officeManual;

                card.IsReady = officeReady;
                card.IsUpdateAvailable = false;
                card.IsMissing = !officeReady;
                card.CanUninstall = false;
                card.HardwareBadge = officeReady ? info.GetSummary() : null;
                card.VersionSizeText = _loc["engines.office_hint_exe"];
                card.DetailPath = officeReady
                    ? $"{_loc["engines.path_label"]} {info.GetPrimaryExecutable()}"
                    : _loc["engines.office_not_found"];
                card.StatusText = officeReady ? _loc["engines.status_ready"] : _loc["engines.status_missing"];
                continue;
            }

            var resolvedPath = card.Id switch
            {
                "7zip" => _sevenZipEngine.ResolvedExecutablePath,
                "ffmpeg" => _ffmpegEngine.ResolvedExecutablePath,
                "libvips" => _libvipsEngine.ResolvedExecutablePath,
                "pandoc" => _pandocEngine.ResolvedExecutablePath,
                "qpdf" => _pdfEngine.ResolvedQpdfPath,
                _ => null
            };

            var isReady = resolvedPath is not null;
            var hasUpdate = card.SupportsDownload && _engineManager.HasUpdateAvailable(card.Id);
            var isManaged = card.SupportsDownload && _engineManager.IsManagedInstall(card.Id);
            var manifest = card.SupportsDownload ? _engineManager.GetManifestEntry(card.Id) : null;
            var manualPath = _settings.ManualEnginePaths.TryGetValue(card.Id, out var mp) ? mp : string.Empty;

            if (!string.Equals(card.ManualPath, manualPath, StringComparison.Ordinal))
                card.ManualPath = manualPath;

            card.IsReady = isReady && !hasUpdate;
            card.IsUpdateAvailable = isReady && hasUpdate;
            card.IsMissing = !isReady;
            card.CanUninstall = isManaged;

            if (card.Id == "qpdf")
            {
                card.DetailPath = isReady
                    ? $"{_loc["engines.path_label"]} {resolvedPath}"
                    : _loc["engines.pdf_native_ready"];
                card.HardwareBadge = isReady ? null : _loc["engines.qpdf_missing_note"];
            }
            else
            {
                card.DetailPath = isReady ? $"{_loc["engines.path_label"]} {resolvedPath}" : _loc["engines.not_found"];
            }

            card.StatusText = hasUpdate
                ? _loc["engines.status_update"]
                : (isReady ? _loc["engines.status_ready"] : _loc["engines.status_missing"]);

            if (manifest is not null)
            {
                var sizeMb = manifest.SizeBytes / (1024.0 * 1024.0);
                card.VersionSizeText = $"{_loc["engines.version_label"]} {manifest.Version} · {sizeMb:F1} MB · {_loc["engines.sha256_verified"]}";
            }
            else
            {
                card.VersionSizeText = null;
            }

            if (card.Id == "ffmpeg" && isReady && _ffmpegEngine.DetectedBackend is { } gpuBackend)
                card.HardwareBadge = $"{_loc["engines.gpu_label"]} {GpuEncoderDetector.GetDisplayName(gpuBackend)}";
            else if (card.Id != "qpdf")
                card.HardwareBadge = null;
        }
    }

    private void AddPlannedEngine(string id, string name, string formats, string desc, string phaseBadge)
    {
        EngineCards.Add(new EngineCardViewModel
        {
            Id = id,
            Name = name,
            CategoryBadge = formats,
            Description = desc,
            StatusText = _loc["engines.status_planned"],
            BadgeText = phaseBadge,
            IsPlanned = true
        });
    }

    private void RebuildOnboardingItems()
    {
        var previousSelection = OnboardingItems.ToDictionary(i => i.Id, i => i.IsSelected, StringComparer.OrdinalIgnoreCase);
        OnboardingItems.Clear();

        AddOnboardingItem("ffmpeg", _ffmpegEngine.DisplayName, "MP4 · MKV · MOV · WebM · AVI · GIF · MP3 · M4A · WAV · FLAC · AAC · OGG · OPUS · AIFF",
            _loc["engines.ffmpeg_desc"], _ffmpegEngine.IsAvailable(), previousSelection, "~114 MB", defaultSelected: true);
        AddOnboardingItem("libvips", _libvipsEngine.DisplayName, "PNG · JPG · WebP · AVIF · JXL · JP2 · GIF · HEIC · ICO · BMP · SVG · TIFF",
            _loc["engines.libvips_desc"], _libvipsEngine.IsAvailable(), previousSelection, "~19 MB", defaultSelected: true);
        AddOnboardingItem("pandoc", _pandocEngine.DisplayName, "TXT · MD · HTML · DOCX · ODT · RTF · EPUB · RST · ORG · LaTeX",
            _loc["engines.pandoc_desc"], _pandocEngine.IsAvailable(), previousSelection, "~42 MB", defaultSelected: false);
        AddOnboardingItem("qpdf", _pdfEngine.DisplayName, "PDF Merge · Split · Compress",
            _loc["engines.qpdf_desc"], _pdfEngine.IsQpdfAvailable, previousSelection, "~23 MB", defaultSelected: false);
    }

    private void AddOnboardingItem(
        string id,
        string name,
        string formats,
        string desc,
        bool isAvailable,
        Dictionary<string, bool> previousSelection,
        string fallbackSize,
        bool defaultSelected)
    {
        var entry = _engineManager.GetManifestEntry(id);
        var sizeText = entry is not null && entry.SizeBytes > 0
            ? $"{entry.SizeBytes / (1024.0 * 1024.0):F1} MB"
            : fallbackSize;

        var selected = !isAvailable && (previousSelection.TryGetValue(id, out var prev) ? prev : defaultSelected);

        OnboardingItems.Add(new OnboardingEngineItemViewModel
        {
            Id = id,
            Name = name,
            Formats = formats,
            Description = desc,
            SizeText = sizeText,
            IsAlreadyAvailable = isAvailable,
            IsSelected = selected,
            StatusText = isAvailable ? _loc["onboarding.already_detected"] : sizeText
        });
    }

    private void InitializeLanguageOptions()
    {
        LanguageOptions.Clear();
        LanguageOptions.Add(new LanguageOption("auto", _loc["settings.language_auto"]));

        var available = _loc.AvailableLanguages;
        string[] preferredOrder = ["en", "tr", "ru", "zh", "es", "fr", "pt", "de"];
        foreach (var code in preferredOrder)
        {
            if (available.Contains(code, StringComparer.OrdinalIgnoreCase))
                LanguageOptions.Add(new LanguageOption(code, GetLanguageDisplayName(code)));
        }

        foreach (var code in available)
        {
            if (!Array.Exists(preferredOrder, p => string.Equals(p, code, StringComparison.OrdinalIgnoreCase)))
                LanguageOptions.Add(new LanguageOption(code, GetLanguageDisplayName(code)));
        }
    }

    private void UpdateAutoLanguageLabel()
    {
        var autoOption = LanguageOptions.FirstOrDefault(o =>
            string.Equals(o.Code, "auto", StringComparison.OrdinalIgnoreCase));
        if (autoOption is not null)
            autoOption.DisplayName = _loc["settings.language_auto"];
    }

    private static string GetLanguageDisplayName(string code) => code.ToLowerInvariant() switch
    {
        "en" => "English (en)",
        "tr" => "Türkçe (tr)",
        "ru" => "Русский (ru)",
        "zh" => "中文 (zh)",
        "es" => "Español (es)",
        "fr" => "Français (fr)",
        "pt" => "Português (pt)",
        "de" => "Deutsch (de)",
        _ => code
    };

    private void OnLanguageChanged()
    {
        UpdateAutoLanguageLabel();
        RebuildEngineCards();
        RebuildOnboardingItems();
        OnPropertyChanged(nameof(CpuWorkersBadge));
        OnPropertyChanged(nameof(GpuWorkersBadge));
        OnPropertyChanged(nameof(MergeStagedPdfsLabel));
        OnPropertyChanged(nameof(CombineStagedImagesToPdfLabel));
        OnPropertyChanged(nameof(ClassicMenuStatusText));
        OnPropertyChanged(nameof(ClassicMenuActionText));
        OnPropertyChanged(nameof(SparseMenuStatusText));
        OnPropertyChanged(nameof(SparseMenuActionText));
        OnPropertyChanged(nameof(ModernMenuSubtitleText));
        OnPropertyChanged(nameof(CurrentVersionLabel));
        OnPropertyChanged(nameof(UpdateBannerMessage));
    }

    private void SyncShellToggleStates(bool classic, bool modern)
    {
        _isSyncingShellToggles = true;
        try
        {
            IsClassicMenuRegistered = classic;
            IsSparseMenuRegistered = modern;
        }
        finally
        {
            _isSyncingShellToggles = false;
        }
    }

    private async Task RefreshShellRegistrationStateAsync()
    {
        var classic = ShellRegistrationService.IsClassicContextMenuRegistered(out _);
        var sparse = _shellEnv.IsWindows11 && await ShellRegistrationService.IsWin11SparsePackageRegisteredAsync().ConfigureAwait(false);
        Dispatcher.UIThread.Post(() => SyncShellToggleStates(classic, sparse));
    }

    private void ToggleClassicContextMenu() => SetClassicContextMenu(!IsClassicMenuRegistered);

    private void SetClassicContextMenu(bool enable)
    {
        if (!enable)
        {
            var (_, msg) = ShellRegistrationService.UnregisterClassicContextMenu();
            SyncShellToggleStates(ShellRegistrationService.IsClassicContextMenuRegistered(out _), IsSparseMenuRegistered);
            ShellRegistrationMessage = msg;
            return;
        }

        var dllPath = ShellRegistrationService.FindShellExtensionDll();
        if (dllPath is null)
        {
            SyncShellToggleStates(false, IsSparseMenuRegistered);
            ShellRegistrationMessage = _loc["settings.shell_dll_missing"];
            return;
        }

        var (ok, message) = ShellRegistrationService.RegisterClassicContextMenu(dllPath);
        SyncShellToggleStates(ok && ShellRegistrationService.IsClassicContextMenuRegistered(out _), IsSparseMenuRegistered);
        ShellRegistrationMessage = message;
    }

    private Task ToggleSparseContextMenuAsync() => SetModernContextMenuAsync(!IsSparseMenuRegistered);

    private async Task SetModernContextMenuAsync(bool enable)
    {
        if (IsUpdatingShellRegistration || !CanUseModernContextMenu)
            return;

        IsUpdatingShellRegistration = true;
        try
        {
            if (!enable)
            {
                var (_, msg) = await ShellRegistrationService.UnregisterWin11SparsePackageAsync().ConfigureAwait(false);
                var current = await ShellRegistrationService.IsWin11SparsePackageRegisteredAsync().ConfigureAwait(false);
                Dispatcher.UIThread.Post(() =>
                {
                    SyncShellToggleStates(IsClassicMenuRegistered, current);
                    ShellRegistrationMessage = msg;
                });
                return;
            }

            var msixPath = ShellRegistrationService.FindSparseMsix();
            if (msixPath is null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    SyncShellToggleStates(IsClassicMenuRegistered, false);
                    ShellRegistrationMessage = _loc["settings.shell_msix_missing"];
                });
                return;
            }

            var externalDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            var (_, message) = await ShellRegistrationService
                .RegisterWin11SparsePackageAsync(msixPath, externalDir)
                .ConfigureAwait(false);
            var registered = await ShellRegistrationService.IsWin11SparsePackageRegisteredAsync().ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                SyncShellToggleStates(IsClassicMenuRegistered, registered);
                ShellRegistrationMessage = message;
            });
        }
        finally
        {
            Dispatcher.UIThread.Post(() => IsUpdatingShellRegistration = false);
        }
    }

    private async Task CheckForAppUpdateAsync(bool force)
    {
        if (IsCheckingAppUpdate || IsDownloadingAppUpdate)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            IsCheckingAppUpdate = true;
            if (force)
                SettingsUpdateStatusText = _loc["settings.updates_checking"];
        });

        try
        {
            var result = await _updateService.CheckForUpdateAsync(force).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                switch (result.Status)
                {
                    case UpdateCheckStatus.UpdateAvailable when result.Update is not null:
                        _isUpdateBannerDismissed = false;
                        UpdateDownloadError = string.Empty;
                        AvailableUpdate = result.Update;
                        SettingsUpdateStatusText = _loc.Format("update.banner_available", result.Update.Version);
                        break;

                    case UpdateCheckStatus.UpToDate:
                        if (force)
                            SettingsUpdateStatusText = _loc.Format("settings.updates_up_to_date", AppVersionText);
                        break;

                    case UpdateCheckStatus.Failed:
                        if (force)
                            SettingsUpdateStatusText = _loc.Format("settings.updates_check_failed", result.ErrorMessage ?? "Network");
                        break;
                }
            });
        }
        finally
        {
            Dispatcher.UIThread.Post(() => IsCheckingAppUpdate = false);
        }
    }

    private async Task DownloadAppUpdateAsync()
    {
        if (AvailableUpdate is null || IsDownloadingAppUpdate)
            return;

        if (string.IsNullOrWhiteSpace(AvailableUpdate.InstallerAssetUrl))
        {
            if (!string.IsNullOrWhiteSpace(AvailableUpdate.ReleaseUrl))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AvailableUpdate.ReleaseUrl)
                {
                    UseShellExecute = true
                });
            }

            return;
        }

        _updateDownloadCts?.Dispose();
        _updateDownloadCts = new CancellationTokenSource();
        var ct = _updateDownloadCts.Token;

        UpdateDownloadError = string.Empty;
        DownloadedInstallerPath = null;
        UpdateDownloadProgress = 0;
        IsDownloadingAppUpdate = true;

        var progress = new Progress<UpdateDownloadProgress>(p =>
            Dispatcher.UIThread.Post(() => UpdateDownloadProgress = p.Percent));

        try
        {
            var path = await _updateService.DownloadInstallerAsync(AvailableUpdate, progress, ct: ct).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                IsDownloadingAppUpdate = false;
                UpdateDownloadProgress = 100;
                DownloadedInstallerPath = path;
            });
        }
        catch (OperationCanceledException)
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsDownloadingAppUpdate = false;
                UpdateDownloadProgress = 0;
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsDownloadingAppUpdate = false;
                UpdateDownloadError = ex.Message;
            });
        }
    }

    private void CancelAppUpdateDownload()
    {
        _updateDownloadCts?.Cancel();
    }

    private void InstallDownloadedUpdate()
    {
        if (string.IsNullOrWhiteSpace(DownloadedInstallerPath))
            return;

        try
        {
            if (AppUpdateService.LaunchInstaller(DownloadedInstallerPath))
                RequestAppShutdown?.Invoke();
        }
        catch (Exception ex)
        {
            UpdateDownloadError = ex.Message;
        }
    }

    private void DismissUpdateBanner()
    {
        if (IsDownloadingAppUpdate)
            return;

        if (AvailableUpdate is not null && !IsUpdateReadyToInstall)
            _updateService.DismissVersion(AvailableUpdate.Version);

        _isUpdateBannerDismissed = true;
        UpdateDownloadError = string.Empty;
        RaiseUpdateBannerChanged();
    }

    private void RaiseUpdateBannerChanged()
    {
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(IsUpdateReadyToInstall));
        OnPropertyChanged(nameof(HasUpdateDownloadError));
        OnPropertyChanged(nameof(IsUpdateBannerAvailable));
        OnPropertyChanged(nameof(ShowUpdateBannerInfoBar));
        OnPropertyChanged(nameof(CanDownloadUpdateAsset));
        OnPropertyChanged(nameof(UpdateBannerMessage));
        OnPropertyChanged(nameof(UpdateAssetSizeText));
        OnPropertyChanged(nameof(HasUpdateAssetSize));
        CheckAppUpdateNowCommand.NotifyCanExecuteChanged();
        DownloadAppUpdateCommand.NotifyCanExecuteChanged();
        CancelAppUpdateDownloadCommand.NotifyCanExecuteChanged();
        InstallAppUpdateCommand.NotifyCanExecuteChanged();
        DismissUpdateBannerCommand.NotifyCanExecuteChanged();
    }

    private static string FormatBytesShort(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private void PersistSettings()
    {
        _settingsStore.Save(_settings);
        ShowSavedToast();
    }

    private void ShowSavedToast()
    {
        _savedToastCts?.Cancel();
        _savedToastCts?.Dispose();
        var cts = new CancellationTokenSource();
        _savedToastCts = cts;

        ShowSavedBanner = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, cts.Token).ConfigureAwait(false);
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_savedToastCts, cts))
                        ShowSavedBanner = false;
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer save toast or shutdown.
            }
        });
    }

    public void Dispose()
    {
        _queue.JobUpdated -= OnQueueJobUpdated;
        _loc.LanguageChanged -= OnLanguageChanged;
        _engineManager.EngineChanged -= OnEngineChanged;

        foreach (var item in Items)
            item.Detach();

        foreach (var cts in _activeDownloads.Values)
        {
            cts.Cancel();
            cts.Dispose();
        }

        _activeDownloads.Clear();
        _onboardingCts?.Cancel();
        _onboardingCts?.Dispose();
        _updateDownloadCts?.Cancel();
        _updateDownloadCts?.Dispose();
        _savedToastCts?.Cancel();
        _savedToastCts?.Dispose();
    }
}
