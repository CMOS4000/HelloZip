#include "internal.h"
#include "engine_archive_internal.h"
#include "engine_routing.h"

#include <algorithm>
#include <cwchar>
#include <map>

namespace {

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

} // namespace

bool EqualsNoCase(const std::wstring& a, const std::wstring& b)
{
    // NTFS-style comparison: BMP code units are folded with the Unicode simple
    // uppercase table, astral (surrogate pair) code units are compared verbatim
    // (CompareStringOrdinal would fold e.g. Deseret U+10428/U+10400, which NTFS
    // keeps distinct). FoldUnicodeCase is 1:1 per UTF-16 code unit.
    if (a.size() != b.size())
        return false;
    return hz::FoldUnicodeCase(a) == hz::FoldUnicodeCase(b);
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
    if (s.empty() || s == L".") {
        // A bare "." / "./" entry names the extraction root itself; never let it become a
        // file target ("dest\\") or apply root metadata to the destination directory.
        if (outSkipped)
            *outSkipped = true;
        return true;
    }

    // Reject absolute, drive-qualified and dot-dot paths BEFORE any single-top-folder
    // stripping; otherwise "C:\\evil\\x" or "..\\evil\\x" could have its unsafe first
    // component removed and be accepted as a relative path.
    if (s[0] == L'\\')
        return false;
    if (s.size() >= 2 && s[1] == L':')
        return false;
    for (size_t pos = 0; pos <= s.size();) {
        size_t slash = s.find(L'\\', pos);
        if (slash == std::wstring::npos)
            slash = s.size();
        if (slash - pos == 2 && s[pos] == L'.' && s[pos + 1] == L'.')
            return false;
        if (slash == s.size())
            break;
        pos = slash + 1;
    }

    auto validateSegments = [](const std::wstring& input, std::wstring* cleanOut) -> bool {
        std::wstring clean;
        size_t pos = 0;
        while (pos <= input.size()) {
            size_t slash = input.find(L'\\', pos);
            if (slash == std::wstring::npos)
                slash = input.size();
            const std::wstring segment = input.substr(pos, slash - pos);
            if (!segment.empty() && segment != L".") {
                // Same per-segment rules as HZ_RenameArchiveItemEx: '..', trailing
                // dot/space, ADS colons, wildcards, invalid characters and Windows
                // reserved device names are rejected for both paths.
                if (!hz::ValidateArchivePathSegment(segment, nullptr))
                    return false;
                if (!clean.empty())
                    clean.push_back(L'\\');
                clean += segment;
            }
            if (slash == input.size())
                break;
            pos = slash + 1;
        }
        if (cleanOut)
            *cleanOut = std::move(clean);
        return true;
    };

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

    std::wstring clean;
    if (!validateSegments(s, &clean))
        return false;
    if (clean.empty()) {
        if (outSkipped)
            *outSkipped = true;
        return true;
    }
    if (outRelative)
        *outRelative = std::move(clean);
    return true;
}

// Test-only passes do not touch the filesystem, so a file-as-ancestor conflict
// ("a" plus "a\b.txt") cannot be discovered by directory creation the way normal
// extraction discovers it. Validate the selected path set up front with the same
// sanitized, Unicode-case-folded keys so Test()/hz t never reports success for an
// archive that no overwrite policy could extract. Invalid individual paths are
// still reported by the normal Test callback (this preflight only skips them).
HRESULT ValidateTestPathTree(
    HZ_Archive* archive, const std::vector<uint32_t>& selected,
    bool stripSingleFolder, bool singleFolder)
{
    struct SeenPath
    {
        bool isDir = false;
        std::wstring display;
    };
    std::map<std::wstring, SeenPath> seen;

    auto inspect = [&](uint32_t index) -> HRESULT {
        HZ_EntryInfo info{};
        const HRESULT infoHr = HZ_GetItemInfo(archive, index, &info);
        if (FAILED(infoHr))
            return infoHr;
        std::wstring rel;
        bool skipped = false;
        if (!SanitizeEntryPath(
                info.relPath ? std::wstring(info.relPath, info.relPathChars) : std::wstring(),
                stripSingleFolder, singleFolder, &rel, &skipped) ||
            skipped) {
            return S_OK; // The normal Test callback reports the unsafe path.
        }
        const std::wstring key = hz::FoldUnicodeCase(rel);
        const bool isDir = info.isDir != 0;

        // Same path but different entry type (file vs directory) is also
        // unextractable and must not pass verification.
        const auto exact = seen.find(key);
        if (exact != seen.end() && exact->second.isDir != isDir) {
            return FailEngine(
                archive->engine, HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS),
                L"Testing archive: entries '%s' and '%s' conflict (one is a file, the other a directory); "
                L"no extraction policy can materialize both",
                exact->second.display.c_str(), rel.c_str());
        }

        // A non-directory entry may not be the ancestor of another entry.
        for (size_t slash = key.find(L'\\'); slash != std::wstring::npos;
             slash = key.find(L'\\', slash + 1)) {
            const auto ancestor = seen.find(key.substr(0, slash));
            if (ancestor != seen.end() && !ancestor->second.isDir) {
                return FailEngine(
                    archive->engine, HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS),
                    L"Testing archive: entry '%s' is below file entry '%s'; no extraction policy can materialize both",
                    rel.c_str(), ancestor->second.display.c_str());
            }
        }

        // The conflicting entries may arrive in the opposite order. A file
        // observed after its descendants must fail as well.
        if (!isDir) {
            const std::wstring prefix = key + L"\\";
            const auto descendant = seen.lower_bound(prefix);
            if (descendant != seen.end() &&
                descendant->first.size() > prefix.size() &&
                descendant->first.compare(0, prefix.size(), prefix) == 0) {
                return FailEngine(
                    archive->engine, HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS),
                    L"Testing archive: file entry '%s' would be the ancestor of '%s'; no extraction policy can materialize both",
                    rel.c_str(), descendant->second.display.c_str());
            }
        }

        seen[key] = SeenPath{isDir, rel};
        return S_OK;
    };

    if (selected.empty()) {
        for (uint32_t i = 0; i < archive->itemCount; ++i) {
            const HRESULT hr = inspect(i);
            if (FAILED(hr))
                return hr;
        }
    }
    else {
        for (uint32_t index : selected) {
            const HRESULT hr = inspect(index);
            if (FAILED(hr))
                return hr;
        }
    }
    return S_OK;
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
    // The derived name becomes a real output leaf for Test()/Extract(), so it must obey the
    // same segment rules as archive entries. In particular a reserved Windows device name
    // (CON.gz -> "CON", aux.zst -> "aux") is not a usable output name and falls back to the
    // generic "data" name too. LeafName cannot contain separators, but the explicit
    // separator/invalid-character check is kept as defence in depth.
    if (candidate.find_first_of(L"\\/:*?\"<>|") != std::wstring::npos ||
        !hz::ValidateArchivePathSegment(candidate, nullptr)) {
        return L"data";
    }
    return candidate;
}
