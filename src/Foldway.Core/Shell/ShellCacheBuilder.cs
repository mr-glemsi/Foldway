using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Foldway.Core.Localization;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Foldway.Core.Settings;

namespace Foldway.Core.Shell;

public static partial class ShellCacheBuilder
{
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string GetDefaultCachePath()
        => Path.Combine(SettingsStore.GetDefaultAppDataDirectory(), "shell-cache.json");

    public static string GetCurrentUserPipeName()
        => $"Foldway.IPC.{GetCurrentUserSid()}";

    public static string GetCurrentUserSid()
    {
        if (!OperatingSystem.IsWindows())
            return SanitizeSidFallback(Environment.UserName);

        var tokenHandle = nint.Zero;
        var sidStringPtr = nint.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out tokenHandle))
                return SanitizeSidFallback(Environment.UserName);

            _ = GetTokenInformation(tokenHandle, TokenUserClass, nint.Zero, 0, out var needed);
            if (needed == 0)
                return SanitizeSidFallback(Environment.UserName);

            var buffer = new byte[needed];
            unsafe
            {
                fixed (byte* bufPtr = buffer)
                {
                    if (!GetTokenInformation(tokenHandle, TokenUserClass, (nint)bufPtr, needed, out _))
                        return SanitizeSidFallback(Environment.UserName);

                    var sidPtr = *(nint*)bufPtr;
                    if (sidPtr == nint.Zero || !ConvertSidToStringSidW(sidPtr, out sidStringPtr))
                        return SanitizeSidFallback(Environment.UserName);
                }
            }

            return Marshal.PtrToStringUni(sidStringPtr) ?? SanitizeSidFallback(Environment.UserName);
        }
        catch
        {
            return SanitizeSidFallback(Environment.UserName);
        }
        finally
        {
            if (sidStringPtr != nint.Zero)
                LocalFree(sidStringPtr);
            if (tokenHandle != nint.Zero)
                CloseHandle(tokenHandle);
        }
    }

    public static ShellCacheDocument Build(
        EngineRegistry registry,
        PresetRegistry presets,
        LocalizationService loc,
        string appExecutablePath,
        string? pipeName = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(presets);
        ArgumentNullException.ThrowIfNull(loc);

        var missingBadge = loc["shell.missing_badge"];
        var extensions = new Dictionary<string, List<ShellTargetEntry>>(StringComparer.OrdinalIgnoreCase);

        foreach (var srcExt in registry.GetAllSupportedInputExtensions())
        {
            var rawTargets = registry.GetAllTargetsForExtension(srcExt);
            var filteredTargets = DeduplicateTargets(rawTargets);
            var entries = new List<ShellTargetEntry>();

            foreach (var dstExt in filteredTargets)
            {
                var resolution = registry.ResolveForFormatPair(srcExt, dstExt);
                if (resolution.Engine is null)
                    continue;

                var engineId = resolution.MissingEngineId ?? resolution.Engine.Id;
                var available = resolution.IsAvailable;
                var isSameExtension = string.Equals(srcExt, dstExt, StringComparison.OrdinalIgnoreCase);

                var matchingPresets = presets.GetPresetsFor(resolution.Engine.Id, dstExt)
                    .Where(p => !string.Equals(p.Id, "pdf-split", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // Same-extension conversions require an explicit preset (e.g. mp4->discord/whatsapp, pdf->compress).
                if (!isSameExtension)
                {
                    var label = $"→ {dstExt.ToUpperInvariant()}";
                    if (!available)
                        label = $"{label} {missingBadge}";

                    entries.Add(new ShellTargetEntry
                    {
                        TargetExtension = dstExt,
                        PresetId = null,
                        Label = label,
                        EngineId = engineId,
                        IsEngineAvailable = available
                    });
                }

                // Expose high-value quick presets directly in the submenu for media, webp, and pdf.
                foreach (var preset in matchingPresets)
                {
                    if (!IsQuickShellPreset(preset.Id))
                        continue;
                    if (string.Equals(preset.Id, "pdf-compress", StringComparison.OrdinalIgnoreCase) && !isSameExtension)
                        continue;

                    var presetLabel = $"→ {dstExt.ToUpperInvariant()} ({loc[preset.NameKey]})";
                    if (!available)
                        presetLabel = $"{presetLabel} {missingBadge}";

                    entries.Add(new ShellTargetEntry
                    {
                        TargetExtension = dstExt,
                        PresetId = preset.Id,
                        Label = presetLabel,
                        EngineId = engineId,
                        IsEngineAvailable = available
                    });
                }
            }

            if (entries.Count > 0)
                extensions[srcExt] = entries;
        }

        return new ShellCacheDocument
        {
            SchemaVersion = 1,
            AppExecutablePath = appExecutablePath,
            PipeName = string.IsNullOrWhiteSpace(pipeName) ? GetCurrentUserPipeName() : pipeName,
            Language = loc.EffectiveLanguage,
            MenuTitle = loc["shell.menu_title"],
            MixedSelectionLabel = loc["shell.mixed_label"],
            OpenAppLabel = loc["shell.open_app"],
            MissingEngineBadge = missingBadge,
            Extensions = extensions
        };
    }

    public static void WriteAtomic(ShellCacheDocument document, string? cachePath = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var path = string.IsNullOrWhiteSpace(cachePath) ? GetDefaultCachePath() : cachePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(document, CoreJsonContext.Default.ShellCacheDocument);
        File.WriteAllText(tempPath, json, Utf8NoBom);
        File.Move(tempPath, path, overwrite: true);
    }

    private static bool IsQuickShellPreset(string presetId)
        => presetId is "discord-10mb-mp4" or "whatsapp-mp4" or "web-webp-80" or "pdf-compress";

    private static List<string> DeduplicateTargets(IReadOnlyList<string> rawTargets)
    {
        var set = new HashSet<string>(rawTargets, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(rawTargets.Count);

        foreach (var target in rawTargets)
        {
            if (string.Equals(target, "jpeg", StringComparison.OrdinalIgnoreCase) && set.Contains("jpg"))
                continue;
            if (string.Equals(target, "tif", StringComparison.OrdinalIgnoreCase) && set.Contains("tiff"))
                continue;
            if (string.Equals(target, "yml", StringComparison.OrdinalIgnoreCase) && set.Contains("yaml"))
                continue;
            if (string.Equals(target, "htm", StringComparison.OrdinalIgnoreCase) && set.Contains("html"))
                continue;
            if (string.Equals(target, "markdown", StringComparison.OrdinalIgnoreCase) && set.Contains("md"))
                continue;
            if (string.Equals(target, "latex", StringComparison.OrdinalIgnoreCase) && set.Contains("tex"))
                continue;
            if (string.Equals(target, "ndjson", StringComparison.OrdinalIgnoreCase) && set.Contains("jsonl"))
                continue;

            result.Add(target);
        }

        return result;
    }

    private static string SanitizeSidFallback(string user)
    {
        var sb = new StringBuilder(user.Length);
        foreach (var ch in user)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        return sb.Length > 0 ? sb.ToString() : "default";
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint hMem);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        nint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertSidToStringSidW(nint sid, out nint stringSid);
}
