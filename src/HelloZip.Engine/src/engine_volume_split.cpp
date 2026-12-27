#include "internal.h"
#include "engine_compress_internal.h"
#include "engine_archive_internal.h"

#include <algorithm>
#include <cwchar>
#include <new>
#include <string>
#include <vector>

namespace {

std::wstring VolumeLeaf(const std::wstring& baseLeaf, uint32_t index)
{
    wchar_t suffix[20]{};
    swprintf_s(suffix, L".%03u", index);
    return baseLeaf + suffix;
}

DWORD Win32FromHResult(HRESULT hr) noexcept
{
    return HRESULT_FACILITY(hr) == FACILITY_WIN32
        ? static_cast<DWORD>(HRESULT_CODE(hr))
        : static_cast<DWORD>(ERROR_GEN_FAILURE);
}

} // namespace

HRESULT SplitArchiveIntoVolumes(
    HZ_Engine* engine, HANDLE sourceFile, HANDLE parentDirectory,
    const std::wstring& parentPath, const std::wstring& outputBase,
    uint64_t volumeSize, const HZ_Control* control)
{
    if (volumeSize == 0)
        return E_INVALIDARG;
    if (sourceFile == nullptr || sourceFile == INVALID_HANDLE_VALUE ||
        parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE)
        return E_INVALIDARG;
    const HRESULT volReparseHr = ValidateNoReparseAlongPath(engine, outputBase, true);
    if (FAILED(volReparseHr))
        return volReparseHr;
    if (::GetFileAttributesW(ToExtendedPath(outputBase).c_str()) != INVALID_FILE_ATTRIBUTES) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
            L"Volume output base '%s' already exists; refusing to mix archive and volumes",
            outputBase.c_str());
    }
    const std::wstring baseLeaf = LeafName(outputBase);
    if (baseLeaf.empty()) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_INVALID_NAME),
            L"Volume output path '%s' does not name a file", outputBase.c_str());
    }
    LARGE_INTEGER size{};
    if (!::GetFileSizeEx(sourceFile, &size) || size.QuadPart < 0) {
        const DWORD error = ::GetLastError();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not determine staged archive size: %s",
            FormatLastWin32Error(error).c_str());
    }
    const uint64_t total = static_cast<uint64_t>(size.QuadPart);
    const uint64_t count64 = total == 0 ? 1 : (total - 1) / volumeSize + 1;
    if (count64 == 0 || count64 > 9999) {
        return FailEngine(
            engine, E_INVALIDARG, L"Volume size '%llu' produces too many parts",
            static_cast<unsigned long long>(volumeSize));
    }
    const uint32_t count = static_cast<uint32_t>(count64);
    std::vector<std::wstring> finalLeaves;
    finalLeaves.reserve(count);
    std::vector<std::wstring> finalPaths;
    finalPaths.reserve(count);
    for (uint32_t i = 1; i <= count; ++i) {
        finalLeaves.push_back(VolumeLeaf(baseLeaf, i));
        finalPaths.push_back(JoinDirectoryLeaf(parentPath, finalLeaves.back()));
    }

    // Refuse early when any final volume name (or a stale volume from an older
    // split) already exists. This check is advisory: the authoritative
    // protection against clobbering an external file is the non-replacing
    // handle-relative publish below, which fails if a name appeared after this
    // point.
    for (uint32_t i = 1; i <= 9999; ++i) {
        const std::wstring path = JoinDirectoryLeaf(parentPath, VolumeLeaf(baseLeaf, i));
        if (::GetFileAttributesW(ToExtendedPath(path).c_str()) != INVALID_FILE_ATTRIBUTES) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
                L"Volume file (or stale volume from an older split) already exists: '%s'", path.c_str());
        }
    }

    LARGE_INTEGER zero{};
    if (!::SetFilePointerEx(sourceFile, zero, nullptr, FILE_BEGIN)) {
        const DWORD error = ::GetLastError();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not rewind the staged archive for volume splitting: %s",
            FormatLastWin32Error(error).c_str());
    }

    // The whole set is first written to random temporary volume names
    // ("<short random temp leaf>.NNN") created relative to the guarded parent
    // directory handle. No final `.NNN` name exists until every volume has been
    // written, flushed and closed, so a killed worker / crash during the split
    // leaves only uniquely named temp files and never a partial `.001` that
    // looks like a usable archive (R2-04). Each temp handle stays open until
    // the set is published or rolled back, so promotion and cleanup are
    // handle-relative and never re-resolve a path.
    struct StagedVolume
    {
        std::wstring tempLeaf;
        HANDLE handle = INVALID_HANDLE_VALUE;
    };
    enum class Stage { None, Create, Read, Write, Flush, Cancel };
    std::vector<StagedVolume> staged;
    staged.reserve(count);
    constexpr DWORD bufferSize = 1 << 20;
    std::vector<unsigned char> buffer(bufferSize);
    Stage stage = Stage::None;
    DWORD failure = ERROR_SUCCESS;
    std::wstring failurePath;
    auto cleanupStaged = [&]() {
        for (auto& entry : staged) {
            if (entry.handle != INVALID_HANDLE_VALUE) {
                // The same handle refers to the temp name (not yet published)
                // or the final name (published); DeleteFileByHandle removes
                // whichever entry it owns without re-resolving a path.
                DeleteFileByHandle(entry.handle);
                ::CloseHandle(entry.handle);
                entry.handle = INVALID_HANDLE_VALUE;
            }
        }
        staged.clear();
    };
    for (int attempt = 0; attempt < 8; ++attempt) {
        const std::wstring tempBaseLeaf = MakeTempLeaf(L"hz-tmp");
        staged.clear();
        stage = Stage::None;
        failure = ERROR_SUCCESS;
        uint64_t remaining = total;
        bool retry = false;
        for (uint32_t i = 1; i <= count; ++i) {
            if (PollControl(control) != S_OK) {
                failure = ERROR_CANCELLED;
                failurePath = finalPaths[i - 1];
                stage = Stage::Cancel;
                break;
            }
            const std::wstring tempLeaf = VolumeLeaf(tempBaseLeaf, i);
            HANDLE destination = INVALID_HANDLE_VALUE;
            // Exclusive share mode (0) matches the previous temp-volume
            // behaviour; FILE_CREATE never overwrites an existing name.
            const HRESULT createHr = CreateOutFileHandleRelative(
                parentDirectory, tempLeaf, /*overwrite=*/false, &destination, 0,
                /*deleteOnClose=*/true);
            if (FAILED(createHr)) {
                if (i == 1 &&
                    (createHr == HRESULT_FROM_WIN32(ERROR_FILE_EXISTS) ||
                     createHr == HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS))) {
                    // A stale temp name collided; retry with a fresh random base.
                    retry = true;
                    break;
                }
                failure = Win32FromHResult(createHr);
                stage = Stage::Create;
                failurePath = finalPaths[i - 1];
                break;
            }
            staged.push_back(StagedVolume{tempLeaf, destination});
            uint64_t partRemaining = std::min(volumeSize, remaining);
            while (partRemaining > 0) {
                if (PollControl(control) != S_OK) {
                    failure = ERROR_CANCELLED;
                    stage = Stage::Cancel;
                    break;
                }
                const DWORD request = static_cast<DWORD>(
                    std::min<uint64_t>(partRemaining, static_cast<uint64_t>(buffer.size())));
                DWORD got = 0;
                if (!::ReadFile(sourceFile, buffer.data(), request, &got, nullptr) || got == 0) {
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
            if (stage != Stage::None) {
                failurePath = finalPaths[i - 1];
                break;
            }
        }
        if (retry) {
            cleanupStaged();
            continue;
        }
        break;
    }
    if (stage == Stage::None && staged.size() != count) {
        // All random temp bases collided (practically impossible).
        cleanupStaged();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_FILE_EXISTS),
            L"Could not allocate unique temporary volume names for '%s'", outputBase.c_str());
    }
    if (stage != Stage::None) {
        cleanupStaged();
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
        case Stage::Cancel:
            return FailEngine(
                engine, E_ABORT,
                L"Splitting into volumes was cancelled; no final volume was published");
        default:
            break;
        }
    }

    // Publish .002..N first and .001 last, never replacing an existing file, by
    // handle-relative renames of the already-open temp handles. The `.001` name
    // (the one users open) only appears once every other volume is in place. If
    // any publish fails, every volume published by this call and all remaining
    // temporary volumes are removed through their handles; a file that caused
    // the conflict belongs to someone else and is left untouched.
    HRESULT publishError = S_OK;
    std::wstring publishPath;
    bool publishCancelled = false;
    for (uint32_t i = 2; i <= count; ++i) {
        if (PollControl(control) != S_OK) {
            publishCancelled = true;
            break;
        }
        StagedVolume& entry = staged[i - 1];
        const HRESULT clearHr = ClearDeleteOnClose(entry.handle);
        if (FAILED(clearHr)) {
            publishError = clearHr;
            publishPath = finalPaths[i - 1];
            break;
        }
        const HRESULT renameHr = RenameOutFileStreamHandle(
            entry.handle, parentDirectory, finalLeaves[i - 1], /*replace=*/false);
        if (FAILED(renameHr)) {
            publishError = renameHr;
            publishPath = finalPaths[i - 1];
            break;
        }
    }
    if (publishCancelled) {
        cleanupStaged();
        return FailEngine(
            engine, E_ABORT,
            L"Publishing the volume set was cancelled; the partial set was removed");
    }
    if (SUCCEEDED(publishError)) {
        if (PollControl(control) != S_OK) {
            publishCancelled = true;
        } else {
            StagedVolume& entry = staged[0];
            const HRESULT clearHr = ClearDeleteOnClose(entry.handle);
            if (FAILED(clearHr)) {
                publishError = clearHr;
                publishPath = finalPaths[0];
            } else {
                const HRESULT renameHr = RenameOutFileStreamHandle(
                    entry.handle, parentDirectory, finalLeaves[0], /*replace=*/false);
                if (FAILED(renameHr)) {
                    publishError = renameHr;
                    publishPath = finalPaths[0];
                }
            }
        }
    }
    if (publishCancelled) {
        cleanupStaged();
        return FailEngine(
            engine, E_ABORT,
            L"Publishing the volume set was cancelled; the partial set was removed");
    }
    if (FAILED(publishError)) {
        cleanupStaged();
        return FailEngine(
            engine, publishError,
            L"Could not publish volume '%s': %s; the partial volume set was removed",
            publishPath.c_str(), FormatHResult(publishError).c_str());
    }
    // Only after the complete set is published are the final handles closed;
    // the caller removes the staged full archive through its own handle.
    for (auto& entry : staged) {
        if (entry.handle != INVALID_HANDLE_VALUE) {
            ::CloseHandle(entry.handle);
            entry.handle = INVALID_HANDLE_VALUE;
        }
    }
    staged.clear();
    return S_OK;
}
