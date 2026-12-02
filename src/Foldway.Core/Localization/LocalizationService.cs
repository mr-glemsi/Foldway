using System.Globalization;
using System.Text.Json;
using Foldway.Core.Models;

namespace Foldway.Core.Localization;

public sealed class LocalizationService
{
    private readonly string _localesDirectory;
    private Dictionary<string, string> _fallback = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _active = new(StringComparer.OrdinalIgnoreCase);

    public LocalizationService(string? localesDirectory = null)
    {
        _localesDirectory = localesDirectory ?? ResolveDefaultLocalesDirectory();
        LoadBaseline();
        SetLanguage("auto");
    }

    public string CurrentLanguageSetting { get; private set; } = "auto";
    public string EffectiveLanguage { get; private set; } = "en";

    public IReadOnlyList<string> AvailableLanguages => DiscoverLanguages();

    public event Action? LanguageChanged;

    public string this[string key]
    {
        get
        {
            if (_active.TryGetValue(key, out var val))
                return val;
            if (_fallback.TryGetValue(key, out var fb))
                return fb;
            return key;
        }
    }

    public string Format(string key, params object[] args)
    {
        var template = this[key];
        return args.Length == 0 ? template : string.Format(CultureInfo.CurrentCulture, template, args);
    }

    public void SetLanguage(string languageCode, CultureInfo? systemCulture = null)
    {
        CurrentLanguageSetting = string.IsNullOrWhiteSpace(languageCode) ? "auto" : languageCode.Trim().ToLowerInvariant();
        var resolved = CurrentLanguageSetting == "auto"
            ? ResolveSystemLanguage(systemCulture)
            : CurrentLanguageSetting;

        if (!TryLoadLocale(resolved, out var dict))
        {
            var dashIndex = resolved.IndexOf('-');
            if (dashIndex > 0 && TryLoadLocale(resolved[..dashIndex], out var baseDict))
            {
                resolved = resolved[..dashIndex];
                dict = baseDict;
            }
            else
            {
                resolved = "en";
                dict = new Dictionary<string, string>(_fallback, StringComparer.OrdinalIgnoreCase);
            }
        }

        EffectiveLanguage = resolved;
        _active = dict;
        LanguageChanged?.Invoke();
    }

    private void LoadBaseline()
    {
        if (TryLoadLocale("en", out var en))
            _fallback = en;
    }

    private bool TryLoadLocale(string code, out Dictionary<string, string> strings)
    {
        var path = Path.Combine(_localesDirectory, $"{code}.json");
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                var parsed = JsonSerializer.Deserialize(json, CoreJsonContext.Default.DictionaryStringString);
                if (parsed is not null)
                {
                    strings = new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
                    return true;
                }
            }
            catch
            {
                // Fall through to false so baseline fallback is used cleanly.
            }
        }

        strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return false;
    }

    private IReadOnlyList<string> DiscoverLanguages()
    {
        if (!Directory.Exists(_localesDirectory))
            return ["en"];

        return Directory.EnumerateFiles(_localesDirectory, "*.json")
            .Select(p => Path.GetFileNameWithoutExtension(p).ToLowerInvariant())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    private static string ResolveSystemLanguage(CultureInfo? systemCulture = null)
    {
        var iso = (systemCulture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName;
        return string.IsNullOrWhiteSpace(iso) ? "en" : iso.ToLowerInvariant();
    }

    private static string ResolveDefaultLocalesDirectory()
    {
        var nextToExe = Path.Combine(AppContext.BaseDirectory, "locales");
        if (Directory.Exists(nextToExe))
            return nextToExe;

        return Path.Combine(Directory.GetCurrentDirectory(), "locales");
    }
}
