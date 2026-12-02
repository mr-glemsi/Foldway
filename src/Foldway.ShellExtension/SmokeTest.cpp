#include <windows.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <cstdio>
#include <string>
#include <vector>

// {D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}
static constexpr CLSID CLSID_Foldway = {
    0xD84F6B2A, 0x9C31, 0x4E57, { 0xA1, 0xB4, 0x7F, 0x2E, 0x8C, 0x4D, 0x9A, 0x10 }
};

using DllGetClassObjectFn = HRESULT(STDAPICALLTYPE*)(REFCLSID, REFIID, LPVOID*);
using DllCanUnloadNowFn = HRESULT(STDAPICALLTYPE*)();

static HRESULT CreateShellItemArray(const std::vector<std::wstring>& paths, IShellItemArray** outArray) {
    std::vector<PIDLIST_ABSOLUTE> pidls;
    pidls.reserve(paths.size());
    for (const auto& p : paths) {
        PIDLIST_ABSOLUTE pidl = nullptr;
        HRESULT hr = SHParseDisplayName(p.c_str(), nullptr, &pidl, 0, nullptr);
        if (FAILED(hr) || !pidl) {
            for (auto* id : pidls) ILFree(id);
            return FAILED(hr) ? hr : E_FAIL;
        }
        pidls.push_back(pidl);
    }

    std::vector<LPCITEMIDLIST> constPidls;
    constPidls.reserve(pidls.size());
    for (auto* id : pidls) constPidls.push_back(id);

    HRESULT hr = SHCreateShellItemArrayFromIDLists(
        static_cast<UINT>(constPidls.size()),
        constPidls.data(),
        outArray);

    for (auto* id : pidls) ILFree(id);
    return hr;
}

static bool AssertState(
    IExplorerCommand* cmd,
    const std::vector<std::wstring>& paths,
    EXPCMDSTATE expectedState,
    EXPCMDFLAGS expectedFlags,
    const char* label) {
    IShellItemArray* arr = nullptr;
    HRESULT hr = CreateShellItemArray(paths, &arr);
    if (FAILED(hr) || !arr) {
        std::printf("FAIL [%s]: SHCreateShellItemArray hr=0x%08lX\n", label, hr);
        return false;
    }

    EXPCMDSTATE state = ECS_ENABLED;
    hr = cmd->GetState(arr, TRUE, &state);
    if (FAILED(hr) || state != expectedState) {
        std::printf("FAIL [%s]: GetState hr=0x%08lX state=%lu expected=%lu\n", label, hr, state, expectedState);
        arr->Release();
        return false;
    }

    EXPCMDFLAGS flags = ECF_DEFAULT;
    hr = cmd->GetFlags(&flags);
    if (FAILED(hr) || flags != expectedFlags) {
        std::printf("FAIL [%s]: GetFlags hr=0x%08lX flags=%lu expected=%lu\n", label, hr, flags, expectedFlags);
        arr->Release();
        return false;
    }

    arr->Release();
    std::printf("PASS [%s]\n", label);
    return true;
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 6) {
        std::printf("Usage: SmokeTest <dllPath> <cachePath> <exeFile> <jsonFile> <pngFile> [--invoke-first-sub]\n");
        return 2;
    }

    const wchar_t* dllPath = argv[1];
    const wchar_t* cachePath = argv[2];
    const std::wstring exeFile = argv[3];
    const std::wstring jsonFile = argv[4];
    const std::wstring pngFile = argv[5];
    const bool invokeSub = (argc > 6 && std::wstring(argv[6]) == L"--invoke-first-sub");

    SetEnvironmentVariableW(L"FOLDWAY_SHELL_CACHE_PATH", cachePath);
    if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) {
        std::printf("FAIL: CoInitializeEx\n");
        return 1;
    }

    HMODULE mod = LoadLibraryW(dllPath);
    if (!mod) {
        std::printf("FAIL: LoadLibraryW err=%lu\n", GetLastError());
        CoUninitialize();
        return 1;
    }

    auto getClassObject = reinterpret_cast<DllGetClassObjectFn>(GetProcAddress(mod, "DllGetClassObject"));
    auto canUnloadNow = reinterpret_cast<DllCanUnloadNowFn>(GetProcAddress(mod, "DllCanUnloadNow"));
    if (!getClassObject || !canUnloadNow) {
        std::printf("FAIL: missing exports\n");
        FreeLibrary(mod);
        CoUninitialize();
        return 1;
    }

    IClassFactory* factory = nullptr;
    if (FAILED(getClassObject(CLSID_Foldway, IID_IClassFactory, reinterpret_cast<void**>(&factory))) || !factory) {
        std::printf("FAIL: DllGetClassObject\n");
        FreeLibrary(mod);
        CoUninitialize();
        return 1;
    }

    IExplorerCommand* root = nullptr;
    if (FAILED(factory->CreateInstance(nullptr, IID_IExplorerCommand, reinterpret_cast<void**>(&root))) || !root) {
        std::printf("FAIL: CreateInstance\n");
        factory->Release();
        FreeLibrary(mod);
        CoUninitialize();
        return 1;
    }
    factory->Release();

    bool ok = true;
    ok &= AssertState(root, { exeFile }, ECS_HIDDEN, ECF_HASSUBCOMMANDS, "Unsupported .exe -> ECS_HIDDEN");
    ok &= AssertState(root, { jsonFile, exeFile }, ECS_HIDDEN, ECF_HASSUBCOMMANDS, "Mixed with .exe -> ECS_HIDDEN");
    ok &= AssertState(root, { jsonFile, pngFile }, ECS_ENABLED, ECF_DEFAULT, "Mixed supported -> ECS_ENABLED + Picker");
    ok &= AssertState(root, { jsonFile }, ECS_ENABLED, ECF_HASSUBCOMMANDS, "Homogeneous .json -> ECS_ENABLED + Subcommands");

    if (ok) {
        IShellItemArray* jsonArr = nullptr;
        if (SUCCEEDED(CreateShellItemArray({ jsonFile }, &jsonArr)) && jsonArr) {
            IEnumExplorerCommand* enumCmd = nullptr;
            if (SUCCEEDED(root->EnumSubCommands(&enumCmd)) && enumCmd) {
                IExplorerCommand* sub = nullptr;
                ULONG fetched = 0;
                int subCount = 0;
                while (enumCmd->Next(1, &sub, &fetched) == S_OK && fetched == 1) {
                    if (subCount == 0 && invokeSub) {
                        sub->Invoke(jsonArr, nullptr);
                    }
                    sub->Release();
                    ++subCount;
                }
                enumCmd->Release();
                if (subCount == 0) {
                    std::printf("FAIL: 0 subcommands\n");
                    ok = false;
                } else {
                    std::printf("PASS [Subcommands enumerated: %d]\n", subCount);
                }
            } else {
                std::printf("FAIL: EnumSubCommands\n");
                ok = false;
            }
            jsonArr->Release();
        }
    }

    root->Release();

    // Wait briefly if async pipe dispatch was triggered so DllCanUnloadNow returns S_OK.
    if (invokeSub) {
        for (int i = 0; i < 40; ++i) {
            if (canUnloadNow() == S_OK) break;
            Sleep(50);
        }
    }

    if (canUnloadNow() != S_OK) {
        std::printf("WARN: DllCanUnloadNow != S_OK\n");
    }

    FreeLibrary(mod);
    CoUninitialize();
    return ok ? 0 : 1;
}
