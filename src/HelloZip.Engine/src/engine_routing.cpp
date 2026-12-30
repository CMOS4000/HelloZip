#include "engine_routing.h"

#include <cstring>
#include <cwchar>
#include <cwctype>

namespace hz::routing {

namespace {

std::wstring LowerCopy(std::wstring value)
{
    for (auto& c : value)
        c = static_cast<wchar_t>(std::towlower(c));
    return value;
}

bool IsHexMethodToken(const std::wstring& token)
{
    if (token.empty() || token.size() > 16)
        return false;
    for (wchar_t c : token) {
        if (!((c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') ||
              (c >= L'A' && c <= L'F')))
            return false;
    }
    return true;
}

std::wstring NormalizeMethodHex(std::wstring token)
{
    for (auto& c : token)
        c = static_cast<wchar_t>(std::towlower(c));
    const size_t first = token.find_first_not_of(L'0');
    return (first == std::wstring::npos) ? L"0" : token.substr(first);
}

bool IsStandardSevenZipMethodToken(const std::wstring& token)
{
    // Standard method IDs registered by the pinned official 7-Zip 26.06 backend
    // (GetMethodProperty index/ID); keep in sync when the backend pin changes so a
    // standard archive is never needlessly yielded to ZS (ENG-06).
    static constexpr const wchar_t* kStandard[] = {
        L"0", L"3", L"a", L"b", L"21", L"20302", L"20304", L"30101", L"30401",
        L"40108", L"40109", L"40202", L"40301", L"40302", L"40303", L"40305",
        L"3030103", L"303011b", L"3030205", L"3030401", L"3030501", L"3030701",
        L"3030805", L"6f00101", L"6f00141", L"6f00181", L"6f10701",
    };
    for (const wchar_t* standard : kStandard) {
        if (token == standard)
            return true;
    }
    return false;
}

} // namespace

bool IsPluginOnlyOpenFormat(const std::wstring& formatLower)
{
    // zstd is deliberately absent: official 7-Zip 26.06+ owns the .zst reader.
    static constexpr const wchar_t* kFormats[] = {
        L"brotli", L"lz4", L"lz5", L"lizard", L"lzip",
    };
    for (const wchar_t* candidate : kFormats) {
        if (formatLower == candidate)
            return true;
    }
    return false;
}

bool IsAutoOpenAllowedHandler(const std::wstring& handlerName)
{
    // Safe archive / compressed-stream allowlist for pass 0/1/2 automatic
    // probing. Keep this table in sync with the 65-handler capability test:
    // executable, firmware, filesystem/disk-image, compound-document,
    // multimedia, partition-table and high-risk legacy parsers are opt-in.
    static constexpr const wchar_t* kAllowed[] = {
        L"7z", L"zip", L"tar", L"Rar", L"Rar5", L"Cab", L"Iso", L"Udf",
        L"wim", L"gzip", L"bzip2", L"xz", L"zstd", L"brotli", L"lz4",
        L"lz5", L"lizard", L"lzip", L"lzma", L"lzma86", L"Base64",
        L"Split", L"Rpm", L"Cpio", L"Ar", L"Arj", L"Lzh", L"Xar", L"Z",
    };
    for (const wchar_t* candidate : kAllowed) {
        if (_wcsicmp(handlerName.c_str(), candidate) == 0)
            return true;
    }
    return false;
}

bool IsZsOnlyStreamFormat(const std::wstring& formatLower)
{
    static constexpr const wchar_t* kFormats[] = {
        L"zstd", L"brotli", L"lz4", L"lz5", L"lizard", L"lzip",
    };
    for (const wchar_t* candidate : kFormats) {
        if (formatLower == candidate)
            return true;
    }
    return false;
}

bool IsZsPreferredExtension(const std::wstring& extensionLower)
{
    // Only the 5 plugin-only single-stream formats route to HelloZip.Codecs.dll;
    // official 7-Zip 26.06+ natively reads .zst/.zstd/.tzst/.tzstd and ALL container formats.
    static constexpr const wchar_t* kExtensions[] = {
        L"br", L"brotli", L"tbr", L"lz4", L"tlz4", L"lz5", L"tlz5",
        L"liz", L"tliz", L"lz", L"tlz",
    };
    for (const wchar_t* candidate : kExtensions) {
        if (extensionLower == candidate)
            return true;
    }
    return false;
}

bool IsTarCompoundAliasExtension(const std::wstring& extensionLower)
{
    static constexpr const wchar_t* kTarAliases[] = {
        L"tgz", L"tpz", L"tbz", L"tbz2", L"txz", L"tzst", L"tzstd",
        L"taz", L"tz", L"tlz", L"tlz4", L"tlz5", L"tliz", L"tbr",
    };
    for (const wchar_t* alias : kTarAliases) {
        if (extensionLower == alias)
            return true;
    }
    return false;
}

bool ContainsZsMethodMarker(const std::wstring& text)
{
    const std::wstring lower = LowerCopy(text);
    static constexpr const wchar_t* kMarkers[] = {
        L"zstd", L"brotli", L"lz4", L"lz5", L"lizard",
    };
    for (const wchar_t* marker : kMarkers) {
        if (lower.find(marker) != std::wstring::npos)
            return true;
    }
    return false;
}

bool MethodStringNeedsZs(const std::wstring& method, bool sevenZipContainer)
{
    if (ContainsZsMethodMarker(method))
        return true;
    if (!sevenZipContainer)
        return false;

    const std::wstring lower = LowerCopy(method);
    size_t pos = 0;
    while (pos < lower.size()) {
        while (pos < lower.size() && std::iswspace(lower[pos]))
            ++pos;
        if (pos >= lower.size())
            break;
        size_t end = pos;
        while (end < lower.size() && !std::iswspace(lower[end]))
            ++end;
        std::wstring token = lower.substr(pos, end - pos);
        pos = end;
        const size_t colon = token.find(L':');
        if (colon != std::wstring::npos)
            token.erase(colon);
        if (!IsHexMethodToken(token))
            continue;
        if (!IsStandardSevenZipMethodToken(NormalizeMethodHex(token))) {
            // 7-Zip ZS custom codecs (including XChaCha20 variants) use method IDs
            // unknown to official 7z.dll; route the whole archive to ZS.
            return true;
        }
    }
    return false;
}

bool IsOfficialOnlyLzxExtension(const std::wstring& extensionLower)
{
    static constexpr const wchar_t* kExtensions[] = {
        L"cab",
        L"chm", L"chi", L"chq", L"chw",
        L"hxs", L"hxi", L"hxr", L"hxq", L"hxw", L"lit",
        L"wim", L"swm", L"esd", L"ppkg",
    };
    for (const wchar_t* candidate : kExtensions) {
        if (extensionLower == candidate)
            return true;
    }
    return false;
}

bool IsOfficialOnlyLzxMagic(const unsigned char* data, size_t size)
{
    auto startsWith = [&](const char* signature, size_t length) {
        return data && size >= length && std::memcmp(data, signature, length) == 0;
    };
    return startsWith("MSCF", 4) ||          // CAB
           startsWith("ITSF", 4) ||          // CHM (ITSF/ITSS containers)
           startsWith("ITOL", 4) ||          // HXS/LIT (ITOL/ITLS)
           startsWith("ITLS", 4) ||
           startsWith("MSWIM\0\0\0", 8);     // WIM/SWM/ESD/PPKG
}

bool IsOfficialOnlyLzxHandlerName(const std::wstring& handlerName)
{
    static constexpr const wchar_t* kHandlers[] = {
        L"Cab", L"Chm", L"Hxs", L"Wim",
    };
    for (const wchar_t* candidate : kHandlers) {
        if (_wcsicmp(handlerName.c_str(), candidate) == 0)
            return true;
    }
    return false;
}

bool OfficialOpenShouldYieldToZs(hz::IInArchive*, const std::wstring&)
{
    // Single-kernel architecture: official 7-Zip 26.06+ handles ALL container formats
    // (including 7z+ZSTD/BROTLI/LZ4/LZ5/LIZARD and ZIP+ZSTD decode) directly via SetCodecs.
    return false;
}

} // namespace hz::routing
