#include <Windows.h>
#include <shlobj_core.h>
#include <shlwapi.h>
#include <shobjidl_core.h>

#include <atomic>
#include <string>
#include <vector>

namespace {

HMODULE g_Module = nullptr;
std::atomic<long> g_ObjectCount{0};

constexpr wchar_t kOptionsKey[] = L"Software\\HelloZip\\Options";

constexpr uint32_t kFlagOpen = 1u << 0;
constexpr uint32_t kFlagTest = 1u << 1;
constexpr uint32_t kFlagSmartExtract = 1u << 2;
constexpr uint32_t kFlagSmartExtractToFolder = 1u << 3;
constexpr uint32_t kFlagCompress = 1u << 4;
constexpr uint32_t kFlagHash = 1u << 5;
constexpr uint32_t kFlagAll = 0x3Fu;

enum class VerbKind
{
    RootMenu,
    Open,
    Test,
    SmartExtract,
    SmartExtractToFolder,
    Compress,
    Hash,
};

// Fresh GUIDs owned by the standalone WPF HelloZip shell extension.
// They are reserved for this product and its per-user classic verb registration.
constexpr GUID CLSID_HelloZipRootMenu             = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x01 } };
constexpr GUID CLSID_HelloZipOpen                 = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x02 } };
constexpr GUID CLSID_HelloZipTest                 = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x03 } };
constexpr GUID CLSID_HelloZipSmartExtract         = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x04 } };
constexpr GUID CLSID_HelloZipSmartExtractToFolder = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x05 } };
constexpr GUID CLSID_HelloZipCompress             = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x06 } };
constexpr GUID CLSID_HelloZipHash                 = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x07 } };

DWORD ReadOptionDword(const wchar_t* name, DWORD fallback)
{
    DWORD value = fallback;
    DWORD size = sizeof(value);
    if (ERROR_SUCCESS == ::RegGetValueW(
            HKEY_CURRENT_USER, kOptionsKey, name, RRF_RT_REG_DWORD, nullptr, &value, &size)) {
        return value;
    }
    return fallback;
}

std::wstring ReadOptionString(const wchar_t* name)
{
    DWORD size = 0;
    if (ERROR_SUCCESS != ::RegGetValueW(
            HKEY_CURRENT_USER, kOptionsKey, name, RRF_RT_REG_SZ, nullptr, nullptr, &size) ||
        size < sizeof(wchar_t)) {
        return L"";
    }
    std::wstring value(size / sizeof(wchar_t), L'\0');
    if (ERROR_SUCCESS != ::RegGetValueW(
            HKEY_CURRENT_USER, kOptionsKey, name, RRF_RT_REG_SZ, nullptr, value.data(), &size)) {
        return L"";
    }
    const size_t nul = value.find(L'\0');
    if (nul != std::wstring::npos)
        value.resize(nul);
    return value;
}

bool UseEnglishUi()
{
    const std::wstring lang = ReadOptionString(L"Language");
    if (lang.empty())
        return PRIMARYLANGID(::GetUserDefaultUILanguage()) != LANG_CHINESE;
    return !((lang.size() >= 2) && (::_wcsnicmp(lang.c_str(), L"zh", 2) == 0));
}

std::wstring GetSiblingAppExe()
{
    std::vector<wchar_t> buffer(MAX_PATH);
    for (;;) {
        const DWORD len = ::GetModuleFileNameW(g_Module, buffer.data(), static_cast<DWORD>(buffer.size()));
        if (len == 0)
            return L"";
        if (len < buffer.size() - 1) {
            std::wstring dir(buffer.data(), len);
            const size_t slash = dir.find_last_of(L"\\/");
            if (slash != std::wstring::npos)
                dir.resize(slash + 1);

            // Prefer the executable next to the DLL. Flat/legacy deployments use this
            // layout; probing the versioned parent layout first could launch an unrelated
            // HelloZip.exe two directories above a flat installation.
            const std::wstring siblingCandidate = dir + L"HelloZip.exe";
            const DWORD siblingAttrs = ::GetFileAttributesW(siblingCandidate.c_str());
            if (siblingAttrs != INVALID_FILE_ATTRIBUTES &&
                (siblingAttrs & FILE_ATTRIBUTE_DIRECTORY) == 0) {
                return siblingCandidate;
            }

            // Versioned MSI layout: <install>\shell\<version>\HelloZip.ShellExtension.dll.
            // Resolve <install>\HelloZip.exe when the flat sibling is absent.
            const std::wstring parentCandidate = dir + L"..\\..\\HelloZip.exe";
            DWORD fullLen = ::GetFullPathNameW(parentCandidate.c_str(), 0, nullptr, nullptr);
            if (fullLen > 0) {
                std::vector<wchar_t> fullBuf(fullLen + 1);
                fullLen = ::GetFullPathNameW(parentCandidate.c_str(), static_cast<DWORD>(fullBuf.size()), fullBuf.data(), nullptr);
                if (fullLen > 0 && fullLen < fullBuf.size()) {
                    const DWORD attrs = ::GetFileAttributesW(fullBuf.data());
                    if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
                        return std::wstring(fullBuf.data(), fullLen);
                }
            }
            return siblingCandidate;
        }
        if (buffer.size() >= 32768)
            return L"";
        buffer.resize(buffer.size() * 2);
    }
}

bool HasArchiveExtension(const std::wstring& path)
{
    static constexpr const wchar_t* kExts[] = {
        L".001", L".7z", L".apfs", L".arj", L".avhdx", L".b64", L".br", L".brotli", L".bz2", L".bzip2",
        L".cab", L".cb7", L".cbr", L".cbz", L".cpio", L".deb", L".dmg", L".esd", L".fat", L".gz", L".gzip",
        L".hfs", L".hfsx", L".iso", L".jar", L".lha", L".liz", L".lz", L".lz4", L".lz5", L".lzh", L".lzma",
        L".lzma2", L".lzma86", L".ntfs", L".nupkg", L".ova", L".rar", L".rpm", L".sfs", L".squashfs",
        L".tar", L".taz", L".tbr", L".tbz", L".tbz2", L".tgz", L".tliz", L".tlz", L".tlz4", L".tlz5",
        L".tpz", L".txz", L".tz", L".tzst", L".tzstd", L".udf", L".vdi", L".vhd", L".vhdx", L".vmdk",
        L".war", L".wim", L".xar", L".xpi", L".xz", L".z", L".zip", L".zipx", L".zst", L".zstd",
    };
    const size_t dot = path.rfind(L'.');
    const size_t slash = path.find_last_of(L"\\/");
    if (dot == std::wstring::npos || (slash != std::wstring::npos && dot < slash))
        return false;
    const wchar_t* ext = path.c_str() + dot;
    for (const wchar_t* candidate : kExts) {
        if (0 == ::_wcsicmp(ext, candidate))
            return true;
    }
    return false;
}

std::vector<std::wstring> CollectPaths(IShellItemArray* items)
{
    std::vector<std::wstring> paths;
    if (!items)
        return paths;
    DWORD count = 0;
    if (FAILED(items->GetCount(&count)))
        return paths;
    paths.reserve(count);
    for (DWORD i = 0; i < count; ++i) {
        IShellItem* item = nullptr;
        if (SUCCEEDED(items->GetItemAt(i, &item)) && item) {
            PWSTR raw = nullptr;
            if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &raw)) && raw) {
                paths.emplace_back(raw);
                ::CoTaskMemFree(raw);
            }
            item->Release();
        }
    }
    return paths;
}

std::wstring QuoteArg(const std::wstring& value)
{
    // Windows CommandLineToArgvW rules: double backslashes immediately before '"'
    // and immediately before the closing '"'.
    std::wstring out;
    out.reserve(value.size() + 4);
    out.push_back(L'"');
    size_t backslashes = 0;
    for (wchar_t ch : value) {
        if (ch == L'\\') {
            ++backslashes;
        } else if (ch == L'"') {
            out.append(backslashes * 2 + 1, L'\\');
            out.push_back(L'"');
            backslashes = 0;
        } else {
            if (backslashes > 0) {
                out.append(backslashes, L'\\');
                backslashes = 0;
            }
            out.push_back(ch);
        }
    }
    if (backslashes > 0)
        out.append(backslashes * 2, L'\\');
    out.push_back(L'"');
    return out;
}

HRESULT LaunchApp(const wchar_t* switchName, const std::vector<std::wstring>& paths)
{
    if (paths.empty())
        return S_OK;
    const std::wstring exe = GetSiblingAppExe();
    if (exe.empty())
        return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
    // End-of-options marker: file names (e.g. "-archive.zip") must always be treated as paths.
    std::wstring cmd = QuoteArg(exe) + L" " + switchName + L" --";
    for (const auto& p : paths) {
        cmd.push_back(L' ');
        cmd += QuoteArg(p);
        if (cmd.size() >= 32760)
            return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
    }
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    std::vector<wchar_t> mutableCmd(cmd.begin(), cmd.end());
    mutableCmd.push_back(L'\0');
    if (!::CreateProcessW(exe.c_str(), mutableCmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) {
        return HRESULT_FROM_WIN32(::GetLastError());
    }
    ::CloseHandle(pi.hThread);
    ::CloseHandle(pi.hProcess);
    return S_OK;
}

const wchar_t* TitleFor(VerbKind verb)
{
    const bool english = UseEnglishUi();
    switch (verb) {
    case VerbKind::RootMenu: return L"HelloZip";
    case VerbKind::Open: return english ? L"Open archive" : L"\u6253\u5f00\u538b\u7f29\u5305";
    case VerbKind::Test: return english ? L"Test archive" : L"\u6d4b\u8bd5\u538b\u7f29\u5305";
    case VerbKind::SmartExtract: return english ? L"Smart extract" : L"\u667a\u80fd\u89e3\u538b";
    case VerbKind::SmartExtractToFolder: return english ? L"Smart extract to folder" : L"\u667a\u80fd\u89e3\u538b\u5230\u6587\u4ef6\u5939";
    case VerbKind::Compress: return english ? L"New archive" : L"\u65b0\u5efa\u538b\u7f29\u5305";
    case VerbKind::Hash: return english ? L"File hashes" : L"\u54c8\u5e0c\u6821\u9a8c";
    }
    return L"HelloZip";
}

const wchar_t* SwitchFor(VerbKind verb)
{
    switch (verb) {
    case VerbKind::Open: return L"--open";
    case VerbKind::Test: return L"--test";
    case VerbKind::SmartExtract: return L"--smart-extract";
    case VerbKind::SmartExtractToFolder: return L"--smart-extract-to-folder";
    case VerbKind::Compress: return L"--compress";
    case VerbKind::Hash: return L"--hash";
    default: return L"--open";
    }
}

uint32_t FlagFor(VerbKind verb)
{
    switch (verb) {
    case VerbKind::Open: return kFlagOpen;
    case VerbKind::Test: return kFlagTest;
    case VerbKind::SmartExtract: return kFlagSmartExtract;
    case VerbKind::SmartExtractToFolder: return kFlagSmartExtractToFolder;
    case VerbKind::Compress: return kFlagCompress;
    case VerbKind::Hash: return kFlagHash;
    default: return 0;
    }
}

GUID ClsidFor(VerbKind verb)
{
    switch (verb) {
    case VerbKind::RootMenu: return CLSID_HelloZipRootMenu;
    case VerbKind::Open: return CLSID_HelloZipOpen;
    case VerbKind::Test: return CLSID_HelloZipTest;
    case VerbKind::SmartExtract: return CLSID_HelloZipSmartExtract;
    case VerbKind::SmartExtractToFolder: return CLSID_HelloZipSmartExtractToFolder;
    case VerbKind::Compress: return CLSID_HelloZipCompress;
    case VerbKind::Hash: return CLSID_HelloZipHash;
    }
    return CLSID_HelloZipRootMenu;
}

class HelloZipCommand;

bool VerbAppliesToSelection(
    VerbKind verb, bool allArc, bool singleFile, bool singleArc, bool showCompressOnSingleArc)
{
    switch (verb) {
    case VerbKind::Open:
    case VerbKind::Test:
    case VerbKind::SmartExtract:
    case VerbKind::SmartExtractToFolder:
        // All four archive verbs share the same strict rule: visible only when every
        // selected item is an archive file.
        return allArc;
    case VerbKind::Compress:
        return !(singleArc && !showCompressOnSingleArc);
    case VerbKind::Hash:
        return singleFile;
    default:
        return false;
    }
}

class CommandEnumerator final : public IEnumExplorerCommand
{
public:
    explicit CommandEnumerator(std::vector<IExplorerCommand*> commands)
        : commands_(std::move(commands))
    {
        g_ObjectCount.fetch_add(1, std::memory_order_relaxed);
    }

    ~CommandEnumerator()
    {
        for (auto* cmd : commands_)
            cmd->Release();
        g_ObjectCount.fetch_sub(1, std::memory_order_relaxed);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv)
            return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IEnumExplorerCommand) {
            *ppv = static_cast<IEnumExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs_.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG left = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (left == 0)
            delete this;
        return left;
    }

    HRESULT STDMETHODCALLTYPE Next(ULONG celt, IExplorerCommand** pUICommand, ULONG* pceltFetched) override
    {
        if (!pUICommand)
            return E_POINTER;
        ULONG fetched = 0;
        while (fetched < celt && index_ < commands_.size()) {
            commands_[index_]->AddRef();
            pUICommand[fetched++] = commands_[index_++];
        }
        if (pceltFetched)
            *pceltFetched = fetched;
        return fetched == celt ? S_OK : S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE Skip(ULONG celt) override
    {
        index_ += celt;
        if (index_ > commands_.size()) {
            index_ = commands_.size();
            return S_FALSE;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Reset() override
    {
        index_ = 0;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Clone(IEnumExplorerCommand** ppenum) override
    {
        if (!ppenum)
            return E_POINTER;
        *ppenum = nullptr;
        std::vector<IExplorerCommand*> copy;
        try {
            copy.reserve(commands_.size());
            for (auto* cmd : commands_) {
                copy.push_back(cmd);
                cmd->AddRef();
            }
            auto* cloned = new (std::nothrow) CommandEnumerator(copy);
            if (!cloned) {
                for (auto* cmd : copy)
                    cmd->Release();
                return E_OUTOFMEMORY;
            }
            cloned->index_ = index_;
            *ppenum = cloned;
            return S_OK;
        } catch (...) {
            // Never let a C++ exception cross the COM boundary into Explorer; release the
            // references added for the failed clone.
            for (auto* cmd : copy)
                cmd->Release();
            return E_FAIL;
        }
    }

private:
    std::atomic<ULONG> refs_{1};
    std::vector<IExplorerCommand*> commands_;
    size_t index_ = 0;
};

class HelloZipCommand final : public IExplorerCommand
{
public:
    explicit HelloZipCommand(VerbKind verb, bool isSubCommand = false)
        : verb_(verb), isSubCommand_(isSubCommand)
    {
        g_ObjectCount.fetch_add(1, std::memory_order_relaxed);
    }
    ~HelloZipCommand()
    {
        g_ObjectCount.fetch_sub(1, std::memory_order_relaxed);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv)
            return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand) {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs_.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG left = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (left == 0)
            delete this;
        return left;
    }

    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray*, LPWSTR* ppszName) override
    {
        if (!ppszName)
            return E_POINTER;
        *ppszName = nullptr;
        try {
            return ::SHStrDupW(TitleFor(verb_), ppszName);
        } catch (...) {
            return E_FAIL;
        }
    }
    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, LPWSTR* ppszIcon) override
    {
        if (!ppszIcon)
            return E_POINTER;
        *ppszIcon = nullptr;
        if (ReadOptionDword(L"HideExplorerMenuIcons", 0) != 0)
            return E_NOTIMPL;
        try {
            const std::wstring exe = GetSiblingAppExe();
            if (exe.empty())
                return E_FAIL;
            const std::wstring icon = exe + L",0";
            return ::SHStrDupW(icon.c_str(), ppszIcon);
        } catch (...) {
            return E_FAIL;
        }
    }
    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) override
    {
        if (!ppszInfotip)
            return E_POINTER;
        *ppszInfotip = nullptr;
        try {
            return ::SHStrDupW(TitleFor(verb_), ppszInfotip);
        } catch (...) {
            return E_FAIL;
        }
    }
    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* pguidCommandName) override
    {
        if (!pguidCommandName)
            return E_POINTER;
        *pguidCommandName = ClsidFor(verb_);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* selection, BOOL, EXPCMDSTATE* pCmdState) override
    {
        if (!pCmdState)
            return E_POINTER;
        const bool cascaded = ReadOptionDword(L"CascadedExplorerMenu", 1) != 0;
        const uint32_t mask = ReadOptionDword(L"ExplorerContextMenuMask", kFlagAll) & kFlagAll;
        if (verb_ == VerbKind::RootMenu && (!cascaded || mask == 0)) {
            *pCmdState = ECS_HIDDEN;
            return S_OK;
        }
        // Always enforce the configured per-verb visibility bit (both flat and cascaded modes).
        if (verb_ != VerbKind::RootMenu && (mask & FlagFor(verb_)) == 0) {
            *pCmdState = ECS_HIDDEN;
            return S_OK;
        }
        // Top-level flat verbs (created via DllGetClassObject, not EnumSubCommands)
        // are shown only when cascaded mode is disabled.
        if (verb_ != VerbKind::RootMenu && !isSubCommand_ && cascaded) {
            *pCmdState = ECS_HIDDEN;
            return S_OK;
        }
        try {
            const auto paths = CollectPaths(selection);
            if (paths.empty()) {
                *pCmdState = ECS_HIDDEN;
                return S_OK;
            }
            bool allArc = true;
            for (const auto& p : paths) {
                // Directories are never archives for menu purposes, even when named like
                // "folder.zip"; every selected item must be a non-directory archive file.
                if (::PathIsDirectoryW(p.c_str()) || !HasArchiveExtension(p)) {
                    allArc = false;
                    break;
                }
            }
            const bool singleItem = paths.size() == 1;
            const bool singleFile = singleItem && !::PathIsDirectoryW(paths[0].c_str());
            const bool singleArc = singleFile && allArc;
            const bool showCompressOnSingleArc = ReadOptionDword(L"CompressSingleArchive", 0) != 0;
            if (verb_ == VerbKind::RootMenu) {
                // The cascaded root is only shown when at least one enabled subcommand applies
                // to the current selection; otherwise it would open an empty submenu.
                bool any = false;
                for (VerbKind kind : { VerbKind::Open, VerbKind::Test, VerbKind::SmartExtract,
                                       VerbKind::SmartExtractToFolder, VerbKind::Compress, VerbKind::Hash }) {
                    if ((mask & FlagFor(kind)) == 0)
                        continue;
                    if (VerbAppliesToSelection(kind, allArc, singleFile, singleArc, showCompressOnSingleArc)) {
                        any = true;
                        break;
                    }
                }
                *pCmdState = any ? ECS_ENABLED : ECS_HIDDEN;
                return S_OK;
            }
            *pCmdState = VerbAppliesToSelection(verb_, allArc, singleFile, singleArc, showCompressOnSingleArc)
                ? ECS_ENABLED : ECS_HIDDEN;
            return S_OK;
        } catch (...) {
            *pCmdState = ECS_HIDDEN;
            return E_FAIL;
        }
    }
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* selection, IBindCtx*) override
    {
        if (verb_ == VerbKind::RootMenu)
            return S_OK;
        try {
            return LaunchApp(SwitchFor(verb_), CollectPaths(selection));
        } catch (...) {
            return E_FAIL;
        }
    }
    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* pFlags) override
    {
        if (!pFlags)
            return E_POINTER;
        *pFlags = verb_ == VerbKind::RootMenu ? ECF_HASSUBCOMMANDS : ECF_DEFAULT;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** ppEnum) override
    {
        if (!ppEnum)
            return E_POINTER;
        *ppEnum = nullptr;
        if (verb_ != VerbKind::RootMenu)
            return E_NOTIMPL;
        try {
            const uint32_t mask = ReadOptionDword(L"ExplorerContextMenuMask", kFlagAll);
            std::vector<IExplorerCommand*> items;
            items.reserve(6);
            auto push = [&](VerbKind kind) -> bool {
                auto* cmd = new (std::nothrow) HelloZipCommand(kind, /*isSubCommand=*/true);
                if (!cmd)
                    return false;
                items.push_back(cmd);
                return true;
            };
            const bool ok =
                (!(mask & kFlagOpen) || push(VerbKind::Open)) &&
                (!(mask & kFlagTest) || push(VerbKind::Test)) &&
                (!(mask & kFlagSmartExtract) || push(VerbKind::SmartExtract)) &&
                (!(mask & kFlagSmartExtractToFolder) || push(VerbKind::SmartExtractToFolder)) &&
                (!(mask & kFlagCompress) || push(VerbKind::Compress)) &&
                (!(mask & kFlagHash) || push(VerbKind::Hash));
            if (!ok) {
                for (auto* item : items)
                    item->Release();
                return E_OUTOFMEMORY;
            }
            auto* enumerator = new (std::nothrow) CommandEnumerator(std::move(items));
            if (!enumerator)
                return E_OUTOFMEMORY;
            *ppEnum = enumerator;
            return S_OK;
        } catch (...) {
            *ppEnum = nullptr;
            return E_FAIL;
        }
    }

private:
    std::atomic<ULONG> refs_{1};
    VerbKind verb_;
    bool isSubCommand_;
};

class ClassFactory final : public IClassFactory
{
public:
    explicit ClassFactory(VerbKind verb) : verb_(verb)
    {
        g_ObjectCount.fetch_add(1, std::memory_order_relaxed);
    }
    ~ClassFactory()
    {
        g_ObjectCount.fetch_sub(1, std::memory_order_relaxed);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv)
            return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs_.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG left = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (left == 0)
            delete this;
        return left;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        if (!ppv)
            return E_POINTER;
        *ppv = nullptr;
        if (outer)
            return CLASS_E_NOAGGREGATION;
        auto* cmd = new (std::nothrow) HelloZipCommand(verb_);
        if (!cmd)
            return E_OUTOFMEMORY;
        const HRESULT hr = cmd->QueryInterface(riid, ppv);
        cmd->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override
    {
        if (lock)
            g_ObjectCount.fetch_add(1, std::memory_order_relaxed);
        else
            g_ObjectCount.fetch_sub(1, std::memory_order_relaxed);
        return S_OK;
    }

private:
    std::atomic<ULONG> refs_{1};
    VerbKind verb_;
};

// Keeps the module non-unloadable for the whole DllGetClassObject call (including the
// window before ClassFactory is constructed and after it is released here). Without this
// a concurrent DllCanUnloadNow could return S_OK mid-call and unload the DLL.
class ObjectCountGuard
{
public:
    ObjectCountGuard() noexcept { g_ObjectCount.fetch_add(1, std::memory_order_relaxed); }
    ~ObjectCountGuard() noexcept { g_ObjectCount.fetch_sub(1, std::memory_order_relaxed); }
    ObjectCountGuard(const ObjectCountGuard&) = delete;
    ObjectCountGuard& operator=(const ObjectCountGuard&) = delete;
};

} // namespace

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        g_Module = hModule;
        ::DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}

__control_entrypoint(DllExport)
STDAPI DllCanUnloadNow(void)
{
    return g_ObjectCount.load(std::memory_order_relaxed) == 0 ? S_OK : S_FALSE;
}

_Check_return_
STDAPI DllGetClassObject(_In_ REFCLSID rclsid, _In_ REFIID riid, _Outptr_ LPVOID* ppv)
{
    if (!ppv)
        return E_POINTER;
    *ppv = nullptr;
    ObjectCountGuard objectCountGuard;
    VerbKind verb;
    if (rclsid == CLSID_HelloZipRootMenu) verb = VerbKind::RootMenu;
    else if (rclsid == CLSID_HelloZipOpen) verb = VerbKind::Open;
    else if (rclsid == CLSID_HelloZipTest) verb = VerbKind::Test;
    else if (rclsid == CLSID_HelloZipSmartExtract) verb = VerbKind::SmartExtract;
    else if (rclsid == CLSID_HelloZipSmartExtractToFolder) verb = VerbKind::SmartExtractToFolder;
    else if (rclsid == CLSID_HelloZipCompress) verb = VerbKind::Compress;
    else if (rclsid == CLSID_HelloZipHash) verb = VerbKind::Hash;
    else return CLASS_E_CLASSNOTAVAILABLE;

    auto* factory = new (std::nothrow) ClassFactory(verb);
    if (!factory)
        return E_OUTOFMEMORY;
    const HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}
