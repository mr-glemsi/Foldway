namespace Foldway.Core.Shell;

public sealed class ShellCacheDocument
{
    public int SchemaVersion { get; set; } = 1;
    public string AppExecutablePath { get; set; } = string.Empty;
    public string PipeName { get; set; } = string.Empty;
    public string Language { get; set; } = "en";
    public string MenuTitle { get; set; } = "Foldway";
    public string MixedSelectionLabel { get; set; } = "Convert Files...";
    public string OpenAppLabel { get; set; } = "Open Foldway";
    public string MissingEngineBadge { get; set; } = "(Download)";
    public Dictionary<string, List<ShellTargetEntry>> Extensions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ShellTargetEntry
{
    public string TargetExtension { get; set; } = string.Empty;
    public string? PresetId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string EngineId { get; set; } = string.Empty;
    public bool IsEngineAvailable { get; set; }
}

public sealed class ShellIpcMessage
{
    public string Command { get; set; } = "open";
    public List<string> Files { get; set; } = [];
    public string? TargetExtension { get; set; }
    public string? PresetId { get; set; }
    public long TimestampMs { get; set; }
}
