#include "internal.h"
#include "engine_routing.h"

#include <algorithm>
#include <cwchar>
#include <cwctype>
#include <new>

namespace {

constexpr PROPID kPidPath = 3;
constexpr PROPID kPidName = 4;
constexpr PROPID kPidIsDir = 6;
constexpr PROPID kPidSize = 7;
constexpr PROPID kPidPackSize = 8;
constexpr PROPID kPidAttrib = 9;
constexpr PROPID kPidCTime = 10;
constexpr PROPID kPidATime = 11;
constexpr PROPID kPidMTime = 12;
constexpr PROPID kPidEncrypted = 15;
constexpr PROPID kPidCRC = 19;
constexpr PROPID kPidIsAnti = 21;

constexpr uint32_t kAskExtract = 0;
constexpr uint32_t kAskTest = 1;
constexpr int32_t kOpOK = 0;
constexpr uint32_t kMaxPasswordChars = 4097; // 4096 password characters plus trailing NUL
constexpr uint32_t kMaxRenameChars = 1024;

std::wstring Lower(std::wstring value)
{
    for (auto& c : value)
        c = static_cast<wchar_t>(std::towlower(c));
    return value;
}

bool EqualsNoCase(const std::wstring& a, const std::wstring& b)
{
    return _wcsicmp(a.c_str(), b.c_str()) == 0;
}

std::wstring ArchiveExtensionOf(const std::wstring& absolutePath)
{
    const size_t slash = absolutePath.find_last_of(L"\\/");
    const size_t dot = absolutePath.find_last_of(L'.');
    if (dot == std::wstring::npos || (slash != std::wstring::npos && dot < slash) ||
        dot + 1 >= absolutePath.size())
        return {};
    return Lower(absolutePath.substr(dot + 1));
}

bool ExtensionListContains(const std::wstring& extensionList, const std::wstring& extension)
{
    if (extension.empty())
        return false;
    size_t pos = 0;
    while (pos < extensionList.size()) {
        while (pos < extensionList.size() && std::iswspace(extensionList[pos]))
            ++pos;
        const size_t end = extensionList.find_first_of(L" \t\r\n", pos);
        const size_t length = (end == std::wstring::npos) ? extensionList.size() - pos : end - pos;
        if (length == extension.size() &&
            _wcsnicmp(extensionList.c_str() + pos, extension.c_str(), length) == 0)
            return true;
        if (end == std::wstring::npos)
            break;
        pos = end + 1;
    }
    return false;
}

bool MatchesHandlerSignature(
    HZ_Backend* backend, uint32_t formatIndex,
    const unsigned char* data, size_t dataSize)
{
    if (!data || dataSize == 0)
        return false;
    uint32_t offset = 0;
    hz::PropGuard offProp;
    if (SUCCEEDED(ReadHandlerProperty(backend, formatIndex, 8 /* kSignatureOffset */, &offProp.value))) {
        uint64_t val = 0;
        if (PropVariantToUInt64(offProp.value, &val) && val <= dataSize)
            offset = static_cast<uint32_t>(val);
    }

    hz::PropGuard sigProp;
    if (SUCCEEDED(ReadHandlerProperty(backend, formatIndex, 6 /* kSignature */, &sigProp.value)) &&
        sigProp.value.vt == VT_BSTR && sigProp.value.bstrVal) {
        const size_t len = SysStringByteLen(sigProp.value.bstrVal);
        if (len > 0 && offset + len <= dataSize) {
            if (std::memcmp(data + offset, sigProp.value.bstrVal, len) == 0)
                return true;
        }
    }

    hz::PropGuard msigProp;
    if (SUCCEEDED(ReadHandlerProperty(backend, formatIndex, 7 /* kMultiSignature */, &msigProp.value)) &&
        msigProp.value.vt == VT_BSTR && msigProp.value.bstrVal) {
        const auto* raw = reinterpret_cast<const unsigned char*>(msigProp.value.bstrVal);
        const size_t total = SysStringByteLen(msigProp.value.bstrVal);
        size_t pos = 0;
        while (pos < total) {
            const size_t sigLen = raw[pos++];
            if (sigLen == 0 || pos + sigLen > total)
                break;
            if (offset + sigLen <= dataSize && std::memcmp(data + offset, raw + pos, sigLen) == 0)
                return true;
            pos += sigLen;
        }
    }
    return false;
}

std::wstring NormalizeForScan(const std::wstring& raw)
{
    std::wstring s = raw;
    std::replace(s.begin(), s.end(), L'/', L'\\');
    size_t start = 0;
    while (start + 1 < s.size() && s[start] == L'.' && s[start + 1] == L'\\')
        start += 2;
    s.erase(0, start);
    while (!s.empty() && s.back() == L'\\')
        s.pop_back();
    return s;
}

bool ComputeSingleTopFolder(HZ_Archive* archive)
{
    if (!archive || !archive->iface)
        return false;
    if (archive->singleTopFolderCache >= 0)
        return archive->singleTopFolderCache == 1;

    std::wstring top;
    bool anyNested = false;
    bool multiple = false;
    for (uint32_t i = 0; i < archive->itemCount; ++i) {
        hz::PropGuard prop;
        if (FAILED(archive->iface->GetProperty(i, kPidPath, &prop.value)))
            continue;
        std::wstring raw;
        if (!PropVariantToString(prop.value, &raw))
            continue;
        const std::wstring s = NormalizeForScan(raw);
        if (s.empty())
            continue;
        const size_t slash = s.find(L'\\');
        if (slash == 0)
            continue; // absolute-looking paths are not a single-folder tree
        const std::wstring first = s.substr(0, slash);
        if (top.empty())
            top = first;
        else if (!EqualsNoCase(top, first)) {
            multiple = true;
            break;
        }
        if (slash != std::wstring::npos && slash + 1 < s.size())
            anyNested = true;
    }
    const bool result = !multiple && !top.empty() && anyNested;
    archive->singleTopFolderCache = result ? 1 : 0;
    return result;
}

bool IsReservedWindowsDeviceName(const std::wstring& segment)
{
    const size_t dot = segment.find(L'.');
    const std::wstring stem = (dot == std::wstring::npos) ? segment : segment.substr(0, dot);
    std::wstring base = stem;
    while (!base.empty() && base.back() == L' ')
        base.pop_back();
    if (base.size() == 3) {
        if (_wcsicmp(base.c_str(), L"CON") == 0 ||
            _wcsicmp(base.c_str(), L"PRN") == 0 ||
            _wcsicmp(base.c_str(), L"AUX") == 0 ||
            _wcsicmp(base.c_str(), L"NUL") == 0)
            return true;
    } else if (base.size() == 4) {
        const wchar_t last = base[3];
        if ((last >= L'1' && last <= L'9') || last == 0x00B9 || last == 0x00B2 || last == 0x00B3) {
            if (_wcsnicmp(base.c_str(), L"COM", 3) == 0 ||
                _wcsnicmp(base.c_str(), L"LPT", 3) == 0)
                return true;
        }
    }
    return false;
}

bool SanitizeEntryPath(
    const std::wstring& raw, bool stripSingleFolder, bool isSingleFolder,
    std::wstring* outRelative, bool* outSkipped)
{
    if (outRelative)
        outRelative->clear();
    if (outSkipped)
        *outSkipped = false;

    std::wstring s = raw;
    std::replace(s.begin(), s.end(), L'/', L'\\');
    size_t start = 0;
    while (start + 1 < s.size() && s[start] == L'.' && s[start + 1] == L'\\')
        start += 2;
    s.erase(0, start);
    if (s.empty() || s == L".")
        return true;

    if (stripSingleFolder && isSingleFolder) {
        const size_t slash = s.find(L'\\');
        if (slash == std::wstring::npos) {
            if (outSkipped)
                *outSkipped = true;
            return true;
        }
        s.erase(0, slash + 1);
        if (s.empty()) {
            if (outSkipped)
                *outSkipped = true;
            return true;
        }
    }

    if (s[0] == L'\\')
        return false;
    if (s.size() >= 2 && s[1] == L':')
        return false;

    std::wstring clean;
    size_t pos = 0;
    while (pos <= s.size()) {
        size_t slash = s.find(L'\\', pos);
        if (slash == std::wstring::npos)
            slash = s.size();
        const std::wstring segment = s.substr(pos, slash - pos);
        if (!segment.empty() && segment != L".") {
            if (segment == L"..")
                return false;
            if (segment.back() == L'.' || segment.back() == L' ')
                return false;
            for (wchar_t c : segment) {
                if (c < 0x20 || c == L':' || c == L'<' || c == L'>' ||
                    c == L'"' || c == L'|' || c == L'?' || c == L'*')
                    return false;
            }
            if (IsReservedWindowsDeviceName(segment))
                return false;
            if (!clean.empty())
                clean.push_back(L'\\');
            clean += segment;
        }
        if (slash == s.size())
            break;
        pos = slash + 1;
    }
    if (clean.empty()) {
        if (outSkipped)
            *outSkipped = true;
        return true;
    }
    if (outRelative)
        *outRelative = std::move(clean);
    return true;
}

std::wstring ParentDirectory(const std::wstring& fullPath)
{
    const size_t slash = fullPath.find_last_of(L'\\');
    if (slash == std::wstring::npos)
        return {};
    if (slash == 2 && fullPath.size() >= 3 && fullPath[1] == L':')
        return fullPath.substr(0, 3);
    return fullPath.substr(0, slash);
}

std::wstring LeafName(const std::wstring& fullPath)
{
    const size_t slash = fullPath.find_last_of(L"\\/");
    return slash == std::wstring::npos ? fullPath : fullPath.substr(slash + 1);
}

// Single-stream handlers (bzip2, xz, zstd, brotli, lz4, lz5, lizard, lzip, lzma,
// lzma86, Z, Base64) commonly leave kPidPath empty because their format carries no
// internal file name. Synthesize the standard default output name from the archive
// file name, expanding compound tar aliases (e.g. .tbz2 -> .tar, .tzst -> .tar).
std::wstring SynthesizeFallbackEntryName(const HZ_Archive* archive)
{
    if (!archive || archive->archivePath.empty())
        return L"data";
    std::wstring name = LeafName(archive->archivePath);
    if (name.size() > 4 &&
        _wcsicmp(name.c_str() + name.size() - 4, L".001") == 0) {
        name.resize(name.size() - 4);
    }
    const size_t dot = name.find_last_of(L'.');
    std::wstring candidate;
    if (dot != std::wstring::npos && dot > 0 && dot + 1 < name.size()) {
        const std::wstring stem = name.substr(0, dot);
        const std::wstring ext = Lower(name.substr(dot + 1));
        candidate = hz::routing::IsTarCompoundAliasExtension(ext) ? (stem + L".tar") : stem;
    } else if (!name.empty()) {
        candidate = name + L".out";
    }
    while (!candidate.empty() && (candidate.back() == L'.' || candidate.back() == L' '))
        candidate.pop_back();
    if (candidate.empty() || candidate == L"." || candidate == L".." ||
        candidate.find_first_of(L"\\/:*?\"<>|") != std::wstring::npos) {
        return L"data";
    }
    return candidate;
}

bool FileExistsAt(const std::wstring& fullPath, WIN32_FILE_ATTRIBUTE_DATA* data)
{
    WIN32_FILE_ATTRIBUTE_DATA local{};
    WIN32_FILE_ATTRIBUTE_DATA* out = data ? data : &local;
    if (!::GetFileAttributesExW(
            ToExtendedPath(fullPath).c_str(), GetFileExInfoStandard, out))
        return false;
    return true;
}

bool SplitAbsolutePathComponents(
    const std::wstring& fullPath, std::wstring* outRoot,
    std::vector<std::wstring>* outParts)
{
    if (!outRoot || !outParts)
        return false;
    outRoot->clear();
    outParts->clear();
    std::wstring path = fullPath;
    if (path.rfind(L"\\\\?\\UNC\\", 0) == 0)
        path = L"\\\\" + path.substr(8);
    else if (path.rfind(L"\\\\?\\", 0) == 0)
        path = path.substr(4);
    if (path.size() >= 3 && path[1] == L':' && path[2] == L'\\') {
        const wchar_t drive = path[0];
        if (!((drive >= L'A' && drive <= L'Z') || (drive >= L'a' && drive <= L'z')))
            return false;
        *outRoot = path.substr(0, 3);
        path.erase(0, 3);
    } else if (path.rfind(L"\\\\", 0) == 0) {
        const size_t serverEnd = path.find(L'\\', 2);
        if (serverEnd == std::wstring::npos)
            return false;
        const size_t shareEnd = path.find(L'\\', serverEnd + 1);
        if (shareEnd == std::wstring::npos) {
            *outRoot = path + L"\\";
            path.clear();
        } else {
            *outRoot = path.substr(0, shareEnd + 1);
            path.erase(0, shareEnd + 1);
        }
    } else {
        return false;
    }
    size_t start = 0;
    while (start < path.size()) {
        size_t slash = path.find_first_of(L"\\/", start);
        if (slash == std::wstring::npos)
            slash = path.size();
        std::wstring part = path.substr(start, slash - start);
        if (!part.empty()) {
            if (part == L"." || part == L"..")
                return false;
            outParts->push_back(std::move(part));
        }
        if (slash == path.size())
            break;
        start = slash + 1;
    }
    return true;
}

// Metadata read from the archive for one item (files and directories alike).
struct ItemMetadata
{
    bool hasAttrib = false;
    uint32_t attrib = 0;
    bool hasCreation = false;
    FILETIME creation{};
    bool hasAccess = false;
    FILETIME access{};
    bool hasWrite = false;
    FILETIME write{};

    bool HasAnyTime() const noexcept { return hasCreation || hasAccess || hasWrite; }
    bool HasAny() const noexcept { return hasAttrib || HasAnyTime(); }
};

struct PendingDirectory
{
    std::wstring path;
    std::wstring display;
    ItemMetadata metadata;
};

// Only plain DOS attributes are restorable here. Reparse-point/symlink bits,
// directory (implicit), compressed, sparse, encrypted (EFS) and offline bits are
// deliberately never written. Symbolic/hard links, ADS and ACLs are not created.
constexpr DWORD kRestorableAttributeMask =
    FILE_ATTRIBUTE_READONLY | FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM |
    FILE_ATTRIBUTE_ARCHIVE | FILE_ATTRIBUTE_NOT_CONTENT_INDEXED;

HRESULT ApplyItemMetadataHandle(
    HANDLE handle, bool isDirectory, const ItemMetadata& metadata)
{
    if (handle == INVALID_HANDLE_VALUE)
        return E_HANDLE;
    FILE_ATTRIBUTE_TAG_INFO tag{};
    if (!::GetFileInformationByHandleEx(
            handle, FileAttributeTagInfo, &tag, sizeof(tag)))
        return HRESULT_FROM_WIN32(::GetLastError());
    if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
    if (((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) != isDirectory)
        return HRESULT_FROM_WIN32(ERROR_DIRECTORY);
    if (!metadata.HasAny())
        return S_OK;
    FILE_BASIC_INFO basic{};
    if (metadata.hasCreation)
        basic.CreationTime.QuadPart = static_cast<LONGLONG>(
            (static_cast<uint64_t>(metadata.creation.dwHighDateTime) << 32) |
            metadata.creation.dwLowDateTime);
    if (metadata.hasAccess)
        basic.LastAccessTime.QuadPart = static_cast<LONGLONG>(
            (static_cast<uint64_t>(metadata.access.dwHighDateTime) << 32) |
            metadata.access.dwLowDateTime);
    if (metadata.hasWrite)
        basic.LastWriteTime.QuadPart = static_cast<LONGLONG>(
            (static_cast<uint64_t>(metadata.write.dwHighDateTime) << 32) |
            metadata.write.dwLowDateTime);
    if (metadata.hasAttrib) {
        const DWORD directoryBit = tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY;
        basic.FileAttributes = directoryBit |
            (metadata.attrib & kRestorableAttributeMask);
        if (basic.FileAttributes == 0)
            basic.FileAttributes = FILE_ATTRIBUTE_NORMAL;
    }
    if (!::SetFileInformationByHandle(handle, FileBasicInfo, &basic, sizeof(basic)))
        return HRESULT_FROM_WIN32(::GetLastError());
    return S_OK;
}

HRESULT ApplyItemMetadata(
    const std::wstring& fullPath, bool isDirectory, const ItemMetadata& metadata)
{
    if (!metadata.HasAny())
        return S_OK;
    // Never follow a final-component reparse point. Callers hold non-deletable
    // directory handles for every ancestor, so this path cannot be redirected
    // by swapping a parent directory between the check and the open.
    const DWORD flags = FILE_FLAG_OPEN_REPARSE_POINT |
        (isDirectory ? FILE_FLAG_BACKUP_SEMANTICS : 0);
    HANDLE handle = ::CreateFileW(
        ToExtendedPath(fullPath).c_str(),
        FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | SYNCHRONIZE,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, flags, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return HRESULT_FROM_WIN32(::GetLastError());
    const HRESULT result = ApplyItemMetadataHandle(handle, isDirectory, metadata);
    ::CloseHandle(handle);
    return result;
}

bool LooksLikePeImage(const unsigned char* data, size_t size)
{
    if (!data || size < 0x40)
        return false;
    if (data[0] != 'M' || data[1] != 'Z')
        return false;
    const uint32_t peOffset =
        static_cast<uint32_t>(data[0x3C]) |
        (static_cast<uint32_t>(data[0x3D]) << 8) |
        (static_cast<uint32_t>(data[0x3E]) << 16) |
        (static_cast<uint32_t>(data[0x3F]) << 24);
    if (peOffset < 0x40 || static_cast<size_t>(peOffset) + 4 > size)
        return false;
    return data[peOffset] == 'P' && data[peOffset + 1] == 'E' &&
           data[peOffset + 2] == 0 && data[peOffset + 3] == 0;
}

bool ContainsSevenZipSignature(const unsigned char* data, size_t size)
{
    static constexpr unsigned char kSignature[6] = {0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C};
    if (!data || size <= sizeof(kSignature))
        return false;
    const unsigned char* begin = data + 1; // offset 0 is handled by the normal passes
    const unsigned char* end = data + size;
    return std::search(begin, end, kSignature, kSignature + sizeof(kSignature)) != end;
}

HRESULT OperationResultToHResult(int32_t opRes) noexcept
{
    switch (opRes) {
    case 3: return HRESULT_FROM_WIN32(ERROR_CRC);
    case 9: return E_ACCESSDENIED;
    case 8: return HRESULT_FROM_WIN32(ERROR_BAD_FORMAT);
    default: return HRESULT_FROM_WIN32(ERROR_FILE_CORRUPT);
    }
}

const wchar_t* OperationResultText(int32_t opRes) noexcept
{
    switch (opRes) {
    case 0: return L"OK";
    case 1: return L"unsupported compression method";
    case 2: return L"data error";
    case 3: return L"CRC check failed";
    case 4: return L"data unavailable";
    case 5: return L"unexpected end of data";
    case 6: return L"data after end of archive";
    case 7: return L"not an archive";
    case 8: return L"headers error";
    case 9: return L"wrong password";
    default: return L"operation failed";
    }
}

class OpenCallback final : public hz::IArchiveOpenCallback,
                           public hz::ICryptoGetTextPassword
{
public:
    OpenCallback(HZ_PasswordCallback pwdCb, void* userData)
        : pwdCb_(pwdCb), userData_(userData) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) || hz::IsIid(riid, hz::iid::IArchiveOpenCallback)) {
            *ppvObject = static_cast<hz::IArchiveOpenCallback*>(this);
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::ICryptoGetTextPassword)) {
            *ppvObject = static_cast<hz::ICryptoGetTextPassword*>(this);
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

    HRESULT STDMETHODCALLTYPE SetTotal(const UInt64*, const UInt64*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64*, const UInt64*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE CryptoGetTextPassword(BSTR* password) override
    {
        if (!password)
            return E_POINTER;
        *password = nullptr;
        passwordRequested_ = true;
        const HRESULT hr = PasswordFromCallback(pwdCb_, userData_, password);
        if (SUCCEEDED(hr) && *password) {
            if (!cachedPassword_.empty())
                ::SecureZeroMemory(cachedPassword_.data(), cachedPassword_.size() * sizeof(wchar_t));
            cachedPassword_.assign(*password, SysStringLen(*password));
            hasCachedPassword_ = true;
        }
        return hr;
    }

    ~OpenCallback()
    {
        if (!cachedPassword_.empty())
            ::SecureZeroMemory(cachedPassword_.data(), cachedPassword_.size() * sizeof(wchar_t));
    }

    bool PasswordRequested() const noexcept { return passwordRequested_; }
    bool HasCachedPassword() const noexcept { return hasCachedPassword_; }
    const std::wstring& CachedPassword() const noexcept { return cachedPassword_; }

private:
    std::atomic<ULONG> refs_{1};
    HZ_PasswordCallback pwdCb_ = nullptr;
    void* userData_ = nullptr;
    bool passwordRequested_ = false;
    bool hasCachedPassword_ = false;
    std::wstring cachedPassword_;
};

class VolumeOpenCallback final : public hz::IArchiveOpenCallback,
                                 public hz::IArchiveOpenVolumeCallback
{
public:
    explicit VolumeOpenCallback(const std::wstring& firstVolumePath)
        : dir_(ParentDirectory(firstVolumePath)),
          firstLeaf_(LeafName(firstVolumePath)),
          firstPath_(firstVolumePath) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) || hz::IsIid(riid, hz::iid::IArchiveOpenCallback)) {
            *ppvObject = static_cast<hz::IArchiveOpenCallback*>(this);
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::IArchiveOpenVolumeCallback)) {
            *ppvObject = static_cast<hz::IArchiveOpenVolumeCallback*>(this);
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

    HRESULT STDMETHODCALLTYPE SetTotal(const UInt64*, const UInt64*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64*, const UInt64*) override { return S_OK; }

    HRESULT STDMETHODCALLTYPE GetProperty(PROPID propID, PROPVARIANT* value) override
    {
        if (!value)
            return E_POINTER;
        hz::InitProp(value);
        if (propID == kPidName)
            return hz::SetPropBstr(value, firstLeaf_.c_str());
        if (propID == kPidSize) {
            WIN32_FILE_ATTRIBUTE_DATA data{};
            if (FileExistsAt(firstPath_, &data)) {
                const uint64_t size =
                    (static_cast<uint64_t>(data.nFileSizeHigh) << 32) | data.nFileSizeLow;
                hz::SetPropU64(value, size);
            }
            return S_OK;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetStream(const wchar_t* name, hz::IInStream** inStream) override
    {
        if (!inStream)
            return E_POINTER;
        *inStream = nullptr;
        if (!name || !name[0] || dir_.empty())
            return S_FALSE;
        const std::wstring leaf(name);
        if (leaf == L"." || leaf == L".." ||
            leaf.find_first_of(L"\\/:*?\"<>|") != std::wstring::npos) {
            return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
        }
        const std::wstring candidate = dir_ + L"\\" + leaf;
        WIN32_FILE_ATTRIBUTE_DATA data{};
        if (!FileExistsAt(candidate, &data) ||
            (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
            return S_FALSE;
        }
        return OpenInFileStream(candidate, true, inStream);
    }

private:
    std::atomic<ULONG> refs_{1};
    std::wstring dir_;
    std::wstring firstLeaf_;
    std::wstring firstPath_;
};

class ExtractCallback final : public hz::IArchiveExtractCallback,
                              public hz::ICryptoGetTextPassword
{
public:
    ExtractCallback(
        HZ_Archive* archive, const std::wstring& destAbs, bool testOnly,
        bool stripSingleFolder, bool isSingleFolder, const HZ_Control* control,
        HZ_ProgressCallback progressCb, HZ_PasswordCallback pwdCb,
        HZ_OverwriteCallback overwriteCb, void* userData,
        HZ_FileCommittedCallback fileCommittedCb, void* fileUserData)
        : archive_(archive), destAbs_(destAbs), testOnly_(testOnly),
          strip_(stripSingleFolder), singleFolder_(isSingleFolder), control_(control),
          progressCb_(progressCb), pwdCb_(pwdCb), overwriteCb_(overwriteCb),
          userData_(userData), fileCommittedCb_(fileCommittedCb),
          fileUserData_(fileUserData) {}

    ~ExtractCallback()
    {
        if (currentStream_) {
            currentStream_->Release();
            currentStream_ = nullptr;
        }
        // Cancellation/abort can bypass SetOperationResult; discard only our temp file.
        if (!currentTempPath_.empty())
            DeleteTempFileSafely(currentTempPath_);
        for (const auto& held : heldDirectories_) {
            if (held.handle != INVALID_HANDLE_VALUE)
                ::CloseHandle(held.handle);
        }
        heldDirectories_.clear();
    }

    // Opens (and optionally creates) every directory component and keeps a
    // handle open without FILE_SHARE_DELETE. As long as the guard lives, other
    // processes cannot rename/delete a guarded directory or swap it for a
    // junction. The final handle is returned for handle-relative operations.
    bool GuardDirectory(
        const std::wstring& directory, bool createMissing,
        HANDLE* outHandle, DWORD* outError)
    {
        if (outHandle)
            *outHandle = INVALID_HANDLE_VALUE;
        if (outError)
            *outError = ERROR_INVALID_PARAMETER;
        if (directory.empty())
            return false;
        const std::wstring full = GetFullPathString(directory);
        if (full.empty()) {
            if (outError)
                *outError = ::GetLastError();
            return false;
        }
        std::wstring root;
        std::vector<std::wstring> parts;
        if (!SplitAbsolutePathComponents(full, &root, &parts)) {
            if (outError)
                *outError = ERROR_INVALID_NAME;
            return false;
        }
        HANDLE rootHandle = FindHeldDirectory(root);
        if (rootHandle == INVALID_HANDLE_VALUE) {
            DWORD error = ERROR_SUCCESS;
            rootHandle = OpenOrCreateGuardedDirectory(root, false, &error);
            if (rootHandle == INVALID_HANDLE_VALUE) {
                if (outError)
                    *outError = error;
                return false;
            }
            heldDirectories_.push_back(HeldDirectory{Lower(root), rootHandle});
        }
        std::wstring current = root;
        HANDLE last = rootHandle;
        for (const auto& part : parts) {
            if (current.empty() || current.back() != L'\\')
                current.push_back(L'\\');
            current += part;
            HANDLE held = FindHeldDirectory(current);
            if (held == INVALID_HANDLE_VALUE) {
                DWORD error = ERROR_SUCCESS;
                held = OpenOrCreateGuardedDirectory(current, createMissing, &error);
                if (held == INVALID_HANDLE_VALUE) {
                    if (outError)
                        *outError = error;
                    return false;
                }
                heldDirectories_.push_back(HeldDirectory{Lower(current), held});
            }
            last = held;
        }
        if (outHandle)
            *outHandle = last;
        if (outError)
            *outError = ERROR_SUCCESS;
        return true;
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) ||
            hz::IsIid(riid, hz::iid::IArchiveExtractCallback)) {
            *ppvObject = static_cast<hz::IArchiveExtractCallback*>(this);
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::IProgress)) {
            *ppvObject = static_cast<hz::IProgress*>(
                static_cast<hz::IArchiveExtractCallback*>(this));
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::ICryptoGetTextPassword)) {
            *ppvObject = static_cast<hz::ICryptoGetTextPassword*>(this);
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
        const HRESULT controlHr = PollControl(control_);
        if (FAILED(controlHr))
            return controlHr;
        std::wstring displayPath;
        uint64_t totalSnapshot = 0;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            total_ = total;
            startedTick_ = ::GetTickCount64();
            lastTick_ = 0;
            totalSnapshot = total_;
            displayPath = currentDisplayPath_;
        }
        // Never call user code while holding progressMutex_: the solver may call
        // progress methods concurrently with GetStream/SetOperationResult.
        if (progressCb_)
            progressCb_(userData_, 0, totalSnapshot, displayPath.c_str(), 0);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64* completeValue) override
    {
        const HRESULT controlHr = PollControl(control_);
        if (FAILED(controlHr))
            return controlHr;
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
                displayPath = currentDisplayPath_;
            }
        }
        if (emit)
            progressCb_(userData_, completed, totalSnapshot, displayPath.c_str(), 0);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetStream(
        UInt32 index, hz::ISequentialOutStream** outStream, Int32 askExtractMode) override
    {
        if (!outStream)
            return E_POINTER;
        *outStream = nullptr;
        ReleaseCurrentStream();
        ResetCurrentItem();

        const HRESULT controlHr = PollControl(control_);
        if (FAILED(controlHr))
            return controlHr;
        if (askExtractMode != static_cast<Int32>(kAskExtract))
            return S_OK;
        if (!archive_ || !archive_->iface)
            return E_FAIL;

        hz::PropGuard isDirProp;
        HRESULT hr = archive_->iface->GetProperty(index, kPidIsDir, &isDirProp.value);
        const bool isDir = SUCCEEDED(hr) && isDirProp.value.vt == VT_BOOL &&
                           isDirProp.value.boolVal != VARIANT_FALSE;

        hz::PropGuard pathProp;
        hr = archive_->iface->GetProperty(index, kPidPath, &pathProp.value);
        if (FAILED(hr))
            return FailEngine(archive_->engine, hr, L"Could not read path of item %u", index);
        std::wstring rawPath;
        if ((!PropVariantToString(pathProp.value, &rawPath) || rawPath.empty()) &&
            !isDir && archive_->itemCount == 1) {
            rawPath = SynthesizeFallbackEntryName(archive_);
        }
        if (rawPath.empty()) {
            return FailEngine(
                archive_->engine, E_FAIL, L"Item %u has no usable UTF-16 path", index);
        }

        std::wstring rel;
        bool skipped = false;
        if (!SanitizeEntryPath(
                rawPath, strip_, singleFolder_, &rel, &skipped)) {
            return FailEngine(
                archive_->engine, HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Refusing unsafe archive path '%s'", rawPath.c_str());
        }
        if (skipped)
            return S_OK;

        ItemMetadata metadata;
        {
            hz::PropGuard attribProp;
            if (SUCCEEDED(archive_->iface->GetProperty(index, kPidAttrib, &attribProp.value))) {
                uint64_t value = 0;
                if (PropVariantToUInt64(attribProp.value, &value)) {
                    metadata.hasAttrib = true;
                    metadata.attrib = static_cast<uint32_t>(value);
                }
            }
            auto readTime = [&](PROPID propId, FILETIME* out, bool* present) {
                hz::PropGuard timeProp;
                if (SUCCEEDED(archive_->iface->GetProperty(index, propId, &timeProp.value)) &&
                    timeProp.value.vt == VT_FILETIME &&
                    (timeProp.value.filetime.dwLowDateTime != 0 ||
                     timeProp.value.filetime.dwHighDateTime != 0)) {
                    *out = timeProp.value.filetime;
                    *present = true;
                }
            };
            readTime(kPidCTime, &metadata.creation, &metadata.hasCreation);
            readTime(kPidATime, &metadata.access, &metadata.hasAccess);
            readTime(kPidMTime, &metadata.write, &metadata.hasWrite);
        }

        uint64_t newSize = 0;
        hz::PropGuard sizeProp;
        if (SUCCEEDED(archive_->iface->GetProperty(index, kPidSize, &sizeProp.value)))
            PropVariantToUInt64(sizeProp.value, &newSize);

        const std::wstring fullPath = destAbs_.empty() ? rel : (destAbs_ + L"\\" + rel);
        std::wstring chosenPath = fullPath;

        if (isDir) {
            HANDLE directoryHandle = INVALID_HANDLE_VALUE;
            DWORD guardError = ERROR_SUCCESS;
            if (!GuardDirectory(chosenPath, true, &directoryHandle, &guardError)) {
                return FailEngine(
                    archive_->engine, HRESULT_FROM_WIN32(guardError),
                    L"Could not safely create directory '%s' (junction/symbolic link or access error)",
                    chosenPath.c_str());
            }
            {
                std::lock_guard<std::mutex> lock(progressMutex_);
                currentPathAbs_ = chosenPath;
                currentDisplayPath_ = rel;
                currentIsDir_ = true;
                // Directory timestamps/attributes are applied only after every item has
                // been processed (deepest first); otherwise later child creation would
                // overwrite the directory's LastWriteTime again.
                if (metadata.HasAny())
                    pendingDirectories_.push_back(PendingDirectory{chosenPath, rel, metadata});
            }
            return S_OK;
        }

        // Guard the parent before consulting the overwrite callback. The callback
        // can wait on UI input for a long time, so a junction swapped in while it
        // is open must not be able to redirect the subsequent temp-file creation.
        std::wstring chosenParent = ParentDirectory(chosenPath);
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        DWORD guardError = ERROR_SUCCESS;
        if (chosenParent.empty() ||
            !GuardDirectory(chosenParent, true, &parentHandle, &guardError)) {
            return FailEngine(
                archive_->engine, HRESULT_FROM_WIN32(guardError),
                L"Could not safely access parent directory for '%s' (junction/symbolic link or access error)",
                chosenPath.c_str());
        }

        WIN32_FILE_ATTRIBUTE_DATA existing{};
        const bool exists = FileExistsAt(chosenPath, &existing);
        if (exists) {
            if (existing.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
                return FailEngine(
                    archive_->engine, HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS),
                    L"Cannot overwrite directory with file '%s'", chosenPath.c_str());
            }
            int32_t action = HZ_OW_OVERWRITE;
            if (skipAll_)
                action = HZ_OW_SKIP_ALL;
            else if (!overwriteAll_ && overwriteCb_) {
                wchar_t renameBuffer[kMaxRenameChars]{};
                const uint64_t existSize =
                    (static_cast<uint64_t>(existing.nFileSizeHigh) << 32) |
                    existing.nFileSizeLow;
                const int64_t existTime =
                    static_cast<int64_t>(
                        (static_cast<uint64_t>(existing.ftLastWriteTime.dwHighDateTime) << 32) |
                        existing.ftLastWriteTime.dwLowDateTime);
                const int64_t newTime = metadata.hasWrite
                    ? static_cast<int64_t>(
                          (static_cast<uint64_t>(metadata.write.dwHighDateTime) << 32) |
                          metadata.write.dwLowDateTime)
                    : 0;
                action = overwriteCb_(
                    userData_, chosenPath.c_str(), existSize, existTime, newSize, newTime,
                    renameBuffer, kMaxRenameChars);
                renameBuffer[kMaxRenameChars - 1] = L'\0';
                if (action == HZ_OW_RENAME) {
                    if (!renameBuffer[0]) {
                        return FailEngine(
                            archive_->engine, E_INVALIDARG,
                            L"Overwrite callback returned RENAME without a destination path");
                    }
                    chosenPath = GetFullPathString(renameBuffer);
                    if (chosenPath.empty()) {
                        return FailEngine(
                            archive_->engine, E_FAIL,
                            L"Rename destination '%s' is invalid", renameBuffer);
                    }
                }
            }
            if (action == HZ_OW_OVERWRITE_ALL) {
                overwriteAll_ = true;
                action = HZ_OW_OVERWRITE;
            } else if (action == HZ_OW_SKIP_ALL) {
                skipAll_ = true;
                action = HZ_OW_SKIP;
            }
            if (action == HZ_OW_CANCEL)
                return E_ABORT;
            if (action == HZ_OW_SKIP)
                return S_OK;
            if (action != HZ_OW_OVERWRITE && action != HZ_OW_RENAME) {
                return FailEngine(
                    archive_->engine, E_INVALIDARG,
                    L"Overwrite callback returned unknown action %d", action);
            }
        }

        // RENAME can choose a different parent outside the original destination.
        // Guard that parent chain as well before using the handle-relative rename.
        const std::wstring finalParent = ParentDirectory(chosenPath);
        if (finalParent.empty()) {
            return FailEngine(
                archive_->engine, HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Could not resolve parent directory for '%s'", chosenPath.c_str());
        }
        if (!EqualsNoCase(finalParent, chosenParent) ||
            parentHandle == INVALID_HANDLE_VALUE) {
            guardError = ERROR_SUCCESS;
            if (!GuardDirectory(finalParent, true, &parentHandle, &guardError)) {
                return FailEngine(
                    archive_->engine, HRESULT_FROM_WIN32(guardError),
                    L"Could not safely access parent directory for '%s' (junction/symbolic link or access error)",
                    chosenPath.c_str());
            }
            chosenParent = finalParent;
        }

        // Write to a unique sibling temp file; only promote it to the real name after
        // 7-Zip reports a fully verified item. A corrupt item or mid-file cancellation
        // must never truncate or delete the user's pre-existing destination file.
        const std::wstring tempDirectory = chosenParent.empty() ? destAbs_ : chosenParent;
        std::wstring tempPath;
        hz::IOutStream* stream = nullptr;
        HANDLE fileHandle = INVALID_HANDLE_VALUE;
        for (uint32_t attempt = 0; attempt < 64 && !stream; ++attempt) {
            tempPath = tempDirectory + L"\\hz-ext-" +
                std::to_wstring(::GetCurrentProcessId()) + L"-" +
                std::to_wstring(++nextTempId_) + L".tmp";
            fileHandle = INVALID_HANDLE_VALUE;
            hr = CreateTransactionalOutFileStream(tempPath, &stream, &fileHandle);
            if (SUCCEEDED(hr) && stream)
                break;
            const bool tempAlreadyExists = hr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
                                           hr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS);
            if (!tempAlreadyExists)
                break;
            stream = nullptr;
        }
        if (FAILED(hr)) {
            return FailEngine(
                archive_->engine, hr, L"Could not create temporary output file for '%s'", chosenPath.c_str());
        }
        if (!stream) {
            return FailEngine(
                archive_->engine, E_FAIL, L"Could not allocate temporary output for '%s'", chosenPath.c_str());
        }
        stream->AddRef();
        currentStream_ = stream;
        *outStream = static_cast<hz::ISequentialOutStream*>(stream);
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            currentPathAbs_ = chosenPath;
            currentTempPath_ = tempPath;
            currentDisplayPath_ = rel;
            currentIsDir_ = false;
            currentMetadata_ = metadata;
            currentParentHandle_ = parentHandle;
            currentFileHandle_ = fileHandle;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE PrepareOperation(Int32) override
    {
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetOperationResult(Int32 opRes) override
    {
        const bool ok = opRes == kOpOK;
        std::wstring finalPath;
        std::wstring tempPath;
        std::wstring display;
        bool isDir = false;
        ItemMetadata metadata;
        HANDLE fileHandle = INVALID_HANDLE_VALUE;
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            finalPath = currentPathAbs_;
            tempPath = currentTempPath_;
            display = currentDisplayPath_;
            isDir = currentIsDir_;
            metadata = currentMetadata_;
            fileHandle = currentFileHandle_;
            parentHandle = currentParentHandle_;
        }
        if (!ok) {
            ReleaseCurrentStream();
            if (!tempPath.empty())
                DeleteTempFileSafely(tempPath);
            RecordFailure(OperationResultToHResult(opRes), OperationResultText(opRes), display);
        } else if (!isDir && !finalPath.empty()) {
            const std::wstring leaf = LeafName(finalPath);
            if (tempPath.empty() || fileHandle == INVALID_HANDLE_VALUE ||
                parentHandle == INVALID_HANDLE_VALUE || leaf.empty()) {
                ReleaseCurrentStream();
                if (!tempPath.empty())
                    DeleteTempFileSafely(tempPath);
                RecordFailure(E_FAIL, L"internal error: missing temporary output", display);
            } else {
                // Rename through the already-open temp-file handle relative to the
                // guarded parent directory. There is no check-then-MoveFileEx window:
                // neither the temp file nor any ancestor can be swapped by another
                // process while this call runs.
                const HRESULT renameHr = RenameOutFileStreamHandle(
                    fileHandle, finalPath, true);
                if (FAILED(renameHr)) {
                    ReleaseCurrentStream();
                    DeleteTempFileSafely(tempPath);
                    RecordFailure(
                        renameHr,
                        L"Could not replace destination file (" +
                            FormatHResult(renameHr) + L")",
                        display);
                } else {
                    // Keep the file handle open while reporting the committed path.
                    // Zone.Identifier writes use FILE_SHARE_READ|WRITE|DELETE, so the
                    // callback can attach the ADS. Metadata is then applied through
                    // this handle, so neither a symlink/hardlink nor a concurrent path
                    // swap can redirect the metadata write.
                    if (fileCommittedCb_) {
                        try {
                            fileCommittedCb_(fileUserData_, finalPath.c_str());
                        } catch (...) {
                        }
                    }
                    const HRESULT metadataHr =
                        ApplyItemMetadataHandle(fileHandle, false, metadata);
                    ReleaseCurrentStream();
                    if (FAILED(metadataHr)) {
                        RecordFailure(
                            metadataHr,
                            L"Could not restore file attributes/timestamps (" +
                                FormatHResult(metadataHr) + L")",
                            display);
                    }
                }
            }
        } else {
            ReleaseCurrentStream();
        }
        ResetCurrentItem();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE CryptoGetTextPassword(BSTR* password) override
    {
        if (!password)
            return E_POINTER;
        *password = nullptr;
        return PasswordFromCallback(pwdCb_, userData_, password);
    }

    uint32_t GetErrorCount() const noexcept
    {
        std::lock_guard<std::mutex> lock(errorMutex_);
        return errorCount_;
    }
    HRESULT GetFirstError() const noexcept
    {
        std::lock_guard<std::mutex> lock(errorMutex_);
        return firstError_;
    }
    const std::wstring& GetFirstErrorText() const noexcept { return firstErrorText_; }
    const std::wstring& GetFirstErrorPath() const noexcept { return firstErrorPath_; }

    // Applies the deferred directory metadata after 7-Zip has finished all items,
    // deepest paths first so touching a parent never modifies a child.
    void ApplyPendingDirectoryMetadata()
    {
        std::vector<PendingDirectory> pending;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            pending.swap(pendingDirectories_);
        }
        auto depthOf = [](const std::wstring& path) {
            return static_cast<size_t>(std::count(path.begin(), path.end(), L'\\'));
        };
        std::stable_sort(
            pending.begin(), pending.end(),
            [&](const PendingDirectory& a, const PendingDirectory& b) {
                return depthOf(a.path) > depthOf(b.path);
            });
        for (const auto& entry : pending) {
            const HRESULT hr = ApplyItemMetadata(entry.path, true, entry.metadata);
            if (FAILED(hr)) {
                RecordFailure(
                    hr,
                    L"Could not restore directory attributes/timestamps (" +
                        FormatHResult(hr) + L")",
                    entry.display);
            }
        }
    }

private:
    struct HeldDirectory
    {
        std::wstring key;
        HANDLE handle = INVALID_HANDLE_VALUE;
    };

    HANDLE FindHeldDirectory(const std::wstring& path) const noexcept
    {
        const std::wstring key = Lower(path);
        for (const auto& held : heldDirectories_) {
            if (held.key == key)
                return held.handle;
        }
        return INVALID_HANDLE_VALUE;
    }

    static HANDLE OpenGuardedDirectory(
        const std::wstring& path, DWORD* error) noexcept
    {
        HANDLE handle = ::CreateFileW(
            ToExtendedPath(path).c_str(),
            FILE_LIST_DIRECTORY | FILE_TRAVERSE | FILE_READ_ATTRIBUTES | SYNCHRONIZE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
        if (handle == INVALID_HANDLE_VALUE) {
            if (error)
                *error = ::GetLastError();
            return INVALID_HANDLE_VALUE;
        }
        FILE_ATTRIBUTE_TAG_INFO tag{};
        if (!::GetFileInformationByHandleEx(
                handle, FileAttributeTagInfo, &tag, sizeof(tag))) {
            const DWORD queryError = ::GetLastError();
            ::CloseHandle(handle);
            if (error)
                *error = queryError;
            return INVALID_HANDLE_VALUE;
        }
        if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
            ::CloseHandle(handle);
            if (error)
                *error = ERROR_CANT_ACCESS_FILE;
            return INVALID_HANDLE_VALUE;
        }
        if ((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) {
            ::CloseHandle(handle);
            if (error)
                *error = ERROR_DIRECTORY;
            return INVALID_HANDLE_VALUE;
        }
        if (error)
            *error = ERROR_SUCCESS;
        return handle;
    }

    static HANDLE OpenOrCreateGuardedDirectory(
        const std::wstring& path, bool createMissing, DWORD* error) noexcept
    {
        HANDLE handle = OpenGuardedDirectory(path, error);
        if (handle != INVALID_HANDLE_VALUE)
            return handle;
        const DWORD openError = error ? *error : ERROR_SUCCESS;
        if (!createMissing ||
            (openError != ERROR_FILE_NOT_FOUND && openError != ERROR_PATH_NOT_FOUND))
            return INVALID_HANDLE_VALUE;
        if (!::CreateDirectoryW(ToExtendedPath(path).c_str(), nullptr)) {
            const DWORD createError = ::GetLastError();
            if (createError != ERROR_ALREADY_EXISTS) {
                if (error)
                    *error = createError;
                return INVALID_HANDLE_VALUE;
            }
        }
        return OpenGuardedDirectory(path, error);
    }

    // The parent directory is held without FILE_SHARE_DELETE for the whole
    // extraction, so this path cannot be redirected through a swapped ancestor.
    void DeleteTempFileSafely(const std::wstring& tempPath)
    {
        if (tempPath.empty())
            return;
        ::DeleteFileW(ToExtendedPath(tempPath).c_str());
    }

    void ReleaseCurrentStream() noexcept
    {
        if (currentStream_) {
            currentStream_->Release();
            currentStream_ = nullptr;
        }
        currentFileHandle_ = INVALID_HANDLE_VALUE;
        currentParentHandle_ = INVALID_HANDLE_VALUE;
    }

    void ResetCurrentItem()
    {
        std::lock_guard<std::mutex> lock(progressMutex_);
        currentPathAbs_.clear();
        currentTempPath_.clear();
        currentDisplayPath_.clear();
        currentIsDir_ = false;
        currentMetadata_ = ItemMetadata{};
        currentFileHandle_ = INVALID_HANDLE_VALUE;
        currentParentHandle_ = INVALID_HANDLE_VALUE;
    }

    void RecordFailure(HRESULT hr, const std::wstring& text, const std::wstring& displayPath)
    {
        std::lock_guard<std::mutex> lock(errorMutex_);
        if (errorCount_ == 0) {
            firstError_ = hr;
            firstErrorText_ = text;
            firstErrorPath_ = displayPath;
        }
        ++errorCount_;
    }

    std::atomic<ULONG> refs_{1};
    HZ_Archive* archive_ = nullptr;
    std::wstring destAbs_;
    bool testOnly_ = false;
    bool strip_ = false;
    bool singleFolder_ = false;
    const HZ_Control* control_ = nullptr;
    HZ_ProgressCallback progressCb_ = nullptr;
    HZ_PasswordCallback pwdCb_ = nullptr;
    HZ_OverwriteCallback overwriteCb_ = nullptr;
    void* userData_ = nullptr;
    HZ_FileCommittedCallback fileCommittedCb_ = nullptr;
    void* fileUserData_ = nullptr;
    std::vector<HeldDirectory> heldDirectories_;

    uint64_t total_ = 0;
    uint64_t startedTick_ = 0;
    uint64_t lastTick_ = 0;
    mutable std::mutex progressMutex_;
    bool overwriteAll_ = false;
    bool skipAll_ = false;

    hz::IOutStream* currentStream_ = nullptr;
    HANDLE currentFileHandle_ = INVALID_HANDLE_VALUE;
    HANDLE currentParentHandle_ = INVALID_HANDLE_VALUE;
    std::wstring currentPathAbs_;
    std::wstring currentTempPath_;
    std::wstring currentDisplayPath_;
    bool currentIsDir_ = false;
    ItemMetadata currentMetadata_;
    std::vector<PendingDirectory> pendingDirectories_;

    mutable std::mutex errorMutex_;
    uint32_t errorCount_ = 0;
    HRESULT firstError_ = S_OK;
    std::wstring firstErrorText_;
    std::wstring firstErrorPath_;
    uint32_t nextTempId_ = 0;
};

struct CachedPasswordContext
{
    const std::wstring* password = nullptr;
};

int32_t __stdcall ReplayCachedPasswordCallback(
    void* userData, wchar_t* outPassword, uint32_t maxChars)
{
    if (!userData || !outPassword || maxChars == 0)
        return 0;
    const auto* ctx = static_cast<const CachedPasswordContext*>(userData);
    if (!ctx->password)
        return 0;
    const size_t copied = std::min<size_t>(ctx->password->size(), static_cast<size_t>(maxChars - 1));
    if (copied > 0)
        std::wmemcpy(outPassword, ctx->password->data(), copied);
    outPassword[copied] = L'\0';
    return 1;
}

struct BackendOpenResult
{
    hz::ComPtr<hz::IInArchive> iface;
    std::wstring formatName;
    bool headersEncrypted = false;
    bool pePrefixedContainer = false;
    bool sawAbort = false;
    bool hasCachedPassword = false;
    std::wstring cachedPassword;
    HRESULT lastHandlerHr = E_FAIL;

    ~BackendOpenResult()
    {
        if (!cachedPassword.empty())
            ::SecureZeroMemory(cachedPassword.data(), cachedPassword.size() * sizeof(wchar_t));
    }
};

HRESULT OpenOnBackend(
    HZ_Backend* backend, const std::wstring& absolute,
    const std::wstring& archiveExtension, bool volumeSet,
    hz::ComPtr<hz::IInStream>& stream, const std::vector<unsigned char>& prefix,
    size_t prefixSize, HZ_PasswordCallback pwdCb, void* userData,
    BackendOpenResult* out)
{
    if (!backend || !out)
        return E_INVALIDARG;
    out->iface.reset();
    out->formatName.clear();
    out->headersEncrypted = false;
    out->pePrefixedContainer = false;
    out->sawAbort = false;
    out->lastHandlerHr = E_FAIL;

    const uint32_t formatCount = backend->formatCount;
    bool opened = false;
    bool sawAbort = false;
    HRESULT lastHandlerHr = E_FAIL;
    bool extensionMatchedAny = false;

    // Format probing: stream handlers such as Brotli intentionally return S_OK
    // from Open() without validating input, leaving validation to IsArc().
    // Therefore we must never select a handler from Open() alone.
    for (int pass = 0; pass < 3 && !out->iface; ++pass) {
        if (pass >= 1 && sawAbort)
            break; // Never probe fallback formats after an encrypted header prompt was rejected/cancelled.
        if (pass == 2 && extensionMatchedAny)
            break; // Signature-less stream decoders (e.g. brotli) must not hijack known-extension files.
        for (uint32_t i = 0; i < formatCount && !out->iface; ++i) {
            hz::PropGuard classProp;
            HRESULT hr = ReadHandlerProperty(backend, i, 1 /* kClassID */, &classProp.value);
            if (FAILED(hr) || classProp.value.vt != VT_BSTR)
                continue;
            hz::PropGuard nameProp;
            std::wstring handlerName;
            if (SUCCEEDED(ReadHandlerProperty(backend, i, 0 /* kName */, &nameProp.value)))
                PropVariantToString(nameProp.value, &handlerName);
            // Defense in depth: never invoke the older ZS Cab handler under any circumstance
            // (even for disguised, split or PE-prefixed MSCF payloads).
            if (!backend->isOfficial && _wcsicmp(handlerName.c_str(), L"Cab") == 0)
                continue;
            hz::PropGuard extProp;
            std::wstring handlerExtensions;
            if (SUCCEEDED(ReadHandlerProperty(backend, i, 2 /* kExtension */, &extProp.value)))
                PropVariantToString(extProp.value, &handlerExtensions);
            const bool extensionMatch = ExtensionListContains(handlerExtensions, archiveExtension);
            if (pass == 0) {
                if (!extensionMatch)
                    continue;
                extensionMatchedAny = true;
            } else if (extensionMatch) {
                continue;
            }

            HZ_Backend::Func_IsArc isArc = nullptr;
            if (backend->getIsArc) {
                HZ_Backend::Func_IsArc resolved = nullptr;
                if (SUCCEEDED(backend->getIsArc(i, &resolved)))
                    isArc = resolved;
            }
            if (pass == 0) {
                // k_IsArc_Res_NEED_MORE (2) is not a rejection: hand it to Open()
                // and let the real handler decide with the complete stream.
                if (isArc && isArc(prefix.data(), prefixSize) == 0)
                    continue;
            } else if (pass == 1) {
                // Strict magic-signature match (handles misnamed containers like .7z renamed to .zip).
                if (!MatchesHandlerSignature(backend, i, prefix.data(), prefixSize))
                    continue;
            } else {
                // Unknown extension only: allow handlers whose IsArc confirms content.
                if (!isArc || isArc(prefix.data(), prefixSize) == 0)
                    continue;
            }

            GUID clsid{};
            if (FAILED(GuidFromPropVariant(classProp.value, &clsid)))
                continue;
            hz::IInArchive* candidate = nullptr;
            hr = CreateComObject(
                backend, clsid, hz::iid::IInArchive, reinterpret_cast<void**>(&candidate));
            if (FAILED(hr) || !candidate)
                continue;
            hz::ComPtr<hz::IInArchive> candidateHolder(candidate);

            hr = stream->Seek(0, 0, nullptr);
            if (FAILED(hr)) {
                lastHandlerHr = hr;
                continue;
            }
            auto* callback = new (std::nothrow) OpenCallback(pwdCb, userData);
            if (!callback)
                return E_OUTOFMEMORY;
            hz::ComPtr<hz::IArchiveOpenCallback> callbackHolder(callback);
            const UInt64 maxCheckStartPosition = 1ull << 23;
            hr = candidate->Open(stream.get(), &maxCheckStartPosition, callback);
            if (hr == E_ABORT || (hr != S_OK && callback->PasswordRequested()))
                sawAbort = true;
            // Some handlers (notably 7z with bad encrypted headers or corrupt
            // databases) return S_FALSE after partially parsing. Only S_OK is
            // a fully opened archive.
            if (hr == S_OK) {
                out->iface = std::move(candidateHolder);
                out->formatName = std::move(handlerName);
                out->headersEncrypted = callback->PasswordRequested();
                if (callback->HasCachedPassword()) {
                    out->hasCachedPassword = true;
                    out->cachedPassword = callback->CachedPassword();
                }
                opened = true;
                break;
            }
            lastHandlerHr = hr;
            candidate->Close();
            if (sawAbort)
                break;
        }
    }

    // SFX fallback: extension/signature/IsArc probing could not identify the
    // file. If it is a PE image whose first 1 MiB contains the 7z signature at
    // a non-zero offset (i.e. an executable stub prepended to a 7z payload),
    // let this backend's 7z handler itself search for the real header within 8 MiB.
    // A plain PE file without a valid embedded 7z archive still fails here.
    if (!out->iface && !sawAbort && LooksLikePeImage(prefix.data(), prefixSize) &&
        ContainsSevenZipSignature(prefix.data(), prefixSize)) {
        uint32_t sevenZipFormatIndex = 0;
        if (SUCCEEDED(FindBackendFormatIndex(backend, L"7z", &sevenZipFormatIndex))) {
            hz::PropGuard classProp;
            if (SUCCEEDED(ReadHandlerProperty(
                    backend, sevenZipFormatIndex, 1 /* kClassID */, &classProp.value))) {
                GUID clsid{};
                if (SUCCEEDED(GuidFromPropVariant(classProp.value, &clsid))) {
                    hz::IInArchive* candidate = nullptr;
                    if (SUCCEEDED(CreateComObject(
                            backend, clsid, hz::iid::IInArchive,
                            reinterpret_cast<void**>(&candidate))) && candidate) {
                        hz::ComPtr<hz::IInArchive> candidateHolder(candidate);
                        if (SUCCEEDED(stream->Seek(0, 0, nullptr))) {
                            auto* callback = new (std::nothrow) OpenCallback(pwdCb, userData);
                            if (!callback)
                                return E_OUTOFMEMORY;
                            hz::ComPtr<hz::IArchiveOpenCallback> callbackHolder(callback);
                            const UInt64 maxCheckStartPosition = 1ull << 23;
                            const HRESULT sfxHr =
                                candidate->Open(stream.get(), &maxCheckStartPosition, callback);
                            if (sfxHr == E_ABORT ||
                                (sfxHr != S_OK && callback->PasswordRequested()))
                                sawAbort = true;
                            if (sfxHr == S_OK) {
                                out->iface = std::move(candidateHolder);
                                out->formatName = L"7z";
                                out->headersEncrypted = callback->PasswordRequested();
                                out->pePrefixedContainer = true;
                                opened = true;
                            } else {
                                lastHandlerHr = sfxHr;
                                candidate->Close();
                            }
                        }
                    }
                }
            }
        }
    }

    // Raw split-file (.001/.002/...) fallback: when detection over the virtual
    // concatenated stream failed (because the payload itself is not an archive, e.g.
    // movie.mp4.001 + movie.mp4.002), let the Split handler open the literal .001
    // file via IArchiveOpenVolumeCallback so users can inspect and merge/extract it.
    if (!out->iface && !sawAbort && volumeSet) {
        uint32_t splitIndex = 0;
        if (SUCCEEDED(FindBackendFormatIndex(backend, L"Split", &splitIndex))) {
            hz::PropGuard classProp;
            if (SUCCEEDED(ReadHandlerProperty(
                    backend, splitIndex, 1 /* kClassID */, &classProp.value))) {
                GUID clsid{};
                if (SUCCEEDED(GuidFromPropVariant(classProp.value, &clsid))) {
                    hz::ComPtr<hz::IInStream> firstStream;
                    if (SUCCEEDED(OpenInFileStream(absolute, true, firstStream.put()))) {
                        hz::IInArchive* candidate = nullptr;
                        if (SUCCEEDED(CreateComObject(
                                backend, clsid, hz::iid::IInArchive,
                                reinterpret_cast<void**>(&candidate))) && candidate) {
                            hz::ComPtr<hz::IInArchive> candidateHolder(candidate);
                            auto* volCb = new (std::nothrow) VolumeOpenCallback(absolute);
                            if (!volCb)
                                return E_OUTOFMEMORY;
                            hz::ComPtr<hz::IArchiveOpenCallback> volHolder(volCb);
                            const UInt64 maxCheckStartPosition = 0;
                            const HRESULT splitHr =
                                candidate->Open(firstStream.get(), &maxCheckStartPosition, volCb);
                            if (splitHr == S_OK) {
                                out->iface = std::move(candidateHolder);
                                stream = std::move(firstStream);
                                out->formatName = L"Split";
                                out->headersEncrypted = false;
                                opened = true;
                            } else {
                                lastHandlerHr = splitHr;
                                candidate->Close();
                            }
                        }
                    }
                }
            }
        }
    }

    // Content-based SFX classification for every successful 7z open, not just the
    // fallback above: a PE image followed by a 7z payload stays an SFX container
    // even when it was opened through another pass (for example a SFX file renamed
    // to ".7z", whose extension matches the 7z handler directly). Mutations must
    // refuse such files so the PE stub can never be dropped by a plain 7z rewrite.
    if (opened && _wcsicmp(out->formatName.c_str(), L"7z") == 0 &&
        LooksLikePeImage(prefix.data(), prefixSize)) {
        out->pePrefixedContainer = true;
    }

    out->sawAbort = sawAbort;
    out->lastHandlerHr = lastHandlerHr;
    return S_OK;
}

} // namespace

HRESULT PollControl(const HZ_Control* control)
{
    if (!control)
        return S_OK;
    for (;;) {
        if (control->cancelFlag && *control->cancelFlag != 0)
            return E_ABORT;
        if (!control->pauseFlag || *control->pauseFlag == 0)
            return S_OK;
        ::Sleep(15);
    }
}

HRESULT PasswordFromCallback(
    HZ_PasswordCallback callback, void* userData, BSTR* outPassword)
{
    if (!outPassword)
        return E_POINTER;
    *outPassword = nullptr;
    if (!callback)
        return E_ABORT;
    wchar_t buffer[kMaxPasswordChars]{};
    const int32_t result = callback(userData, buffer, kMaxPasswordChars);
    if (result != 1)
        return E_ABORT;
    buffer[kMaxPasswordChars - 1] = L'\0';
    const size_t length = std::wcslen(buffer);
    *outPassword = SysAllocStringLen(buffer, static_cast<UINT>(length));
    return *outPassword ? S_OK : E_OUTOFMEMORY;
}

extern "C" {

int32_t HZ_OpenArchiveInternal(
    HZ_Engine* engine, const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb, void* userData, HZ_Archive** outArchive, bool preferZs)
{
    if (outArchive)
        *outArchive = nullptr;
    if (!engine || !archivePath || !archivePath[0] || !outArchive)
        return E_INVALIDARG;

    const std::wstring absolute = GetFullPathString(archivePath);
    if (absolute.empty()) {
        const DWORD error = ::GetLastError();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not resolve archive path '%s'", archivePath);
    }
    const DWORD attrs = ::GetFileAttributesW(ToExtendedPath(absolute).c_str());
    if (attrs == INVALID_FILE_ATTRIBUTES || (attrs & FILE_ATTRIBUTE_DIRECTORY)) {
        const DWORD error = attrs == INVALID_FILE_ATTRIBUTES ? ::GetLastError() : ERROR_FILE_NOT_FOUND;
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Archive file was not found: '%s'", absolute.c_str());
    }

    const std::wstring volumeSuffix = L".001";
    const bool volumeSet = absolute.size() > volumeSuffix.size() &&
        _wcsicmp(absolute.c_str() + absolute.size() - volumeSuffix.size(), volumeSuffix.c_str()) == 0;
    const std::wstring detectionName = volumeSet
        ? absolute.substr(0, absolute.size() - volumeSuffix.size())
        : absolute;
    hz::ComPtr<hz::IInStream> stream;
    HRESULT hr = volumeSet
        ? OpenVolumeSetStream(detectionName, stream.put())
        : OpenInFileStream(absolute, true, stream.put());
    if (FAILED(hr))
        return FailEngine(
            engine, hr, L"Could not open archive file '%s'", absolute.c_str());

    const std::wstring archiveExtension = ArchiveExtensionOf(detectionName);
    std::vector<unsigned char> prefix(1u << 20);
    size_t prefixSize = 0;
    hr = stream->Seek(0, 0, nullptr);
    if (SUCCEEDED(hr)) {
        while (prefixSize < prefix.size()) {
            UInt32 got = 0;
            const UInt32 request = static_cast<UInt32>(
                std::min<size_t>(prefix.size() - prefixSize, 1u << 20));
            hr = stream->Read(prefix.data() + prefixSize, request, &got);
            if (FAILED(hr) || got == 0)
                break;
            prefixSize += got;
        }
    }

    // CAB/LZX is the security-sensitive handler: when the extension or the
    // MSCF magic identifies it, only the patched official backend may touch it.
    const bool cabLocked = archiveExtension == L"cab" ||
        (prefixSize >= 4 && std::memcmp(prefix.data(), "MSCF", 4) == 0);
    HZ_Backend* order[2] = {nullptr, nullptr};
    if (cabLocked) {
        order[0] = &engine->official;
    } else if (hz::routing::IsZsPreferredExtension(archiveExtension) || preferZs) {
        order[0] = &engine->zs;
        order[1] = &engine->official;
    } else {
        order[0] = &engine->official;
        order[1] = &engine->zs;
    }

    hz::ComPtr<hz::IInArchive> opened;
    std::wstring openedFormatName;
    bool openedHeadersEncrypted = false;
    bool openedPePrefixedContainer = false;
    HZ_Backend* openedBackend = nullptr;
    HRESULT lastHandlerHr = E_FAIL;
    bool sawAbort = false;
    bool hasCachedPassword = false;
    std::wstring cachedPassword;
    auto wipeCachedPassword = [&]() {
        if (!cachedPassword.empty())
            ::SecureZeroMemory(cachedPassword.data(), cachedPassword.size() * sizeof(wchar_t));
        cachedPassword.clear();
        hasCachedPassword = false;
    };
    for (int attempt = 0; attempt < 2 && !opened; ++attempt) {
        HZ_Backend* backend = order[attempt];
        if (!backend)
            continue;
        if (backend == &engine->zs)
            engine->zsOpenAttempts.fetch_add(1, std::memory_order_relaxed);
        else
            engine->officialOpenAttempts.fetch_add(1, std::memory_order_relaxed);
        CachedPasswordContext replayCtx{&cachedPassword};
        HZ_PasswordCallback attemptPwdCb = hasCachedPassword ? ReplayCachedPasswordCallback : pwdCb;
        void* attemptUserData = hasCachedPassword ? &replayCtx : userData;
        BackendOpenResult result;
        hr = OpenOnBackend(
            backend, absolute, archiveExtension, volumeSet, stream,
            prefix, prefixSize, attemptPwdCb, attemptUserData, &result);
        if (FAILED(hr)) {
            wipeCachedPassword();
            return hr;
        }
        if (result.lastHandlerHr != E_FAIL || lastHandlerHr == E_FAIL)
            lastHandlerHr = result.lastHandlerHr;
        if (result.sawAbort) {
            sawAbort = true;
            // Do not fall back to the second backend after a password prompt was cancelled
            // or rejected: 7z header encryption is standard AES, and re-prompting confuses users.
            if (!result.iface)
                break;
        }
        if (!result.iface)
            continue;
        if (attempt == 0 && !cabLocked && backend == &engine->official &&
            hz::routing::OfficialOpenShouldYieldToZs(result.iface.get(), result.formatName)) {
            if (result.hasCachedPassword) {
                wipeCachedPassword();
                cachedPassword = result.cachedPassword;
                hasCachedPassword = true;
            }
            result.iface->Close();
            result.iface.reset();
            continue;
        }
        opened = std::move(result.iface);
        openedFormatName = std::move(result.formatName);
        openedHeadersEncrypted = result.headersEncrypted;
        openedPePrefixedContainer = result.pePrefixedContainer;
        openedBackend = backend;
    }
    wipeCachedPassword();

    if (!opened) {
        if (sawAbort && !pwdCb) {
            return FailEngine(
                engine, E_ACCESSDENIED,
                L"Archive '%s' needs a password (or its format is not recognized)",
                absolute.c_str());
        }
        if (sawAbort) {
            return FailEngine(
                engine, E_ACCESSDENIED,
                L"Opening archive '%s' was cancelled or the password was rejected",
                absolute.c_str());
        }
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_BAD_FORMAT),
            L"File '%s' is not a supported archive (last handler: %s)",
            absolute.c_str(), FormatHResult(lastHandlerHr).c_str());
    }

    uint32_t itemCount = 0;
    hr = opened->GetNumberOfItems(&itemCount);
    if (FAILED(hr)) {
        opened->Close();
        return FailEngine(engine, hr, L"Could not count items in '%s'", absolute.c_str());
    }

    auto* result = new (std::nothrow) HZ_Archive();
    if (!result) {
        opened->Close();
        return E_OUTOFMEMORY;
    }
    EngineAddRef(engine);
    result->engine = engine;
    result->backend = openedBackend;
    result->iface = std::move(opened);
    result->stream = std::move(stream);
    result->archivePath = absolute;
    result->formatName = std::move(openedFormatName);
    result->itemCount = itemCount;
    result->headersEncrypted = openedHeadersEncrypted;
    result->pePrefixedContainer = openedPePrefixedContainer;
    *outArchive = result;
    return S_OK;
}

int32_t HZ_OpenArchive(
    HZ_Engine* engine, const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb, void* userData, HZ_Archive** outArchive)
{
    return HZ_OpenArchiveInternal(engine, archivePath, pwdCb, userData, outArchive, false);
}

int32_t HZ_GetItemCount(HZ_Archive* archive, uint32_t* outCount)
{
    if (!archive || !outCount)
        return E_INVALIDARG;
    *outCount = archive->itemCount;
    return S_OK;
}

int32_t HZ_GetItemInfo(HZ_Archive* archive, uint32_t index, HZ_EntryInfo* outInfo)
{
    if (!archive || !archive->iface || !outInfo)
        return E_INVALIDARG;
    std::memset(outInfo, 0, sizeof(*outInfo));
    if (index >= archive->itemCount) {
        return FailEngine(
            archive->engine, E_BOUNDS, L"Item index %u is out of range (count=%u)",
            index, archive->itemCount);
    }
    auto get = [&](PROPID propId, PROPVARIANT* value) -> HRESULT {
        hz::ClearProp(value);
        hz::InitProp(value);
        return archive->iface->GetProperty(index, propId, value);
    };

    hz::PropGuard path;
    HRESULT hr = get(kPidPath, &path.value);
    if (FAILED(hr))
        return FailEngine(archive->engine, hr, L"Could not read path of item %u", index);
    archive->borrowedPath.clear();
    if (path.value.vt == VT_BSTR || path.value.vt == VT_LPWSTR)
        PropVariantToString(path.value, &archive->borrowedPath);
    outInfo->index = index;
    outInfo->relPath = archive->borrowedPath.c_str();
    outInfo->relPathChars = static_cast<uint32_t>(archive->borrowedPath.size());

    hz::PropGuard prop;
    if (SUCCEEDED(get(kPidIsDir, &prop.value)) && prop.value.vt == VT_BOOL)
        outInfo->isDir = prop.value.boolVal != VARIANT_FALSE ? 1 : 0;

    if (archive->borrowedPath.empty() && !outInfo->isDir && archive->itemCount == 1)
        archive->borrowedPath = SynthesizeFallbackEntryName(archive);
    outInfo->relPath = archive->borrowedPath.c_str();
    outInfo->relPathChars = static_cast<uint32_t>(archive->borrowedPath.size());

    if (SUCCEEDED(get(kPidEncrypted, &prop.value)) && prop.value.vt == VT_BOOL)
        outInfo->isEncrypted = prop.value.boolVal != VARIANT_FALSE ? 1 : 0;
    if (SUCCEEDED(get(kPidSize, &prop.value)))
        PropVariantToUInt64(prop.value, &outInfo->size);
    if (SUCCEEDED(get(kPidPackSize, &prop.value)))
        PropVariantToUInt64(prop.value, &outInfo->packedSize);
    if (SUCCEEDED(get(kPidAttrib, &prop.value))) {
        uint64_t value = 0;
        if (PropVariantToUInt64(prop.value, &value))
            outInfo->attrib = static_cast<uint32_t>(value);
    }
    if (SUCCEEDED(get(kPidMTime, &prop.value)) && prop.value.vt == VT_FILETIME) {
        outInfo->mtimeUtcFileTime = static_cast<int64_t>(
            (static_cast<uint64_t>(prop.value.filetime.dwHighDateTime) << 32) |
            prop.value.filetime.dwLowDateTime);
    }
    if (SUCCEEDED(get(kPidCRC, &prop.value))) {
        uint64_t crc = 0;
        if (PropVariantToUInt64(prop.value, &crc)) {
            outInfo->crc32 = static_cast<uint32_t>(crc);
            outInfo->crcDefined = 1;
        }
    }
    return S_OK;
}

int32_t HZ_HasSingleTopLevelItem(HZ_Archive* archive, int32_t* outSingle)
{
    if (!archive || !outSingle)
        return E_INVALIDARG;
    *outSingle = ComputeSingleTopFolder(archive) ? 1 : 0;
    return S_OK;
}

uint32_t HZ_GetArchiveFormatName(HZ_Archive* archive, wchar_t* buf, uint32_t maxChars)
{
    if (!archive)
        return 0;
    if (buf && maxChars > 0) {
        const size_t copied = (archive->formatName.size() < maxChars - 1)
            ? archive->formatName.size()
            : static_cast<size_t>(maxChars - 1);
        if (copied)
            std::wmemcpy(buf, archive->formatName.data(), copied);
        buf[copied] = L'\0';
    }
    return static_cast<uint32_t>(archive->formatName.size());
}

uint32_t HZ_GetArchiveBackendName(HZ_Archive* archive, wchar_t* buf, uint32_t maxChars)
{
    const wchar_t* name = archive && archive->backend && archive->backend->isOfficial
        ? L"official" : L"zs";
    const size_t length = std::wcslen(name);
    if (buf && maxChars > 0) {
        const size_t copied = (length < maxChars - 1) ? length : static_cast<size_t>(maxChars - 1);
        std::wmemcpy(buf, name, copied);
        buf[copied] = L'\0';
    }
    return static_cast<uint32_t>(length);
}

uint64_t HZ_GetBackendAttemptCount(HZ_Engine* engine, int32_t official)
{
    if (!engine)
        return 0;
    return official
        ? engine->officialOpenAttempts.load(std::memory_order_relaxed)
        : engine->zsOpenAttempts.load(std::memory_order_relaxed);
}

int32_t HZ_GetArchiveHeadersEncrypted(HZ_Archive* archive, int32_t* outEncrypted)
{
    if (!archive || !outEncrypted)
        return E_INVALIDARG;
    *outEncrypted = archive->headersEncrypted ? 1 : 0;
    return S_OK;
}

void HZ_CloseArchive(HZ_Archive* archive)
{
    if (!archive)
        return;
    if (archive->iface) {
        archive->iface->Close();
        archive->iface.reset();
    }
    archive->stream.reset();
    HZ_Engine* engine = archive->engine;
    delete archive;
    EngineRelease(engine);
}

int32_t HZ_ExtractArchive(
    HZ_Archive* archive, const uint32_t* indices, uint32_t indexCount,
    const wchar_t* destDir, int32_t testOnly, int32_t stripSingleTopFolder,
    const HZ_Control* control, HZ_ProgressCallback progressCb,
    HZ_PasswordCallback pwdCb, HZ_OverwriteCallback overwriteCb, void* userData)
{
    return HZ_ExtractArchiveEx(
        archive, indices, indexCount, destDir, testOnly, stripSingleTopFolder,
        control, progressCb, pwdCb, overwriteCb, userData, nullptr, nullptr);
}

int32_t HZ_ExtractArchiveEx(
    HZ_Archive* archive, const uint32_t* indices, uint32_t indexCount,
    const wchar_t* destDir, int32_t testOnly, int32_t stripSingleTopFolder,
    const HZ_Control* control, HZ_ProgressCallback progressCb,
    HZ_PasswordCallback pwdCb, HZ_OverwriteCallback overwriteCb, void* userData,
    HZ_FileCommittedCallback fileCommittedCb, void* fileUserData)
{
    if (!archive || !archive->iface)
        return E_INVALIDARG;
    if (indices && indexCount == 0)
        return E_INVALIDARG;
    if (indexCount > 0 && !indices)
        return E_INVALIDARG;

    std::vector<uint32_t> selected;
    if (indices && indexCount > 0) {
        selected.assign(indices, indices + indexCount);
        for (uint32_t index : selected) {
            if (index >= archive->itemCount) {
                return FailEngine(
                    archive->engine, E_BOUNDS,
                    L"Extraction index %u is out of range (count=%u)",
                    index, archive->itemCount);
            }
        }
        std::sort(selected.begin(), selected.end());
        selected.erase(std::unique(selected.begin(), selected.end()), selected.end());
    }

    std::wstring destAbs;
    if (!testOnly) {
        if (!destDir || !destDir[0])
            return FailEngine(archive->engine, E_INVALIDARG, L"Destination directory is required");
        destAbs = GetFullPathString(destDir);
        if (destAbs.empty())
            return FailEngine(
                archive->engine, HRESULT_FROM_WIN32(::GetLastError()),
                L"Could not resolve destination '%s'", destDir);
    }

    const bool singleFolder = ComputeSingleTopFolder(archive);
    auto* callback = new (std::nothrow) ExtractCallback(
        archive, destAbs, testOnly != 0, stripSingleTopFolder != 0,
        singleFolder, control, progressCb, pwdCb, overwriteCb, userData,
        fileCommittedCb, fileUserData);
    if (!callback)
        return E_OUTOFMEMORY;
    hz::ComPtr<hz::IArchiveExtractCallback> holder(callback);
    if (!testOnly) {
        // Create/open the destination chain only through guarded directory handles.
        // This also rejects a destination root that is itself a junction/symlink
        // and prevents a missing root from being created through a swapped ancestor.
        HANDLE rootHandle = INVALID_HANDLE_VALUE;
        DWORD guardError = ERROR_SUCCESS;
        if (!callback->GuardDirectory(destAbs, true, &rootHandle, &guardError)) {
            return FailEngine(
                archive->engine, HRESULT_FROM_WIN32(guardError),
                L"Could not safely create destination directory '%s' (junction/symbolic link or access error)",
                destAbs.c_str());
        }
    }

    // Some stream handlers (7-Zip ZS zstd/brotli/lz4/lz5/lizard) leave the shared
    // input stream at EOF after Test() or a prior Extract(); rewind before each pass.
    if (archive->stream)
        archive->stream->Seek(0, 0 /* FILE_BEGIN */, nullptr);

    const uint32_t* passIndices = selected.empty() ? nullptr : selected.data();
    const UInt32 passCount = selected.empty() ? static_cast<UInt32>(-1) : static_cast<UInt32>(selected.size());
    const HRESULT extractHr = archive->iface->Extract(
        passIndices, passCount, testOnly ? 1 : 0, callback);

    // Directory timestamps/attributes are applied only now, after every child
    // item has been created, so they cannot be overwritten by later children.
    callback->ApplyPendingDirectoryMetadata();

    if (extractHr != S_OK) {
        if (extractHr == E_ABORT) {
            return FailEngine(archive->engine, extractHr, L"Archive operation was cancelled");
        }
        const HRESULT failure = FAILED(extractHr) ? extractHr : E_FAIL;
        return FailEngine(
            archive->engine, failure, L"%s failed (native status %s)",
            testOnly ? L"Testing archive" : L"Extracting archive",
            FormatHResult(extractHr).c_str());
    }
    if (callback->GetErrorCount() > 0) {
        std::wstring message = callback->GetFirstErrorText();
        if (!callback->GetFirstErrorPath().empty())
            message += L": " + callback->GetFirstErrorPath();
        return FailEngine(
            archive->engine, callback->GetFirstError(), L"%s",
            message.c_str());
    }
    return S_OK;
}

} // extern "C"
