using System.Text.Json;
using Foldway.Core.Models;

namespace Foldway.Core.Settings;

public sealed class SettingsStore
{
    private readonly string _settingsPath;

    public SettingsStore(string? settingsPath = null)
    {
        _settingsPath = settingsPath ?? GetDefaultSettingsPath();
    }

    public static string GetDefaultAppDataDirectory()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Foldway");

    public static string GetDefaultSettingsPath()
        => Path.Combine(GetDefaultAppDataDirectory(), "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            var json = File.ReadAllText(_settingsPath);
            var loaded = JsonSerializer.Deserialize(json, CoreJsonContext.Default.AppSettings);
            if (loaded is null)
                return new AppSettings();

            loaded.CpuConcurrency = Math.Clamp(loaded.CpuConcurrency, 1, 16);
            loaded.GpuConcurrency = Math.Clamp(loaded.GpuConcurrency, 1, 2);
            loaded.ManualEnginePaths ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return loaded;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = _settingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, CoreJsonContext.Default.AppSettings);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsPath, overwrite: true);
    }
}
