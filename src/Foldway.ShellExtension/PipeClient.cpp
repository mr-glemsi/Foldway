#include "PipeClient.h"

#include <sddl.h>
#include <memory>

extern HMODULE g_hModule;
extern volatile LONG g_dllRefCount;

namespace foldway::shell {

namespace {

std::string WideToUtf8(const std::wstring& wide) {
    if (wide.empty()) return {};
    int needed = WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return {};
    std::string out(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), out.data(), needed, nullptr, nullptr);
    return out;
}

void AppendJsonString(std::string& out, const std::string& utf8) {
    static constexpr char Hex[] = "0123456789abcdef";
    out.push_back('"');
    for (unsigned char ch : utf8) {
        switch (ch) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (ch < 0x20) {
                    out += "\\u00";
                    out.push_back(Hex[(ch >> 4) & 0x0F]);
                    out.push_back(Hex[ch & 0x0F]);
                } else {
                    out.push_back(static_cast<char>(ch));
                }
                break;
        }
    }
    out.push_back('"');
}

long long GetUnixTimestampMs() {
    FILETIME ft{};
    GetSystemTimeAsFileTime(&ft);
    ULARGE_INTEGER uli{};
    uli.LowPart = ft.dwLowDateTime;
    uli.HighPart = ft.dwHighDateTime;
    // Windows FILETIME epoch (1601-01-01) to Unix epoch (1970-01-01) in 100ns ticks.
    constexpr ULONGLONG EpochDiff = 116444736000000000ULL;
    return (uli.QuadPart > EpochDiff)
        ? static_cast<long long>((uli.QuadPart - EpochDiff) / 10000ULL)
        : 0;
}

std::wstring ComputeCurrentUserPipeName() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        return L"Foldway.IPC.default";
    }

    DWORD needed = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &needed);
    std::wstring result = L"Foldway.IPC.default";

    if (needed > 0) {
        std::vector<BYTE> buf(needed);
        if (GetTokenInformation(token, TokenUser, buf.data(), needed, &needed)) {
            auto* user = reinterpret_cast<TOKEN_USER*>(buf.data());
            LPWSTR sidStr = nullptr;
            if (ConvertSidToStringSidW(user->User.Sid, &sidStr) && sidStr) {
                result = std::wstring(L"Foldway.IPC.") + sidStr;
                LocalFree(sidStr);
            }
        }
    }

    CloseHandle(token);
    return result;
}

bool WriteAllToPipe(const std::wstring& fullPipePath, const std::string& payload, DWORD& lastError) {
    HANDLE pipe = CreateFileW(fullPipePath.c_str(), GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) {
        lastError = GetLastError();
        return false;
    }

    DWORD total = 0;
    bool ok = true;
    while (total < payload.size()) {
        DWORD written = 0;
        if (!WriteFile(pipe, payload.data() + total, static_cast<DWORD>(payload.size() - total), &written, nullptr) || written == 0) {
            lastError = GetLastError();
            ok = false;
            break;
        }
        total += written;
    }

    if (ok) {
        FlushFileBuffers(pipe);
    }

    CloseHandle(pipe);
    return ok;
}

bool LaunchAppBackground(const std::wstring& exePath) {
    if (exePath.empty()) return false;

    std::wstring cmdLine = L"\"" + exePath + L"\" --background";
    std::vector<wchar_t> mutableCmd(cmdLine.begin(), cmdLine.end());
    mutableCmd.push_back(L'\0');

    std::wstring workDir = exePath;
    auto slash = workDir.find_last_of(L"\\/");
    if (slash != std::wstring::npos) {
        workDir.resize(slash);
    }

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    BOOL started = CreateProcessW(
        exePath.c_str(),
        mutableCmd.data(),
        nullptr,
        nullptr,
        FALSE,
        DETACHED_PROCESS | CREATE_NO_WINDOW,
        nullptr,
        workDir.empty() ? nullptr : workDir.c_str(),
        &si,
        &pi);

    if (!started) return false;
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return true;
}

struct DispatchJob {
    std::wstring pipeName;
    std::wstring appExePath;
    std::string payload;
};

DWORD WINAPI DispatchWorkerProc(LPVOID param) {
    std::unique_ptr<DispatchJob> job(static_cast<DispatchJob*>(param));
    struct RefGuard {
        ~RefGuard() { InterlockedDecrement(&g_dllRefCount); }
    } guard;

    const std::wstring fullPipe = L"\\\\.\\pipe\\" + job->pipeName;
    DWORD err = 0;
    if (WriteAllToPipe(fullPipe, job->payload, err)) {
        return 0;
    }

    bool launched = false;
    if (err == ERROR_FILE_NOT_FOUND) {
        launched = LaunchAppBackground(job->appExePath);
    }

    const ULONGLONG deadline = GetTickCount64() + (launched ? 5000 : 1500);
    while (GetTickCount64() < deadline) {
        if (WaitNamedPipeW(fullPipe.c_str(), 150)) {
            if (WriteAllToPipe(fullPipe, job->payload, err)) {
                return 0;
            }
        } else {
            Sleep(50);
        }
    }

    return 0;
}

} // namespace

std::wstring ResolveFallbackAppExePath() {
    wchar_t modulePath[MAX_PATH * 2]{};
    DWORD len = GetModuleFileNameW(g_hModule, modulePath, static_cast<DWORD>(std::size(modulePath)));
    if (len == 0 || len >= std::size(modulePath)) return {};

    std::wstring dir(modulePath, len);
    auto slash = dir.find_last_of(L"\\/");
    if (slash == std::wstring::npos) return {};
    dir.resize(slash + 1);
    return dir + L"Foldway.App.exe";
}

std::string BuildIpcJsonPayload(
    const std::wstring& command,
    const std::vector<std::wstring>& files,
    const std::wstring& targetExtension,
    const std::wstring& presetId) {
    std::string json;
    json.reserve(256 + files.size() * 64);
    json += "{\"command\":";
    AppendJsonString(json, WideToUtf8(command));
    json += ",\"files\":[";
    for (size_t i = 0; i < files.size(); ++i) {
        if (i > 0) json.push_back(',');
        AppendJsonString(json, WideToUtf8(files[i]));
    }
    json += "],\"targetExtension\":";
    if (targetExtension.empty()) {
        json += "null";
    } else {
        AppendJsonString(json, WideToUtf8(targetExtension));
    }
    json += ",\"presetId\":";
    if (presetId.empty()) {
        json += "null";
    } else {
        AppendJsonString(json, WideToUtf8(presetId));
    }
    json += ",\"timestampMs\":";
    json += std::to_string(GetUnixTimestampMs());
    json += "}\n";
    return json;
}

void DispatchIpcAsync(
    const std::wstring& pipeName,
    const std::wstring& appExecutablePath,
    const std::wstring& command,
    const std::vector<std::wstring>& files,
    const std::wstring& targetExtension,
    const std::wstring& presetId) {
    auto* job = new (std::nothrow) DispatchJob();
    if (!job) return;

    job->pipeName = pipeName.empty() ? ComputeCurrentUserPipeName() : pipeName;
    job->appExePath = appExecutablePath.empty() ? ResolveFallbackAppExePath() : appExecutablePath;
    job->payload = BuildIpcJsonPayload(command, files, targetExtension, presetId);

    InterlockedIncrement(&g_dllRefCount);
    HANDLE hThread = CreateThread(nullptr, 0, DispatchWorkerProc, job, 0, nullptr);
    if (hThread) {
        CloseHandle(hThread);
    } else {
        delete job;
        InterlockedDecrement(&g_dllRefCount);
    }
}

} // namespace foldway::shell
