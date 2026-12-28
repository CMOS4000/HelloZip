#include "internal.h"
#include "engine_compress_internal.h"
#include "engine_archive_internal.h"
#include "engine_routing.h"

#include <algorithm>
#include <cwchar>
#include <cwctype>
#include <new>
#include <set>
#include <string>
#include <vector>

namespace {

// Test-only fault injection (same master-switch convention as engine_extract.cpp):
// honoured only when HELLOZIP_ENGINE_TEST_HOOKS=1 is also set, so an unset variable
// changes nothing in production. Used to exercise the zero-byte rewrite guard below.
bool CompressTestHookEnabled(const wchar_t* name)
{
    wchar_t master[8]{};
    const DWORD masterLength = ::GetEnvironmentVariableW(
        L"HELLOZIP_ENGINE_TEST_HOOKS", master, _countof(master));
    if (masterLength != 1 || master[0] != L'1')
        return false;
    wchar_t value[8]{};
    const DWORD length = ::GetEnvironmentVariableW(name, value, _countof(value));
    return length == 1 && value[0] == L'1';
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

inline uint64_t FileTimeToU64(const FILETIME& ft) noexcept
{
    return (static_cast<uint64_t>(ft.dwHighDateTime) << 32) | ft.dwLowDateTime;
}

HRESULT AddUniqueItem(
    HZ_Engine* engine, std::vector<InputItem>& items,
    std::set<std::wstring>& seen, InputItem&& item)
{
    // Use the same separator/Unicode-case key as extraction and archive updates.
    // ASCII-only towlower() let pairs such as "Ä.txt"/"ä.txt" (from different
    // input roots or a case-sensitive directory) both enter a new archive; NTFS
    // then treats them as the same name, and an explicit-overwrite extraction
    // silently loses one entry. Every path-producing operation must share one key.
    const std::wstring key = ArchivePathKey(item.archivePath);
    if (!seen.insert(key).second) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_DUP_NAME),
            L"Two inputs would be stored under the same archive path '%s'",
            item.archivePath.c_str());
    }
    items.push_back(std::move(item));
    return S_OK;
}

// Lists one directory in FindNextFile order. Returns the copied entries in `out`; an absent
// directory (ERROR_FILE_NOT_FOUND) is an empty result, as in the previous recursive scan.
HRESULT ListDirectoryEntries(
    HZ_Engine* engine, const std::wstring& directoryAbs,
    std::vector<WIN32_FIND_DATAW>* out)
{
    out->clear();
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
            return S_OK;
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not enumerate directory '%s': %s", directoryAbs.c_str(),
            FormatLastWin32Error(error).c_str());
    }

    DWORD lastError = ERROR_NO_MORE_FILES;
    do {
        if (std::wcscmp(fd.cFileName, L".") == 0 ||
            std::wcscmp(fd.cFileName, L"..") == 0)
            continue;
        out->push_back(fd);
    } while (::FindNextFileW(find, &fd));
    lastError = ::GetLastError();
    ::FindClose(find);
    if (lastError != ERROR_NO_MORE_FILES) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(lastError),
            L"Directory enumeration failed for '%s': %s", directoryAbs.c_str(),
            FormatLastWin32Error(lastError).c_str());
    }
    return S_OK;
}

// Iterative pre-order scan of an input directory tree. A recursive scan overflowed the
// process stack on a very deep tree (thousands of nested directories); an explicit stack makes
// the depth of an input tree irrelevant to the engine's own stack usage.
HRESULT AppendDirectoryContents(
    HZ_Engine* engine, const std::wstring& directoryAbs,
    const std::wstring& archivePrefix, std::vector<InputItem>& items,
    std::set<std::wstring>& seen)
{
    struct PendingDirectory
    {
        std::wstring directoryAbs;
        std::wstring archivePrefix;
        std::vector<WIN32_FIND_DATAW> entries;
        size_t next = 0;
    };
    std::vector<PendingDirectory> pending;
    pending.push_back(PendingDirectory{directoryAbs, archivePrefix, {}, 0});
    {
        const HRESULT rootHr = ListDirectoryEntries(engine, directoryAbs, &pending.back().entries);
        if (FAILED(rootHr))
            return rootHr;
    }
    while (!pending.empty()) {
        PendingDirectory& frame = pending.back();
        if (frame.next >= frame.entries.size()) {
            pending.pop_back();
            continue;
        }
        const WIN32_FIND_DATAW fd = frame.entries[frame.next++];
        const bool isDir = (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        const bool isReparse = (fd.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        // Never follow or archive reparse-point entries (junctions, directory or file
        // symlinks, cloud placeholders): following a file symlink would silently pack
        // the link target's content and directory links would recurse outside the
        // selected tree. Fail closed instead of silently skipping: after a "successful"
        // compression the caller may delete the whole source directory, which would
        // destroy content that never entered the archive (H1-P0-1).
        if (isReparse) {
            const std::wstring itemPath = frame.directoryAbs + L"\\" + fd.cFileName;
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE),
                L"Input tree contains a reparse point (junction/symlink/cloud placeholder) that cannot be archived safely: '%s'",
                itemPath.c_str());
        }
        // Directory children share the input-root segment rules (DS-P2-05): names that
        // NTFS can hold through \\?\ but that extraction would reject (trailing dot/space,
        // control characters, reserved device names, ...) must fail closed here instead of
        // producing an archive that succeeds but cannot be restored by HelloZip.
        {
            const wchar_t* segmentReason = nullptr;
            if (!hz::ValidateArchivePathSegment(fd.cFileName, &segmentReason)) {
                const std::wstring itemPath = frame.directoryAbs + L"\\" + fd.cFileName;
                return FailEngine(
                    engine, HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                    L"Unsupported input item name in '%s' (%s)",
                    itemPath.c_str(), segmentReason ? segmentReason : L"invalid name");
            }
        }
        InputItem child;
        child.archivePath = frame.archivePrefix + L"/" + fd.cFileName;
        child.fullPath = frame.directoryAbs + L"\\" + fd.cFileName;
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
        const HRESULT addHr = AddUniqueItem(engine, items, seen, std::move(child));
        if (FAILED(addHr))
            return addHr;
        if (isDir) {
            PendingDirectory deeper;
            deeper.directoryAbs = frame.directoryAbs + L"\\" + fd.cFileName;
            deeper.archivePrefix = frame.archivePrefix + L"/" + fd.cFileName;
            const HRESULT childHr = ListDirectoryEntries(engine, deeper.directoryAbs, &deeper.entries);
            if (FAILED(childHr))
                return childHr;
            pending.push_back(std::move(deeper));
        }
    }
    return S_OK;
}

// One validated anchor per caller-supplied input root (SEC-05). The handle is opened at
// scan time from the exact root path the caller named (so junctions or mounted folders
// ABOVE the root - a profile junction, a mounted-folder ancestor, etc. - are honoured
// exactly as before) and the root object itself is verified to be a plain, non-reparse
// directory or regular file. Every descendant read is opened relative to this held handle
// and rejects reparse points at each component below the root.
struct ScanRootAnchor
{
    HANDLE rootHandle = INVALID_HANDLE_VALUE;
    std::wstring archivePath; // root's archive name; prefix of descendant archive paths
    bool isDirectory = false;

    ScanRootAnchor() = default;
    ScanRootAnchor(HANDLE handle, const std::wstring& path, bool directory)
        : rootHandle(handle), archivePath(path), isDirectory(directory) {}
    ~ScanRootAnchor()
    {
        if (rootHandle != INVALID_HANDLE_VALUE && rootHandle != nullptr)
            ::CloseHandle(rootHandle);
    }
    ScanRootAnchor(const ScanRootAnchor&) = delete;
    ScanRootAnchor& operator=(const ScanRootAnchor&) = delete;
    ScanRootAnchor(ScanRootAnchor&& other) noexcept
        : rootHandle(other.rootHandle), archivePath(std::move(other.archivePath)),
          isDirectory(other.isDirectory)
    {
        other.rootHandle = INVALID_HANDLE_VALUE;
    }
    ScanRootAnchor& operator=(ScanRootAnchor&& other) noexcept
    {
        if (this != &other) {
            if (rootHandle != INVALID_HANDLE_VALUE && rootHandle != nullptr)
                ::CloseHandle(rootHandle);
            rootHandle = other.rootHandle;
            archivePath = std::move(other.archivePath);
            isDirectory = other.isDirectory;
            other.rootHandle = INVALID_HANDLE_VALUE;
        }
        return *this;
    }
};

// Opens and holds the anchor for one input root. The root is opened with
// FILE_FLAG_OPEN_REPARSE_POINT: ancestors are resolved normally (legitimate junction or
// mounted-folder ancestors are fine), while the root object itself must be a plain
// directory (directory input) or a plain regular file (file input); a root that is itself
// a symlink/junction is rejected. The handle is held for the whole creation so the root
// cannot be renamed/replaced while its descendants are being read.
HRESULT OpenScanRootAnchor(
    const std::wstring& absolute, bool isDirectory, HANDLE* outHandle)
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    const DWORD access = isDirectory
        ? (FILE_LIST_DIRECTORY | FILE_TRAVERSE | FILE_READ_ATTRIBUTES | SYNCHRONIZE)
        : FILE_GENERIC_READ;
    const DWORD flags = FILE_FLAG_OPEN_REPARSE_POINT |
        (isDirectory ? FILE_FLAG_BACKUP_SEMANTICS : 0);
    HANDLE handle = ::CreateFileW(
        ToExtendedPath(absolute).c_str(), access,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, flags, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return HRESULT_FROM_WIN32(::GetLastError());
    FILE_ATTRIBUTE_TAG_INFO tag{};
    if (!::GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, sizeof(tag))) {
        const DWORD error = ::GetLastError();
        ::CloseHandle(handle);
        return HRESULT_FROM_WIN32(error);
    }
    if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
        ::CloseHandle(handle);
        return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
    }
    if (((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) != isDirectory) {
        ::CloseHandle(handle);
        return HRESULT_FROM_WIN32(ERROR_DIRECTORY);
    }
    *outHandle = handle;
    return S_OK;
}

// Finds the scan anchor that covers an item's archive path. Directory roots cover their
// own descendants (archivePath prefix + '/'); a file root covers exactly its own entry.
// The longest matching root wins when roots overlap.
const ScanRootAnchor* FindScanRootAnchor(
    const std::vector<ScanRootAnchor>* roots, const std::wstring& archivePath)
{
    if (!roots)
        return nullptr;
    const ScanRootAnchor* best = nullptr;
    for (const auto& root : *roots) {
        bool matches = false;
        if (root.isDirectory) {
            matches = archivePath.size() > root.archivePath.size() &&
                archivePath.compare(0, root.archivePath.size(), root.archivePath) == 0 &&
                archivePath[root.archivePath.size()] == L'/';
        } else {
            matches = archivePath == root.archivePath;
        }
        if (matches && (!best || root.archivePath.size() > best->archivePath.size()))
            best = &root;
    }
    return best;
}

// Validates an opened input file handle against what the scan recorded for it: a
// non-reparse, non-directory regular file whose logical size and last-write time are
// unchanged. The content is read from this handle; no path is resolved again.
HRESULT ValidateScannedInputHandle(
    HANDLE fileHandle, uint64_t expectedSize, uint64_t expectedMtime)
{
    FILE_ATTRIBUTE_TAG_INFO tag{};
    FILE_STANDARD_INFO standard{};
    FILE_BASIC_INFO basic{};
    if (!::GetFileInformationByHandleEx(fileHandle, FileAttributeTagInfo, &tag, sizeof(tag)) ||
        !::GetFileInformationByHandleEx(fileHandle, FileStandardInfo, &standard, sizeof(standard)) ||
        !::GetFileInformationByHandleEx(fileHandle, FileBasicInfo, &basic, sizeof(basic))) {
        return HRESULT_FROM_WIN32(::GetLastError());
    }
    if ((tag.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0 ||
        standard.Directory) {
        return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
    }
    if (static_cast<uint64_t>(standard.EndOfFile.QuadPart) != expectedSize ||
        static_cast<uint64_t>(basic.LastWriteTime.QuadPart) != expectedMtime) {
        return HRESULT_FROM_WIN32(ERROR_FILE_INVALID);
    }
    return S_OK;
}

HRESULT CollectInputItems(
    HZ_Engine* engine, const wchar_t* const* inputPaths, uint32_t inputCount,
    std::vector<InputItem>* outItems, std::vector<ScanRootAnchor>* outRoots)
{
    if (!engine || !inputPaths || inputCount == 0 || !outItems || !outRoots)
        return E_INVALIDARG;
    outItems->clear();
    outRoots->clear();
    std::set<std::wstring> seen;
    for (uint32_t i = 0; i < inputCount; ++i) {
        if (!inputPaths[i] || !inputPaths[i][0]) {
            return FailEngine(
                engine, E_INVALIDARG, L"Input path %u is empty", i);
        }
        const std::wstring requestedInput = inputPaths[i];
        // Extended (\\?\) input paths are already absolute and must be kept verbatim:
        // GetFullPathNameW strips a trailing space/dot and would silently resolve a
        // sibling file instead of the requested object (Bug S1).
        std::wstring absolute;
        if (requestedInput.rfind(L"\\\\?\\", 0) == 0)
            absolute = requestedInput;
        else
            absolute = GetFullPathString(requestedInput);
        if (absolute.empty()) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(::GetLastError()),
                L"Could not resolve input path '%s'", requestedInput.c_str());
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
        // Refuse archive-entry names that cannot be represented/extracted safely (for example
        // a trailing space or dot created through \\?\). Fail closed instead of archiving a
        // different file or writing an unextractable entry (Bug S1).
        const wchar_t* nameReason = nullptr;
        if (!hz::ValidateArchivePathSegment(name, &nameReason)) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Unsupported input root name in '%s' (%s)",
                absolute.c_str(), nameReason ? nameReason : L"invalid name");
        }
        if ((data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
            return FailEngine(
                engine, E_INVALIDARG,
                L"Input path is a reparse point (junction/symlink) and is not archived: '%s'",
                absolute.c_str());
        }
        const bool isDir = (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        // Capture the verified anchor for this root now, while the path refers to the
        // object the listing is about to enumerate. Ancestor junctions/mounted folders
        // above the named root are resolved by the OS as part of this open; the root
        // object itself must be plain (non-reparse). Held until creation finishes.
        HANDLE rootHandle = INVALID_HANDLE_VALUE;
        const HRESULT anchorHr = OpenScanRootAnchor(absolute, isDir, &rootHandle);
        if (FAILED(anchorHr)) {
            return FailEngine(
                engine, anchorHr,
                L"Could not safely open input root '%s' for reading: it is missing, is a "
                L"reparse point, or cannot be inspected (%s)",
                absolute.c_str(), FormatHResult(anchorHr).c_str());
        }
        outRoots->emplace_back(rootHandle, name, isDir);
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
        const HRESULT addHr = AddUniqueItem(engine, *outItems, seen, std::move(root));
        if (FAILED(addHr))
            return addHr;
        if (isDir && (data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0) {
            const HRESULT enumerateHr = AppendDirectoryContents(engine, absolute, name, *outItems, seen);
            if (FAILED(enumerateHr))
                return enumerateHr;
        }
    }
    return S_OK;
}

// Opens a scanned input file for archiving and wraps the already-open handle in an
// IInStream (SEC-05). The trust anchor is the root the caller selected, captured at scan
// time (ScanRootAnchor): an ancestor junction or mounted folder above that root is not
// re-validated and cannot break legitimate archives, while nothing below the root can be
// redirected by a reparse point:
//   * a regular-file root: the held, scan-validated handle is duplicated (the anchor stays
//     open for the whole creation) and the duplicate is reset to offset 0;
//   * a descendant of a directory root: intermediate components are opened relative to
//     the held root handle with OpenDirectoryRelative (plain directories only; a reparse
//     point is rejected at every level below the root) and the leaf is opened relative to
//     its validated parent with OBJ_DONT_REPARSE + FILE_OPEN_REPARSE_POINT +
//     FileAttributeTagInfo;
//   * the opened handle's size and last-write time must still equal what the scan
//     recorded (a same-size/timestamp replacement is not distinguished - the metadata is
//     unchanged - but every reparse-point substitution below the root is refused);
//   * 7-Zip receives a stream that owns the opened handle and reads only from it. No path
//     is resolved again for the content, so swapping a name after the open cannot redirect
//     the bytes that enter the archive.
HRESULT OpenScannedInputFile(
    const std::vector<ScanRootAnchor>& roots, const InputItem& item,
    hz::IInStream** outStream)
{
    if (!outStream)
        return E_POINTER;
    *outStream = nullptr;
    const ScanRootAnchor* root = FindScanRootAnchor(&roots, item.archivePath);
    if (!root || root->rootHandle == INVALID_HANDLE_VALUE)
        return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
    HANDLE fileHandle = INVALID_HANDLE_VALUE;
    HRESULT hr = S_OK;
    if (!root->isDirectory) {
        // A single-file input root. Its anchor handle is already the validated object;
        // duplicate it so the stream owns an independent handle, and reset the (shared)
        // file pointer before handing it to 7-Zip. Every read still targets the scan-time
        // object, not a later path resolution.
        if (!::DuplicateHandle(
                ::GetCurrentProcess(), root->rootHandle, ::GetCurrentProcess(),
                &fileHandle, 0, FALSE, DUPLICATE_SAME_ACCESS)) {
            return HRESULT_FROM_WIN32(::GetLastError());
        }
        LARGE_INTEGER zero{};
        if (!::SetFilePointerEx(fileHandle, zero, nullptr, FILE_BEGIN)) {
            const DWORD error = ::GetLastError();
            ::CloseHandle(fileHandle);
            return HRESULT_FROM_WIN32(error ? error : ERROR_SEEK);
        }
        hr = ValidateScannedInputHandle(fileHandle, item.size, item.mtime);
        if (FAILED(hr)) {
            ::CloseHandle(fileHandle);
            return hr;
        }
    } else {
        // A descendant of a directory root: the archive path below the root consists of
        // scan-produced names joined with '/'. Walk its directory components from the held
        // root handle; every component must be a plain directory (a junction or symlink
        // placed below the root after the scan is rejected here).
        const std::wstring& archivePath = item.archivePath;
        const std::wstring relative = archivePath.substr(root->archivePath.size() + 1);
        if (relative.empty())
            return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
        std::vector<std::wstring> parts;
        size_t start = 0;
        while (start <= relative.size()) {
            size_t slash = relative.find(L'/', start);
            if (slash == std::wstring::npos)
                slash = relative.size();
            if (slash == start)
                return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
            parts.emplace_back(relative.substr(start, slash - start));
            if (slash == relative.size())
                break;
            start = slash + 1;
        }
        if (parts.empty())
            return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
        const std::wstring& leaf = parts.back();
        if (leaf == L"." || leaf == L"..")
            return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
        HANDLE current = root->rootHandle; // borrowed: owned by ScanRootAnchor
        for (size_t i = 0; i + 1 < parts.size(); ++i) {
            HANDLE next = INVALID_HANDLE_VALUE;
            hr = OpenDirectoryRelative(current, parts[i], false, &next);
            if (current != root->rootHandle)
                ::CloseHandle(current);
            if (FAILED(hr))
                return hr;
            current = next;
        }
        hr = OpenRegularFileRelativeValidated(current, leaf, FILE_GENERIC_READ, &fileHandle);
        if (current != root->rootHandle)
            ::CloseHandle(current);
        if (FAILED(hr))
            return hr;
        hr = ValidateScannedInputHandle(fileHandle, item.size, item.mtime);
        if (FAILED(hr)) {
            ::CloseHandle(fileHandle);
            return hr;
        }
    }
    hr = CreateInFileStreamFromHandle(fileHandle, outStream);
    if (FAILED(hr))
        ::CloseHandle(fileHandle);
    return hr;
}

// Evaluates the boolean value of an "he" OptionSpec according to how ParseOptions stored
// it. raw=he=... spelling matters: "on/off/true/false" are stored as Bool, "0"/"1" as UInt
// and "no"/"yes"/other text as String. Treating every present "he" option (except Bool
// false) as an encryption request misclassified raw=he=0 and raw=he=no and rejected
// legitimate plain appends. Unknown/unparseable strings are conservatively treated as
// requesting encryption.
bool HeaderEncryptionOptionIsOn(const OptionSpec& option)
{
    switch (option.kind) {
    case OptKind::Bool:
        return option.boolValue;
    case OptKind::UInt:
        return option.uintValue != 0;
    case OptKind::String: {
        const std::wstring v = LowerAscii(Trim(option.stringValue));
        return !(v.empty() || v == L"0" || v == L"no" || v == L"off" || v == L"false");
    }
    }
    return true;
}

class UpdateCallback final : public hz::IArchiveUpdateCallback2,
                             public hz::ICryptoGetTextPassword,
                             public hz::ICryptoGetTextPassword2
{
public:
    UpdateCallback(
        HZ_Engine* engine, const std::vector<InputItem>* items,
        const HZ_Control* control, HZ_ProgressCallback progressCb,
        const wchar_t* password, bool passwordDefined, void* userData,
        const std::vector<ScanRootAnchor>* scanRoots)
        : engine_(engine), items_(items), control_(control), progressCb_(progressCb),
          userData_(userData), scanRoots_(scanRoots),
          password_(password ? password : L""), passwordDefined_(passwordDefined) {}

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
        HZ_COM_TRY { return SetTotalImpl(total); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT SetTotalImpl(UInt64 total)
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
        HZ_COM_TRY { return SetCompletedImpl(completeValue); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT SetCompletedImpl(const UInt64* completeValue)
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
        HZ_COM_TRY { return GetStreamImpl(index, inStream); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT GetStreamImpl(
        UInt32 index, hz::ISequentialInStream** inStream)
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
        if (!scanRoots_) {
            if (engine_) {
                FailEngine(
                    engine_, E_FAIL,
                    L"Internal error: no validated scan root is available for input file '%s'",
                    item.fullPath.c_str());
            }
            return E_FAIL;
        }
        hz::ComPtr<hz::IInStream> stream;
        const HRESULT hr = OpenScannedInputFile(*scanRoots_, item, stream.put());
        if (FAILED(hr)) {
            if (engine_) {
                FailEngine(
                    engine_, hr,
                    L"Could not safely read input file '%s': it is missing, changed after the scan, or a path component below its input root is a reparse point (%s)",
                    item.fullPath.c_str(), FormatHResult(hr).c_str());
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
    // Held scan anchors of the caller's input roots (owned by HZ_CreateOrUpdateArchive for
    // the duration of UpdateItems). Null only in update-only rewrites that copy existing
    // archive items and never open a source file.
    const std::vector<ScanRootAnchor>* scanRoots_ = nullptr;
    std::wstring password_;
    bool passwordDefined_ = false;
    uint64_t total_ = 0;
    uint64_t lastTick_ = 0;
    mutable std::mutex progressMutex_;
    std::wstring currentDisplay_;
    uint32_t errorCount_ = 0;
};

// Publishes an open staged file handle to the final leaf of outputAbs relative
// to the guarded parent directory handle it was created through. The target
// parent must match parentPath (the staged file's own parent); a mismatch is
// reported explicitly instead of publishing elsewhere. ReplaceIfExists is used
// only when the caller explicitly authorized replacing an existing target;
// otherwise the rename fails if a same-named file appeared. An authorized
// replace of a read-only target clears only READONLY on that leaf through a
// handle-relative, no-follow open and retries once (restoring the bit if the
// retry fails).
HRESULT PublishStagedArchiveFile(
    HZ_Engine* engine, HANDLE fileHandle, HANDLE parentHandle,
    const std::wstring& parentPath, const std::wstring& outputAbs, bool replace)
{
    const std::wstring finalParent = ParentDirectory(outputAbs);
    if (finalParent.empty() || parentPath.empty() ||
        !EqualsNoCase(finalParent, parentPath)) {
        return FailEngine(
            engine, E_INVALIDARG,
            L"Refusing to publish '%s': the staged file parent directory '%s' does not match "
            L"the target parent directory '%s'",
            outputAbs.c_str(), parentPath.c_str(), finalParent.c_str());
    }
    const std::wstring finalLeaf = LeafName(outputAbs);
    if (finalLeaf.empty() || finalLeaf == L"." || finalLeaf == L".." ||
        finalLeaf.find_first_of(L"\\/") != std::wstring::npos) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
            L"Output path '%s' does not name a file", outputAbs.c_str());
    }
    const HRESULT prepareHr = ClearDeleteOnClose(fileHandle);
    if (FAILED(prepareHr)) {
        return FailEngine(
            engine, prepareHr,
            L"Could not prepare staged archive '%s' for publishing: %s",
            outputAbs.c_str(), FormatHResult(prepareHr).c_str());
    }
    HRESULT hr = RenameOutFileStreamHandle(fileHandle, parentHandle, finalLeaf, replace);
    if (FAILED(hr) && replace && hr == HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED)) {
        bool cleared = false;
        const HRESULT clearHr = SetReadOnlyAttributeRelative(
            parentHandle, finalLeaf, false, &cleared);
        if (SUCCEEDED(clearHr) && cleared) {
            hr = RenameOutFileStreamHandle(fileHandle, parentHandle, finalLeaf, true);
            if (FAILED(hr)) {
                bool restored = false;
                SetReadOnlyAttributeRelative(parentHandle, finalLeaf, true, &restored);
            }
        }
    }
    return hr;
}

} // namespace

HRESULT RewriteExistingArchiveAtomic(
    HZ_Engine* engine, ArchiveHandleGuard& guard, const std::wstring& outputAbs,
    const std::vector<InputItem>& items,
    const std::wstring& password, bool passwordDefined,
    const std::vector<OptionSpec>& options, const HZ_Control* control,
    HZ_ProgressCallback progressCb, void* userData, const wchar_t* verb)
{
    // Serialize updates/deletes/renames by holding the parent directory handle
    // across the rewrite/publish step so it cannot be swapped to a junction.
    PinnedParentDirectory pinnedParent;
    HRESULT hr = pinnedParent.Pin(engine, outputAbs);
    if (FAILED(hr))
        return hr;
    const HRESULT reparseHr = ValidateNoReparseAlongPath(engine, outputAbs, true);
    if (FAILED(reparseHr))
        return reparseHr;
    hz::IOutArchive* rawOut = nullptr;
    hr = guard.archive->iface->QueryInterface(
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

    const HANDLE parentHandle = pinnedParent.ParentHandle();
    const std::wstring& parentPath = pinnedParent.ParentPath();
    if (parentHandle == INVALID_HANDLE_VALUE || parentPath.empty()) {
        return FailEngine(
            engine, E_HANDLE, L"Output directory for '%s' is not available", outputAbs.c_str());
    }
    const std::wstring tempLeaf = MakeTempLeaf(L"hz-tmp");
    const std::wstring writeAbs = JoinDirectoryLeaf(parentPath, tempLeaf);

    hz::ComPtr<hz::IOutStream> outStream;
    HANDLE fileHandle = INVALID_HANDLE_VALUE;
    hr = CreateOutFileStreamRelative(
        parentHandle, tempLeaf, false, outStream.put(), &fileHandle, /*deleteOnClose=*/true);
    if (FAILED(hr))
        return FailEngine(engine, hr, L"Could not create temp archive '%s'", writeAbs.c_str());

    auto* callback = new (std::nothrow) UpdateCallback(
        engine, &items, control, progressCb, password.c_str(), passwordDefined, userData,
        nullptr);
    if (!callback) {
        DeleteFileByHandle(fileHandle);
        outStream.reset();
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
    outArchive.reset();
    HZ_CloseArchive(guard.archive);
    guard.archive = nullptr;
    if (FAILED(hr)) {
        DeleteFileByHandle(fileHandle);
        outStream.reset();
        return FailEngine(engine, hr, L"%s items in '%s' failed", verb, outputAbs.c_str());
    }
    if (CompressTestHookEnabled(L"HELLOZIP_ENGINE_TEST_ZERO_BYTE_REWRITE_OUTPUT")) {
        // Test-only: simulate a handler that reported success without writing any bytes.
        FILE_END_OF_FILE_INFO truncate{};
        truncate.EndOfFile.QuadPart = 0;
        ::SetFileInformationByHandle(fileHandle, FileEndOfFileInfo, &truncate, sizeof(truncate));
    }
    {
        // Same staged-output sanity check as the creation path (DS-P2-06): a handler that
        // reported success must have produced a regular, non-empty staged file before the
        // original archive is replaced. Legitimate empty archive containers are still
        // non-zero (the ZIP end-of-central-directory record is 22 bytes and a 7z signature
        // header is 32 bytes), so only a zero-byte or otherwise unusable staged output is
        // rejected here and the original archive is preserved.
        FILE_STANDARD_INFO staged{};
        const BOOL infoOk = ::GetFileInformationByHandleEx(
            fileHandle, FileStandardInfo, &staged, sizeof(staged));
        if (!infoOk || staged.Directory || staged.EndOfFile.QuadPart <= 0) {
            const DWORD error = infoOk ? ERROR_SUCCESS : ::GetLastError();
            DeleteFileByHandle(fileHandle);
            outStream.reset();
            return FailEngine(
                engine, error ? HRESULT_FROM_WIN32(error) : E_FAIL,
                L"%s items in '%s' produced no usable output",
                verb, outputAbs.c_str());
        }
    }
    const HRESULT publishHr = PublishStagedArchiveFile(
        engine, fileHandle, parentHandle, parentPath, outputAbs, /*replace=*/true);
    if (FAILED(publishHr)) {
        DeleteFileByHandle(fileHandle);
        outStream.reset();
        if (publishHr == E_INVALIDARG)
            return publishHr; // parent mismatch already reported
        return FailEngine(
            engine, publishHr,
            L"Could not replace archive '%s': %s",
            outputAbs.c_str(), FormatHResult(publishHr).c_str());
    }
    outStream.reset();
    return S_OK;
}

extern "C" {

int32_t HZ_CreateOrUpdateArchive(
    HZ_Engine* engine, const wchar_t* const* inputPaths, uint32_t inputCount,
    const wchar_t* outputArchivePath, const wchar_t* formatName,
    const wchar_t* optionsKv, const wchar_t* password, int32_t encryptHeaders,
    const HZ_Control* control, HZ_ProgressCallback progressCb, void* userData)
HZ_EXPORT_TRY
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

    const std::wstring formatLower = LowerAscii(Trim(formatName));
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
    // Normalise raw=he=... spellings to the boolean value they mean before any check or
    // forwarding to the handler: ParseOptions stores "0"/"1" as UInt and "no"/"yes" as
    // String, but 7-Zip's handler expects a boolean for "he" (raw=he=0/no made the handler
    // reject the whole option set as invalid even though they do not request encryption).
    for (auto& option : options) {
        if (option.name == L"he") {
            const bool he = HeaderEncryptionOptionIsOn(option);
            option.kind = OptKind::Bool;
            option.boolValue = he;
            option.uintValue = 0;
            option.stringValue.clear();
        }
    }
    if (volumeSize > 0 && (appendOutput || overwriteOutput)) {
        return FailEngine(
            engine, E_NOTIMPL, L"volume= cannot be combined with append=1 or overwrite=1");
    }

    std::vector<InputItem> items;
    // Validated scan anchors for the caller's input roots. They are opened while scanning
    // (honouring ancestor junctions/mounted folders above each named root, rejecting a
    // reparse root itself) and stay held until UpdateItems has finished reading every
    // source file; descendants are always opened relative to these handles.
    std::vector<ScanRootAnchor> scanRoots;
    hr = CollectInputItems(engine, inputPaths, inputCount, &items, &scanRoots);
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
    if ((appendOutput || overwriteOutput) && HasVolumeSetSuffix(outputAbs)) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Multi-volume archives cannot be appended or overwritten; recreate the archive as a single file instead");
    }
    if (appendOutput && hz::routing::IsZsOnlyStreamFormat(formatLower)) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Single-stream format '%s' cannot be appended", formatName);
    }
    if (!overwriteOutput && !appendOutput && volumeSize == 0 &&
        ::GetFileAttributesW(ToExtendedPath(outputAbs).c_str()) != INVALID_FILE_ATTRIBUTES) {
        // Fast-fail for the common case. The authoritative "never overwrite a
        // concurrently created target" guarantee is the non-replacing
        // handle-relative publish below.
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
            L"Could not create output archive '%s' (it must not already exist)",
            outputAbs.c_str());
    }
    const HRESULT reparseHr = ValidateNoReparseAlongPath(engine, outputAbs, true);
    if (FAILED(reparseHr))
        return reparseHr;
    const size_t slash = outputAbs.find_last_of(L'\\');
    if (slash != std::wstring::npos && slash >= 3) {
        const std::wstring parent = outputAbs.substr(0, slash);
        if (!EnsureDirectoryRecursive(parent)) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND),
                L"Could not create output directory '%s'", parent.c_str());
        }
    }
    PinnedParentDirectory pinnedParent;
    hr = pinnedParent.Pin(engine, outputAbs);
    if (FAILED(hr))
        return hr;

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
    std::wstring passwordText = password ? password : L"";
    PasswordZeroGuard passwordTextGuard(&passwordText);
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
            } else if (!info.isDir && info.size > 0) {
                // Any non-empty, non-directory item that is not marked encrypted counts as
                // plaintext data, regardless of headersEncrypted. Legacy mixed packages (for
                // example a plain-to-encrypted append made by 1.2.0, or an externally built 7z
                // with an encrypted header and a plaintext stream) would otherwise slip through
                // the H2 append guard: 7-Zip copies such items verbatim. Zero-byte items carry
                // no data stream, so they cannot leak plaintext and must not block encryption.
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
                    return o.name == L"he" && HeaderEncryptionOptionIsOn(o);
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
                engine, HZ_E_CREDENTIAL_FAILURE,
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
    // writes to a unique sibling temporary file first, created relative to the
    // guarded parent directory handle. The final name only appears after the
    // handler finished successfully, by a handle-relative rename, so a
    // terminated worker/crash can never leave a half-written archive under the
    // final name and a parent swapped for a junction fails instead of
    // redirecting the publish.
    const HANDLE parentHandle = pinnedParent.ParentHandle();
    const std::wstring& parentPath = pinnedParent.ParentPath();
    if (parentHandle == INVALID_HANDLE_VALUE || parentPath.empty()) {
        return FailEngine(
            engine, E_HANDLE, L"Output directory for '%s' is not available", outputAbs.c_str());
    }
    const std::wstring tempLeaf = MakeTempLeaf(L"hz-tmp");
    const std::wstring writeAbs = JoinDirectoryLeaf(parentPath, tempLeaf);

    hz::ComPtr<hz::IOutStream> outStream;
    HANDLE fileHandle = INVALID_HANDLE_VALUE;
    hr = CreateOutFileStreamRelative(
        parentHandle, tempLeaf, false, outStream.put(), &fileHandle, /*deleteOnClose=*/true);
    if (FAILED(hr)) {
        return FailEngine(
            engine, hr,
            L"Could not create output archive '%s' (it must not already exist)",
            writeAbs.c_str());
    }

    auto* callback = new (std::nothrow) UpdateCallback(
        engine, &items, control, progressCb, password,
        passwordDefined, userData, &scanRoots);
    if (!callback) {
        DeleteFileByHandle(fileHandle);
        outStream.reset();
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
    outArchive.reset();
    if (oldArchive.archive) {
        HZ_CloseArchive(oldArchive.archive);
        oldArchive.archive = nullptr;
    }
    if (FAILED(hr)) {
        DeleteFileByHandle(fileHandle);
        outStream.reset();
        return FailEngine(
            engine, hr, L"Creating '%s' as a %s archive failed",
            outputAbs.c_str(), formatName);
    }
    {
        // The handler reported success; make sure a non-empty regular file was
        // actually produced (checked through the open handle) before it becomes
        // visible under the final name.
        FILE_STANDARD_INFO staged{};
        const BOOL infoOk = ::GetFileInformationByHandleEx(
            fileHandle, FileStandardInfo, &staged, sizeof(staged));
        if (!infoOk || staged.Directory || staged.EndOfFile.QuadPart <= 0) {
            const DWORD error = infoOk ? ERROR_SUCCESS : ::GetLastError();
            DeleteFileByHandle(fileHandle);
            outStream.reset();
            return FailEngine(
                engine, error ? HRESULT_FROM_WIN32(error) : E_FAIL,
                L"Creating '%s' as a %s archive produced no usable output",
                outputAbs.c_str(), formatName);
        }
    }
    if (volumeSize > 0) {
        hr = SplitArchiveIntoVolumes(
            engine, fileHandle, parentHandle, parentPath, outputAbs, volumeSize, control);
        if (FAILED(hr)) {
            DeleteFileByHandle(fileHandle);
            outStream.reset();
            return hr;
        }
        DeleteFileByHandle(fileHandle);
        outStream.reset();
        return S_OK;
    }
    // Only a target that existed when the update lock was taken is replaced.
    // overwrite=1 on a missing target behaves like a plain new archive
    // (non-replacing publish); append requires an existing archive and failed
    // earlier if it was missing.
    const bool replaceExisting = replacingExisting;
    const HRESULT publishHr = PublishStagedArchiveFile(
        engine, fileHandle, parentHandle, parentPath, outputAbs, replaceExisting);
    if (FAILED(publishHr)) {
        DeleteFileByHandle(fileHandle);
        outStream.reset();
        if (publishHr == E_INVALIDARG)
            return publishHr; // parent mismatch already reported
        if (!replaceExisting &&
            (publishHr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
             publishHr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS))) {
            // A file appeared at the destination after the fast-fail check. It
            // belongs to someone else and must not be replaced by this create.
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
                L"Could not create output archive '%s' (it must not already exist); "
                L"the destination appeared while the archive was being written",
                outputAbs.c_str());
        }
        return FailEngine(
            engine, publishHr,
            replaceExisting
                ? L"Could not replace existing archive '%s': %s"
                : L"Could not publish archive '%s': %s",
            outputAbs.c_str(), FormatHResult(publishHr).c_str());
    }
    outStream.reset();
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

} // extern "C"
