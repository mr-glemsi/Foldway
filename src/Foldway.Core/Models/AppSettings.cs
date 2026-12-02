namespace Foldway.Core.Models;

public sealed class AppSettings
{
    public string Language { get; set; } = "auto";
    public int CpuConcurrency { get; set; } = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
    public int GpuConcurrency { get; set; } = 1;
    public string OutputMode { get; set; } = "same_folder";
    public string CustomOutputDirectory { get; set; } = string.Empty;
    public string ConflictPolicy { get; set; } = "rename";
    public bool HasCompletedOnboarding { get; set; } = false;
    public bool HasAutoDetectedShellMenu { get; set; } = false;
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
    public string? CachedLatestVersion { get; set; }
    public string? CachedReleaseUrl { get; set; }
    public string? CachedInstallerAssetUrl { get; set; }
    public string? CachedInstallerAssetName { get; set; }
    public long CachedInstallerAssetSize { get; set; }
    public string? DismissedUpdateVersion { get; set; }
    public string UpdateReleasesApiUrl { get; set; } = "https://api.github.com/repos/mr-glemsi/Foldway/releases/latest";
    public string ManifestUrl { get; set; } = "https://raw.githubusercontent.com/mr-glemsi/Foldway/main/manifests/engines.json";
    public Dictionary<string, string> ManualEnginePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
