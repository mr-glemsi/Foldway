using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Foldway.Core.Models;
using Foldway.Core.Settings;

namespace Foldway.Core.Updates;

public sealed class AppUpdateService
{
    public static readonly string CurrentVersion = ResolveAssemblyVersion();
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(24);
    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private static string ResolveAssemblyVersion()
    {
        var raw = typeof(AppUpdateService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(raw))
            return "1.0.0";

        var plus = raw.IndexOf('+');
        return NormalizeVersion(plus >= 0 ? raw[..plus] : raw);
    }

    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _utcNow;

    public AppUpdateService(
        AppSettings settings,
        SettingsStore settingsStore,
        HttpClient? httpClient = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _http = httpClient ?? SharedHttpClient;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<AppUpdateCheckResult> CheckForUpdateAsync(bool force, CancellationToken ct = default)
    {
        var now = _utcNow();
        if (!force &&
            _settings.LastUpdateCheckUtc is { } lastCheck &&
            now - lastCheck < DefaultCooldown)
        {
            var cached = BuildCachedUpdateIfNewer();
            if (cached is not null)
            {
                if (string.Equals(_settings.DismissedUpdateVersion, cached.Version, StringComparison.OrdinalIgnoreCase))
                    return new AppUpdateCheckResult(UpdateCheckStatus.SkippedCooldown, null, FromCache: true);

                return new AppUpdateCheckResult(UpdateCheckStatus.UpdateAvailable, cached, FromCache: true);
            }

            return new AppUpdateCheckResult(UpdateCheckStatus.SkippedCooldown, null, FromCache: true);
        }

        var apiUrl = string.IsNullOrWhiteSpace(_settings.UpdateReleasesApiUrl)
            ? "https://api.github.com/repos/mr-glemsi/Foldway/releases/latest"
            : _settings.UpdateReleasesApiUrl.Trim();

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.UserAgent.ParseAdd($"Foldway/{CurrentVersion}");

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                // Persist cooldown timestamp on 404/403 so startup does not hammer GitHub if no release exists yet.
                if (!force && (int)resp.StatusCode is 403 or 404)
                {
                    _settings.LastUpdateCheckUtc = now;
                    _settingsStore.Save(_settings);
                }

                return new AppUpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    null,
                    FromCache: false,
                    $"HTTP {(int)resp.StatusCode}");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var release = JsonSerializer.Deserialize(json, CoreJsonContext.Default.GitHubReleaseDto);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
                return new AppUpdateCheckResult(UpdateCheckStatus.Failed, null, FromCache: false, "Invalid release payload.");

            if (release.Draft || release.Prerelease)
            {
                _settings.LastUpdateCheckUtc = now;
                _settingsStore.Save(_settings);
                return new AppUpdateCheckResult(UpdateCheckStatus.UpToDate, null, FromCache: false);
            }

            var latestVersion = NormalizeVersion(release.TagName);
            var asset = SelectInstallerAsset(release.Assets);

            _settings.LastUpdateCheckUtc = now;
            _settings.CachedLatestVersion = latestVersion;
            _settings.CachedReleaseUrl = release.HtmlUrl;
            _settings.CachedInstallerAssetUrl = asset?.BrowserDownloadUrl;
            _settings.CachedInstallerAssetName = asset?.Name;
            _settings.CachedInstallerAssetSize = asset?.Size ?? 0;
            _settingsStore.Save(_settings);

            if (CompareVersions(latestVersion, CurrentVersion) > 0)
            {
                if (!force && string.Equals(_settings.DismissedUpdateVersion, latestVersion, StringComparison.OrdinalIgnoreCase))
                    return new AppUpdateCheckResult(UpdateCheckStatus.UpToDate, null, FromCache: false);

                var info = new AppUpdateInfo(
                    latestVersion,
                    release.HtmlUrl,
                    asset?.BrowserDownloadUrl,
                    asset?.Name,
                    asset?.Size ?? 0);
                return new AppUpdateCheckResult(UpdateCheckStatus.UpdateAvailable, info, FromCache: false);
            }

            return new AppUpdateCheckResult(UpdateCheckStatus.UpToDate, null, FromCache: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AppUpdateCheckResult(UpdateCheckStatus.Failed, null, FromCache: false, ex.Message);
        }
    }

    public async Task<string> DownloadInstallerAsync(
        AppUpdateInfo update,
        IProgress<UpdateDownloadProgress>? progress = null,
        string? destinationDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (string.IsNullOrWhiteSpace(update.InstallerAssetUrl))
            throw new InvalidOperationException("No Windows installer (.exe) asset was found in this release.");

        var dir = string.IsNullOrWhiteSpace(destinationDirectory)
            ? Path.Combine(Path.GetTempPath(), "Foldway", "updates")
            : destinationDirectory;
        Directory.CreateDirectory(dir);

        var fileName = SanitizeFileName(
            string.IsNullOrWhiteSpace(update.InstallerAssetName)
                ? $"Foldway-Setup-{update.Version}-x64.exe"
                : update.InstallerAssetName);

        var finalPath = Path.Combine(dir, fileName);
        var partPath = $"{finalPath}.{Guid.NewGuid():N}.part";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, update.InstallerAssetUrl);
            req.Headers.UserAgent.ParseAdd($"Foldway/{CurrentVersion}");

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? update.InstallerAssetSize;
            await using var source = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    var pct = totalBytes > 0 ? Math.Clamp(received * 100.0 / totalBytes, 0, 100) : 0;
                    progress?.Report(new UpdateDownloadProgress(pct, received, totalBytes));
                }
            }

            File.Move(partPath, finalPath, overwrite: true);
            var finalSize = new FileInfo(finalPath).Length;
            progress?.Report(new UpdateDownloadProgress(100, finalSize, finalSize));
            return finalPath;
        }
        finally
        {
            try
            {
                if (File.Exists(partPath))
                    File.Delete(partPath);
            }
            catch
            {
                // Ignore temp cleanup errors.
            }
        }
    }

    public void DismissVersion(string version)
    {
        _settings.DismissedUpdateVersion = NormalizeVersion(version);
        _settingsStore.Save(_settings);
    }

    public static bool LaunchInstaller(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
            return false;

        Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
        return true;
    }

    public static GitHubReleaseAssetDto? SelectInstallerAsset(IReadOnlyList<GitHubReleaseAssetDto>? assets)
    {
        if (assets is null || assets.Count == 0)
            return null;

        // 1. Prefer Foldway Inno Setup x64 installer
        var preferred = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("x64", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl));
        if (preferred is not null)
            return preferred;

        // 2. Any Setup .exe
        var setupExe = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl));
        if (setupExe is not null)
            return setupExe;

        // 3. Any .exe
        return assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl));
    }

    public static string NormalizeVersion(string raw)
        => raw.Trim().TrimStart('v', 'V');

    public static int CompareVersions(string left, string right)
    {
        var l = ParseSemVer(left);
        var r = ParseSemVer(right);

        var c = l.Major.CompareTo(r.Major);
        if (c != 0) return c;
        c = l.Minor.CompareTo(r.Minor);
        if (c != 0) return c;
        c = l.Patch.CompareTo(r.Patch);
        if (c != 0) return c;

        // Stable release > prerelease (e.g. 1.2.0 > 1.2.0-beta.1)
        if (string.IsNullOrEmpty(l.Prerelease) && !string.IsNullOrEmpty(r.Prerelease))
            return 1;
        if (!string.IsNullOrEmpty(l.Prerelease) && string.IsNullOrEmpty(r.Prerelease))
            return -1;

        return string.Compare(l.Prerelease, r.Prerelease, StringComparison.OrdinalIgnoreCase);
    }

    private AppUpdateInfo? BuildCachedUpdateIfNewer()
    {
        if (string.IsNullOrWhiteSpace(_settings.CachedLatestVersion))
            return null;

        var cachedVer = NormalizeVersion(_settings.CachedLatestVersion);
        if (CompareVersions(cachedVer, CurrentVersion) <= 0)
            return null;

        return new AppUpdateInfo(
            cachedVer,
            _settings.CachedReleaseUrl ?? string.Empty,
            _settings.CachedInstallerAssetUrl,
            _settings.CachedInstallerAssetName,
            _settings.CachedInstallerAssetSize);
    }

    private static (int Major, int Minor, int Patch, string Prerelease) ParseSemVer(string raw)
    {
        var clean = NormalizeVersion(raw);
        var plusIdx = clean.IndexOf('+');
        if (plusIdx >= 0)
            clean = clean[..plusIdx];

        var dashIdx = clean.IndexOf('-');
        var prerelease = string.Empty;
        if (dashIdx >= 0)
        {
            prerelease = clean[(dashIdx + 1)..];
            clean = clean[..dashIdx];
        }

        var parts = clean.Split('.');
        var major = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : 0;
        return (major, minor, patch, prerelease);
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        var result = new string(chars);
        return string.IsNullOrWhiteSpace(result) ? "Foldway-Setup.exe" : result;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Foldway/{CurrentVersion}");
        return client;
    }
}
