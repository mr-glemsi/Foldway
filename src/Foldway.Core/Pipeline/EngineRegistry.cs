using Foldway.Core.Abstractions;

namespace Foldway.Core.Pipeline;

public readonly record struct FormatResolution(IConverterEngine? Engine, bool IsAvailable, string? MissingEngineId);

public sealed class EngineRegistry
{
    private readonly List<IConverterEngine> _engines = [];

    public void Register(IConverterEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engines.Add(engine);
    }

    public IReadOnlyList<IConverterEngine> Engines => _engines;

    public IConverterEngine? FindEngine(string sourceExtension, string targetExtension)
    {
        var src = NormalizeExtension(sourceExtension);
        var dst = NormalizeExtension(targetExtension);

        foreach (var engine in _engines)
        {
            if (engine.CanConvert(src, dst))
                return engine;
        }

        return null;
    }

    public IReadOnlyList<string> GetSupportedTargets(string sourceExtension)
    {
        var src = NormalizeExtension(sourceExtension);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var engine in _engines)
        {
            if (!engine.IsAvailable() || !engine.SupportedInputExtensions.Contains(src))
                continue;

            foreach (var dst in engine.SupportedOutputExtensions)
            {
                if (engine.CanConvert(src, dst))
                    targets.Add(dst);
            }
        }

        return targets.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public bool IsSupportedInput(string sourceExtension)
    {
        var src = NormalizeExtension(sourceExtension);
        return _engines.Any(e => e.IsAvailable() && e.SupportedInputExtensions.Contains(src));
    }

    public FormatResolution ResolveForFormatPair(string sourceExtension, string targetExtension)
    {
        var src = NormalizeExtension(sourceExtension);
        var dst = NormalizeExtension(targetExtension);

        foreach (var engine in _engines)
        {
            if (engine.CanConvert(src, dst))
                return new FormatResolution(engine, true, null);
        }

        foreach (var engine in _engines)
        {
            if (engine.SupportsFormatPair(src, dst))
                return new FormatResolution(engine, false, engine.GetRequiredDownloadableEngineId(src, dst));
        }

        return new FormatResolution(null, false, null);
    }

    public IReadOnlyList<string> GetAllSupportedInputExtensions()
    {
        var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var engine in _engines)
        {
            foreach (var src in engine.SupportedInputExtensions)
            {
                var normalizedSrc = NormalizeExtension(src);
                if (engine.SupportedOutputExtensions.Any(dst =>
                    engine.CanConvert(normalizedSrc, dst) || engine.SupportsFormatPair(normalizedSrc, dst)))
                {
                    inputs.Add(normalizedSrc);
                }
            }
        }

        return inputs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyList<string> GetAllTargetsForExtension(string sourceExtension)
    {
        var src = NormalizeExtension(sourceExtension);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var engine in _engines)
        {
            if (!engine.SupportedInputExtensions.Contains(src))
                continue;

            foreach (var dst in engine.SupportedOutputExtensions)
            {
                if (engine.CanConvert(src, dst) || engine.SupportsFormatPair(src, dst))
                    targets.Add(NormalizeExtension(dst));
            }
        }

        return targets.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string NormalizeExtension(string extension)
        => extension.Trim().TrimStart('.').ToLowerInvariant();
}
