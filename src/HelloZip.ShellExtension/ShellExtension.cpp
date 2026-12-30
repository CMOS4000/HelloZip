#include <Windows.h>
#include <shlobj_core.h>
#include <shlwapi.h>
#include <shobjidl_core.h>
#include <shellapi.h>

#include <atomic>
#include <climits>
#include <cstring>
#include <cwchar>
#include <iterator>
#include <string>
#include <utility>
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
constexpr uint32_t kFlagExtractHere = 1u << 6;
constexpr uint32_t kFlagExtractToFolder = 1u << 7;
constexpr uint32_t kFlagQuickCompressZip = 1u << 8;
constexpr uint32_t kFlagQuickCompress7z = 1u << 9;
constexpr uint32_t kDefaultMask = 0x3Fu;
constexpr uint32_t kFlagAll = 0x3FFu;

// Single CLSID owned by the standalone HelloZip shell extension. It implements the
// synchronous classic IContextMenu handler (registered under shellex\ContextMenuHandlers),
// so the shell builds the final menu once instead of showing static ExplorerCommandHandler
// entries and hiding them asynchronously (which made the menu flash on Windows 11).
constexpr GUID CLSID_HelloZipContextMenu = { 0x6f2d8c10, 0x3a41, 0x4b9e, { 0x9c, 0x11, 0x41, 0x72, 0x09, 0x55, 0x10, 0x08 } };

enum class VerbKind
{
    Open,
    Test,
    SmartExtract,
    SmartExtractToFolder,
    ExtractHere,
    ExtractToFolder,
    Compress,
    QuickCompressZip,
    QuickCompress7z,
    Hash,
};

struct VerbInfo
{
    VerbKind kind;
    uint32_t flag;
};

constexpr VerbInfo kVerbs[] = {
    { VerbKind::Open, kFlagOpen },
    { VerbKind::Test, kFlagTest },
    { VerbKind::SmartExtract, kFlagSmartExtract },
    { VerbKind::SmartExtractToFolder, kFlagSmartExtractToFolder },
    { VerbKind::ExtractHere, kFlagExtractHere },
    { VerbKind::ExtractToFolder, kFlagExtractToFolder },
    { VerbKind::Compress, kFlagCompress },
    { VerbKind::QuickCompressZip, kFlagQuickCompressZip },
    { VerbKind::QuickCompress7z, kFlagQuickCompress7z },
    { VerbKind::Hash, kFlagHash },
};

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

// Parses the double-NUL-terminated wide path list at DROPFILES::pFiles without every
// DragQueryFileW call rescanning from index 0 (O(N) instead of O(N^2)). Every read is
// bounded by the GlobalSize of the HGLOBAL.
bool AppendWideDropPaths(
    const unsigned char* base, size_t bytes, size_t offset, std::vector<std::wstring>& paths)
{
    if (offset > bytes || (offset % sizeof(wchar_t)) != 0)
        return false;
    size_t position = offset;
    while (position + sizeof(wchar_t) <= bytes) {
        wchar_t ch = 0;
        std::memcpy(&ch, base + position, sizeof(ch));
        if (ch == L'\0')
            return true; // empty string terminates the path list
        const size_t start = position;
        while (position + sizeof(wchar_t) <= bytes) {
            std::memcpy(&ch, base + position, sizeof(ch));
            if (ch == L'\0')
                break;
            position += sizeof(wchar_t);
        }
        if (position + sizeof(wchar_t) > bytes)
            return false; // no terminator before the allocation ends
        const size_t chars = (position - start) / sizeof(wchar_t);
        paths.emplace_back(reinterpret_cast<const wchar_t*>(base + start), chars);
        position += sizeof(wchar_t); // skip the string terminator
    }
    return false; // no double-NUL terminator within GlobalSize
}

bool AppendAnsiDropPaths(
    const unsigned char* base, size_t bytes, size_t offset, std::vector<std::wstring>& paths)
{
    if (offset >= bytes)
        return false;
    size_t position = offset;
    while (position < bytes) {
        const auto* start = base + position;
        const auto* end = static_cast<const unsigned char*>(
            std::memchr(start, 0, bytes - position));
        if (!end)
            return false;
        const size_t length = static_cast<size_t>(end - start);
        if (length == 0)
            return true;
        if (length > static_cast<size_t>(INT_MAX))
            return false;
        const int chars = ::MultiByteToWideChar(
            CP_ACP, 0, reinterpret_cast<const char*>(start), static_cast<int>(length), nullptr, 0);
        if (chars <= 0)
            return false;
        std::wstring value(static_cast<size_t>(chars), L'\0');
        if (::MultiByteToWideChar(
                CP_ACP, 0, reinterpret_cast<const char*>(start), static_cast<int>(length),
                value.data(), chars) != chars)
            return false;
        paths.push_back(std::move(value));
        position += length + 1;
    }
    return false;
}

// Copies the CF_HDROP selection into paths by parsing DROPFILES directly with strict
// GlobalSize bounds checks. Any C++ exception from the COM data object (GetData /
// ReleaseStgMedium included) is contained here so Explorer never sees std::terminate.
void ReadPathsFromDataObject(IDataObject* dataObject, std::vector<std::wstring>& paths)
{
    if (!dataObject)
        return;
    FORMATETC format{};
    format.cfFormat = static_cast<CLIPFORMAT>(CF_HDROP);
    format.dwAspect = DVASPECT_CONTENT;
    format.lindex = -1;
    format.tymed = TYMED_HGLOBAL;
    STGMEDIUM medium{};
    bool hasMedium = false;
    bool locked = false;
    try {
        if (SUCCEEDED(dataObject->GetData(&format, &medium))) {
            hasMedium = true;
            if ((medium.tymed & TYMED_HGLOBAL) != 0 && medium.hGlobal) {
                const SIZE_T bytes = ::GlobalSize(medium.hGlobal);
                if (bytes >= sizeof(DROPFILES)) {
                    const void* raw = ::GlobalLock(medium.hGlobal);
                    if (raw) {
                        locked = true;
                        DROPFILES header{};
                        std::memcpy(&header, raw, sizeof(header));
                        const auto* base = static_cast<const unsigned char*>(raw);
                        const size_t totalBytes = static_cast<size_t>(bytes);
                        if (header.pFiles >= sizeof(DROPFILES) && header.pFiles < totalBytes) {
                            std::vector<std::wstring> parsed;
                            const bool ok = header.fWide
                                ? AppendWideDropPaths(base, totalBytes, header.pFiles, parsed)
                                : AppendAnsiDropPaths(base, totalBytes, header.pFiles, parsed);
                            if (ok)
                                paths.swap(parsed);
                            else
                                paths.clear();
                        }
                    }
                }
            }
        }
    } catch (...) {
        paths.clear();
    }
    try {
        if (locked)
            ::GlobalUnlock(medium.hGlobal);
        if (hasMedium)
            ::ReleaseStgMedium(&medium);
    } catch (...) {
        paths.clear();
    }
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

std::wstring CreatePathsListPath()
{
    std::vector<wchar_t> buffer(MAX_PATH + 1);
    const DWORD length = ::GetTempPathW(static_cast<DWORD>(buffer.size()), buffer.data());
    if (length == 0 || length >= buffer.size())
        return L"";
    std::wstring directory(buffer.data(), length);
    if (!directory.empty() && directory.back() != L'\\' && directory.back() != L'/')
        directory.push_back(L'\\');
    GUID guid{};
    if (FAILED(::CoCreateGuid(&guid)))
        return L"";
    wchar_t guidText[64]{};
    if (::StringFromGUID2(guid, guidText, static_cast<int>(std::size(guidText))) <= 0)
        return L"";
    std::wstring id(guidText);
    if (id.size() >= 2 && id.front() == L'{' && id.back() == L'}')
        id = id.substr(1, id.size() - 2);
    return directory + L"hz-paths-" + id + L".lst";
}

bool WritePathsListFile(const std::wstring& listPath, const std::vector<std::wstring>& paths)
{
    HANDLE file = ::CreateFileW(
        listPath.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
        FILE_ATTRIBUTE_TEMPORARY | FILE_ATTRIBUTE_NOT_CONTENT_INDEXED, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return false;
    bool ok = true;
    for (const auto& path : paths) {
        if (path.size() > static_cast<size_t>(INT_MAX) ||
            path.find(L'\0') != std::wstring::npos ||
            path.find(L'\r') != std::wstring::npos ||
            path.find(L'\n') != std::wstring::npos) {
            ok = false;
            break;
        }
        const int length = static_cast<int>(path.size());
        const int needed = ::WideCharToMultiByte(
            CP_UTF8, 0, path.c_str(), length, nullptr, 0, nullptr, nullptr);
        if (needed <= 0) {
            ok = false;
            break;
        }
        std::string utf8(static_cast<size_t>(needed), '\0');
        if (::WideCharToMultiByte(
                CP_UTF8, 0, path.c_str(), length, utf8.data(), needed, nullptr, nullptr) != needed) {
            ok = false;
            break;
        }
        utf8.push_back('\n');
        size_t offset = 0;
        while (offset < utf8.size()) {
            DWORD written = 0;
            if (!::WriteFile(
                    file, utf8.data() + offset, static_cast<DWORD>(utf8.size() - offset),
                    &written, nullptr) ||
                written == 0) {
                ok = false;
                break;
            }
            offset += written;
        }
        if (!ok)
            break;
    }
    if (ok && !::FlushFileBuffers(file))
        ok = false;
    ::CloseHandle(file);
    if (!ok)
        ::DeleteFileW(listPath.c_str());
    return ok;
}

HRESULT LaunchApp(const wchar_t* switchName, const std::vector<std::wstring>& paths)
{
    if (paths.empty())
        return S_OK;
    const std::wstring exe = GetSiblingAppExe();
    if (exe.empty())
        return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
    // Keep inline command lines comfortably below the Windows 32,767-character limit; a
    // large multi-selection is handed over through a UTF-8 path-list temp file instead of
    // silently failing inside Explorer (SHELL-01).
    constexpr size_t kMaxInlineCommandChars = 30000;
    // End-of-options marker: file names (e.g. "-archive.zip") must always be treated as paths.
    std::wstring cmd = QuoteArg(exe) + L" " + switchName + L" --";
    bool usePathsFile = false;
    for (const auto& path : paths) {
        const std::wstring quoted = QuoteArg(path);
        if (cmd.size() + 1 + quoted.size() > kMaxInlineCommandChars) {
            usePathsFile = true;
            break;
        }
        cmd.push_back(L' ');
        cmd += quoted;
    }
    std::wstring pathsListPath;
    if (usePathsFile) {
        pathsListPath = CreatePathsListPath();
        if (pathsListPath.empty())
            return HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND);
        if (!WritePathsListFile(pathsListPath, paths)) {
            // WritePathsListFile only creates with CREATE_NEW and deletes its own file when a
            // post-create write fails; never delete a pre-existing file it did not create.
            return HRESULT_FROM_WIN32(ERROR_WRITE_FAULT);
        }
        cmd = QuoteArg(exe) + L" " + switchName + L" --paths-file " + QuoteArg(pathsListPath);
        if (cmd.size() >= 32760) {
            ::DeleteFileW(pathsListPath.c_str());
            return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
        }
    }
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    std::vector<wchar_t> mutableCmd(cmd.begin(), cmd.end());
    mutableCmd.push_back(L'\0');
    if (!::CreateProcessW(exe.c_str(), mutableCmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) {
        const DWORD error = ::GetLastError();
        if (!pathsListPath.empty())
            ::DeleteFileW(pathsListPath.c_str());
        return HRESULT_FROM_WIN32(error);
    }
    ::CloseHandle(pi.hThread);
    ::CloseHandle(pi.hProcess);
    return S_OK;
}

const wchar_t* TitleFor(VerbKind verb, bool english)
{
    switch (verb) {
    case VerbKind::Open: return english ? L"Open archive" : L"\u6253\u5f00\u538b\u7f29\u5305";
    case VerbKind::Test: return english ? L"Test archive" : L"\u6d4b\u8bd5\u538b\u7f29\u5305";
    case VerbKind::SmartExtract: return english ? L"Smart extract" : L"\u667a\u80fd\u89e3\u538b";
    case VerbKind::SmartExtractToFolder: return english ? L"Smart extract to folder" : L"\u667a\u80fd\u89e3\u538b\u5230\u6587\u4ef6\u5939";
    case VerbKind::ExtractHere: return english ? L"Extract here" : L"\u89e3\u538b\u5230\u6b64\u5904";
    case VerbKind::ExtractToFolder: return english ? L"Extract to folder" : L"\u89e3\u538b\u5230\u6587\u4ef6\u5939";
    case VerbKind::Compress: return english ? L"New archive" : L"\u65b0\u5efa\u538b\u7f29\u5305";
    case VerbKind::QuickCompressZip: return english ? L"Compress to .zip" : L"\u538b\u7f29\u4e3a .zip";
    case VerbKind::QuickCompress7z: return english ? L"Compress to .7z" : L"\u538b\u7f29\u4e3a .7z";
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
    case VerbKind::ExtractHere: return L"--extract-here";
    case VerbKind::ExtractToFolder: return L"--extract-to-folder";
    case VerbKind::Compress: return L"--compress";
    case VerbKind::QuickCompressZip: return L"--compress-zip";
    case VerbKind::QuickCompress7z: return L"--compress-7z";
    case VerbKind::Hash: return L"--hash";
    }
    return L"--open";
}

bool VerbAppliesToSelection(
    VerbKind verb, bool allArc, bool singleFile, bool singleArc, bool showCompressOnSingleArc)
{
    switch (verb) {
    case VerbKind::Open:
    case VerbKind::Test:
    case VerbKind::SmartExtract:
    case VerbKind::SmartExtractToFolder:
    case VerbKind::ExtractHere:
    case VerbKind::ExtractToFolder:
        // All archive verbs share the same strict rule: visible only when every
        // selected item is an archive file.
        return allArc;
    case VerbKind::Compress:
    case VerbKind::QuickCompressZip:
    case VerbKind::QuickCompress7z:
        return !(singleArc && !showCompressOnSingleArc);
    case VerbKind::Hash:
        return singleFile;
    }
    return false;
}

// Renders the executable icon into a 32bpp alpha bitmap usable by MENUITEMINFO.hbmpItem.
HBITMAP CreateMenuIconBitmap(const std::wstring& exePath)
{
    if (exePath.empty())
        return nullptr;
    const int cx = ::GetSystemMetrics(SM_CXSMICON);
    const int cy = ::GetSystemMetrics(SM_CYSMICON);
    if (cx <= 0 || cy <= 0)
        return nullptr;
    HICON largeIcon = nullptr;
    HICON smallIcon = nullptr;
    if (FAILED(::SHDefExtractIconW(exePath.c_str(), 0, 0, &largeIcon, &smallIcon, MAKELONG(32, cx)))) {
        if (largeIcon)
            ::DestroyIcon(largeIcon);
        if (smallIcon)
            ::DestroyIcon(smallIcon);
        return nullptr;
    }
    HICON icon = smallIcon ? smallIcon : largeIcon;
    if (!icon) {
        if (largeIcon)
            ::DestroyIcon(largeIcon);
        if (smallIcon)
            ::DestroyIcon(smallIcon);
        return nullptr;
    }

    HDC screen = ::GetDC(nullptr);
    if (!screen) {
        if (largeIcon)
            ::DestroyIcon(largeIcon);
        if (smallIcon)
            ::DestroyIcon(smallIcon);
        return nullptr;
    }

    BITMAPINFOHEADER header{};
    header.biSize = sizeof(header);
    header.biWidth = cx;
    header.biHeight = -cy;
    header.biPlanes = 1;
    header.biBitCount = 32;
    header.biCompression = BI_RGB;
    void* bits = nullptr;
    HBITMAP bitmap = ::CreateDIBSection(
        screen, reinterpret_cast<const BITMAPINFO*>(&header), DIB_RGB_COLORS, &bits, nullptr, 0);
    if (bitmap) {
        HDC memory = ::CreateCompatibleDC(screen);
        if (memory) {
            HGDIOBJ old = ::SelectObject(memory, bitmap);
            ::DrawIconEx(memory, 0, 0, icon, cx, cy, 0, nullptr, DI_NORMAL);
            if (old)
                ::SelectObject(memory, old);
            ::DeleteDC(memory);
        } else {
            ::DeleteObject(bitmap);
            bitmap = nullptr;
        }
    }
    ::ReleaseDC(nullptr, screen);
    if (largeIcon)
        ::DestroyIcon(largeIcon);
    if (smallIcon)
        ::DestroyIcon(smallIcon);
    return bitmap;
}

bool InsertVerbItem(HMENU menu, UINT position, UINT id, const wchar_t* text, HBITMAP bitmap)
{
    MENUITEMINFOW info{};
    info.cbSize = sizeof(info);
    info.fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_STRING;
    info.fType = MFT_STRING;
    info.fState = MFS_ENABLED;
    info.wID = id;
    info.cch = static_cast<UINT>(::wcslen(text));
    info.dwTypeData = const_cast<LPWSTR>(text);
    if (bitmap) {
        info.fMask |= MIIM_BITMAP;
        info.hbmpItem = bitmap;
    }
    return ::InsertMenuItemW(menu, position, TRUE, &info) != FALSE;
}

bool InsertCascadeRoot(HMENU menu, UINT position, HMENU submenu, const wchar_t* text, HBITMAP bitmap)
{
    MENUITEMINFOW info{};
    info.cbSize = sizeof(info);
    info.fMask = MIIM_FTYPE | MIIM_STATE | MIIM_STRING | MIIM_SUBMENU;
    info.fType = MFT_STRING;
    info.fState = MFS_ENABLED;
    info.hSubMenu = submenu;
    info.cch = static_cast<UINT>(::wcslen(text));
    info.dwTypeData = const_cast<LPWSTR>(text);
    if (bitmap) {
        info.fMask |= MIIM_BITMAP;
        info.hbmpItem = bitmap;
    }
    return ::InsertMenuItemW(menu, position, TRUE, &info) != FALSE;
}

class HelloZipContextMenu final : public IShellExtInit, public IContextMenu
{
public:
    HelloZipContextMenu()
    {
        g_ObjectCount.fetch_add(1, std::memory_order_relaxed);
    }

    ~HelloZipContextMenu()
    {
        ClearIconBitmap();
        g_ObjectCount.fetch_sub(1, std::memory_order_relaxed);
    }

    HelloZipContextMenu(const HelloZipContextMenu&) = delete;
    HelloZipContextMenu& operator=(const HelloZipContextMenu&) = delete;

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv)
            return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IShellExtInit) {
            *ppv = static_cast<IShellExtInit*>(this);
            AddRef();
            return S_OK;
        }
        if (riid == IID_IContextMenu) {
            *ppv = static_cast<IContextMenu*>(this);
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

    HRESULT STDMETHODCALLTYPE Initialize(PCIDLIST_ABSOLUTE, IDataObject* pdtobj, HKEY) override
    {
        paths_.clear();
        ClearIconBitmap();
        commandMap_.clear();
        ReadPathsFromDataObject(pdtobj, paths_);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE QueryContextMenu(
        HMENU hmenu, UINT indexMenu, UINT idCmdFirst, UINT idCmdLast, UINT uFlags) override
    {
        try {
            commandMap_.clear();
            ClearIconBitmap();
            if (!hmenu)
                return E_INVALIDARG;
            if ((uFlags & CMF_DEFAULTONLY) != 0)
                return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, 0);
            if (paths_.empty())
                return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, 0);
            if (idCmdLast < idCmdFirst)
                return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, 0);

            const bool cascaded = ReadOptionDword(L"CascadedExplorerMenu", 1) != 0;
            const uint32_t mask = ReadOptionDword(L"ExplorerContextMenuMask", kDefaultMask) & kFlagAll;
            const bool compressSingleArchive = ReadOptionDword(L"CompressSingleArchive", 0) != 0;
            const bool hideIcons = ReadOptionDword(L"HideExplorerMenuIcons", 0) != 0;
            const bool english = UseEnglishUi();

            bool allArc = true;
            for (const auto& path : paths_) {
                // Filter by extension first so a large non-archive selection never probes the
                // filesystem on the Explorer UI thread; directories named like "folder.zip"
                // still fail the PathIsDirectoryW check below.
                if (!HasArchiveExtension(path) || ::PathIsDirectoryW(path.c_str())) {
                    allArc = false;
                    break;
                }
            }
            const bool singleItem = paths_.size() == 1;
            const bool singleFile = singleItem && !::PathIsDirectoryW(paths_[0].c_str());
            const bool singleArc = singleFile && allArc;

            std::vector<VerbKind> visible;
            visible.reserve(std::size(kVerbs));
            for (const auto& verb : kVerbs) {
                if ((mask & verb.flag) == 0)
                    continue;
                if (!VerbAppliesToSelection(
                        verb.kind, allArc, singleFile, singleArc, compressSingleArchive)) {
                    continue;
                }
                visible.push_back(verb.kind);
            }
            if (visible.empty())
                return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, 0);

            const UINT maxCommands = idCmdLast - idCmdFirst + 1;
            if (visible.size() > maxCommands)
                visible.resize(maxCommands);
            commandMap_.reserve(visible.size());

            if (!hideIcons) {
                const std::wstring exe = GetSiblingAppExe();
                if (!exe.empty())
                    iconBitmap_ = CreateMenuIconBitmap(exe);
            }

            if (cascaded) {
                HMENU submenu = ::CreatePopupMenu();
                if (!submenu)
                    return E_OUTOFMEMORY;
                UINT subPosition = 0;
                for (VerbKind kind : visible) {
                    const UINT id = idCmdFirst + static_cast<UINT>(commandMap_.size());
                    if (!InsertVerbItem(submenu, subPosition, id, TitleFor(kind, english), iconBitmap_)) {
                        ::DestroyMenu(submenu);
                        return E_FAIL;
                    }
                    commandMap_.push_back(kind);
                    ++subPosition;
                }
                if (!InsertCascadeRoot(hmenu, indexMenu, submenu, L"HelloZip", iconBitmap_)) {
                    ::DestroyMenu(submenu);
                    commandMap_.clear();
                    return E_FAIL;
                }
            } else {
                UINT position = indexMenu;
                for (VerbKind kind : visible) {
                    const UINT id = idCmdFirst + static_cast<UINT>(commandMap_.size());
                    if (!InsertVerbItem(hmenu, position, id, TitleFor(kind, english), iconBitmap_)) {
                        commandMap_.clear();
                        return E_FAIL;
                    }
                    commandMap_.push_back(kind);
                    ++position;
                }
            }
            return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, static_cast<ULONG>(commandMap_.size()));
        } catch (...) {
            ClearIconBitmap();
            commandMap_.clear();
            return E_FAIL;
        }
    }

    HRESULT STDMETHODCALLTYPE InvokeCommand(LPCMINVOKECOMMANDINFO lpici) override
    {
        if (!lpici)
            return E_INVALIDARG;
        try {
            // lpVerb is MAKEINTRESOURCEA(offset); offset 0 is represented by a null pointer,
            // which is a valid first command rather than an invalid argument.
            const UINT_PTR raw = reinterpret_cast<UINT_PTR>(lpici->lpVerb);
            if ((raw >> 16) != 0)
                return E_INVALIDARG;
            const UINT offset = static_cast<UINT>(raw & 0xFFFFu);
            if (offset >= commandMap_.size())
                return E_INVALIDARG;
            return LaunchApp(SwitchFor(commandMap_[offset]), paths_);
        } catch (...) {
            return E_FAIL;
        }
    }

    HRESULT STDMETHODCALLTYPE GetCommandString(
        UINT_PTR idCmd, UINT uType, UINT*, LPSTR pszName, UINT cchMax) override
    {
        try {
            if (idCmd >= commandMap_.size())
                return E_FAIL;
            const UINT kind = uType & 0x3u;
            if (kind == 2 /* GCS_VALIDATEA / GCS_VALIDATEW */)
                return S_OK;
            if (!pszName || cchMax == 0)
                return E_FAIL;
            const wchar_t* text = TitleFor(commandMap_[static_cast<size_t>(idCmd)], UseEnglishUi());
            if (uType & GCS_UNICODE) {
                wchar_t* destination = reinterpret_cast<wchar_t*>(pszName);
                if (::wcslen(text) + 1 > cchMax)
                    return E_FAIL;
                ::wcsncpy_s(destination, cchMax, text, _TRUNCATE);
                return S_OK;
            }
            char* destination = pszName;
            const int written = ::WideCharToMultiByte(
                CP_ACP, 0, text, -1, destination, static_cast<int>(cchMax), nullptr, nullptr);
            if (written <= 0)
                return E_FAIL;
            return S_OK;
        } catch (...) {
            return E_FAIL;
        }
    }

private:
    void ClearIconBitmap() noexcept
    {
        if (iconBitmap_) {
            ::DeleteObject(iconBitmap_);
            iconBitmap_ = nullptr;
        }
    }

    std::atomic<ULONG> refs_{1};
    std::vector<std::wstring> paths_;
    std::vector<VerbKind> commandMap_;
    HBITMAP iconBitmap_ = nullptr;
};

class ClassFactory final : public IClassFactory
{
public:
    ClassFactory()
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
        auto* handler = new (std::nothrow) HelloZipContextMenu();
        if (!handler)
            return E_OUTOFMEMORY;
        const HRESULT hr = handler->QueryInterface(riid, ppv);
        handler->Release();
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
    if (rclsid != CLSID_HelloZipContextMenu)
        return CLASS_E_CLASSNOTAVAILABLE;

    auto* factory = new (std::nothrow) ClassFactory();
    if (!factory)
        return E_OUTOFMEMORY;
    const HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}
