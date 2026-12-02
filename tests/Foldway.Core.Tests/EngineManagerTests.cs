using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Foldway.Core.Engines;
using Foldway.Core.Models;
using Foldway.Core.Settings;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class EngineManagerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayEngineMgrTests", Guid.NewGuid().ToString("N"));

    public EngineManagerTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Bundled_Manifest_Deserializes_With_Valid_Entries()
    {
        var settings = new AppSettings { ManifestUrl = string.Empty };
        var store = new SettingsStore(Path.Combine(_tempDir, "settings.json"));
        var manager = new EngineManager(settings, store, enginesRootDir: Path.Combine(_tempDir, "engines"));

        var manifest = await manager.LoadManifestAsync(preferRemote: false);

        Assert.Equal(4, manifest.Engines.Count);
        foreach (var id in new[] { "ffmpeg", "libvips", "pandoc", "qpdf" })
        {
            var entry = manager.GetManifestEntry(id);
            Assert.NotNull(entry);
            Assert.Equal(64, entry.Sha256.Length);
            Assert.StartsWith("https://", entry.DownloadUrl);
        }
    }

    [Fact]
    public async Task InstallOrUpdateAsync_Verifies_Sha256_Extracts_And_Detects_Updates()
    {
        var zipBytes = CreateZipArchive(
        [
            ("ffmpeg-9.1/bin/ffmpeg.exe", "fake-ffmpeg-binary-v1"u8.ToArray()),
            ("ffmpeg-9.1/bin/ffprobe.exe", "fake-ffprobe-binary-v1"u8.ToArray())
        ]);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        }));

        var settingsPath = Path.Combine(_tempDir, "settings.json");
        var settings = new AppSettings { ManifestUrl = "https://example.invalid/engines.json" };
        var store = new SettingsStore(settingsPath);
        var enginesRoot = Path.Combine(_tempDir, "engines");
        var manager = new EngineManager(settings, store, http, enginesRoot);

        var entry = new EngineManifestEntry
        {
            Id = "ffmpeg",
            DisplayName = "FFmpeg",
            Version = "9.1",
            DownloadUrl = "https://example.invalid/ffmpeg.zip",
            Sha256 = sha256,
            ArchiveType = "zip",
            SizeBytes = zipBytes.Length,
            PrimaryExecutable = "ffmpeg.exe",
            ExtractMode = "executables",
            ExtractFiles = ["ffmpeg.exe", "ffprobe.exe"]
        };

        var result = await manager.InstallOrUpdateAsync(entry);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.ExecutablePath);
        Assert.True(File.Exists(result.ExecutablePath));
        Assert.True(File.Exists(Path.Combine(enginesRoot, "ffmpeg", "ffprobe.exe")));
        Assert.True(manager.IsManagedInstall("ffmpeg"));

        var meta = manager.GetInstalledMetadata("ffmpeg");
        Assert.NotNull(meta);
        Assert.Equal("9.1", meta.Version);
        Assert.Equal(sha256, meta.Sha256);

        // Simulate newer manifest entry -> update detected
        manager.CurrentManifest.Engines.Add(new EngineManifestEntry
        {
            Id = "ffmpeg",
            Version = "9.2",
            Sha256 = sha256
        });
        Assert.True(manager.HasUpdateAvailable("ffmpeg"));

        // Manual path overrides managed executable
        var customExe = Path.Combine(_tempDir, "custom_ffmpeg.exe");
        await File.WriteAllTextAsync(customExe, "custom");
        manager.SetManualPath("ffmpeg", customExe);
        Assert.Equal(customExe, manager.ResolveExecutable("ffmpeg", "ffmpeg.exe"));

        // Reset manual path and uninstall managed install
        manager.SetManualPath("ffmpeg", null);
        Assert.Equal(result.ExecutablePath, manager.ResolveExecutable("ffmpeg", "ffmpeg.exe"));
        Assert.True(manager.Uninstall("ffmpeg"));
        Assert.False(Directory.Exists(Path.Combine(enginesRoot, "ffmpeg")));
    }

    [Fact]
    public async Task InstallOrUpdateAsync_Extracts_BinTree_Preserving_Subdirectories()
    {
        var zipBytes = CreateZipArchive(
        [
            ("vips-dev-8.19/bin/vips.exe", "fake-vips"u8.ToArray()),
            ("vips-dev-8.19/bin/libvips-42.dll", "fake-dll"u8.ToArray()),
            ("vips-dev-8.19/bin/vips-modules-8.19/vips-heif.dll", "fake-heif"u8.ToArray())
        ]);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        }));

        var settings = new AppSettings();
        var store = new SettingsStore(Path.Combine(_tempDir, "settings.json"));
        var enginesRoot = Path.Combine(_tempDir, "engines");
        var manager = new EngineManager(settings, store, http, enginesRoot);

        var entry = new EngineManifestEntry
        {
            Id = "libvips",
            Version = "8.19.0",
            DownloadUrl = "https://example.invalid/vips.zip",
            Sha256 = sha256,
            ArchiveType = "zip",
            PrimaryExecutable = "vips.exe",
            ExtractMode = "bin_tree",
            ExtractFiles = ["vips.exe"]
        };

        var result = await manager.InstallOrUpdateAsync(entry);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(enginesRoot, "libvips", "vips.exe")));
        Assert.True(File.Exists(Path.Combine(enginesRoot, "libvips", "libvips-42.dll")));
        Assert.True(File.Exists(Path.Combine(enginesRoot, "libvips", "vips-modules-8.19", "vips-heif.dll")));
    }

    [Fact]
    public async Task InstallOrUpdateAsync_Rejects_Corrupted_Sha256_And_Missing_Hash()
    {
        var zipBytes = CreateZipArchive([("ffmpeg.exe", "payload"u8.ToArray())]);
        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        }));

        var settings = new AppSettings();
        var store = new SettingsStore(Path.Combine(_tempDir, "settings.json"));
        var enginesRoot = Path.Combine(_tempDir, "engines");
        var manager = new EngineManager(settings, store, http, enginesRoot);

        var badHashEntry = new EngineManifestEntry
        {
            Id = "ffmpeg",
            Version = "9.1",
            DownloadUrl = "https://example.invalid/ffmpeg.zip",
            Sha256 = new string('0', 64),
            ArchiveType = "zip",
            PrimaryExecutable = "ffmpeg.exe",
            ExtractMode = "executables",
            ExtractFiles = ["ffmpeg.exe"]
        };

        var mismatch = await manager.InstallOrUpdateAsync(badHashEntry);
        Assert.False(mismatch.Success);
        Assert.Contains("SHA256 mismatch", mismatch.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(enginesRoot, "ffmpeg")));

        var emptyHashEntry = new EngineManifestEntry
        {
            Id = "ffmpeg",
            Version = "9.1",
            DownloadUrl = "https://example.invalid/ffmpeg.zip",
            Sha256 = "",
            ArchiveType = "zip",
            PrimaryExecutable = "ffmpeg.exe"
        };

        var missingHash = await manager.InstallOrUpdateAsync(emptyHashEntry);
        Assert.False(missingHash.Success);
    }

    [Fact]
    public async Task InstallOrUpdateAsync_Rejects_ZipSlip_Path()
    {
        var zipBytes = CreateZipArchive([("bin/../../evil.dll", "evil"u8.ToArray()), ("bin/vips.exe", "vips"u8.ToArray())]);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        }));

        var settings = new AppSettings();
        var store = new SettingsStore(Path.Combine(_tempDir, "settings.json"));
        var enginesRoot = Path.Combine(_tempDir, "engines");
        var manager = new EngineManager(settings, store, http, enginesRoot);

        var entry = new EngineManifestEntry
        {
            Id = "libvips",
            Version = "8.19.0",
            DownloadUrl = "https://example.invalid/vips.zip",
            Sha256 = sha256,
            ArchiveType = "zip",
            PrimaryExecutable = "vips.exe",
            ExtractMode = "bin_tree"
        };

        var result = await manager.InstallOrUpdateAsync(entry);
        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(_tempDir, "evil.dll")));
    }

    private static byte[] CreateZipArchive((string Path, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var s = entry.Open();
                s.Write(content);
            }
        }

        return ms.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }
}
