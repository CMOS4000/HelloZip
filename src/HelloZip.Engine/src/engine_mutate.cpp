#include "internal.h"
#include "engine_compress_internal.h"
#include "engine_archive_internal.h"

#include <algorithm>
#include <cwchar>
#include <new>
#include <set>
#include <string>
#include <unordered_map>
#include <vector>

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

    *outFormatLower = LowerAscii(outGuard->archive->formatName);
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
HZ_EXPORT_TRY
{
    if (!engine || !archivePath || !archivePath[0] || !indices || indexCount == 0) {
        return FailEngine(
            engine, E_INVALIDARG, L"Engine, archive path, and at least one index are required");
    }
    std::wstring outputAbs;
    std::wstring passwordText;
    PasswordZeroGuard passwordTextGuard(&passwordText);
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
            engine, HZ_E_CREDENTIAL_FAILURE,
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
        engine, guard, outputAbs, kept, passwordText,
        applyPassword, options, control, progressCb, userData, L"Deleting");
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_DeleteArchiveItems(
    HZ_Engine* engine, const wchar_t* archivePath,
    const uint32_t* indices, uint32_t indexCount,
    const HZ_Control* control, HZ_ProgressCallback progressCb, void* userData)
HZ_EXPORT_TRY
{
    return HZ_DeleteArchiveItemsEx(
        engine, archivePath, indices, indexCount, nullptr, -1, control, progressCb, userData);
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_RenameArchiveItemEx(
    HZ_Engine* engine, const wchar_t* archivePath, uint32_t index,
    const wchar_t* newRelPath, const wchar_t* password, int32_t encryptHeaders,
    const HZ_Control* control, HZ_ProgressCallback progressCb, void* userData)
HZ_EXPORT_TRY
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
    PasswordZeroGuard passwordTextGuard(&passwordText);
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
            // A rename forces 7-Zip to re-query every property (newProps=1), so carry the
            // original creation/access timestamps over as well instead of dropping them.
            auto readTime = [&](PROPID propId, uint64_t* value, bool* has) {
                hz::PropGuard prop;
                if (SUCCEEDED(guard.archive->iface->GetProperty(i, propId, &prop.value)) &&
                    prop.value.vt == VT_FILETIME) {
                    *value = (static_cast<uint64_t>(prop.value.filetime.dwHighDateTime) << 32) |
                             prop.value.filetime.dwLowDateTime;
                    *has = *value != 0;
                }
            };
            readTime(kPidCTime, &item.ctime, &item.hasCtime);
            readTime(kPidATime, &item.atime, &item.hasAtime);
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
    //
    // This runs in O(n) expected time (one map lookup per entry / ancestor prefix). The
    // previous implementation kept a vector per resulting key and compared every pair in
    // it, which was O(k^2) for k entries sharing one name (for example 200k duplicate
    // names: minutes of CPU before the archive was even touched).
    {
        struct NewKeySummary
        {
            size_t oldKeyRepresentative = 0; // first entry seen with this resulting key
            size_t fileRepresentative = 0;   // first non-directory entry with this key
            bool hasFile = false;
        };
        std::unordered_map<std::wstring, NewKeySummary> byKey;
        byKey.reserve(items.size() * 2 + 1);

        // 1) New duplicates: two entries with the same resulting key that did not already
        //    share that key before the rename. Entries with the same resulting key and the
        //    same old key are a pre-existing duplicate and stay allowed. Comparing each
        //    entry with the bucket's first old key detects any differing pair in one pass;
        //    the first conflicting entry (in archive order) decides the error.
        for (size_t i = 0; i < items.size(); ++i) {
            const auto inserted = byKey.emplace(
                newKeys[i], NewKeySummary{i, i, !items[i].isDir});
            if (inserted.second)
                continue;
            NewKeySummary& summary = inserted.first->second;
            if (oldKeys[summary.oldKeyRepresentative] != oldKeys[i]) {
                return FailEngine(
                    engine, HRESULT_FROM_WIN32(ERROR_DUP_NAME),
                    L"Target path '%s' collides with existing entry '%s'; the archive was not modified",
                    items[summary.oldKeyRepresentative].archivePath.c_str(),
                    items[i].archivePath.c_str());
            }
            if (!items[i].isDir && !summary.hasFile) {
                summary.hasFile = true;
                summary.fileRepresentative = i;
            }
        }

        // 2) New file-as-ancestor conflicts: a non-directory entry may not have any other
        //    entry below it (even when the intermediate directory is only implicit). Walk
        //    each entry's strict ancestors in the new set. Every surviving bucket has one
        //    common old key (step 1), so one non-directory representative per resulting key
        //    is equivalent to checking every p in the old per-key list; the first ancestor
        //    that yields a new conflict (in entry order) is returned without scanning the
        //    rest. A pair already in the same file-as-ancestor relationship before the
        //    rename (oldKeys[q] strictly below oldKeys[p] + '/') is ignored as before.
        for (size_t q = 0; q < items.size(); ++q) {
            const std::wstring& key = newKeys[q];
            for (size_t slash = key.find(L'/'); slash != std::wstring::npos;
                 slash = key.find(L'/', slash + 1)) {
                const auto found = byKey.find(key.substr(0, slash));
                if (found == byKey.end() || !found->second.hasFile)
                    continue;
                const size_t p = found->second.fileRepresentative;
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
    if (anyEncrypted && !passwordDefined) {
        return FailEngine(
            engine, HZ_E_CREDENTIAL_FAILURE,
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
        engine, guard, outputAbs, items, passwordText,
        applyPassword, options, control, progressCb, userData, L"Renaming");
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_RenameArchiveItem(
    HZ_Engine* engine, const wchar_t* archivePath, uint32_t index,
    const wchar_t* newRelPath, const HZ_Control* control,
    HZ_ProgressCallback progressCb, void* userData)
HZ_EXPORT_TRY
{
    return HZ_RenameArchiveItemEx(
        engine, archivePath, index, newRelPath, nullptr, -1, control, progressCb, userData);
}
HZ_EXPORT_CATCH_INT32

} // extern "C"
