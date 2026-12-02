using System.Diagnostics;
using System.Text;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Data;

public sealed class NativeDataConverterEngine : IConverterEngine
{
    private static readonly HashSet<string> SupportedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "json", "jsonl", "ndjson", "yaml", "yml", "csv", "tsv", "xml", "toml", "ini"
    };

    public string Id => "native-data";
    public string DisplayName => "Native Data";
    public string Category => "data";
    public ExecutionLane Lane => ExecutionLane.Cpu;
    public IReadOnlySet<string> SupportedInputExtensions => SupportedFormats;
    public IReadOnlySet<string> SupportedOutputExtensions => SupportedFormats;

    public bool IsAvailable() => true;

    public bool CanConvert(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        return SupportedFormats.Contains(src) &&
               SupportedFormats.Contains(dst) &&
               !string.Equals(CanonicalFormat(src), CanonicalFormat(dst), StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        ct.ThrowIfCancellationRequested();

        var srcExt = EngineRegistry.NormalizeExtension(request.SourceExtension);
        var dstExt = EngineRegistry.NormalizeExtension(request.TargetExtension);
        var pretty = !(request.Options is not null &&
                       request.Options.TryGetValue("pretty", out var rawPretty) &&
                       string.Equals(rawPretty, "false", StringComparison.OrdinalIgnoreCase));

        progress?.Report(new ConversionProgress(15, "Reading"));
        var content = await File.ReadAllTextAsync(request.InputPath, Encoding.UTF8, ct).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();
        progress?.Report(new ConversionProgress(45, "Parsing"));
        var ast = Parse(srcExt, content);

        ct.ThrowIfCancellationRequested();
        progress?.Report(new ConversionProgress(75, "Serializing"));
        var output = Emit(dstExt, ast, pretty);

        var outDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        await File.WriteAllTextAsync(request.OutputPath, output, new UTF8Encoding(false), ct).ConfigureAwait(false);
        sw.Stop();
        progress?.Report(new ConversionProgress(100, "Done"));

        var size = new FileInfo(request.OutputPath).Length;
        return new ConversionResult(true, request.OutputPath, null, sw.Elapsed, size);
    }

    private static string CanonicalFormat(string ext) => ext switch
    {
        "yml" => "yaml",
        "ndjson" => "jsonl",
        _ => ext
    };

    private static DataNode Parse(string ext, string content) => ext switch
    {
        "json" => JsonCodec.Parse(content),
        "jsonl" or "ndjson" => JsonLinesCodec.Parse(content),
        "yaml" or "yml" => YamlCodec.Parse(content),
        "xml" => XmlCodec.Parse(content),
        "csv" => CsvCodec.Parse(content),
        "tsv" => CsvCodec.Parse(content, '\t'),
        "toml" => TomlCodec.Parse(content),
        "ini" => IniCodec.Parse(content),
        _ => throw new NotSupportedException($"Unsupported input data format: {ext}")
    };

    private static string Emit(string ext, DataNode node, bool pretty) => ext switch
    {
        "json" => JsonCodec.Emit(node, pretty),
        "jsonl" or "ndjson" => JsonLinesCodec.Emit(node),
        "yaml" or "yml" => YamlCodec.Emit(node),
        "xml" => XmlCodec.Emit(node, pretty),
        "csv" => CsvCodec.Emit(node),
        "tsv" => CsvCodec.Emit(node, '\t'),
        "toml" => TomlCodec.Emit(node),
        "ini" => IniCodec.Emit(node),
        _ => throw new NotSupportedException($"Unsupported output data format: {ext}")
    };
}
