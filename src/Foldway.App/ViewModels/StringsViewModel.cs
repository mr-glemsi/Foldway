using Foldway.Core.Localization;

namespace Foldway.App.ViewModels;

public sealed class StringsViewModel : ObservableObject
{
    private readonly LocalizationService _loc;

    public StringsViewModel(LocalizationService loc)
    {
        _loc = loc;
        _loc.LanguageChanged += () => OnPropertyChanged(string.Empty);
    }

    public string NavConvert => _loc["nav.convert"];
    public string NavEngines => _loc["nav.engines"];
    public string NavSettings => _loc["nav.settings"];

    public string ConvertTitle => _loc["convert.title"];
    public string ConvertAddFiles => _loc["convert.add_files"];
    public string ConvertStart => _loc["convert.start"];
    public string ConvertCancelAll => _loc["convert.cancel_all"];
    public string ConvertClearDone => _loc["convert.clear_done"];
    public string ConvertDropTitle => _loc["convert.drop_title"];
    public string ConvertDropSubtitle => _loc["convert.drop_subtitle"];
    public string ConvertDropFormats => _loc["convert.drop_formats"];
    public string ConvertBrowse => _loc["convert.browse"];
    public string ConvertTargetAll => _loc["convert.target_all"];
    public string ConvertEmptyTitle => _loc["convert.empty_title"];
    public string ConvertEmptyHint => _loc["convert.empty_hint"];
    public string ConvertOpenFolder => _loc["convert.open_folder"];
    public string ConvertRemove => _loc["convert.remove"];
    public string ConvertCancel => _loc["convert.cancel"];
    public string ConvertImageScale => _loc["convert.image_scale"];
    public string ConvertImageQuality => _loc["convert.image_quality"];
    public string ConvertPdfPagesLabel => _loc["convert.pdf_pages_label"];
    public string ConvertPdfPagesPlaceholder => _loc["convert.pdf_pages_placeholder"];

    public string EnginesTitle => _loc["engines.title"];
    public string EnginesSubtitle => _loc["engines.subtitle"];
    public string EnginesPathLabel => _loc["engines.path_label"];
    public string EnginesCheckUpdates => _loc["engines.check_updates"];
    public string EnginesDownload => _loc["engines.download"];
    public string EnginesUpdate => _loc["engines.update"];
    public string EnginesUninstall => _loc["engines.uninstall"];
    public string EnginesCancel => _loc["engines.cancel"];
    public string EnginesCustomPath => _loc["engines.custom_path"];
    public string EnginesCustomPathPlaceholder => _loc["engines.custom_path_placeholder"];
    public string EnginesBrowseExe => _loc["engines.browse_exe"];
    public string EnginesResetPath => _loc["engines.reset_path"];

    public string OnboardingTitle => _loc["onboarding.title"];
    public string OnboardingSubtitle => _loc["onboarding.subtitle"];
    public string OnboardingIncludedNote => _loc["onboarding.included_note"];
    public string OnboardingInstallSelected => _loc["onboarding.install_selected"];
    public string OnboardingSkip => _loc["onboarding.skip"];

    public string SettingsTitle => _loc["settings.title"];
    public string SettingsLanguage => _loc["settings.language"];
    public string SettingsCpuConcurrency => _loc["settings.cpu_concurrency"];
    public string SettingsGpuConcurrency => _loc["settings.gpu_concurrency"];
    public string SettingsOutputMode => _loc["settings.output_mode"];
    public string SettingsOutputSameFolder => _loc["settings.output_same_folder"];
    public string SettingsOutputCustomFolder => _loc["settings.output_custom_folder"];
    public string SettingsBrowseFolder => _loc["settings.browse_folder"];
    public string SettingsConflictPolicy => _loc["settings.conflict_policy"];
    public string SettingsConflictRename => _loc["settings.conflict_rename"];
    public string SettingsConflictOverwrite => _loc["settings.conflict_overwrite"];
    public string SettingsSevenZipPath => _loc["settings.sevenzip_path"];
    public string SettingsSevenZipPlaceholder => _loc["settings.sevenzip_placeholder"];
    public string SettingsResetPath => _loc["settings.reset_path"];
    public string SettingsSaved => _loc["settings.saved"];
    public string SettingsShellTitle => _loc["settings.shell_title"];
    public string SettingsShellClassic => _loc["settings.shell_classic"];
    public string SettingsShellSparse => _loc["settings.shell_sparse"];
    public string SettingsShellRegister => _loc["settings.shell_register"];
    public string SettingsShellUnregister => _loc["settings.shell_unregister"];
    public string SettingsSectionGeneral => _loc["settings.section_general"];
    public string SettingsSectionOutput => _loc["settings.section_output"];
    public string SettingsShellWin10Note => _loc["settings.shell_win10_note"];
    public string SettingsShellModernDesc => _loc["settings.shell_modern_desc"];
    public string SettingsShellClassicDesc => _loc["settings.shell_classic_desc"];
    public string SettingsUpdatesTitle => _loc["settings.updates_title"];
    public string SettingsUpdatesAutoCheck => _loc["settings.updates_auto_check"];
    public string SettingsUpdatesCheckNow => _loc["settings.updates_check_now"];
    public string UpdateBannerDownload => _loc["update.banner_download"];
    public string UpdateBannerInstall => _loc["update.banner_install"];
    public string UpdateBannerDismiss => _loc["update.banner_dismiss"];

    public string PopupPickerTitle => _loc["popup.picker_title"];
    public string PopupConvertNow => _loc["popup.convert_now"];
    public string PopupMissingTitle => _loc["popup.missing_title"];
    public string PopupDownloadAndConvert => _loc["popup.download_and_convert"];
    public string PopupProgressTitle => _loc["popup.progress_title"];
    public string PopupCompletedTitle => _loc["popup.completed_title"];
    public string PopupFailedTitle => _loc["popup.failed_title"];
    public string PopupOpenFolder => _loc["popup.open_folder"];
    public string PopupClose => _loc["popup.close"];
}
