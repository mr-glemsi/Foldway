using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Foldway.Core.Engines.Image;
using Foldway.Core.Engines.Pdf;
using Foldway.Core.Models;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class PdfConverterEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayPdfTests", Guid.NewGuid().ToString("N"));

    public PdfConverterEngineTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CanConvert_Always_Allows_Native_Images_And_Gates_Pdf_On_Qpdf()
    {
        var withoutQpdf = new PdfConverterEngine(() => null);
        Assert.True(withoutQpdf.IsAvailable());
        Assert.False(withoutQpdf.IsQpdfAvailable);
        Assert.True(withoutQpdf.CanConvert("png", "pdf"));
        Assert.True(withoutQpdf.CanConvert("jpg", "pdf"));
        Assert.True(withoutQpdf.CanConvert("bmp", "pdf"));
        Assert.False(withoutQpdf.CanConvert("pdf", "pdf"));
        Assert.False(withoutQpdf.CanConvert("webp", "pdf"));
        Assert.False(withoutQpdf.CanConvert("png", "jpg"));
        Assert.True(withoutQpdf.SupportsFormatPair("pdf", "png"));
        Assert.True(withoutQpdf.SupportsFormatPair("pdf", "jpg"));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(withoutQpdf.CanConvert("pdf", "png"));
            Assert.True(withoutQpdf.CanConvert("pdf", "jpg"));
            Assert.Null(withoutQpdf.GetRequiredDownloadableEngineId("pdf", "png"));
        }

        var withQpdfAndVips = new PdfConverterEngine(() => "qpdf.exe", new LibvipsConverterEngine(() => "vips.exe"));
        Assert.True(withQpdfAndVips.IsQpdfAvailable);
        Assert.True(withQpdfAndVips.CanConvert("pdf", "pdf"));
        Assert.True(withQpdfAndVips.CanConvert("webp", "pdf"));
        Assert.True(withQpdfAndVips.CanConvert("svg", "pdf"));
        Assert.True(withQpdfAndVips.CanConvert("jxl", "pdf"));
        Assert.True(withQpdfAndVips.CanConvert("jp2", "pdf"));
        Assert.True(withQpdfAndVips.CanConvert("gif", "pdf"));
        Assert.True(withQpdfAndVips.CanConvert("heif", "pdf"));
    }

    [Fact]
    public void Qpdf_Argument_Builders_Produce_Valid_Cli_Invocations()
    {
        var compress = PdfConverterEngine.BuildCompressArguments("in.pdf", "out.pdf");
        Assert.Contains("--object-streams=generate", compress);
        Assert.Contains("--linearize", compress);

        var merge = PdfConverterEngine.BuildMergeArguments(["a.pdf", "b.pdf"], "merged.pdf");
        Assert.Equal(["--empty", "--pages", "a.pdf", "b.pdf", "--", "merged.pdf"], merge);

        var splitRange = PdfConverterEngine.BuildSplitRangeArguments("book.pdf", "1-3, 5", "part.pdf");
        Assert.Equal(["book.pdf", "--pages", ".", "1-3, 5", "--", "part.pdf"], splitRange);

        var splitAll = PdfConverterEngine.BuildSplitAllArguments("book.pdf", "page_%d.pdf");
        Assert.Equal(["--split-pages=1", "book.pdf", "page_%d.pdf"], splitAll);
    }

    [Fact]
    public async Task NativeImageToPdfWriter_Combines_Png_Jpeg_And_Bmp_Into_Valid_Pdf()
    {
        var pngPath = Path.Combine(_tempDir, "alpha.png");
        var jpgPath = Path.Combine(_tempDir, "photo.jpg");
        var bmpPath = Path.Combine(_tempDir, "bitmap.bmp");
        var outPdf = Path.Combine(_tempDir, "combined.pdf");

        File.WriteAllBytes(pngPath, CreateMinimalRgbaPng(4, 3));
        File.WriteAllBytes(jpgPath, CreateMinimalJpegHeaderOnly(12, 8));
        File.WriteAllBytes(bmpPath, CreateMinimal24BitBmp(2, 2));

        var engine = new PdfConverterEngine(() => null);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["pdfOperation"] = "combine-images",
            ["inputPaths"] = string.Join(Environment.NewLine, pngPath, jpgPath, bmpPath)
        };

        var result = await engine.ConvertAsync(
            new ConversionRequest(pngPath, outPdf, "png", "pdf", null, options),
            null,
            CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(outPdf));

        var pdfText = Encoding.ASCII.GetString(File.ReadAllBytes(outPdf));
        Assert.StartsWith("%PDF-1.4", pdfText);
        Assert.Contains("/Count 3", pdfText);
        Assert.Contains("/MediaBox [0 0 4 3]", pdfText);
        Assert.Contains("/MediaBox [0 0 12 8]", pdfText);
        Assert.Contains("/MediaBox [0 0 2 2]", pdfText);
        Assert.Contains("/Filter /FlateDecode", pdfText);
        Assert.Contains("/Filter /DCTDecode", pdfText);
        Assert.Contains("/SMask", pdfText);
        Assert.Contains("xref", pdfText);
        Assert.Contains("%%EOF", pdfText);
    }

    [Fact]
    public async Task PdfToImages_Renders_Single_And_MultiPage_Pdf_To_Png_And_Jpg_With_BuiltIn_Windows_Api()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // Build a 1-page PDF and a 3-page PDF using the built-in zero-dependency writer.
        var img1 = Path.Combine(_tempDir, "p1.bmp");
        var img2 = Path.Combine(_tempDir, "p2.bmp");
        var img3 = Path.Combine(_tempDir, "p3.bmp");
        File.WriteAllBytes(img1, CreateMinimal24BitBmp(64, 48));
        File.WriteAllBytes(img2, CreateMinimal24BitBmp(64, 48));
        File.WriteAllBytes(img3, CreateMinimal24BitBmp(64, 48));

        var singlePdf = Path.Combine(_tempDir, "single.pdf");
        var multiPdf = Path.Combine(_tempDir, "rapor.pdf");
        NativeImageToPdfWriter.WriteImagesToPdf([img1], singlePdf);
        NativeImageToPdfWriter.WriteImagesToPdf([img1, img2, img3], multiPdf);

        // Engine with NO qpdf and NO libvips -> proves built-in Windows.Data.Pdf works standalone!
        var engine = new PdfConverterEngine(() => null, libvipsEngine: null);

        // 1-page PDF -> PNG directly next to file
        var singlePng = Path.Combine(_tempDir, "single.png");
        var r1 = await engine.ConvertAsync(new ConversionRequest(singlePdf, singlePng, "pdf", "png"), null, CancellationToken.None);
        Assert.True(r1.Success, $"1-page PNG: {r1.ErrorMessage}");
        Assert.Equal(singlePng, r1.OutputPath);
        Assert.True(File.Exists(singlePng));
        var pngBytes = File.ReadAllBytes(singlePng);
        Assert.True(pngBytes.Length > 32);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], pngBytes[..4]);

        // 1-page PDF -> JPG directly next to file
        var singleJpg = Path.Combine(_tempDir, "single.jpg");
        var r2 = await engine.ConvertAsync(new ConversionRequest(singlePdf, singleJpg, "pdf", "jpg"), null, CancellationToken.None);
        Assert.True(r2.Success, $"1-page JPG: {r2.ErrorMessage}");
        Assert.Equal(singleJpg, r2.OutputPath);
        var jpgBytes = File.ReadAllBytes(singleJpg);
        Assert.True(jpgBytes.Length > 32);
        Assert.Equal([0xFF, 0xD8, 0xFF], jpgBytes[..3]);

        // 3-page PDF -> rapor_pages/rapor_sayfa-001..003.png
        var multiPngReq = Path.Combine(_tempDir, "rapor.png");
        var r3 = await engine.ConvertAsync(new ConversionRequest(multiPdf, multiPngReq, "pdf", "png"), null, CancellationToken.None);
        Assert.True(r3.Success, $"3-page PNG: {r3.ErrorMessage}");
        var pagesDir = Path.Combine(_tempDir, "rapor_pages");
        Assert.True(Directory.Exists(pagesDir));
        for (var p = 1; p <= 3; p++)
        {
            var pageFile = Path.Combine(pagesDir, $"rapor_sayfa-{p:D3}.png");
            Assert.True(File.Exists(pageFile), $"Missing {pageFile}");
            Assert.Equal([0x89, 0x50, 0x4E, 0x47], File.ReadAllBytes(pageFile)[..4]);
        }

        // 3-page PDF -> rapor_pages/rapor_sayfa-001..003.jpg with custom DPI
        var multiJpgReq = Path.Combine(_tempDir, "rapor.jpg");
        var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["dpi"] = "200" };
        var r4 = await engine.ConvertAsync(new ConversionRequest(multiPdf, multiJpgReq, "pdf", "jpg", null, opts), null, CancellationToken.None);
        Assert.True(r4.Success, $"3-page JPG: {r4.ErrorMessage}");
        for (var p = 1; p <= 3; p++)
        {
            var pageFile = Path.Combine(pagesDir, $"rapor_sayfa-{p:D3}.jpg");
            Assert.True(File.Exists(pageFile), $"Missing {pageFile}");
            Assert.Equal([0xFF, 0xD8, 0xFF], File.ReadAllBytes(pageFile)[..3]);
        }
    }

    private static byte[] CreateMinimalRgbaPng(int width, int height)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // 8-bit
        ihdr[9] = 6; // RGBA
        WritePngChunk(ms, "IHDR", ihdr);

        var rawScanlines = new byte[(width * 4 + 1) * height];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (width * 4 + 1);
            rawScanlines[rowStart] = 0; // filter None
            for (var x = 0; x < width; x++)
            {
                var p = rowStart + 1 + (x * 4);
                rawScanlines[p] = 200;     // R
                rawScanlines[p + 1] = 100; // G
                rawScanlines[p + 2] = 50;  // B
                rawScanlines[p + 3] = 128; // A
            }
        }

        using var idatMs = new MemoryStream();
        using (var zlib = new ZLibStream(idatMs, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(rawScanlines);

        WritePngChunk(ms, "IDAT", idatMs.ToArray());
        WritePngChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        s.Write(Encoding.ASCII.GetBytes(type));
        s.Write(data);
        s.Write([0, 0, 0, 0]); // Dummy CRC (not checked by PDF decoder)
    }

    private static byte[] CreateMinimalJpegHeaderOnly(int width, int height)
    {
        var bytes = new byte[15];
        bytes[0] = 0xFF; bytes[1] = 0xD8; // SOI
        bytes[2] = 0xFF; bytes[3] = 0xC0; // SOF0
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4, 2), 11); // Length
        bytes[6] = 8; // Precision
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(7, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(9, 2), (ushort)width);
        bytes[11] = 3; // RGB components
        bytes[12] = 0;
        bytes[13] = 0xFF; bytes[14] = 0xD9; // EOI
        return bytes;
    }

    private static byte[] CreateMinimal24BitBmp(int width, int height)
    {
        var stride = ((width * 3) + 3) & ~3;
        var pixelSize = stride * height;
        var bmp = new byte[54 + pixelSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2, 4), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10, 4), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22, 4), height);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28, 2), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(34, 4), pixelSize);
        return bmp;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
