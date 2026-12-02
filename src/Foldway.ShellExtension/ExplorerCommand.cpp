#include "ExplorerCommand.h"
#include "PipeClient.h"

#include <shlwapi.h>
#include <new>

extern volatile LONG g_dllRefCount;

namespace foldway::shell {

namespace {

HRESULT AllocCoTaskString(const std::wstring& value, LPWSTR* ppszOut) {
    if (!ppszOut) return E_POINTER;
    *ppszOut = nullptr;
    const size_t bytes = (value.size() + 1) * sizeof(wchar_t);
    auto* mem = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
    if (!mem) return E_OUTOFMEMORY;
    std::wmemcpy(mem, value.c_str(), value.size() + 1);
    *ppszOut = mem;
    return S_OK;
}

std::wstring BuildIconLocation(const std::wstring& appExePath) {
    std::wstring exe = appExePath.empty() ? ResolveFallbackAppExePath() : appExePath;
    if (exe.empty()) return {};

    auto slash = exe.find_last_of(L"\\/");
    if (slash != std::wstring::npos) {
        std::wstring icoPath = exe.substr(0, slash + 1) + L"assets\\foldway.ico";
        if (GetFileAttributesW(icoPath.c_str()) != INVALID_FILE_ATTRIBUTES) {
            return icoPath + L",0";
        }
    }

    return exe + L",0";
}

} // namespace

// --- FoldwayRootCommand ---

FoldwayRootCommand::FoldwayRootCommand() {
    InterlockedIncrement(&g_dllRefCount);
}

FoldwayRootCommand::~FoldwayRootCommand() {
    if (_site) {
        _site->Release();
        _site = nullptr;
    }
    InterlockedDecrement(&g_dllRefCount);
}

IFACEMETHODIMP FoldwayRootCommand::QueryInterface(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IExplorerCommand)) {
        *ppv = static_cast<IExplorerCommand*>(this);
        AddRef();
        return S_OK;
    }
    if (IsEqualIID(riid, IID_IObjectWithSite)) {
        *ppv = static_cast<IObjectWithSite*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

IFACEMETHODIMP_(ULONG) FoldwayRootCommand::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&_refCount));
}

IFACEMETHODIMP_(ULONG) FoldwayRootCommand::Release() {
    LONG count = InterlockedDecrement(&_refCount);
    if (count == 0) {
        delete this;
    }
    return static_cast<ULONG>(count);
}

SelectionAnalysis FoldwayRootCommand::EnsureSelection(IShellItemArray* psiItemArray) {
    if (psiItemArray) {
        _lastSelection = ShellCacheReader::Instance().AnalyzeSelection(psiItemArray);
        _hasSelection = true;
    } else if (!_hasSelection) {
        const auto cache = ShellCacheReader::Instance().GetSnapshot();
        _lastSelection = SelectionAnalysis{};
        _lastSelection.menuTitle = cache.menuTitle.empty() ? L"Foldway" : cache.menuTitle;
        _lastSelection.mixedLabel = cache.mixedSelectionLabel.empty() ? L"Convert Files..." : cache.mixedSelectionLabel;
        _lastSelection.appExecutablePath = cache.appExecutablePath;
        _lastSelection.pipeName = cache.pipeName;
    }
    return _lastSelection;
}

IFACEMETHODIMP FoldwayRootCommand::GetTitle(IShellItemArray* psiItemArray, LPWSTR* ppszName) {
    try {
        const auto selection = EnsureSelection(psiItemArray);
        std::wstring title = selection.menuTitle.empty() ? L"Foldway" : selection.menuTitle;
        if (selection.kind == SelectionKind::Mixed && !selection.mixedLabel.empty()) {
            title += L" — ";
            title += selection.mixedLabel;
        }
        return AllocCoTaskString(title, ppszName);
    } catch (...) {
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwayRootCommand::GetIcon(IShellItemArray* psiItemArray, LPWSTR* ppszIcon) {
    try {
        if (!ppszIcon) return E_POINTER;
        *ppszIcon = nullptr;
        const auto selection = EnsureSelection(psiItemArray);
        const auto icon = BuildIconLocation(selection.appExecutablePath);
        if (icon.empty()) return E_NOTIMPL;
        return AllocCoTaskString(icon, ppszIcon);
    } catch (...) {
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwayRootCommand::GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) {
    if (ppszInfotip) *ppszInfotip = nullptr;
    return E_NOTIMPL;
}

IFACEMETHODIMP FoldwayRootCommand::GetCanonicalName(GUID* pguidCommandName) {
    if (!pguidCommandName) return E_POINTER;
    *pguidCommandName = CLSID_FoldwayExplorerCommand;
    return S_OK;
}

IFACEMETHODIMP FoldwayRootCommand::GetState(IShellItemArray* psiItemArray, BOOL, EXPCMDSTATE* pCmdState) {
    try {
        if (!pCmdState) return E_POINTER;
        const auto selection = EnsureSelection(psiItemArray);
        *pCmdState = (selection.kind == SelectionKind::Hidden) ? ECS_HIDDEN : ECS_ENABLED;
        return S_OK;
    } catch (...) {
        if (pCmdState) *pCmdState = ECS_HIDDEN;
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwayRootCommand::Invoke(IShellItemArray* psiItemArray, IBindCtx*) {
    try {
        const auto selection = EnsureSelection(psiItemArray);
        if (selection.files.empty()) return S_OK;

        DispatchIpcAsync(
            selection.pipeName,
            selection.appExecutablePath,
            L"picker",
            selection.files);
        return S_OK;
    } catch (...) {
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwayRootCommand::GetFlags(EXPCMDFLAGS* pFlags) {
    try {
        if (!pFlags) return E_POINTER;
        *pFlags = (_hasSelection && _lastSelection.kind == SelectionKind::Mixed)
            ? ECF_DEFAULT
            : ECF_HASSUBCOMMANDS;
        return S_OK;
    } catch (...) {
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwayRootCommand::EnumSubCommands(IEnumExplorerCommand** ppEnum) {
    try {
        if (!ppEnum) return E_POINTER;
        *ppEnum = nullptr;

        if (!_hasSelection || _lastSelection.kind != SelectionKind::Homogeneous || _lastSelection.targets.empty()) {
            return E_NOTIMPL;
        }

        std::vector<IExplorerCommand*> subCommands;
        subCommands.reserve(_lastSelection.targets.size());
        for (const auto& target : _lastSelection.targets) {
            auto* cmd = new (std::nothrow) FoldwaySubCommand(
                target,
                _lastSelection.files,
                _lastSelection.pipeName,
                _lastSelection.appExecutablePath);
            if (!cmd) {
                for (auto* existing : subCommands) existing->Release();
                return E_OUTOFMEMORY;
            }
            subCommands.push_back(cmd);
        }

        auto* enumerator = new (std::nothrow) FoldwayEnumCommands(std::move(subCommands));
        if (!enumerator) return E_OUTOFMEMORY;
        *ppEnum = enumerator;
        return S_OK;
    } catch (...) {
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwayRootCommand::SetSite(IUnknown* pUnkSite) {
    if (_site) {
        _site->Release();
        _site = nullptr;
    }
    _site = pUnkSite;
    if (_site) _site->AddRef();
    return S_OK;
}

IFACEMETHODIMP FoldwayRootCommand::GetSite(REFIID riid, void** ppvSite) {
    if (!ppvSite) return E_POINTER;
    *ppvSite = nullptr;
    if (!_site) return E_FAIL;
    return _site->QueryInterface(riid, ppvSite);
}

// --- FoldwaySubCommand ---

FoldwaySubCommand::FoldwaySubCommand(
    ShellTarget target,
    std::vector<std::wstring> files,
    std::wstring pipeName,
    std::wstring appExecutablePath)
    : _target(std::move(target)),
      _files(std::move(files)),
      _pipeName(std::move(pipeName)),
      _appExecutablePath(std::move(appExecutablePath)) {
    InterlockedIncrement(&g_dllRefCount);
}

FoldwaySubCommand::~FoldwaySubCommand() {
    InterlockedDecrement(&g_dllRefCount);
}

IFACEMETHODIMP FoldwaySubCommand::QueryInterface(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IExplorerCommand)) {
        *ppv = static_cast<IExplorerCommand*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

IFACEMETHODIMP_(ULONG) FoldwaySubCommand::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&_refCount));
}

IFACEMETHODIMP_(ULONG) FoldwaySubCommand::Release() {
    LONG count = InterlockedDecrement(&_refCount);
    if (count == 0) {
        delete this;
    }
    return static_cast<ULONG>(count);
}

IFACEMETHODIMP FoldwaySubCommand::GetTitle(IShellItemArray*, LPWSTR* ppszName) {
    try {
        return AllocCoTaskString(_target.label, ppszName);
    } catch (...) {
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwaySubCommand::GetIcon(IShellItemArray*, LPWSTR* ppszIcon) {
    if (ppszIcon) *ppszIcon = nullptr;
    return E_NOTIMPL;
}

IFACEMETHODIMP FoldwaySubCommand::GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) {
    if (ppszInfotip) *ppszInfotip = nullptr;
    return E_NOTIMPL;
}

IFACEMETHODIMP FoldwaySubCommand::GetCanonicalName(GUID* pguidCommandName) {
    if (!pguidCommandName) return E_POINTER;
    *pguidCommandName = GUID_NULL;
    return S_OK;
}

IFACEMETHODIMP FoldwaySubCommand::GetState(IShellItemArray*, BOOL, EXPCMDSTATE* pCmdState) {
    if (!pCmdState) return E_POINTER;
    *pCmdState = ECS_ENABLED;
    return S_OK;
}

IFACEMETHODIMP FoldwaySubCommand::Invoke(IShellItemArray* psiItemArray, IBindCtx*) {
    try {
        std::vector<std::wstring> files = _files;
        if (files.empty() && psiItemArray) {
            const auto analysis = ShellCacheReader::Instance().AnalyzeSelection(psiItemArray);
            files = analysis.files;
        }
        if (files.empty()) return S_OK;

        DispatchIpcAsync(
            _pipeName,
            _appExecutablePath,
            L"convert",
            files,
            _target.targetExtension,
            _target.presetId);
        return S_OK;
    } catch (...) {
        return E_FAIL;
    }
}

IFACEMETHODIMP FoldwaySubCommand::GetFlags(EXPCMDFLAGS* pFlags) {
    if (!pFlags) return E_POINTER;
    *pFlags = ECF_DEFAULT;
    return S_OK;
}

IFACEMETHODIMP FoldwaySubCommand::EnumSubCommands(IEnumExplorerCommand** ppEnum) {
    if (ppEnum) *ppEnum = nullptr;
    return E_NOTIMPL;
}

// --- FoldwayEnumCommands ---

FoldwayEnumCommands::FoldwayEnumCommands(std::vector<IExplorerCommand*> commands)
    : _commands(std::move(commands)) {
    InterlockedIncrement(&g_dllRefCount);
}

FoldwayEnumCommands::~FoldwayEnumCommands() {
    for (auto* cmd : _commands) {
        if (cmd) cmd->Release();
    }
    InterlockedDecrement(&g_dllRefCount);
}

IFACEMETHODIMP FoldwayEnumCommands::QueryInterface(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IEnumExplorerCommand)) {
        *ppv = static_cast<IEnumExplorerCommand*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

IFACEMETHODIMP_(ULONG) FoldwayEnumCommands::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&_refCount));
}

IFACEMETHODIMP_(ULONG) FoldwayEnumCommands::Release() {
    LONG count = InterlockedDecrement(&_refCount);
    if (count == 0) {
        delete this;
    }
    return static_cast<ULONG>(count);
}

IFACEMETHODIMP FoldwayEnumCommands::Next(ULONG celt, IExplorerCommand** pUICommand, ULONG* pceltFetched) {
    if (!pUICommand) return E_POINTER;
    ULONG fetched = 0;
    while (fetched < celt && _index < _commands.size()) {
        pUICommand[fetched] = _commands[_index];
        pUICommand[fetched]->AddRef();
        ++_index;
        ++fetched;
    }
    if (pceltFetched) *pceltFetched = fetched;
    return (fetched == celt) ? S_OK : S_FALSE;
}

IFACEMETHODIMP FoldwayEnumCommands::Skip(ULONG celt) {
    const size_t remaining = _commands.size() - _index;
    const size_t step = (celt < remaining) ? celt : remaining;
    _index += step;
    return (step == celt) ? S_OK : S_FALSE;
}

IFACEMETHODIMP FoldwayEnumCommands::Reset() {
    _index = 0;
    return S_OK;
}

IFACEMETHODIMP FoldwayEnumCommands::Clone(IEnumExplorerCommand** ppenum) {
    if (!ppenum) return E_POINTER;
    *ppenum = nullptr;

    std::vector<IExplorerCommand*> cloned;
    cloned.reserve(_commands.size());
    for (auto* cmd : _commands) {
        cmd->AddRef();
        cloned.push_back(cmd);
    }

    auto* copy = new (std::nothrow) FoldwayEnumCommands(std::move(cloned));
    if (!copy) {
        for (auto* cmd : cloned) cmd->Release();
        return E_OUTOFMEMORY;
    }
    copy->_index = _index;
    *ppenum = copy;
    return S_OK;
}

// --- FoldwayClassFactory ---

FoldwayClassFactory::FoldwayClassFactory() {
    InterlockedIncrement(&g_dllRefCount);
}

FoldwayClassFactory::~FoldwayClassFactory() {
    InterlockedDecrement(&g_dllRefCount);
}

IFACEMETHODIMP FoldwayClassFactory::QueryInterface(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory)) {
        *ppv = static_cast<IClassFactory*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

IFACEMETHODIMP_(ULONG) FoldwayClassFactory::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&_refCount));
}

IFACEMETHODIMP_(ULONG) FoldwayClassFactory::Release() {
    LONG count = InterlockedDecrement(&_refCount);
    if (count == 0) {
        delete this;
    }
    return static_cast<ULONG>(count);
}

IFACEMETHODIMP FoldwayClassFactory::CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (pUnkOuter) return CLASS_E_NOAGGREGATION;

    auto* cmd = new (std::nothrow) FoldwayRootCommand();
    if (!cmd) return E_OUTOFMEMORY;

    HRESULT hr = cmd->QueryInterface(riid, ppv);
    cmd->Release();
    return hr;
}

IFACEMETHODIMP FoldwayClassFactory::LockServer(BOOL fLock) {
    if (fLock) {
        InterlockedIncrement(&g_dllRefCount);
    } else {
        InterlockedDecrement(&g_dllRefCount);
    }
    return S_OK;
}

} // namespace foldway::shell
