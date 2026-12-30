#include "internal.h"
#include "engine_compress_internal.h"
#include "engine_archive_internal.h"

#include <algorithm>
#include <array>
#include <bcrypt.h>
#include <cwchar>
#include <cwctype>
#include <new>
#include <string>
#include <vector>

namespace {

std::atomic<uint64_t> g_tempSequence{0};

// Computes a short deterministic lock filename in the archive's own directory
// (".hz-lock-<24 hex>.tmp", 36 chars total). Using a fixed-length hash of the
// folded archive leaf name keeps the lock valid even when the archive leaf is
// at the 255-character NTFS component limit.
bool ComputeArchiveUpdateLockLeaf(const std::wstring& archiveAbs, std::wstring* outLeaf)
{
    if (!outLeaf)
        return false;
    outLeaf->clear();
    const size_t slash = archiveAbs.find_last_of(L"\\/");
    const std::wstring leaf = (slash == std::wstring::npos) ? archiveAbs : archiveAbs.substr(slash + 1);
    const std::wstring folded = hz::FoldUnicodeCase(leaf);
    const auto* bytes = reinterpret_cast<const unsigned char*>(folded.data());
    const ULONG byteLen = static_cast<ULONG>(folded.size() * sizeof(wchar_t));
    std::array<unsigned char, 32> digest{};
    bool hashed = false;
    BCRYPT_ALG_HANDLE alg = nullptr;
    BCRYPT_HASH_HANDLE hash = nullptr;
    DWORD objLen = 0, resLen = 0;
    if (BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, nullptr, 0) >= 0) {
        if (BCryptGetProperty(alg, BCRYPT_OBJECT_LENGTH, reinterpret_cast<PUCHAR>(&objLen), sizeof(objLen), &resLen, 0) >= 0) {
            std::vector<unsigned char> obj(objLen);
            if (BCryptCreateHash(alg, &hash, obj.data(), objLen, nullptr, 0, 0) >= 0) {
                if (BCryptHashData(hash, const_cast<PUCHAR>(bytes), byteLen, 0) >= 0 &&
                    BCryptFinishHash(hash, digest.data(), static_cast<ULONG>(digest.size()), 0) >= 0) {
                    hashed = true;
                }
                BCryptDestroyHash(hash);
            }
        }
        BCryptCloseAlgorithmProvider(alg, 0);
    }
    if (!hashed)
        return false;
    static constexpr wchar_t kHex[] = L"0123456789abcdef";
    std::wstring name = L".hz-lock-";
    name.reserve(9 + 24 + 4);
    for (size_t i = 0; i < 12; ++i) {
        name.push_back(kHex[digest[i] >> 4]);
        name.push_back(kHex[digest[i] & 0x0F]);
    }
    name += L".tmp";
    *outLeaf = std::move(name);
    return true;
}

bool ComputeArchiveUpdateLockPath(const std::wstring& archiveAbs, std::wstring* outPath)
{
    std::wstring leaf;
    if (!ComputeArchiveUpdateLockLeaf(archiveAbs, &leaf))
        return false;
    const size_t slash = archiveAbs.find_last_of(L"\\/");
    const std::wstring dir = (slash == std::wstring::npos) ? L"" : archiveAbs.substr(0, slash + 1);
    if (outPath)
        *outPath = dir + leaf;
    return true;
}

DWORD Win32FromHResult(HRESULT hr) noexcept
{
    return HRESULT_FACILITY(hr) == FACILITY_WIN32
        ? static_cast<DWORD>(HRESULT_CODE(hr))
        : static_cast<DWORD>(ERROR_GEN_FAILURE);
}

} // namespace

std::wstring MakeTempLeaf(const wchar_t* tag)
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

std::wstring JoinDirectoryLeaf(const std::wstring& directory, const std::wstring& leaf)
{
    if (directory.empty())
        return leaf;
    if (directory.back() == L'\\' || directory.back() == L'/')
        return directory + leaf;
    return directory + L'\\' + leaf;
}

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

std::wstring LowerAscii(std::wstring value)
{
    for (auto& c : value)
        c = static_cast<wchar_t>(std::towlower(c));
    return value;
}

std::wstring MakeTempPath(const std::wstring& finalPath)
{
    const size_t slash = finalPath.find_last_of(L"\\/");
    if (slash == std::wstring::npos)
        return MakeTempLeaf(L"hz-tmp");
    return finalPath.substr(0, slash + 1) + MakeTempLeaf(L"hz-tmp");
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

// Rejects any reparse point (junction/symlink) in an existing path's ancestor
// chain and verifies the target itself (when present) is not a reparse point.
// Called before creating, updating, publishing or removing archives/volumes to
// narrow local junction-swap TOCTOU exposure on the create/update path.
HRESULT ValidateNoReparseAlongPath(
    HZ_Engine* engine, const std::wstring& fullPath, bool checkLeaf)
{
    if (fullPath.empty())
        return E_INVALIDARG;
    std::wstring root;
    std::vector<std::wstring> parts;
    if (!SplitAbsolutePathComponents(fullPath, &root, &parts))
        return S_OK; // non-standard path format; let the OS call report any error
    const size_t limit = checkLeaf ? parts.size() : (parts.empty() ? 0 : parts.size() - 1);
    std::wstring current = root;
    for (size_t i = 0; i < limit; ++i) {
        if (!current.empty() && current.back() != L'\\')
            current.push_back(L'\\');
        current += parts[i];
        const DWORD attrs = ::GetFileAttributesW(ToExtendedPath(current).c_str());
        if (attrs == INVALID_FILE_ATTRIBUTES) {
            const DWORD err = ::GetLastError();
            if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND)
                break; // non-existent tail cannot be a reparse point yet
            return FailEngine(
                engine, HRESULT_FROM_WIN32(err),
                L"Could not inspect path '%s' for reparse points: %s",
                current.c_str(), FormatLastWin32Error(err).c_str());
        }
        if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE),
                L"Refusing to traverse or modify reparse point '%s'", current.c_str());
        }
    }
    return S_OK;
}

HRESULT PinnedParentDirectory::Pin(HZ_Engine* engine, const std::wstring& targetAbs)
{
    Release();
    std::wstring failedPath;
    DWORD error = 0;
    const HRESULT hr = PinAncestorDirectories(
        targetAbs, /*rejectReparsePoints=*/true, &handles_, &failedPath, &error);
    if (FAILED(hr)) {
        Release();
        return FailEngine(
            engine, hr,
            L"Output directory '%s' is not a safe regular directory: %s",
            failedPath.c_str(), FormatLastWin32Error(error).c_str());
    }
    parentPath_ = ParentDirectory(targetAbs);
    if (parentPath_.empty()) {
        Release();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
            L"Could not resolve the output directory of '%s'", targetAbs.c_str());
    }
    const HRESULT parentHr = OpenParentDirectoryForPath(targetAbs, &parentHandle_);
    if (FAILED(parentHr)) {
        const DWORD parentError = Win32FromHResult(parentHr);
        Release();
        return FailEngine(
            engine, parentHr,
            L"Output directory '%s' is not a safe regular directory: %s",
            parentPath_.c_str(), FormatLastWin32Error(parentError).c_str());
    }
    return S_OK;
}

void PinnedParentDirectory::Release() noexcept
{
    if (parentHandle_ != INVALID_HANDLE_VALUE) {
        ::CloseHandle(parentHandle_);
        parentHandle_ = INVALID_HANDLE_VALUE;
    }
    parentPath_.clear();
    for (HANDLE handle : handles_) {
        if (handle != INVALID_HANDLE_VALUE)
            ::CloseHandle(handle);
    }
    handles_.clear();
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
            archive->engine, HZ_E_CREDENTIAL_FAILURE,
            L"Archive '%s' has encrypted items; the correct password is required to modify it",
            archive->archivePath.c_str());
    }
    std::wstring passwordCopy = password;
    PasswordZeroGuard passwordCopyGuard(&passwordCopy);
    // Data-only verification: skips extraction path rules so an archive whose entry names
    // would be rejected at extraction time can still be mutated with the correct password.
    const HRESULT hr = HZ_ExtractArchiveVerifyData(
        archive, encryptedIndices.data(), static_cast<uint32_t>(encryptedIndices.size()),
        StaticPasswordCallback, &passwordCopy, control);
    if (SUCCEEDED(hr))
        return S_OK;
    if (hr == E_ABORT)
        return FailEngine(archive->engine, hr, L"Verifying the archive password was cancelled");
    // Note: for header-encrypted archives Open() already proved the header password,
    // so a failure here means at least one encrypted item does not decrypt with the
    // same password (legacy mixed-password package) or is corrupt. Both are reported
    // conservatively as HZ_E_CREDENTIAL_FAILURE and the archive is left untouched.
    return FailEngine(
        archive->engine, HZ_E_CREDENTIAL_FAILURE,
        L"Could not verify the supplied password against the existing encrypted items "
        L"in '%s' (status %s); the archive was not modified",
        archive->archivePath.c_str(), FormatHResult(hr).c_str());
}

HRESULT ArchiveUpdateLock::Acquire(HZ_Engine* engine, const std::wstring& archiveAbs)
{
    Release();
    if (archiveAbs.empty())
        return E_INVALIDARG;
    const HRESULT ancestorHr = ValidateNoReparseAlongPath(engine, archiveAbs, false);
    if (FAILED(ancestorHr))
        return ancestorHr;
    std::wstring lockLeaf;
    if (!ComputeArchiveUpdateLockLeaf(archiveAbs, &lockLeaf)) {
        return FailEngine(
            engine, E_FAIL,
            L"Could not compute archive update lock name for '%s' (SHA-256 provider failed)",
            archiveAbs.c_str());
    }
    const std::wstring lockPath = JoinDirectoryLeaf(ParentDirectory(archiveAbs), lockLeaf);
    HANDLE parentHandle = INVALID_HANDLE_VALUE;
    const HRESULT parentHr = OpenParentDirectoryForPath(archiveAbs, &parentHandle);
    if (FAILED(parentHr)) {
        const DWORD parentError = Win32FromHResult(parentHr);
        return FailEngine(
            engine, parentHr,
            L"Output directory '%s' is not a safe regular directory: %s",
            ParentDirectory(archiveAbs).c_str(), FormatLastWin32Error(parentError).c_str());
    }
    auto closeParent = [&]() {
        if (parentHandle != INVALID_HANDLE_VALUE) {
            ::CloseHandle(parentHandle);
            parentHandle = INVALID_HANDLE_VALUE;
        }
    };
    auto sharingFailure = [&]() -> HRESULT {
        closeParent();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION),
            L"Archive '%s' is being updated by another operation; retry when it has finished "
            L"(lock file '%s')",
            archiveAbs.c_str(), lockPath.c_str());
    };
    auto acceptHandle = [&](HANDLE handle) -> HRESULT {
        // OBJ_DONT_REPARSE / FILE_OPEN_REPARSE_POINT never follow a symlink or
        // junction at the lock name; refuse anything that is not a regular file
        // instead of treating it as a lock. Pre-existing files are opened without
        // DELETE_ON_CLOSE, so closing the handle leaves the pre-existing entry
        // untouched.
        FILE_ATTRIBUTE_TAG_INFO tag{};
        if (!::GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, sizeof(tag)) ||
            (tag.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0) {
            ::CloseHandle(handle);
            closeParent();
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE),
                L"Archive update lock path '%s' is not a regular file", lockPath.c_str());
        }
        handle_ = handle;
        parentHandle_ = parentHandle;
        parentHandle = INVALID_HANDLE_VALUE;
        return S_OK;
    };
    // First try FILE_CREATE with FILE_DELETE_ON_CLOSE so locks created by us are
    // automatically removed by the kernel on handle close or process kill. When
    // the name already exists, open it WITHOUT delete-on-close (a pre-existing
    // user file must survive) and serialize on the exclusive share mode. If the
    // holder deletes the lock between create and open, retry the create instead
    // of failing spuriously.
    for (int attempt = 0; attempt < 6; ++attempt) {
        HANDLE handle = INVALID_HANDLE_VALUE;
        NTSTATUS status = OpenLockFileRelative(parentHandle, lockLeaf, true, &handle);
        if (status >= 0)
            return acceptHandle(handle);
        const HRESULT createHr = HResultFromNtStatus(status);
        if (createHr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
            createHr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS)) {
            status = OpenLockFileRelative(parentHandle, lockLeaf, false, &handle);
            if (status >= 0)
                return acceptHandle(handle);
            const HRESULT openHr = HResultFromNtStatus(status);
            // A DELETE_ON_CLOSE holder that just released leaves the name briefly
            // delete-pending: create/open then reports FILE_NOT_FOUND or
            // ACCESS_DENIED. Retry the create instead of failing spuriously.
            if ((openHr == HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) ||
                 openHr == HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED)) && attempt < 5) {
                ::Sleep(10);
                continue;
            }
            if (openHr == HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION))
                return sharingFailure();
            closeParent();
            return FailEngine(
                engine, openHr,
                L"Could not open archive update lock '%s': %s",
                lockPath.c_str(), FormatHResult(openHr).c_str());
        }
        if (createHr == HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED) && attempt < 5) {
            ::Sleep(10); // delete-pending lock name; retry
            continue;
        }
        if (createHr == HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION))
            return sharingFailure();
        closeParent();
        return FailEngine(
            engine, createHr,
            L"Could not create archive update lock '%s': %s",
            lockPath.c_str(), FormatHResult(createHr).c_str());
    }
    return sharingFailure();
}

void ArchiveUpdateLock::Release() noexcept
{
    if (handle_ != INVALID_HANDLE_VALUE) {
        ::CloseHandle(handle_);
        handle_ = INVALID_HANDLE_VALUE;
    }
    if (parentHandle_ != INVALID_HANDLE_VALUE) {
        ::CloseHandle(parentHandle_);
        parentHandle_ = INVALID_HANDLE_VALUE;
    }
}
