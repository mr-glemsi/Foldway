using System.Collections.ObjectModel;
using Avalonia.Threading;
using Foldway.Core.Abstractions;
using Foldway.Core.Engines;
using Foldway.Core.Localization;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Foldway.Core.Shell;

namespace Foldway.App.ViewModels;

public enum MiniPopupMode
{
    Hidden,
    Picker,
    MissingEngine,
    Progress,
    Completed,
    Error
}

public sealed record PickerTargetOption(
    string TargetExtension,
    string? PresetId,
    string Label,
    string EngineId,
    bool IsEngineAvailable)
{
    public override string ToString() => Label;
}

public sealed class PickerFormatGroupViewModel : ObservableObject
{
    private PickerTargetOption? _selectedOption;

    public PickerFormatGroupViewModel(
        string sourceExtension,
        IReadOnlyList<string> files,
        IReadOnlyList<PickerTargetOption> options,
        LocalizationService loc)
    {
        SourceExtension = sourceExtension;
        SourceExtensionUpper = sourceExtension.ToUpperInvariant();
        Files = files;
        Options = options;
        _selectedOption = options.FirstOrDefault(o => o.IsEngineAvailable) ?? options.FirstOrDefault();

        CountBadge = loc.Format("popup.files_count", files.Count);
        var names = files.Select(Path.GetFileName).Take(2).ToList();
        var summary = string.Join(", ", names);
        if (files.Count > 2)
            summary += $" +{files.Count - 2}";
        FilesSummary = summary;
    }

    public string SourceExtension { get; }
    public string SourceExtensionUpper { get; }
    public IReadOnlyList<string> Files { get; }
    public IReadOnlyList<PickerTargetOption> Options { get; }
    public string CountBadge { get; }
    public string FilesSummary { get; }

    public PickerTargetOption? SelectedOption
    {
        get => _selectedOption;
        set => SetProperty(ref _selectedOption, value);
    }
}

public sealed class MiniPopupViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly EngineRegistry _registry;
    private readonly PresetRegistry _presets;
    private readonly ConversionQueue _queue;
    private readonly EngineManager _engineManager;
    private readonly MiniPopupThresholdCoordinator _threshold;
    private readonly List<ConversionJob> _activeJobs = [];

    private MiniPopupMode _mode = MiniPopupMode.Hidden;
    private string _headerTitle = "Foldway";
    private string _pickerSubtitle = string.Empty;
    private string _missingEngineId = string.Empty;
    private string _missingEngineBody = string.Empty;
    private bool _isDownloadingEngine;
    private double _downloadProgress;
    private string _downloadStatusText = string.Empty;
    private string _progressHeadline = string.Empty;
    private string _progressDetail = string.Empty;
    private string _progressPercentText = "0%";
    private double _progressValue;
    private string _resultMessage = string.Empty;
    private string _resultMeta = string.Empty;
    private string? _primaryOutputPath;

    private List<string> _pendingMissingFiles = [];
    private string _pendingMissingTarget = string.Empty;
    private string? _pendingMissingPresetId;
    private CancellationTokenSource? _downloadCts;
    private Timer? _autoCloseTimer;
    private bool _isPointerHovered;

    public MiniPopupViewModel(
        AppSettings settings,
        LocalizationService loc,
        EngineRegistry registry,
        PresetRegistry presets,
        ConversionQueue queue,
        EngineManager engineManager)
    {
        _settings = settings;
        _loc = loc;
        _registry = registry;
        _presets = presets;
        _queue = queue;
        _engineManager = engineManager;
        _threshold = new MiniPopupThresholdCoordinator(TimeSpan.FromMilliseconds(500));

        Strings = new StringsViewModel(_loc);

        ConvertPickerCommand = new RelayCommand(() => _ = ExecutePickerAsync(), () => !IsDownloadingEngine && PickerGroups.Count > 0);
        DownloadAndConvertCommand = new RelayCommand(() => _ = DownloadAndConvertMissingAsync(), () => !IsDownloadingEngine);
        CancelCommand = new RelayCommand(CancelActiveOperation);
        OpenFolderCommand = new RelayCommand(OpenPrimaryOutputFolder, () => !string.IsNullOrWhiteSpace(PrimaryOutputPath));
        CloseCommand = new RelayCommand(ClosePopup);

        _queue.JobUpdated += OnQueueJobUpdated;
        _threshold.StateChanged += OnThresholdStateChanged;
        _loc.LanguageChanged += () => OnPropertyChanged(nameof(Strings));
    }

    public StringsViewModel Strings { get; }
    public ObservableCollection<PickerFormatGroupViewModel> PickerGroups { get; } = [];

    public RelayCommand ConvertPickerCommand { get; }
    public RelayCommand DownloadAndConvertCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand CloseCommand { get; }

    public Action? ShowPopupRequested { get; set; }
    public Action? ClosePopupRequested { get; set; }
    public Action<string>? OpenFolderRequested { get; set; }

    public MiniPopupMode Mode
    {
        get => _mode;
        private set
        {
            if (SetProperty(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsPickerMode));
                OnPropertyChanged(nameof(IsMissingEngineMode));
                OnPropertyChanged(nameof(IsProgressMode));
                OnPropertyChanged(nameof(IsCompletedMode));
                OnPropertyChanged(nameof(IsErrorMode));
                OnPropertyChanged(nameof(IsResultMode));
                OnPropertyChanged(nameof(ShowFooterClose));
            }
        }
    }

    public bool IsPickerMode => Mode == MiniPopupMode.Picker;
    public bool IsMissingEngineMode => Mode == MiniPopupMode.MissingEngine;
    public bool IsProgressMode => Mode == MiniPopupMode.Progress;
    public bool IsCompletedMode => Mode == MiniPopupMode.Completed;
    public bool IsErrorMode => Mode == MiniPopupMode.Error;
    public bool IsResultMode => Mode is MiniPopupMode.Completed or MiniPopupMode.Error;
    public bool ShowFooterClose => Mode is MiniPopupMode.Error;

    public string HeaderTitle
    {
        get => _headerTitle;
        private set => SetProperty(ref _headerTitle, value);
    }

    public string PickerSubtitle
    {
        get => _pickerSubtitle;
        private set => SetProperty(ref _pickerSubtitle, value);
    }

    public string MissingEngineBody
    {
        get => _missingEngineBody;
        private set => SetProperty(ref _missingEngineBody, value);
    }

    public bool IsDownloadingEngine
    {
        get => _isDownloadingEngine;
        private set
        {
            if (SetProperty(ref _isDownloadingEngine, value))
            {
                ConvertPickerCommand.NotifyCanExecuteChanged();
                DownloadAndConvertCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public double DownloadProgress
    {
        get => _downloadProgress;
        private set => SetProperty(ref _downloadProgress, value);
    }

    public string DownloadStatusText
    {
        get => _downloadStatusText;
        private set => SetProperty(ref _downloadStatusText, value);
    }

    public string ProgressHeadline
    {
        get => _progressHeadline;
        private set => SetProperty(ref _progressHeadline, value);
    }

    public string ProgressDetail
    {
        get => _progressDetail;
        private set => SetProperty(ref _progressDetail, value);
    }

    public string ProgressPercentText
    {
        get => _progressPercentText;
        private set => SetProperty(ref _progressPercentText, value);
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public string ResultMessage
    {
        get => _resultMessage;
        private set => SetProperty(ref _resultMessage, value);
    }

    public string ResultMeta
    {
        get => _resultMeta;
        private set => SetProperty(ref _resultMeta, value);
    }

    public string? PrimaryOutputPath
    {
        get => _primaryOutputPath;
        private set
        {
            if (SetProperty(ref _primaryOutputPath, value))
                OpenFolderCommand.NotifyCanExecuteChanged();
        }
    }

    public void HandleShellMessage(ShellIpcMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        CancelAutoCloseTimer();

        var existingFiles = message.Files
            .Where(f => !string.IsNullOrWhiteSpace(f) && File.Exists(f))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existingFiles.Count == 0)
            return;

        if (string.Equals(message.Command, "picker", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(message.TargetExtension))
        {
            OpenPicker(existingFiles);
            return;
        }

        StartDirectConversion(existingFiles, message.TargetExtension, message.PresetId);
    }

    private void OpenPicker(List<string> files)
    {
        PickerGroups.Clear();

        var grouped = files
            .GroupBy(f => EngineRegistry.NormalizeExtension(Path.GetExtension(f)), StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var group in grouped)
        {
            var options = BuildPickerOptions(group.Key);
            if (options.Count == 0)
                continue;

            PickerGroups.Add(new PickerFormatGroupViewModel(group.Key, group.ToList(), options, _loc));
        }

        if (PickerGroups.Count == 0)
        {
            ShowError(_loc["convert.unsupported_file"], string.Empty);
            return;
        }

        HeaderTitle = _loc["popup.picker_title"];
        PickerSubtitle = _loc.Format("popup.picker_subtitle", files.Count, PickerGroups.Count);
        IsDownloadingEngine = false;
        DownloadProgress = 0;
        DownloadStatusText = string.Empty;
        PrimaryOutputPath = null;
        Mode = MiniPopupMode.Picker;
        ConvertPickerCommand.NotifyCanExecuteChanged();
        ShowPopupRequested?.Invoke();
    }

    private List<PickerTargetOption> BuildPickerOptions(string sourceExt)
    {
        var list = new List<PickerTargetOption>();
        var rawTargets = _registry.GetAllTargetsForExtension(sourceExt);
        var targetSet = new HashSet<string>(rawTargets, StringComparer.OrdinalIgnoreCase);

        foreach (var dst in rawTargets)
        {
            if (string.Equals(dst, "jpeg", StringComparison.OrdinalIgnoreCase) && targetSet.Contains("jpg"))
                continue;
            if (string.Equals(dst, "tif", StringComparison.OrdinalIgnoreCase) && targetSet.Contains("tiff"))
                continue;

            var resolution = _registry.ResolveForFormatPair(sourceExt, dst);
            if (resolution.Engine is null)
                continue;

            var engineId = resolution.MissingEngineId ?? resolution.Engine.Id;
            var isSame = string.Equals(sourceExt, dst, StringComparison.OrdinalIgnoreCase);
            var badge = _loc["shell.missing_badge"];

            if (!isSame)
            {
                var label = $"→ {dst.ToUpperInvariant()}";
                if (!resolution.IsAvailable)
                    label = $"{label} {badge}";

                list.Add(new PickerTargetOption(dst, null, label, engineId, resolution.IsAvailable));
            }

            foreach (var preset in _presets.GetPresetsFor(resolution.Engine.Id, dst))
            {
                if (string.Equals(preset.Id, "pdf-split", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(preset.Id, "pdf-compress", StringComparison.OrdinalIgnoreCase) && !isSame)
                    continue;

                var label = $"→ {dst.ToUpperInvariant()} ({_loc[preset.NameKey]})";
                if (!resolution.IsAvailable)
                    label = $"{label} {badge}";

                list.Add(new PickerTargetOption(dst, preset.Id, label, engineId, resolution.IsAvailable));
            }
        }

        return list;
    }

    private void StartDirectConversion(List<string> files, string targetExtension, string? presetId)
    {
        var targetExt = EngineRegistry.NormalizeExtension(targetExtension);
        var missingEngineIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? sampleMissingSrc = null;

        foreach (var file in files)
        {
            var srcExt = EngineRegistry.NormalizeExtension(Path.GetExtension(file));
            var res = _registry.ResolveForFormatPair(srcExt, targetExt);
            if (res.Engine is null)
            {
                ShowError(_loc["convert.unsupported_file"], Path.GetFileName(file));
                return;
            }

            if (!res.IsAvailable && !string.IsNullOrWhiteSpace(res.MissingEngineId))
            {
                missingEngineIds.Add(res.MissingEngineId);
                sampleMissingSrc ??= srcExt;
            }
        }

        if (missingEngineIds.Count > 0)
        {
            ShowMissingEnginePrompt(
                missingEngineIds.First(),
                sampleMissingSrc ?? EngineRegistry.NormalizeExtension(Path.GetExtension(files[0])),
                targetExt,
                presetId,
                files);
            return;
        }

        var pairs = files.Select(f => (FilePath: f, TargetExtension: targetExt, PresetId: presetId)).ToList();
        StartConversionJobs(pairs, alreadyVisible: false);
    }

    private void ShowMissingEnginePrompt(
        string engineId,
        string sourceExt,
        string targetExt,
        string? presetId,
        List<string> files)
    {
        _missingEngineId = engineId;
        _pendingMissingFiles = files;
        _pendingMissingTarget = targetExt;
        _pendingMissingPresetId = presetId;

        var entry = _engineManager.GetManifestEntry(engineId);
        var displayName = !string.IsNullOrWhiteSpace(entry?.DisplayName) ? entry.DisplayName : engineId;
        var sizeText = entry is not null && entry.SizeBytes > 0
            ? $"{entry.SizeBytes / (1024.0 * 1024.0):F1} MB"
            : "~20 MB";

        HeaderTitle = _loc["popup.missing_title"];
        MissingEngineBody = _loc.Format(
            "popup.missing_body",
            displayName,
            sourceExt.ToUpperInvariant(),
            targetExt.ToUpperInvariant(),
            sizeText);
        IsDownloadingEngine = false;
        DownloadProgress = 0;
        DownloadStatusText = string.Empty;
        PrimaryOutputPath = null;
        Mode = MiniPopupMode.MissingEngine;
        ShowPopupRequested?.Invoke();
    }

    private async Task DownloadAndConvertMissingAsync()
    {
        if (IsDownloadingEngine || string.IsNullOrWhiteSpace(_missingEngineId))
            return;

        if (!await DownloadRequiredEnginesAsync([_missingEngineId]))
            return;

        var files = _pendingMissingFiles.ToList();
        var target = _pendingMissingTarget;
        var preset = _pendingMissingPresetId;

        // Re-check if another required engine was also missing (e.g. libvips + qpdf).
        var pairs = files.Select(f => (FilePath: f, TargetExtension: target, PresetId: preset)).ToList();
        var nextMissing = FindFirstMissingEngine(pairs);
        if (nextMissing is not null)
        {
            var src = EngineRegistry.NormalizeExtension(Path.GetExtension(files[0]));
            ShowMissingEnginePrompt(nextMissing, src, target, preset, files);
            return;
        }

        StartConversionJobs(pairs, alreadyVisible: true);
    }

    private async Task ExecutePickerAsync()
    {
        if (IsDownloadingEngine)
            return;

        var pairs = new List<(string FilePath, string TargetExtension, string? PresetId)>();
        var requiredEngines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in PickerGroups)
        {
            if (group.SelectedOption is null)
                continue;

            var opt = group.SelectedOption;
            if (!opt.IsEngineAvailable)
            {
                var res = _registry.ResolveForFormatPair(group.SourceExtension, opt.TargetExtension);
                if (!res.IsAvailable && !string.IsNullOrWhiteSpace(res.MissingEngineId))
                    requiredEngines.Add(res.MissingEngineId);
            }

            foreach (var file in group.Files)
                pairs.Add((file, opt.TargetExtension, opt.PresetId));
        }

        if (pairs.Count == 0)
            return;

        if (requiredEngines.Count > 0)
        {
            if (!await DownloadRequiredEnginesAsync(requiredEngines.ToList()))
                return;
        }

        StartConversionJobs(pairs, alreadyVisible: true);
    }

    private string? FindFirstMissingEngine(List<(string FilePath, string TargetExtension, string? PresetId)> pairs)
    {
        foreach (var p in pairs)
        {
            var src = EngineRegistry.NormalizeExtension(Path.GetExtension(p.FilePath));
            var res = _registry.ResolveForFormatPair(src, p.TargetExtension);
            if (!res.IsAvailable && !string.IsNullOrWhiteSpace(res.MissingEngineId))
                return res.MissingEngineId;
        }

        return null;
    }

    private async Task<bool> DownloadRequiredEnginesAsync(List<string> engineIds)
    {
        if (_engineManager.CurrentManifest.Engines.Count == 0)
            await _engineManager.LoadManifestAsync(preferRemote: true).ConfigureAwait(false);

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            IsDownloadingEngine = true;
            DownloadProgress = 0;
        });

        try
        {
            for (var i = 0; i < engineIds.Count; i++)
            {
                var engineId = engineIds[i];
                var entry = _engineManager.GetManifestEntry(engineId);
                if (entry is null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        ShowError($"Manifest entry not found: {engineId}", string.Empty));
                    return false;
                }

                var stepIndex = i;
                var displayName = !string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.DisplayName : entry.Id;
                var progress = new Progress<EngineDownloadProgress>(p =>
                {
                    var overall = ((stepIndex + (p.Percentage / 100.0)) / engineIds.Count) * 100.0;
                    Dispatcher.UIThread.Post(() =>
                    {
                        DownloadProgress = overall;
                        DownloadStatusText = p.Stage switch
                        {
                            "verifying" => _loc["engines.status_verifying"],
                            "extracting" => _loc["engines.status_extracting"],
                            _ => _loc.Format("popup.downloading", displayName, p.Percentage)
                        };
                    });
                });

                var res = await _engineManager.InstallOrUpdateAsync(entry, progress, ct).ConfigureAwait(false);
                if (!res.Success)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        ShowError(res.ErrorMessage ?? "Download failed.", displayName));
                    return false;
                }
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsDownloadingEngine = false;
                DownloadStatusText = _loc["status.cancelled"];
            });
            return false;
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsDownloadingEngine = false);
        }
    }

    private void StartConversionJobs(
        List<(string FilePath, string TargetExtension, string? PresetId)> pairs,
        bool alreadyVisible)
    {
        CancelAutoCloseTimer();
        _activeJobs.Clear();
        PrimaryOutputPath = null;

        var pending = new List<(ConversionRequest Request, IConverterEngine Engine)>(pairs.Count);
        foreach (var pair in pairs)
        {
            var srcExt = EngineRegistry.NormalizeExtension(Path.GetExtension(pair.FilePath));
            var dstExt = EngineRegistry.NormalizeExtension(pair.TargetExtension);
            var engine = _registry.FindEngine(srcExt, dstExt);
            if (engine is null)
            {
                ShowError(_loc["convert.unsupported_file"], Path.GetFileName(pair.FilePath));
                return;
            }

            var preset = _presets.FindById(pair.PresetId);
            var outPath = ConversionQueue.ResolveOutputPath(
                pair.FilePath,
                dstExt,
                _settings.OutputMode,
                _settings.CustomOutputDirectory,
                _settings.ConflictPolicy);

            var request = new ConversionRequest(
                pair.FilePath,
                outPath,
                srcExt,
                dstExt,
                preset?.Id,
                preset?.Options);

            pending.Add((request, engine));
        }

        // Batch compatible engines (e.g. LibreOffice/Office) when multiple files share engine + target.
        var consumed = new HashSet<int>();
        for (var i = 0; i < pending.Count; i++)
        {
            if (consumed.Contains(i))
                continue;

            var entry = pending[i];
            if (entry.Engine is IBatchConverterEngine batchEngine &&
                batchEngine.SupportsBatch(entry.Request.TargetExtension))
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

                    var reqs = groupIndices.Select(idx => pending[idx].Request).ToArray();
                    _activeJobs.AddRange(_queue.EnqueueBatch(reqs));
                    continue;
                }
            }

            consumed.Add(i);
            _activeJobs.Add(_queue.Enqueue(entry.Request));
        }

        if (_activeJobs.Count == 0)
            return;

        if (alreadyVisible)
        {
            HeaderTitle = _loc["popup.progress_title"];
            ProgressHeadline = BuildProgressHeadline(_activeJobs);
            ProgressDetail = string.Empty;
            ProgressValue = 0;
            ProgressPercentText = "0%";
            Mode = MiniPopupMode.Progress;
        }

        _threshold.StartTracking(_activeJobs, alreadyVisible);
    }

    private void OnQueueJobUpdated(ConversionJob job)
        => _threshold.HandleJobUpdated(job);

    private void OnThresholdStateChanged(MiniPopupBatchSnapshot snapshot)
    {
        Dispatcher.UIThread.Post(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(MiniPopupBatchSnapshot snapshot)
    {
        switch (snapshot.Outcome)
        {
            case MiniPopupThresholdOutcome.ProgressVisible:
                HeaderTitle = _loc["popup.progress_title"];
                ProgressHeadline = BuildProgressHeadline(snapshot.Jobs);
                ProgressDetail = BuildProgressDetail(snapshot);
                ProgressValue = snapshot.AverageProgress;
                ProgressPercentText = $"{snapshot.AverageProgress:F0}%";
                Mode = MiniPopupMode.Progress;
                ShowPopupRequested?.Invoke();
                break;

            case MiniPopupThresholdOutcome.CompletedDirect:
            case MiniPopupThresholdOutcome.CompletedAfterProgress:
                ApplyCompletedSnapshot(snapshot.Jobs);
                ShowPopupRequested?.Invoke();
                break;

            case MiniPopupThresholdOutcome.FailedDirect:
            case MiniPopupThresholdOutcome.FailedAfterProgress:
                ApplyFailedSnapshot(snapshot.Jobs);
                ShowPopupRequested?.Invoke();
                break;
        }
    }

    private void ApplyCompletedSnapshot(IReadOnlyList<ConversionJob> jobs)
    {
        HeaderTitle = _loc["popup.completed_title"];
        PrimaryOutputPath = jobs.FirstOrDefault(j => !string.IsNullOrWhiteSpace(j.OutputPath))?.OutputPath
                            ?? jobs.FirstOrDefault()?.Request.OutputPath;

        if (jobs.Count == 1)
        {
            var job = jobs[0];
            var srcName = Path.GetFileName(job.Request.InputPath);
            var dstName = Path.GetFileName(job.OutputPath ?? job.Request.OutputPath);
            ResultMessage = _loc.Format("popup.completed_single", srcName, dstName);
            ResultMeta = $"{job.Elapsed.TotalMilliseconds:F0} ms · {job.EngineId}";
        }
        else
        {
            var totalMs = jobs.Max(j => j.Elapsed.TotalMilliseconds);
            ResultMessage = _loc.Format("popup.completed_batch", jobs.Count);
            ResultMeta = $"{totalMs:F0} ms";
        }

        Mode = MiniPopupMode.Completed;
        if (!_isPointerHovered)
            ArmAutoCloseTimer(TimeSpan.FromMilliseconds(3500));
    }

    public void SetPointerHover(bool isHovered)
    {
        _isPointerHovered = isHovered;
        if (Mode != MiniPopupMode.Completed)
            return;

        if (isHovered)
            CancelAutoCloseTimer();
        else
            ArmAutoCloseTimer(TimeSpan.FromMilliseconds(1500));
    }

    private void ArmAutoCloseTimer(TimeSpan delay)
    {
        CancelAutoCloseTimer();
        _autoCloseTimer = new Timer(_ => Dispatcher.UIThread.Post(() =>
        {
            if (Mode == MiniPopupMode.Completed && !_isPointerHovered)
                ClosePopup();
        }), null, delay, Timeout.InfiniteTimeSpan);
    }

    private void CancelAutoCloseTimer()
    {
        _autoCloseTimer?.Dispose();
        _autoCloseTimer = null;
    }

    private void ApplyFailedSnapshot(IReadOnlyList<ConversionJob> jobs)
    {
        var cancelled = jobs.All(j => j.Status == ConversionJobStatus.Cancelled);
        if (cancelled)
        {
            ClosePopup();
            return;
        }

        var failed = jobs.FirstOrDefault(j => j.Status == ConversionJobStatus.Failed);
        ShowError(
            failed?.ErrorMessage ?? _loc["popup.failed_title"],
            failed is not null ? Path.GetFileName(failed.Request.InputPath) : string.Empty);
    }

    private void ShowError(string message, string meta)
    {
        HeaderTitle = _loc["popup.failed_title"];
        ResultMessage = message;
        ResultMeta = meta;
        PrimaryOutputPath = null;
        Mode = MiniPopupMode.Error;
        ShowPopupRequested?.Invoke();
    }

    private string BuildProgressHeadline(IReadOnlyList<ConversionJob> jobs)
    {
        if (jobs.Count == 1)
        {
            var req = jobs[0].Request;
            return $"{Path.GetFileName(req.InputPath)} → .{req.TargetExtension.ToLowerInvariant()}";
        }

        var done = jobs.Count(j => j.Status == ConversionJobStatus.Completed);
        return _loc.Format("popup.progress_batch", done, jobs.Count);
    }

    private string BuildProgressDetail(MiniPopupBatchSnapshot snapshot)
    {
        var active = snapshot.Jobs.FirstOrDefault(j => j.Status == ConversionJobStatus.Running)
                     ?? snapshot.Jobs[0];

        if (!string.IsNullOrWhiteSpace(snapshot.Stage))
            return $"{Path.GetFileName(active.Request.InputPath)} · {snapshot.Stage}";

        return active.EngineId;
    }

    private void CancelActiveOperation()
    {
        if (IsDownloadingEngine)
        {
            _downloadCts?.Cancel();
            return;
        }

        foreach (var job in _activeJobs)
        {
            if (job.Status is ConversionJobStatus.Queued or ConversionJobStatus.Running)
                _queue.Cancel(job.Id);
        }

        ClosePopup();
    }

    private void OpenPrimaryOutputFolder()
    {
        if (!string.IsNullOrWhiteSpace(PrimaryOutputPath))
        {
            OpenFolderRequested?.Invoke(PrimaryOutputPath);
            ClosePopup();
        }
    }

    private void ClosePopup()
    {
        CancelAutoCloseTimer();
        Mode = MiniPopupMode.Hidden;
        ClosePopupRequested?.Invoke();
    }

    public void Dispose()
    {
        CancelAutoCloseTimer();
        _queue.JobUpdated -= OnQueueJobUpdated;
        _threshold.StateChanged -= OnThresholdStateChanged;
        _threshold.Dispose();
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
    }
}
