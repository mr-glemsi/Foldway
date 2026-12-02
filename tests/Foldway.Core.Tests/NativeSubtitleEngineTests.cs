using System.Text;
using Foldway.Core.Engines.Subtitle;
using Foldway.Core.Models;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class NativeSubtitleEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwaySubtitleTests", Guid.NewGuid().ToString("N"));
    private readonly NativeSubtitleEngine _engine = new();

    public NativeSubtitleEngineTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CanConvert_Matrix_Covers_Srt_Vtt_Ass_Ssa()
    {
        Assert.True(_engine.IsAvailable());
        Assert.True(_engine.CanConvert("srt", "vtt"));
        Assert.True(_engine.CanConvert("srt", "ass"));
        Assert.True(_engine.CanConvert("vtt", "srt"));
        Assert.True(_engine.CanConvert("vtt", "ass"));
        Assert.True(_engine.CanConvert("ass", "srt"));
        Assert.True(_engine.CanConvert("ass", "vtt"));
        Assert.True(_engine.CanConvert("ssa", "srt"));
        Assert.True(_engine.CanConvert("ssa", "vtt"));
        Assert.True(_engine.CanConvert("ssa", "ass"));

        Assert.False(_engine.CanConvert("srt", "srt"));
        Assert.False(_engine.CanConvert("vtt", "vtt"));
        Assert.False(_engine.CanConvert("ass", "ass"));
        Assert.False(_engine.CanConvert("srt", "ssa"));
    }

    [Fact]
    public async Task Srt_To_Vtt_To_Ass_To_Srt_Roundtrip_Preserves_Timestamps_Multiline_And_Turkish()
    {
        const string sampleSrt =
            "1\r\n" +
            "00:00:01,250 --> 00:00:04,500\r\n" +
            "Merhaba Foldway!\r\n" +
            "Türkçe karakterler: ğüşiöç ĞÜŞİÖÇ\r\n\r\n" +
            "2\r\n" +
            "01:02:03,090 --> 01:02:07,990\r\n" +
            "İkinci satır, virgüllü metin.\r\n";

        var srtIn = Path.Combine(_tempDir, "in.srt");
        var vttOut = Path.Combine(_tempDir, "mid.vtt");
        var assOut = Path.Combine(_tempDir, "mid.ass");
        var srtBack = Path.Combine(_tempDir, "back.srt");

        await File.WriteAllTextAsync(srtIn, sampleSrt, new UTF8Encoding(false));

        var r1 = await _engine.ConvertAsync(new ConversionRequest(srtIn, vttOut, "srt", "vtt"), null, CancellationToken.None);
        Assert.True(r1.Success, r1.ErrorMessage);
        var vttText = await File.ReadAllTextAsync(vttOut, Encoding.UTF8);
        Assert.StartsWith("WEBVTT", vttText);
        Assert.Contains("00:00:01.250 --> 00:00:04.500", vttText);
        Assert.Contains("01:02:03.090 --> 01:02:07.990", vttText);
        Assert.Contains("Türkçe karakterler: ğüşiöç ĞÜŞİÖÇ", vttText);

        var r2 = await _engine.ConvertAsync(new ConversionRequest(vttOut, assOut, "vtt", "ass"), null, CancellationToken.None);
        Assert.True(r2.Success, r2.ErrorMessage);
        var assText = await File.ReadAllTextAsync(assOut, Encoding.UTF8);
        Assert.Contains("[Script Info]", assText);
        Assert.Contains("[V4+ Styles]", assText);
        Assert.Contains("[Events]", assText);
        Assert.Contains("Dialogue: 0,0:00:01.25,0:00:04.50,Default,,0,0,0,,Merhaba Foldway!\\NTürkçe karakterler: ğüşiöç ĞÜŞİÖÇ", assText);
        Assert.Contains("Dialogue: 0,1:02:03.09,1:02:07.99,Default,,0,0,0,,İkinci satır, virgüllü metin.", assText);

        var r3 = await _engine.ConvertAsync(new ConversionRequest(assOut, srtBack, "ass", "srt"), null, CancellationToken.None);
        Assert.True(r3.Success, r3.ErrorMessage);
        var srtText = await File.ReadAllTextAsync(srtBack, Encoding.UTF8);
        Assert.Contains("00:00:01,250 --> 00:00:04,500", srtText);
        Assert.Contains("Merhaba Foldway!\nTürkçe karakterler: ğüşiöç ĞÜŞİÖÇ", srtText);
        Assert.Contains("01:02:03,090 --> 01:02:07,990", srtText);
        Assert.Contains("İkinci satır, virgüllü metin.", srtText);
    }

    [Fact]
    public async Task Ass_And_Ssa_To_Srt_Strips_Override_Tags_And_Drawing_Commands()
    {
        const string sampleSsa =
            "[Script Info]\n" +
            "ScriptType: v4.00\n\n" +
            "[Events]\n" +
            "Format: Marked, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
            "Dialogue: Marked=0,0:00:02.15,0:00:05.80,Default,,0,0,0,,{\\an8\\pos(640,100)}{\\i1}Selam,\\hDünya!{\\i0}\\Nİkinci satır\n" +
            "Dialogue: Marked=0,0:00:06.00,0:00:07.00,Default,,0,0,0,,{\\p1}m 0 0 l 100 0 100 100{\\p0}\n";

        var ssaIn = Path.Combine(_tempDir, "styled.ssa");
        var srtOut = Path.Combine(_tempDir, "clean.srt");
        await File.WriteAllTextAsync(ssaIn, sampleSsa, new UTF8Encoding(false));

        var result = await _engine.ConvertAsync(new ConversionRequest(ssaIn, srtOut, "ssa", "srt"), null, CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);

        var srtText = await File.ReadAllTextAsync(srtOut, Encoding.UTF8);
        Assert.Contains("00:00:02,150 --> 00:00:05,800", srtText);
        Assert.Contains("Selam, Dünya!\nİkinci satır", srtText);
        Assert.DoesNotContain("{\\", srtText);
        Assert.DoesNotContain("m 0 0 l 100", srtText);
    }

    [Fact]
    public async Task Windows1254_Ansi_Turkish_Srt_Converts_To_Clean_Utf8_Vtt()
    {
        // Build raw Windows-1254 bytes for:
        // "1\n00:00:01,000 --> 00:00:03,500\nŞehir ışıkları: ğüşiöç ĞÜŞİÖÇ\n"
        var prefix = Encoding.ASCII.GetBytes("1\r\n00:00:01,000 --> 00:00:03,500\r\n");
        byte[] cp1254Line =
        [
            0xDE, (byte)'e', (byte)'h', (byte)'i', (byte)'r', (byte)' ', // Şehir 
            0xFD, 0xFE, 0xFD, (byte)'k', (byte)'l', (byte)'a', (byte)'r', 0xFD, (byte)':', (byte)' ', // ışıkları: 
            0xF0, 0xFC, 0xFE, (byte)'i', 0xF6, 0xE7, (byte)' ', // ğüşiöç 
            0xD0, 0xDC, 0xDE, 0xDD, 0xD6, 0xC7, (byte)'\r', (byte)'\n' // ĞÜŞİÖÇ
        ];
        var raw = new byte[prefix.Length + cp1254Line.Length];
        Buffer.BlockCopy(prefix, 0, raw, 0, prefix.Length);
        Buffer.BlockCopy(cp1254Line, 0, raw, prefix.Length, cp1254Line.Length);

        var srtPath = Path.Combine(_tempDir, "ansi_tr.srt");
        var vttPath = Path.Combine(_tempDir, "utf8_tr.vtt");
        await File.WriteAllBytesAsync(srtPath, raw);

        var result = await _engine.ConvertAsync(new ConversionRequest(srtPath, vttPath, "srt", "vtt"), null, CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);

        var outBytes = await File.ReadAllBytesAsync(vttPath);
        // Clean UTF-8 without BOM
        Assert.False(outBytes.Length >= 3 && outBytes[0] == 0xEF && outBytes[1] == 0xBB && outBytes[2] == 0xBF);
        var outText = Encoding.UTF8.GetString(outBytes);
        Assert.Contains("Şehir ışıkları: ğüşiöç ĞÜŞİÖÇ", outText);
    }

    [Fact]
    public async Task WebVtt_Skips_Notes_Styles_And_Parses_Short_Timestamps_And_Cue_Settings()
    {
        const string sampleVtt =
            "WEBVTT - Demo\n\n" +
            "NOTE This is a comment block\nwith two lines.\n\n" +
            "STYLE\n::cue { color: white; }\n\n" +
            "intro-1\n" +
            "00:05.125 --> 00:09.750 align:start position:10%\n" +
            "Kısa zaman damgası\n";

        var vttIn = Path.Combine(_tempDir, "short.vtt");
        var srtOut = Path.Combine(_tempDir, "short.srt");
        await File.WriteAllTextAsync(vttIn, sampleVtt, new UTF8Encoding(false));

        var result = await _engine.ConvertAsync(new ConversionRequest(vttIn, srtOut, "vtt", "srt"), null, CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);

        var srtText = await File.ReadAllTextAsync(srtOut, Encoding.UTF8);
        Assert.Contains("00:00:05,125 --> 00:00:09,750", srtText);
        Assert.Contains("Kısa zaman damgası", srtText);
        Assert.DoesNotContain("NOTE", srtText);
        Assert.DoesNotContain("color: white", srtText);
        Assert.DoesNotContain("align:start", srtText);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
