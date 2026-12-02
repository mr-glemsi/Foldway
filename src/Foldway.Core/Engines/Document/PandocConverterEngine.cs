using System.Diagnostics;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Engines.Document;

public sealed class PandocConverterEngine : IConverterEngine
{
    private static readonly HashSet<string> Inputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "markdown", "html", "htm", "docx", "odt", "rtf", "epub", "tex", "latex", "rst", "org"
    };

    private static readonly HashSet<string> Outputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "html", "docx", "odt", "rtf", "epub", "tex", "rst", "org"
    };

    private readonly JobObjectProcessRunner _runner = new();
    private readonly Func<string?> _pandocResolver;

    public PandocConverterEngine(EngineManager engineManager)
        : this(() => engineManager.ResolveExecutable("pandoc", "pandoc.exe"))
    {
    }

    public PandocConverterEngine(Func<string?> pandocResolver)
    {
        _pandocResolver = pandocResolver ?? throw new ArgumentNullException(nameof(pandocResolver));
    }

    public string Id => "pandoc";
    public string DisplayName => "Pandoc (Documents & E-Books)";
    public string Category => "document";
    public ExecutionLane Lane => ExecutionLane.Cpu;
    public IReadOnlySet<string> SupportedInputExtensions => Inputs;
    public IReadOnlySet<string> SupportedOutputExtensions => Outputs;

    public string? ResolvedExecutablePath => _pandocResolver();

    public bool IsAvailable() => ResolvedExecutablePath is not null;

    public bool CanConvert(string sourceExtension, string targetExtension)
        => IsAvailable() && SupportsFormatPair(sourceExtension, targetExtension);

    public bool SupportsFormatPair(string sourceExtension, string targetExtension)
    {
        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);

        if (!Inputs.Contains(src) || !Outputs.Contains(dst))
            return false;

        return !string.Equals(CanonicalGroup(src), CanonicalGroup(dst), StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> BuildArguments(
        string inputPath,
        string outputPath,
        string sourceExtension,
        string targetExtension)
    {
        var fromFmt = MapInputFormat(EngineRegistry.NormalizeExtension(sourceExtension));
        var toFmt = MapOutputFormat(EngineRegistry.NormalizeExtension(targetExtension));

        return
        [
            "-f", fromFmt,
            "-t", toFmt,
            "--standalone",
            "-o", outputPath,
            inputPath
        ];
    }

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var exe = ResolvedExecutablePath;
        if (exe is null)
            return new ConversionResult(false, null, "pandoc.exe could not be located.");

        var sw = Stopwatch.StartNew();
        var dstExt = EngineRegistry.NormalizeExtension(request.TargetExtension);
        var outDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var tempOutputPath = Path.Combine(
            outDir ?? Path.GetTempPath(),
            $".foldway_pandoc_{Guid.NewGuid():N}.{dstExt}");

        try
        {
            progress?.Report(new ConversionProgress(15, "Converting"));

            var args = BuildArguments(request.InputPath, tempOutputPath, request.SourceExtension, dstExt);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));

            var result = await _runner.RunAsync(
                exe,
                args,
                Path.GetDirectoryName(request.InputPath),
                ct: timeoutCts.Token).ConfigureAwait(false);

            if (result.ExitCode != 0 || !File.Exists(tempOutputPath))
            {
                return new ConversionResult(false, null,
                    string.IsNullOrWhiteSpace(result.StandardError)
                        ? $"Pandoc failed (exit code {result.ExitCode})."
                        : result.StandardError);
            }

            File.Move(tempOutputPath, request.OutputPath, overwrite: true);
            sw.Stop();
            progress?.Report(new ConversionProgress(100, "Done"));

            return new ConversionResult(true, request.OutputPath, null, sw.Elapsed, new FileInfo(request.OutputPath).Length);
        }
        finally
        {
            try
            {
                if (File.Exists(tempOutputPath))
                    File.Delete(tempOutputPath);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private static string CanonicalGroup(string ext) => ext switch
    {
        "markdown" => "md",
        "htm" => "html",
        "latex" => "tex",
        _ => ext
    };

    private static string MapInputFormat(string ext) => ext switch
    {
        "txt" => "markdown-smart",
        "md" or "markdown" => "markdown",
        "html" or "htm" => "html",
        "tex" or "latex" => "latex",
        _ => ext
    };

    private static string MapOutputFormat(string ext) => ext switch
    {
        "txt" => "plain",
        "md" or "markdown" => "markdown",
        "html" or "htm" => "html",
        "tex" or "latex" => "latex",
        _ => ext
    };
}
