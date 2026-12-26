#pragma once

#include "internal.h"

#include <string>
#include <vector>

// Resource limits and buffer sizes shared across the engine live in internal.h.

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

// Staging leaf in the output's own directory. Unlike appending to the final leaf, this
// stays valid for legal final names up to the 255-character component limit. The unique
// random/pid/seq component lives in the short leaf; the final leaf is published by rename.

// ---- Shared helpers (engine_update_lock.cpp) ----
std::wstring Trim(const std::wstring& value);
std::wstring LowerAscii(std::wstring value);
// Short unique staging leaf (".<tag>-<pid>-<tick>-<seq>[-<16 hex>]") in the
// target's own directory. It stays valid for final leaves up to the 255-char
// component limit because the unique component lives in the short leaf.
std::wstring MakeTempLeaf(const wchar_t* tag);
std::wstring MakeTempPath(const std::wstring& finalPath);
std::wstring JoinDirectoryLeaf(const std::wstring& directory, const std::wstring& leaf);
std::wstring NormalizeRelArchivePath(const wchar_t* raw);
std::wstring ArchivePathKey(const std::wstring& path);
bool HasVolumeSetSuffix(const std::wstring& path);
HRESULT ValidateNoReparseAlongPath(
    HZ_Engine* engine, const std::wstring& fullPath, bool checkLeaf);
int32_t __stdcall StaticPasswordCallback(
    void* userData, wchar_t* outPassword, uint32_t maxChars);
HRESULT VerifyExistingEncryptedItems(
    HZ_Archive* archive, const std::wstring& password, const HZ_Control* control);

// Holds every directory on the output's ancestor chain open without FILE_SHARE_DELETE
// across creation, staging and atomic publish so a local attacker cannot rename any
// ancestor and replace it with a junction mid-operation. The immediate parent is also
// opened as a guarded directory handle: staging temp files are created relative to it,
// promoted by handle-relative rename and cleaned up through their file handles, while
// the full ancestor pin and reparse-point checks remain as defense in depth.
class PinnedParentDirectory
{
public:
    PinnedParentDirectory() = default;
    ~PinnedParentDirectory() { Release(); }
    PinnedParentDirectory(const PinnedParentDirectory&) = delete;
    PinnedParentDirectory& operator=(const PinnedParentDirectory&) = delete;

    HRESULT Pin(HZ_Engine* engine, const std::wstring& targetAbs);
    void Release() noexcept;
    HANDLE ParentHandle() const noexcept { return parentHandle_; }
    const std::wstring& ParentPath() const noexcept { return parentPath_; }

private:
    std::vector<HANDLE> handles_;
    HANDLE parentHandle_ = INVALID_HANDLE_VALUE;
    std::wstring parentPath_;
};

// Cross-process exclusive lock for archive read-modify-write operations
// (append / overwrite of an existing archive, delete and rename). It is a
// short fixed-length sidecar file ".hz-lock-<24 hex>.tmp" in the archive's
// directory (the name is a hash of the folded archive leaf, so legal
// 255-character archive names still fit), opened relative to the guarded
// parent directory handle with share mode 0 (exclusive) and no reparse-point
// following. A lock file created by us uses FILE_DELETE_ON_CLOSE, so the
// kernel removes it on handle close or process kill; a pre-existing file at
// the same name is opened without DELETE_ON_CLOSE and left untouched. The lock
// handle (and the guarded parent directory handle it was opened through) is
// held from before the old archive is read until after the replacement has been
// published. A second updater fails immediately with ERROR_SHARING_VIOLATION
// instead of silently overwriting a concurrent update.
class ArchiveUpdateLock
{
public:
    ArchiveUpdateLock() = default;
    ~ArchiveUpdateLock() { Release(); }
    ArchiveUpdateLock(const ArchiveUpdateLock&) = delete;
    ArchiveUpdateLock& operator=(const ArchiveUpdateLock&) = delete;

    HRESULT Acquire(HZ_Engine* engine, const std::wstring& archiveAbs);
    void Release() noexcept;
    bool Held() const noexcept { return handle_ != INVALID_HANDLE_VALUE; }

private:
    HANDLE handle_ = INVALID_HANDLE_VALUE;
    HANDLE parentHandle_ = INVALID_HANDLE_VALUE;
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

// ---- Options (engine_create_options.cpp) ----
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
    bool* outOverwrite, bool* outAppend, uint64_t* outVolumeSize);
bool OptionsRequireZsBackend(const std::vector<OptionSpec>& options);
HZ_Backend* SelectCreationBackend(
    HZ_Engine* engine, const std::wstring& formatLower, const std::vector<OptionSpec>& options);
HRESULT ApplySetProperties(
    HZ_Engine* engine, hz::IOutArchive* outArchive,
    const std::wstring& formatName, const std::vector<OptionSpec>& options);
void AppendEncryptionMutationOptions(
    const std::wstring& fmtLower, bool passwordDefined, bool existingHeadersEncrypted,
    int32_t encryptHeadersMode, std::vector<OptionSpec>* options);

// ---- Volume splitting (engine_volume_split.cpp) ----
// sourceFile is the already-open staged archive (owned by the caller, deleted
// by the caller after success). Temporary volume files are created relative to
// parentDirectory (the guarded parent of outputBase), published by
// handle-relative non-replacing renames (.002..N first, .001 last) and removed
// through their open handles on failure/cancellation.
HRESULT SplitArchiveIntoVolumes(
    HZ_Engine* engine, HANDLE sourceFile, HANDLE parentDirectory,
    const std::wstring& parentPath, const std::wstring& outputBase,
    uint64_t volumeSize, const HZ_Control* control);

// ---- Shared rewrite helper (engine_compress.cpp) ----
HRESULT RewriteExistingArchiveAtomic(
    HZ_Engine* engine, ArchiveHandleGuard& guard, const std::wstring& outputAbs,
    const std::vector<InputItem>& items,
    const std::wstring& password, bool passwordDefined,
    const std::vector<OptionSpec>& options, const HZ_Control* control,
    HZ_ProgressCallback progressCb, void* userData, const wchar_t* verb);
