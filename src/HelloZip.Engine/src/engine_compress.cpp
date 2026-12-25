#include "internal.h"
#include "engine_routing.h"

#include <algorithm>
#include <cerrno>
#include <cwchar>
#include <cwctype>
#include <new>
#include <set>
#include <unordered_map>

namespace {

constexpr PROPID kPidPath = 3;
constexpr PROPID kPidIsDir = 6;
constexpr PROPID kPidSize = 7;
constexpr PROPID kPidAttrib = 9;
constexpr PROPID kPidCTime = 10;
constexpr PROPID kPidATime = 11;
constexpr PROPID kPidMTime = 12;
constexpr PROPID kPidIsAnti = 21;

std::wstring Trim(const std::wstring& value)
{
    size_t first = 0;
    while (first < value.size() && std::iswspace(value[first]))
        ++first;
    size_t last = value.size();
    while (last > first && std::iswspace(value[last - 1]))
        --last;
    return value.substr(first, last - first);
}

std::wstring Lower(std::wstring value)
{
    for (auto& c : value)
        c = static_cast<wchar_t>(std::towlower(c));
    return value;
}

constexpr size_t kMaxPasswordLength = 4096; // callbacks use a 4097-wchar buffer including NUL
std::atomic<uint64_t> g_tempSequence{0};

std::wstring MakeTempSuffix(const wchar_t* tag)
{
    const uint64_t seq = g_tempSequence.fetch_add(1, std::memory_order_relaxed) + 1;
    std::wstring randomHex;
    // A random component keeps staging names unguessable in shared output
    // directories; pid/tick/sequence still guarantee uniqueness if the RNG
    // were ever unavailable.
    if (!hz::GenerateRandomHex(&randomHex, 16))
        randomHex.clear();
    wchar_t suffix[192]{};
    swprintf_s(
        suffix, L".%s-%lu-%llu-%llu%s%s", tag, ::GetCurrentProcessId(),
        static_cast<unsigned long long>(::GetTickCount64()),
        static_cast<unsigned long long>(seq),
        randomHex.empty() ? L"" : L"-", randomHex.c_str());
    return suffix;
}

std::wstring NormalizeRelArchivePath(const wchar_t* raw)
{
    std::wstring out = raw ? raw : L"";
    for (auto& ch : out) {
        if (ch == L'\\')
            ch = L'/';
    }
    while (!out.empty() && out.back() == L'/')
        out.pop_back();
    return out;
}

// Canonical comparison key for archive entry paths: separators unified to '/',
// trailing separators removed, and Unicode simple-uppercase folding via
// LCMapStringEx(LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE). This makes keys agree
// with how NTFS compares names (e.g. "Ä" and "ä", Cyrillic/Greek variants) and
// makes paths reported by handlers with '\' separators comparable with the
// '/'-normalized rename targets (R2-N1 / R2-N3).
std::wstring ArchivePathKey(const std::wstring& path)
{
    return hz::FoldUnicodeCase(NormalizeRelArchivePath(path.c_str()));
}

bool HasVolumeSetSuffix(const std::wstring& path)
{
    return path.size() > 4 &&
        _wcsicmp(path.c_str() + path.size() - 4, L".001") == 0;
}

bool ParseBool(const std::wstring& value, bool* out)
{
    const std::wstring v = Lower(Trim(value));
    if (v == L"1" || v == L"true" || v == L"on" || v == L"yes") {
        *out = true;
        return true;
    }
    if (v == L"0" || v == L"false" || v == L"off" || v == L"no") {
        *out = false;
        return true;
    }
    return false;
}

bool ParseUnsigned(const std::wstring& value, uint32_t minimum, uint32_t maximum, uint32_t* out)
{
    const std::wstring v = Trim(value);
    if (v.empty())
        return false;
    wchar_t* end = nullptr;
    errno = 0;
    const unsigned long parsed = std::wcstoul(v.c_str(), &end, 10);
    if (errno != 0 || end == v.c_str() || *end != L'\0')
        return false;
    if (parsed < minimum || parsed > maximum)
        return false;
    *out = static_cast<uint32_t>(parsed);
    return true;
}

bool ParseVolumeSize(const std::wstring& value, uint64_t* out)
{
    if (!out)
        return false;
    std::wstring v = Lower(Trim(value));
    if (v == L"off" || v == L"none" || v == L"0") {
        *out = 0;
        return true;
    }
    uint64_t multiplier = 1;
    if (!v.empty()) {
        switch (v.back()) {
        case L'k': multiplier = 1024ull; v.pop_back(); break;
        case L'm': multiplier = 1024ull * 1024ull; v.pop_back(); break;
        case L'g': multiplier = 1024ull * 1024ull * 1024ull; v.pop_back(); break;
        case L't': multiplier = 1024ull * 1024ull * 1024ull * 1024ull; v.pop_back(); break;
        default: break;
        }
    }
    if (v.empty())
        return false;
    uint64_t amount = 0;
    for (wchar_t c : v) {
        if (c < L'0' || c > L'9')
            return false;
        const uint64_t digit = static_cast<uint64_t>(c - L'0');
        if (amount > (UINT64_MAX - digit) / 10)
            return false;
        amount = amount * 10 + digit;
    }
    if (amount == 0 || amount > (UINT64_MAX / multiplier))
        return false;
    *out = amount * multiplier;
    return true;
}

std::wstring BaseName(const std::wstring& path)
{
    std::wstring value = path;
    while (value.size() > 1 && (value.back() == L'\\' || value.back() == L'/'))
        value.pop_back();
    const size_t slash = value.find_last_of(L"\\/");
    if (slash == std::wstring::npos)
        return value;
    return value.substr(slash + 1);
}

struct InputItem
{
    std::wstring archivePath; // '/' separators
    std::wstring fullPath;    // absolute filesystem path
    bool isDir = false;
    uint64_t size = 0;
    uint64_t mtime = 0;
    uint64_t ctime = 0;
    uint64_t atime = 0;
    bool hasCtime = false;
    bool hasAtime = false;
    uint32_t attrib = 0;
    int32_t indexInArchive = -1; // >= 0 means "copy unchanged from existing archive"
    bool renameOnly = false;     // when indexInArchive >= 0: update props only, keep data
};

inline uint64_t FileTimeToU64(const FILETIME& ft) noexcept
{
    return (static_cast<uint64_t>(ft.dwHighDateTime) << 32) | ft.dwLowDateTime;
}

int32_t __stdcall StaticPasswordCallback(void* userData, wchar_t* outPassword, uint32_t maxChars)
{
    if (!userData || !outPassword || maxChars == 0)
        return 0;
    const auto* pwd = static_cast<const std::wstring*>(userData);
    if (pwd->empty())
        return 0;
    const size_t copied = std::min<size_t>(pwd->size(), static_cast<size_t>(maxChars - 1));
    std::wmemcpy(outPassword, pwd->data(), copied);
    outPassword[copied] = L'\0';
    return 1;
}

// Data-encrypted 7z/ZIP archives keep their headers readable, so Open() succeeds
// with any password and the old encrypted streams were previously copied without
// ever being verified. Header-encrypted 7z archives can still be legacy mixed
// packages whose items use other passwords (or no password at all). Therefore,
// before append/rename/delete touches any archive that has encrypted items, test
// every existing encrypted (non-directory) item with the supplied password, even
// when the header itself was already decrypted by Open().
// Only a successful test allows the mutation; a mismatched password must never
// create an archive whose items use different passwords.
HRESULT VerifyExistingEncryptedItems(
    HZ_Archive* archive, const std::wstring& password, const HZ_Control* control)
{
    if (!archive)
        return E_INVALIDARG;
    std::vector<uint32_t> encryptedIndices;
    for (uint32_t i = 0; i < archive->itemCount; ++i) {
        HZ_EntryInfo info{};
        const HRESULT infoHr = HZ_GetItemInfo(archive, i, &info);
        if (FAILED(infoHr))
            return infoHr;
        if (info.isEncrypted && !info.isDir)
            encryptedIndices.push_back(i);
    }
    if (encryptedIndices.empty())
        return S_OK;
    if (password.empty()) {
        return FailEngine(
            archive->engine, E_ACCESSDENIED,
            L"Archive '%s' has encrypted items; the correct password is required to modify it",
            archive->archivePath.c_str());
    }
    std::wstring passwordCopy = password;
    const HRESULT hr = HZ_ExtractArchive(
        archive, encryptedIndices.data(), static_cast<uint32_t>(encryptedIndices.size()),
        nullptr, 1 /* testOnly */, 0, control, nullptr, StaticPasswordCallback,
        nullptr, &passwordCopy);
    if (SUCCEEDED(hr))
        return S_OK;
    if (hr == E_ABORT)
        return FailEngine(archive->engine, hr, L"Verifying the archive password was cancelled");
    // Note: for header-encrypted archives Open() already proved the header password,
    // so a failure here means at least one encrypted item does not decrypt with the
    // same password (legacy mixed-password package) or is corrupt. Both are reported
    // conservatively as E_ACCESSDENIED and the archive is left untouched.
    return FailEngine(
        archive->engine, E_ACCESSDENIED,
        L"Could not verify the supplied password against the existing encrypted items "
        L"in '%s' (status %s); the archive was not modified",
        archive->archivePath.c_str(), FormatHResult(hr).c_str());
}

bool AddUniqueItem(
    HZ_Engine* engine, std::vector<InputItem>& items,
    std::set<std::wstring>& seen, InputItem&& item)
{
    const std::wstring key = Lower(item.archivePath);
    if (!seen.insert(key).second) {
        FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_DUP_NAME),
            L"Two inputs would be stored under the same archive path '%s'",
            item.archivePath.c_str());
        return false;
    }
    items.push_back(std::move(item));
    return true;
}

bool AppendDirectoryContents(
    HZ_Engine* engine, const std::wstring& directoryAbs,
    const std::wstring& archivePrefix, std::vector<InputItem>& items,
    std::set<std::wstring>& seen)
{
    std::wstring pattern = ToExtendedPath(directoryAbs);
    if (!pattern.empty() && pattern.back() != L'\\')
        pattern.push_back(L'\\');
    pattern.push_back(L'*');

    WIN32_FIND_DATAW fd{};
    HANDLE find = ::FindFirstFileExW(
        pattern.c_str(), FindExInfoBasic, &fd, FindExSearchNameMatch,
        nullptr, FIND_FIRST_EX_LARGE_FETCH);
    if (find == INVALID_HANDLE_VALUE) {
        const DWORD error = ::GetLastError();
        if (error == ERROR_FILE_NOT_FOUND)
            return true;
        FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not enumerate directory '%s': %s", directoryAbs.c_str(),
            FormatLastWin32Error(error).c_str());
        return false;
    }

    bool ok = true;
    do {
        if (std::wcscmp(fd.cFileName, L".") == 0 ||
            std::wcscmp(fd.cFileName, L"..") == 0)
            continue;
        const bool isDir = (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        const bool isReparse = (fd.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        InputItem child;
        child.archivePath = archivePrefix + L"/" + fd.cFileName;
        child.fullPath = directoryAbs + L"\\" + fd.cFileName;
        child.isDir = isDir;
        child.size = isDir
            ? 0
            : ((static_cast<uint64_t>(fd.nFileSizeHigh) << 32) | fd.nFileSizeLow);
        child.mtime = FileTimeToU64(fd.ftLastWriteTime);
        child.ctime = FileTimeToU64(fd.ftCreationTime);
        child.atime = FileTimeToU64(fd.ftLastAccessTime);
        child.hasCtime = child.ctime != 0;
        child.hasAtime = child.atime != 0;
        child.attrib = fd.dwFileAttributes;
        if (!AddUniqueItem(engine, items, seen, std::move(child))) {
            ok = false;
            break;
        }
        // Do not follow directory reparse points/junctions during a recursive
        // scan. This prevents cycles and escaping the selected tree.
        if (isDir && !isReparse) {
            if (!AppendDirectoryContents(
                    engine, directoryAbs + L"\\" + fd.cFileName,
                    archivePrefix + L"/" + fd.cFileName, items, seen)) {
                ok = false;
                break;
            }
        }
    } while (::FindNextFileW(find, &fd));
    const DWORD lastError = ::GetLastError();
    ::FindClose(find);
    if (ok && lastError != ERROR_NO_MORE_FILES) {
        FailEngine(
            engine, HRESULT_FROM_WIN32(lastError),
            L"Directory enumeration failed for '%s': %s", directoryAbs.c_str(),
            FormatLastWin32Error(lastError).c_str());
        ok = false;
    }
    return ok;
}

HRESULT CollectInputItems(
    HZ_Engine* engine, const wchar_t* const* inputPaths, uint32_t inputCount,
    std::vector<InputItem>* outItems)
{
    if (!engine || !inputPaths || inputCount == 0 || !outItems)
        return E_INVALIDARG;
    outItems->clear();
    std::set<std::wstring> seen;
    for (uint32_t i = 0; i < inputCount; ++i) {
        if (!inputPaths[i] || !inputPaths[i][0]) {
            return FailEngine(
                engine, E_INVALIDARG, L"Input path %u is empty", i);
        }
        const std::wstring absolute = GetFullPathString(inputPaths[i]);
        if (absolute.empty()) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(::GetLastError()),
                L"Could not resolve input path '%s'", inputPaths[i]);
        }
        WIN32_FILE_ATTRIBUTE_DATA data{};
        if (!::GetFileAttributesExW(
                ToExtendedPath(absolute).c_str(), GetFileExInfoStandard, &data)) {
            const DWORD error = ::GetLastError();
            return FailEngine(
                engine, HRESULT_FROM_WIN32(error),
                L"Input path was not found or is inaccessible: '%s' (%s)",
                absolute.c_str(), FormatLastWin32Error(error).c_str());
        }
        const std::wstring name = BaseName(absolute);
        if (name.empty() || name == L"." || name == L".." ||
            name.find(L':') != std::wstring::npos) {
            return FailEngine(
                engine, E_INVALIDARG, L"Unsupported input root name in '%s'", absolute.c_str());
        }
        const bool isDir = (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        InputItem root;
        root.archivePath = name;
        root.fullPath = absolute;
        root.isDir = isDir;
        root.size = isDir
            ? 0
            : ((static_cast<uint64_t>(data.nFileSizeHigh) << 32) | data.nFileSizeLow);
        root.mtime = FileTimeToU64(data.ftLastWriteTime);
        root.ctime = FileTimeToU64(data.ftCreationTime);
        root.atime = FileTimeToU64(data.ftLastAccessTime);
        root.hasCtime = root.ctime != 0;
        root.hasAtime = root.atime != 0;
        root.attrib = data.dwFileAttributes;
        if (!AddUniqueItem(engine, *outItems, seen, std::move(root)))
            return E_FAIL;
        if (isDir && (data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0) {
            if (!AppendDirectoryContents(engine, absolute, name, *outItems, seen))
                return E_FAIL;
        }
    }
    return S_OK;
}

enum class OptKind
{
    UInt,
    Bool,
    String
};

struct OptionSpec
{
    std::wstring name;
    OptKind kind = OptKind::String;
    uint32_t uintValue = 0;
    bool boolValue = false;
    std::wstring stringValue;
    bool isEncryptionMethod = false;
};

HRESULT ParseOptions(
    HZ_Engine* engine, const std::wstring& formatLower, const wchar_t* optionsKv,
    bool passwordDefined, bool encryptHeaders, std::vector<OptionSpec>* out,
    bool* outOverwrite, bool* outAppend, uint64_t* outVolumeSize)
{
    out->clear();
    if (outOverwrite)
        *outOverwrite = false;
    if (outAppend)
        *outAppend = false;
    if (outVolumeSize)
        *outVolumeSize = 0;
    bool hasEncryptionMethod = false;
    if (optionsKv && optionsKv[0]) {
        const std::wstring all = optionsKv;
        size_t start = 0;
        while (start <= all.size()) {
            size_t end = all.find_first_of(L";\r\n", start);
            if (end == std::wstring::npos)
                end = all.size();
            const std::wstring token = Trim(all.substr(start, end - start));
            start = end + 1;
            if (token.empty())
                continue;
            const size_t equals = token.find(L'=');
            if (equals == std::wstring::npos)
                return FailEngine(
                    engine, E_INVALIDARG, L"Option '%s' must use key=value syntax", token.c_str());
            const std::wstring key = Lower(Trim(token.substr(0, equals)));
            const std::wstring value = Trim(token.substr(equals + 1));
            if (key.empty() || value.empty())
                return FailEngine(
                    engine, E_INVALIDARG, L"Option '%s' has an empty key or value", token.c_str());

            OptionSpec spec;
            if (key == L"level" || key == L"x") {
                uint32_t parsed = 0;
                if (!ParseUnsigned(value, 0, 22, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid level '%s' (expected 0..22)", value.c_str());
                spec.name = L"x";
                spec.kind = OptKind::UInt;
                spec.uintValue = parsed;
            } else if (key == L"method" || key == L"m") {
                spec.name = L"m";
                spec.kind = OptKind::String;
                spec.stringValue = value;
            } else if (key == L"threads" || key == L"mt") {
                uint32_t parsed = 0;
                if (!ParseUnsigned(value, 1, 256, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid threads '%s' (expected 1..256)", value.c_str());
                spec.name = L"mt";
                spec.kind = OptKind::UInt;
                spec.uintValue = parsed;
            } else if (key == L"solid" || key == L"s") {
                if (formatLower != L"7z")
                    return FailEngine(engine, E_INVALIDARG, L"Option '%s' is only supported for 7z", key.c_str());
                bool parsed = false;
                if (!ParseBool(value, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid boolean '%s' for solid", value.c_str());
                spec.name = L"s";
                spec.kind = OptKind::Bool;
                spec.boolValue = parsed;
            } else if (key == L"dict" || key == L"dictionary" || key == L"d") {
                spec.name = L"d";
                spec.kind = OptKind::String;
                spec.stringValue = value;
            } else if (key == L"fb" || key == L"order") {
                uint32_t parsed = 0;
                if (!ParseUnsigned(value, 2, 273, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid word size '%s' (expected 2..273)", value.c_str());
                spec.name = L"fb";
                spec.kind = OptKind::UInt;
                spec.uintValue = parsed;
            } else if (key == L"tm" || key == L"tc" || key == L"ta") {
                bool parsed = false;
                if (!ParseBool(value, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid boolean '%s' for %s", value.c_str(), key.c_str());
                spec.name = key;
                spec.kind = OptKind::Bool;
                spec.boolValue = parsed;
            } else if (key == L"snl" || key == L"snh" || key == L"sns" || key == L"snt") {
                // Removed on purpose: the engine does not collect link/ADS/security
                // properties, so these options used to be forwarded to the 7z handler
                // and made compression fail. They are rejected as unsupported options
                // and are never passed to the handler (raw=... remains an unchecked
                // expert escape hatch).
                return FailEngine(
                    engine, E_NOTIMPL,
                    L"Option '%s' is not supported; links, alternate data streams and "
                    L"security descriptors are not stored by this engine", key.c_str());
            } else if (key == L"raw") {
                // Space-separated custom 7-Zip ISetProperties key=value tokens.
                size_t rs = 0;
                while (rs < value.size()) {
                    while (rs < value.size() && std::iswspace(value[rs]))
                        ++rs;
                    if (rs >= value.size())
                        break;
                    size_t re = rs;
                    while (re < value.size() && !std::iswspace(value[re]))
                        ++re;
                    const std::wstring rawTok = value.substr(rs, re - rs);
                    rs = re;
                    const size_t eq = rawTok.find(L'=');
                    if (eq == std::wstring::npos || eq == 0 || eq + 1 >= rawTok.size()) {
                        return FailEngine(
                            engine, E_INVALIDARG,
                            L"Invalid custom parameter '%s' (expected key=value)", rawTok.c_str());
                    }
                    OptionSpec rawSpec;
                    rawSpec.name = Lower(rawTok.substr(0, eq));
                    const std::wstring rawVal = rawTok.substr(eq + 1);
                    bool bVal = false;
                    uint32_t uVal = 0;
                    if (ParseBool(rawVal, &bVal) && (Lower(rawVal) == L"on" || Lower(rawVal) == L"off" || Lower(rawVal) == L"true" || Lower(rawVal) == L"false")) {
                        rawSpec.kind = OptKind::Bool;
                        rawSpec.boolValue = bVal;
                    } else if (ParseUnsigned(rawVal, 0, 1000000u, &uVal)) {
                        rawSpec.kind = OptKind::UInt;
                        rawSpec.uintValue = uVal;
                    } else {
                        rawSpec.kind = OptKind::String;
                        rawSpec.stringValue = rawVal;
                    }
                    out->push_back(std::move(rawSpec));
                }
                continue;
            } else if (key == L"em" || key == L"encryptmethod") {
                spec.name = L"em";
                spec.kind = OptKind::String;
                spec.stringValue = value;
                spec.isEncryptionMethod = true;
                hasEncryptionMethod = true;
            } else if (key == L"overwrite") {
                bool parsed = false;
                if (!ParseBool(value, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid boolean '%s' for overwrite", value.c_str());
                if (outOverwrite)
                    *outOverwrite = parsed;
                continue;
            } else if (key == L"append") {
                bool parsed = false;
                if (!ParseBool(value, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid boolean '%s' for append", value.c_str());
                if (outAppend)
                    *outAppend = parsed;
                continue;
            } else if (key == L"volume") {
                uint64_t parsed = 0;
                if (!ParseVolumeSize(value, &parsed))
                    return FailEngine(
                        engine, E_INVALIDARG,
                        L"Invalid volume size '%s' (examples: 16k, 64m, 1073741824)", value.c_str());
                if (outVolumeSize)
                    *outVolumeSize = parsed;
                continue;
            } else {
                return FailEngine(engine, E_INVALIDARG, L"Unknown compression option '%s'", key.c_str());
            }
            out->push_back(std::move(spec));
        }
    }

    if (formatLower == L"zip" && passwordDefined && !hasEncryptionMethod) {
        OptionSpec spec;
        spec.name = L"em";
        spec.kind = OptKind::String;
        spec.stringValue = L"AES256";
        out->push_back(std::move(spec));
    }
    if (encryptHeaders) {
        if (formatLower != L"7z")
            return FailEngine(engine, E_NOTIMPL, L"Encrypting file names is supported only for 7z");
        if (!passwordDefined)
            return FailEngine(engine, E_INVALIDARG, L"Encrypting headers requires a non-empty password");
        OptionSpec spec;
        spec.name = L"he";
        spec.kind = OptKind::Bool;
        spec.boolValue = true;
        out->push_back(std::move(spec));
    }
    return S_OK;
}

bool OptionsRequireZsBackend(const std::vector<OptionSpec>& options)
{
    for (const auto& option : options) {
        if (option.kind != OptKind::String || option.stringValue.empty())
            continue;
        if (hz::routing::ContainsZsMethodMarker(option.stringValue))
            return true;
    }
    return false;
}

HZ_Backend* SelectCreationBackend(
    HZ_Engine* engine, const std::wstring& formatLower, const std::vector<OptionSpec>& options)
{
    if (hz::routing::IsZsOnlyStreamFormat(formatLower))
        return &engine->zs;
    if ((formatLower == L"7z" || formatLower == L"zip") && OptionsRequireZsBackend(options))
        return &engine->zs;
    return &engine->official;
}

class UpdateCallback final : public hz::IArchiveUpdateCallback2,
                             public hz::ICryptoGetTextPassword,
                             public hz::ICryptoGetTextPassword2
{
public:
    UpdateCallback(
        HZ_Engine* engine, const std::vector<InputItem>* items,
        const HZ_Control* control, HZ_ProgressCallback progressCb,
        const std::wstring& password, bool passwordDefined, void* userData)
        : engine_(engine), items_(items), control_(control), progressCb_(progressCb),
          userData_(userData), password_(password), passwordDefined_(passwordDefined) {}

    ~UpdateCallback()
    {
        if (!password_.empty())
            ::SecureZeroMemory(password_.data(), password_.size() * sizeof(wchar_t));
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, hz::iid::IArchiveUpdateCallback2)) {
            *ppvObject = static_cast<hz::IArchiveUpdateCallback2*>(this);
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::IArchiveUpdateCallback)) {
            *ppvObject = static_cast<hz::IArchiveUpdateCallback*>(
                static_cast<hz::IArchiveUpdateCallback2*>(this));
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::IProgress)) {
            *ppvObject = static_cast<hz::IProgress*>(
                static_cast<hz::IArchiveUpdateCallback2*>(this));
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, IID_IUnknown)) {
            *ppvObject = static_cast<hz::IArchiveUpdateCallback*>(
                static_cast<hz::IArchiveUpdateCallback2*>(this));
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::ICryptoGetTextPassword)) {
            *ppvObject = static_cast<hz::ICryptoGetTextPassword*>(this);
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::ICryptoGetTextPassword2)) {
            *ppvObject = static_cast<hz::ICryptoGetTextPassword2*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return refs_.fetch_add(1, std::memory_order_relaxed) + 1;
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG remaining = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (remaining == 0)
            delete this;
        return remaining;
    }

    HRESULT STDMETHODCALLTYPE SetTotal(UInt64 total) override
    {
        const HRESULT hr = PollControl(control_);
        if (FAILED(hr))
            return hr;
        uint64_t totalSnapshot = 0;
        std::wstring displayPath;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            total_ = total;
            lastTick_ = 0;
            totalSnapshot = total_;
            displayPath = currentDisplay_;
        }
        if (progressCb_)
            progressCb_(userData_, 0, totalSnapshot, displayPath.c_str(), 0);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64* completeValue) override
    {
        const HRESULT hr = PollControl(control_);
        if (FAILED(hr))
            return hr;
        if (!progressCb_)
            return S_OK;
        const uint64_t completed = completeValue ? *completeValue : 0;
        bool emit = false;
        uint64_t totalSnapshot = 0;
        std::wstring displayPath;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            const uint64_t now = ::GetTickCount64();
            if (lastTick_ == 0 || now - lastTick_ >= 50 || completed >= total_) {
                lastTick_ = now;
                emit = true;
                totalSnapshot = total_;
                displayPath = currentDisplay_;
            }
        }
        if (emit)
            progressCb_(userData_, completed, totalSnapshot, displayPath.c_str(), 0);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetUpdateItemInfo(
        UInt32 index, Int32* newData, Int32* newProps, UInt32* indexInArchive) override
    {
        if (!items_ || index >= items_->size())
            return E_INVALIDARG;
        const InputItem& item = (*items_)[index];
        const bool copyExisting = item.indexInArchive >= 0;
        if (newData) *newData = copyExisting ? 0 : 1;
        if (newProps) *newProps = (copyExisting && !item.renameOnly) ? 0 : 1;
        if (indexInArchive)
            *indexInArchive = copyExisting ? static_cast<UInt32>(item.indexInArchive) : static_cast<UInt32>(-1);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetProperty(
        UInt32 index, PROPID propID, PROPVARIANT* value) override
    {
        if (!value)
            return E_POINTER;
        hz::InitProp(value);
        if (!items_ || index >= items_->size())
            return E_INVALIDARG;
        const InputItem& item = (*items_)[index];
        switch (propID) {
        case kPidIsAnti:
            hz::SetPropBool(value, false);
            return S_OK;
        case kPidPath:
            return hz::SetPropBstr(value, item.archivePath.c_str());
        case kPidIsDir:
            hz::SetPropBool(value, item.isDir);
            return S_OK;
        case kPidSize:
            hz::SetPropU64(value, item.size);
            return S_OK;
        case kPidAttrib:
            hz::SetPropU32(value, item.attrib);
            return S_OK;
        case kPidMTime: {
            FILETIME ft;
            ft.dwLowDateTime = static_cast<DWORD>(item.mtime & 0xFFFFFFFFull);
            ft.dwHighDateTime = static_cast<DWORD>(item.mtime >> 32);
            hz::SetPropFileTime(value, ft);
            return S_OK;
        }
        case kPidCTime: {
            if (!item.hasCtime)
                return S_OK;
            FILETIME ft;
            ft.dwLowDateTime = static_cast<DWORD>(item.ctime & 0xFFFFFFFFull);
            ft.dwHighDateTime = static_cast<DWORD>(item.ctime >> 32);
            hz::SetPropFileTime(value, ft);
            return S_OK;
        }
        case kPidATime: {
            if (!item.hasAtime)
                return S_OK;
            FILETIME ft;
            ft.dwLowDateTime = static_cast<DWORD>(item.atime & 0xFFFFFFFFull);
            ft.dwHighDateTime = static_cast<DWORD>(item.atime >> 32);
            hz::SetPropFileTime(value, ft);
            return S_OK;
        }
        default:
            return S_OK;
        }
    }

    HRESULT STDMETHODCALLTYPE GetStream(
        UInt32 index, hz::ISequentialInStream** inStream) override
    {
        if (!inStream)
            return E_POINTER;
        *inStream = nullptr;
        if (!items_ || index >= items_->size())
            return E_INVALIDARG;
        const HRESULT controlHr = PollControl(control_);
        if (FAILED(controlHr))
            return controlHr;
        const InputItem& item = (*items_)[index];
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            currentDisplay_ = item.archivePath;
        }
        if (item.indexInArchive >= 0)
            return S_OK; // existing archive item: copy compressed data unchanged
        if (item.isDir)
            return S_OK;
        hz::ComPtr<hz::IInStream> stream;
        const HRESULT hr = OpenInFileStream(item.fullPath, false, stream.put());
        if (FAILED(hr)) {
            if (engine_) {
                FailEngine(
                    engine_, hr, L"Could not read input file '%s'",
                    item.fullPath.c_str());
            }
            return hr;
        }
        *inStream = static_cast<hz::ISequentialInStream*>(stream.get());
        stream.get()->AddRef(); // ComPtr still owns one; hand out a second
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetOperationResult(Int32 operationResult) override
    {
        if (operationResult != 0)
            ++errorCount_;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetVolumeSize(UInt32, UInt64*) override
    {
        return S_FALSE;
    }
    HRESULT STDMETHODCALLTYPE GetVolumeStream(
        UInt32, hz::ISequentialOutStream** volumeStream) override
    {
        if (volumeStream)
            *volumeStream = nullptr;
        return S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE CryptoGetTextPassword(BSTR* password) override
    {
        if (!password)
            return E_POINTER;
        *password = nullptr;
        if (!passwordDefined_)
            return E_ABORT;
        *password = SysAllocStringLen(password_.data(), static_cast<UINT>(password_.size()));
        return *password ? S_OK : E_OUTOFMEMORY;
    }

    HRESULT STDMETHODCALLTYPE CryptoGetTextPassword2(
        Int32* passwordIsDefined, BSTR* password) override
    {
        if (!passwordIsDefined || !password)
            return E_POINTER;
        *password = nullptr;
        *passwordIsDefined = passwordDefined_ ? 1 : 0;
        if (!passwordDefined_)
            return S_OK;
        *password = SysAllocStringLen(password_.data(), static_cast<UINT>(password_.size()));
        return *password ? S_OK : E_OUTOFMEMORY;
    }

    uint32_t errorCount() const noexcept { return errorCount_; }

private:
    std::atomic<ULONG> refs_{1};
    HZ_Engine* engine_ = nullptr;
    const std::vector<InputItem>* items_ = nullptr;
    const HZ_Control* control_ = nullptr;
    HZ_ProgressCallback progressCb_ = nullptr;
    void* userData_ = nullptr;
    std::wstring password_;
    bool passwordDefined_ = false;
    uint64_t total_ = 0;
    uint64_t lastTick_ = 0;
    mutable std::mutex progressMutex_;
    std::wstring currentDisplay_;
    uint32_t errorCount_ = 0;
};

// Cross-process exclusive lock for archive read-modify-write operations
// (append / overwrite of an existing archive, delete and rename). It is a
// sidecar file "<archive>.hz-update.lock" in the archive's directory opened
// with share mode 0 (exclusive), FILE_FLAG_DELETE_ON_CLOSE and
// FILE_FLAG_OPEN_REPARSE_POINT. The handle is held from before the old archive
// is read until after the replacement has been published. The kernel closes
// the handle - and therefore deletes the lock file - when the process exits for
// any reason (including TerminateProcess), so a killed worker can never leave
// a permanent lock behind. A second updater fails immediately with
// ERROR_SHARING_VIOLATION instead of silently overwriting a concurrent update.
class ArchiveUpdateLock
{
public:
    ArchiveUpdateLock() = default;
    ~ArchiveUpdateLock() { Release(); }
    ArchiveUpdateLock(const ArchiveUpdateLock&) = delete;
    ArchiveUpdateLock& operator=(const ArchiveUpdateLock&) = delete;

    HRESULT Acquire(HZ_Engine* engine, const std::wstring& archiveAbs)
    {
        Release();
        if (archiveAbs.empty())
            return E_INVALIDARG;
        const std::wstring lockPath = archiveAbs + L".hz-update.lock";
        HANDLE handle = ::CreateFileW(
            ToExtendedPath(lockPath).c_str(),
            GENERIC_READ | GENERIC_WRITE | DELETE,
            0, // exclusive: no other open of the lock file is allowed
            nullptr, OPEN_ALWAYS,
            FILE_ATTRIBUTE_NORMAL | FILE_FLAG_DELETE_ON_CLOSE | FILE_FLAG_OPEN_REPARSE_POINT,
            nullptr);
        if (handle == INVALID_HANDLE_VALUE) {
            const DWORD error = ::GetLastError();
            if (error == ERROR_SHARING_VIOLATION) {
                return FailEngine(
                    engine, HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION),
                    L"Archive '%s' is being updated by another operation; retry when it has finished "
                    L"(lock file '%s')",
                    archiveAbs.c_str(), lockPath.c_str());
            }
            return FailEngine(
                engine, HRESULT_FROM_WIN32(error),
                L"Could not create archive update lock '%s': %s",
                lockPath.c_str(), FormatLastWin32Error(error).c_str());
        }
        // OPEN_REPARSE_POINT opens a pre-existing symlink/junction at the lock
        // name itself (never its target); refuse it instead of treating it as a
        // lock. Closing the handle removes only that reparse entry.
        FILE_ATTRIBUTE_TAG_INFO tag{};
        if (!::GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, sizeof(tag)) ||
            (tag.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0) {
            ::CloseHandle(handle);
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE),
                L"Archive update lock path '%s' is not a regular file", lockPath.c_str());
        }
        handle_ = handle;
        return S_OK;
    }

    void Release() noexcept
    {
        if (handle_ != INVALID_HANDLE_VALUE) {
            ::CloseHandle(handle_);
            handle_ = INVALID_HANDLE_VALUE;
        }
    }

    bool Held() const noexcept { return handle_ != INVALID_HANDLE_VALUE; }

private:
    HANDLE handle_ = INVALID_HANDLE_VALUE;
};

struct ArchiveHandleGuard
{
    HZ_Archive* archive = nullptr;
    // Held for delete/rename from before the archive is opened until this guard
    // is destroyed (after the replacement was published or the operation
    // failed). Not acquired for HZ_CreateOrUpdateArchive's oldArchive guard:
    // that path holds its own outer ArchiveUpdateLock.
    ArchiveUpdateLock updateLock;
    ~ArchiveHandleGuard()
    {
        if (archive)
            HZ_CloseArchive(archive);
        // updateLock is released by its destructor after the archive is closed.
    }
};

std::wstring VolumePath(const std::wstring& base, uint32_t index)
{
    wchar_t suffix[20]{};
    swprintf_s(suffix, L".%03u", index);
    return base + suffix;
}

HRESULT SplitArchiveIntoVolumes(
    HZ_Engine* engine, const std::wstring& fullPath, const std::wstring& outputBase,
    uint64_t volumeSize)
{
    if (volumeSize == 0)
        return E_INVALIDARG;
    if (::GetFileAttributesW(ToExtendedPath(outputBase).c_str()) != INVALID_FILE_ATTRIBUTES) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
            L"Volume output base '%s' already exists; refusing to mix archive and volumes",
            outputBase.c_str());
    }
    HANDLE source = ::CreateFileW(
        ToExtendedPath(fullPath).c_str(), GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (source == INVALID_HANDLE_VALUE) {
        const DWORD error = ::GetLastError();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not open staged archive for volume splitting: %s",
            FormatLastWin32Error(error).c_str());
    }
    LARGE_INTEGER size{};
    if (!::GetFileSizeEx(source, &size) || size.QuadPart < 0) {
        const DWORD error = ::GetLastError();
        ::CloseHandle(source);
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not determine staged archive size: %s",
            FormatLastWin32Error(error).c_str());
    }
    const uint64_t total = static_cast<uint64_t>(size.QuadPart);
    const uint64_t count64 = total == 0 ? 1 : (total - 1) / volumeSize + 1;
    if (count64 == 0 || count64 > 9999) {
        ::CloseHandle(source);
        return FailEngine(
            engine, E_INVALIDARG, L"Volume size '%llu' produces too many parts",
            static_cast<unsigned long long>(volumeSize));
    }
    const uint32_t count = static_cast<uint32_t>(count64);
    std::vector<std::wstring> finalVolumes;
    finalVolumes.reserve(count);
    for (uint32_t i = 1; i <= count; ++i)
        finalVolumes.push_back(VolumePath(outputBase, i));

    // Refuse early when any final volume name (or a stale volume from an older
    // split) already exists. This check is advisory: the authoritative
    // protection against clobbering an external file is the non-replacing
    // publish below, which fails if a name appeared after this point.
    for (uint32_t i = 1; i <= 9999; ++i) {
        const std::wstring path = VolumePath(outputBase, i);
        if (::GetFileAttributesW(ToExtendedPath(path).c_str()) != INVALID_FILE_ATTRIBUTES) {
            ::CloseHandle(source);
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
                L"Volume file (or stale volume from an older split) already exists: '%s'", path.c_str());
        }
    }

    // The whole set is first written to random temporary volume names
    // ("<outputBase>.hz-vol-<pid>-<tick>-<seq>-<random>.NNN"). No final `.NNN`
    // name exists until every volume has been written, flushed and closed, so a
    // killed worker / crash during the split leaves only uniquely named temp
    // files and never a partial `.001` that looks like a usable archive (R2-04).
    enum class Stage { None, Create, Read, Write, Flush };
    std::vector<std::wstring> tempVolumes;
    tempVolumes.reserve(count);
    constexpr DWORD bufferSize = 1 << 20;
    std::vector<unsigned char> buffer(bufferSize);
    Stage stage = Stage::None;
    DWORD failure = ERROR_SUCCESS;
    std::wstring failurePath;
    for (int attempt = 0; attempt < 8; ++attempt) {
        const std::wstring tempBase = outputBase + MakeTempSuffix(L"hz-vol");
        tempVolumes.clear();
        stage = Stage::None;
        failure = ERROR_SUCCESS;
        uint64_t remaining = total;
        bool retry = false;
        for (uint32_t i = 1; i <= count; ++i) {
            const std::wstring tempPath = VolumePath(tempBase, i);
            HANDLE destination = ::CreateFileW(
                ToExtendedPath(tempPath).c_str(), GENERIC_WRITE, 0, nullptr,
                CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (destination == INVALID_HANDLE_VALUE) {
                failure = ::GetLastError();
                if (i == 1 && (failure == ERROR_FILE_EXISTS || failure == ERROR_ALREADY_EXISTS)) {
                    // A stale temp name collided; retry with a fresh random base.
                    retry = true;
                    break;
                }
                stage = Stage::Create;
                failurePath = finalVolumes[i - 1];
                break;
            }
            tempVolumes.push_back(tempPath);
            uint64_t partRemaining = std::min(volumeSize, remaining);
            while (partRemaining > 0) {
                const DWORD request = static_cast<DWORD>(
                    std::min<uint64_t>(partRemaining, static_cast<uint64_t>(buffer.size())));
                DWORD got = 0;
                if (!::ReadFile(source, buffer.data(), request, &got, nullptr) || got == 0) {
                    failure = got == 0 && ::GetLastError() == ERROR_SUCCESS
                        ? ERROR_HANDLE_EOF : ::GetLastError();
                    stage = Stage::Read;
                    break;
                }
                DWORD written = 0;
                while (written < got) {
                    DWORD chunk = 0;
                    if (!::WriteFile(destination, buffer.data() + written, got - written, &chunk, nullptr)) {
                        failure = ::GetLastError();
                        stage = Stage::Write;
                        break;
                    }
                    written += chunk;
                }
                if (stage != Stage::None)
                    break;
                partRemaining -= got;
                remaining -= got;
            }
            if (stage == Stage::None && !::FlushFileBuffers(destination)) {
                failure = ::GetLastError();
                stage = Stage::Flush;
            }
            ::CloseHandle(destination);
            if (stage != Stage::None) {
                failurePath = finalVolumes[i - 1];
                break;
            }
        }
        if (retry) {
            for (const auto& item : tempVolumes)
                ::DeleteFileW(ToExtendedPath(item).c_str());
            continue;
        }
        break;
    }
    if (stage == Stage::None && tempVolumes.size() != count) {
        // All random temp bases collided (practically impossible).
        ::CloseHandle(source);
        for (const auto& item : tempVolumes)
            ::DeleteFileW(ToExtendedPath(item).c_str());
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
            L"Could not allocate unique temporary volume names for '%s'", outputBase.c_str());
    }
    if (stage != Stage::None) {
        ::CloseHandle(source);
        for (const auto& item : tempVolumes)
            ::DeleteFileW(ToExtendedPath(item).c_str());
        const std::wstring& path = failurePath;
        switch (stage) {
        case Stage::Create:
            return FailEngine(
                engine, HRESULT_FROM_WIN32(failure),
                L"Could not create volume '%s': %s", path.c_str(),
                FormatLastWin32Error(failure).c_str());
        case Stage::Read:
            return FailEngine(
                engine, HRESULT_FROM_WIN32(failure),
                L"Reading staged archive failed while writing volume '%s'", path.c_str());
        case Stage::Write:
            return FailEngine(
                engine, HRESULT_FROM_WIN32(failure),
                L"Writing volume '%s' failed: %s", path.c_str(),
                FormatLastWin32Error(failure).c_str());
        case Stage::Flush:
            return FailEngine(
                engine, HRESULT_FROM_WIN32(failure),
                L"Flushing volume '%s' failed", path.c_str());
        default:
            break;
        }
    }
    ::CloseHandle(source);

    // Publish .002..N first and .001 last, never replacing an existing file. The
    // `.001` name (the one users open) only appears once every other volume is
    // in place. If any publish fails, every volume published by this call and
    // all remaining temporary volumes are removed; a file that caused the
    // conflict belongs to someone else and is left untouched.
    std::vector<std::wstring> published;
    published.reserve(count);
    DWORD publishError = ERROR_SUCCESS;
    std::wstring publishPath;
    for (uint32_t i = 2; i <= count; ++i) {
        if (!::MoveFileExW(
                ToExtendedPath(tempVolumes[i - 1]).c_str(),
                ToExtendedPath(finalVolumes[i - 1]).c_str(), MOVEFILE_WRITE_THROUGH)) {
            publishError = ::GetLastError();
            publishPath = finalVolumes[i - 1];
            break;
        }
        published.push_back(finalVolumes[i - 1]);
    }
    if (publishError == ERROR_SUCCESS) {
        if (!::MoveFileExW(
                ToExtendedPath(tempVolumes[0]).c_str(),
                ToExtendedPath(finalVolumes[0]).c_str(), MOVEFILE_WRITE_THROUGH)) {
            publishError = ::GetLastError();
            publishPath = finalVolumes[0];
        } else {
            published.push_back(finalVolumes[0]);
        }
    }
    if (publishError != ERROR_SUCCESS) {
        for (const auto& item : published)
            ::DeleteFileW(ToExtendedPath(item).c_str());
        for (const auto& item : tempVolumes)
            ::DeleteFileW(ToExtendedPath(item).c_str());
        return FailEngine(
            engine, HRESULT_FROM_WIN32(publishError),
            L"Could not publish volume '%s': %s; the partial volume set was removed",
            publishPath.c_str(), FormatLastWin32Error(publishError).c_str());
    }
    // Only after the complete set is published is the staged full archive removed.
    ::DeleteFileW(ToExtendedPath(fullPath).c_str());
    return S_OK;
}

HRESULT ApplySetProperties(
    HZ_Engine* engine, hz::IOutArchive* outArchive,
    const std::wstring& formatName, const std::vector<OptionSpec>& options)
{
    if (options.empty())
        return S_OK;
    hz::ISetProperties* rawSetProps = nullptr;
    HRESULT hr = outArchive->QueryInterface(
        hz::iid::ISetProperties, reinterpret_cast<void**>(&rawSetProps));
    if (FAILED(hr) || !rawSetProps) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Format '%s' does not expose ISetProperties for compression options",
            formatName.c_str());
    }
    hz::ComPtr<hz::ISetProperties> setProps(rawSetProps);
    std::vector<std::wstring> names;
    names.reserve(options.size());
    std::vector<const wchar_t*> namePtrs;
    namePtrs.reserve(options.size());
    std::vector<PROPVARIANT> values(options.size());
    for (size_t i = 0; i < options.size(); ++i)
        hz::InitProp(&values[i]);
    auto clearValues = [&]() {
        for (auto& value : values)
            hz::ClearProp(&value);
    };
    for (const auto& option : options)
        names.push_back(option.name);
    for (size_t i = 0; i < options.size(); ++i) {
        namePtrs.push_back(names[i].c_str());
        const OptionSpec& option = options[i];
        if (option.kind == OptKind::UInt) {
            hz::SetPropU32(&values[i], option.uintValue);
        } else if (option.kind == OptKind::Bool) {
            hz::SetPropBool(&values[i], option.boolValue);
        } else {
            hr = hz::SetPropBstr(&values[i], option.stringValue.c_str());
            if (FAILED(hr)) {
                clearValues();
                return FailEngine(engine, hr, L"Out of memory while building compression options");
            }
        }
    }
    hr = setProps->SetProperties(
        namePtrs.data(), values.data(), static_cast<UInt32>(values.size()));
    clearValues();
    if (FAILED(hr)) {
        return FailEngine(
            engine, hr,
            L"Format '%s' rejected the compression options", formatName.c_str());
    }
    return S_OK;
}

void AppendEncryptionMutationOptions(
    const std::wstring& fmtLower, bool passwordDefined, bool existingHeadersEncrypted,
    int32_t encryptHeadersMode, std::vector<OptionSpec>* options)
{
    if (!passwordDefined)
        return;
    if (fmtLower == L"7z") {
        const bool wantHe = encryptHeadersMode > 0 || (encryptHeadersMode < 0 && existingHeadersEncrypted);
        if (encryptHeadersMode >= 0 || wantHe) {
            OptionSpec he;
            he.name = L"he";
            he.kind = OptKind::Bool;
            he.boolValue = wantHe;
            options->push_back(std::move(he));
        }
    } else if (fmtLower == L"zip") {
        OptionSpec em;
        em.name = L"em";
        em.kind = OptKind::String;
        em.stringValue = L"AES256";
        options->push_back(std::move(em));
    }
}

HRESULT RewriteExistingArchiveAtomic(
    HZ_Engine* engine, ArchiveHandleGuard& guard, const std::wstring& outputAbs,
    const std::wstring& suffixTag, const std::vector<InputItem>& items,
    const std::wstring& password, bool passwordDefined,
    const std::vector<OptionSpec>& options, const HZ_Control* control,
    HZ_ProgressCallback progressCb, void* userData, const wchar_t* verb)
{
    hz::IOutArchive* rawOut = nullptr;
    HRESULT hr = guard.archive->iface->QueryInterface(
        hz::iid::IOutArchive, reinterpret_cast<void**>(&rawOut));
    if (FAILED(hr) || !rawOut) {
        return FailEngine(
            engine, E_NOTIMPL, L"Format '%s' does not support updates",
            guard.archive->formatName.c_str());
    }
    hz::ComPtr<hz::IOutArchive> outArchive(rawOut);
    hr = ApplySetProperties(engine, outArchive.get(), guard.archive->formatName, options);
    if (FAILED(hr))
        return hr;

    std::wstring writeAbs = outputAbs + MakeTempSuffix(suffixTag.c_str());

    hz::ComPtr<hz::IOutStream> outStream;
    hr = CreateOutFileStream(writeAbs, false, outStream.put());
    if (FAILED(hr))
        return FailEngine(engine, hr, L"Could not create temp archive '%s'", writeAbs.c_str());

    auto* callback = new (std::nothrow) UpdateCallback(
        engine, &items, control, progressCb, password, passwordDefined, userData);
    if (!callback) {
        outStream.reset();
        ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
        return E_OUTOFMEMORY;
    }
    {
        hz::ComPtr<hz::IArchiveUpdateCallback> holder(
            static_cast<hz::IArchiveUpdateCallback*>(callback));
        hr = outArchive->UpdateItems(
            static_cast<hz::ISequentialOutStream*>(outStream.get()),
            static_cast<UInt32>(items.size()), callback);
        if ((hr == S_OK && callback->errorCount() > 0) || (hr != S_OK && SUCCEEDED(hr)))
            hr = E_FAIL;
    }
    outStream.reset();
    outArchive.reset();
    HZ_CloseArchive(guard.archive);
    guard.archive = nullptr;
    if (FAILED(hr)) {
        ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
        return FailEngine(engine, hr, L"%s items in '%s' failed", verb, outputAbs.c_str());
    }
    if (!::MoveFileExW(
            ToExtendedPath(writeAbs).c_str(),
            ToExtendedPath(outputAbs).c_str(),
            MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        const DWORD error = ::GetLastError();
        ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not replace archive '%s': %s",
            outputAbs.c_str(), FormatLastWin32Error(error).c_str());
    }
    return S_OK;
}

} // namespace

extern "C" {

int32_t HZ_CreateOrUpdateArchive(
    HZ_Engine* engine, const wchar_t* const* inputPaths, uint32_t inputCount,
    const wchar_t* outputArchivePath, const wchar_t* formatName,
    const wchar_t* optionsKv, const wchar_t* password, int32_t encryptHeaders,
    const HZ_Control* control, HZ_ProgressCallback progressCb, void* userData)
{
    if (!engine || !inputPaths || inputCount == 0 || !outputArchivePath ||
        !outputArchivePath[0] || !formatName || !formatName[0]) {
        return FailEngine(
            engine, E_INVALIDARG,
            L"Engine, at least one input, output path and format name are required");
    }
    if (control) {
        const HRESULT controlHr = PollControl(control);
        if (FAILED(controlHr))
            return FailEngine(engine, controlHr, L"Archive creation was cancelled");
    }

    const std::wstring formatLower = Lower(Trim(formatName));
    const bool passwordDefined = password != nullptr && password[0] != L'\0';
    if (passwordDefined && std::wcslen(password) > kMaxPasswordLength) {
        return FailEngine(
            engine, E_INVALIDARG,
            L"Password is too long; the maximum is %zu characters", kMaxPasswordLength);
    }

    std::vector<OptionSpec> options;
    bool overwriteOutput = false;
    bool appendOutput = false;
    uint64_t volumeSize = 0;
    HRESULT hr = ParseOptions(
        engine, formatLower, optionsKv, passwordDefined, encryptHeaders != 0,
        &options, &overwriteOutput, &appendOutput, &volumeSize);
    if (FAILED(hr))
        return hr;
    if (volumeSize > 0 && (appendOutput || overwriteOutput)) {
        return FailEngine(
            engine, E_NOTIMPL, L"volume= cannot be combined with append=1 or overwrite=1");
    }

    std::vector<InputItem> items;
    hr = CollectInputItems(engine, inputPaths, inputCount, &items);
    if (FAILED(hr))
        return hr;
    if (items.empty())
        return FailEngine(engine, E_INVALIDARG, L"No input items were collected");

    const std::wstring outputAbs = GetFullPathString(outputArchivePath);
    if (outputAbs.empty()) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(::GetLastError()),
            L"Could not resolve output path '%s'", outputArchivePath);
    }
    if (appendOutput && HasVolumeSetSuffix(outputAbs)) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Multi-volume archives cannot be appended; recreate the archive as a single file instead");
    }
    if (appendOutput && hz::routing::IsZsOnlyStreamFormat(formatLower)) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Single-stream format '%s' cannot be appended", formatName);
    }
    if (!overwriteOutput && !appendOutput && volumeSize == 0 &&
        ::GetFileAttributesW(ToExtendedPath(outputAbs).c_str()) != INVALID_FILE_ATTRIBUTES) {
        // Fast-fail for the common case. The authoritative "never overwrite a
        // concurrently created target" guarantee is the non-replacing publish
        // (MoveFileExW without MOVEFILE_REPLACE_EXISTING) below.
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
            L"Could not create output archive '%s' (it must not already exist)",
            outputAbs.c_str());
    }
    const size_t slash = outputAbs.find_last_of(L'\\');
    if (slash != std::wstring::npos && slash >= 3) {
        const std::wstring parent = outputAbs.substr(0, slash);
        if (!EnsureDirectoryRecursive(parent)) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND),
                L"Could not create output directory '%s'", parent.c_str());
        }
    }

    // Serialize updates of an existing archive (append=1 / overwrite=1) across
    // processes. The exclusive sidecar lock is taken BEFORE the old archive is
    // read (append) or replaced (overwrite) and held until this function returns,
    // i.e. after the replacement was published or the operation failed. A
    // target that does not exist is not locked: plain creation (also overwrite=1
    // on a missing target) is published WITHOUT replacing, so a concurrently
    // appearing file is never overwritten and no lock file is left behind.
    ArchiveUpdateLock updateLock;
    bool replacingExisting = false;
    if (overwriteOutput || appendOutput) {
        if (::GetFileAttributesW(ToExtendedPath(outputAbs).c_str()) != INVALID_FILE_ATTRIBUTES) {
            const HRESULT lockHr = updateLock.Acquire(engine, outputAbs);
            if (FAILED(lockHr))
                return lockHr;
            // Re-check under the lock: another updater may have removed the file
            // between the probe and the acquisition.
            replacingExisting =
                ::GetFileAttributesW(ToExtendedPath(outputAbs).c_str()) != INVALID_FILE_ATTRIBUTES;
        }
    }

    hz::ComPtr<hz::IOutArchive> outArchive;
    ArchiveHandleGuard oldArchive;
    const std::wstring passwordText = password ? password : L"";
    if (appendOutput) {
        const DWORD existingAttributes = ::GetFileAttributesW(ToExtendedPath(outputAbs).c_str());
        if (existingAttributes == INVALID_FILE_ATTRIBUTES ||
            (existingAttributes & FILE_ATTRIBUTE_DIRECTORY)) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND),
                L"Appending requires an existing archive at '%s'", outputAbs.c_str());
        }
        HZ_Archive* openedOld = nullptr;
        // Appending ZS-only codecs must obtain IOutArchive from the ZS backend. The normal
        // open routing prefers official for standard 7z/zip containers, so force ZS here;
        // otherwise SetProperties(m=ZSTD/BROTLI/...) is rejected by the official handler.
        const bool preferZsForUpdate = OptionsRequireZsBackend(options);
        hr = HZ_OpenArchiveInternal(
            engine, outputAbs.c_str(),
            passwordDefined ? StaticPasswordCallback : nullptr,
            passwordDefined ? const_cast<std::wstring*>(&passwordText) : nullptr,
            &openedOld, preferZsForUpdate);
        if (FAILED(hr) || !openedOld)
            return FAILED(hr) ? hr : E_FAIL;
        oldArchive.archive = openedOld;
        if (oldArchive.archive->pePrefixedContainer) {
            return FailEngine(
                engine, E_NOTIMPL,
                L"PE/SFX container '%s' cannot be modified by append; the embedded 7z payload "
                L"would be rewritten as a plain archive and the PE stub would be lost. Extract "
                L"the contents and rebuild a new archive instead.",
                outputAbs.c_str());
        }
        if (_wcsicmp(oldArchive.archive->formatName.c_str(), formatLower.c_str()) != 0) {
            return FailEngine(
                engine, E_INVALIDARG,
                L"Existing archive is '%s', not the requested '%s' format",
                oldArchive.archive->formatName.c_str(), formatName);
        }
        const bool existingHeadersEncrypted = oldArchive.archive->headersEncrypted;
        bool anyExistingEncrypted = existingHeadersEncrypted;
        bool anyExistingPlaintextData = false;
        std::vector<InputItem> combined;
        combined.reserve(oldArchive.archive->itemCount + items.size());
        std::set<std::wstring> seen;
        for (uint32_t index = 0; index < oldArchive.archive->itemCount; ++index) {
            HZ_EntryInfo info{};
            hr = HZ_GetItemInfo(oldArchive.archive, index, &info);
            if (FAILED(hr))
                return hr;
            if (info.isEncrypted) {
                anyExistingEncrypted = true;
            } else if (!info.isDir) {
                // Any non-directory item that is not marked encrypted counts as plaintext
                // data, regardless of headersEncrypted. Legacy mixed packages (for example
                // a plain-to-encrypted append made by 1.2.0, or an externally built 7z with
                // an encrypted header and a plaintext stream) would otherwise slip through
                // the H2 append guard: 7-Zip copies such items verbatim.
                anyExistingPlaintextData = true;
            }
            InputItem existing;
            existing.archivePath.assign(info.relPath ? info.relPath : L"", info.relPathChars);
            existing.indexInArchive = static_cast<int32_t>(index);
            existing.isDir = info.isDir != 0;
            existing.size = info.size;
            existing.mtime = static_cast<uint64_t>(info.mtimeUtcFileTime);
            existing.attrib = info.attrib;
            // Normalized key: handlers may report '\' separators while new
            // input items use '/', and NTFS compares names with Unicode case
            // folding (R2-N1 / R2-N3).
            seen.insert(ArchivePathKey(existing.archivePath));
            combined.push_back(std::move(existing));
        }
        // H2: appending to an archive that still holds plaintext data items must
        // never be combined with encryption. 7-Zip copies the old compressed
        // streams verbatim (newData=0), so a password would only apply to the new
        // items and he=on would encrypt just the headers. Reject the whole request
        // before anything is written; the original archive stays byte-identical.
        if (anyExistingPlaintextData) {
            const bool requestsEncryption = passwordDefined || encryptHeaders != 0 ||
                std::any_of(options.begin(), options.end(), [](const OptionSpec& o) {
                    return o.name == L"he" && !(o.kind == OptKind::Bool && !o.boolValue);
                });
            if (requestsEncryption) {
                return FailEngine(
                    engine, E_NOTIMPL,
                    L"Archive '%s' still contains unencrypted items; appending with a "
                    L"password, encryptHeaders=1 or raw he=on would leave the old items "
                    L"plaintext and is not supported. Create a new encrypted archive instead.",
                    outputAbs.c_str());
            }
        }
        if (anyExistingEncrypted && !passwordDefined) {
            return FailEngine(
                engine, E_ACCESSDENIED,
                L"Archive '%s' is encrypted; a password is required to append items",
                outputAbs.c_str());
        }
        // H3: for data-encrypted (plain-header) archives Open() cannot validate the
        // password. Test every existing encrypted item before copying/writing so a
        // wrong password can never produce an archive with mixed passwords.
        if (anyExistingEncrypted) {
            hr = VerifyExistingEncryptedItems(oldArchive.archive, passwordText, control);
            if (FAILED(hr))
                return hr;
        }
        if (formatLower == L"7z" && oldArchive.archive->headersEncrypted) {
            // Never let raw=he=off silently downgrade an encrypted-header archive while
            // appending. Preserve header encryption unconditionally in this path.
            const bool hasHe = std::any_of(
                options.begin(), options.end(),
                [](const OptionSpec& o) { return o.name == L"he"; });
            if (!hasHe) {
                OptionSpec he;
                he.name = L"he";
                he.kind = OptKind::Bool;
                he.boolValue = true;
                options.push_back(std::move(he));
            }
            else {
                for (auto& option : options) {
                    if (option.name == L"he") {
                        option.kind = OptKind::Bool;
                        option.boolValue = true;
                        option.stringValue.clear();
                    }
                }
            }
        }
        hz::IOutArchive* rawOut = nullptr;
        hr = oldArchive.archive->iface->QueryInterface(
            hz::iid::IOutArchive, reinterpret_cast<void**>(&rawOut));
        if (FAILED(hr) || !rawOut) {
            return FailEngine(
                engine, E_NOTIMPL,
                L"Format '%s' cannot update an existing archive on this handler", formatName);
        }
        outArchive.reset(rawOut);

        for (auto& added : items) {
            if (!seen.insert(ArchivePathKey(added.archivePath)).second) {
                return FailEngine(
                    engine, HRESULT_FROM_WIN32(ERROR_DUP_NAME),
                    L"Archive already contains an item named '%s'", added.archivePath.c_str());
            }
            combined.push_back(std::move(added));
        }
        items.swap(combined);
    } else {
        HZ_Backend* selectedBackend = SelectCreationBackend(engine, formatLower, options);
        GUID clsid{};
        hr = FindFormatClassId(engine, selectedBackend, formatName, &clsid);
        if (FAILED(hr))
            return hr;
        hr = CreateComObject(
            selectedBackend, clsid, hz::iid::IOutArchive,
            reinterpret_cast<void**>(outArchive.put()));
        if (FAILED(hr) || !outArchive) {
            return FailEngine(
                engine, FAILED(hr) ? hr : E_NOINTERFACE,
                L"Format '%s' does not support archive creation on this handler",
                formatName);
        }
    }

    hr = ApplySetProperties(engine, outArchive.get(), formatName, options);
    if (FAILED(hr))
        return hr;

    // Every creation path (plain new, overwrite, append and volume staging)
    // writes to a unique sibling temporary file first. The final name only
    // appears after the handler finished successfully and the stream was
    // closed, so a terminated worker/crash can never leave a half-written
    // archive under the final name.
    const std::wstring writeAbs = outputAbs + MakeTempSuffix(L"hz-tmp");

    hz::ComPtr<hz::IOutStream> outStream;
    hr = CreateOutFileStream(writeAbs, false, outStream.put());
    if (FAILED(hr)) {
        return FailEngine(
            engine, hr,
            L"Could not create output archive '%s' (it must not already exist)",
            writeAbs.c_str());
    }

    auto* callback = new (std::nothrow) UpdateCallback(
        engine, &items, control, progressCb, password ? password : L"",
        passwordDefined, userData);
    if (!callback) {
        outStream.reset();
        ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
        return E_OUTOFMEMORY;
    }
    {
        hz::ComPtr<hz::IArchiveUpdateCallback> callbackHolder(
            static_cast<hz::IArchiveUpdateCallback*>(callback));
        hr = outArchive->UpdateItems(
            static_cast<hz::ISequentialOutStream*>(outStream.get()),
            static_cast<UInt32>(items.size()), callback);
        if ((hr == S_OK && callback->errorCount() > 0) || (hr != S_OK && SUCCEEDED(hr))) {
            hr = E_FAIL;
        }
    }
    outStream.reset(); // closes the archive file before deletion on failure
    outArchive.reset();
    if (oldArchive.archive) {
        HZ_CloseArchive(oldArchive.archive);
        oldArchive.archive = nullptr;
    }
    if (FAILED(hr)) {
        ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
        return FailEngine(
            engine, hr, L"Creating '%s' as a %s archive failed",
            outputAbs.c_str(), formatName);
    }
    {
        // The handler reported success; make sure a non-empty archive was
        // actually produced before it becomes visible under the final name.
        WIN32_FILE_ATTRIBUTE_DATA staged{};
        if (!::GetFileAttributesExW(
                ToExtendedPath(writeAbs).c_str(), GetFileExInfoStandard, &staged) ||
            (staged.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0 ||
            (staged.nFileSizeHigh == 0 && staged.nFileSizeLow == 0)) {
            const DWORD error = ::GetLastError();
            ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
            return FailEngine(
                engine, error ? HRESULT_FROM_WIN32(error) : E_FAIL,
                L"Creating '%s' as a %s archive produced no usable output",
                outputAbs.c_str(), formatName);
        }
    }
    if (volumeSize > 0) {
        hr = SplitArchiveIntoVolumes(engine, writeAbs, outputAbs, volumeSize);
        if (FAILED(hr)) {
            ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
            return hr;
        }
        return S_OK;
    }
    // Only a target that existed when the update lock was taken is replaced.
    // overwrite=1 on a missing target behaves like a plain new archive
    // (non-replacing publish); append requires an existing archive and failed
    // earlier if it was missing.
    const bool replaceExisting = replacingExisting;
    const DWORD moveFlags = MOVEFILE_WRITE_THROUGH |
        (replaceExisting ? MOVEFILE_REPLACE_EXISTING : 0u);
    if (!::MoveFileExW(
            ToExtendedPath(writeAbs).c_str(),
            ToExtendedPath(outputAbs).c_str(), moveFlags)) {
        const DWORD error = ::GetLastError();
        ::DeleteFileW(ToExtendedPath(writeAbs).c_str());
        if (!replaceExisting && (error == ERROR_ALREADY_EXISTS || error == ERROR_FILE_EXISTS)) {
            // A file appeared at the destination after the fast-fail check. It
            // belongs to someone else and must not be replaced by this create.
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
                L"Could not create output archive '%s' (it must not already exist); "
                L"the destination appeared while the archive was being written",
                outputAbs.c_str());
        }
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            replaceExisting
                ? L"Could not replace existing archive '%s': %s"
                : L"Could not publish archive '%s': %s",
            outputAbs.c_str(), FormatLastWin32Error(error).c_str());
    }
    return S_OK;
}

} // extern "C"

namespace {

HRESULT PrepareMutableArchive(
    HZ_Engine* engine, const wchar_t* archivePath, const wchar_t* password,
    const wchar_t* verbLower, const wchar_t* verbTitle,
    const HZ_Control* control, std::wstring* outOutputAbs,
    std::wstring* outPasswordText, bool* outPasswordDefined,
    std::wstring* outFormatLower, ArchiveHandleGuard* outGuard)
{
    if (control) {
        const HRESULT ctrlHr = PollControl(control);
        if (FAILED(ctrlHr))
            return FailEngine(engine, ctrlHr, L"Archive %s was cancelled", verbLower);
    }
    *outOutputAbs = GetFullPathString(archivePath);
    if (outOutputAbs->empty())
        return FailEngine(engine, E_INVALIDARG, L"Could not resolve archive path");
    if (HasVolumeSetSuffix(*outOutputAbs)) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Multi-volume archives cannot be modified by %s; recreate them as a single archive instead",
            verbLower);
    }

    *outPasswordText = password ? password : L"";
    *outPasswordDefined = !outPasswordText->empty();
    if (*outPasswordDefined && outPasswordText->size() > kMaxPasswordLength) {
        return FailEngine(
            engine, E_INVALIDARG, L"Password is too long; the maximum is %zu characters",
            kMaxPasswordLength);
    }

    // Serialize the whole read-modify-write-publish cycle of delete/rename:
    // acquire the exclusive sidecar lock BEFORE the archive is opened and keep
    // it in the guard until the replacement was published (or the operation
    // failed). A missing target is not locked; HZ_OpenArchive below reports the
    // error exactly as before and no lock file is created for it.
    if (::GetFileAttributesW(ToExtendedPath(*outOutputAbs).c_str()) != INVALID_FILE_ATTRIBUTES) {
        const HRESULT lockHr = outGuard->updateLock.Acquire(engine, *outOutputAbs);
        if (FAILED(lockHr))
            return lockHr;
    }

    HRESULT hr = HZ_OpenArchive(
        engine, outOutputAbs->c_str(),
        *outPasswordDefined ? StaticPasswordCallback : nullptr,
        *outPasswordDefined ? outPasswordText : nullptr,
        &outGuard->archive);
    if (FAILED(hr) || !outGuard->archive)
        return FAILED(hr) ? hr : E_FAIL;
    if (outGuard->archive->pePrefixedContainer) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"PE/SFX container '%s' cannot be modified by %s; the embedded 7z payload "
            L"would be rewritten as a plain archive and the PE stub would be lost. Extract "
            L"the contents and rebuild a new archive instead.",
            outOutputAbs->c_str(), verbLower);
    }

    *outFormatLower = Lower(outGuard->archive->formatName);
    if (*outFormatLower != L"7z" && *outFormatLower != L"zip") {
        return FailEngine(
            engine, E_NOTIMPL,
            L"%s items is supported only for 7z and zip archives (got '%s')",
            verbTitle, outGuard->archive->formatName.c_str());
    }
    return S_OK;
}

} // namespace

extern "C" {

int32_t HZ_DeleteArchiveItemsEx(
    HZ_Engine* engine, const wchar_t* archivePath,
    const uint32_t* indices, uint32_t indexCount,
    const wchar_t* password, int32_t encryptHeaders,
    const HZ_Control* control, HZ_ProgressCallback progressCb, void* userData)
{
    if (!engine || !archivePath || !archivePath[0] || !indices || indexCount == 0) {
        return FailEngine(
            engine, E_INVALIDARG, L"Engine, archive path, and at least one index are required");
    }
    std::wstring outputAbs;
    std::wstring passwordText;
    bool passwordDefined = false;
    std::wstring fmtLower;
    ArchiveHandleGuard guard;
    HRESULT hr = PrepareMutableArchive(
        engine, archivePath, password, L"delete", L"Deleting", control,
        &outputAbs, &passwordText, &passwordDefined, &fmtLower, &guard);
    if (FAILED(hr))
        return hr;
    for (uint32_t i = 0; i < indexCount; ++i) {
        if (indices[i] >= guard.archive->itemCount) {
            return FailEngine(
                engine, E_BOUNDS,
                L"Delete index %u is out of range (count=%u)", indices[i], guard.archive->itemCount);
        }
    }

    std::set<uint32_t> removed;
    for (uint32_t i = 0; i < indexCount; ++i)
        removed.insert(indices[i]);

    bool anyEncrypted = guard.archive->headersEncrypted;
    std::vector<InputItem> kept;
    kept.reserve(guard.archive->itemCount);
    for (uint32_t i = 0; i < guard.archive->itemCount; ++i) {
        HZ_EntryInfo info{};
        hr = HZ_GetItemInfo(guard.archive, i, &info);
        if (FAILED(hr))
            return hr;
        if (info.isEncrypted)
            anyEncrypted = true;
        if (removed.count(i))
            continue;
        InputItem item;
        item.archivePath.assign(info.relPath ? info.relPath : L"", info.relPathChars);
        item.indexInArchive = static_cast<int32_t>(i);
        item.isDir = info.isDir != 0;
        item.size = info.size;
        item.mtime = static_cast<uint64_t>(info.mtimeUtcFileTime);
        item.attrib = info.attrib;
        kept.push_back(std::move(item));
    }
    if (anyEncrypted && !passwordDefined) {
        return FailEngine(
            engine, E_ACCESSDENIED,
            L"Archive '%s' is encrypted; a password is required to delete items",
            outputAbs.c_str());
    }
    // H3: verify the supplied password against existing encrypted items before
    // rewriting; a wrong password must leave the original archive untouched.
    if (anyEncrypted) {
        hr = VerifyExistingEncryptedItems(guard.archive, passwordText, control);
        if (FAILED(hr))
            return hr;
    }
    if (encryptHeaders > 0 && !anyEncrypted) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Turning an existing unencrypted archive into an encrypted one is not supported by update; create a new encrypted archive instead");
    }
    if (kept.size() == guard.archive->itemCount)
        return FailEngine(engine, E_INVALIDARG, L"No matching archive indices were specified");

    std::vector<OptionSpec> options;
    if (encryptHeaders > 0 && !passwordDefined) {
        return FailEngine(
            engine, E_INVALIDARG,
            L"encryptHeaders=1 requires a non-empty password");
    }
    const bool applyPassword = passwordDefined && anyEncrypted;
    AppendEncryptionMutationOptions(
        fmtLower, applyPassword, guard.archive->headersEncrypted,
        encryptHeaders, &options);
    return RewriteExistingArchiveAtomic(
        engine, guard, outputAbs, L"hz-del", kept, passwordText,
        applyPassword, options, control, progressCb, userData, L"Deleting");
}

int32_t HZ_DeleteArchiveItems(
    HZ_Engine* engine, const wchar_t* archivePath,
    const uint32_t* indices, uint32_t indexCount,
    const HZ_Control* control, HZ_ProgressCallback progressCb, void* userData)
{
    return HZ_DeleteArchiveItemsEx(
        engine, archivePath, indices, indexCount, nullptr, -1, control, progressCb, userData);
}

int32_t HZ_RenameArchiveItemEx(
    HZ_Engine* engine, const wchar_t* archivePath, uint32_t index,
    const wchar_t* newRelPath, const wchar_t* password, int32_t encryptHeaders,
    const HZ_Control* control, HZ_ProgressCallback progressCb, void* userData)
{
    if (!engine || !archivePath || !archivePath[0] || !newRelPath || !newRelPath[0]) {
        return FailEngine(
            engine, E_INVALIDARG, L"Engine, archive path, and new relative path are required");
    }
    const std::wstring targetPath = NormalizeRelArchivePath(newRelPath);
    // Same per-segment rules as extraction (SanitizeEntryPath): reserved Windows
    // device names, trailing dots/spaces, ADS colons, wildcards, invalid
    // characters and relative/absolute segments are all rejected here too.
    std::wstring invalidReason;
    if (!hz::ValidateStrictArchiveRelativePath(targetPath, &invalidReason)) {
        return FailEngine(
            engine, E_INVALIDARG, L"Invalid target archive path '%s': %s",
            newRelPath, invalidReason.c_str());
    }
    std::wstring outputAbs;
    std::wstring passwordText;
    bool passwordDefined = false;
    std::wstring fmtLower;
    ArchiveHandleGuard guard;
    HRESULT hr = PrepareMutableArchive(
        engine, archivePath, password, L"rename", L"Renaming", control,
        &outputAbs, &passwordText, &passwordDefined, &fmtLower, &guard);
    if (FAILED(hr))
        return hr;
    if (index >= guard.archive->itemCount)
        return FailEngine(engine, E_INVALIDARG, L"Archive index %u out of range", index);

    HZ_EntryInfo targetInfo{};
    hr = HZ_GetItemInfo(guard.archive, index, &targetInfo);
    if (FAILED(hr))
        return hr;
    const std::wstring oldNorm = NormalizeRelArchivePath(targetInfo.relPath ? targetInfo.relPath : L"");
    const std::wstring oldKey = ArchivePathKey(oldNorm);
    const std::wstring oldPrefixKey = oldKey + L"/";
    const std::wstring targetKey = ArchivePathKey(targetPath);
    const bool isDir = targetInfo.isDir != 0;
    if (isDir && targetKey.size() > oldPrefixKey.size() &&
        targetKey.compare(0, oldPrefixKey.size(), oldPrefixKey) == 0) {
        return FailEngine(
            engine, E_INVALIDARG,
            L"Cannot rename directory '%s' into its own descendant '%s'",
            oldNorm.c_str(), targetPath.c_str());
    }

    bool anyEncrypted = guard.archive->headersEncrypted;
    std::vector<InputItem> items;
    items.reserve(guard.archive->itemCount);
    // Canonical keys (separator + Unicode case normalized) of every entry before
    // and after this rename. They are used for duplicate detection, for matching
    // directory descendants and to distinguish conflicts that already existed in
    // the archive from conflicts newly introduced by the rename.
    std::vector<std::wstring> oldKeys;
    std::vector<std::wstring> newKeys;
    oldKeys.reserve(guard.archive->itemCount);
    newKeys.reserve(guard.archive->itemCount);
    for (uint32_t i = 0; i < guard.archive->itemCount; ++i) {
        HZ_EntryInfo info{};
        hr = HZ_GetItemInfo(guard.archive, i, &info);
        if (FAILED(hr))
            return hr;
        if (info.isEncrypted)
            anyEncrypted = true;
        InputItem item;
        item.archivePath.assign(info.relPath ? info.relPath : L"", info.relPathChars);
        item.indexInArchive = static_cast<int32_t>(i);
        item.isDir = info.isDir != 0;
        item.size = info.size;
        item.mtime = static_cast<uint64_t>(info.mtimeUtcFileTime);
        item.attrib = info.attrib;
        const std::wstring beforeKey = ArchivePathKey(item.archivePath);

        if (i == index) {
            item.archivePath = targetPath;
            item.renameOnly = true;
        } else if (isDir) {
            // Descendants are matched on the folded key so a child stored with a
            // different Unicode case (or '\' separators) is renamed with its
            // directory; the original spelling of the suffix is preserved.
            if (beforeKey.size() > oldPrefixKey.size() &&
                beforeKey.compare(0, oldPrefixKey.size(), oldPrefixKey) == 0) {
                const std::wstring normCur = NormalizeRelArchivePath(item.archivePath.c_str());
                // Prefer the original spelling of the suffix; the folded key is
                // only a fallback for the (theoretical) case where Unicode
                // uppercasing changed the prefix length.
                const std::wstring suffix =
                    (normCur.size() > oldNorm.size() && normCur[oldNorm.size()] == L'/')
                        ? normCur.substr(oldNorm.size() + 1)
                        : beforeKey.substr(oldPrefixKey.size());
                item.archivePath = targetPath + L"/" + suffix;
                item.renameOnly = true;
            }
        }
        // Every path this rename would write (the renamed entry itself and every
        // descendant of a renamed directory) must be re-validated with the shared
        // extraction rules: an archive can contain legacy names that were never
        // sanitised. Reject before any rewrite (archive intact).
        if (item.renameOnly) {
            std::wstring reason;
            if (!hz::ValidateStrictArchiveRelativePath(item.archivePath, &reason)) {
                return FailEngine(
                    engine, E_INVALIDARG,
                    L"Renaming would produce an unsafe archive path '%s' (%s); the archive was not modified",
                    item.archivePath.c_str(), reason.c_str());
            }
        }
        oldKeys.push_back(beforeKey);
        newKeys.push_back(ArchivePathKey(item.archivePath));
        items.push_back(std::move(item));
    }
    // Validate the resulting path set on the canonical keys. Only conflicts that
    // this rename NEWLY introduces are rejected: an archive that already carries
    // a file-as-ancestor conflict (e.g. a file 'a' plus 'a\b.txt') can still have
    // unrelated entries renamed, and renaming the conflicting file itself is
    // allowed because it does not create a new conflict.
    {
        std::unordered_map<std::wstring, std::vector<size_t>> byKey;
        byKey.reserve(items.size() * 2 + 1);
        for (size_t i = 0; i < items.size(); ++i)
            byKey[newKeys[i]].push_back(i);

        // 1) New duplicates: two entries with the same resulting key that did
        //    not already share that key before the rename.
        for (const auto& bucket : byKey) {
            const auto& list = bucket.second;
            if (list.size() < 2)
                continue;
            for (size_t a = 0; a < list.size(); ++a) {
                for (size_t b = a + 1; b < list.size(); ++b) {
                    if (oldKeys[list[a]] != oldKeys[list[b]]) {
                        return FailEngine(
                            engine, HRESULT_FROM_WIN32(ERROR_DUP_NAME),
                            L"Target path '%s' collides with existing entry '%s'; the archive was not modified",
                            items[list[a]].archivePath.c_str(), items[list[b]].archivePath.c_str());
                    }
                }
            }
        }

        // 2) New file-as-ancestor conflicts: a non-directory entry may not have
        //    any other entry below it (even when the intermediate directory is
        //    only implicit). Walk each entry's strict ancestors in the new set
        //    and ignore a pair that was already in the same relationship before
        //    the rename.
        for (size_t q = 0; q < items.size(); ++q) {
            const std::wstring& key = newKeys[q];
            for (size_t slash = key.find(L'/'); slash != std::wstring::npos;
                 slash = key.find(L'/', slash + 1)) {
                const auto found = byKey.find(key.substr(0, slash));
                if (found == byKey.end())
                    continue;
                for (size_t p : found->second) {
                    if (p == q || items[p].isDir)
                        continue;
                    const std::wstring oldPrefix = oldKeys[p] + L"/";
                    const bool preexisting = oldKeys[q].size() > oldPrefix.size() &&
                        oldKeys[q].compare(0, oldPrefix.size(), oldPrefix) == 0;
                    if (preexisting)
                        continue;
                    return FailEngine(
                        engine, E_INVALIDARG,
                        L"Renaming would place '%s' below file entry '%s'; the archive was not modified",
                        items[q].archivePath.c_str(), items[p].archivePath.c_str());
                }
            }
        }
    }
    if (anyEncrypted && !passwordDefined) {
        return FailEngine(
            engine, E_ACCESSDENIED,
            L"Archive '%s' is encrypted; a password is required to rename items",
            outputAbs.c_str());
    }
    // H3: verify the supplied password against existing encrypted items before
    // rewriting; a wrong password must leave the original archive untouched.
    if (anyEncrypted) {
        hr = VerifyExistingEncryptedItems(guard.archive, passwordText, control);
        if (FAILED(hr))
            return hr;
    }
    if (encryptHeaders > 0 && !anyEncrypted) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Turning an existing unencrypted archive into an encrypted one is not supported by update; create a new encrypted archive instead");
    }

    std::vector<OptionSpec> options;
    if (encryptHeaders > 0 && !passwordDefined) {
        return FailEngine(
            engine, E_INVALIDARG,
            L"encryptHeaders=1 requires a non-empty password");
    }
    const bool applyPassword = passwordDefined && anyEncrypted;
    AppendEncryptionMutationOptions(
        fmtLower, applyPassword, guard.archive->headersEncrypted,
        encryptHeaders, &options);
    return RewriteExistingArchiveAtomic(
        engine, guard, outputAbs, L"hz-ren", items, passwordText,
        applyPassword, options, control, progressCb, userData, L"Renaming");
}

int32_t HZ_RenameArchiveItem(
    HZ_Engine* engine, const wchar_t* archivePath, uint32_t index,
    const wchar_t* newRelPath, const HZ_Control* control,
    HZ_ProgressCallback progressCb, void* userData)
{
    return HZ_RenameArchiveItemEx(
        engine, archivePath, index, newRelPath, nullptr, -1, control, progressCb, userData);
}

} // extern "C"
