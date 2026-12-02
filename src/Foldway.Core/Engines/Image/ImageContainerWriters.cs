using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Foldway.Core.Engines.Image;

public static class ImageContainerWriters
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static void WritePngAsIco(byte[] pngBytes, string outputIcoPath)
    {
        if (pngBytes.Length < 24 || !pngBytes.AsSpan(0, 8).SequenceEqual(PngSignature))
            throw new InvalidDataException("Expected valid PNG bytes to wrap into ICO.");

        var width = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4));
        if (width <= 0 || height <= 0 || width > 256 || height > 256)
            throw new InvalidDataException($"ICO dimensions must be 1..256 px (got {width}x{height}).");

        var outDir = Path.GetDirectoryName(outputIcoPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        Span<byte> header = stackalloc byte[22];
        BinaryPrimitives.WriteUInt16LittleEndian(header[0..2], 0);      // Reserved
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..4], 1);      // Type: ICO
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], 1);      // Image count: 1
        header[6] = width == 256 ? (byte)0 : (byte)width;               // Width
        header[7] = height == 256 ? (byte)0 : (byte)height;             // Height
        header[8] = 0;                                                  // Color palette
        header[9] = 0;                                                  // Reserved
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..12], 1);    // Color planes
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..14], 32);   // Bits per pixel
        BinaryPrimitives.WriteUInt32LittleEndian(header[14..18], (uint)pngBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[18..22], 22);   // Offset of image data

        using var fs = new FileStream(outputIcoPath, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(header);
        fs.Write(pngBytes);
    }

    public static bool TryExtractLargestIcoLayer(string icoPath, string tempDir, out string? extractedPath)
    {
        extractedPath = null;
        if (!File.Exists(icoPath))
            return false;

        var data = File.ReadAllBytes(icoPath);
        if (data.Length < 6)
            return false;

        var reserved = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0, 2));
        var type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2, 2));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2));
        if (reserved != 0 || type != 1 || count == 0 || data.Length < 6 + count * 16)
            return false;

        var bestScore = -1;
        var bestOffset = 0;
        var bestSize = 0;

        for (var i = 0; i < count; i++)
        {
            var entry = data.AsSpan(6 + i * 16, 16);
            var w = entry[0] == 0 ? 256 : entry[0];
            var h = entry[1] == 0 ? 256 : entry[1];
            var bpp = BinaryPrimitives.ReadUInt16LittleEndian(entry[6..8]);
            var bytesInRes = BinaryPrimitives.ReadInt32LittleEndian(entry[8..12]);
            var imageOffset = BinaryPrimitives.ReadInt32LittleEndian(entry[12..16]);

            if (bytesInRes <= 0 || imageOffset < 6 || imageOffset + bytesInRes > data.Length)
                continue;

            var score = (w * h * 64) + bpp;
            if (score > bestScore)
            {
                bestScore = score;
                bestOffset = imageOffset;
                bestSize = bytesInRes;
            }
        }

        if (bestScore < 0)
            return false;

        var payload = data.AsSpan(bestOffset, bestSize);
        if (payload.Length >= 8 && payload[..8].SequenceEqual(PngSignature))
        {
            var pngOut = Path.Combine(tempDir, "ico_input.png");
            File.WriteAllBytes(pngOut, payload);
            extractedPath = pngOut;
            return true;
        }

        if (payload.Length >= 40)
        {
            var biSize = BinaryPrimitives.ReadInt32LittleEndian(payload[0..4]);
            if (biSize >= 40 && biSize <= payload.Length)
            {
                var biWidth = BinaryPrimitives.ReadInt32LittleEndian(payload[4..8]);
                var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(payload[8..12]);
                var actualHeight = rawHeight / 2;
                var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(payload[14..16]);
                var clrUsed = BinaryPrimitives.ReadInt32LittleEndian(payload[32..36]);

                if (biWidth > 0 && actualHeight > 0 && bitCount > 0)
                {
                    var paletteEntries = bitCount <= 8 ? (clrUsed > 0 ? clrUsed : (1 << bitCount)) : 0;
                    var headerAndPaletteBytes = biSize + (paletteEntries * 4);
                    var stride = (((biWidth * bitCount) + 31) / 32) * 4;
                    var xorBytes = stride * actualHeight;
                    var totalDibBytes = headerAndPaletteBytes + xorBytes;

                    if (totalDibBytes <= payload.Length)
                    {
                        var bmpBytes = new byte[14 + totalDibBytes];
                        bmpBytes[0] = (byte)'B';
                        bmpBytes[1] = (byte)'M';
                        BinaryPrimitives.WriteInt32LittleEndian(bmpBytes.AsSpan(2, 4), bmpBytes.Length);
                        BinaryPrimitives.WriteInt32LittleEndian(bmpBytes.AsSpan(10, 4), 14 + headerAndPaletteBytes);

                        payload[..totalDibBytes].CopyTo(bmpBytes.AsSpan(14));
                        BinaryPrimitives.WriteInt32LittleEndian(bmpBytes.AsSpan(14 + 8, 4), actualHeight);
                        BinaryPrimitives.WriteInt32LittleEndian(bmpBytes.AsSpan(14 + 20, 4), xorBytes);

                        var bmpOut = Path.Combine(tempDir, "ico_input.bmp");
                        File.WriteAllBytes(bmpOut, bmpBytes);
                        extractedPath = bmpOut;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static void ConvertPpmToBmp(string ppmPath, string outputBmpPath)
    {
        var bytes = File.ReadAllBytes(ppmPath);
        var offset = 0;

        var magic = ReadPpmToken(bytes, ref offset);
        if (!string.Equals(magic, "P6", StringComparison.Ordinal))
            throw new InvalidDataException($"Unsupported PPM format '{magic}' (expected P6).");

        var width = int.Parse(ReadPpmToken(bytes, ref offset), CultureInfo.InvariantCulture);
        var height = int.Parse(ReadPpmToken(bytes, ref offset), CultureInfo.InvariantCulture);
        var maxVal = int.Parse(ReadPpmToken(bytes, ref offset), CultureInfo.InvariantCulture);

        if (width <= 0 || height <= 0 || maxVal <= 0 || maxVal > 255)
            throw new InvalidDataException($"Invalid PPM header dimensions {width}x{height} max={maxVal}.");

        // Skip single whitespace delimiter after maxVal.
        if (offset < bytes.Length && IsAsciiWhitespace(bytes[offset]))
            offset++;

        var srcStride = width * 3;
        var expectedPayload = srcStride * height;
        if (bytes.Length - offset < expectedPayload)
            throw new InvalidDataException("Truncated PPM pixel payload.");

        var dstRowBytes = width * 3;
        var dstStride = (dstRowBytes + 3) & ~3;
        var pixelDataSize = dstStride * height;
        var fileSize = 54 + pixelDataSize;

        var outDir = Path.GetDirectoryName(outputBmpPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        Span<byte> bmpHeader = stackalloc byte[54];
        bmpHeader.Clear();
        bmpHeader[0] = (byte)'B';
        bmpHeader[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmpHeader[2..6], fileSize);
        BinaryPrimitives.WriteInt32LittleEndian(bmpHeader[10..14], 54);          // Pixel data offset
        BinaryPrimitives.WriteInt32LittleEndian(bmpHeader[14..18], 40);          // DIB header size (BITMAPINFOHEADER)
        BinaryPrimitives.WriteInt32LittleEndian(bmpHeader[18..22], width);
        BinaryPrimitives.WriteInt32LittleEndian(bmpHeader[22..26], height);      // Positive = bottom-up
        BinaryPrimitives.WriteUInt16LittleEndian(bmpHeader[26..28], 1);         // Planes
        BinaryPrimitives.WriteUInt16LittleEndian(bmpHeader[28..30], 24);        // 24-bit BGR
        BinaryPrimitives.WriteInt32LittleEndian(bmpHeader[34..38], pixelDataSize);

        var rowBuffer = new byte[dstStride];
        using var fs = new FileStream(outputBmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(bmpHeader);

        // Write rows bottom-up, converting RGB -> BGR.
        for (var y = height - 1; y >= 0; y--)
        {
            var srcRowOffset = offset + (y * srcStride);
            for (var x = 0; x < width; x++)
            {
                var s = srcRowOffset + (x * 3);
                var d = x * 3;
                rowBuffer[d] = bytes[s + 2];     // B
                rowBuffer[d + 1] = bytes[s + 1]; // G
                rowBuffer[d + 2] = bytes[s];     // R
            }

            for (var pad = dstRowBytes; pad < dstStride; pad++)
                rowBuffer[pad] = 0;

            fs.Write(rowBuffer);
        }
    }

    private static string ReadPpmToken(byte[] data, ref int offset)
    {
        while (offset < data.Length)
        {
            if (IsAsciiWhitespace(data[offset]))
            {
                offset++;
                continue;
            }

            if (data[offset] == (byte)'#')
            {
                while (offset < data.Length && data[offset] != (byte)'\n')
                    offset++;
                continue;
            }

            break;
        }

        var start = offset;
        while (offset < data.Length && !IsAsciiWhitespace(data[offset]) && data[offset] != (byte)'#')
            offset++;

        return Encoding.ASCII.GetString(data, start, offset - start);
    }

    private static bool IsAsciiWhitespace(byte b)
        => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
