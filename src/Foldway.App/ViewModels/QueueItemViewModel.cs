using System.Collections.ObjectModel;
using Foldway.Core.Localization;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.App.ViewModels;

public sealed record PresetOption(string? Id, string Label);

public sealed class LanguageOption : ObservableObject
{
    private string _displayName;

    public LanguageOption(string code, string displayName)
    {
        Code = code;
        _displayName = displayName;
    }

    public string Code { get; }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }
}

public sealed class QueueItemViewModel : ObservableObject
{
    private readonly EngineRegistry _registry;
    private readonly PresetRegistry _presets;
    private readonly LocalizationService _loc;
    private readonly Action<QueueItemViewModel> _onChanged;

    private string? _selectedTarget;
    private PresetOption? _selectedPreset;
    private bool _isSupported;
    private bool _isStaged = true;
    private bool _isImageEngine;
    private int _imageScalePercent = 100;
    private int _imageQuality = 85;
    private string _pdfPageRange = string.Empty;
    private ConversionJobStatus _status = ConversionJobStatus.Queued;
    private double _progress;
    private string? _stage;
    private string? _errorMessage;
    private string? _outputPath;
    private TimeSpan _elapsed;

    public QueueItemViewModel(
        string inputPath,
        long sizeBytes,
        EngineRegistry registry,
        PresetRegistry presets,
        LocalizationService loc,
        Action<QueueItemViewModel> onChanged,
        Action<QueueItemViewModel> onRemove,
        Action<QueueItemViewModel> onCancel,
        Action<QueueItemViewModel> onOpenFolder)
    {
        InputPath = inputPath;
        FileName = Path.GetFileName(inputPath);
        SourceExtension = EngineRegistry.NormalizeExtension(Path.GetExtension(inputPath));
        SourceExtensionBadge = string.IsNullOrEmpty(SourceExtension) ? "?" : SourceExtension.ToUpperInvariant();
        FileSizeText = FormatBytes(sizeBytes);

        _registry = registry;
        _presets = presets;
        _loc = loc;
        _onChanged = onChanged;

        RemoveCommand = new RelayCommand(() => onRemove(this));
        CancelCommand = new RelayCommand(() => onCancel(this));
        OpenFolderCommand = new RelayCommand(() => onOpenFolder(this));

        RefreshAvailability();
        _loc.LanguageChanged += RefreshLocalizedTexts;
    }

    public string InputPath { get; }
    public string FileName { get; }
    public string SourceExtension { get; }
    public string SourceExtensionBadge { get; }
    public string FileSizeText { get; }
    public Guid? ActiveJobId { get; set; }

    public ObservableCollection<string> AvailableTargets { get; } = [];
    public ObservableCollection<PresetOption> AvailablePresets { get; } = [];

    public RelayCommand RemoveCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand OpenFolderCommand { get; }

    public bool IsSupported
    {
        get => _isSupported;
        private set
        {
            if (SetProperty(ref _isSupported, value))
                RaiseComputedStates();
        }
    }

    public string? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (SetProperty(ref _selectedTarget, value))
            {
                RebuildPresets();
                UpdateActiveEngineState();
                _onChanged(this);
            }
        }
    }

    public PresetOption? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (SetProperty(ref _selectedPreset, value))
            {
                if (string.Equals(value?.Id, "web-webp-80", StringComparison.OrdinalIgnoreCase))
                    ImageQuality = 80;
                OnPropertyChanged(nameof(ShowPdfSplitOptions));
            }
        }
    }

    public string PdfPageRange
    {
        get => _pdfPageRange;
        set => SetProperty(ref _pdfPageRange, value ?? string.Empty);
    }

    public bool ShowPdfSplitOptions
        => CanConfigure &&
           string.Equals(SourceExtension, "pdf", StringComparison.OrdinalIgnoreCase) &&
           string.Equals(SelectedTarget, "pdf", StringComparison.OrdinalIgnoreCase) &&
           string.Equals(SelectedPreset?.Id, "pdf-split", StringComparison.OrdinalIgnoreCase);

    public int ImageScalePercent
    {
        get => _imageScalePercent;
        set
        {
            var clamped = Math.Clamp(value, 10, 400);
            if (SetProperty(ref _imageScalePercent, clamped))
                OnPropertyChanged(nameof(ImageScaleValue));
        }
    }

    public decimal? ImageScaleValue
    {
        get => _imageScalePercent;
        set
        {
            if (value.HasValue)
                ImageScalePercent = (int)value.Value;
        }
    }

    public int ImageQuality
    {
        get => _imageQuality;
        set
        {
            var clamped = Math.Clamp(value, 1, 100);
            if (SetProperty(ref _imageQuality, clamped))
                OnPropertyChanged(nameof(ImageQualityValue));
        }
    }

    public decimal? ImageQualityValue
    {
        get => _imageQuality;
        set
        {
            if (value.HasValue)
                ImageQuality = (int)value.Value;
        }
    }

    public bool IsImageEngine
    {
        get => _isImageEngine;
        private set
        {
            if (SetProperty(ref _isImageEngine, value))
                OnPropertyChanged(nameof(ShowImageOptions));
        }
    }

    public bool ShowImageOptions => CanConfigure && IsImageEngine;

    public bool IsStaged
    {
        get => _isStaged;
        set
        {
            if (SetProperty(ref _isStaged, value))
                RaiseComputedStates();
        }
    }

    public ConversionJobStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
                RaiseComputedStates();
        }
    }

    public double Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    public string? Stage
    {
        get => _stage;
        set => SetProperty(ref _stage, value);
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

    public string? OutputPath
    {
        get => _outputPath;
        set => SetProperty(ref _outputPath, value);
    }

    public TimeSpan Elapsed
    {
        get => _elapsed;
        set
        {
            if (SetProperty(ref _elapsed, value))
                OnPropertyChanged(nameof(ElapsedText));
        }
    }

    public bool CanConfigure => IsSupported && IsStaged;
    public bool CanCancel => !IsStaged && Status is ConversionJobStatus.Queued or ConversionJobStatus.Running;
    public bool CanRemove => IsStaged || Status is ConversionJobStatus.Completed or ConversionJobStatus.Failed or ConversionJobStatus.Cancelled;
    public bool CanOpenFolder => Status == ConversionJobStatus.Completed && !string.IsNullOrEmpty(OutputPath);
    public bool ShowProgress => !IsStaged && Status is ConversionJobStatus.Queued or ConversionJobStatus.Running;
    public bool HasError => Status == ConversionJobStatus.Failed && !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsStatusQueued => IsSupported && (IsStaged || Status == ConversionJobStatus.Queued);
    public bool IsStatusRunning => !IsStaged && Status == ConversionJobStatus.Running;
    public bool IsStatusCompleted => !IsStaged && Status == ConversionJobStatus.Completed;
    public bool IsStatusFailed => !IsSupported || (!IsStaged && Status is ConversionJobStatus.Failed or ConversionJobStatus.Cancelled);

    public string ElapsedText
        => Elapsed > TimeSpan.Zero ? $"{Elapsed.TotalMilliseconds:F0} ms" : string.Empty;

    public string StatusText
    {
        get
        {
            if (!IsSupported)
                return _loc["convert.unsupported_file"];
            if (IsStaged)
                return _loc["status.queued"];

            return Status switch
            {
                ConversionJobStatus.Queued => _loc["status.queued"],
                ConversionJobStatus.Running => $"{_loc["status.running"]} {Progress:F0}%",
                ConversionJobStatus.Completed => _loc["status.completed"],
                ConversionJobStatus.Failed => _loc["status.failed"],
                ConversionJobStatus.Cancelled => _loc["status.cancelled"],
                _ => string.Empty
            };
        }
    }

    public void RefreshAvailability()
    {
        if (!IsStaged)
            return;

        var previousTarget = SelectedTarget;
        var previousPresetId = SelectedPreset?.Id;
        var targets = _registry.GetSupportedTargets(SourceExtension);

        AvailableTargets.Clear();
        foreach (var target in targets)
            AvailableTargets.Add(target);

        IsSupported = AvailableTargets.Count > 0;
        if (IsSupported)
        {
            var nextTarget = previousTarget is not null && AvailableTargets.Contains(previousTarget)
                ? previousTarget
                : AvailableTargets[0];

            if (!string.Equals(_selectedTarget, nextTarget, StringComparison.OrdinalIgnoreCase))
            {
                _selectedTarget = nextTarget;
                OnPropertyChanged(nameof(SelectedTarget));
            }

            RebuildPresets(previousPresetId);
            UpdateActiveEngineState();
        }
        else
        {
            _selectedTarget = null;
            OnPropertyChanged(nameof(SelectedTarget));
            AvailablePresets.Clear();
            IsImageEngine = false;
        }

        RaiseComputedStates();
    }

    public void ApplyJobUpdate(ConversionJob job)
    {
        IsStaged = false;
        Status = job.Status;
        Progress = job.Progress;
        Stage = job.Stage;
        ErrorMessage = job.ErrorMessage;
        OutputPath = job.OutputPath;
        Elapsed = job.Elapsed;
        RaiseComputedStates();
    }

    public void RefreshLocalizedTexts()
    {
        var previousPresetId = SelectedPreset?.Id;
        RebuildPresets(previousPresetId);
        OnPropertyChanged(nameof(StatusText));
    }

    public void Detach() => _loc.LanguageChanged -= RefreshLocalizedTexts;

    private void RebuildPresets(string? preserveId = null)
    {
        AvailablePresets.Clear();
        AvailablePresets.Add(new PresetOption(null, _loc["preset.default"]));

        if (!string.IsNullOrWhiteSpace(SelectedTarget))
        {
            var engine = _registry.FindEngine(SourceExtension, SelectedTarget);
            if (engine is not null)
            {
                foreach (var preset in _presets.GetPresetsFor(engine.Id, SelectedTarget))
                    AvailablePresets.Add(new PresetOption(preset.Id, _loc[preset.NameKey]));
            }
        }

        SelectedPreset = AvailablePresets.FirstOrDefault(p => p.Id == preserveId) ?? AvailablePresets[0];
    }

    private void UpdateActiveEngineState()
    {
        if (string.IsNullOrWhiteSpace(SelectedTarget))
        {
            IsImageEngine = false;
            return;
        }

        var engine = _registry.FindEngine(SourceExtension, SelectedTarget);
        IsImageEngine = string.Equals(engine?.Id, "libvips", StringComparison.OrdinalIgnoreCase);
    }

    private void RaiseComputedStates()
    {
        OnPropertyChanged(nameof(CanConfigure));
        OnPropertyChanged(nameof(ShowImageOptions));
        OnPropertyChanged(nameof(ShowPdfSplitOptions));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanOpenFolder));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsStatusQueued));
        OnPropertyChanged(nameof(IsStatusRunning));
        OnPropertyChanged(nameof(IsStatusCompleted));
        OnPropertyChanged(nameof(IsStatusFailed));
        OnPropertyChanged(nameof(StatusText));
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }
}
