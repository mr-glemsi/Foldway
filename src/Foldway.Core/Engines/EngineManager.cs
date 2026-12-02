using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Foldway.Core.Models;
using Foldway.Core.Settings;

namespace Foldway.Core.Engines;

public sealed class EngineManager
{
    private const string InstalledMetadataFileName = ".installed.json";

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly HttpClient _httpClient;
    private readonly string _enginesRootDir;
    private readonly string _bundledManifestPath;

    public EngineManager(
        AppSettings settings,
        SettingsStore settingsStore,
        HttpClient? httpClient = null,
        string? enginesRootDir = null,
        string? bundledManifestPath = null)
    {
        _settings = settings;
        _settingsStore = settingsStore;
        _httpClient = httpClient ?? SharedHttpClient;
        _enginesRootDir = string.IsNullOrWhiteSpace(enginesRootDir)
            ? Path.Combine(SettingsStore.GetDefaultAppDataDirectory(), "engines")
            : enginesRootDir;
        _bundledManifestPath = string.IsNullOrWhiteSpace(bundledManifestPath)
            ? Path.Combine(AppContext.BaseDirectory, "manifests", "engines.json")
            : bundledManifestPath;
    }

    public EngineManifest CurrentManifest { get; private set; } = new();

    public string EnginesRootDirectory => _enginesRootDir;

    public event Action<string>? EngineChanged;

    public async Task<EngineManifest> LoadManifestAsync(bool preferRemote = true, CancellationToken ct = default)
    {
        if (preferRemote && Uri.TryCreate(_settings.ManifestUrl, UriKind.Absolute, out var manifestUri) &&
            (manifestUri.Scheme == Uri.UriSchemeHttp || manifestUri.Scheme == Uri.UriSchemeHttps))
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

                using var response = await _httpClient
                    .GetAsync(manifestUri, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
                    var remote = await JsonSerializer
                        .DeserializeAsync(stream, CoreJsonContext.Default.EngineManifest, timeoutCts.Token)
                        .ConfigureAwait(false);

                    if (remote is not null && remote.Engines.Count > 0)
                    {
                        CurrentManifest = remote;
                        return remote;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Fall back to bundled manifest.
            }
        }

        if (File.Exists(_bundledManifestPath))
        {
            var json = await File.ReadAllTextAsync(_bundledManifestPath, ct).ConfigureAwait(false);
            var bundled = JsonSerializer.Deserialize(json, CoreJsonContext.Default.EngineManifest);
            if (bundled is not null)
            {
                CurrentManifest = bundled;
                return bundled;
            }
        }

        CurrentManifest = new EngineManifest();
        return CurrentManifest;
    }

    public EngineManifestEntry? GetManifestEntry(string engineId)
        => CurrentManifest.Engines.FirstOrDefault(e =>
            string.Equals(e.Id, engineId, StringComparison.OrdinalIgnoreCase));

    public InstalledEngineMetadata? GetInstalledMetadata(string engineId)
    {
        var metaPath = Path.Combine(_enginesRootDir, engineId, InstalledMetadataFileName);
        if (!File.Exists(metaPath))
            return null;

        try
        {
            var json = File.ReadAllText(metaPath);
            return JsonSerializer.Deserialize(json, CoreJsonContext.Default.InstalledEngineMetadata);
        }
        catch
        {
            return null;
        }
    }

    public bool IsManagedInstall(string engineId)
    {
        var dir = Path.Combine(_enginesRootDir, engineId);
        return File.Exists(Path.Combine(dir, InstalledMetadataFileName)) || Directory.Exists(dir);
    }

    public bool HasUpdateAvailable(string engineId)
    {
        var installed = GetInstalledMetadata(engineId);
        var manifest = GetManifestEntry(engineId);
        if (installed is null || manifest is null)
            return false;

        return !string.Equals(installed.Version, manifest.Version, StringComparison.OrdinalIgnoreCase) ||
               !string.Equals(installed.Sha256, manifest.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public string? ResolveExecutable(
        string engineId,
        string executableName,
        IEnumerable<string>? extraCandidates = null)
    {
        if (_settings.ManualEnginePaths.TryGetValue(engineId, out var manual) &&
            !string.IsNullOrWhiteSpace(manual) &&
            File.Exists(manual))
        {
            return manual;
        }

        var bundled = Path.Combine(AppContext.BaseDirectory, "engines", engineId, executableName);
        if (File.Exists(bundled))
            return bundled;

        var managed = Path.Combine(_enginesRootDir, engineId, executableName);
        if (File.Exists(managed))
            return managed;

        if (extraCandidates is not null)
        {
            foreach (var candidate in extraCandidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    return candidate;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(segment.Trim(), executableName);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    public async Task<EngineInstallResult> InstallOrUpdateAsync(
        EngineManifestEntry entry,
        IProgress<EngineDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.PrimaryExecutable))
            return new EngineInstallResult(false, null, "Invalid engine manifest entry.");

        if (string.IsNullOrWhiteSpace(entry.DownloadUrl))
            return new EngineInstallResult(false, null, "Manifest entry is missing downloadUrl.");

        if (string.IsNullOrWhiteSpace(entry.Sha256))
            return new EngineInstallResult(false, null, "Manifest entry is missing required SHA256 digest.");

        if (!string.Equals(entry.ArchiveType, "zip", StringComparison.OrdinalIgnoreCase))
            return new EngineInstallResult(false, null, $"Unsupported archive type: {entry.ArchiveType}");

        Directory.CreateDirectory(_enginesRootDir);

        var stagingRoot = Path.Combine(_enginesRootDir, ".staging", $"{entry.Id}_{Guid.NewGuid():N}");
        var archivePartPath = Path.Combine(stagingRoot, "archive.zip.part");
        var extractedDir = Path.Combine(stagingRoot, "extracted");
        Directory.CreateDirectory(extractedDir);

        try
        {
            progress?.Report(new EngineDownloadProgress("downloading", 0, entry.SizeBytes > 0 ? entry.SizeBytes : null, 0));

            using (var response = await _httpClient
                .GetAsync(entry.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength ?? (entry.SizeBytes > 0 ? entry.SizeBytes : null);
                await using var sourceStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(
                    archivePartPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);

                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await sourceStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;

                    var pct = totalBytes is > 0
                        ? Math.Clamp((downloaded / (double)totalBytes.Value) * 80.0, 0, 80)
                        : 10;
                    progress?.Report(new EngineDownloadProgress("downloading", downloaded, totalBytes, pct));
                }
            }

            progress?.Report(new EngineDownloadProgress("verifying", 0, null, 85));
            var actualSha256 = await ComputeSha256Async(archivePartPath, ct).ConfigureAwait(false);
            if (!string.Equals(actualSha256, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new EngineInstallResult(
                    false,
                    null,
                    $"SHA256 mismatch for {entry.Id}: expected {entry.Sha256}, got {actualSha256}.");
            }

            progress?.Report(new EngineDownloadProgress("extracting", 0, null, 90));
            ExtractArchive(archivePartPath, extractedDir, entry, progress, ct);

            var targetDir = Path.Combine(_enginesRootDir, entry.Id);
            var primaryExePath = Path.Combine(extractedDir, entry.PrimaryExecutable);
            if (!File.Exists(primaryExePath))
                return new EngineInstallResult(false, null, $"Primary executable '{entry.PrimaryExecutable}' was not found in archive.");

            var finalExePath = Path.Combine(targetDir, entry.PrimaryExecutable);
            var metadata = new InstalledEngineMetadata
            {
                Id = entry.Id,
                Version = entry.Version,
                Sha256 = actualSha256,
                InstalledAtUtc = DateTime.UtcNow.ToString("O"),
                ExecutablePath = finalExePath
            };

            var metaJson = JsonSerializer.Serialize(metadata, CoreJsonContext.Default.InstalledEngineMetadata);
            await File.WriteAllTextAsync(Path.Combine(extractedDir, InstalledMetadataFileName), metaJson, ct).ConfigureAwait(false);

            SwapDirectoryAtomic(extractedDir, targetDir, entry.Id);
            progress?.Report(new EngineDownloadProgress("done", 0, null, 100));

            EngineChanged?.Invoke(entry.Id);
            return new EngineInstallResult(true, finalExePath, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new EngineInstallResult(false, null, ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
        }
    }

    public bool Uninstall(string engineId)
    {
        var targetDir = Path.Combine(_enginesRootDir, engineId);
        if (!Directory.Exists(targetDir))
            return false;

        Directory.Delete(targetDir, recursive: true);
        EngineChanged?.Invoke(engineId);
        return true;
    }

    public void SetManualPath(string engineId, string? path)
    {
        var normalized = path?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized))
            _settings.ManualEnginePaths.Remove(engineId);
        else
            _settings.ManualEnginePaths[engineId] = normalized;

        _settingsStore.Save(_settings);
        EngineChanged?.Invoke(engineId);
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static void ExtractArchive(
        string zipPath,
        string extractedDir,
        EngineManifestEntry entry,
        IProgress<EngineDownloadProgress>? progress,
        CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var rootFull = Path.GetFullPath(extractedDir);
        var rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (string.Equals(entry.ExtractMode, "bin_tree", StringComparison.OrdinalIgnoreCase))
        {
            var prefix = FindBinTreePrefix(archive, entry.PrimaryExecutable);
            var matching = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name) &&
                            (string.IsNullOrEmpty(prefix) || e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (matching.Count == 0)
                throw new InvalidDataException($"No entries found for '{entry.PrimaryExecutable}' in archive.");

            for (var i = 0; i < matching.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var zipEntry = matching[i];
                var relPath = string.IsNullOrEmpty(prefix)
                    ? zipEntry.FullName
                    : zipEntry.FullName[prefix.Length..];
                relPath = relPath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (string.IsNullOrEmpty(relPath))
                    continue;

                var destPath = Path.GetFullPath(Path.Combine(rootFull, relPath));
                if (!destPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Archive contains unsafe path: {zipEntry.FullName}");

                var parentDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                zipEntry.ExtractToFile(destPath, overwrite: true);

                var pct = 90.0 + (8.0 * (i + 1) / matching.Count);
                progress?.Report(new EngineDownloadProgress("extracting", 0, null, pct));
            }

            return;
        }

        var wanted = new HashSet<string>(
            entry.ExtractFiles.Count > 0 ? entry.ExtractFiles : [entry.PrimaryExecutable],
            StringComparer.OrdinalIgnoreCase);

        var fileEntries = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && wanted.Contains(e.Name))
            .ToList();

        for (var i = 0; i < fileEntries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var zipEntry = fileEntries[i];
            var fileName = Path.GetFileName(zipEntry.Name);
            var destPath = Path.GetFullPath(Path.Combine(rootFull, fileName));
            if (!destPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive contains unsafe path: {zipEntry.FullName}");

            zipEntry.ExtractToFile(destPath, overwrite: true);
            var pct = 90.0 + (8.0 * (i + 1) / Math.Max(1, fileEntries.Count));
            progress?.Report(new EngineDownloadProgress("extracting", 0, null, pct));
        }
    }

    private static string FindBinTreePrefix(ZipArchive archive, string primaryExecutable)
    {
        foreach (var entry in archive.Entries)
        {
            if (!string.Equals(entry.Name, primaryExecutable, StringComparison.OrdinalIgnoreCase))
                continue;

            var normalized = entry.FullName.Replace('\\', '/');
            var lastSlash = normalized.LastIndexOf('/');
            return lastSlash >= 0 ? normalized[..(lastSlash + 1)] : string.Empty;
        }

        throw new InvalidDataException($"Archive does not contain '{primaryExecutable}'.");
    }

    private void SwapDirectoryAtomic(string extractedDir, string targetDir, string engineId)
    {
        string? backupDir = null;
        if (Directory.Exists(targetDir))
        {
            backupDir = Path.Combine(_enginesRootDir, $".backup_{engineId}_{Guid.NewGuid():N}");
            Directory.Move(targetDir, backupDir);
        }

        try
        {
            Directory.Move(extractedDir, targetDir);
        }
        catch
        {
            if (backupDir is not null && Directory.Exists(backupDir) && !Directory.Exists(targetDir))
                Directory.Move(backupDir, targetDir);
            throw;
        }

        if (backupDir is not null)
            TryDeleteDirectory(backupDir);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Foldway/{Updates.AppUpdateService.CurrentVersion}");
        return client;
    }
}
