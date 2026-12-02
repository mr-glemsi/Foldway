using Foldway.Core.Models;

namespace Foldway.Core.Pipeline;

public sealed class PresetRegistry
{
    private readonly List<PresetDefinition> _presets = [];

    public PresetRegistry()
    {
        RegisterDefaults();
    }

    public IReadOnlyList<PresetDefinition> Presets => _presets;

    public IReadOnlyList<PresetDefinition> GetPresetsFor(string engineId, string targetExtension)
    {
        var dst = EngineRegistry.NormalizeExtension(targetExtension);
        return _presets
            .Where(p => string.Equals(p.EngineId, engineId, StringComparison.OrdinalIgnoreCase) &&
                        (p.TargetExtension == "*" || string.Equals(p.TargetExtension, dst, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    public PresetDefinition? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        return _presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private void RegisterDefaults()
    {
        _presets.Add(new PresetDefinition(
            "data-pretty",
            "preset.data_pretty",
            "native-data",
            "*",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["pretty"] = "true" }));

        _presets.Add(new PresetDefinition(
            "data-compact",
            "preset.data_compact",
            "native-data",
            "*",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["pretty"] = "false" }));

        _presets.Add(new PresetDefinition(
            "archive-fast",
            "preset.archive_fast",
            "7zip",
            "*",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["compressionLevel"] = "1" }));

        _presets.Add(new PresetDefinition(
            "archive-normal",
            "preset.archive_normal",
            "7zip",
            "*",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["compressionLevel"] = "5" }));

        _presets.Add(new PresetDefinition(
            "archive-ultra",
            "preset.archive_ultra",
            "7zip",
            "*",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["compressionLevel"] = "9" }));

        _presets.Add(new PresetDefinition(
            "discord-10mb-mp4",
            "preset.discord_10mb",
            "ffmpeg",
            "mp4",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["presetMode"] = "discord-10mb" }));

        _presets.Add(new PresetDefinition(
            "whatsapp-mp4",
            "preset.whatsapp_mp4",
            "ffmpeg",
            "mp4",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["presetMode"] = "whatsapp" }));

        _presets.Add(new PresetDefinition(
            "web-webp-80",
            "preset.web_webp_80",
            "libvips",
            "webp",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["quality"] = "80",
                ["strip"] = "true"
            }));

        _presets.Add(new PresetDefinition(
            "pdf-compress",
            "preset.pdf_compress",
            "qpdf",
            "pdf",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["pdfOperation"] = "compress"
            }));

        _presets.Add(new PresetDefinition(
            "pdf-split",
            "preset.pdf_split",
            "qpdf",
            "pdf",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["pdfOperation"] = "split"
            }));
    }
}
