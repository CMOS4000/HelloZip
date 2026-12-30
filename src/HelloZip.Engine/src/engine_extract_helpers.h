#pragma once

#include "internal.h"
#include "engine_archive_internal.h"

#include <algorithm>
#include <cwchar>
#include <list>
#include <new>
#include <unordered_map>
#include <unordered_set>
#include <winioctl.h>

// Extracted from engine_extract.cpp (Phase 1 structural decomposition).
// Contains handle/identity utilities, symlink target pinning/validation, metadata
// restoration, test-hook readers, and BudgetedOutStream write-cap accounting.
namespace hz_extract {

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
} // namespace hz_extract
