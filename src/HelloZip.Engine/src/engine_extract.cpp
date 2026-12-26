#include "internal.h"
#include "engine_archive_internal.h"

#include <algorithm>
#include <cwchar>
#include <list>
#include <new>
#include <unordered_map>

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

bool GetHandleIdentity(HANDLE handle, FileIdentity* out)
{
    BY_HANDLE_FILE_INFORMATION info{};
    if (!::GetFileInformationByHandle(handle, &info))
        return false;
    out->volume = info.dwVolumeSerialNumber;
    out->index = (static_cast<uint64_t>(info.nFileIndexHigh) << 32) | info.nFileIndexLow;
    if (out->volume == 0 && out->index == 0) {
        // Filesystems without stable file IDs (some FAT/exFAT volumes): fall back to a
        // per-handle synthetic identity. Cache hits then require the exact same cached
        // parent entry, which is still protected against rename by its open handle.
        out->volume = 0xFFFFFFFFu;
        out->index = static_cast<uint64_t>(reinterpret_cast<uintptr_t>(handle));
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

class ExtractCallback final : public hz::IArchiveExtractCallback,
                              public hz::ICryptoGetTextPassword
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
        for (const auto& entry : heldCache_) {
            if (entry.second.handle != INVALID_HANDLE_VALUE)
                ::CloseHandle(entry.second.handle);
        }
        heldCache_.clear();
        heldLru_.clear();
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
            // size must be free right now regardless of the overwrite policy. The cumulative
            // budget is charged later, after the overwrite/skip decision is known.
            ULARGE_INTEGER freeBytesAvailable{};
            const std::wstring probeDir = destAbs_.empty() ? L"." : ToExtendedPath(destAbs_);
            if (::GetDiskFreeSpaceExW(probeDir.c_str(), &freeBytesAvailable, nullptr, nullptr)) {
                const uint64_t available = static_cast<uint64_t>(freeBytesAvailable.QuadPart);
                if (newSize > available) {
                    return FailItem(
                        HRESULT_FROM_WIN32(ERROR_DISK_FULL),
                        L"Insufficient free disk space to extract '%s' (need %llu bytes, available %llu bytes)",
                        rel.c_str(),
                        static_cast<unsigned long long>(newSize),
                        static_cast<unsigned long long>(available));
                }
            }
        }

        // Normalise the base first: callers legitimately pass a destination with a trailing
        // separator ("D:\\out\\"). Concatenating that produced "D:\\out\\\\rel", which
        // GetFileAttributes/OPEN_EXISTING tolerate differently from the final rename, so an
        // explicit OVERWRITE could be misclassified as "destination appeared". Strip trailing
        // separators except for a drive root ("C:\\") or a bare share root.
        std::wstring destBase = destAbs_;
        while (destBase.size() > 3 && (destBase.back() == L'\\' || destBase.back() == L'/')) {
            const bool driveRoot = destBase.size() == 4 && destBase[1] == L':';
            if (driveRoot)
                break;
            destBase.pop_back();
        }
        if (destBase.size() == 3 && destBase[1] == L':' && destBase[2] == L'\\')
            destBase.resize(2); // "C:\\" + "\\rel" == "C:\\rel"; keeps the join below identical.
        const std::wstring fullPath = destBase.empty() ? rel : (destBase + L"\\" + rel);
        std::wstring chosenPath = fullPath;
        // The original archive-derived target before an overwrite callback may choose RENAME.
        // For RENAME the original target is *kept* by the user, so it must still be claimed
        // by this logical entry (a later 8.3 alias must not replace the kept file).
        const std::wstring originalPath = fullPath;

        if (isDir) {
            HANDLE directoryHandle = INVALID_HANDLE_VALUE;
            HRESULT guardError = S_OK;
            if (!GuardDirectory(chosenPath, true, &directoryHandle, &guardError)) {
                return FailItem(
                    guardError,
                    L"Could not safely create directory '%s' (junction/symbolic link or access error)",
                    chosenPath.c_str());
            }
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
        const uint64_t existingSizeBytes = exists
            ? ((static_cast<uint64_t>(existing.nFileSizeHigh) << 32) | existing.nFileSizeLow)
            : 0;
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
        std::wstring renamedOwnerKey;
        if (renamedFromCallback) {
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
            renamedOwnerKey = comparable.size() > destPrefix.size() &&
                              EqualsNoCase(comparable.substr(0, destPrefix.size()), destPrefix)
                ? hz::FoldUnicodeCase(comparable.substr(destPrefix.size()))
                : hz::FoldUnicodeCase(comparable);
        } else {
            renamedOwnerKey = hz::FoldUnicodeCase(rel);
        }

        // Charge the cumulative disk budget only for bytes that are actually added. SKIP/SKIP_ALL
        // and CANCEL returned above; replacing an existing file releases its old blocks right
        // after the temp file is promoted, so only the net growth is charged. The charge is
        // refunded when this item is not committed (temp creation failure, corrupt data, failed
        // rename), so damaged items cannot shrink the budget for later files.
        if (initialAvailableBytes_ != UINT64_MAX && newSize > 0) {
            if (newSize > projectedAvailableBytes_) {
                return FailItem(
                    HRESULT_FROM_WIN32(ERROR_DISK_FULL),
                    L"Cumulative extracted size would exceed available disk space for '%s'",
                    rel.c_str());
            }
            const uint64_t credit = replaceAuthorized ? existingSizeBytes : 0;
            projectedAvailableBytes_ -= newSize;
            if (credit <= UINT64_MAX - projectedAvailableBytes_)
                projectedAvailableBytes_ += credit;
            currentBudgetCharged_ = true;
            currentBudgetChargedBytes_ = newSize;
            currentBudgetCreditedBytes_ = credit;
        }

        // Write to a unique sibling temp file created relative to the guarded
        // parent handle (FILE_CREATE, never overwriting); only promote it to the
        // real name after 7-Zip reports a fully verified item. The name carries
        // a 128-bit BCryptGenRandom component so an attacker cannot predict and
        // pre-create the 64 retry candidates. A corrupt item or mid-file
        // cancellation must never truncate or delete a pre-existing target.
        hz::IOutStream* stream = nullptr;
        HANDLE fileHandle = INVALID_HANDLE_VALUE;
        hr = E_FAIL;
        for (uint32_t attempt = 0; attempt < 64 && !stream; ++attempt) {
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
                parentHandle, tempLeaf, &stream, &fileHandle);
            if (SUCCEEDED(hr) && stream)
                break;
            const bool tempAlreadyExists = hr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
                                           hr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS);
            if (!tempAlreadyExists)
                break;
            stream = nullptr;
        }
        if (FAILED(hr)) {
            RefundCurrentBudget();
            return FailItem(
                hr, L"Could not create temporary output file for '%s'", chosenPath.c_str());
        }
        if (!stream) {
            RefundCurrentBudget();
            return FailItem(
                E_FAIL, L"Could not allocate temporary output for '%s'", chosenPath.c_str());
        }
        stream->AddRef();
        currentStream_ = stream;
        *outStream = static_cast<hz::ISequentialOutStream*>(stream);
        {
            std::lock_guard<std::mutex> lock(progressMutex_);
            currentPathAbs_ = chosenPath;
            currentHasPendingTemp_ = true;
            currentReplaceAuthorized_ = replaceAuthorized;
            currentDisplayPath_ = rel;
            currentRenamed_ = renamedFromCallback;
            currentOwnerKey_ = renamedOwnerKey;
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
                HRESULT renameHr = RenameOutFileStreamHandle(
                    fileHandle, parentHandle, leaf, replaceAuthorized);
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
                            fileHandle, parentHandle, leaf, true);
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

    void CaptureInitialDiskBudget()
    {
        ULARGE_INTEGER freeBytesAvailable{};
        const std::wstring probeDir = destAbs_.empty() ? L"." : ToExtendedPath(destAbs_);
        if (::GetDiskFreeSpaceExW(probeDir.c_str(), &freeBytesAvailable, nullptr, nullptr)) {
            initialAvailableBytes_ = static_cast<uint64_t>(freeBytesAvailable.QuadPart);
            projectedAvailableBytes_ = initialAvailableBytes_;
        }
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
        const std::wstring key = hz::FoldUnicodeCase(path);
        auto found = heldCache_.find(key);
        if (found != heldCache_.end()) {
            if (found->second.handle != INVALID_HANDLE_VALUE && found->second.handle != handle)
                ::CloseHandle(found->second.handle);
            found->second.handle = handle;
            found->second.identity = identity;
            found->second.parentIdentity = parentIdentity;
            heldLru_.splice(heldLru_.begin(), heldLru_, found->second.lruIt);
            found->second.lruIt = heldLru_.begin();
            return;
        }
        if (isRoot)
            rootKey_ = key;
        heldLru_.push_front(key);
        heldCache_.emplace(key, HeldDirectoryCacheEntry{handle, heldLru_.begin(), identity, parentIdentity});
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
        // A committed item keeps its charge; DiscardCurrentTemp already refunded failed ones.
        currentBudgetCharged_ = false;
        currentBudgetChargedBytes_ = 0;
        currentBudgetCreditedBytes_ = 0;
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
    std::wstring rootKey_;
    // Resolved final NTFS path -> logical archive key (both Unicode-case folded).
    std::unordered_map<std::wstring, std::wstring> committedPathOwners_;
    mutable std::mutex committedMutex_;

    uint64_t total_ = 0;
    uint64_t processedItems_ = 0;
    uint64_t projectedAvailableBytes_ = UINT64_MAX;
    uint64_t initialAvailableBytes_ = UINT64_MAX;
    bool currentBudgetCharged_ = false;
    uint64_t currentBudgetChargedBytes_ = 0;
    uint64_t currentBudgetCreditedBytes_ = 0;
    uint64_t startedTick_ = 0;
    uint64_t lastTick_ = 0;
    mutable std::mutex progressMutex_;
    bool overwriteAll_ = false;
    bool skipAll_ = false;

    hz::IOutStream* currentStream_ = nullptr;
    HANDLE currentFileHandle_ = INVALID_HANDLE_VALUE;
    HANDLE currentParentHandle_ = INVALID_HANDLE_VALUE;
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
        callback->CaptureInitialDiskBudget();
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
    if (extractHr == E_ABORT) {
        return FailEngine(archive->engine, extractHr, L"Archive operation was cancelled");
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
