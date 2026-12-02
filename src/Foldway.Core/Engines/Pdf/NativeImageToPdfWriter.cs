using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Foldway.Core.Engines.Pdf;

public static class NativeImageToPdfWriter
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private sealed record PdfImagePayload(
        int Width,
        int Height,
        string ColorSpace,
        int BitsPerComponent,
        string Filter,
        byte[] Data,
        byte[]? SoftMaskFlateData);

    public static void WriteImagesToPdf(IReadOnlyList<string> imagePaths, string outputPdfPath)
    {
        ArgumentNullException.ThrowIfNull(imagePaths);
        if (imagePaths.Count == 0)
            throw new ArgumentException("At least one image path is required.", nameof(imagePaths));

        var images = new List<PdfImagePayload>(imagePaths.Count);
        foreach (var path in imagePaths)
            images.Add(LoadImagePayload(path));

        var outDir = Path.GetDirectoryName(outputPdfPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var tempPath = outputPdfPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                WritePdfDocument(fs, images);
            }

            File.Move(tempPath, outputPdfPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Ignore temp cleanup error.
            }
        }
    }

    private static void WritePdfDocument(Stream stream, IReadOnlyList<PdfImagePayload> images)
    {
        WriteAscii(stream, "%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");

        // Pre-allocate object IDs: 1 = Catalog, 2 = Pages, then per image: [SMask?], Image, Content, Page
        var nextId = 3;
        var pageObjIds = new List<int>(images.Count);
        var entries = new List<(int PageId, int ContentId, int ImageId, int? SMaskId, PdfImagePayload Img)>(images.Count);

        foreach (var img in images)
        {
            int? smaskId = img.SoftMaskFlateData is not null ? nextId++ : null;
            var imgId = nextId++;
            var contentId = nextId++;
            var pageId = nextId++;
            pageObjIds.Add(pageId);
            entries.Add((pageId, contentId, imgId, smaskId, img));
        }

        var offsets = new long[nextId]; // 1-based object indices

        // 1: Catalog
        offsets[1] = stream.Position;
        WriteAscii(stream, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        // 2: Pages
        offsets[2] = stream.Position;
        var kids = string.Join(" ", pageObjIds.Select(id => $"{id} 0 R"));
        WriteAscii(stream, $"2 0 obj\n<< /Type /Pages /Kids [{kids}] /Count {pageObjIds.Count} >>\nendobj\n");

        for (var i = 0; i < entries.Count; i++)
        {
            var (pageId, contentId, imgId, smaskId, img) = entries[i];
            var imgName = $"/Im{i}";

            if (smaskId.HasValue && img.SoftMaskFlateData is not null)
            {
                offsets[smaskId.Value] = stream.Position;
                var smaskDict =
                    $"<< /Type /XObject /Subtype /Image /Width {img.Width} /Height {img.Height} " +
                    $"/ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /Length {img.SoftMaskFlateData.Length} >>";
                WriteStreamObject(stream, smaskId.Value, smaskDict, img.SoftMaskFlateData);
            }

            offsets[imgId] = stream.Position;
            var smaskRef = smaskId.HasValue ? $" /SMask {smaskId.Value} 0 R" : string.Empty;
            var imgDict =
                $"<< /Type /XObject /Subtype /Image /Width {img.Width} /Height {img.Height} " +
                $"/ColorSpace {img.ColorSpace} /BitsPerComponent {img.BitsPerComponent} /Filter {img.Filter}{smaskRef} /Length {img.Data.Length} >>";
            WriteStreamObject(stream, imgId, imgDict, img.Data);

            var contentCommand = string.Create(
                CultureInfo.InvariantCulture,
                $"q {img.Width} 0 0 {img.Height} 0 0 cm {imgName} Do Q\n");
            var contentBytes = Encoding.ASCII.GetBytes(contentCommand);

            offsets[contentId] = stream.Position;
            WriteStreamObject(stream, contentId, $"<< /Length {contentBytes.Length} >>", contentBytes);

            offsets[pageId] = stream.Position;
            var pageObj =
                $"{pageId} 0 obj\n" +
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {img.Width} {img.Height}] " +
                $"/Resources << /XObject << {imgName} {imgId} 0 R >> >> /Contents {contentId} 0 R >>\n" +
                "endobj\n";
            WriteAscii(stream, pageObj);
        }

        var xrefOffset = stream.Position;
        WriteAscii(stream, $"xref\n0 {nextId}\n");
        WriteAscii(stream, "0000000000 65535 f \n");
        for (var id = 1; id < nextId; id++)
            WriteAscii(stream, $"{offsets[id]:D10} 00000 n \n");

        WriteAscii(stream, $"trailer\n<< /Size {nextId} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
    }

    private static void WriteStreamObject(Stream stream, int objectId, string dictionary, byte[] payload)
    {
        WriteAscii(stream, $"{objectId} 0 obj\n{dictionary}\nstream\n");
        stream.Write(payload);
        WriteAscii(stream, "\nendstream\nendobj\n");
    }

    private static void WriteAscii(Stream stream, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes);
    }

    private static PdfImagePayload LoadImagePayload(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            return DecodeJpegMetadata(bytes);

        if (bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(PngSignature))
            return DecodePng(bytes);

        if (bytes.Length >= 54 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            return DecodeBmp(bytes);

        throw new InvalidDataException($"Unsupported image format for native PDF writer: {Path.GetFileName(path)}");
    }

    private static PdfImagePayload DecodeJpegMetadata(byte[] jpegBytes)
    {
        var pos = 2;
        while (pos + 1 < jpegBytes.Length)
        {
            if (jpegBytes[pos] != 0xFF)
            {
                pos++;
                continue;
            }

            while (pos < jpegBytes.Length && jpegBytes[pos] == 0xFF)
                pos++;

            if (pos >= jpegBytes.Length)
                break;

            var marker = jpegBytes[pos++];
            if (marker is 0x00 or 0x01 or (>= 0xD0 and <= 0xD9))
                continue;

            if (pos + 2 > jpegBytes.Length)
                break;

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(jpegBytes.AsSpan(pos, 2));
            if (segmentLength < 2 || pos + segmentLength > jpegBytes.Length)
                break;

            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3)
            {
                if (segmentLength < 8)
                    throw new InvalidDataException("Invalid JPEG SOF segment.");

                var bpc = jpegBytes[pos + 2];
                var height = BinaryPrimitives.ReadUInt16BigEndian(jpegBytes.AsSpan(pos + 3, 2));
                var width = BinaryPrimitives.ReadUInt16BigEndian(jpegBytes.AsSpan(pos + 5, 2));
                var components = jpegBytes[pos + 7];

                var colorSpace = components switch
                {
                    1 => "/DeviceGray",
                    3 => "/DeviceRGB",
                    4 => "/DeviceCMYK",
                    _ => throw new InvalidDataException($"Unsupported JPEG component count: {components}")
                };

                return new PdfImagePayload(width, height, colorSpace, bpc, "/DCTDecode", jpegBytes, null);
            }

            pos += segmentLength;
        }

        throw new InvalidDataException("Could not locate SOF dimensions in JPEG image.");
    }

    private static PdfImagePayload DecodePng(byte[] pngBytes)
    {
        var width = 0;
        var height = 0;
        byte bitDepth = 0;
        byte colorType = 0;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var idatStream = new MemoryStream();

        var pos = 8;
        while (pos + 8 <= pngBytes.Length)
        {
            var chunkLen = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(pos, 4));
            var chunkType = Encoding.ASCII.GetString(pngBytes, pos + 4, 4);
            pos += 8;

            if (chunkLen < 0 || pos + chunkLen + 4 > pngBytes.Length)
                throw new InvalidDataException("Corrupted PNG chunk.");

            var data = pngBytes.AsSpan(pos, chunkLen);
            switch (chunkType)
            {
                case "IHDR":
                    if (chunkLen < 13)
                        throw new InvalidDataException("Invalid PNG IHDR chunk.");
                    width = BinaryPrimitives.ReadInt32BigEndian(data[0..4]);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..8]);
                    bitDepth = data[8];
                    colorType = data[9];
                    if (data[12] != 0)
                        throw new NotSupportedException("Interlaced PNGs are not supported by the native PDF writer.");
                    if (bitDepth != 8)
                        throw new NotSupportedException($"PNG bit depth {bitDepth} is not supported (expected 8-bit).");
                    break;

                case "PLTE":
                    palette = data.ToArray();
                    break;

                case "tRNS":
                    transparency = data.ToArray();
                    break;

                case "IDAT":
                    idatStream.Write(data);
                    break;

                case "IEND":
                    pos = pngBytes.Length;
                    continue;
            }

            pos += chunkLen + 4; // Skip CRC
        }

        if (width <= 0 || height <= 0 || idatStream.Length == 0)
            throw new InvalidDataException("Missing PNG image data.");

        var samplesPerPixel = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new NotSupportedException($"Unsupported PNG color type {colorType}.")
        };

        var stride = width * samplesPerPixel;
        var expectedRawLen = (stride + 1) * height;
        var raw = new byte[expectedRawLen];

        idatStream.Position = 0;
        using (var zlib = new ZLibStream(idatStream, CompressionMode.Decompress))
        {
            ReadExactlyCompat(zlib, raw);
        }

        var unfiltered = UnfilterPngScanlines(raw, width, height, samplesPerPixel);

        byte[] colorPixels;
        byte[]? alphaPixels = null;
        string colorSpace;

        switch (colorType)
        {
            case 0:
                colorSpace = "/DeviceGray";
                colorPixels = unfiltered;
                break;

            case 2:
                colorSpace = "/DeviceRGB";
                colorPixels = unfiltered;
                break;

            case 3:
                if (palette is null)
                    throw new InvalidDataException("Indexed PNG is missing PLTE chunk.");
                colorSpace = "/DeviceRGB";
                colorPixels = new byte[width * height * 3];
                if (transparency is not null)
                    alphaPixels = new byte[width * height];

                for (var i = 0; i < width * height; i++)
                {
                    var idx = unfiltered[i];
                    var p = idx * 3;
                    if (p + 2 < palette.Length)
                    {
                        colorPixels[i * 3] = palette[p];
                        colorPixels[(i * 3) + 1] = palette[p + 1];
                        colorPixels[(i * 3) + 2] = palette[p + 2];
                    }

                    if (alphaPixels is not null)
                        alphaPixels[i] = idx < transparency!.Length ? transparency[idx] : (byte)255;
                }
                break;

            case 4:
                colorSpace = "/DeviceGray";
                colorPixels = new byte[width * height];
                alphaPixels = new byte[width * height];
                for (var i = 0; i < width * height; i++)
                {
                    colorPixels[i] = unfiltered[i * 2];
                    alphaPixels[i] = unfiltered[(i * 2) + 1];
                }
                break;

            case 6:
                colorSpace = "/DeviceRGB";
                colorPixels = new byte[width * height * 3];
                alphaPixels = new byte[width * height];
                for (var i = 0; i < width * height; i++)
                {
                    colorPixels[i * 3] = unfiltered[i * 4];
                    colorPixels[(i * 3) + 1] = unfiltered[(i * 4) + 1];
                    colorPixels[(i * 3) + 2] = unfiltered[(i * 4) + 2];
                    alphaPixels[i] = unfiltered[(i * 4) + 3];
                }
                break;

            default:
                throw new NotSupportedException($"Unsupported PNG color type {colorType}.");
        }

        var compressedColor = CompressZlib(colorPixels);
        var compressedAlpha = alphaPixels is not null ? CompressZlib(alphaPixels) : null;
        return new PdfImagePayload(width, height, colorSpace, 8, "/FlateDecode", compressedColor, compressedAlpha);
    }

    private static PdfImagePayload DecodeBmp(byte[] bmpBytes)
    {
        var pixelOffset = BinaryPrimitives.ReadInt32LittleEndian(bmpBytes.AsSpan(10, 4));
        var dibSize = BinaryPrimitives.ReadInt32LittleEndian(bmpBytes.AsSpan(14, 4));
        if (dibSize < 40)
            throw new NotSupportedException("Unsupported BMP DIB header.");

        var width = BinaryPrimitives.ReadInt32LittleEndian(bmpBytes.AsSpan(18, 4));
        var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(bmpBytes.AsSpan(22, 4));
        var topDown = rawHeight < 0;
        var height = Math.Abs(rawHeight);
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(bmpBytes.AsSpan(28, 2));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes.AsSpan(30, 4));

        if (width <= 0 || height <= 0 || compression != 0 || bpp is not (24 or 32))
            throw new NotSupportedException($"Unsupported BMP format (bpp={bpp}, compression={compression}).");

        var bytesPerPixel = bpp / 8;
        var srcStride = ((width * bytesPerPixel) + 3) & ~3;
        if (pixelOffset + (srcStride * height) > bmpBytes.Length)
            throw new InvalidDataException("Truncated BMP pixel payload.");

        var rgb = new byte[width * height * 3];
        byte[]? alpha = bpp == 32 ? new byte[width * height] : null;
        var hasTransparency = false;

        for (var y = 0; y < height; y++)
        {
            var srcRow = topDown ? y : (height - 1 - y);
            var srcRowOffset = pixelOffset + (srcRow * srcStride);
            var dstRowOffset = y * width * 3;

            for (var x = 0; x < width; x++)
            {
                var s = srcRowOffset + (x * bytesPerPixel);
                var d = dstRowOffset + (x * 3);
                rgb[d] = bmpBytes[s + 2];     // R
                rgb[d + 1] = bmpBytes[s + 1]; // G
                rgb[d + 2] = bmpBytes[s];     // B

                if (alpha is not null)
                {
                    var a = bmpBytes[s + 3];
                    alpha[(y * width) + x] = a;
                    if (a != 255)
                        hasTransparency = true;
                }
            }
        }

        var compressedRgb = CompressZlib(rgb);
        var compressedAlpha = hasTransparency && alpha is not null ? CompressZlib(alpha) : null;
        return new PdfImagePayload(width, height, "/DeviceRGB", 8, "/FlateDecode", compressedRgb, compressedAlpha);
    }

    private static byte[] UnfilterPngScanlines(byte[] raw, int width, int height, int bpp)
    {
        var stride = width * bpp;
        var output = new byte[stride * height];

        for (var y = 0; y < height; y++)
        {
            var srcRowStart = y * (stride + 1);
            var filter = raw[srcRowStart];
            var dstRowStart = y * stride;

            for (var x = 0; x < stride; x++)
            {
                var val = raw[srcRowStart + 1 + x];
                var left = x >= bpp ? output[dstRowStart + x - bpp] : (byte)0;
                var up = y > 0 ? output[dstRowStart - stride + x] : (byte)0;
                var upLeft = (x >= bpp && y > 0) ? output[dstRowStart - stride + x - bpp] : (byte)0;

                byte recon = filter switch
                {
                    0 => val,
                    1 => unchecked((byte)(val + left)),
                    2 => unchecked((byte)(val + up)),
                    3 => unchecked((byte)(val + ((left + up) >> 1))),
                    4 => unchecked((byte)(val + PaethPredictor(left, up, upLeft))),
                    _ => throw new InvalidDataException($"Invalid PNG scanline filter type {filter}.")
                };

                output[dstRowStart + x] = recon;
            }
        }

        return output;
    }

    private static byte PaethPredictor(byte a, byte b, byte c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static byte[] CompressZlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return ms.ToArray();
    }

    private static void ReadExactlyCompat(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of compressed PNG stream.");
            total += read;
        }
    }
}
