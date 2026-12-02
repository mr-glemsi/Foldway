using System.Diagnostics;
using System.Text.RegularExpressions;
using Foldway.Core.Abstractions;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Foldway.Core.Settings;

namespace Foldway.Core.Engines.Archive;

public sealed partial class SevenZipArchiveEngine : IConverterEngine
{
    private static readonly HashSet<string> Inputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "7z", "rar", "tar", "gz", "bz2", "xz", "tgz", "tbz2", "txz", "iso", "cab", "wim"
    };

    private static readonly HashSet<string> Outputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "7z", "tar", "gz", "bz2", "xz", "wim"
    };

    private readonly JobObjectProcessRunner _runner = new();
    private readonly Func<string?> _manualPathProvider;

    public SevenZipArchiveEngine(Func<string?>? manualPathProvider = null)
    {
        _manualPathProvider = manualPathProvider ?? (() => null);
    }

    public string Id => "7zip";
    public string DisplayName => "7-Zip Archive";
    public string Category => "archive";
    public ExecutionLane Lane => ExecutionLane.Cpu;
    public IReadOnlySet<string> SupportedInputExtensions => Inputs;
    public IReadOnlySet<string> SupportedOutputExtensions => Outputs;

    public string? ResolvedExecutablePath => ResolveExecutablePath();

    public bool IsAvailable() => ResolvedExecutablePath is not null;

    public bool CanConvert(string sourceExtension, string targetExtension)
    {
        if (!IsAvailable())
            return false;

        var src = EngineRegistry.NormalizeExtension(sourceExtension);
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        return !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) &&
               Inputs.Contains(src) &&
               Outputs.Contains(dst);
    }

    public async Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var exe = ResolveExecutablePath();
        if (exe is null)
            return new ConversionResult(false, null, "7z.exe could not be located.");

        var sw = Stopwatch.StartNew();
        var dstExt = EngineRegistry.NormalizeExtension(request.TargetExtension);
        var level = ResolveCompressionLevel(request.Options);
        var tempRoot = Path.Combine(Path.GetTempPath(), "Foldway", "7z_" + Guid.NewGuid().ToString("N"));
        var extractDir = Path.Combine(tempRoot, "extracted");
        Directory.CreateDirectory(extractDir);

        try
        {
            progress?.Report(new ConversionProgress(5, "Extracting"));
            var extractResult = await _runner.RunAsync(
                exe,
                ["x", "-y", "-bsp1", $"-o{extractDir}", request.InputPath],
                tempRoot,
                line => ReportStageProgress(line, 5, 50, "Extracting", progress),
                ct).ConfigureAwait(false);

            if (extractResult.ExitCode != 0)
            {
                return new ConversionResult(false, null,
                    string.IsNullOrWhiteSpace(extractResult.StandardError)
                        ? $"7-Zip extraction failed (exit code {extractResult.ExitCode})."
                        : extractResult.StandardError);
            }

            // If input was a .tgz/.tbz2/.txz or single-stream .gz/.bz2/.xz wrapping a TAR (bz2/xz strip .tar suffix), unpack it.
            var srcExt = EngineRegistry.NormalizeExtension(request.SourceExtension);
            var contentDir = extractDir;
            var isCompressedTar = srcExt is "tgz" or "tbz2" or "txz" or "gz" or "bz2" or "xz";
            if (isCompressedTar)
            {
                var topEntries = Directory.GetFileSystemEntries(extractDir);
                if (topEntries.Length == 1 &&
                    File.Exists(topEntries[0]) &&
                    IsTarArchive(topEntries[0]))
                {
                    var unpackedDir = Path.Combine(tempRoot, "unpacked");
                    Directory.CreateDirectory(unpackedDir);
                    var innerExtract = await _runner.RunAsync(
                        exe,
                        ["x", "-ttar", "-y", "-bsp1", $"-o{unpackedDir}", topEntries[0]],
                        tempRoot,
                        line => ReportStageProgress(line, 35, 50, "Extracting TAR", progress),
                        ct).ConfigureAwait(false);

                    if (innerExtract.ExitCode == 0)
                        contentDir = unpackedDir;
                }
            }

            var outDir = Path.GetDirectoryName(request.OutputPath);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);

            if (File.Exists(request.OutputPath))
                File.Delete(request.OutputPath);

            progress?.Report(new ConversionProgress(52, "Packing"));
            if (dstExt is "gz" or "bz2" or "xz")
            {
                var singleType = dstExt switch
                {
                    "bz2" => "bzip2",
                    "xz" => "xz",
                    _ => "gzip"
                };
                var singleError = await PackSingleStreamArchiveAsync(
                    exe, tempRoot, contentDir, request.OutputPath, singleType, dstExt.ToUpperInvariant(), level, progress, ct)
                    .ConfigureAwait(false);
                if (singleError is not null)
                    return new ConversionResult(false, null, singleError);
            }
            else
            {
                var archiveType = dstExt switch
                {
                    "7z" => "7z",
                    "tar" => "tar",
                    "wim" => "wim",
                    _ => "zip"
                };

                List<string> args = ["a", $"-t{archiveType}", "-y", "-bsp1"];
                if (archiveType is "zip" or "7z")
                    args.Add($"-mx={level}");
                args.Add(request.OutputPath);
                args.Add("*");

                var packResult = await _runner.RunAsync(
                    exe,
                    args,
                    contentDir,
                    line => ReportStageProgress(line, 52, 100, "Packing", progress),
                    ct).ConfigureAwait(false);

                if (packResult.ExitCode != 0)
                {
                    return new ConversionResult(false, null,
                        string.IsNullOrWhiteSpace(packResult.StandardError)
                            ? $"7-Zip packing failed (exit code {packResult.ExitCode})."
                            : packResult.StandardError);
                }
            }

            sw.Stop();
            progress?.Report(new ConversionProgress(100, "Done"));
            var size = new FileInfo(request.OutputPath).Length;
            return new ConversionResult(true, request.OutputPath, null, sw.Elapsed, size);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    private async Task<string?> PackSingleStreamArchiveAsync(
        string exe,
        string tempRoot,
        string contentDir,
        string outputPath,
        string archiveType,
        string label,
        string level,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var entries = Directory.GetFileSystemEntries(contentDir);
        string sourceForStream;
        string workingDir;

        if (entries.Length == 1 && File.Exists(entries[0]))
        {
            sourceForStream = Path.GetFileName(entries[0]);
            workingDir = contentDir;
        }
        else
        {
            var tarPath = Path.Combine(tempRoot, Path.GetFileNameWithoutExtension(outputPath) + ".tar");
            var tarResult = await _runner.RunAsync(
                exe,
                ["a", "-ttar", "-y", "-bsp1", tarPath, "*"],
                contentDir,
                line => ReportStageProgress(line, 52, 76, "Packing TAR", progress),
                ct).ConfigureAwait(false);

            if (tarResult.ExitCode != 0)
                return string.IsNullOrWhiteSpace(tarResult.StandardError) ? "7-Zip TAR staging failed." : tarResult.StandardError;

            sourceForStream = Path.GetFileName(tarPath);
            workingDir = tempRoot;
        }

        var packResult = await _runner.RunAsync(
            exe,
            ["a", $"-t{archiveType}", "-y", "-bsp1", $"-mx={level}", outputPath, sourceForStream],
            workingDir,
            line => ReportStageProgress(line, 76, 100, $"Packing {label}", progress),
            ct).ConfigureAwait(false);

        return packResult.ExitCode == 0
            ? null
            : (string.IsNullOrWhiteSpace(packResult.StandardError) ? $"7-Zip {label} packing failed." : packResult.StandardError);
    }

    private static bool IsTarArchive(string filePath)
    {
        if (filePath.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < 512)
                return false;

            Span<byte> header = stackalloc byte[263];
            var read = fs.Read(header);
            if (read < 262)
                return false;

            return header.Slice(257, 5).SequenceEqual("ustar"u8);
        }
        catch
        {
            return false;
        }
    }

    private string? ResolveExecutablePath()
    {
        var manual = _manualPathProvider();
        if (!string.IsNullOrWhiteSpace(manual) && File.Exists(manual))
            return manual;

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "engines", "7zip", "7z.exe"),
            Path.Combine(AppContext.BaseDirectory, "engines", "7zip", "7za.exe"),
            Path.Combine(SettingsStore.GetDefaultAppDataDirectory(), "engines", "7zip", "7z.exe"),
            Path.Combine(SettingsStore.GetDefaultAppDataDirectory(), "engines", "7zip", "7za.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip", "7z.exe")
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(segment.Trim(), "7z.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static string ResolveCompressionLevel(IReadOnlyDictionary<string, string>? options)
    {
        if (options is not null &&
            options.TryGetValue("compressionLevel", out var raw) &&
            int.TryParse(raw, out var parsed))
        {
            return Math.Clamp(parsed, 1, 9).ToString();
        }
        return "5";
    }

    private static void ReportStageProgress(
        string line,
        double startPct,
        double endPct,
        string stage,
        IProgress<ConversionProgress>? progress)
    {
        if (progress is null)
            return;

        var match = PercentRegex().Match(line);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var pct))
        {
            var mapped = startPct + ((endPct - startPct) * (Math.Clamp(pct, 0, 100) / 100.0));
            progress.Report(new ConversionProgress(mapped, stage));
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }

    [GeneratedRegex(@"(\d{1,3})%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentRegex();
}
