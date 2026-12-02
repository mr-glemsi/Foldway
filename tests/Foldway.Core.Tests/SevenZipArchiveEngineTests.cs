using System.IO.Compression;
using Foldway.Core.Engines.Archive;
using Foldway.Core.Models;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class SevenZipArchiveEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "Foldway7zTests", Guid.NewGuid().ToString("N"));
    private readonly SevenZipArchiveEngine _engine = new();

    public SevenZipArchiveEngineTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Zip_To_7z_To_Tar_To_Gz_And_Back_To_Zip_Preserves_Files()
    {
        if (!_engine.IsAvailable())
            return;

        var sourceDir = Path.Combine(_tempDir, "src");
        Directory.CreateDirectory(sourceDir);
        var expectedText = "Foldway Phase 1 archive roundtrip payload!";
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "hello.txt"), expectedText);

        var zipPath = Path.Combine(_tempDir, "input.zip");
        ZipFile.CreateFromDirectory(sourceDir, zipPath);

        var sevenZPath = Path.Combine(_tempDir, "out.7z");
        var r7z = await _engine.ConvertAsync(
            new ConversionRequest(zipPath, sevenZPath, "zip", "7z"),
            null,
            CancellationToken.None);
        Assert.True(r7z.Success, r7z.ErrorMessage);
        Assert.True(File.Exists(sevenZPath));

        var tarPath = Path.Combine(_tempDir, "out.tar");
        var rTar = await _engine.ConvertAsync(
            new ConversionRequest(sevenZPath, tarPath, "7z", "tar"),
            null,
            CancellationToken.None);
        Assert.True(rTar.Success, rTar.ErrorMessage);
        Assert.True(File.Exists(tarPath));

        var gzPath = Path.Combine(_tempDir, "out.gz");
        var rGz = await _engine.ConvertAsync(
            new ConversionRequest(tarPath, gzPath, "tar", "gz"),
            null,
            CancellationToken.None);
        Assert.True(rGz.Success, rGz.ErrorMessage);
        Assert.True(File.Exists(gzPath));

        var finalZipPath = Path.Combine(_tempDir, "final.zip");
        var rFinal = await _engine.ConvertAsync(
            new ConversionRequest(sevenZPath, finalZipPath, "7z", "zip"),
            null,
            CancellationToken.None);
        Assert.True(rFinal.Success, rFinal.ErrorMessage);

        var extractCheck = Path.Combine(_tempDir, "verify");
        ZipFile.ExtractToDirectory(finalZipPath, extractCheck);
        var actual = await File.ReadAllTextAsync(Path.Combine(extractCheck, "hello.txt"));
        Assert.Equal(expectedText, actual);
    }

    [Fact]
    public async Task Zip_To_Bz2_Xz_Wim_And_Tgz_Unwrap_Preserve_Files()
    {
        if (!_engine.IsAvailable())
            return;

        Assert.True(_engine.CanConvert("tgz", "zip"));
        Assert.True(_engine.CanConvert("cab", "7z"));
        Assert.True(_engine.CanConvert("zip", "xz"));
        Assert.True(_engine.CanConvert("zip", "bz2"));
        Assert.True(_engine.CanConvert("zip", "wim"));

        var sourceDir = Path.Combine(_tempDir, "src2");
        Directory.CreateDirectory(sourceDir);
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "a.txt"), "alpha");
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "b.txt"), "beta");

        var zipPath = Path.Combine(_tempDir, "multi.zip");
        ZipFile.CreateFromDirectory(sourceDir, zipPath);

        foreach (var ext in new[] { "bz2", "xz", "wim" })
        {
            var packed = Path.Combine(_tempDir, $"out.{ext}");
            var res = await _engine.ConvertAsync(new ConversionRequest(zipPath, packed, "zip", ext), null, CancellationToken.None);
            Assert.True(res.Success, $"{ext}: {res.ErrorMessage}");
            Assert.True(File.Exists(packed));

            var roundtripZip = Path.Combine(_tempDir, $"back_{ext}.zip");
            var rBack = await _engine.ConvertAsync(new ConversionRequest(packed, roundtripZip, ext, "zip"), null, CancellationToken.None);
            Assert.True(rBack.Success, $"{ext}->zip: {rBack.ErrorMessage}");

            var checkDir = Path.Combine(_tempDir, $"check_{ext}");
            ZipFile.ExtractToDirectory(roundtripZip, checkDir);
            Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(checkDir, "a.txt")));
            Assert.Equal("beta", await File.ReadAllTextAsync(Path.Combine(checkDir, "b.txt")));
        }

        // Verify .tgz (named copy of multi.tar.gz) unwraps inner .tar so zip contains actual files.
        var tarGzPath = Path.Combine(_tempDir, "sample.gz");
        var rGz = await _engine.ConvertAsync(new ConversionRequest(zipPath, tarGzPath, "zip", "gz"), null, CancellationToken.None);
        Assert.True(rGz.Success, rGz.ErrorMessage);
        var tgzPath = Path.Combine(_tempDir, "sample.tgz");
        File.Copy(tarGzPath, tgzPath, overwrite: true);

        var tgzZip = Path.Combine(_tempDir, "from_tgz.zip");
        var rTgz = await _engine.ConvertAsync(new ConversionRequest(tgzPath, tgzZip, "tgz", "zip"), null, CancellationToken.None);
        Assert.True(rTgz.Success, rTgz.ErrorMessage);

        var tgzCheck = Path.Combine(_tempDir, "check_tgz");
        ZipFile.ExtractToDirectory(tgzZip, tgzCheck);
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(tgzCheck, "a.txt")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
