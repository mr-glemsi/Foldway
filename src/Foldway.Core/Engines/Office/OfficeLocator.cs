using System.Runtime.InteropServices;
using Foldway.Core.Models;

namespace Foldway.Core.Engines.Office;

public sealed record OfficeInstallationInfo(
    string? WinWordPath,
    string? PowerPointPath,
    string? ExcelPath,
    string? LibreOfficePath)
{
    public bool HasMsOffice => WinWordPath is not null || PowerPointPath is not null || ExcelPath is not null;
    public bool HasLibreOffice => LibreOfficePath is not null;
    public bool HasAny => HasMsOffice || HasLibreOffice;

    public string? GetPrimaryExecutable()
        => LibreOfficePath ?? WinWordPath ?? PowerPointPath ?? ExcelPath;

    public string GetSummary()
    {
        List<string> parts = [];
        if (WinWordPath is not null) parts.Add("Word");
        if (PowerPointPath is not null) parts.Add("PowerPoint");
        if (ExcelPath is not null) parts.Add("Excel");
        if (LibreOfficePath is not null) parts.Add("LibreOffice");
        return string.Join(" · ", parts);
    }
}

public static partial class OfficeLocator
{
    private static readonly nint HkeyLocalMachine = unchecked((nint)0x80000002);
    private static readonly nint HkeyCurrentUser = unchecked((nint)0x80000001);
    private const uint RrfRtRegSz = 0x00000002;

    public static OfficeInstallationInfo Locate(AppSettings? settings = null)
    {
        string? manualWord = null;
        string? manualPpt = null;
        string? manualExcel = null;
        string? manualLibre = null;

        if (settings?.ManualEnginePaths is not null)
        {
            if (TryGetValidFile(settings.ManualEnginePaths, "office", out var genericManual))
            {
                var fileName = Path.GetFileName(genericManual).ToLowerInvariant();
                switch (fileName)
                {
                    case "winword.exe": manualWord = genericManual; break;
                    case "powerpnt.exe": manualPpt = genericManual; break;
                    case "excel.exe": manualExcel = genericManual; break;
                    case "soffice.exe": manualLibre = genericManual; break;
                }
            }

            if (TryGetValidFile(settings.ManualEnginePaths, "winword", out var w)) manualWord = w;
            if (TryGetValidFile(settings.ManualEnginePaths, "powerpnt", out var p)) manualPpt = p;
            if (TryGetValidFile(settings.ManualEnginePaths, "excel", out var x)) manualExcel = x;
            if (TryGetValidFile(settings.ManualEnginePaths, "soffice", out var s)) manualLibre = s;
        }

        var winWord = manualWord ?? FindExecutable(
            "winword.exe",
            [
                @"Microsoft Office\root\Office16\WINWORD.EXE",
                @"Microsoft Office\Office16\WINWORD.EXE",
                @"Microsoft Office\Office15\WINWORD.EXE"
            ]);

        var powerPoint = manualPpt ?? FindExecutable(
            "powerpnt.exe",
            [
                @"Microsoft Office\root\Office16\POWERPNT.EXE",
                @"Microsoft Office\Office16\POWERPNT.EXE",
                @"Microsoft Office\Office15\POWERPNT.EXE"
            ]);

        var excel = manualExcel ?? FindExecutable(
            "excel.exe",
            [
                @"Microsoft Office\root\Office16\EXCEL.EXE",
                @"Microsoft Office\Office16\EXCEL.EXE",
                @"Microsoft Office\Office15\EXCEL.EXE"
            ]);

        var libreOffice = manualLibre ?? FindLibreOfficeExecutable();

        return new OfficeInstallationInfo(winWord, powerPoint, excel, libreOffice);
    }

    private static bool TryGetValidFile(IDictionary<string, string> map, string key, out string path)
    {
        if (map.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw) && File.Exists(raw))
        {
            path = raw;
            return true;
        }

        path = string.Empty;
        return false;
    }

    private static string? FindLibreOfficeExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            var unoPath = ReadRegistryString(HkeyLocalMachine, @"SOFTWARE\LibreOffice\UNO\InstallPath", null)
                          ?? ReadRegistryString(HkeyLocalMachine, @"SOFTWARE\WOW6432Node\LibreOffice\UNO\InstallPath", null);
            if (!string.IsNullOrWhiteSpace(unoPath))
            {
                var candidate = Path.Combine(unoPath.Trim(), "soffice.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        var found = FindExecutable(
            "soffice.exe",
            [
                @"LibreOffice\program\soffice.exe",
                @"LibreOffice 24\program\soffice.exe",
                @"LibreOffice 7\program\soffice.exe"
            ]);

        if (found is not null)
            return found;

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(segment.Trim(), "soffice.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static string? FindExecutable(string appPathExeName, string[] relativeProgramFilesPaths)
    {
        if (OperatingSystem.IsWindows())
        {
            string[] appPathSubKeys =
            [
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{appPathExeName}",
                $@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\{appPathExeName}"
            ];

            foreach (var subKey in appPathSubKeys)
            {
                var regPath = ReadRegistryString(HkeyLocalMachine, subKey, null)
                              ?? ReadRegistryString(HkeyCurrentUser, subKey, null);
                if (!string.IsNullOrWhiteSpace(regPath))
                {
                    var trimmed = regPath.Trim().Trim('"');
                    if (File.Exists(trimmed))
                        return trimmed;
                }
            }
        }

        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        ];

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            foreach (var rel in relativeProgramFilesPaths)
            {
                var candidate = Path.Combine(root, rel);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static string? ReadRegistryString(nint rootKey, string subKey, string? valueName)
    {
        if (!OperatingSystem.IsWindows())
            return null;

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

        if (status != 0)
            return null;

        return new string(buffer).TrimEnd('\0');
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegGetValueW(
        nint hkey,
        string lpSubKey,
        string? lpValue,
        uint dwFlags,
        out uint pdwType,
        nint pvData,
        ref uint pcbData);
}
