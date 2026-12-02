namespace Foldway.Core.Models;

public sealed record PresetDefinition(
    string Id,
    string NameKey,
    string EngineId,
    string TargetExtension,
    IReadOnlyDictionary<string, string> Options);
