#include "internal.h"
#include "engine_archive_internal.h"

#include <algorithm>
#include <cwchar>
#include <list>
#include <new>
#include <unordered_map>
#include <unordered_set>
#include <winioctl.h>

namespace {

constexpr uint32_t kAskExtract = 0;
constexpr uint32_t kAskTest = 1;
constexpr int32_t kOpOK = 0;

// Resolve a final NTFS path through an open handle. This expands every 8.3 short-name
// component (file or parent directory) to the on-disk long spelling, unlike lexical
// case folding. Used only to detect when two entries of one extraction resolve to the
// same object through an alias; failure merely disables this extra guard.
bool GetHandleFinalPathKey(HANDLE handle, std::wstring* outKey)
{
    if (!outKey)
        return false;
    outKey->clear();
    if (!handle || handle == INVALID_HANDLE_VALUE)
        return false;
    std::vector<wchar_t> buffer(512);
    for (;;) {
        const DWORD length = ::GetFinalPathNameByHandleW(
            handle, buffer.data(), static_cast<DWORD>(buffer.size()), 0);
        if (length == 0 || length > 32767)
            return false;
        if (length < buffer.size()) {
            *outKey = hz::FoldUnicodeCase(std::wstring(buffer.data(), length));
            return true;
        }
        buffer.resize(static_cast<size_t>(length) + 1);
    }
}

bool TryGetExistingPathKey(const std::wstring& path, std::wstring* outKey)
{
    outKey->clear();
    HANDLE handle = ::CreateFileW(
        ToExtendedPath(path).c_str(), FILE_READ_ATTRIBUTES,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING,
        FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return false;
    const bool ok = GetHandleFinalPathKey(handle, outKey);
    ::CloseHandle(handle);
    return ok;
}

// Key identifying the object named `leaf` below an already-open directory handle: the
// directory's resolved final path plus the folded leaf name. This is the same shape
// used by committedPathOwners_ and by the trust record of symlinks created by this
// extraction, so a link can be recognised again through any spelling of its parent
// chain that resolves to the same directory object.
bool MakeParentLeafKey(HANDLE parentHandle, const std::wstring& leaf, std::wstring* outKey)
{
    std::wstring parentKey;
    if (!GetHandleFinalPathKey(parentHandle, &parentKey))
        return false;
    std::wstring key = std::move(parentKey);
    key.push_back(L'\\');
    key += hz::FoldUnicodeCase(leaf);
    *outKey = std::move(key);
    return true;
}

// Stable identity of a directory object (volume serial + NTFS file index). The guarded
// directory cache stores each entry's own identity and the identity of the parent handle
// it was opened from, so a cache hit is only valid while it still hangs off the same
// parent object; an evicted-and-recreated ancestor can never redirect a stale child handle.
struct FileIdentity
{
    uint32_t volume = 0;
    uint64_t index = 0;
    bool operator==(const FileIdentity& other) const noexcept
    {
        return volume == other.volume && index == other.index;
    }
};

// Test-only: when set (per extraction, see HZ_ExtractArchiveEx) every handle's file index is
// treated as 0 before the identity is derived, simulating a FAT/exFAT volume that reports a
// nonzero volume serial but no stable file index. GetHandleIdentity then takes the normal
// "no stable ID -> per-handle synthetic identity" branch.
bool g_forceSyntheticFileIdentityForTest = false;

// Synthetic identities for handles of filesystems without a stable file index. Each call
// gets a fresh monotonically increasing token rather than the numeric handle value: an OS
// handle value is recycled as soon as a handle is closed, and the guarded-directory cache
// compares a child's stored parent identity with the current parent identity. Reusing the
// handle value would let a closed-and-reopened (or different) parent alias the stored
// identity and make a stale child cache entry look valid. Tokens are never reused.
std::atomic<uint64_t> g_nextSyntheticFileIdentity{1};

bool GetHandleIdentity(HANDLE handle, FileIdentity* out)
{
    BY_HANDLE_FILE_INFORMATION info{};
    if (!::GetFileInformationByHandle(handle, &info))
        return false;
    out->volume = info.dwVolumeSerialNumber;
    out->index = (static_cast<uint64_t>(info.nFileIndexHigh) << 32) | info.nFileIndexLow;
    if (g_forceSyntheticFileIdentityForTest)
        out->index = 0;
    // A zero file index is not a usable identity even when the volume serial is nonzero:
    // FAT/exFAT commonly report a real serial with nFileIndex 0, which previously produced
    // the same identity (volume, 0) for every object on the volume and defeated both the
    // guarded-directory parent check and the owned-file identity set. Some volumes report
    // both fields zero; either way fall back to a per-handle synthetic identity. Cache hits
    // then require the exact same cached parent entry (its stored token), which is still
    // protected against rename by its open handle. On such volumes owned-file identity
    // checks fail closed (FAT/exFAT do not support hard links anyway).
    if (out->index == 0) {
        out->volume = 0xFFFFFFFFu;
        out->index = g_nextSyntheticFileIdentity.fetch_add(1, std::memory_order_relaxed);
    }
    return true;
}

struct FileIdentityHash
{
    size_t operator()(const FileIdentity& id) const noexcept
    {
        const uint64_t mixed = id.index ^ (static_cast<uint64_t>(id.volume) * 0x9E3779B97F4A7C15ull);
        return static_cast<size_t>(mixed ^ (mixed >> 32));
    }
};

// Owns one OS handle for the duration of a scope. Used for the old-object handle of
// an overwrite: from the moment a disk-budget credit is granted until the replacing
// rename has happened, that handle is the only proof that the credited blocks were
// actually freed.
struct ScopedHandle
{
    HANDLE handle = INVALID_HANDLE_VALUE;
    ScopedHandle() = default;
    ScopedHandle(const ScopedHandle&) = delete;
    ScopedHandle& operator=(const ScopedHandle&) = delete;
    ~ScopedHandle()
    {
        if (handle != INVALID_HANDLE_VALUE && handle != nullptr)
            ::CloseHandle(handle);
    }
    HANDLE Release() noexcept
    {
        const HANDLE released = handle;
        handle = INVALID_HANDLE_VALUE;
        return released;
    }
};

// Owns the handle of an unpublished temporary leaf (extraction temp file or link).
// Unless MarkPublished() was called after the successful promoting rename, the
// destructor marks the leaf for deletion through its handle and closes it, so every
// early return and exception unwinding removes the random temporary name (ENG-05).
struct ScopedTempHandle
{
    HANDLE handle = INVALID_HANDLE_VALUE;
    bool pendingDelete = true;
    ScopedTempHandle() = default;
    ScopedTempHandle(const ScopedTempHandle&) = delete;
    ScopedTempHandle& operator=(const ScopedTempHandle&) = delete;
    ~ScopedTempHandle()
    {
        if (handle != INVALID_HANDLE_VALUE && handle != nullptr) {
            if (pendingDelete)
                DeleteFileByHandle(handle);
            ::CloseHandle(handle);
        }
    }
    void MarkPublished() noexcept { pendingDelete = false; }
};

// True when `path` (an absolute path returned by GetFullPathString) is lexically below
// the extraction root `destBase` (the normalised destination base: no trailing
// separator except a drive root, which was reduced to "C:"). Used as defence in depth
// after the link-target canonicaliser has already confined the target.
bool IsWithinExtractionRoot(const std::wstring& path, const std::wstring& destBase)
{
    if (destBase.empty())
        return false;
    std::wstring prefix = destBase;
    if (prefix.back() != L'\\')
        prefix.push_back(L'\\');
    if (path.size() <= prefix.size())
        return false;
    return EqualsNoCase(path.substr(0, prefix.size()), prefix);
}

// Actual filesystem object a symbolic-link target resolved to. A regular-file target is
// pinned by a handle opened WITHOUT FILE_SHARE_DELETE, so its name cannot be renamed,
// deleted or replaced while the link is being created. A directory target is pinned by
// its guarded directory handle in the callback cache (share READ|WRITE, no DELETE).
bool HopIsRecordedRelativeSymlink(HANDLE hopHandle, const std::wstring& expectedRelativeTarget);

struct SymlinkTargetPin
{
    bool isDirectory = false;
    HANDLE dirHandle = INVALID_HANDLE_VALUE;  // borrowed from the guarded cache
    HANDLE fileHandle = INVALID_HANDLE_VALUE; // owned
    // No-follow handles to the trusted chain hops that were re-verified while resolving
    // the target. Kept open (share READ|WRITE, no DELETE) until the new link is published
    // so those names cannot be swapped for another reparse object in between.
    struct HopPin
    {
        HANDLE handle = INVALID_HANDLE_VALUE;
        std::wstring relativeTarget;
    };
    std::vector<HopPin> hopHandles;
    SymlinkTargetPin() = default;
    SymlinkTargetPin(const SymlinkTargetPin&) = delete;
    SymlinkTargetPin& operator=(const SymlinkTargetPin&) = delete;
    ~SymlinkTargetPin() { Reset(); }
    void Reset() noexcept
    {
        if (fileHandle != INVALID_HANDLE_VALUE && fileHandle != nullptr)
            ::CloseHandle(fileHandle);
        for (const auto& hop : hopHandles) {
            if (hop.handle != INVALID_HANDLE_VALUE && hop.handle != nullptr)
                ::CloseHandle(hop.handle);
        }
        hopHandles.clear();
        fileHandle = INVALID_HANDLE_VALUE;
        dirHandle = INVALID_HANDLE_VALUE;
        isDirectory = false;
    }
    // Re-checks through the pinned handle that the target is still a plain object of
    // the expected kind. Share modes block rename/replacement but not an in-place
    // FSCTL_SET_REPARSE_POINT conversion of an already-open object, so this is called
    // again immediately before the symbolic link is published.
    bool StillPlain() const noexcept
    {
        const HANDLE handle = isDirectory ? dirHandle : fileHandle;
        if (handle == INVALID_HANDLE_VALUE || handle == nullptr)
            return false;
        FILE_ATTRIBUTE_TAG_INFO tag{};
        if (!::GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, sizeof(tag)))
            return false;
        if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            return false;
        return ((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) == isDirectory;
    }
    // Re-checks every pinned trusted hop immediately before the new link is published:
    // its actual reparse data must still be the relative target verified while walking the
    // chain. Share modes block rename/replacement of the pinned names; this re-read also
    // catches an in-place FSCTL_SET_REPARSE_POINT modification of a hop's own data.
    bool HopsUnchanged() const noexcept
    {
        for (const auto& hop : hopHandles) {
            if (!HopIsRecordedRelativeSymlink(hop.handle, hop.relativeTarget))
                return false;
        }
        return true;
    }
};

// Bytes the volume can actually reclaim when an exclusive plain regular file is replaced
// (SEC-01). FileStandardInfo::AllocationSize is the space really allocated for the stream
// and EndOfFile the logical size. NTFS sparse files (only some clusters allocated) and
// compressed files can have an allocation far below their logical size; crediting
// EndOfFile would let an archive keep extracting past the cumulative budget by overwriting
// such pre-existing files with large logical sizes. Credit the smaller of the two - zero
// when either is zero (a fully sparse file with no allocated data gets no credit at all).
// The file must still be a plain non-reparse regular file with exactly one hard link.
uint64_t ReclaimableReplacementBytes(const FILE_STANDARD_INFO& standard) noexcept
{
    if (standard.Directory || standard.NumberOfLinks != 1)
        return 0;
    const LONGLONG endOfFile = standard.EndOfFile.QuadPart;
    const LONGLONG allocationSize = standard.AllocationSize.QuadPart;
    if (endOfFile <= 0 || allocationSize <= 0)
        return 0;
    return static_cast<uint64_t>(allocationSize < endOfFile ? allocationSize : endOfFile);
}

// Re-reads the actual reparse object behind a trusted chain hop through an already-open
// handle that was obtained without following it (OpenLeafObjectRelative). Returns true
// only when the object is still a symbolic link whose reparse data is the relative target
// recorded when this extraction validated and published it. This prevents a local process
// that swapped the hop for a different link (for example to outside the extraction root)
// or for a junction from being followed through the stale trust record; the caller falls
// back to the plain-object checks, which reject any reparse point, when it returns false.
bool HopIsRecordedRelativeSymlink(HANDLE hopHandle, const std::wstring& expectedRelativeTarget)
{
    FILE_ATTRIBUTE_TAG_INFO tag{};
    if (!::GetFileInformationByHandleEx(hopHandle, FileAttributeTagInfo, &tag, sizeof(tag)))
        return false;
    if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0 ||
        tag.ReparseTag != IO_REPARSE_TAG_SYMLINK)
        return false;
    // REPARSE_DATA_BUFFER layout for IO_REPARSE_TAG_SYMLINK: 8-byte header (tag, data
    // length, reserved), then offsets/lengths/flags and the UTF-16 path buffer. Both names
    // were written from the same normalised relative target by CreateSymbolicLinkHandleRelative.
    struct SymlinkDataHeader
    {
        ULONG ReparseTag;
        USHORT ReparseDataLength;
        USHORT Reserved;
        USHORT SubstituteNameOffset;
        USHORT SubstituteNameLength;
        USHORT PrintNameOffset;
        USHORT PrintNameLength;
        ULONG Flags;
        WCHAR PathBuffer[1];
    };
    static_assert(offsetof(SymlinkDataHeader, PathBuffer) == 20, "SYMLINK reparse header layout");
    // FSCTL_GET_REPARSE_POINT may return up to 16 KiB. Heap storage avoids putting a
    // large buffer on the extraction callback's stack (MSVC C6262).
    std::vector<unsigned char> buffer(16 * 1024, 0);
    DWORD returned = 0;
    if (!::DeviceIoControl(
            hopHandle, FSCTL_GET_REPARSE_POINT, nullptr, 0,
            buffer.data(), static_cast<DWORD>(buffer.size()), &returned, nullptr))
        return false;
    constexpr size_t kPathBase = offsetof(SymlinkDataHeader, PathBuffer);
    constexpr ULONG kSymlinkFlagRelative = 1; // SYMLINK_FLAG_RELATIVE (winnt.h)
    if (returned < kPathBase)
        return false;
    const auto* header = reinterpret_cast<const SymlinkDataHeader*>(buffer.data());
    if (header->ReparseTag != IO_REPARSE_TAG_SYMLINK ||
        (header->Flags & kSymlinkFlagRelative) == 0)
        return false;
    const size_t nameBytes = expectedRelativeTarget.size() * sizeof(wchar_t);
    if (header->SubstituteNameLength != nameBytes || header->PrintNameLength != nameBytes)
        return false;
    const size_t dataBytes = static_cast<size_t>(returned) - kPathBase;
    const size_t substituteOffset = header->SubstituteNameOffset;
    const size_t printOffset = header->PrintNameOffset;
    if (substituteOffset > dataBytes || nameBytes > dataBytes - substituteOffset ||
        printOffset > dataBytes || nameBytes > dataBytes - printOffset)
        return false;
    const wchar_t* substitute = reinterpret_cast<const wchar_t*>(
        buffer.data() + kPathBase + substituteOffset);
    const wchar_t* printName = reinterpret_cast<const wchar_t*>(
        buffer.data() + kPathBase + printOffset);
    return std::wmemcmp(substitute, expectedRelativeTarget.c_str(),
                        expectedRelativeTarget.size()) == 0 &&
           std::wmemcmp(printName, expectedRelativeTarget.c_str(),
                        expectedRelativeTarget.size()) == 0;
}

// Decides whether replacing the existing leaf below the guarded parent is guaranteed
// to free its blocks (SEC-01). The leaf is opened relative to the parent handle
// without following reparse points, so the answer is about the actual object, not about
// a path that may resolve through a link. Only a plain regular file with exactly one
// hard link qualifies: a reparse point, a directory, a hard-linked inode (another name
// still references the same blocks) or an object that cannot be inspected yields no
// credit. On success *outPin holds the opened handle (share READ|WRITE, without
// FILE_SHARE_DELETE: while pinned, the sole link cannot be renamed, deleted or
// replaced by anyone else) and *outSize is the reclaimable allocation (not the logical
// size). The pin is released and re-confirmed immediately before this item's own
// replacing rename (which itself cannot run while the pin is open).
bool ProbeReplaceableSoleFile(
    HANDLE parentHandle, const std::wstring& leaf,
    ScopedHandle* outPin, uint64_t* outSize)
{
    *outSize = 0;
    HANDLE handle = INVALID_HANDLE_VALUE;
    if (FAILED(OpenRegularFileRelativeValidated(
            parentHandle, leaf, FILE_READ_ATTRIBUTES | SYNCHRONIZE, &handle,
            FILE_SHARE_READ | FILE_SHARE_WRITE))) {
        return false;
    }
    FILE_STANDARD_INFO standard{};
    if (!::GetFileInformationByHandleEx(handle, FileStandardInfo, &standard, sizeof(standard))) {
        ::CloseHandle(handle);
        return false;
    }
    // Credit only the space the volume can really reclaim: min(AllocationSize, EndOfFile)
    // for a sole-link plain file. Sparse or compressed old targets therefore contribute at
    // most their actual allocation (and nothing at all when no data is allocated).
    const uint64_t reclaimable = ReclaimableReplacementBytes(standard);
    if (reclaimable == 0) {
        ::CloseHandle(handle);
        return false;
    }
    outPin->handle = handle;
    *outSize = reclaimable;
    return true;
}

// ---- Test-only fault injection -------------------------------------------------
// Both hooks can only make extraction fail earlier (fail closed); an unset variable
// changes nothing. They exist so resource accounting and cleanup paths that normally
// need a nearly full volume or an I/O failure can be exercised deterministically on an
// ordinary machine through the native API (tests/HelloZip.Engine.Tests).

bool EnvFlagIsOne(const wchar_t* name)
{
    wchar_t value[8]{};
    const DWORD length = ::GetEnvironmentVariableW(name, value, _countof(value));
    return length == 1 && value[0] == L'1';
}

// Master switch for the test-only hooks below. Each hook is honoured only when this
// explicit opt-in (HELLOZIP_ENGINE_TEST_HOOKS=1) is present as well, so a stray test
// variable in a production environment cannot silently lower the budget or inject a
// failure unless the process was deliberately started with the test switch.
bool TestHooksEnabled()
{
    return EnvFlagIsOne(L"HELLOZIP_ENGINE_TEST_HOOKS");
}

// Test-only: simulate a volume whose handles report no stable file index (see
// g_forceSyntheticFileIdentityForTest); evaluated once at the start of an extraction.
bool TestForceSyntheticIdentityRequested()
{
    return TestHooksEnabled() &&
        EnvFlagIsOne(L"HELLOZIP_ENGINE_TEST_FORCE_SYNTHETIC_FILE_IDENTITY");
}

// Decimal byte cap replacing the volume's real free space as the cumulative extraction
// budget (SEC-01), e.g. HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES=200000.
bool ReadTestBudgetOverride(uint64_t* outCap)
{
    if (!TestHooksEnabled())
        return false;
    wchar_t value[32]{};
    const DWORD length = ::GetEnvironmentVariableW(
        L"HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", value, _countof(value));
    if (length == 0 || length >= _countof(value))
        return false;
    uint64_t parsed = 0;
    for (DWORD i = 0; i < length; ++i) {
        if (value[i] < L'0' || value[i] > L'9')
            return false;
        const uint64_t digit = static_cast<uint64_t>(value[i] - L'0');
        if (parsed > (UINT64_MAX - digit) / 10)
            return false;
        parsed = parsed * 10 + digit;
    }
    if (parsed == 0)
        return false;
    *outCap = parsed;
    return true;
}

// Fails the open of a freshly created temporary hard link (CORE-05).
bool HardLinkTempOpenFailureInjected()
{
    if (!TestHooksEnabled())
        return false;
    wchar_t value[8]{};
    const DWORD length = ::GetEnvironmentVariableW(
        L"HELLOZIP_ENGINE_TEST_FAIL_HARDLINK_TEMP_OPEN", value, _countof(value));
    return length == 1 && value[0] == L'1';
}

// Simulates a volume whose free-space query fails (e.g. an unreachable UNC
// redirector) so the fail-closed disk-budget path can be exercised.
bool TestFailFreeSpaceQuery()
{
    return TestHooksEnabled() && EnvFlagIsOne(L"HELLOZIP_ENGINE_TEST_FAIL_FREE_SPACE_QUERY");
}

// Test-only: simulate an archive handler that queries the extraction output stream for
// IOutStream and tries to raise its logical size without writing bytes (SetSize) or to
// seek past EOF and write a single byte (which NTFS expands with a zero-filled hole).
// The budget wrapper must reject both attempts exactly like an oversized Write.
enum class TestOutStreamBypass
{
    None,
    SetSize,
    SeekWrite,
};

TestOutStreamBypass ReadTestOutStreamBypass()
{
    if (!TestHooksEnabled())
        return TestOutStreamBypass::None;
    wchar_t value[32]{};
    const DWORD length = ::GetEnvironmentVariableW(
        L"HELLOZIP_ENGINE_TEST_OUTSTREAM_BYPASS", value, _countof(value));
    if (length == 0 || length >= _countof(value))
        return TestOutStreamBypass::None;
    const std::wstring mode(value, length);
    if (mode == L"setsize")
        return TestOutStreamBypass::SetSize;
    if (mode == L"seek-write")
        return TestOutStreamBypass::SeekWrite;
    return TestOutStreamBypass::None;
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
    // Directory metadata is deferred until every item has been extracted. Only
    // the path is stored: ApplyPendingDirectoryMetadata reopens the guarded
    // chain component-by-component at the end instead of pinning one handle per
    // directory for the whole extraction (which broke large directory trees).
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

std::vector<std::wstring> SplitLinkPath(const std::wstring& path)
{
    std::vector<std::wstring> segments;
    size_t pos = 0;
    while (pos <= path.size()) {
        size_t separator = path.find_first_of(L"\\/", pos);
        if (separator == std::wstring::npos)
            separator = path.size();
        if (separator > pos)
            segments.push_back(path.substr(pos, separator - pos));
        if (separator == path.size())
            break;
        pos = separator + 1;
    }
    return segments;
}

// Normalizes a TAR symbolic-link target and confines it to the extraction root.
// The returned target is relative to the link's own directory (the form stored in
// the reparse point). Absolute paths, drive/ADS colons, invalid segments and any
// `..` that would climb above the destination are rejected.
bool ResolveSafeSymlinkTarget(
    const std::wstring& linkRel, const std::wstring& rawTarget,
    std::wstring* outCanonical, const wchar_t** outReason)
{
    outCanonical->clear();
    auto fail = [&](const wchar_t* reason) {
        if (outReason)
            *outReason = reason;
        return false;
    };
    if (rawTarget.empty())
        return fail(L"empty target");
    if (rawTarget[0] == L'\\' || rawTarget[0] == L'/')
        return fail(L"absolute targets are not allowed");
    if (rawTarget.find(L':') != std::wstring::npos)
        return fail(L"drive or stream colons are not allowed in link targets");
    const auto linkSegments = SplitLinkPath(linkRel);
    if (linkSegments.empty())
        return fail(L"invalid link path");
    std::vector<std::wstring> linkDirectory(linkSegments.begin(), linkSegments.end() - 1);
    std::vector<std::wstring> combined = linkDirectory;
    const auto targetSegments = SplitLinkPath(rawTarget);
    if (targetSegments.empty())
        return fail(L"empty target");
    for (const auto& token : targetSegments) {
        if (token == L".")
            continue;
        if (token == L"..") {
            if (combined.empty())
                return fail(L"target escapes the extraction root");
            combined.pop_back();
            continue;
        }
        const wchar_t* segmentReason = nullptr;
        if (!hz::ValidateArchivePathSegment(token, &segmentReason))
            return fail(segmentReason ? segmentReason : L"invalid target segment");
        combined.push_back(token);
    }
    if (combined.empty())
        return fail(L"target resolves to the extraction root");
    std::wstring combinedFull;
    for (const auto& segment : combined) {
        if (!combinedFull.empty())
            combinedFull.push_back(L'\\');
        combinedFull += segment;
    }
    if (EqualsNoCase(combinedFull, linkRel))
        return fail(L"link target points to itself");

    size_t common = 0;
    while (common < linkDirectory.size() && common < combined.size() &&
           EqualsNoCase(linkDirectory[common], combined[common]))
        ++common;
    std::wstring relative;
    for (size_t i = common; i < linkDirectory.size(); ++i) {
        if (!relative.empty())
            relative.push_back(L'\\');
        relative += L"..";
    }
    for (size_t i = common; i < combined.size(); ++i) {
        if (!relative.empty())
            relative.push_back(L'\\');
        relative += combined[i];
    }
    if (relative.empty() || relative.size() > 4000)
        return fail(L"link target is empty or too long");
    *outCanonical = std::move(relative);
    return true;
}

// Reads a link-target property (VT_BSTR) from the archive handler. Missing or
// empty properties mean "not a link entry of this kind".
bool ReadLinkTargetProperty(
    HZ_Archive* archive, uint32_t index, PROPID propId, std::wstring* outTarget)
{
    outTarget->clear();
    if (!archive || !archive->iface)
        return false;
    hz::PropGuard prop;
    if (FAILED(archive->iface->GetProperty(index, propId, &prop.value)))
        return false;
    if (prop.value.vt != VT_BSTR || !prop.value.bstrVal)
        return false;
    const UINT length = ::SysStringLen(prop.value.bstrVal);
    if (length == 0)
        return false;
    outTarget->assign(prop.value.bstrVal, length);
    return true;
}

// Link-target properties of one TAR entry. 7-Zip's TAR handler reports a symbolic
// link through kPidSymLink and a hard link through kPidHardLink (both VT_BSTR); a
// regular file or directory has neither. A malformed archive may declare both.
struct LinkProperties
{
    bool hasSym = false;
    bool hasHard = false;
    std::wstring symTarget;
    std::wstring hardTarget;
};

void ReadLinkProperties(HZ_Archive* archive, uint32_t index, LinkProperties* out)
{
    out->hasSym = ReadLinkTargetProperty(archive, index, kPidSymLink, &out->symTarget);
    out->hasHard = ReadLinkTargetProperty(archive, index, kPidHardLink, &out->hardTarget);
}

HRESULT OperationResultToHResult(int32_t opRes) noexcept
{
    switch (opRes) {
    case 3: return HRESULT_FROM_WIN32(ERROR_CRC);
    case 9: return HZ_E_CREDENTIAL_FAILURE;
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

// Output stream adapter that charges the disk budget for bytes actually written,
// so a forged or unknown declared size (kPidSize) cannot bypass the hard cap.
class WriteBudgetSink
{
public:
    virtual ~WriteBudgetSink() = default;
    virtual HRESULT AllowWriteBytes(uint64_t bytes) = 0;
    virtual void CommitWrittenBytes(uint64_t bytes) = 0;
};

class BudgetedOutStream final : public hz::IOutStream
{
public:
    BudgetedOutStream(hz::IOutStream* inner, WriteBudgetSink* sink) noexcept
        : inner_(inner), sink_(sink) {}
    ~BudgetedOutStream()
    {
        if (inner_)
            inner_->Release();
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) ||
            hz::IsIid(riid, hz::iid::ISequentialOutStream) ||
            hz::IsIid(riid, hz::iid::IOutStream)) {
            *ppvObject = static_cast<hz::IOutStream*>(this);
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

    HRESULT STDMETHODCALLTYPE Write(
        const void* data, UInt32 size, UInt32* processedSize) override
    {
        if (processedSize)
            *processedSize = 0;
        if (!data && size != 0)
            return E_POINTER;
        if (size == 0)
            return S_OK;
        const uint64_t requestedSize = static_cast<uint64_t>(size);
        if (position_ > UINT64_MAX - requestedSize)
            return E_INVALIDARG;
        // Charge logical growth rather than only the payload length: seeking past EOF and
        // then writing extends the file with a zero-filled hole whose bytes also occupy disk.
        const uint64_t requestedEnd = position_ + requestedSize;
        const uint64_t requestedGrowth = requestedEnd > length_ ? requestedEnd - length_ : 0;
        const HRESULT allowHr = sink_->AllowWriteBytes(requestedGrowth);
        if (FAILED(allowHr))
            return allowHr;
        UInt32 written = 0;
        const HRESULT hr = inner_->Write(data, size, &written);
        if (SUCCEEDED(hr) && written > 0) {
            const uint64_t writtenPos = position_ + static_cast<uint64_t>(written);
            const uint64_t newEnd = writtenPos > length_ ? writtenPos : length_;
            const uint64_t growth = newEnd - length_;
            if (growth > 0) {
                sink_->CommitWrittenBytes(growth);
                length_ = newEnd;
            }
            position_ = writtenPos;
        }
        if (processedSize)
            *processedSize = written;
        return hr;
    }

    HRESULT STDMETHODCALLTYPE Seek(
        Int64 offset, UInt32 seekOrigin, UInt64* newPosition) override
    {
        UInt64 position = 0;
        const HRESULT hr = inner_->Seek(offset, seekOrigin, &position);
        if (SUCCEEDED(hr)) {
            position_ = position;
            if (newPosition)
                *newPosition = position;
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE SetSize(UInt64 newSize) override
    {
        if (newSize > static_cast<UInt64>(INT64_MAX))
            return E_INVALIDARG;
        // Growing the file through SetSize allocates / reserves the same bytes a Write
        // would; shrinking is deliberately not refunded (fail closed).
        const uint64_t growth = newSize > length_ ? newSize - length_ : 0;
        const HRESULT allowHr = sink_->AllowWriteBytes(growth);
        if (FAILED(allowHr))
            return allowHr;
        const HRESULT hr = inner_->SetSize(newSize);
        if (SUCCEEDED(hr)) {
            if (growth > 0)
                sink_->CommitWrittenBytes(growth);
            length_ = newSize;
        }
        return hr;
    }

private:
    std::atomic<ULONG> refs_{1};
    hz::IOutStream* inner_ = nullptr;
    WriteBudgetSink* sink_ = nullptr;
    uint64_t position_ = 0;
    uint64_t length_ = 0;
};

class ExtractCallback final : public hz::IArchiveExtractCallback,
                              public hz::ICryptoGetTextPassword,
                              public WriteBudgetSink
{
public:
    ExtractCallback(
        HZ_Archive* archive, const std::wstring& destAbs, bool testOnly,
        bool stripSingleFolder, bool isSingleFolder, const HZ_Control* control,
        HZ_ProgressCallback progressCb, HZ_PasswordCallback pwdCb,
        HZ_OverwriteCallback overwriteCb, void* userData,
        HZ_FileCommittedCallback fileCommittedCb, void* fileUserData,
        bool skipPathRules = false)
        : archive_(archive), destAbs_(destAbs), testOnly_(testOnly),
          strip_(stripSingleFolder), singleFolder_(isSingleFolder), control_(control),
          progressCb_(progressCb), pwdCb_(pwdCb), overwriteCb_(overwriteCb),
          userData_(userData), fileCommittedCb_(fileCommittedCb),
          fileUserData_(fileUserData), skipPathRules_(skipPathRules) {}

    ~ExtractCallback()
    {
        if (currentStream_) {
            // Cancellation/abort can bypass SetOperationResult; mark only our
            // own temporary file for deletion through the handle we still own.
            if (currentHasPendingTemp_ && currentFileHandle_ != INVALID_HANDLE_VALUE)
                DeleteFileByHandle(currentFileHandle_);
            currentStream_->Release();
            currentStream_ = nullptr;
        }
        RefundCurrentBudget();
        if (currentReplacedTargetHandle_ != INVALID_HANDLE_VALUE) {
            ::CloseHandle(currentReplacedTargetHandle_);
            currentReplacedTargetHandle_ = INVALID_HANDLE_VALUE;
        }
        for (const auto& entry : heldCache_) {
            if (entry.second.handle != INVALID_HANDLE_VALUE)
                ::CloseHandle(entry.second.handle);
        }
        heldCache_.clear();
        heldLru_.clear();
        // Directory handles displaced from their keys while pinned are no longer referenced
        // by heldCache_; reclaim them here as the final safety net.
        currentParentHandle_ = INVALID_HANDLE_VALUE;
        ReapDeferredDirectoryHandles();
    }

    // Distinguish two very different kinds of "same file" during one extraction:
    //
    //  * The archive repeats the same logical path (a.txt appears twice). This is a
    //    normal, historically supported archive shape. The caller's overwrite policy
    //    decides whether the second entry replaces, skips, or is renamed.
    //  * Two different archive paths resolve to the same NTFS object, for example
    //    LongFileNameForAlias.txt and its 8.3 short name LONGFI~1.TXT. No lexical check
    //    can see this; it depends on the destination directory. Letting the second entry
    //    go through the normal overwrite path would silently replace the first entry.
    //
    // Record the resolved final-handle path together with the logical archive key that
    // produced it. Only a different logical key mapping to an already-committed real path
    // is an alias collision and fails closed; an equal logical key keeps the normal policy.
    bool IsCommittedAliasCollision(const std::wstring& path, const std::wstring& logicalKey) const
    {
        std::wstring realKey;
        if (!TryGetExistingPathKey(path, &realKey))
            return false;
        std::lock_guard<std::mutex> lock(committedMutex_);
        const auto found = committedPathOwners_.find(realKey);
        return found != committedPathOwners_.end() && found->second != logicalKey;
    }

    // Claim the object currently at `path` for this extraction's logical entry.
    //
    // Recording is needed for every existing target that is handled (overwrite, skip or
    // overwrite-all), not only for files this run creates: a later archive entry that resolves
    // to the same NTFS object through an 8.3 alias must be rejected even when the first entry
    // was skipped. Conversely the caller does NOT call this for an explicit RENAME destination:
    // that target is a host-chosen alternate name, not an archive path, so a later archive
    // entry naming the same file is an ordinary existing-target case decided by the policy.
    void RememberExistingPathOwner(const std::wstring& path, const std::wstring& logicalKey)
    {
        std::wstring realKey;
        if (!TryGetExistingPathKey(path, &realKey))
            return;
        std::lock_guard<std::mutex> lock(committedMutex_);
        committedPathOwners_[std::move(realKey)] = logicalKey;
    }

    void RememberCommittedFile(HANDLE fileHandle, const std::wstring& logicalKey)
    {
        std::wstring realKey;
        if (!GetHandleFinalPathKey(fileHandle, &realKey))
            return;
        std::lock_guard<std::mutex> lock(committedMutex_);
        committedPathOwners_[std::move(realKey)] = logicalKey;
    }

    // Inode identities (volume serial + file index) of regular files this operation
    // created: every committed regular file and every hard link it published. Hard-link
    // entries may only target these objects, so an archive can never bind a pre-existing
    // file (for example a read-only sentinel) into its link graph (SEC-03). A hard link
    // is another name for the target's inode, so its identity is the target's; recording
    // the published link explicitly keeps link-of-a-link entries eligible as well.
    void RememberOwnedFileIdentity(HANDLE fileHandle)
    {
        FileIdentity identity{};
        if (!GetHandleIdentity(fileHandle, &identity))
            return;
        std::lock_guard<std::mutex> lock(committedMutex_);
        ownedFileIdentities_.insert(identity);
    }

    bool IsOwnedFileIdentity(HANDLE fileHandle) const
    {
        FileIdentity identity{};
        if (!GetHandleIdentity(fileHandle, &identity))
            return false;
        std::lock_guard<std::mutex> lock(committedMutex_);
        return ownedFileIdentities_.find(identity) != ownedFileIdentities_.end();
    }

    // Closes directory handles whose cache entry was replaced (same key, new handle) while
    // the old handle was pinned as currentParentHandle_ (ActiveParentPin or the in-flight
    // item). Closing it in RememberHeldDirectory would leave the pin holding a closed -
    // possibly recycled - handle, so it is moved to this deferred list and closed once the
    // pin is released. Called from the ActiveParentPin destructor (the normal point), from
    // the cache eviction path and from the callback destructor so a displaced handle is
    // always reclaimed even when no further cache activity happens.
    void ReapDeferredDirectoryHandles() noexcept
    {
        for (size_t i = 0; i < deferredDirectoryHandles_.size();) {
            const HANDLE handle = deferredDirectoryHandles_[i];
            if (handle == INVALID_HANDLE_VALUE || handle == nullptr) {
                deferredDirectoryHandles_.erase(
                    deferredDirectoryHandles_.begin() + static_cast<ptrdiff_t>(i));
                continue;
            }
            if (handle == currentParentHandle_) {
                ++i; // still pinned by an active parent registration
                continue;
            }
            deferredDirectoryHandles_.erase(
                deferredDirectoryHandles_.begin() + static_cast<ptrdiff_t>(i));
            ::CloseHandle(handle);
        }
    }

    // Pins one guarded parent handle against LRU eviction while an in-flight link entry
    // resolves target chains (which may touch more than kDirectoryHandleCacheSize
    // directories) and creates/promotes its temporary leaf relative to that handle.
    // EvictHeldDirectories never closes currentParentHandle_. Unregisters itself on every
    // return path (including exceptions), so callers need no cleanup lambda and cannot
    // forget one branch. The handle itself stays owned by the guarded-directory cache.
    struct ActiveParentPin
    {
        ExtractCallback* owner;
        HANDLE handle;
        ActiveParentPin(ExtractCallback* callback, HANDLE pinnedHandle)
            : owner(callback), handle(pinnedHandle)
        {
            std::lock_guard<std::mutex> lock(owner->progressMutex_);
            owner->currentParentHandle_ = handle;
        }
        ~ActiveParentPin()
        {
            {
                std::lock_guard<std::mutex> lock(owner->progressMutex_);
                if (owner->currentParentHandle_ == handle)
                    owner->currentParentHandle_ = INVALID_HANDLE_VALUE;
            }
            // A cache replacement that displaced this pinned handle during the walk deferred
            // its close; reclaim it now that the registration is gone.
            owner->ReapDeferredDirectoryHandles();
        }
        ActiveParentPin(const ActiveParentPin&) = delete;
        ActiveParentPin& operator=(const ActiveParentPin&) = delete;
    };

    // Opens (and optionally creates) every directory component relative to the
    // previous component's handle, starting at the volume/share root, and keeps
    // every handle open without FILE_SHARE_DELETE. That blocks rename/delete of
    // a guarded directory, but it does NOT block an in-place
    // FSCTL_SET_REPARSE_POINT conversion of an empty directory. The security
    // boundary is therefore handle-relative I/O: every later create, rename and
    // metadata write is expressed relative to one of these handles, and the
    // kernel fails such an operation (STATUS_REPARSE_POINT_ENCOUNTERED) if the
    // directory object was turned into a junction after it was opened.
    bool GuardDirectory(
        const std::wstring& directory, bool createMissing,
        HANDLE* outHandle, HRESULT* outError)
    {
        if (outHandle)
            *outHandle = INVALID_HANDLE_VALUE;
        if (outError)
            *outError = E_INVALIDARG;
        if (directory.empty())
            return false;
        const std::wstring full = GetFullPathString(directory);
        if (full.empty()) {
            if (outError)
                *outError = HRESULT_FROM_WIN32(::GetLastError());
            return false;
        }
        std::wstring root;
        std::vector<std::wstring> parts;
        if (!SplitAbsolutePathComponents(full, &root, &parts)) {
            if (outError)
                *outError = HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
            return false;
        }
        HANDLE rootHandle = INVALID_HANDLE_VALUE;
        FileIdentity parentIdentity{};
        if (const HeldDirectoryCacheEntry* cachedRoot = FindHeldDirectory(root); cachedRoot != nullptr) {
            rootHandle = cachedRoot->handle;
            parentIdentity = cachedRoot->identity;
        } else {
            const HRESULT rootHr = OpenRootDirectory(root, &rootHandle);
            if (FAILED(rootHr)) {
                if (outError)
                    *outError = rootHr;
                return false;
            }
            if (!GetHandleIdentity(rootHandle, &parentIdentity)) {
                const DWORD error = ::GetLastError();
                ::CloseHandle(rootHandle);
                if (outError)
                    *outError = HRESULT_FROM_WIN32(error ? error : ERROR_GEN_FAILURE);
                return false;
            }
            RememberHeldDirectory(root, rootHandle, parentIdentity, FileIdentity{}, /*isRoot=*/true);
        }
        std::wstring current = root;
        HANDLE parent = rootHandle;
        for (const auto& part : parts) {
            if (current.empty() || current.back() != L'\\')
                current.push_back(L'\\');
            current += part;
            // A cached entry is reused only when it was opened from the exact parent object
            // currently being walked. Otherwise it is stale (its old ancestor was evicted and
            // later renamed/recreated) and is reopened relative to the current parent handle.
            if (const HeldDirectoryCacheEntry* cached = FindHeldDirectory(current);
                cached != nullptr && cached->parentIdentity == parentIdentity) {
                parent = cached->handle;
                parentIdentity = cached->identity;
                continue;
            }
            HANDLE held = INVALID_HANDLE_VALUE;
            const HRESULT openHr = OpenDirectoryRelative(parent, part, createMissing, &held);
            if (FAILED(openHr)) {
                if (outError)
                    *outError = openHr;
                return false;
            }
            FileIdentity identity{};
            if (!GetHandleIdentity(held, &identity)) {
                const DWORD error = ::GetLastError();
                ::CloseHandle(held);
                if (outError)
                    *outError = HRESULT_FROM_WIN32(error ? error : ERROR_GEN_FAILURE);
                return false;
            }
            RememberHeldDirectory(current, held, identity, parentIdentity);
            parent = held;
            parentIdentity = identity;
        }
        if (outHandle)
            *outHandle = parent;
        if (outError)
            *outError = S_OK;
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
        HZ_COM_TRY { return SetTotalImpl(total); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT SetTotalImpl(UInt64 total)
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
        HZ_COM_TRY { return SetCompletedImpl(completeValue); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT SetCompletedImpl(const UInt64* completeValue)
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
        HZ_COM_TRY { return GetStreamImpl(index, outStream, askExtractMode); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT GetStreamImpl(
        UInt32 index, hz::ISequentialOutStream** outStream, Int32 askExtractMode)
    {
        if (!outStream)
            return E_POINTER;
        *outStream = nullptr;
        DiscardCurrentTemp();
        ResetCurrentItem();

        const HRESULT controlHr = PollControl(control_);
        if (FAILED(controlHr))
            return controlHr;
        const bool extract = askExtractMode == static_cast<Int32>(kAskExtract);
        // kAskExtract (0) writes the item, kAskTest (1) verifies it. Both modes
        // validate the archive path; every other mode is a skip.
        if (askExtractMode != static_cast<Int32>(kAskExtract) &&
            askExtractMode != static_cast<Int32>(kAskTest))
            return S_OK;
        if (!archive_ || !archive_->iface)
            return E_FAIL;

        if (++processedItems_ > kMaxExtractItems) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_NOT_ENOUGH_QUOTA),
                L"Extraction aborted: archive exceeded the maximum item budget (%llu items)",
                static_cast<unsigned long long>(kMaxExtractItems));
        }
        if (skipPathRules_) {
            // Data-only verification (for example the password check before mutating an
            // encrypted archive): no archive path rules apply and nothing touches the disk.
            return S_OK;
        }

        hz::PropGuard isDirProp;
        HRESULT hr = archive_->iface->GetProperty(index, kPidIsDir, &isDirProp.value);
        const bool isDir = SUCCEEDED(hr) && isDirProp.value.vt == VT_BOOL &&
                           isDirProp.value.boolVal != VARIANT_FALSE;

        hz::PropGuard pathProp;
        hr = archive_->iface->GetProperty(index, kPidPath, &pathProp.value);
        if (FAILED(hr))
            return FailItem(hr, L"Could not read path of item %u", index);
        std::wstring rawPath;
        if ((!PropVariantToString(pathProp.value, &rawPath) || rawPath.empty()) &&
            !isDir && archive_->itemCount == 1) {
            rawPath = SynthesizeFallbackEntryName(archive_);
        }
        if (rawPath.empty()) {
            return FailItem(E_FAIL, L"Item %u has no usable UTF-16 path", index);
        }

        std::wstring rel;
        bool skipped = false;
        if (!SanitizeEntryPath(
                rawPath, strip_, singleFolder_, &rel, &skipped)) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Refusing unsafe archive path '%s'", rawPath.c_str());
        }
        if (skipped)
            return S_OK;

        // TAR symlink/hardlink entries arrive as file items (the symlink payload is
        // the target text, the hardlink payload is empty). Inspect their target
        // properties in Test mode as well as Extract mode: Test() must reject the
        // same lexically dangerous targets (absolute, escaping, colon/ADS, invalid
        // segment, self-reference, both link kinds at once) that Extract refuses.
        // Only Extract additionally resolves the target against the filesystem:
        // symlink targets must exist as plain objects inside the extraction root, and
        // hard-link targets must be regular files created by this operation. Test()
        // documents that narrower guarantee (pure path validation, no filesystem).
        LinkProperties links;
        if (!isDir)
            ReadLinkProperties(archive_, index, &links);
        const bool isLinkItem = links.hasSym || links.hasHard;
        std::wstring hardTargetRel;
        if (isLinkItem) {
            const HRESULT linkCheckHr =
                ValidateLinkTargetLexical(rel, links, &hardTargetRel);
            if (FAILED(linkCheckHr))
                return linkCheckHr;
            if (!extract)
                return S_OK;
        }
        // Test-only/validation pass: the same path rules as extraction apply to
        // every selected entry, but no filesystem object is touched.
        if (!extract)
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

        if (extract && !isDir && newSize > 0) {
            // Each item is written to a temp file before it replaces anything, so its full new
            // size must be free right now regardless of the overwrite policy. The live free-space
            // query is cached for a short interval (it is a per-file syscall otherwise); the
            // cumulative projected budget below still accounts for every item exactly. A failed
            // query fails closed: without a real free-space number no extraction may proceed.
            const uint64_t nowTick = ::GetTickCount64();
            if (lastFreeSpaceCheckTick_ == 0 ||
                nowTick - lastFreeSpaceCheckTick_ >= kFreeSpaceCacheMs ||
                newSize > lastLiveAvailableBytes_) {
                ULARGE_INTEGER freeBytesAvailable{};
                const std::wstring probeDir = destAbs_.empty() ? L"." : ToExtendedPath(destAbs_);
                if (!TestFailFreeSpaceQuery() &&
                    ::GetDiskFreeSpaceExW(probeDir.c_str(), &freeBytesAvailable, nullptr, nullptr)) {
                    lastLiveAvailableBytes_ = static_cast<uint64_t>(freeBytesAvailable.QuadPart);
                    lastFreeSpaceCheckTick_ = nowTick;
                } else {
                    return FailItem(
                        HRESULT_FROM_WIN32(ERROR_DISK_FULL),
                        L"Could not query available disk space to extract '%s'", rel.c_str());
                }
            }
            if (newSize > lastLiveAvailableBytes_) {
                return FailItem(
                    HRESULT_FROM_WIN32(ERROR_DISK_FULL),
                    L"Insufficient free disk space to extract '%s' (need %llu bytes, available %llu bytes)",
                    rel.c_str(),
                    static_cast<unsigned long long>(newSize),
                    static_cast<unsigned long long>(lastLiveAvailableBytes_));
            }
        }

        // Normalise the base first: callers legitimately pass a destination with a trailing
        // separator ("D:\\out\\"). Concatenating that produced "D:\\out\\\\rel", which
        // GetFileAttributes/OPEN_EXISTING tolerate differently from the final rename, so an
        // explicit OVERWRITE could be misclassified as "destination appeared". Strip trailing
        // separators except for a drive root ("C:\\") or a bare share root.
        std::wstring destBase = destAbs_;
        const bool extendedDriveRoot =
            destBase.size() >= 7 && destBase.rfind(L"\\\\?\\", 0) == 0 &&
            ((destBase[4] >= L'A' && destBase[4] <= L'Z') ||
             (destBase[4] >= L'a' && destBase[4] <= L'z')) &&
            destBase[5] == L':' && destBase[6] == L'\\';
        const size_t rootMin = extendedDriveRoot ? 7 : 3;
        while (destBase.size() > rootMin && (destBase.back() == L'\\' || destBase.back() == L'/')) {
            const bool driveRoot = !extendedDriveRoot && destBase.size() == 4 && destBase[1] == L':';
            if (driveRoot)
                break;
            destBase.pop_back();
        }
        if (extendedDriveRoot && destBase.size() == 7)
            destBase.resize(6); // "\\\\?\\C:" + "\\rel" == "\\\\?\\C:\\rel"
        else if (!extendedDriveRoot && destBase.size() == 3 &&
                 destBase[1] == L':' && destBase[2] == L'\\')
            destBase.resize(2); // "C:" + "\\rel" == "C:\\rel"; keeps the join below identical.
        const std::wstring fullPath = destBase.empty() ? rel : (destBase + L"\\" + rel);
        std::wstring chosenPath = fullPath;
        // The original archive-derived target before an overwrite callback may choose RENAME.
        // For RENAME the original target is *kept* by the user, so it must still be claimed
        // by this logical entry (a later 8.3 alias must not replace the kept file).
        const std::wstring originalPath = fullPath;

        if (isLinkItem) {
            // Materialize the real link instead of writing the target text or an
            // empty file; links never charge the disk budget and are not reported
            // through the regular-file callback.
            bool linkHandled = false;
            const HRESULT linkHr = TryExtractLinkItem(
                rel, fullPath, destBase, metadata, links, hardTargetRel, &linkHandled);
            *outStream = nullptr;
            ResetCurrentItem();
            return linkHr;
        }

        if (isDir) {
            HANDLE directoryHandle = INVALID_HANDLE_VALUE;
            HRESULT guardError = S_OK;
            if (!GuardDirectory(chosenPath, true, &directoryHandle, &guardError)) {
                return FailItem(
                    guardError,
                    L"Could not safely create directory '%s' (junction/symbolic link or access error)",
                    chosenPath.c_str());
            }
            // A directory now lives at this name; a previously recorded trusted symlink
            // for the same leaf (if one could ever be superseded this way) is stale.
            ForgetCreatedSymlinkForPath(chosenPath);
            {
                std::lock_guard<std::mutex> lock(progressMutex_);
                currentPathAbs_ = chosenPath;
                currentDisplayPath_ = rel;
                currentIsDir_ = true;
                // Directory timestamps/attributes are applied only after every item has
                // been processed (deepest first), and always through the held directory
                // handle; otherwise later child creation would overwrite the directory's
                // LastWriteTime again.
                if (metadata.HasAny())
                    pendingDirectories_.push_back(
                        PendingDirectory{chosenPath, rel, metadata});
            }
            return S_OK;
        }

        // Guard the parent before consulting the overwrite callback. The callback
        // can wait on UI input for a long time, so a junction swapped in while it
        // is open must not be able to redirect the subsequent temp-file creation.
        std::wstring chosenParent = ParentDirectory(chosenPath);
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        HRESULT guardError = S_OK;
        if (chosenParent.empty() ||
            !GuardDirectory(chosenParent, true, &parentHandle, &guardError)) {
            return FailItem(
                guardError,
                L"Could not safely access parent directory for '%s' (junction/symbolic link or access error)",
                chosenPath.c_str());
        }

        WIN32_FILE_ATTRIBUTE_DATA existing{};
        const bool exists = FileExistsAt(chosenPath, &existing);
        // Overwrite authorization for the commit step. Replacing an existing
        // destination is allowed ONLY when it existed at this check AND an
        // overwrite was actually chosen for it (callback OVERWRITE /
        // OVERWRITE_ALL, or the no-callback "overwrite existing files"
        // default). A target that did not exist yet, a RENAME destination,
        // SKIP/SKIP_ALL and CANCEL never authorize a replace: if a file appears
        // at that name before commit, the non-replacing rename fails and the
        // file is preserved (R2-01).
        bool replaceAuthorized = false;
        bool renamedFromCallback = false;
        if (exists) {
            if (existing.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
                return FailItem(
                    HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS),
                    L"Cannot overwrite directory with file '%s'", chosenPath.c_str());
            }
            if (IsCommittedAliasCollision(chosenPath, hz::FoldUnicodeCase(rel))) {
                return FailItem(
                    HRESULT_FROM_WIN32(ERROR_DUP_NAME),
                    L"Different archive entries resolve to the same NTFS file (for example through an 8.3 short-name alias): '%s' and '%s'",
                    rel.c_str(), chosenPath.c_str());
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
                        return FailItem(
                            E_INVALIDARG,
                            L"Overwrite callback returned RENAME without a destination path");
                    }
                    // The host chose this destination, but its final leaf must
                    // still obey the same file-name rules as archive entries:
                    // reserved device names, trailing dots/spaces, ADS colons,
                    // wildcards and control characters are refused. An absolute
                    // destination in another valid parent directory is allowed.
                    // Validate the leaf the host actually supplied BEFORE
                    // GetFullPathString: GetFullPathNameW silently strips trailing
                    // dots and spaces, which would otherwise turn "trail." into
                    // "trail" and defeat the rule.
                    const std::wstring renameLeaf = LeafName(renameBuffer);
                    const wchar_t* leafReason = nullptr;
                    if (!hz::ValidateArchivePathSegment(renameLeaf, &leafReason)) {
                        return FailItem(
                            E_INVALIDARG,
                            L"Overwrite callback returned an unsafe rename destination '%s' (%s)",
                            renameBuffer, leafReason ? leafReason : L"invalid file name");
                    }
                    chosenPath = GetFullPathString(renameBuffer);
                    if (chosenPath.empty()) {
                        return FailItem(
                            E_FAIL,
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
            // Record the object before any early return below (skip / cancel): a skipped
            // target is still claimed by this logical path. RENAME moves the write elsewhere,
            // so the original object stays untouched and the chosen alternate path is not an
            // alias of this archive entry.
            if (action == HZ_OW_SKIP || action == HZ_OW_SKIP_ALL ||
                action == HZ_OW_OVERWRITE || action == HZ_OW_OVERWRITE_ALL) {
                RememberExistingPathOwner(chosenPath, hz::FoldUnicodeCase(rel));
            }
            else if (action == HZ_OW_RENAME) {
                // RENAME keeps the original target untouched; claim it so an alias entry
                // cannot later overwrite the file the user chose to keep.
                RememberExistingPathOwner(originalPath, hz::FoldUnicodeCase(rel));
            }
            if (action == HZ_OW_CANCEL)
                return E_ABORT;
            if (action == HZ_OW_SKIP)
                return S_OK;
            if (action != HZ_OW_OVERWRITE && action != HZ_OW_RENAME) {
                return FailItem(
                    E_INVALIDARG,
                    L"Overwrite callback returned unknown action %d", action);
            }
            replaceAuthorized = action == HZ_OW_OVERWRITE;
            renamedFromCallback = action == HZ_OW_RENAME;
        }

        // RENAME can choose a different parent outside the original destination.
        // Guard that parent chain as well before using the handle-relative rename.
        const std::wstring finalParent = ParentDirectory(chosenPath);
        if (finalParent.empty()) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Could not resolve parent directory for '%s'", chosenPath.c_str());
        }
        if (!EqualsNoCase(finalParent, chosenParent) ||
            parentHandle == INVALID_HANDLE_VALUE) {
            guardError = S_OK;
            if (!GuardDirectory(finalParent, true, &parentHandle, &guardError)) {
                return FailItem(
                    guardError,
                    L"Could not safely access parent directory for '%s' (junction/symbolic link or access error)",
                    chosenPath.c_str());
            }
            chosenParent = finalParent;
        }

        // The final name is a leaf below the guarded parent handle; RENAME
        // callbacks may pick another absolute destination, whose parent chain was
        // just guarded above.
        const std::wstring finalLeaf = LeafName(chosenPath);
        if (finalLeaf.empty() || finalLeaf == L"." || finalLeaf == L"..") {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Destination '%s' does not name a file", chosenPath.c_str());
        }
        // When the callback chose RENAME, the alternate destination has its own archive key:
        // its target-relative folded path. Two archive entries with the same name (or the same
        // case-folded name) keep the normal overwrite policy; a different spelling reaching the
        // renamed file through an NTFS 8.3 alias is still rejected. Targets outside destAbs_
        // are not reachable by an archive-relative path at all, and keying them with their
        // absolute folded path is harmless (an archive entry can never match it).
        const std::wstring renamedOwnerKey =
            ComputeCommittedOwnerKey(chosenPath, destBase, rel, renamedFromCallback);
        // Pre-copy the per-item state strings before charging the budget or creating the
        // temporary file; the post-create commit below only swaps noexcept members (ENG-05).
        std::wstring pendingPathAbs(chosenPath);
        std::wstring pendingDisplayPath(rel);
        std::wstring pendingOwnerKey(renamedOwnerKey);

        // Charge the cumulative disk budget only for bytes that are actually added. SKIP/SKIP_ALL
        // and CANCEL returned above. An authorised replace adds `newSize` (the temp file is
        // written before the old file is replaced) and may credit the space that replacing it
        // actually frees, but ONLY when that old object is confirmed to be freed by the replace:
        // a plain, non-reparse regular file with exactly one hard link, inspected through a
        // reparse-safe handle relative to the guarded parent (SEC-01). The credit is the
        // reclaimable allocation, min(AllocationSize, EndOfFile), so NTFS sparse/compressed old
        // files contribute at most what they really occupy (never their logical size). A
        // reparse point, a hard-linked inode (another name - for example a hard link created by
        // this same archive - still references its blocks), a directory, a file with no
        // allocated data or anything that cannot be inspected gets no credit. The pin
        // (share READ|WRITE, no DELETE) keeps the target name and its link count fixed for
        // the whole temp-write window; ConfirmReplacedTargetBeforeRename re-checks it right
        // before the pin is released and this item's own replacing rename runs. The charge
        // (and any credit) is refunded when this item is not committed (temp creation
        // failure, corrupt data, failed rename), so damaged items cannot shrink the budget
        // for later files.
        ScopedHandle replacedTargetPin;
        uint64_t replacedTargetCredited = 0;
        currentActualWrittenBytes_ = 0;
        currentBudgetFailureRecorded_ = false;
        if (initialAvailableBytes_ != UINT64_MAX) {
            // The declared size is only an initial reservation. The BudgetedOutStream
            // wrapper below additionally hard-caps bytes actually written, so forged or
            // unknown kPidSize values (e.g. gzip ISIZE=0) cannot bypass the budget.
            currentBudgetCharged_ = true;
            currentBudgetChargedBytes_ = 0;
            currentBudgetCreditedBytes_ = 0;
            if (newSize > 0) {
                if (newSize > projectedAvailableBytes_) {
                    return FailItem(
                        HRESULT_FROM_WIN32(ERROR_DISK_FULL),
                        L"Cumulative extracted size would exceed available disk space for '%s'",
                        rel.c_str());
                }
                if (replaceAuthorized) {
                    ProbeReplaceableSoleFile(
                        parentHandle, finalLeaf, &replacedTargetPin, &replacedTargetCredited);
                }
                projectedAvailableBytes_ -= newSize;
                if (replacedTargetCredited <= UINT64_MAX - projectedAvailableBytes_)
                    projectedAvailableBytes_ += replacedTargetCredited;
                currentBudgetChargedBytes_ = newSize;
                currentBudgetCreditedBytes_ = replacedTargetCredited;
            } else {
                currentBudgetChargedBytes_ = 0;
                currentBudgetCreditedBytes_ = 0;
            }
        }

        // Write to a unique sibling temp file created relative to the guarded
        // parent handle (FILE_CREATE, never overwriting); only promote it to the
        // real name after 7-Zip reports a fully verified item. The name carries
        // a 128-bit BCryptGenRandom component so an attacker cannot predict and
        // pre-create the 64 retry candidates. A corrupt item or mid-file
        // cancellation must never truncate or delete a pre-existing target.
        hz::IOutStream* innerStream = nullptr;
        HANDLE fileHandle = INVALID_HANDLE_VALUE;
        hr = E_FAIL;
        for (uint32_t attempt = 0; attempt < 64 && !innerStream; ++attempt) {
            std::wstring randomHex;
            if (!hz::GenerateRandomHex(&randomHex, 32)) {
                RefundCurrentBudget();
                return FailItem(
                    E_FAIL,
                    L"Could not generate a random temporary name for '%s'", chosenPath.c_str());
            }
            const std::wstring tempLeaf = L"hz-ext-" +
                std::to_wstring(::GetCurrentProcessId()) + L"-" +
                std::to_wstring(++nextTempId_) + L"-" + randomHex + L".tmp";
            fileHandle = INVALID_HANDLE_VALUE;
            hr = CreateTransactionalOutFileStreamRelative(
                parentHandle, tempLeaf, &innerStream, &fileHandle);
            if (SUCCEEDED(hr) && innerStream)
                break;
            const bool tempAlreadyExists = hr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
                                           hr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS);
            if (!tempAlreadyExists)
                break;
            innerStream = nullptr;
        }
        if (FAILED(hr)) {
            RefundCurrentBudget();
            return FailItem(
                hr, L"Could not create temporary output file for '%s'", chosenPath.c_str());
        }
        if (!innerStream) {
            RefundCurrentBudget();
            return FailItem(
                E_FAIL, L"Could not allocate temporary output for '%s'", chosenPath.c_str());
        }
        auto* budgetedStream = new (std::nothrow) BudgetedOutStream(innerStream, this);
        if (!budgetedStream) {
            DeleteFileByHandle(fileHandle);
            innerStream->Release();
            RefundCurrentBudget();
            return FailItem(
                E_OUTOFMEMORY, L"Could not allocate temporary output for '%s'", chosenPath.c_str());
        }
        hz::IOutStream* stream = budgetedStream;
        const TestOutStreamBypass bypass = ReadTestOutStreamBypass();
        if (bypass != TestOutStreamBypass::None) {
            hz::IOutStream* rawProbe = nullptr;
            HRESULT probeHr = stream->QueryInterface(
                hz::iid::IOutStream, reinterpret_cast<void**>(&rawProbe));
            if (SUCCEEDED(probeHr) && rawProbe) {
                hz::ComPtr<hz::IOutStream> probe(rawProbe);
                if (bypass == TestOutStreamBypass::SetSize) {
                    probeHr = probe->SetSize(64ULL * 1024ULL * 1024ULL);
                } else {
                    UInt64 position = 0;
                    probeHr = probe->Seek(4LL * 1024LL * 1024LL, 0 /* FILE_BEGIN */, &position);
                    if (SUCCEEDED(probeHr)) {
                        const char filler = 0;
                        UInt32 written = 0;
                        probeHr = probe->Write(&filler, 1, &written);
                    }
                }
            } else if (SUCCEEDED(probeHr)) {
                probeHr = E_NOINTERFACE;
            }
            if (FAILED(probeHr)) {
                DeleteFileByHandle(fileHandle);
                budgetedStream->Release();
                RefundCurrentBudget();
                return probeHr;
            }
        }
        // If anything between temp creation and the state commit throws, this guard
        // removes the just-created temporary leaf through its handle and releases the
        // stream instead of leaving an orphan hz-ext-*.tmp behind (ENG-05).
        struct PendingTempCleanup
        {
            HANDLE handle;
            hz::IOutStream* stream;
            bool armed = true;
            ~PendingTempCleanup()
            {
                if (!armed)
                    return;
                if (handle != INVALID_HANDLE_VALUE && handle != nullptr)
                    DeleteFileByHandle(handle);
                if (stream)
                    stream->Release();
            }
        } pendingTemp{fileHandle, stream};
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            // Publish the handle/state fields first so an allocation failure while
            // committing strings still leaves the destructor able to delete the temp.
            currentFileHandle_ = fileHandle;
            currentParentHandle_ = parentHandle;
            currentHasPendingTemp_ = true;
            currentReplaceAuthorized_ = replaceAuthorized;
            currentRenamed_ = renamedFromCallback;
            currentIsDir_ = false;
            currentMetadata_ = metadata;
            currentReplacedTargetHandle_ = replacedTargetPin.Release();
            currentPathAbs_.swap(pendingPathAbs);
            currentDisplayPath_.swap(pendingDisplayPath);
            currentOwnerKey_.swap(pendingOwnerKey);
            stream->AddRef();
            currentStream_ = stream;
        }
        *outStream = static_cast<hz::ISequentialOutStream*>(stream);
        pendingTemp.armed = false;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE PrepareOperation(Int32) override
    {
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetOperationResult(Int32 opRes) override
    {
        HZ_COM_TRY { return SetOperationResultImpl(opRes); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT SetOperationResultImpl(Int32 opRes)
    {
        const bool ok = opRes == kOpOK;
        std::wstring finalPath;
        std::wstring display;
        std::wstring ownerKey;
        bool isDir = false;
        bool renamed = false;
        bool hasPendingTemp = false;
        bool replaceAuthorized = false;
        ItemMetadata metadata;
        HANDLE fileHandle = INVALID_HANDLE_VALUE;
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        HANDLE replacedTargetHandle = INVALID_HANDLE_VALUE;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            finalPath = currentPathAbs_;
            display = currentDisplayPath_;
            ownerKey = currentOwnerKey_;
            isDir = currentIsDir_;
            renamed = currentRenamed_;
            hasPendingTemp = currentHasPendingTemp_;
            replaceAuthorized = currentReplaceAuthorized_;
            metadata = currentMetadata_;
            fileHandle = currentFileHandle_;
            parentHandle = currentParentHandle_;
            replacedTargetHandle = currentReplacedTargetHandle_;
        }
        if (!ok) {
            DiscardCurrentTemp();
            RecordFailure(OperationResultToHResult(opRes), OperationResultText(opRes), display);
        } else if (!isDir && !finalPath.empty()) {
            const std::wstring leaf = LeafName(finalPath);
            if (!hasPendingTemp || fileHandle == INVALID_HANDLE_VALUE ||
                parentHandle == INVALID_HANDLE_VALUE || leaf.empty()) {
                DiscardCurrentTemp();
                RecordFailure(E_FAIL, L"internal error: missing temporary output", display);
            } else {
                // Promote the already-open temp-file handle with a leaf name
                // relative to the guarded parent directory handle
                // (FILE_RENAME_INFO::RootDirectory). The destination is never
                // re-parsed from a path, so an in-place junction conversion of the
                // parent makes this call fail instead of redirecting the file.
                // ReplaceIfExists is used ONLY when the target existed at the
                // check and an overwrite was explicitly authorized; otherwise the
                // rename cannot replace a file that appeared in the meantime.
                // The old-object pin keeps the target name fixed and its inode
                // exclusive until this moment. Confirm it is still a sole-link plain
                // file of the credited size, then release the pin (the engine's own
                // replacing rename cannot proceed while another handle is open on
                // the target) and perform the promote immediately afterwards.
                // Accepted local-race residual (SEC-01): a local process with write access
                // that hard-links or swaps the target in the tiny interval between closing
                // the pin and the rename can still make the credited blocks not actually
                // freed. The deterministic archive-driven bypass (same archive: hard link
                // alias then overwrite) is closed by the probe + confirmation above; the
                // budget is a guard against malicious archives, not against an actor who
                // can already write the destination volume directly.
                if (replacedTargetHandle != INVALID_HANDLE_VALUE) {
                    ConfirmReplacedTargetBeforeRename(replacedTargetHandle);
                    ClearReplacedTargetPin(replacedTargetHandle);
                    ::CloseHandle(replacedTargetHandle);
                    replacedTargetHandle = INVALID_HANDLE_VALUE;
                }
                // The temp file was armed delete-on-close at creation so a killed process
                // leaves no hz-ext-*.tmp behind. Clear the disposition right before the
                // handle-relative rename; a failed rename is re-armed by DiscardCurrentTemp.
                const HRESULT prepareHr = ClearDeleteOnClose(fileHandle);
                if (FAILED(prepareHr)) {
                    DiscardCurrentTemp();
                    RecordFailure(
                        prepareHr,
                        L"Could not prepare temporary output for publishing (" +
                            FormatHResult(prepareHr) + L")",
                        display);
                    ResetCurrentItem();
                    if (replacedTargetHandle != INVALID_HANDLE_VALUE) {
                        ClearReplacedTargetPin(replacedTargetHandle);
                        ::CloseHandle(replacedTargetHandle);
                    }
                    return S_OK;
                }
                HRESULT renameHr = RenameOutFileStreamHandle(
                    fileHandle, parentHandle, leaf, replaceAuthorized, /*flushData=*/false);
                if (FAILED(renameHr) && replaceAuthorized &&
                    renameHr == HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED)) {
                    // Explicit overwrite of an existing read-only target: clear
                    // ONLY the READONLY bit on the target itself (handle-relative,
                    // never following a link) and retry the replace once. The
                    // old content is untouched until the rename succeeds.
                    bool cleared = false;
                    const HRESULT clearHr = SetReadOnlyAttributeRelative(
                        parentHandle, leaf, false, &cleared);
                    if (SUCCEEDED(clearHr) && cleared) {
                        renameHr = RenameOutFileStreamHandle(
                            fileHandle, parentHandle, leaf, true, /*flushData=*/false);
                        if (FAILED(renameHr)) {
                            // Best effort: put the READONLY bit back so a failed
                            // retry leaves the original target as it was.
                            bool restored = false;
                            SetReadOnlyAttributeRelative(parentHandle, leaf, true, &restored);
                        }
                    }
                }
                if (FAILED(renameHr)) {
                    DiscardCurrentTemp();
                    // A non-authorized commit may also fail with ACCESS_DENIED when
                    // the destination that appeared is open/read-only. If the final
                    // path exists now, report the refusal to overwrite rather than a
                    // misleading "could not replace" error.
                    const bool destinationNowExists = !replaceAuthorized &&
                        ::GetFileAttributesW(ToExtendedPath(finalPath).c_str()) != INVALID_FILE_ATTRIBUTES;
                    const bool refusedOverwrite =
                        !replaceAuthorized &&
                        (destinationNowExists ||
                         renameHr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
                         renameHr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS));
                    if (refusedOverwrite) {
                        RecordFailure(
                            renameHr,
                            L"Refusing to overwrite destination that appeared during extraction (not authorized for replace)",
                            display);
                    } else {
                        RecordFailure(
                            renameHr,
                            L"Could not replace destination file (" +
                                FormatHResult(renameHr) + L")",
                            display);
                    }
                } else {
                    MarkTempPublished();
                    // If this name used to be a trusted symlink it now names an ordinary
                    // file: drop the old link record before the new object is trusted.
                    ForgetCreatedSymlink(parentHandle, leaf);
                    // The new object at the final name is owned by this extraction;
                    // later hard-link entries may target it (by inode identity).
                    RememberOwnedFileIdentity(fileHandle);
                    // Track the committed object's resolved long path (using the still-open
                    // final handle) so a later entry using an 8.3 alias is rejected instead
                    // of silently replacing this file.
                    // The claimed key is the entry's own logical path, or for a RENAME target
                    // the target-relative path (see renamedOwnerKey above). This keeps a later
                    // same-name entry on the normal overwrite policy while an 8.3 alias of a
                    // renamed file is still a different key and gets rejected.
                    RememberCommittedFile(fileHandle, ownerKey);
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
            // Directories and skipped/no-op items never own a temp file, but use
            // the handle-based discard so a stray pending temp can never leak.
            DiscardCurrentTemp();
        }
        if (replacedTargetHandle != INVALID_HANDLE_VALUE) {
            ClearReplacedTargetPin(replacedTargetHandle);
            ::CloseHandle(replacedTargetHandle);
        }
        ResetCurrentItem();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE CryptoGetTextPassword(BSTR* password) override
    {
        HZ_COM_TRY { return CryptoGetTextPasswordImpl(password); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT CryptoGetTextPasswordImpl(BSTR* password)
    {
        if (!password)
            return E_POINTER;
        *password = nullptr;
        return PasswordFromCallback(pwdCb_, userData_, password);
    }

    bool CaptureInitialDiskBudget()
    {
        if (TestFailFreeSpaceQuery())
            return false;
        ULARGE_INTEGER freeBytesAvailable{};
        const std::wstring probeDir = destAbs_.empty() ? L"." : ToExtendedPath(destAbs_);
        if (!::GetDiskFreeSpaceExW(probeDir.c_str(), &freeBytesAvailable, nullptr, nullptr))
            return false;
        initialAvailableBytes_ = static_cast<uint64_t>(freeBytesAvailable.QuadPart);
        // Test-only cap (see ReadTestBudgetOverride); only ever lowers the budget.
        uint64_t testCap = 0;
        if (ReadTestBudgetOverride(&testCap) && testCap < initialAvailableBytes_)
            initialAvailableBytes_ = testCap;
        projectedAvailableBytes_ = initialAvailableBytes_;
        return true;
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

    std::wstring ComputeCommittedOwnerKey(
        const std::wstring& chosenPath, const std::wstring& destBase,
        const std::wstring& rel, bool renamedFromCallback) const
    {
        if (!renamedFromCallback)
            return hz::FoldUnicodeCase(rel);
        const std::wstring destPrefix = (destBase.empty() ? destBase : destBase + L"\\");
        // A host may return an extended-length spelling ("\\\\?\\C:\\..."). It names the
        // same target, so compare the prefix against the unprefixed form; otherwise the
        // owner key would silently fall back to the absolute path and a later same-name
        // archive entry would once again look like an 8.3 alias.
        std::wstring comparable = chosenPath;
        if (comparable.rfind(L"\\\\?\\UNC\\", 0) == 0)
            comparable = L"\\\\" + comparable.substr(8);
        else if (comparable.rfind(L"\\\\?\\", 0) == 0)
            comparable = comparable.substr(4);
        return comparable.size() > destPrefix.size() &&
               EqualsNoCase(comparable.substr(0, destPrefix.size()), destPrefix)
            ? hz::FoldUnicodeCase(comparable.substr(destPrefix.size()))
            : hz::FoldUnicodeCase(comparable);
    }

    void RememberCommittedPathKey(
        HANDLE parentHandle, const std::wstring& leaf, const std::wstring& logicalKey)
    {
        std::wstring key;
        if (!MakeParentLeafKey(parentHandle, leaf, &key))
            return;
        std::lock_guard<std::mutex> lock(committedMutex_);
        committedPathOwners_[std::move(key)] = logicalKey;
    }

    // Trusted link graph of this extraction (SEC-02). Only symbolic links that THIS
    // callback published after validating their actual target are recorded, keyed by the
    // resolved final path of the link object (parent final path + folded leaf) with the
    // normalised relative target that was written into its reparse data. When a later
    // archive symlink targets such an entry, PinSymlinkTarget follows this recorded
    // target instead of rejecting the chain. A reparse point that was not created and
    // validated here is never consulted and is still rejected by the plain-object checks.
    void RememberCreatedSymlink(
        HANDLE parentHandle, const std::wstring& leaf, const std::wstring& relativeTarget)
    {
        std::wstring key;
        if (!MakeParentLeafKey(parentHandle, leaf, &key))
            return;
        std::lock_guard<std::mutex> lock(committedMutex_);
        createdSymlinks_[std::move(key)] = relativeTarget;
    }

    // A later regular file / hard link committed at the same leaf replaced the recorded
    // symlink, so the trust record must not outlive it (otherwise a chain could follow
    // the old target while the path now names an ordinary file). Called only after the
    // replacement was actually published; a failed item keeps the old link and record.
    void ForgetCreatedSymlink(HANDLE parentHandle, const std::wstring& leaf)
    {
        std::wstring key;
        if (!MakeParentLeafKey(parentHandle, leaf, &key))
            return;
        std::lock_guard<std::mutex> lock(committedMutex_);
        createdSymlinks_.erase(key);
    }

    void ForgetCreatedSymlinkForPath(const std::wstring& absolutePath)
    {
        const std::wstring parent = ParentDirectory(absolutePath);
        const std::wstring leaf = LeafName(absolutePath);
        if (parent.empty() || leaf.empty())
            return;
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        HRESULT guardError = S_OK;
        if (!GuardDirectory(parent, false, &parentHandle, &guardError))
            return;
        ForgetCreatedSymlink(parentHandle, leaf);
    }

    bool TryGetCreatedSymlinkTarget(
        HANDLE parentHandle, const std::wstring& leaf, std::wstring* outRelativeTarget) const
    {
        std::wstring key;
        if (!MakeParentLeafKey(parentHandle, leaf, &key))
            return false;
        std::lock_guard<std::mutex> lock(committedMutex_);
        const auto found = createdSymlinks_.find(key);
        if (found == createdSymlinks_.end())
            return false;
        if (outRelativeTarget)
            *outRelativeTarget = found->second;
        return true;
    }

    // Shared overwrite/rename decision for TAR link entries. Mirrors the regular-file
    // policy (existing directories rejected, alias collisions rejected, overwrite
    // callback RENAME validated, ReplaceIfExists only when overwrite was authorized)
    // and returns the guarded parent handle for the chosen destination.
    HRESULT ResolveLinkDestination(
        const std::wstring& fullPath, const std::wstring& rel, const ItemMetadata& metadata,
        std::wstring* outChosenPath, bool* outReplaceAuthorized, bool* outSkip,
        bool* outRenamedFromCallback, HANDLE* outParentHandle)
    {
        *outChosenPath = fullPath;
        *outReplaceAuthorized = false;
        *outSkip = false;
        *outRenamedFromCallback = false;
        *outParentHandle = INVALID_HANDLE_VALUE;

        const std::wstring originalPath = fullPath;
        std::wstring chosenPath = fullPath;
        std::wstring chosenParent = ParentDirectory(chosenPath);
        HRESULT guardError = S_OK;
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        if (chosenParent.empty() ||
            !GuardDirectory(chosenParent, true, &parentHandle, &guardError)) {
            return FailItem(
                guardError,
                L"Could not safely access parent directory for link '%s' (junction/symbolic link or access error)",
                fullPath.c_str());
        }

        WIN32_FILE_ATTRIBUTE_DATA existing{};
        const bool exists = FileExistsAt(chosenPath, &existing);
        bool replaceAuthorized = false;
        bool renamedFromCallback = false;
        if (exists) {
            if (existing.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
                return FailItem(
                    HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS),
                    L"Cannot overwrite directory with link '%s'", chosenPath.c_str());
            }
            if (IsCommittedAliasCollision(chosenPath, hz::FoldUnicodeCase(rel))) {
                return FailItem(
                    HRESULT_FROM_WIN32(ERROR_DUP_NAME),
                    L"Different archive entries resolve to the same NTFS file (for example through an 8.3 short-name alias): '%s' and '%s'",
                    rel.c_str(), chosenPath.c_str());
            }
            int32_t action = HZ_OW_OVERWRITE;
            if (skipAll_)
                action = HZ_OW_SKIP_ALL;
            else if (!overwriteAll_ && overwriteCb_) {
                wchar_t renameBuffer[kMaxRenameChars]{};
                const uint64_t existSize =
                    (static_cast<uint64_t>(existing.nFileSizeHigh) << 32) |
                    existing.nFileSizeLow;
                const int64_t existTime = static_cast<int64_t>(
                    (static_cast<uint64_t>(existing.ftLastWriteTime.dwHighDateTime) << 32) |
                    existing.ftLastWriteTime.dwLowDateTime);
                const int64_t newTime = metadata.hasWrite
                    ? static_cast<int64_t>(
                          (static_cast<uint64_t>(metadata.write.dwHighDateTime) << 32) |
                          metadata.write.dwLowDateTime)
                    : 0;
                action = overwriteCb_(
                    userData_, chosenPath.c_str(), existSize, existTime, 0, newTime,
                    renameBuffer, kMaxRenameChars);
                renameBuffer[kMaxRenameChars - 1] = L'\0';
                if (action == HZ_OW_RENAME) {
                    if (!renameBuffer[0]) {
                        return FailItem(
                            E_INVALIDARG,
                            L"Overwrite callback returned RENAME without a destination path");
                    }
                    const std::wstring renameLeaf = LeafName(renameBuffer);
                    const wchar_t* leafReason = nullptr;
                    if (!hz::ValidateArchivePathSegment(renameLeaf, &leafReason)) {
                        return FailItem(
                            E_INVALIDARG,
                            L"Overwrite callback returned an unsafe rename destination '%s' (%s)",
                            renameBuffer, leafReason ? leafReason : L"invalid file name");
                    }
                    chosenPath = GetFullPathString(renameBuffer);
                    if (chosenPath.empty()) {
                        return FailItem(
                            E_FAIL, L"Rename destination '%s' is invalid", renameBuffer);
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
            if (action == HZ_OW_SKIP || action == HZ_OW_SKIP_ALL ||
                action == HZ_OW_OVERWRITE || action == HZ_OW_OVERWRITE_ALL) {
                RememberExistingPathOwner(chosenPath, hz::FoldUnicodeCase(rel));
            } else if (action == HZ_OW_RENAME) {
                RememberExistingPathOwner(originalPath, hz::FoldUnicodeCase(rel));
            }
            if (action == HZ_OW_CANCEL)
                return E_ABORT;
            if (action == HZ_OW_SKIP) {
                *outSkip = true;
                *outParentHandle = parentHandle;
                return S_OK;
            }
            if (action != HZ_OW_OVERWRITE && action != HZ_OW_RENAME) {
                return FailItem(
                    E_INVALIDARG,
                    L"Overwrite callback returned unknown action %d", action);
            }
            replaceAuthorized = action == HZ_OW_OVERWRITE;
            renamedFromCallback = action == HZ_OW_RENAME;
        }

        const std::wstring finalParent = ParentDirectory(chosenPath);
        if (finalParent.empty()) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Could not resolve parent directory for '%s'", chosenPath.c_str());
        }
        if (!EqualsNoCase(finalParent, chosenParent) ||
            parentHandle == INVALID_HANDLE_VALUE) {
            guardError = S_OK;
            if (!GuardDirectory(finalParent, true, &parentHandle, &guardError)) {
                return FailItem(
                    guardError,
                    L"Could not safely access parent directory for '%s' (junction/symbolic link or access error)",
                    chosenPath.c_str());
            }
        }
        *outChosenPath = chosenPath;
        *outReplaceAuthorized = replaceAuthorized;
        *outRenamedFromCallback = renamedFromCallback;
        *outParentHandle = parentHandle;
        return S_OK;
    }

    // Pure path validation shared by Test() and Extract() for a TAR link item. It reads
    // nothing from disk. For a symbolic link it applies the lexical confinement rules
    // (absolute/colon/ADS targets, invalid segments, `..` above the extraction root,
    // self-reference); for a hard link it sanitises the target with the same rules as
    // an entry path and rejects self-reference. Existence/ownership of hard-link targets
    // and the actual-object check of symbolic-link targets happen only in Extract().
    HRESULT ValidateLinkTargetLexical(
        const std::wstring& rel, const LinkProperties& links,
        std::wstring* outHardTargetRel = nullptr)
    {
        if (links.hasSym && links.hasHard) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_BAD_FORMAT),
                L"Archive entry '%s' declares both a symbolic link and a hard link target",
                rel.c_str());
        }
        if (links.hasSym) {
            std::wstring canonicalTarget;
            const wchar_t* reason = nullptr;
            if (!ResolveSafeSymlinkTarget(rel, links.symTarget, &canonicalTarget, &reason)) {
                return FailItem(
                    HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                    L"Refusing unsafe symbolic link target '%s' for '%s' (%s)",
                    links.symTarget.c_str(), rel.c_str(),
                    reason ? reason : L"invalid target");
            }
            return S_OK;
        }
        std::wstring targetRel;
        bool skippedTarget = false;
        if (!SanitizeEntryPath(
                links.hardTarget, strip_, singleFolder_, &targetRel, &skippedTarget) ||
            skippedTarget || targetRel.empty()) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Refusing unsafe hard link target '%s' for '%s'",
                links.hardTarget.c_str(), rel.c_str());
        }
        if (EqualsNoCase(targetRel, rel)) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Hard link '%s' cannot target itself", rel.c_str());
        }
        if (outHardTargetRel)
            *outHardTargetRel = std::move(targetRel);
        return S_OK;
    }

    HRESULT TryExtractLinkItem(
        const std::wstring& rel, const std::wstring& fullPath,
        const std::wstring& destBase, const ItemMetadata& metadata,
        const LinkProperties& links, const std::wstring& hardTargetRel,
        bool* outHandled)
    {
        *outHandled = true;
        return links.hasSym
            ? ExtractSymLinkItem(rel, fullPath, destBase, metadata, links.symTarget)
            : ExtractHardLinkItem(
                  rel, fullPath, destBase, metadata, hardTargetRel);
    }

    // Resolves a symbolic-link target against the real filesystem and pins what it
    // finds (SEC-02). The lexical resolver already confined the target path to the
    // extraction root; this walk proves that every ancestor directory, and the final
    // object, is reached WITHOUT a pre-existing reparse point:
    //   * the target's parent chain is opened component-by-component from the volume
    //     root with GuardDirectory (plain directories only, share mode without DELETE);
    //   * a directory target is validated by GuardDirectory on the full target path and
    //     stays pinned in the guarded cache;
    //   * a regular-file target is opened relative to the guarded parent with
    //     OBJ_DONT_REPARSE + FILE_OPEN_REPARSE_POINT and WITHOUT FILE_SHARE_DELETE, so
    //     the leaf cannot be renamed or replaced while the link is created.
    // A target that does not exist is rejected too (dangling links are not created).
    //
    // Chains of symbolic links published earlier by THIS extraction are legitimate: when
    // the final object of a hop is a link recorded in createdSymlinks_, the walk first
    // re-opens that leaf without following it and re-reads its actual reparse data; only
    // when the object is still a relative symlink carrying exactly the recorded target
    // does it follow that target (relative to the link's own directory) while holding the
    // no-follow handle pinned until the new link is published. A hop that was locally
    // replaced by another link/junction therefore fails verification and falls through to
    // the plain-object checks, which reject it; a hop replaced by an ordinary file is
    // validated as that file. Every hop must still resolve inside the extraction root, the
    // number of hops is bounded and a repeated path is treated as a cycle. A symbolic link
    // that already existed (or was created by anything else) has no trust record and falls
    // through to the plain-object checks, which reject it.
    HRESULT PinSymlinkTarget(
        const std::wstring& targetAbs, const std::wstring& destBase,
        const std::wstring& linkPath,
        SymlinkTargetPin* pin)
    {
        constexpr uint32_t kMaxTrustedSymlinkHops = 32;
        pin->Reset();
        std::wstring current = targetAbs;
        const std::wstring foldedLinkPath = hz::FoldUnicodeCase(linkPath);
        std::vector<std::wstring> visited;
        visited.reserve(kMaxTrustedSymlinkHops + 1);
        for (uint32_t hop = 0;; ++hop) {
            if (current.empty() || !IsWithinExtractionRoot(current, destBase))
                return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
            const std::wstring foldedCurrent = hz::FoldUnicodeCase(current);
            // A chain that reaches the link currently being created would make the new
            // link point (directly or through trusted hops) at itself. Refuse it, so the
            // trusted-link graph stays acyclic even when an entry overwrites the plain
            // file that an earlier link in the chain resolves to.
            if (!foldedLinkPath.empty() && foldedCurrent == foldedLinkPath)
                return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
            visited.push_back(foldedCurrent);
            const std::wstring targetParent = ParentDirectory(current);
            const std::wstring targetLeaf = LeafName(current);
            if (targetParent.empty() || targetLeaf.empty() ||
                targetLeaf == L"." || targetLeaf == L"..")
                return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
            HANDLE targetParentHandle = INVALID_HANDLE_VALUE;
            HRESULT guardError = S_OK;
            if (!GuardDirectory(targetParent, false, &targetParentHandle, &guardError))
                return FAILED(guardError) ? guardError : HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND);

            // A symbolic link published and validated by this extraction may be followed
            // through its recorded target - but only after re-reading the ACTUAL reparse
            // object through a no-follow handle (pinned without FILE_SHARE_DELETE) and
            // confirming it is still a relative symlink carrying exactly that recorded
            // target. A local process that swapped the hop for a different link (for
            // example one pointing outside the extraction root), for a junction or for a
            // plain file is not followed through the stale record: verification fails and
            // the plain-object checks below decide (they reject any reparse point; a
            // plain file/directory is validated as itself).
            std::wstring trustedTarget;
            if (TryGetCreatedSymlinkTarget(targetParentHandle, targetLeaf, &trustedTarget)) {
                HANDLE hopHandle = INVALID_HANDLE_VALUE;
                const HRESULT hopOpenHr = OpenLeafObjectRelative(
                    targetParentHandle, targetLeaf, FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE, &hopHandle);
                if (SUCCEEDED(hopOpenHr) &&
                    HopIsRecordedRelativeSymlink(hopHandle, trustedTarget)) {
                    if (hop >= kMaxTrustedSymlinkHops) {
                        ::CloseHandle(hopHandle);
                        return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
                    }
                    const std::wstring next =
                        GetFullPathString(targetParent + L"\\" + trustedTarget);
                    if (next.empty()) {
                        ::CloseHandle(hopHandle);
                        return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
                    }
                    const std::wstring foldedNext = hz::FoldUnicodeCase(next);
                    for (const auto& seen : visited) {
                        if (seen == foldedNext) {
                            ::CloseHandle(hopHandle);
                            return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
                        }
                    }
                    // Keep the verified hop name pinned (no DELETE share) until the new
                    // link has been published; SymlinkTargetPin closes it on every exit.
                    pin->hopHandles.push_back(
                        SymlinkTargetPin::HopPin{hopHandle, trustedTarget});
                    current = next;
                    continue;
                }
                if (hopHandle != INVALID_HANDLE_VALUE)
                    ::CloseHandle(hopHandle);
                // Not the recorded symlink any more: fall through to the plain checks.
            }

            // Inspect the final object through the already-validated parent handle with a
            // no-follow open BEFORE any further GuardDirectory call: GuardDirectory may have
            // to reopen/replace cached ancestors (volatile synthetic identities on
            // FAT/exFAT), which can close handles it returned earlier in the same walk.
            HANDLE leaf = INVALID_HANDLE_VALUE;
            const HRESULT leafHr = OpenLeafObjectRelative(
                targetParentHandle, targetLeaf, FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, &leaf);
            if (SUCCEEDED(leafHr)) {
                FILE_ATTRIBUTE_TAG_INFO leafTag{};
                if (!::GetFileInformationByHandleEx(leaf, FileAttributeTagInfo, &leafTag, sizeof(leafTag))) {
                    const DWORD error = ::GetLastError();
                    ::CloseHandle(leaf);
                    return HRESULT_FROM_WIN32(error);
                }
                if ((leafTag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
                    // A reparse point that is not the recorded symlink of this extraction
                    // (the trusted case above either followed it or failed verification and
                    // fell through). Pre-existing/foreign links are never followed.
                    ::CloseHandle(leaf);
                    return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
                }
                if ((leafTag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) {
                    // Plain regular file: the no-follow handle is already pinned without
                    // FILE_SHARE_DELETE and stays open until the new link is published.
                    pin->isDirectory = false;
                    pin->fileHandle = leaf;
                    return S_OK;
                }
                // Plain directory: close the inspection handle and let GuardDirectory below
                // validate the full path as a plain directory and return its cache pin.
                ::CloseHandle(leaf);
            }
            // Directory target (OpenLeafObjectRelative cannot open a directory as a generic
            // object without backup intent, so leafHr may be a plain directory error), or a
            // leaf that could not be opened as a general object at all. GuardDirectory
            // validates the full path as a plain directory (rejecting reparse points).
            // targetParentHandle is not used after this point because this walk may close
            // the handle it previously returned.
            HANDLE targetDirectory = INVALID_HANDLE_VALUE;
            HRESULT directoryError = S_OK;
            if (GuardDirectory(current, false, &targetDirectory, &directoryError)) {
                pin->isDirectory = true;
                pin->dirHandle = targetDirectory;
                return S_OK;
            }
            if (FAILED(leafHr))
                return leafHr; // preserve the original failure (e.g. missing target)
            return FAILED(directoryError) ? directoryError : HRESULT_FROM_WIN32(ERROR_DIRECTORY);
        }
    }

    HRESULT ExtractSymLinkItem(
        const std::wstring& rel, const std::wstring& fullPath, const std::wstring& destBase,
        const ItemMetadata& metadata, const std::wstring& rawTarget)
    {
        std::wstring canonicalTarget;
        const wchar_t* reason = nullptr;
        if (!ResolveSafeSymlinkTarget(rel, rawTarget, &canonicalTarget, &reason)) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Refusing unsafe symbolic link target '%s' for '%s' (%s)",
                rawTarget.c_str(), rel.c_str(), reason ? reason : L"invalid target");
        }
        std::wstring chosenPath;
        bool replaceAuthorized = false;
        bool skip = false;
        bool renamedFromCallback = false;
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        HRESULT hr = ResolveLinkDestination(
            fullPath, rel, metadata, &chosenPath, &replaceAuthorized, &skip,
            &renamedFromCallback, &parentHandle);
        if (FAILED(hr))
            return hr;
        if (skip)
            return S_OK;

        // A symbolic link's relative target is resolved against the link's own
        // directory; a callback-chosen RENAME into a different directory would change
        // its meaning, so refuse that case instead of silently retargeting the link.
        if (!EqualsNoCase(ParentDirectory(fullPath), ParentDirectory(chosenPath))) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Refusing to rename symbolic link '%s' into a different directory", rel.c_str());
        }
        const std::wstring finalLeaf = LeafName(chosenPath);
        if (finalLeaf.empty()) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Destination '%s' does not name a link", chosenPath.c_str());
        }
        // Resolving the target chain may open more directories than the guarded cache
        // holds. Pin the link's own guarded parent handle (RAII, cleared on every return)
        // so it cannot be evicted/closed before the temporary link is created relative to
        // it and promoted.
        ActiveParentPin activeParent(this, parentHandle);

        // Lexical confinement is not enough on its own: an existing symbolic link,
        // junction or mount point inside the destination would redirect the new link
        // to a target outside the extraction root when Windows resolves it. Resolve
        // the canonical target against the real filesystem and pin the plain object it
        // lands on until the link has been created (SEC-02).
        const std::wstring linkDirectory = ParentDirectory(fullPath);
        const std::wstring targetAbs =
            GetFullPathString(linkDirectory + L"\\" + canonicalTarget);
        if (targetAbs.empty() || !IsWithinExtractionRoot(targetAbs, destBase)) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Refusing unsafe symbolic link target '%s' for '%s' (target leaves the extraction root)",
                rawTarget.c_str(), rel.c_str());
        }
        SymlinkTargetPin targetPin;
        HRESULT pinHr = PinSymlinkTarget(targetAbs, destBase, chosenPath, &targetPin);
        if (FAILED(pinHr)) {
            return FailItem(
                FAILED(pinHr) ? pinHr : E_FAIL,
                L"Refusing symbolic link '%s': target '%s' does not resolve to an existing plain file or directory inside the extraction root without untrusted reparse points (%s)",
                rel.c_str(), rawTarget.c_str(), FormatHResult(pinHr).c_str());
        }

        ScopedTempHandle linkHandle;
        HRESULT createHr = E_FAIL;
        for (uint32_t attempt = 0; attempt < 64 && linkHandle.handle == INVALID_HANDLE_VALUE; ++attempt) {
            std::wstring randomHex;
            if (!hz::GenerateRandomHex(&randomHex, 32)) {
                return FailItem(
                    E_FAIL, L"Could not generate a random temporary name for '%s'", rel.c_str());
            }
            const std::wstring tempLeaf = L"hz-lnk-" +
                std::to_wstring(::GetCurrentProcessId()) + L"-" +
                std::to_wstring(++nextTempId_) + L"-" + randomHex + L".tmp";
            createHr = CreateSymbolicLinkHandleRelative(parentHandle, tempLeaf, canonicalTarget, &linkHandle.handle);
            if (SUCCEEDED(createHr) && linkHandle.handle != INVALID_HANDLE_VALUE)
                break;
            const bool tempAlreadyExists =
                createHr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
                createHr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS);
            if (!tempAlreadyExists)
                break;
        }
        if (FAILED(createHr) || linkHandle.handle == INVALID_HANDLE_VALUE) {
            const HRESULT failure = FAILED(createHr) ? createHr : E_FAIL;
            if (failure == HRESULT_FROM_WIN32(ERROR_PRIVILEGE_NOT_HELD)) {
                return FailItem(
                    failure,
                    L"Could not create symbolic link '%s': creating symbolic links requires Developer Mode or the SeCreateSymbolicLinkPrivilege",
                    rel.c_str());
            }
            return FailItem(
                failure, L"Could not create symbolic link '%s' (%s)",
                rel.c_str(), FormatHResult(failure).c_str());
        }
        // Last-moment recheck through the pinned handles: an in-place
        // FSCTL_SET_REPARSE_POINT conversion does not need rename/delete access and is
        // therefore not blocked by the share modes. The final target must still be a plain
        // object of the expected kind and every trusted hop must still carry exactly the
        // recorded relative target. Refuse to publish if anything changed.
        if (!targetPin.StillPlain() || !targetPin.HopsUnchanged()) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE),
                L"Refusing symbolic link '%s': its target or a trusted chain hop changed while the link was being created",
                rel.c_str());
        }
        HRESULT promoteHr = RenameOutFileStreamHandle(
            linkHandle.handle, parentHandle, finalLeaf, replaceAuthorized, false);
        if (FAILED(promoteHr) && replaceAuthorized &&
            promoteHr == HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED)) {
            bool cleared = false;
            const HRESULT clearHr = SetReadOnlyAttributeRelative(parentHandle, finalLeaf, false, &cleared);
            if (SUCCEEDED(clearHr) && cleared)
                promoteHr = RenameOutFileStreamHandle(linkHandle.handle, parentHandle, finalLeaf, true, false);
        }
        if (FAILED(promoteHr)) {
            return FailItem(
                promoteHr, L"Could not publish symbolic link '%s' (%s)",
                rel.c_str(), FormatHResult(promoteHr).c_str());
        }
        // The temp name is now the published final name; a later allocation failure must
        // only close the handle, never delete the published link (ENG-05).
        linkHandle.MarkPublished();
        const std::wstring ownerKey =
            ComputeCommittedOwnerKey(chosenPath, destBase, rel, renamedFromCallback);
        RememberCommittedPathKey(parentHandle, finalLeaf, ownerKey);
        // This link was validated against its actual target and successfully published:
        // record its normalised relative target so later link entries of this same
        // extraction may point at it (a trusted chain). The record is keyed by the link
        // object's own resolved path and replaced/removed if a later item overwrites it.
        RememberCreatedSymlink(parentHandle, finalLeaf, canonicalTarget);
        return S_OK;
    }

    HRESULT ExtractHardLinkItem(
        const std::wstring& rel, const std::wstring& fullPath, const std::wstring& destBase,
        const ItemMetadata& metadata, const std::wstring& targetRel)
    {
        // `targetRel` was sanitised by ValidateLinkTargetLexical (shared with Test()).
        const std::wstring targetPath =
            destBase.empty() ? targetRel : (destBase + L"\\" + targetRel);
        std::wstring chosenPath;
        bool replaceAuthorized = false;
        bool skip = false;
        bool renamedFromCallback = false;
        HANDLE parentHandle = INVALID_HANDLE_VALUE;
        HRESULT hr = ResolveLinkDestination(
            fullPath, rel, metadata, &chosenPath, &replaceAuthorized, &skip,
            &renamedFromCallback, &parentHandle);
        if (FAILED(hr))
            return hr;
        if (skip)
            return S_OK;
        const std::wstring finalLeaf = LeafName(chosenPath);
        if (finalLeaf.empty()) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
                L"Destination '%s' does not name a link", chosenPath.c_str());
        }

        // Keep parentHandle alive while the target's guarded chain is resolved and the
        // temporary link is created/promoted relative to it (the directory-handle LRU
        // eviction skips the in-flight parent handle). RAII clears it on every return.
        ActiveParentPin activeParent(this, parentHandle);
        const std::wstring targetParentPath = ParentDirectory(targetPath);
        HANDLE targetParentHandle = INVALID_HANDLE_VALUE;
        HRESULT guardError = S_OK;
        if (targetParentPath.empty() ||
            !GuardDirectory(targetParentPath, false, &targetParentHandle, &guardError)) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND),
                L"Hard link target '%s' for '%s' was not found in the extracted tree",
                targetRel.c_str(), rel.c_str());
        }
        ScopedHandle targetHandle;
        hr = OpenRegularFileRelativeValidated(
            targetParentHandle, LeafName(targetPath), FILE_READ_ATTRIBUTES | SYNCHRONIZE,
            &targetHandle.handle);
        if (FAILED(hr)) {
            return FailItem(
                hr, L"Hard link target '%s' for '%s' is not a regular extracted file",
                targetRel.c_str(), rel.c_str());
        }
        // Ownership (SEC-03): the target must be a plain regular file that THIS
        // extraction created or linked earlier. An arbitrary pre-existing object (for
        // example a read-only sentinel in the destination) is never bound into the
        // archive's link graph, so a later overwrite of the alias cannot touch that
        // object's inode or its attributes at all.
        if (!IsOwnedFileIdentity(targetHandle.handle)) {
            return FailItem(
                HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED),
                L"Hard link target '%s' for '%s' was not created by this extraction; "
                L"pre-existing files cannot be hard-linked",
                targetRel.c_str(), rel.c_str());
        }

        HRESULT result = S_OK;
        ScopedTempHandle tempLinkHandle;
        for (uint32_t attempt = 0; attempt < 64 && tempLinkHandle.handle == INVALID_HANDLE_VALUE; ++attempt) {
            std::wstring randomHex;
            if (!hz::GenerateRandomHex(&randomHex, 32)) {
                result = FailItem(
                    E_FAIL, L"Could not generate a random temporary name for '%s'", rel.c_str());
                break;
            }
            const std::wstring tempLeaf = L"hz-lnk-" +
                std::to_wstring(::GetCurrentProcessId()) + L"-" +
                std::to_wstring(++nextTempId_) + L"-" + randomHex + L".tmp";
            hr = SetHardLinkRelative(targetHandle.handle, parentHandle, tempLeaf, false);
            if (SUCCEEDED(hr)) {
                if (HardLinkTempOpenFailureInjected()) {
                    // Test-only fault injection (see HardLinkTempOpenFailureInjected).
                    hr = HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED);
                } else {
                    hr = OpenRegularFileRelativeValidated(
                        parentHandle, tempLeaf, DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                        &tempLinkHandle.handle);
                }
                if (FAILED(hr)) {
                    // CORE-05: the temporary link exists, but no validating handle was
                    // obtained. Roll the random temporary name back through the
                    // verified parent handle (never through a re-resolved path) so no
                    // handle-less temp name is left in the destination.
                    const HRESULT cleanupHr =
                        DeleteRegularFileRelative(parentHandle, tempLeaf);
                    result = FailItem(
                        hr, L"Could not open temporary hard link for '%s' (%s)%s",
                        rel.c_str(), FormatHResult(hr).c_str(),
                        SUCCEEDED(cleanupHr) ? L"" : L" (temporary link cleanup failed)");
                }
                break;
            }
            const bool tempAlreadyExists =
                hr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
                hr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS);
            if (!tempAlreadyExists)
                break;
        }
        if (SUCCEEDED(result) && tempLinkHandle.handle == INVALID_HANDLE_VALUE) {
            const HRESULT failure = FAILED(hr) ? hr : E_FAIL;
            result = FailItem(
                failure, L"Could not create hard link '%s' (%s)",
                rel.c_str(), FormatHResult(failure).c_str());
        }
        if (SUCCEEDED(result)) {
            HRESULT promoteHr = RenameOutFileStreamHandle(
                tempLinkHandle.handle, parentHandle, finalLeaf, replaceAuthorized, false);
            if (FAILED(promoteHr) && replaceAuthorized &&
                promoteHr == HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED)) {
                bool cleared = false;
                const HRESULT clearHr = SetReadOnlyAttributeRelative(parentHandle, finalLeaf, false, &cleared);
                if (SUCCEEDED(clearHr) && cleared)
                    promoteHr = RenameOutFileStreamHandle(tempLinkHandle.handle, parentHandle, finalLeaf, true, false);
            }
            if (FAILED(promoteHr)) {
                result = FailItem(
                    promoteHr, L"Could not publish hard link '%s' (%s)",
                    rel.c_str(), FormatHResult(promoteHr).c_str());
            } else {
                // The temp name is now the published final name; a later allocation
                // failure must only close the handle, never delete the link (ENG-05).
                tempLinkHandle.MarkPublished();
                // A hard link published over a previously trusted symlink name is an
                // ordinary file now; the old symlink record must not survive.
                ForgetCreatedSymlink(parentHandle, finalLeaf);
                // The published hard link is a regular file owned by this extraction
                // (same inode as its target); record it so later hard-link entries may
                // target it as well.
                RememberOwnedFileIdentity(tempLinkHandle.handle);
                const std::wstring ownerKey =
                    ComputeCommittedOwnerKey(chosenPath, destBase, rel, renamedFromCallback);
                RememberCommittedPathKey(parentHandle, finalLeaf, ownerKey);
            }
        }
        return result;
    }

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
            // Never keep modifying directory attributes/timestamps after cancellation: the
            // items may have been queued before a control-flag abort, and a cancelled
            // extraction must stop mutating the output (also re-checked between entries in
            // case cancellation arrives while this deferred pass is running).
            if (FAILED(PollControl(control_)))
                break;
            // Reopen the guarded chain component-by-component (validating every
            // component is not a reparse point); the returned handle is valid for
            // this iteration and protected from cache eviction while in use.
            HANDLE handle = INVALID_HANDLE_VALUE;
            HRESULT guardError = S_OK;
            if (!GuardDirectory(entry.path, false, &handle, &guardError)) {
                RecordFailure(
                    guardError,
                    L"Could not reopen directory for metadata (" +
                        FormatHResult(guardError) + L")",
                    entry.display);
                continue;
            }
            // ApplyItemMetadataHandle re-reads FileAttributeTagInfo first, so a
            // directory converted in place to a junction is rejected instead of
            // written through.
            const HRESULT hr = ApplyItemMetadataHandle(handle, true, entry.metadata);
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
    struct HeldDirectoryCacheEntry
    {
        HANDLE handle = INVALID_HANDLE_VALUE;
        std::list<std::wstring>::iterator lruIt;
        FileIdentity identity;
        FileIdentity parentIdentity;
    };

    void RememberHeldDirectory(
        const std::wstring& path, HANDLE handle,
        const FileIdentity& identity, const FileIdentity& parentIdentity,
        bool isRoot = false)
    {
        // The cache only owns the handle after a successful insertion; until then the
        // RAII guard closes it on every allocation failure (ENG-05).
        ScopedHandle owned;
        owned.handle = handle;
        const std::wstring key = hz::FoldUnicodeCase(path);
        auto found = heldCache_.find(key);
        if (found != heldCache_.end()) {
            if (found->second.handle != INVALID_HANDLE_VALUE && found->second.handle != handle) {
                if (found->second.handle == currentParentHandle_) {
                    // A guarded walk in progress has pinned this exact handle (ActiveParentPin
                    // or the in-flight item). Never close it here: keep it open and defer the
                    // close until the pin is released, otherwise the caller would continue
                    // with a closed (and possibly recycled) handle. The replacement handle is
                    // stored for the key immediately below so later lookups use it.
                    deferredDirectoryHandles_.push_back(found->second.handle);
                } else {
                    ::CloseHandle(found->second.handle);
                }
            }
            found->second.handle = owned.Release();
            found->second.identity = identity;
            found->second.parentIdentity = parentIdentity;
            heldLru_.splice(heldLru_.begin(), heldLru_, found->second.lruIt);
            found->second.lruIt = heldLru_.begin();
            return;
        }
        heldLru_.push_front(key);
        try {
            heldCache_.emplace(key, HeldDirectoryCacheEntry{handle, heldLru_.begin(), identity, parentIdentity});
        } catch (...) {
            heldLru_.pop_front();
            throw;
        }
        owned.Release();
        if (isRoot)
            rootKey_ = key;
        EvictHeldDirectories();
    }

    HeldDirectoryCacheEntry* FindHeldDirectory(const std::wstring& path)
    {
        const std::wstring key = hz::FoldUnicodeCase(path);
        const auto found = heldCache_.find(key);
        if (found == heldCache_.end())
            return nullptr;
        heldLru_.splice(heldLru_.begin(), heldLru_, found->second.lruIt);
        found->second.lruIt = heldLru_.begin();
        return &found->second;
    }

    void EvictHeldDirectories()
    {
        while (heldCache_.size() > kDirectoryHandleCacheSize) {
            bool evicted = false;
            for (auto rit = heldLru_.rbegin(); rit != heldLru_.rend(); ++rit) {
                const std::wstring key = *rit;
                if (key == rootKey_)
                    continue;
                const auto found = heldCache_.find(key);
                if (found == heldCache_.end())
                    continue;
                // Never close the handle the in-flight item is about to use.
                if (found->second.handle == currentParentHandle_)
                    continue;
                const auto lruIt = found->second.lruIt;
                const HANDLE handle = found->second.handle;
                heldCache_.erase(found);
                heldLru_.erase(lruIt);
                if (handle != INVALID_HANDLE_VALUE)
                    ::CloseHandle(handle);
                evicted = true;
                break;
            }
            if (!evicted)
                break;
        }
        // Handles displaced from their key while pinned are not part of heldCache_ any
        // more; close any whose pin has been released in the meantime.
        ReapDeferredDirectoryHandles();
    }

    // Called by BudgetedOutStream before each underlying write: the item's charge is
    // max(declared size, actually written bytes), so writes beyond a forged/unknown
    // declared size are charged against the projected remaining budget and rejected
    // (fail-closed, before touching the disk) once the budget is exhausted.
    HRESULT AllowWriteBytes(uint64_t bytes) override
    {
        if (!currentBudgetCharged_ || bytes == 0)
            return S_OK;
        if (bytes <= UINT64_MAX - currentActualWrittenBytes_) {
            const uint64_t newActual = currentActualWrittenBytes_ + bytes;
            if (newActual <= currentBudgetChargedBytes_)
                return S_OK;
            const uint64_t extra = newActual - currentBudgetChargedBytes_;
            if (extra <= projectedAvailableBytes_)
                return S_OK;
        }
        if (!currentBudgetFailureRecorded_) {
            currentBudgetFailureRecorded_ = true;
            std::wstring display;
            {
                std::lock_guard<std::mutex> lock(progressMutex_);
                display = currentDisplayPath_;
            }
            RecordFailure(
                HRESULT_FROM_WIN32(ERROR_DISK_FULL),
                L"Extracted data exceeds available disk space for '" + display + L"'",
                display);
        }
        return HRESULT_FROM_WIN32(ERROR_DISK_FULL);
    }

    // Called by BudgetedOutStream after the underlying write succeeded: commits the
    // actually written bytes and deducts any amount beyond the declared reservation.
    void CommitWrittenBytes(uint64_t bytes) override
    {
        if (!currentBudgetCharged_ || bytes == 0)
            return;
        currentActualWrittenBytes_ = bytes > UINT64_MAX - currentActualWrittenBytes_
            ? UINT64_MAX
            : currentActualWrittenBytes_ + bytes;
        if (currentActualWrittenBytes_ > currentBudgetChargedBytes_) {
            const uint64_t extra = currentActualWrittenBytes_ - currentBudgetChargedBytes_;
            projectedAvailableBytes_ = extra >= projectedAvailableBytes_
                ? 0
                : projectedAvailableBytes_ - extra;
            currentBudgetChargedBytes_ = currentActualWrittenBytes_;
        }
    }

    // Marks the current temporary file for deletion through the handle that owns
    // it (FileDispositionInfo) and releases the stream. Cleanup never re-resolves
    // a path, so a junction cannot redirect the delete.
    // Returns a GetStream-time disk budget charge when the item is not committed (failed
    // decode/CRC, failed temp creation, failed rename or aborted extraction).
    void RefundCurrentBudget() noexcept
    {
        if (!currentBudgetCharged_)
            return;
        if (projectedAvailableBytes_ <= UINT64_MAX - currentBudgetChargedBytes_)
            projectedAvailableBytes_ += currentBudgetChargedBytes_;
        projectedAvailableBytes_ = projectedAvailableBytes_ >= currentBudgetCreditedBytes_
            ? projectedAvailableBytes_ - currentBudgetCreditedBytes_
            : 0;
        currentBudgetCharged_ = false;
        currentBudgetChargedBytes_ = 0;
        currentBudgetCreditedBytes_ = 0;
        currentActualWrittenBytes_ = 0;
        currentBudgetFailureRecorded_ = false;
    }

    // Called just before the replacing rename, while the old-object pin is still open
    // (so the name cannot have been swapped for another object by anyone else). If the
    // pinned object is no longer a sole-link plain regular file whose reclaimable
    // allocation equals the credited amount (min(AllocationSize, EndOfFile)) - for
    // example an external hard link appeared after the probe, the file was converted in
    // place to a reparse point, resized, or became sparse/compressed - revoke the credit
    // from the projection so it can never be reused for blocks that are not freed.
    void ConfirmReplacedTargetBeforeRename(HANDLE replacedTargetHandle) noexcept
    {
        const uint64_t credited = currentBudgetCreditedBytes_;
        if (credited == 0)
            return;
        FILE_ATTRIBUTE_TAG_INFO tag{};
        FILE_STANDARD_INFO standard{};
        const bool stillSolePlainFile =
            ::GetFileInformationByHandleEx(
                replacedTargetHandle, FileAttributeTagInfo, &tag, sizeof(tag)) != FALSE &&
            ::GetFileInformationByHandleEx(
                replacedTargetHandle, FileStandardInfo, &standard, sizeof(standard)) != FALSE &&
            (tag.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) == 0 &&
            ReclaimableReplacementBytes(standard) == credited;
        if (!stillSolePlainFile) {
            projectedAvailableBytes_ = projectedAvailableBytes_ > credited
                ? projectedAvailableBytes_ - credited
                : 0;
            currentBudgetCreditedBytes_ = 0;
        }
    }

    void ClearReplacedTargetPin(HANDLE replacedTargetHandle)
    {
        std::lock_guard<std::mutex> lock(progressMutex_);
        if (currentReplacedTargetHandle_ == replacedTargetHandle)
            currentReplacedTargetHandle_ = INVALID_HANDLE_VALUE;
    }

    void DiscardCurrentTemp()
    {
        RefundCurrentBudget();
        HANDLE handle = INVALID_HANDLE_VALUE;
        bool pending = false;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            handle = currentFileHandle_;
            pending = currentHasPendingTemp_;
            currentHasPendingTemp_ = false;
        }
        if (pending && handle != INVALID_HANDLE_VALUE)
            DeleteFileByHandle(handle);
        ReleaseCurrentStream();
    }

    void MarkTempPublished()
    {
        std::lock_guard<std::mutex> lock(progressMutex_);
        currentHasPendingTemp_ = false;
    }

    // Records the detailed reason as the first callback error (so it survives
    // the generic "extract failed" wrapper in HZ_ExtractArchiveEx) and also sets
    // it as the engine's last error.
    HRESULT FailItem(HRESULT hr, const wchar_t* format, ...)
    {
        wchar_t buffer[1800];
        buffer[0] = L'\0';
        va_list args;
        va_start(args, format);
        _vsnwprintf_s(buffer, _countof(buffer), _TRUNCATE, format, args);
        va_end(args);
        const std::wstring text(buffer);
        RecordFailure(hr, text, std::wstring());
        return FailEngine(archive_->engine, hr, L"%s", text.c_str());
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
        HANDLE orphanedReplacedTargetHandle = INVALID_HANDLE_VALUE;
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            currentPathAbs_.clear();
            currentDisplayPath_.clear();
            currentIsDir_ = false;
            currentHasPendingTemp_ = false;
            currentReplaceAuthorized_ = false;
            currentRenamed_ = false;
            currentOwnerKey_.clear();
            currentMetadata_ = ItemMetadata{};
            currentFileHandle_ = INVALID_HANDLE_VALUE;
            currentParentHandle_ = INVALID_HANDLE_VALUE;
            orphanedReplacedTargetHandle = currentReplacedTargetHandle_;
            currentReplacedTargetHandle_ = INVALID_HANDLE_VALUE;
            // A committed item keeps its charge; DiscardCurrentTemp already refunded failed ones.
            currentBudgetCharged_ = false;
            currentBudgetChargedBytes_ = 0;
            currentBudgetCreditedBytes_ = 0;
            currentActualWrittenBytes_ = 0;
            currentBudgetFailureRecorded_ = false;
        }
        // A replaced-target pin is normally released explicitly at commit; this is the
        // safety net for an item abandoned between GetStream and SetOperationResult.
        if (orphanedReplacedTargetHandle != INVALID_HANDLE_VALUE)
            ::CloseHandle(orphanedReplacedTargetHandle);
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
    bool skipPathRules_ = false;
    const HZ_Control* control_ = nullptr;
    HZ_ProgressCallback progressCb_ = nullptr;
    HZ_PasswordCallback pwdCb_ = nullptr;
    HZ_OverwriteCallback overwriteCb_ = nullptr;
    void* userData_ = nullptr;
    HZ_FileCommittedCallback fileCommittedCb_ = nullptr;
    void* fileUserData_ = nullptr;
    std::list<std::wstring> heldLru_;
    std::unordered_map<std::wstring, HeldDirectoryCacheEntry> heldCache_;
    // Directory handles displaced from their cache key while they were pinned as the active
    // parent (see ReapDeferredDirectoryHandles); closed once the pin is released.
    std::vector<HANDLE> deferredDirectoryHandles_;
    std::wstring rootKey_;
    // Resolved final NTFS path -> logical archive key (both Unicode-case folded).
    std::unordered_map<std::wstring, std::wstring> committedPathOwners_;
    std::unordered_set<FileIdentity, FileIdentityHash> ownedFileIdentities_;
    // Symbolic links published by this extraction: resolved final path of the link
    // object -> normalised relative target stored in its reparse data. Used only to
    // validate chains of links created by this same operation (never pre-existing ones).
    std::unordered_map<std::wstring, std::wstring> createdSymlinks_;
    mutable std::mutex committedMutex_;

    uint64_t total_ = 0;
    uint64_t processedItems_ = 0;
    uint64_t projectedAvailableBytes_ = UINT64_MAX;
    uint64_t initialAvailableBytes_ = UINT64_MAX;
    uint64_t lastLiveAvailableBytes_ = UINT64_MAX;
    uint64_t lastFreeSpaceCheckTick_ = 0;
    static constexpr uint64_t kFreeSpaceCacheMs = 250;
    bool currentBudgetCharged_ = false;
    uint64_t currentBudgetChargedBytes_ = 0;
    uint64_t currentBudgetCreditedBytes_ = 0;
    uint64_t currentActualWrittenBytes_ = 0;
    bool currentBudgetFailureRecorded_ = false;
    uint64_t startedTick_ = 0;
    uint64_t lastTick_ = 0;
    mutable std::mutex progressMutex_;
    bool overwriteAll_ = false;
    bool skipAll_ = false;

    hz::IOutStream* currentStream_ = nullptr;
    HANDLE currentFileHandle_ = INVALID_HANDLE_VALUE;
    HANDLE currentParentHandle_ = INVALID_HANDLE_VALUE;
    // Pinned handle to the old object of an authorised overwrite while its size is
    // credited to the projected disk budget; closed after the rename is settled.
    HANDLE currentReplacedTargetHandle_ = INVALID_HANDLE_VALUE;
    std::wstring currentPathAbs_;
    bool currentHasPendingTemp_ = false;
    bool currentReplaceAuthorized_ = false;
    bool currentRenamed_ = false;
    std::wstring currentOwnerKey_;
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

} // namespace

extern "C" {

int32_t HZ_ExtractArchive(
    HZ_Archive* archive, const uint32_t* indices, uint32_t indexCount,
    const wchar_t* destDir, int32_t testOnly, int32_t stripSingleTopFolder,
    const HZ_Control* control, HZ_ProgressCallback progressCb,
    HZ_PasswordCallback pwdCb, HZ_OverwriteCallback overwriteCb, void* userData)
HZ_EXPORT_TRY
{
    return HZ_ExtractArchiveEx(
        archive, indices, indexCount, destDir, testOnly, stripSingleTopFolder,
        control, progressCb, pwdCb, overwriteCb, userData, nullptr, nullptr);
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_ExtractArchiveEx(
    HZ_Archive* archive, const uint32_t* indices, uint32_t indexCount,
    const wchar_t* destDir, int32_t testOnly, int32_t stripSingleTopFolder,
    const HZ_Control* control, HZ_ProgressCallback progressCb,
    HZ_PasswordCallback pwdCb, HZ_OverwriteCallback overwriteCb, void* userData,
    HZ_FileCommittedCallback fileCommittedCb, void* fileUserData)
HZ_EXPORT_TRY
{
    // Test-only identity regime (see g_forceSyntheticFileIdentityForTest), read once per
    // extraction so GetHandleIdentity stays a cheap in-memory check. Without the master
    // switch and the force variable this is always false.
    g_forceSyntheticFileIdentityForTest = TestForceSyntheticIdentityRequested();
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
    if (testOnly) {
        const HRESULT treeHr = ValidateTestPathTree(
            archive, selected, stripSingleTopFolder != 0, singleFolder);
        if (FAILED(treeHr))
            return treeHr;
    }
    auto* callback = new (std::nothrow) ExtractCallback(
        archive, destAbs, testOnly != 0, stripSingleTopFolder != 0,
        singleFolder, control, progressCb, pwdCb, overwriteCb, userData,
        fileCommittedCb, fileUserData);
    if (!callback)
        return E_OUTOFMEMORY;
    hz::ComPtr<hz::IArchiveExtractCallback> holder(callback);
    if (!testOnly) {
        // Create/open the destination chain component by component, each relative
        // to the previously validated directory handle. This also rejects a
        // destination root that is itself a junction/symlink.
        HANDLE rootHandle = INVALID_HANDLE_VALUE;
        HRESULT guardError = S_OK;
        if (!callback->GuardDirectory(destAbs, true, &rootHandle, &guardError)) {
            return FailEngine(
                archive->engine, guardError,
                L"Could not safely create destination directory '%s' (%s)",
                destAbs.c_str(), FormatHResult(guardError).c_str());
        }
        if (!callback->CaptureInitialDiskBudget()) {
            return FailEngine(
                archive->engine, HRESULT_FROM_WIN32(ERROR_DISK_FULL),
                L"Could not query available disk space for destination directory '%s'",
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

    // 7-Zip can return S_OK after a progress callback asked to abort (the cancel flag
    // is observed in SetTotal/SetCompleted, but the archive handler may finish its
    // current small pass without propagating that HRESULT). Honor the host's cancel
    // flag directly before applying deferred metadata or reporting success. Pause is
    // deliberately not polled here: the data pass is already over and must not block
    // forever on a pause flag the host may never resume after completion.
    auto controlCancelled = [control]() -> bool {
        return control && control->cancelFlag && *control->cancelFlag != 0;
    };
    bool extractionAborted = extractHr == E_ABORT || controlCancelled();

    // Directory timestamps/attributes are applied only now, after every child item has
    // been created, so they cannot be overwritten by later children. An aborted pass
    // (E_ABORT: control-flag cancellation, user CANCEL from the overwrite callback, or a
    // failed callback that aborted 7-Zip) must not keep mutating directory metadata;
    // ApplyPendingDirectoryMetadata additionally polls the control between entries.
    if (!extractionAborted)
        callback->ApplyPendingDirectoryMetadata();
    if (controlCancelled())
        extractionAborted = true;

    // A failure recorded while producing an item (unsafe archive path, refused
    // junction, failed handle-relative create/promote, ...) carries the concrete
    // reason. Report it before the generic cancellation/extractHr texts so a
    // specific item failure that ended in an abort is not masked as "cancelled".
    if (callback->GetErrorCount() > 0) {
        std::wstring message = callback->GetFirstErrorText();
        if (!callback->GetFirstErrorPath().empty())
            message += L": " + callback->GetFirstErrorPath();
        return FailEngine(
            archive->engine, callback->GetFirstError(), L"%s",
            message.c_str());
    }
    if (extractionAborted) {
        return FailEngine(archive->engine, E_ABORT, L"Archive operation was cancelled");
    }
    if (extractHr != S_OK) {
        const HRESULT failure = FAILED(extractHr) ? extractHr : E_FAIL;
        return FailEngine(
            archive->engine, failure, L"%s failed (native status %s)",
            testOnly ? L"Testing archive" : L"Extracting archive",
            FormatHResult(extractHr).c_str());
    }
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

} // extern "C"

HRESULT HZ_ExtractArchiveVerifyData(
    HZ_Archive* archive, const uint32_t* indices, uint32_t indexCount,
    HZ_PasswordCallback pwdCb, void* userData, const HZ_Control* control)
HZ_EXPORT_TRY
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
                    L"Verification index %u is out of range (count=%u)",
                    index, archive->itemCount);
            }
        }
        std::sort(selected.begin(), selected.end());
        selected.erase(std::unique(selected.begin(), selected.end()), selected.end());
    }
    auto* callback = new (std::nothrow) ExtractCallback(
        archive, std::wstring(), /*testOnly=*/true, /*stripSingleFolder=*/false,
        /*isSingleFolder=*/false, control, nullptr, pwdCb, nullptr, userData,
        nullptr, nullptr, /*skipPathRules=*/true);
    if (!callback)
        return E_OUTOFMEMORY;
    hz::ComPtr<hz::IArchiveExtractCallback> holder(callback);
    if (archive->stream)
        archive->stream->Seek(0, 0 /* FILE_BEGIN */, nullptr);
    const uint32_t* passIndices = selected.empty() ? nullptr : selected.data();
    const UInt32 passCount = selected.empty()
        ? static_cast<UInt32>(-1) : static_cast<UInt32>(selected.size());
    const HRESULT extractHr = archive->iface->Extract(passIndices, passCount, 1, callback);
    if (extractHr == E_ABORT)
        return E_ABORT;
    if (callback->GetErrorCount() > 0)
        return callback->GetFirstError();
    // Like HZ_ExtractArchiveEx, any non-S_OK success code (for example S_FALSE warnings) is
    // not accepted as a successful password/data verification.
    if (extractHr != S_OK)
        return FAILED(extractHr) ? extractHr : E_FAIL;
    return S_OK;
}
HZ_EXPORT_CATCH_INT32
