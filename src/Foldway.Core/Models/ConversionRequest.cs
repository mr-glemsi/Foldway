namespace Foldway.Core.Models;

public sealed record ConversionRequest(
    string InputPath,
    string OutputPath,
    string SourceExtension,
    string TargetExtension,
    string? PresetId = null,
    IReadOnlyDictionary<string, string>? Options = null);
