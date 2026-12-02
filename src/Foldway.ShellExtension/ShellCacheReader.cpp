#include "ShellCacheReader.h"

#include <shlobj.h>
#include <shlwapi.h>
#include <algorithm>
#include <cctype>
#include <cstdlib>
#include <string_view>

namespace foldway::shell {

namespace {

std::wstring Utf8ToWide(std::string_view utf8) {
    if (utf8.empty()) return {};
    int needed = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    if (needed <= 0) return {};
    std::wstring wide(static_cast<size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), wide.data(), needed);
    return wide;
}

std::wstring ToLowerAscii(std::wstring_view text) {
    std::wstring out;
    out.reserve(text.size());
    for (wchar_t ch : text) {
        if (ch >= L'A' && ch <= L'Z') {
            out.push_back(static_cast<wchar_t>(ch - L'A' + L'a'));
        } else {
            out.push_back(ch);
        }
    }
    return out;
}

void AppendCodePointUtf8(uint32_t cp, std::string& out) {
    if (cp <= 0x7F) {
        out.push_back(static_cast<char>(cp));
    } else if (cp <= 0x7FF) {
        out.push_back(static_cast<char>(0xC0 | ((cp >> 6) & 0x1F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0xFFFF) {
        out.push_back(static_cast<char>(0xE0 | ((cp >> 12) & 0x0F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0x10FFFF) {
        out.push_back(static_cast<char>(0xF0 | ((cp >> 18) & 0x07)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
}

class JsonCursor {
public:
    explicit JsonCursor(std::string_view src) : _s(src) {}

    void SkipWs() {
        while (_pos < _s.size()) {
            char c = _s[_pos];
            if (c == ' ' || c == '\t' || c == '\r' || c == '\n') {
                ++_pos;
            } else {
                break;
            }
        }
    }

    bool Peek(char expected) {
        SkipWs();
        return _pos < _s.size() && _s[_pos] == expected;
    }

    bool Consume(char expected) {
        SkipWs();
        if (_pos < _s.size() && _s[_pos] == expected) {
            ++_pos;
            return true;
        }
        return false;
    }

    bool ParseString(std::string& out) {
        SkipWs();
        if (_pos >= _s.size() || _s[_pos] != '"') return false;
        ++_pos;
        out.clear();

        while (_pos < _s.size()) {
            char c = _s[_pos++];
            if (c == '"') return true;
            if (c != '\\') {
                out.push_back(c);
                continue;
            }
            if (_pos >= _s.size()) return false;
            char esc = _s[_pos++];
            switch (esc) {
                case '"': out.push_back('"'); break;
                case '\\': out.push_back('\\'); break;
                case '/': out.push_back('/'); break;
                case 'b': out.push_back('\b'); break;
                case 'f': out.push_back('\f'); break;
                case 'n': out.push_back('\n'); break;
                case 'r': out.push_back('\r'); break;
                case 't': out.push_back('\t'); break;
                case 'u': {
                    uint32_t code = 0;
                    if (!ParseHex4(code)) return false;
                    if (code >= 0xD800 && code <= 0xDBFF) {
                        if (_pos + 6 <= _s.size() && _s[_pos] == '\\' && _s[_pos + 1] == 'u') {
                            _pos += 2;
                            uint32_t low = 0;
                            if (!ParseHex4(low)) return false;
                            if (low >= 0xDC00 && low <= 0xDFFF) {
                                code = 0x10000 + (((code - 0xD800) << 10) | (low - 0xDC00));
                            }
                        }
                    }
                    AppendCodePointUtf8(code, out);
                    break;
                }
                default:
                    return false;
            }
        }
        return false;
    }

    bool ParseBool(bool& out) {
        SkipWs();
        if (_s.substr(_pos).starts_with("true")) {
            _pos += 4;
            out = true;
            return true;
        }
        if (_s.substr(_pos).starts_with("false")) {
            _pos += 5;
            out = false;
            return true;
        }
        return false;
    }

    bool ParseInt(int& out) {
        SkipWs();
        if (_pos >= _s.size()) return false;
        size_t start = _pos;
        if (_s[_pos] == '-') ++_pos;
        if (_pos >= _s.size() || !std::isdigit(static_cast<unsigned char>(_s[_pos]))) return false;
        while (_pos < _s.size() && std::isdigit(static_cast<unsigned char>(_s[_pos]))) ++_pos;
        out = std::atoi(std::string(_s.substr(start, _pos - start)).c_str());
        return true;
    }

    bool SkipValue() {
        SkipWs();
        if (_pos >= _s.size()) return false;
        char c = _s[_pos];
        if (c == '"') {
            std::string dummy;
            return ParseString(dummy);
        }
        if (c == '{') {
            ++_pos;
            if (Consume('}')) return true;
            while (true) {
                std::string k;
                if (!ParseString(k) || !Consume(':') || !SkipValue()) return false;
                if (Consume('}')) return true;
                if (!Consume(',')) return false;
            }
        }
        if (c == '[') {
            ++_pos;
            if (Consume(']')) return true;
            while (true) {
                if (!SkipValue()) return false;
                if (Consume(']')) return true;
                if (!Consume(',')) return false;
            }
        }
        if (_s.substr(_pos).starts_with("true")) { _pos += 4; return true; }
        if (_s.substr(_pos).starts_with("false")) { _pos += 5; return true; }
        if (_s.substr(_pos).starts_with("null")) { _pos += 4; return true; }

        size_t start = _pos;
        while (_pos < _s.size()) {
            char n = _s[_pos];
            if (std::isdigit(static_cast<unsigned char>(n)) || n == '-' || n == '+' || n == '.' || n == 'e' || n == 'E') {
                ++_pos;
            } else {
                break;
            }
        }
        return _pos > start;
    }

private:
    bool ParseHex4(uint32_t& value) {
        if (_pos + 4 > _s.size()) return false;
        value = 0;
        for (int i = 0; i < 4; ++i) {
            char h = _s[_pos++];
            value <<= 4;
            if (h >= '0' && h <= '9') value |= static_cast<uint32_t>(h - '0');
            else if (h >= 'a' && h <= 'f') value |= static_cast<uint32_t>(h - 'a' + 10);
            else if (h >= 'A' && h <= 'F') value |= static_cast<uint32_t>(h - 'A' + 10);
            else return false;
        }
        return true;
    }

    std::string_view _s;
    size_t _pos = 0;
};

bool ParseTargetEntry(JsonCursor& cur, ShellTarget& target) {
    if (!cur.Consume('{')) return false;
    if (cur.Consume('}')) return true;

    std::string key;
    std::string val;
    while (true) {
        if (!cur.ParseString(key) || !cur.Consume(':')) return false;
        if (key == "targetExtension") {
            if (!cur.ParseString(val)) return false;
            target.targetExtension = ToLowerAscii(Utf8ToWide(val));
        } else if (key == "presetId") {
            if (cur.Peek('n')) {
                if (!cur.SkipValue()) return false;
                target.presetId.clear();
            } else {
                if (!cur.ParseString(val)) return false;
                target.presetId = Utf8ToWide(val);
            }
        } else if (key == "label") {
            if (!cur.ParseString(val)) return false;
            target.label = Utf8ToWide(val);
        } else if (key == "engineId") {
            if (!cur.ParseString(val)) return false;
            target.engineId = Utf8ToWide(val);
        } else if (key == "isEngineAvailable") {
            if (!cur.ParseBool(target.isEngineAvailable)) return false;
        } else {
            if (!cur.SkipValue()) return false;
        }

        if (cur.Consume('}')) return true;
        if (!cur.Consume(',')) return false;
    }
}

bool ParseExtensionsMap(JsonCursor& cur, std::unordered_map<std::wstring, std::vector<ShellTarget>>& map) {
    if (!cur.Consume('{')) return false;
    if (cur.Consume('}')) return true;

    std::string extKey;
    while (true) {
        if (!cur.ParseString(extKey) || !cur.Consume(':') || !cur.Consume('[')) return false;
        std::vector<ShellTarget> targets;
        if (!cur.Consume(']')) {
            while (true) {
                ShellTarget t;
                if (!ParseTargetEntry(cur, t)) return false;
                if (!t.targetExtension.empty()) targets.push_back(std::move(t));
                if (cur.Consume(']')) break;
                if (!cur.Consume(',')) return false;
            }
        }
        map[ToLowerAscii(Utf8ToWide(extKey))] = std::move(targets);

        if (cur.Consume('}')) return true;
        if (!cur.Consume(',')) return false;
    }
}

bool ParseShellCacheJson(std::string_view utf8, ShellCache& out) {
    // Strip UTF-8 BOM if present.
    if (utf8.size() >= 3 &&
        static_cast<unsigned char>(utf8[0]) == 0xEF &&
        static_cast<unsigned char>(utf8[1]) == 0xBB &&
        static_cast<unsigned char>(utf8[2]) == 0xBF) {
        utf8.remove_prefix(3);
    }

    JsonCursor cur(utf8);
    if (!cur.Consume('{')) return false;
    if (cur.Consume('}')) return true;

    std::string key;
    std::string val;
    while (true) {
        if (!cur.ParseString(key) || !cur.Consume(':')) return false;
        if (key == "schemaVersion") {
            if (!cur.ParseInt(out.schemaVersion)) return false;
        } else if (key == "appExecutablePath") {
            if (!cur.ParseString(val)) return false;
            out.appExecutablePath = Utf8ToWide(val);
        } else if (key == "pipeName") {
            if (!cur.ParseString(val)) return false;
            out.pipeName = Utf8ToWide(val);
        } else if (key == "language") {
            if (!cur.ParseString(val)) return false;
            out.language = Utf8ToWide(val);
        } else if (key == "menuTitle") {
            if (!cur.ParseString(val)) return false;
            out.menuTitle = Utf8ToWide(val);
        } else if (key == "mixedSelectionLabel") {
            if (!cur.ParseString(val)) return false;
            out.mixedSelectionLabel = Utf8ToWide(val);
        } else if (key == "openAppLabel") {
            if (!cur.ParseString(val)) return false;
            out.openAppLabel = Utf8ToWide(val);
        } else if (key == "missingEngineBadge") {
            if (!cur.ParseString(val)) return false;
            out.missingEngineBadge = Utf8ToWide(val);
        } else if (key == "extensions") {
            if (!ParseExtensionsMap(cur, out.extensions)) return false;
        } else {
            if (!cur.SkipValue()) return false;
        }

        if (cur.Consume('}')) return true;
        if (!cur.Consume(',')) return false;
    }
}

bool ReadFileUtf8(const std::wstring& path, std::string& content, FILETIME& writeTime, DWORD& sizeLow, DWORD& sizeHigh) {
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                              nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;

    BY_HANDLE_FILE_INFORMATION info{};
    if (!GetFileInformationByHandle(file, &info)) {
        CloseHandle(file);
        return false;
    }

    writeTime = info.ftLastWriteTime;
    sizeLow = info.nFileSizeLow;
    sizeHigh = info.nFileSizeHigh;

    if (info.nFileSizeHigh != 0 || info.nFileSizeLow > 4 * 1024 * 1024) {
        CloseHandle(file);
        return false;
    }

    content.resize(info.nFileSizeLow);
    DWORD totalRead = 0;
    while (totalRead < info.nFileSizeLow) {
        DWORD chunk = 0;
        if (!ReadFile(file, content.data() + totalRead, info.nFileSizeLow - totalRead, &chunk, nullptr) || chunk == 0) {
            CloseHandle(file);
            return false;
        }
        totalRead += chunk;
    }

    CloseHandle(file);
    return true;
}

std::wstring ExtractNormalizedExtension(const std::wstring& path) {
    PCWSTR ext = PathFindExtensionW(path.c_str());
    if (!ext || *ext != L'.' || *(ext + 1) == L'\0') return {};
    return ToLowerAscii(ext + 1);
}

} // namespace

ShellCacheReader& ShellCacheReader::Instance() {
    static ShellCacheReader instance;
    return instance;
}

std::wstring ShellCacheReader::ResolveDefaultCachePath() {
    wchar_t overrideBuf[MAX_PATH * 2]{};
    DWORD overrideLen = GetEnvironmentVariableW(L"FOLDWAY_SHELL_CACHE_PATH", overrideBuf, static_cast<DWORD>(std::size(overrideBuf)));
    if (overrideLen > 0 && overrideLen < std::size(overrideBuf)) {
        return std::wstring(overrideBuf, overrideLen);
    }

    PWSTR localAppData = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &localAppData)) && localAppData) {
        std::wstring result(localAppData);
        CoTaskMemFree(localAppData);
        if (!result.empty() && result.back() != L'\\') result.push_back(L'\\');
        result += L"Foldway\\shell-cache.json";
        return result;
    }

    return {};
}

ShellCache ShellCacheReader::GetSnapshot() {
    const std::wstring path = ResolveDefaultCachePath();
    if (path.empty()) return {};

    WIN32_FILE_ATTRIBUTE_DATA attrData{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &attrData)) {
        return {};
    }

    {
        AcquireSRWLockShared(&_lock);
        bool fresh = _hasCache &&
                     _cachedPath == path &&
                     _lastWriteTime.dwLowDateTime == attrData.ftLastWriteTime.dwLowDateTime &&
                     _lastWriteTime.dwHighDateTime == attrData.ftLastWriteTime.dwHighDateTime &&
                     _lastSizeLow == attrData.nFileSizeLow &&
                     _lastSizeHigh == attrData.nFileSizeHigh;
        if (fresh) {
            ShellCache copy = _cached;
            ReleaseSRWLockShared(&_lock);
            return copy;
        }
        ReleaseSRWLockShared(&_lock);
    }

    std::string json;
    FILETIME wt{};
    DWORD szLow = 0, szHigh = 0;
    if (!ReadFileUtf8(path, json, wt, szLow, szHigh)) {
        return {};
    }

    ShellCache parsed;
    if (!ParseShellCacheJson(json, parsed)) {
        return {};
    }

    AcquireSRWLockExclusive(&_lock);
    _cached = parsed;
    _cachedPath = path;
    _lastWriteTime = wt;
    _lastSizeLow = szLow;
    _lastSizeHigh = szHigh;
    _hasCache = true;
    ReleaseSRWLockExclusive(&_lock);

    return parsed;
}

SelectionAnalysis ShellCacheReader::AnalyzeSelection(IShellItemArray* items) {
    SelectionAnalysis analysis;
    if (!items) return analysis;

    DWORD count = 0;
    if (FAILED(items->GetCount(&count)) || count == 0) {
        return analysis;
    }

    const ShellCache cache = GetSnapshot();
    if (cache.extensions.empty()) {
        return analysis;
    }

    analysis.menuTitle = cache.menuTitle.empty() ? L"Foldway" : cache.menuTitle;
    analysis.mixedLabel = cache.mixedSelectionLabel.empty() ? L"Convert Files..." : cache.mixedSelectionLabel;
    analysis.appExecutablePath = cache.appExecutablePath;
    analysis.pipeName = cache.pipeName;

    std::wstring firstExt;
    bool allSameExt = true;
    analysis.files.reserve(count);

    for (DWORD i = 0; i < count; ++i) {
        IShellItem* item = nullptr;
        if (FAILED(items->GetItemAt(i, &item)) || !item) {
            return {};
        }

        PWSTR filePathPtr = nullptr;
        HRESULT hrPath = item->GetDisplayName(SIGDN_FILESYSPATH, &filePathPtr);
        SFGAOF sfgao = 0;
        HRESULT hrAttr = item->GetAttributes(SFGAO_FOLDER | SFGAO_STREAM, &sfgao);
        item->Release();

        if (FAILED(hrPath) || !filePathPtr) {
            if (filePathPtr) CoTaskMemFree(filePathPtr);
            return {};
        }

        std::wstring filePath(filePathPtr);
        CoTaskMemFree(filePathPtr);

        if (SUCCEEDED(hrAttr) && (sfgao & SFGAO_FOLDER) && !(sfgao & SFGAO_STREAM)) {
            return {};
        }

        DWORD winAttrs = GetFileAttributesW(filePath.c_str());
        if (winAttrs != INVALID_FILE_ATTRIBUTES && (winAttrs & FILE_ATTRIBUTE_DIRECTORY)) {
            return {};
        }

        std::wstring ext = ExtractNormalizedExtension(filePath);
        if (ext.empty() || cache.extensions.find(ext) == cache.extensions.end()) {
            return {};
        }

        if (firstExt.empty()) {
            firstExt = ext;
        } else if (ext != firstExt) {
            allSameExt = false;
        }

        analysis.files.push_back(std::move(filePath));
    }

    if (analysis.files.empty()) {
        return {};
    }

    if (allSameExt) {
        auto it = cache.extensions.find(firstExt);
        if (it == cache.extensions.end() || it->second.empty()) {
            return {};
        }
        analysis.kind = SelectionKind::Homogeneous;
        analysis.targets = it->second;
    } else {
        analysis.kind = SelectionKind::Mixed;
    }

    return analysis;
}

} // namespace foldway::shell
