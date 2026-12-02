namespace Foldway.Core.Models;

public sealed class EngineManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string UpdatedAt { get; set; } = string.Empty;
    public List<EngineManifestEntry> Engines { get; set; } = [];
}

public sealed class EngineManifestEntry
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string License { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string ArchiveType { get; set; } = "zip";
    public long SizeBytes { get; set; }
    public string PrimaryExecutable { get; set; } = string.Empty;
    public string ExtractMode { get; set; } = "executables";
    public List<string> ExtractFiles { get; set; } = [];
}

public sealed class InstalledEngineMetadata
{
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string InstalledAtUtc { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
}

public sealed record EngineDownloadProgress(
    string Stage,
    long BytesDownloaded,
    long? TotalBytes,
    double Percentage);

public sealed record EngineInstallResult(
    bool Success,
    string? ExecutablePath,
    string? ErrorMessage);
