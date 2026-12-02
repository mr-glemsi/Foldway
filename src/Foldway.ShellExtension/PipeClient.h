#pragma once

#include <windows.h>
#include <string>
#include <vector>

namespace foldway::shell {

std::string BuildIpcJsonPayload(
    const std::wstring& command,
    const std::vector<std::wstring>& files,
    const std::wstring& targetExtension = L"",
    const std::wstring& presetId = L"");

void DispatchIpcAsync(
    const std::wstring& pipeName,
    const std::wstring& appExecutablePath,
    const std::wstring& command,
    const std::vector<std::wstring>& files,
    const std::wstring& targetExtension = L"",
    const std::wstring& presetId = L"");

std::wstring ResolveFallbackAppExePath();

} // namespace foldway::shell
