using System.Net;
using System.Text;
using Foldway.Core.Models;
using Foldway.Core.Settings;
using Foldway.Core.Shell;
using Foldway.Core.Updates;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class AppUpdateAndShellDetectionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayUpdateTests", Guid.NewGuid().ToString("N"));

    public AppUpdateAndShellDetectionTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ShellDetection_Recommends_Correct_ContextMenu_For_Win10_Win11Classic_And_Win11Modern()
    {
        var win10 = ShellRegistrationService.DetermineContextMenuRecommendation(osBuild: 19045, hasWin11ClassicOverride: false);
        Assert.False(win10.IsWindows11);
        Assert.False(win10.RecommendModern);
        Assert.True(win10.RecommendClassic);

        var win11Classic = ShellRegistrationService.DetermineContextMenuRecommendation(osBuild: 22631, hasWin11ClassicOverride: true);
        Assert.True(win11Classic.IsWindows11);
        Assert.False(win11Classic.RecommendModern);
        Assert.True(win11Classic.RecommendClassic);

        var win11Modern = ShellRegistrationService.DetermineContextMenuRecommendation(osBuild: 26100, hasWin11ClassicOverride: false);
        Assert.True(win11Modern.IsWindows11);
        Assert.True(win11Modern.RecommendModern);
        Assert.False(win11Modern.RecommendClassic);
    }

    [Fact]
    public void UpdateService_Compares_SemVer_And_Selects_Preferred_Setup_Exe_Asset()
    {
        Assert.True(AppUpdateService.CompareVersions("v1.1.0", "1.0.0") > 0);
        Assert.True(AppUpdateService.CompareVersions("1.0.1", "1.0.0") > 0);
        Assert.True(AppUpdateService.CompareVersions("1.2.0", "1.2.0-beta.1") > 0);
        Assert.Equal(0, AppUpdateService.CompareVersions("v1.0.0", "1.0.0"));
        Assert.True(AppUpdateService.CompareVersions("0.9.9", "1.0.0") < 0);

        List<GitHubReleaseAssetDto> assets =
        [
            new() { Name = "Foldway-1.2.0-portable.zip", BrowserDownloadUrl = "https://example.invalid/portable.zip", Size = 100 },
            new() { Name = "Foldway-Setup-1.2.0-x64.exe", BrowserDownloadUrl = "https://example.invalid/Foldway-Setup-1.2.0-x64.exe", Size = 13_500_000 },
            new() { Name = "checksums.txt", BrowserDownloadUrl = "https://example.invalid/checksums.txt", Size = 512 }
        ];

        var selected = AppUpdateService.SelectInstallerAsset(assets);
        Assert.NotNull(selected);
        Assert.Equal("Foldway-Setup-1.2.0-x64.exe", selected.Name);
    }

    [Fact]
    public async Task UpdateService_Enforces_24Hour_Cooldown_And_Downloads_Installer_With_Progress()
    {
        var settingsPath = Path.Combine(_tempDir, "settings.json");
        var store = new SettingsStore(settingsPath);
        var settings = new AppSettings
        {
            UpdateReleasesApiUrl = "https://api.github.com/repos/gorkemgedik/Foldway/releases/latest"
        };

        var fakePayload = new byte[128 * 1024];
        for (var i = 0; i < fakePayload.Length; i++)
            fakePayload[i] = (byte)(i % 251);

        const string releaseJson = """
        {
          "tag_name": "v1.2.0",
          "name": "Foldway v1.2.0",
          "html_url": "https://github.com/gorkemgedik/Foldway/releases/tag/v1.2.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "Foldway-Setup-1.2.0-x64.exe",
              "browser_download_url": "https://downloads.example.invalid/Foldway-Setup-1.2.0-x64.exe",
              "size": 131072
            }
          ]
        }
        """;

        var apiHits = 0;
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("/releases/latest", StringComparison.Ordinal))
            {
                apiHits++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            var content = new ByteArrayContent(fakePayload);
            content.Headers.ContentLength = fakePayload.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var clock = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        using var http = new HttpClient(handler);
        var service = new AppUpdateService(settings, store, http, () => clock);

        // 1. Initial check hits API and finds v1.2.0
        var first = await service.CheckForUpdateAsync(force: false);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, first.Status);
        Assert.False(first.FromCache);
        Assert.Equal(1, apiHits);
        Assert.NotNull(first.Update);
        Assert.Equal("1.2.0", first.Update.Version);

        // 2. Non-forced check 2 hours later respects 24h cooldown (0 additional HTTP hits)
        clock = clock.AddHours(2);
        var second = await service.CheckForUpdateAsync(force: false);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, second.Status);
        Assert.True(second.FromCache);
        Assert.Equal(1, apiHits);

        // 3. Dismissing hides non-forced check, but manual force check still detects update
        service.DismissVersion("1.2.0");
        var dismissed = await service.CheckForUpdateAsync(force: false);
        Assert.Equal(UpdateCheckStatus.SkippedCooldown, dismissed.Status);
        Assert.Equal(1, apiHits);

        var forced = await service.CheckForUpdateAsync(force: true);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, forced.Status);
        Assert.Equal(2, apiHits);

        // 4. Download installer to temp folder with progress reporting
        var reportedPercents = new List<double>();
        var progress = new SyncProgress<UpdateDownloadProgress>(p => reportedPercents.Add(p.Percent));
        var downloadDir = Path.Combine(_tempDir, "downloads");
        var downloadedPath = await service.DownloadInstallerAsync(first.Update, progress, downloadDir);

        Assert.True(File.Exists(downloadedPath));
        Assert.Equal("Foldway-Setup-1.2.0-x64.exe", Path.GetFileName(downloadedPath));
        Assert.Equal(fakePayload, await File.ReadAllBytesAsync(downloadedPath));
        Assert.Contains(100.0, reportedPercents);
        Assert.Empty(Directory.GetFiles(downloadDir, "*.part"));

        // 5. After 24h cooldown expires, non-forced check hits API again
        clock = clock.AddHours(25);
        settings.DismissedUpdateVersion = null;
        var refreshed = await service.CheckForUpdateAsync(force: false);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, refreshed.Status);
        Assert.False(refreshed.FromCache);
        Assert.Equal(3, apiHits);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
