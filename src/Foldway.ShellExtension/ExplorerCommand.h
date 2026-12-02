#pragma once

#include "ShellCacheReader.h"

#include <windows.h>
#include <shobjidl.h>
#include <unknwn.h>
#include <vector>

namespace foldway::shell {

// {D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}
inline constexpr CLSID CLSID_FoldwayExplorerCommand = {
    0xD84F6B2A, 0x9C31, 0x4E57, { 0xA1, 0xB4, 0x7F, 0x2E, 0x8C, 0x4D, 0x9A, 0x10 }
};

class FoldwayRootCommand final : public IExplorerCommand, public IObjectWithSite {
public:
    FoldwayRootCommand();
    ~FoldwayRootCommand();

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    IFACEMETHODIMP_(ULONG) AddRef() override;
    IFACEMETHODIMP_(ULONG) Release() override;

    // IExplorerCommand
    IFACEMETHODIMP GetTitle(IShellItemArray* psiItemArray, LPWSTR* ppszName) override;
    IFACEMETHODIMP GetIcon(IShellItemArray* psiItemArray, LPWSTR* ppszIcon) override;
    IFACEMETHODIMP GetToolTip(IShellItemArray* psiItemArray, LPWSTR* ppszInfotip) override;
    IFACEMETHODIMP GetCanonicalName(GUID* pguidCommandName) override;
    IFACEMETHODIMP GetState(IShellItemArray* psiItemArray, BOOL fOkToBeSlow, EXPCMDSTATE* pCmdState) override;
    IFACEMETHODIMP Invoke(IShellItemArray* psiItemArray, IBindCtx* pbc) override;
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* pFlags) override;
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** ppEnum) override;

    // IObjectWithSite
    IFACEMETHODIMP SetSite(IUnknown* pUnkSite) override;
    IFACEMETHODIMP GetSite(REFIID riid, void** ppvSite) override;

private:
    SelectionAnalysis EnsureSelection(IShellItemArray* psiItemArray);

    volatile LONG _refCount = 1;
    IUnknown* _site = nullptr;
    SelectionAnalysis _lastSelection;
    bool _hasSelection = false;
};

class FoldwaySubCommand final : public IExplorerCommand {
public:
    FoldwaySubCommand(
        ShellTarget target,
        std::vector<std::wstring> files,
        std::wstring pipeName,
        std::wstring appExecutablePath);
    ~FoldwaySubCommand();

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    IFACEMETHODIMP_(ULONG) AddRef() override;
    IFACEMETHODIMP_(ULONG) Release() override;

    // IExplorerCommand
    IFACEMETHODIMP GetTitle(IShellItemArray* psiItemArray, LPWSTR* ppszName) override;
    IFACEMETHODIMP GetIcon(IShellItemArray* psiItemArray, LPWSTR* ppszIcon) override;
    IFACEMETHODIMP GetToolTip(IShellItemArray* psiItemArray, LPWSTR* ppszInfotip) override;
    IFACEMETHODIMP GetCanonicalName(GUID* pguidCommandName) override;
    IFACEMETHODIMP GetState(IShellItemArray* psiItemArray, BOOL fOkToBeSlow, EXPCMDSTATE* pCmdState) override;
    IFACEMETHODIMP Invoke(IShellItemArray* psiItemArray, IBindCtx* pbc) override;
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* pFlags) override;
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** ppEnum) override;

private:
    volatile LONG _refCount = 1;
    ShellTarget _target;
    std::vector<std::wstring> _files;
    std::wstring _pipeName;
    std::wstring _appExecutablePath;
};

class FoldwayEnumCommands final : public IEnumExplorerCommand {
public:
    explicit FoldwayEnumCommands(std::vector<IExplorerCommand*> commands);
    ~FoldwayEnumCommands();

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    IFACEMETHODIMP_(ULONG) AddRef() override;
    IFACEMETHODIMP_(ULONG) Release() override;

    // IEnumExplorerCommand
    IFACEMETHODIMP Next(ULONG celt, IExplorerCommand** pUICommand, ULONG* pceltFetched) override;
    IFACEMETHODIMP Skip(ULONG celt) override;
    IFACEMETHODIMP Reset() override;
    IFACEMETHODIMP Clone(IEnumExplorerCommand** ppenum) override;

private:
    volatile LONG _refCount = 1;
    std::vector<IExplorerCommand*> _commands;
    size_t _index = 0;
};

class FoldwayClassFactory final : public IClassFactory {
public:
    FoldwayClassFactory();
    ~FoldwayClassFactory();

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    IFACEMETHODIMP_(ULONG) AddRef() override;
    IFACEMETHODIMP_(ULONG) Release() override;

    // IClassFactory
    IFACEMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override;
    IFACEMETHODIMP LockServer(BOOL fLock) override;

private:
    volatile LONG _refCount = 1;
};

} // namespace foldway::shell
