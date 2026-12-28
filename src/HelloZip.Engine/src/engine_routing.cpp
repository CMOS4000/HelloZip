#include "engine_routing.h"

#include <cstring>
#include <cwchar>
#include <cwctype>

namespace hz::routing {

namespace {

constexpr PROPID kPidMethod = 22;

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
    static constexpr const wchar_t* kExtensions[] = {
        L"br", L"brotli", L"tbr", L"lz4", L"tlz4", L"lz5", L"tlz5",
        L"liz", L"tliz", L"lz", L"tlz", L"zst", L"zstd", L"tzst", L"tzstd",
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
        L"zstd", L"brotli", L"lz4", L"lz5", L"lizard", L"flzma2",
        L"xchacha", L"aegis", L"ascon",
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

bool OfficialOpenShouldYieldToZs(hz::IInArchive* iface, const std::wstring& formatName)
{
    const std::wstring lower = LowerCopy(formatName);
    if (IsOfficialOnlyLzxHandlerName(lower))
        return false;
    if (IsZsOnlyStreamFormat(lower))
        return true;
    const bool sevenZip = lower == L"7z";
    const bool zip = lower == L"zip";
    if ((!sevenZip && !zip) || !iface)
        return false;

    UInt32 count = 0;
    if (FAILED(iface->GetNumberOfItems(&count)))
        return false;
    // The caller rejects archives above kMaxArchiveItems before yielding; never walk an
    // unbounded declared item count during the pre-yield method scan (ENG-06).
    if (count > kMaxArchiveItems)
        return false;
    for (UInt32 i = 0; i < count; ++i) {
        hz::PropGuard method;
        if (FAILED(iface->GetProperty(i, kPidMethod, &method.value)))
            continue;
        std::wstring text;
        if (PropVariantToString(method.value, &text) && MethodStringNeedsZs(text, sevenZip))
            return true;
    }
    return false;
}

} // namespace hz::routing
