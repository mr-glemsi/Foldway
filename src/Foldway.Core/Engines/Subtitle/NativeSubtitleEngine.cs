using System.Diagnostics;
using System.Globalization;
using System.Text;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Subtitle;

public sealed class NativeSubtitleEngine : IConverterEngine
{
    private static readonly HashSet<string> Inputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "srt", "vtt", "ass", "ssa"
    };

    private static readonly HashSet<string> Outputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "srt", "vtt", "ass"
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public string Id => "native-subtitle";
    public string DisplayName => "Native Subtitle (SRT · VTT · ASS)";
    public string Category => "subtitle";
    public ExecutionLane Lane => ExecutionLane.Cpu;
    public IReadOnlySet<string> SupportedInputExtensions => Inputs;
    public IReadOnlySet<string> SupportedOutputExtensions => Outputs;

    public bool IsAvailable() => true;

    public bool CanConvert(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        return Inputs.Contains(src) &&
               Outputs.Contains(dst) &&
               !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var srcExt = EngineRegistry.NormalizeExtension(request.SourceExtension);
        var dstExt = EngineRegistry.NormalizeExtension(request.TargetExtension);

        if (!CanConvert(srcExt, dstExt))
            return new ConversionResult(false, null, $"Unsupported subtitle conversion: {srcExt} -> {dstExt}");

        progress?.Report(new ConversionProgress(15, "Reading subtitle"));
        var rawBytes = await File.ReadAllBytesAsync(request.InputPath, ct).ConfigureAwait(false);
        var text = DecodeSubtitleBytes(rawBytes);

        ct.ThrowIfCancellationRequested();
        progress?.Report(new ConversionProgress(45, "Parsing cues"));

        var stripFormatting = dstExt is "srt" or "vtt";
        var cues = srcExt switch
        {
            "srt" => ParseSrt(text),
            "vtt" => ParseVtt(text),
            "ass" or "ssa" => ParseAss(text, stripTags: stripFormatting),
            _ => throw new NotSupportedException($"Unsupported subtitle source format: {srcExt}")
        };

        ct.ThrowIfCancellationRequested();
        progress?.Report(new ConversionProgress(75, "Formatting output"));

        var outputText = dstExt switch
        {
            "srt" => EmitSrt(cues),
            "vtt" => EmitVtt(cues),
            "ass" => EmitAss(cues),
            _ => throw new NotSupportedException($"Unsupported subtitle target format: {dstExt}")
        };

        var outDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var tempPath = Path.Combine(outDir ?? Path.GetTempPath(), $".foldway_sub_{Guid.NewGuid():N}.{dstExt}");
        try
        {
            await File.WriteAllTextAsync(tempPath, outputText, Utf8NoBom, ct).ConfigureAwait(false);
            File.Move(tempPath, request.OutputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }

        sw.Stop();
        progress?.Report(new ConversionProgress(100, "Done"));
        return new ConversionResult(true, request.OutputPath, null, sw.Elapsed, new FileInfo(request.OutputPath).Length);
    }

    internal readonly record struct SubtitleCue(TimeSpan Start, TimeSpan End, string Text);

    internal static string DecodeSubtitleBytes(byte[] bytes)
    {
        if (bytes.Length == 0)
            return string.Empty;

        // UTF-8 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        // UTF-16 LE BOM
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

        // UTF-16 BE BOM
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        // Validate UTF-8 strictly before falling back to Windows-1254 (Turkish ANSI).
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return DecodeWindows1254(bytes);
        }
    }

    internal static string DecodeWindows1254(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            chars[i] = b < 0x80 ? (char)b : MapWindows1254HighByte(b);
        }

        return new string(chars);
    }

    private static char MapWindows1254HighByte(byte b) => b switch
    {
        0x80 => '\u20AC', // €
        0x82 => '\u201A', // ‚
        0x83 => '\u0192', // ƒ
        0x84 => '\u201E', // „
        0x85 => '\u2026', // …
        0x86 => '\u2020', // †
        0x87 => '\u2021', // ‡
        0x88 => '\u02C6', // ˆ
        0x89 => '\u2030', // ‰
        0x8A => '\u0160', // Š
        0x8B => '\u2039', // ‹
        0x8C => '\u0152', // Œ
        0x91 => '\u2018', // ‘
        0x92 => '\u2019', // ’
        0x93 => '\u201C', // “
        0x94 => '\u201D', // ”
        0x95 => '\u2022', // •
        0x96 => '\u2013', // –
        0x97 => '\u2014', // —
        0x98 => '\u02DC', // ˜
        0x99 => '\u2122', // ™
        0x9A => '\u0161', // š
        0x9B => '\u203A', // ›
        0x9C => '\u0153', // œ
        0x9F => '\u0178', // Ÿ
        0xD0 => '\u011E', // Ğ
        0xDD => '\u0130', // İ
        0xDE => '\u015E', // Ş
        0xF0 => '\u011F', // ğ
        0xFD => '\u0131', // ı
        0xFE => '\u015F', // ş
        _ => (char)b
    };

    internal static List<SubtitleCue> ParseSrt(string input)
    {
        var cues = new List<SubtitleCue>();
        var lines = SplitNormalizedLines(input);
        var i = 0;

        while (i < lines.Length)
        {
            while (i < lines.Length && string.IsNullOrWhiteSpace(lines[i]))
                i++;

            if (i >= lines.Length)
                break;

            // Optional numeric sequence index line before timestamp line
            if (!lines[i].Contains("-->", StringComparison.Ordinal) &&
                i + 1 < lines.Length &&
                lines[i + 1].Contains("-->", StringComparison.Ordinal))
            {
                i++;
            }

            if (i >= lines.Length || !TryParseArrowTimeRange(lines[i], out var start, out var end))
            {
                i++;
                continue;
            }

            i++;
            var sb = new StringBuilder();
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
            {
                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append(lines[i]);
                i++;
            }

            cues.Add(new SubtitleCue(start, end, sb.ToString()));
        }

        return cues;
    }

    internal static List<SubtitleCue> ParseVtt(string input)
    {
        var cues = new List<SubtitleCue>();
        var lines = SplitNormalizedLines(input);
        var i = 0;

        // Skip WEBVTT header and optional header metadata lines until first blank line.
        while (i < lines.Length && string.IsNullOrWhiteSpace(lines[i]))
            i++;

        if (i < lines.Length && lines[i].StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase))
        {
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
                i++;
        }

        while (i < lines.Length)
        {
            while (i < lines.Length && string.IsNullOrWhiteSpace(lines[i]))
                i++;

            if (i >= lines.Length)
                break;

            var firstLine = lines[i].Trim();
            if (firstLine.StartsWith("NOTE", StringComparison.OrdinalIgnoreCase) ||
                firstLine.StartsWith("STYLE", StringComparison.OrdinalIgnoreCase) ||
                firstLine.StartsWith("REGION", StringComparison.OrdinalIgnoreCase))
            {
                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
                    i++;
                continue;
            }

            // Optional cue identifier line before timestamp line
            if (!lines[i].Contains("-->", StringComparison.Ordinal) &&
                i + 1 < lines.Length &&
                lines[i + 1].Contains("-->", StringComparison.Ordinal))
            {
                i++;
            }

            if (i >= lines.Length || !TryParseArrowTimeRange(lines[i], out var start, out var end))
            {
                i++;
                continue;
            }

            i++;
            var sb = new StringBuilder();
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
            {
                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append(lines[i]);
                i++;
            }

            cues.Add(new SubtitleCue(start, end, sb.ToString()));
        }

        return cues;
    }

    internal static List<SubtitleCue> ParseAss(string input, bool stripTags)
    {
        var cues = new List<SubtitleCue>();
        var lines = SplitNormalizedLines(input);

        var inEvents = false;
        var startCol = 1;
        var endCol = 2;
        var textCol = 9;
        var totalCols = 10;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';'))
                continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                inEvents = trimmed.Equals("[Events]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inEvents)
                continue;

            if (trimmed.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                var cols = trimmed["Format:".Length..].Split(',');
                totalCols = cols.Length;
                for (var c = 0; c < cols.Length; c++)
                {
                    var name = cols[c].Trim();
                    if (name.Equals("Start", StringComparison.OrdinalIgnoreCase))
                        startCol = c;
                    else if (name.Equals("End", StringComparison.OrdinalIgnoreCase))
                        endCol = c;
                    else if (name.Equals("Text", StringComparison.OrdinalIgnoreCase))
                        textCol = c;
                }

                continue;
            }

            if (!trimmed.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                continue;

            var payload = trimmed["Dialogue:".Length..].TrimStart();
            var parts = payload.Split(',', totalCols);
            if (parts.Length <= Math.Max(textCol, Math.Max(startCol, endCol)))
                continue;

            if (!TryParseTimestamp(parts[startCol].Trim(), out var start) ||
                !TryParseTimestamp(parts[endCol].Trim(), out var end))
            {
                continue;
            }

            var rawText = parts[textCol];
            var normalizedText = NormalizeAssDialogueText(rawText, stripTags);
            if (stripTags && string.IsNullOrWhiteSpace(normalizedText))
                continue;

            cues.Add(new SubtitleCue(start, end, normalizedText));
        }

        return cues;
    }

    internal static string NormalizeAssDialogueText(string rawText, bool stripTags)
    {
        if (string.IsNullOrEmpty(rawText))
            return string.Empty;

        var sb = new StringBuilder(rawText.Length);
        var inDrawingMode = false;

        for (var i = 0; i < rawText.Length; i++)
        {
            var ch = rawText[i];

            if (ch == '{')
            {
                var closeIdx = rawText.IndexOf('}', i + 1);
                if (closeIdx > i)
                {
                    var tagBody = rawText.AsSpan(i + 1, closeIdx - i - 1);
                    if (ContainsDrawingModeStart(tagBody))
                        inDrawingMode = true;
                    else if (ContainsDrawingModeStop(tagBody))
                        inDrawingMode = false;

                    if (!stripTags)
                        sb.Append(rawText, i, closeIdx - i + 1);

                    i = closeIdx;
                    continue;
                }
            }

            if (inDrawingMode && stripTags)
                continue;

            if (ch == '\\' && i + 1 < rawText.Length)
            {
                var next = rawText[i + 1];
                if (next is 'N' or 'n')
                {
                    sb.Append('\n');
                    i++;
                    continue;
                }

                if (next == 'h')
                {
                    sb.Append(' ');
                    i++;
                    continue;
                }
            }

            sb.Append(ch);
        }

        return sb.ToString().Trim('\r', '\n');
    }

    private static bool ContainsDrawingModeStart(ReadOnlySpan<char> tagBody)
    {
        for (var i = 0; i + 2 < tagBody.Length; i++)
        {
            if (tagBody[i] == '\\' && tagBody[i + 1] == 'p' && tagBody[i + 2] is >= '1' and <= '9')
                return true;
        }

        return false;
    }

    private static bool ContainsDrawingModeStop(ReadOnlySpan<char> tagBody)
    {
        for (var i = 0; i + 2 < tagBody.Length; i++)
        {
            if (tagBody[i] == '\\' && tagBody[i + 1] == 'p' && tagBody[i + 2] == '0')
                return true;
        }

        return false;
    }

    internal static string EmitSrt(IReadOnlyList<SubtitleCue> cues)
    {
        var sb = new StringBuilder(cues.Count * 64);
        for (var i = 0; i < cues.Count; i++)
        {
            var cue = cues[i];
            sb.Append(i + 1).Append('\n');
            sb.Append(FormatSrtTimestamp(cue.Start))
              .Append(" --> ")
              .Append(FormatSrtTimestamp(cue.End))
              .Append('\n');
            sb.Append(cue.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))
              .Append("\n\n");
        }

        return sb.ToString();
    }

    internal static string EmitVtt(IReadOnlyList<SubtitleCue> cues)
    {
        var sb = new StringBuilder(cues.Count * 64 + 16);
        sb.Append("WEBVTT\n\n");

        for (var i = 0; i < cues.Count; i++)
        {
            var cue = cues[i];
            sb.Append(FormatVttTimestamp(cue.Start))
              .Append(" --> ")
              .Append(FormatVttTimestamp(cue.End))
              .Append('\n');
            sb.Append(cue.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))
              .Append("\n\n");
        }

        return sb.ToString();
    }

    internal static string EmitAss(IReadOnlyList<SubtitleCue> cues)
    {
        var sb = new StringBuilder(cues.Count * 80 + 512);
        sb.AppendLine("[Script Info]");
        sb.AppendLine("Title: Converted by Foldway");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine("WrapStyle: 0");
        sb.AppendLine("PlayResX: 1920");
        sb.AppendLine("PlayResY: 1080");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine("Style: Default,Arial,54,&H00FFFFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,2.5,1,2,40,40,36,1");
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");

        for (var i = 0; i < cues.Count; i++)
        {
            var cue = cues[i];
            var assText = cue.Text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Replace("\n", "\\N", StringComparison.Ordinal);

            sb.Append("Dialogue: 0,")
              .Append(FormatAssTimestamp(cue.Start))
              .Append(',')
              .Append(FormatAssTimestamp(cue.End))
              .Append(",Default,,0,0,0,,")
              .AppendLine(assText);
        }

        return sb.ToString();
    }

    private static bool TryParseArrowTimeRange(string line, out TimeSpan start, out TimeSpan end)
    {
        start = default;
        end = default;

        var arrowIndex = line.IndexOf("-->", StringComparison.Ordinal);
        if (arrowIndex < 0)
            return false;

        var left = line[..arrowIndex].Trim();
        var rightRaw = line[(arrowIndex + 3)..].Trim();

        // Strip trailing WebVTT cue settings (e.g. "00:00:05.000 align:start position:10%").
        var spaceIdx = rightRaw.IndexOfAny([' ', '\t']);
        var right = spaceIdx > 0 ? rightRaw[..spaceIdx] : rightRaw;

        return TryParseTimestamp(left, out start) && TryParseTimestamp(right, out end);
    }

    internal static bool TryParseTimestamp(string raw, out TimeSpan result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var value = raw.Trim();
        var fracSep = value.LastIndexOfAny([',', '.']);
        var millis = 0;

        string mainPart;
        if (fracSep >= 0)
        {
            mainPart = value[..fracSep];
            var fracPart = value[(fracSep + 1)..];
            if (fracPart.Length == 0 || fracPart.Length > 6)
                return false;

            if (!int.TryParse(fracPart, NumberStyles.None, CultureInfo.InvariantCulture, out var fracNum))
                return false;

            millis = fracPart.Length switch
            {
                1 => fracNum * 100,
                2 => fracNum * 10,
                3 => fracNum,
                _ => (int)Math.Round(fracNum / Math.Pow(10, fracPart.Length - 3))
            };
        }
        else
        {
            mainPart = value;
        }

        var segments = mainPart.Split(':');
        int hours, minutes, seconds;

        if (segments.Length == 3)
        {
            if (!int.TryParse(segments[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours) ||
                !int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) ||
                !int.TryParse(segments[2], NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
            {
                return false;
            }
        }
        else if (segments.Length == 2)
        {
            hours = 0;
            if (!int.TryParse(segments[0], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) ||
                !int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (minutes < 0 || minutes > 59 || seconds < 0 || seconds > 59)
            return false;

        var totalMs = ((long)hours * 3600L + (long)minutes * 60L + seconds) * 1000L + millis;
        result = TimeSpan.FromMilliseconds(totalMs);
        return true;
    }

    private static string FormatSrtTimestamp(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero)
            ts = TimeSpan.Zero;

        var totalMs = (long)Math.Round(ts.TotalMilliseconds);
        var ms = (int)(totalMs % 1000);
        var totalSec = totalMs / 1000;
        var sec = (int)(totalSec % 60);
        var totalMin = totalSec / 60;
        var min = (int)(totalMin % 60);
        var hours = totalMin / 60;

        return string.Create(CultureInfo.InvariantCulture, $"{hours:D2}:{min:D2}:{sec:D2},{ms:D3}");
    }

    private static string FormatVttTimestamp(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero)
            ts = TimeSpan.Zero;

        var totalMs = (long)Math.Round(ts.TotalMilliseconds);
        var ms = (int)(totalMs % 1000);
        var totalSec = totalMs / 1000;
        var sec = (int)(totalSec % 60);
        var totalMin = totalSec / 60;
        var min = (int)(totalMin % 60);
        var hours = totalMin / 60;

        return string.Create(CultureInfo.InvariantCulture, $"{hours:D2}:{min:D2}:{sec:D2}.{ms:D3}");
    }

    private static string FormatAssTimestamp(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero)
            ts = TimeSpan.Zero;

        var totalCs = (long)Math.Round(ts.TotalMilliseconds / 10.0);
        var cs = (int)(totalCs % 100);
        var totalSec = totalCs / 100;
        var sec = (int)(totalSec % 60);
        var totalMin = totalSec / 60;
        var min = (int)(totalMin % 60);
        var hours = totalMin / 60;

        return string.Create(CultureInfo.InvariantCulture, $"{hours}:{min:D2}:{sec:D2}.{cs:D2}");
    }

    private static string[] SplitNormalizedLines(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal)
               .Replace('\r', '\n')
               .Split('\n');
}
