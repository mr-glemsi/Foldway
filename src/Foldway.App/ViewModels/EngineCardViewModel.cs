namespace Foldway.App.ViewModels;

public sealed class EngineCardViewModel : ObservableObject
{
    private string _statusText = string.Empty;
    private string? _detailPath;
    private string? _hardwareBadge;
    private string? _versionSizeText;
    private string _manualPath = string.Empty;
    private string? _errorMessage;
    private bool _isReady;
    private bool _isMissing;
    private bool _isUpdateAvailable;
    private bool _isPlanned;
    private bool _isBusy;
    private double _downloadProgress;
    private string _busyStageText = string.Empty;
    private bool _canUninstall;
    private bool _isManualPathExpanded;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string CategoryBadge { get; init; }
    public required string Description { get; init; }
    public required string BadgeText { get; init; }
    public bool SupportsDownload { get; init; }
    public bool SupportsManualPath { get; init; }
    public string ExecutableFileName { get; init; } = "*.exe";

    public RelayCommand? DownloadOrUpdateCommand { get; init; }
    public RelayCommand? CancelCommand { get; init; }
    public RelayCommand? UninstallCommand { get; init; }
    public RelayCommand? BrowseManualPathCommand { get; init; }
    public RelayCommand? ResetManualPathCommand { get; init; }
    public Action<string>? ManualPathChanged { get; init; }
    public RelayCommand ToggleManualPathCommand => field ??= new RelayCommand(() => IsManualPathExpanded = !IsManualPathExpanded);

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string? DetailPath
    {
        get => _detailPath;
        set
        {
            if (SetProperty(ref _detailPath, value))
                OnPropertyChanged(nameof(HasDetailPath));
        }
    }

    public bool HasDetailPath => !string.IsNullOrWhiteSpace(DetailPath);

    public string? HardwareBadge
    {
        get => _hardwareBadge;
        set
        {
            if (SetProperty(ref _hardwareBadge, value))
                OnPropertyChanged(nameof(HasHardwareBadge));
        }
    }

    public bool HasHardwareBadge => !string.IsNullOrWhiteSpace(HardwareBadge);

    public string? VersionSizeText
    {
        get => _versionSizeText;
        set
        {
            if (SetProperty(ref _versionSizeText, value))
                OnPropertyChanged(nameof(HasVersionSize));
        }
    }

    public bool HasVersionSize => !string.IsNullOrWhiteSpace(VersionSizeText);

    public string ManualPath
    {
        get => _manualPath;
        set
        {
            var normalized = value?.Trim() ?? string.Empty;
            if (SetProperty(ref _manualPath, normalized))
                ManualPathChanged?.Invoke(normalized);
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsReady
    {
        get => _isReady;
        set
        {
            if (SetProperty(ref _isReady, value))
                RaiseActionVisibility();
        }
    }

    public bool IsMissing
    {
        get => _isMissing;
        set
        {
            if (SetProperty(ref _isMissing, value))
                RaiseActionVisibility();
        }
    }

    public bool IsUpdateAvailable
    {
        get => _isUpdateAvailable;
        set
        {
            if (SetProperty(ref _isUpdateAvailable, value))
                RaiseActionVisibility();
        }
    }

    public bool IsPlanned
    {
        get => _isPlanned;
        set
        {
            if (SetProperty(ref _isPlanned, value))
                RaiseActionVisibility();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
                RaiseActionVisibility();
        }
    }

    public double DownloadProgress
    {
        get => _downloadProgress;
        set => SetProperty(ref _downloadProgress, value);
    }

    public string BusyStageText
    {
        get => _busyStageText;
        set => SetProperty(ref _busyStageText, value);
    }

    public bool CanUninstall
    {
        get => _canUninstall;
        set
        {
            if (SetProperty(ref _canUninstall, value))
                OnPropertyChanged(nameof(ShowUninstallButton));
        }
    }

    public bool IsManualPathExpanded
    {
        get => _isManualPathExpanded;
        set => SetProperty(ref _isManualPathExpanded, value);
    }

    public bool CanDownload => SupportsDownload && !IsBusy && !IsReady && !IsUpdateAvailable;
    public bool CanUpdate => SupportsDownload && !IsBusy && IsUpdateAvailable;
    public bool ShowUninstallButton => CanUninstall && !IsBusy;

    private void RaiseActionVisibility()
    {
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanUpdate));
        OnPropertyChanged(nameof(ShowUninstallButton));
    }
}
