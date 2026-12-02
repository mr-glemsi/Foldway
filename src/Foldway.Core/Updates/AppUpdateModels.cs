using System.Text.Json.Serialization;

namespace Foldway.Core.Updates;

public sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubReleaseAssetDto> Assets { get; set; } = [];
}

public sealed class GitHubReleaseAssetDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

public sealed record AppUpdateInfo(
    string Version,
    string ReleaseUrl,
    string? InstallerAssetUrl,
    string? InstallerAssetName,
    long InstallerAssetSize);

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    SkippedCooldown,
    Failed
}

public sealed record AppUpdateCheckResult(
    UpdateCheckStatus Status,
    AppUpdateInfo? Update,
    bool FromCache,
    string? ErrorMessage = null);

public readonly record struct UpdateDownloadProgress(
    double Percent,
    long BytesReceived,
    long TotalBytes);
