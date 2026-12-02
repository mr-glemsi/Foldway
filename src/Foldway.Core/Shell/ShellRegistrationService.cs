using System.Runtime.InteropServices;
using Foldway.Core.Pipeline;

namespace Foldway.Core.Shell;

public readonly record struct ContextMenuDetectionResult(
    int OsBuild,
    bool IsWindows11,
    bool HasWin11ClassicOverride,
    bool RecommendModern,
    bool RecommendClassic);

public static partial class ShellRegistrationService
{
    public const string ShellExtensionClsid = "{D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}";
    public const string SparsePackageName = "Foldway.ShellContext";
    public const int Windows11MinBuild = 22000;
    public const string Win11ClassicOverrideSubKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32";

    private const string ClassicShellKey = @"Software\Classes\*\shell\Foldway";
    private const string ClsidKey = @"Software\Classes\CLSID\" + ShellExtensionClsid;
    private const string InprocKey = ClsidKey + @"\InprocServer32";

    private static readonly nint HkeyCurrentUser = unchecked((nint)0x80000001);
    private const uint KeyRead = 0x20019;
    private const uint KeyWrite = 0x20006;
    private const uint RegSz = 1;
    private const uint RrfRtRegSz = 0x00000002;

    public static ContextMenuDetectionResult DetermineContextMenuRecommendation(int osBuild, bool hasWin11ClassicOverride)
    {
        var isWin11 = osBuild >= Windows11MinBuild;
        if (!isWin11)
            return new ContextMenuDetectionResult(osBuild, false, hasWin11ClassicOverride, RecommendModern: false, RecommendClassic: true);

        if (hasWin11ClassicOverride)
            return new ContextMenuDetectionResult(osBuild, true, true, RecommendModern: false, RecommendClassic: true);

        return new ContextMenuDetectionResult(osBuild, true, false, RecommendModern: true, RecommendClassic: false);
    }

    public static ContextMenuDetectionResult DetectContextMenuEnvironment()
    {
        if (!OperatingSystem.IsWindows())
            return DetermineContextMenuRecommendation(0, false);

        var build = Environment.OSVersion.Version.Build;
        var hasClassicOverride = RegistryKeyExists(HkeyCurrentUser, Win11ClassicOverrideSubKey);
        return DetermineContextMenuRecommendation(build, hasClassicOverride);
    }

    public static async Task<(bool ClassicActive, bool ModernActive, string? Message)> ApplyRecommendedContextMenuAsync(
        string? baseDir = null,
        CancellationToken ct = default)
    {
        var detection = DetectContextMenuEnvironment();
        string? message = null;

        if (detection.RecommendModern)
        {
            var msix = FindSparseMsix(baseDir);
            if (msix is not null)
            {
                var externalDir = string.IsNullOrWhiteSpace(baseDir)
                    ? (Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory)
                    : baseDir;
                var (_, msg) = await RegisterWin11SparsePackageAsync(msix, externalDir, ct).ConfigureAwait(false);
                message = msg;
            }
        }
        else if (detection.RecommendClassic)
        {
            var dll = FindShellExtensionDll(baseDir);
            if (dll is not null)
            {
                var (_, msg) = RegisterClassicContextMenu(dll);
                message = msg;
            }
        }

        var classicActive = IsClassicContextMenuRegistered(out _);
        var modernActive = detection.IsWindows11 && await IsWin11SparsePackageRegisteredAsync(ct).ConfigureAwait(false);
        return (classicActive, modernActive, message);
    }

    public static string? FindShellExtensionDll(string? baseDir = null)
    {
        var root = string.IsNullOrWhiteSpace(baseDir) ? AppContext.BaseDirectory : baseDir;
        var candidate = Path.Combine(root, "Foldway.ShellExtension.dll");
        return File.Exists(candidate) ? candidate : null;
    }

    public static string? FindSparseMsix(string? baseDir = null)
    {
        var root = string.IsNullOrWhiteSpace(baseDir) ? AppContext.BaseDirectory : baseDir;
        string[] candidates =
        [
            Path.Combine(root, "Foldway.Sparse.msix"),
            Path.Combine(root, "sparse", "Foldway.Sparse.msix"),
            Path.GetFullPath(Path.Combine(root, "..", "..", "installer", "sparse", "Foldway.Sparse.msix"))
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool IsClassicContextMenuRegistered(out string? registeredDllPath)
    {
        registeredDllPath = null;
        if (!OperatingSystem.IsWindows())
            return false;

        var handler = ReadRegistryString(HkeyCurrentUser, ClassicShellKey, "ExplorerCommandHandler");
        var dll = ReadRegistryString(HkeyCurrentUser, InprocKey, null);
        registeredDllPath = dll;

        return string.Equals(handler, ShellExtensionClsid, StringComparison.OrdinalIgnoreCase) &&
               !string.IsNullOrWhiteSpace(dll) &&
               File.Exists(dll);
    }

    public static (bool Success, string Message) RegisterClassicContextMenu(string shellExtensionDllPath)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows only.");

        var fullDll = Path.GetFullPath(shellExtensionDllPath);
        if (!File.Exists(fullDll))
            return (false, $"DLL not found: {fullDll}");

        try
        {
            SetRegistryString(HkeyCurrentUser, ClsidKey, null, "Foldway Shell Extension");
            SetRegistryString(HkeyCurrentUser, InprocKey, null, fullDll);
            SetRegistryString(HkeyCurrentUser, InprocKey, "ThreadingModel", "Apartment");

            SetRegistryString(HkeyCurrentUser, ClassicShellKey, "ExplorerCommandHandler", ShellExtensionClsid);
            SetRegistryString(HkeyCurrentUser, ClassicShellKey, "MultiSelectModel", "Player");

            var dllDir = Path.GetDirectoryName(fullDll);
            if (!string.IsNullOrEmpty(dllDir))
            {
                var icoPath = Path.Combine(dllDir, "assets", "foldway.ico");
                var exePath = Path.Combine(dllDir, "Foldway.App.exe");
                var iconLocation = File.Exists(icoPath)
                    ? $"{icoPath},0"
                    : (File.Exists(exePath) ? $"{exePath},0" : null);

                if (iconLocation is not null)
                    SetRegistryString(HkeyCurrentUser, ClassicShellKey, "Icon", iconLocation);
            }

            return (true, "Classic context menu registered.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Success, string Message) UnregisterClassicContextMenu()
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows only.");

        try
        {
            _ = RegDeleteTreeW(HkeyCurrentUser, ClassicShellKey);
            _ = RegDeleteTreeW(HkeyCurrentUser, ClsidKey);
            return (true, "Classic context menu removed.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<bool> IsWin11SparsePackageRegisteredAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var runner = new JobObjectProcessRunner();
        var res = await runner.RunAsync(
            "powershell.exe",
            [
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                $"if (Get-AppxPackage -Name '{SparsePackageName}' -ErrorAction SilentlyContinue) {{ 'FOUND' }}"
            ],
            captureStdOut: true,
            ct: ct).ConfigureAwait(false);

        return res.ExitCode == 0 && res.StandardOutput.Contains("FOUND", StringComparison.Ordinal);
    }

    public static async Task<(bool Success, string Message)> RegisterWin11SparsePackageAsync(
        string msixPath,
        string externalLocation,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows only.");

        var fullMsix = Path.GetFullPath(msixPath);
        var fullExternal = Path.GetFullPath(externalLocation).TrimEnd('\\');
        if (!File.Exists(fullMsix))
            return (false, $"Sparse MSIX not found: {fullMsix}");

        var escapedMsix = EscapePowerShellSingleQuote(fullMsix);
        var escapedExt = EscapePowerShellSingleQuote(fullExternal);
        var runner = new JobObjectProcessRunner();
        var res = await runner.RunAsync(
            "powershell.exe",
            [
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                $"Add-AppxPackage -Path '{escapedMsix}' -ExternalLocation '{escapedExt}' -ForceApplicationShutdown"
            ],
            captureStdOut: true,
            ct: ct).ConfigureAwait(false);

        if (res.ExitCode == 0)
            return (true, "Windows 11 Sparse Package registered.");

        var err = string.IsNullOrWhiteSpace(res.StandardError) ? res.StandardOutput : res.StandardError;
        return (false, string.IsNullOrWhiteSpace(err) ? $"Add-AppxPackage exited with {res.ExitCode}." : err.Trim());
    }

    public static async Task<(bool Success, string Message)> UnregisterWin11SparsePackageAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows only.");

        var runner = new JobObjectProcessRunner();
        var res = await runner.RunAsync(
            "powershell.exe",
            [
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                $"Get-AppxPackage -Name '{SparsePackageName}' | Remove-AppxPackage"
            ],
            captureStdOut: true,
            ct: ct).ConfigureAwait(false);

        return res.ExitCode == 0
            ? (true, "Windows 11 Sparse Package removed.")
            : (false, string.IsNullOrWhiteSpace(res.StandardError) ? $"Exit {res.ExitCode}" : res.StandardError.Trim());
    }

    private static string EscapePowerShellSingleQuote(string value)
        => value.Replace("'", "''", StringComparison.Ordinal);

    private static void SetRegistryString(nint rootKey, string subKey, string? valueName, string value)
    {
        var status = RegCreateKeyExW(rootKey, subKey, 0, null, 0, KeyWrite, nint.Zero, out var keyHandle, out _);
        if (status != 0)
            throw new InvalidOperationException($"RegCreateKeyExW failed for '{subKey}' with {status}.");

        try
        {
            var data = value + '\0';
            var byteCount = (uint)(data.Length * 2);
            unsafe
            {
                fixed (char* ptr = data)
                {
                    status = RegSetValueExW(keyHandle, valueName, 0, RegSz, (nint)ptr, byteCount);
                }
            }

            if (status != 0)
                throw new InvalidOperationException($"RegSetValueExW failed for '{subKey}\\{valueName}' with {status}.");
        }
        finally
        {
            _ = RegCloseKey(keyHandle);
        }
    }

    private static bool RegistryKeyExists(nint rootKey, string subKey)
    {
        var status = RegOpenKeyExW(rootKey, subKey, 0, KeyRead, out var keyHandle);
        if (status != 0)
            return false;

        _ = RegCloseKey(keyHandle);
        return true;
    }

    private static string? ReadRegistryString(nint rootKey, string subKey, string? valueName)
    {
        uint sizeBytes = 0;
        var status = RegGetValueW(rootKey, subKey, valueName, RrfRtRegSz, out _, nint.Zero, ref sizeBytes);
        if (status != 0 || sizeBytes == 0)
            return null;

        var charCount = (int)(sizeBytes / 2);
        var buffer = new char[charCount];
        unsafe
        {
            fixed (char* ptr = buffer)
            {
                status = RegGetValueW(rootKey, subKey, valueName, RrfRtRegSz, out _, (nint)ptr, ref sizeBytes);
            }
        }

        return status == 0 ? new string(buffer).TrimEnd('\0') : null;
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegCreateKeyExW(
        nint hKey,
        string lpSubKey,
        uint reserved,
        string? lpClass,
        uint dwOptions,
        uint samDesired,
        nint lpSecurityAttributes,
        out nint phkResult,
        out uint lpdwDisposition);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegSetValueExW(
        nint hKey,
        string? lpValueName,
        uint reserved,
        uint dwType,
        nint lpData,
        uint cbData);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegDeleteTreeW(nint hKey, string? lpSubKey);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegGetValueW(
        nint hkey,
        string lpSubKey,
        string? lpValue,
        uint dwFlags,
        out uint pdwType,
        nint pvData,
        ref uint pcbData);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegOpenKeyExW(
        nint hKey,
        string lpSubKey,
        uint ulOptions,
        uint samDesired,
        out nint phkResult);

    [LibraryImport("advapi32.dll")]
    private static partial int RegCloseKey(nint hKey);
}
