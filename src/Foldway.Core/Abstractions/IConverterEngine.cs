using Foldway.Core.Models;

namespace Foldway.Core.Abstractions;

public interface IConverterEngine
{
    string Id { get; }
    string DisplayName { get; }
    string Category { get; }
    ExecutionLane Lane { get; }
    IReadOnlySet<string> SupportedInputExtensions { get; }
    IReadOnlySet<string> SupportedOutputExtensions { get; }

    bool IsAvailable();
    bool CanConvert(string sourceExtension, string targetExtension);
    bool SupportsFormatPair(string sourceExtension, string targetExtension) => CanConvert(sourceExtension, targetExtension);
    string? GetRequiredDownloadableEngineId(string sourceExtension, string targetExtension) => IsAvailable() ? null : Id;
    ExecutionLane GetExecutionLane(string sourceExtension, string targetExtension) => Lane;

    Task<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct);
}
