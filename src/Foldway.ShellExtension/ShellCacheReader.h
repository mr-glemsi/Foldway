#pragma once

#include <windows.h>
#include <shobjidl.h>
#include <string>
#include <unordered_map>
#include <vector>

namespace foldway::shell {

struct ShellTarget {
    std::wstring targetExtension;
    std::wstring presetId;
    std::wstring label;
    std::wstring engineId;
    bool isEngineAvailable = false;
};

struct ShellCache {
    int schemaVersion = 1;
    std::wstring appExecutablePath;
    std::wstring pipeName;
    std::wstring language = L"en";
    std::wstring menuTitle = L"Foldway";
    std::wstring mixedSelectionLabel = L"Convert Files...";
    std::wstring openAppLabel = L"Open Foldway";
    std::wstring missingEngineBadge = L"(Download)";
    std::unordered_map<std::wstring, std::vector<ShellTarget>> extensions;
};

enum class SelectionKind {
    Hidden = 0,
    Homogeneous = 1,
    Mixed = 2
};

struct SelectionAnalysis {
    SelectionKind kind = SelectionKind::Hidden;
    std::vector<std::wstring> files;
    std::vector<ShellTarget> targets;
    std::wstring menuTitle = L"Foldway";
    std::wstring mixedLabel = L"Convert Files...";
    std::wstring appExecutablePath;
    std::wstring pipeName;
};

class ShellCacheReader {
public:
    static ShellCacheReader& Instance();

    ShellCache GetSnapshot();
    SelectionAnalysis AnalyzeSelection(IShellItemArray* items);
    static std::wstring ResolveDefaultCachePath();

private:
    ShellCacheReader() = default;

    SRWLOCK _lock = SRWLOCK_INIT;
    ShellCache _cached;
    std::wstring _cachedPath;
    FILETIME _lastWriteTime{};
    DWORD _lastSizeLow = 0;
    DWORD _lastSizeHigh = 0;
    bool _hasCache = false;
};

} // namespace foldway::shell
