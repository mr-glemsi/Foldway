using System.Buffers.Binary;
using System.Text;
using Foldway.Core.Engines.Image;
using Foldway.Core.Models;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class LibvipsConverterEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayVipsTests", Guid.NewGuid().ToString("N"));

    public LibvipsConverterEngineTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CanConvert_Supports_Image_Matrix_And_Svg_Input_Only()
    {
        var engine = new LibvipsConverterEngine(() => "vips.exe");

        string[] inputs = ["png", "jpg", "jpeg", "webp", "avif", "heic", "heif", "gif", "jxl", "jp2", "ico", "bmp", "svg", "tiff", "tif"];
        string[] outputs = ["png", "jpg", "jpeg", "webp", "avif", "gif", "jxl", "jp2", "ico", "bmp", "tiff", "tif"];

        foreach (var src in inputs)
        {
            foreach (var dst in outputs)
                Assert.True(engine.CanConvert(src, dst), $"Expected {src} -> {dst} to be supported.");

            Assert.False(engine.CanConvert(src, "svg"));
            Assert.False(engine.CanConvert(src, "heic"));
            Assert.False(engine.CanConvert(src, "heif"));
        }
    }

    [Fact]
    public void BuildVipsArguments_Builds_Copy_Resize_And_Webp_Optimize_Options()
    {
        var copyArgs = LibvipsConverterEngine.BuildVipsArguments("in.png", "out.webp", "webp", 100, 80, strip: true);
        Assert.Equal(["copy", "in.png", "out.webp[Q=80,strip]"], copyArgs);

        var jxlArgs = LibvipsConverterEngine.BuildVipsArguments("in.png", "out.jxl", "jxl", 100, 85, strip: true);
        Assert.Equal(["copy", "in.png", "out.jxl[Q=85,strip]"], jxlArgs);

        var gifArgs = LibvipsConverterEngine.BuildVipsArguments("in.png", "out.gif", "gif", 100, 85, strip: true);
        Assert.Equal(["copy", "in.png", "out.gif"], gifArgs);

        var resizeArgs = LibvipsConverterEngine.BuildVipsArguments("in.png", "out.avif", "avif", 50, 75, strip: false);
        Assert.Equal(["resize", "in.png", "out.avif[Q=75,compression=av1]", "0.5"], resizeArgs);

        var jpgArgs = LibvipsConverterEngine.BuildVipsArguments("in.webp", "out.jpg", "jpg", 125, 92, strip: true);
        Assert.Equal(["resize", "in.webp", "out.jpg[Q=92,strip]", "1.25"], jpgArgs);
    }

    [Fact]
    public void ImageContainerWriters_Writes_Valid_Ico_And_Bmp_Headers()
    {
        // Minimal 16x24 PNG header bytes (signature + IHDR)
        var fakePng = new byte[32];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(fakePng, 0);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(fakePng, 12);
        BinaryPrimitives.WriteInt32BigEndian(fakePng.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt32BigEndian(fakePng.AsSpan(20, 4), 24);

        var icoPath = Path.Combine(_tempDir, "icon.ico");
        ImageContainerWriters.WritePngAsIco(fakePng, icoPath);

        var icoBytes = File.ReadAllBytes(icoPath);
        Assert.Equal(22 + fakePng.Length, icoBytes.Length);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(2, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2)));
        Assert.Equal(16, icoBytes[6]);
        Assert.Equal(24, icoBytes[7]);

        // 2x2 P6 PPM -> 24-bit BMP
        var ppmPath = Path.Combine(_tempDir, "sample.ppm");
        using (var fs = new FileStream(ppmPath, FileMode.Create, FileAccess.Write))
        {
            var header = Encoding.ASCII.GetBytes("P6\n2 2\n255\n");
            fs.Write(header);
            // 4 RGB pixels
            fs.Write([255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255]);
        }

        var bmpPath = Path.Combine(_tempDir, "sample.bmp");
        ImageContainerWriters.ConvertPpmToBmp(ppmPath, bmpPath);

        var bmpBytes = File.ReadAllBytes(bmpPath);
        Assert.Equal((byte)'B', bmpBytes[0]);
        Assert.Equal((byte)'M', bmpBytes[1]);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bmpBytes.AsSpan(18, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bmpBytes.AsSpan(22, 4)));
        Assert.Equal(54 + (8 * 2), bmpBytes.Length); // 2*3=6 bytes padded to 8 per row * 2 rows

        var extractedDir = Path.Combine(_tempDir, "ico_extract");
        Directory.CreateDirectory(extractedDir);
        Assert.True(ImageContainerWriters.TryExtractLargestIcoLayer(icoPath, extractedDir, out var extractedPath));
        Assert.NotNull(extractedPath);
        Assert.EndsWith(".png", extractedPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fakePng, File.ReadAllBytes(extractedPath));
    }

    [Fact]
    public async Task Real_Libvips_Converts_Png_To_Gif_Jxl_Jp2_And_Back_When_Available()
    {
        var vipsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Foldway",
            "engines",
            "libvips",
            "vips.exe");
        if (!File.Exists(vipsPath))
            return;

        var srcPng = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tests", "fixtures", "sample.png");
        srcPng = Path.GetFullPath(srcPng);
        if (!File.Exists(srcPng))
            return;

        var engine = new LibvipsConverterEngine(() => vipsPath);
        foreach (var ext in new[] { "gif", "jxl", "jp2" })
        {
            var converted = Path.Combine(_tempDir, $"out.{ext}");
            var r1 = await engine.ConvertAsync(new ConversionRequest(srcPng, converted, "png", ext), null, CancellationToken.None);
            Assert.True(r1.Success, $"{ext}: {r1.ErrorMessage}");
            Assert.True(new FileInfo(converted).Length > 0);

            var backPng = Path.Combine(_tempDir, $"back_{ext}.png");
            var r2 = await engine.ConvertAsync(new ConversionRequest(converted, backPng, ext, "png"), null, CancellationToken.None);
            Assert.True(r2.Success, $"{ext}->png: {r2.ErrorMessage}");
            Assert.True(new FileInfo(backPng).Length > 0);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
