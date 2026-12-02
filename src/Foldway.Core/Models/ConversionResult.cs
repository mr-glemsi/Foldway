namespace Foldway.Core.Models;

public sealed record ConversionResult(
    bool Success,
    string? OutputPath,
    string? ErrorMessage = null,
    TimeSpan Elapsed = default,
    long OutputBytes = 0);
