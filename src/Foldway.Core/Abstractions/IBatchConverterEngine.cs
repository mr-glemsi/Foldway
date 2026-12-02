using Foldway.Core.Models;

namespace Foldway.Core.Abstractions;

public interface IBatchConverterEngine : IConverterEngine
{
    bool SupportsBatch(string targetExtension);

    Task<IReadOnlyList<ConversionResult>> ConvertBatchAsync(
        IReadOnlyList<ConversionRequest> requests,
        IProgress<(int Index, ConversionProgress Progress)>? progress,
        CancellationToken ct);
}
