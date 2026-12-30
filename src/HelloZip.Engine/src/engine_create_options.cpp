#include "internal.h"
#include "engine_compress_internal.h"
#include "engine_routing.h"

#include <algorithm>
#include <cerrno>
#include <cwchar>
#include <cwctype>
#include <new>
#include <string>
#include <vector>

namespace {

bool ParseBool(const std::wstring& value, bool* out)
{
    const std::wstring v = LowerAscii(Trim(value));
    if (v == L"1" || v == L"true" || v == L"on" || v == L"yes") {
        *out = true;
        return true;
    }
    if (v == L"0" || v == L"false" || v == L"off" || v == L"no") {
        *out = false;
        return true;
    }
    return false;
}

bool ParseUnsigned(const std::wstring& value, uint32_t minimum, uint32_t maximum, uint32_t* out)
{
    const std::wstring v = Trim(value);
    if (v.empty())
        return false;
    wchar_t* end = nullptr;
    errno = 0;
    const unsigned long parsed = std::wcstoul(v.c_str(), &end, 10);
    if (errno != 0 || end == v.c_str() || *end != L'\0')
        return false;
    if (parsed < minimum || parsed > maximum)
        return false;
    *out = static_cast<uint32_t>(parsed);
    return true;
}

bool ParseVolumeSize(const std::wstring& value, uint64_t* out)
{
    if (!out)
        return false;
    std::wstring v = LowerAscii(Trim(value));
    if (v == L"off" || v == L"none" || v == L"0") {
        *out = 0;
        return true;
    }
    uint64_t multiplier = 1;
    if (!v.empty()) {
        switch (v.back()) {
        case L'k': multiplier = 1024ull; v.pop_back(); break;
        case L'm': multiplier = 1024ull * 1024ull; v.pop_back(); break;
        case L'g': multiplier = 1024ull * 1024ull * 1024ull; v.pop_back(); break;
        case L't': multiplier = 1024ull * 1024ull * 1024ull * 1024ull; v.pop_back(); break;
        default: break;
        }
    }
    if (v.empty())
        return false;
    uint64_t amount = 0;
    for (wchar_t c : v) {
        if (c < L'0' || c > L'9')
            return false;
        const uint64_t digit = static_cast<uint64_t>(c - L'0');
        if (amount > (UINT64_MAX - digit) / 10)
            return false;
        amount = amount * 10 + digit;
    }
    if (amount == 0 || amount > (UINT64_MAX / multiplier))
        return false;
    *out = amount * multiplier;
    return true;
}

bool ParseSolidSpec(const std::wstring& value, OptionSpec* out)
{
    if (!out)
        return false;
    bool boolVal = false;
    if (ParseBool(value, &boolVal)) {
        out->name = L"s";
        out->kind = OptKind::Bool;
        out->boolValue = boolVal;
        return true;
    }
    // Validate 7-Zip -ms syntax: [e][{N}f][{N}[b|k|m|g|t]] (at least one component).
    const std::wstring v = LowerAscii(Trim(value));
    if (v.empty())
        return false;
    size_t pos = 0;
    bool hasAny = false;
    if (v[pos] == L'e') {
        hasAny = true;
        ++pos;
    }
    bool sawFiles = false;
    bool sawSize = false;
    while (pos < v.size()) {
        const size_t numStart = pos;
        uint64_t amount = 0;
        while (pos < v.size() && v[pos] >= L'0' && v[pos] <= L'9') {
            const uint64_t digit = static_cast<uint64_t>(v[pos] - L'0');
            if (amount > (UINT64_MAX - digit) / 10)
                return false;
            amount = amount * 10 + digit;
            ++pos;
        }
        if (pos == numStart || amount == 0)
            return false;
        if (pos >= v.size())
            return false;
        const wchar_t unit = v[pos++];
        if (unit == L'f') {
            if (sawFiles || sawSize)
                return false;
            sawFiles = true;
            hasAny = true;
        } else if (unit == L'b' || unit == L'k' || unit == L'm' || unit == L'g' || unit == L't') {
            if (sawSize)
                return false;
            uint64_t mult = 1;
            switch (unit) {
            case L'k': mult = 1024ull; break;
            case L'm': mult = 1024ull * 1024ull; break;
            case L'g': mult = 1024ull * 1024ull * 1024ull; break;
            case L't': mult = 1024ull * 1024ull * 1024ull * 1024ull; break;
            default: break;
            }
            if (amount > (UINT64_MAX / mult))
                return false;
            sawSize = true;
            hasAny = true;
        } else {
            return false;
        }
    }
    if (!hasAny)
        return false;
    out->name = L"s";
    out->kind = OptKind::String;
    out->stringValue = v;
    return true;
}

} // namespace

HRESULT ParseOptions(
    HZ_Engine* engine, const std::wstring& formatLower, const wchar_t* optionsKv,
    bool passwordDefined, bool encryptHeaders, std::vector<OptionSpec>* out,
    bool* outOverwrite, bool* outAppend, uint64_t* outVolumeSize)
{
    out->clear();
    if (outOverwrite)
        *outOverwrite = false;
    if (outAppend)
        *outAppend = false;
    if (outVolumeSize)
        *outVolumeSize = 0;
    bool hasEncryptionMethod = false;
    if (optionsKv && optionsKv[0]) {
        const std::wstring all = optionsKv;
        size_t start = 0;
        while (start <= all.size()) {
            size_t end = all.find_first_of(L";\r\n", start);
            if (end == std::wstring::npos)
                end = all.size();
            const std::wstring token = Trim(all.substr(start, end - start));
            start = end + 1;
            if (token.empty())
                continue;
            const size_t equals = token.find(L'=');
            if (equals == std::wstring::npos)
                return FailEngine(
                    engine, E_INVALIDARG, L"Option '%s' must use key=value syntax", token.c_str());
            const std::wstring key = LowerAscii(Trim(token.substr(0, equals)));
            const std::wstring value = Trim(token.substr(equals + 1));
            if (key.empty() || value.empty())
                return FailEngine(
                    engine, E_INVALIDARG, L"Option '%s' has an empty key or value", token.c_str());

            OptionSpec spec;
            if (key == L"level" || key == L"x") {
                uint32_t parsed = 0;
                if (!ParseUnsigned(value, 0, 22, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid level '%s' (expected 0..22)", value.c_str());
                spec.name = L"x";
                spec.kind = OptKind::UInt;
                spec.uintValue = parsed;
            } else if (key == L"method" || key == L"m") {
                spec.name = L"m";
                spec.kind = OptKind::String;
                spec.stringValue = value;
            } else if (key == L"threads" || key == L"mt") {
                uint32_t parsed = 0;
                if (!ParseUnsigned(value, 1, 256, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid threads '%s' (expected 1..256)", value.c_str());
                spec.name = L"mt";
                spec.kind = OptKind::UInt;
                spec.uintValue = parsed;
            } else if (key == L"solid" || key == L"s") {
                if (formatLower != L"7z")
                    return FailEngine(engine, E_INVALIDARG, L"Option '%s' is only supported for 7z", key.c_str());
                if (!ParseSolidSpec(value, &spec))
                    return FailEngine(
                        engine, E_INVALIDARG,
                        L"Invalid solid setting '%s' (expected 0/1/on/off or [e][Nf][N{b|k|m|g|t}])",
                        value.c_str());
            } else if (key == L"dict" || key == L"dictionary" || key == L"d") {
                spec.name = L"d";
                spec.kind = OptKind::String;
                spec.stringValue = value;
            } else if (key == L"fb" || key == L"order") {
                uint32_t parsed = 0;
                if (!ParseUnsigned(value, 2, 273, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid word size '%s' (expected 2..273)", value.c_str());
                spec.name = L"fb";
                spec.kind = OptKind::UInt;
                spec.uintValue = parsed;
            } else if (key == L"tm" || key == L"tc" || key == L"ta") {
                bool parsed = false;
                if (!ParseBool(value, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid boolean '%s' for %s", value.c_str(), key.c_str());
                spec.name = key;
                spec.kind = OptKind::Bool;
                spec.boolValue = parsed;
            } else if (key == L"snl" || key == L"snh" || key == L"sns" || key == L"snt") {
                // Removed on purpose: the engine does not collect link/ADS/security
                // properties, so these options used to be forwarded to the 7z handler
                // and made compression fail. They are rejected as unsupported options
                // and are never passed to the handler (raw=... remains an unchecked
                // expert escape hatch).
                return FailEngine(
                    engine, E_NOTIMPL,
                    L"Option '%s' is not supported; links, alternate data streams and "
                    L"security descriptors are not stored by this engine", key.c_str());
            } else if (key == L"raw") {
                // Space-separated custom 7-Zip ISetProperties key=value tokens.
                size_t rs = 0;
                while (rs < value.size()) {
                    while (rs < value.size() && std::iswspace(value[rs]))
                        ++rs;
                    if (rs >= value.size())
                        break;
                    size_t re = rs;
                    while (re < value.size() && !std::iswspace(value[re]))
                        ++re;
                    const std::wstring rawTok = value.substr(rs, re - rs);
                    rs = re;
                    const size_t eq = rawTok.find(L'=');
                    if (eq == std::wstring::npos || eq == 0 || eq + 1 >= rawTok.size()) {
                        return FailEngine(
                            engine, E_INVALIDARG,
                            L"Invalid custom parameter '%s' (expected key=value)", rawTok.c_str());
                    }
                    OptionSpec rawSpec;
                    rawSpec.name = LowerAscii(rawTok.substr(0, eq));
                    const std::wstring rawVal = rawTok.substr(eq + 1);
                    if (formatLower == L"7z" && (rawSpec.name == L"solid" || rawSpec.name == L"s")) {
                        if (!ParseSolidSpec(rawVal, &rawSpec)) {
                            return FailEngine(
                                engine, E_INVALIDARG,
                                L"Invalid solid setting '%s' (expected 0/1/on/off or [e][Nf][N{b|k|m|g|t}])",
                                rawVal.c_str());
                        }
                        out->push_back(std::move(rawSpec));
                        continue;
                    }
                    bool bVal = false;
                    uint32_t uVal = 0;
                    if (ParseBool(rawVal, &bVal) && (LowerAscii(rawVal) == L"on" || LowerAscii(rawVal) == L"off" || LowerAscii(rawVal) == L"true" || LowerAscii(rawVal) == L"false")) {
                        rawSpec.kind = OptKind::Bool;
                        rawSpec.boolValue = bVal;
                    } else if (ParseUnsigned(rawVal, 0, 1000000u, &uVal)) {
                        rawSpec.kind = OptKind::UInt;
                        rawSpec.uintValue = uVal;
                    } else {
                        rawSpec.kind = OptKind::String;
                        rawSpec.stringValue = rawVal;
                    }
                    out->push_back(std::move(rawSpec));
                }
                continue;
            } else if (key == L"em" || key == L"encryptmethod") {
                spec.name = L"em";
                spec.kind = OptKind::String;
                spec.stringValue = value;
                spec.isEncryptionMethod = true;
                hasEncryptionMethod = true;
            } else if (key == L"overwrite") {
                bool parsed = false;
                if (!ParseBool(value, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid boolean '%s' for overwrite", value.c_str());
                if (outOverwrite)
                    *outOverwrite = parsed;
                continue;
            } else if (key == L"append") {
                bool parsed = false;
                if (!ParseBool(value, &parsed))
                    return FailEngine(engine, E_INVALIDARG, L"Invalid boolean '%s' for append", value.c_str());
                if (outAppend)
                    *outAppend = parsed;
                continue;
            } else if (key == L"volume") {
                uint64_t parsed = 0;
                if (!ParseVolumeSize(value, &parsed))
                    return FailEngine(
                        engine, E_INVALIDARG,
                        L"Invalid volume size '%s' (examples: 16k, 64m, 1073741824)", value.c_str());
                if (outVolumeSize)
                    *outVolumeSize = parsed;
                continue;
            } else {
                return FailEngine(engine, E_INVALIDARG, L"Unknown compression option '%s'", key.c_str());
            }
            out->push_back(std::move(spec));
        }
    }

    if (formatLower == L"zip" && passwordDefined && !hasEncryptionMethod) {
        OptionSpec spec;
        spec.name = L"em";
        spec.kind = OptKind::String;
        spec.stringValue = L"AES256";
        out->push_back(std::move(spec));
    }
    if (encryptHeaders) {
        if (formatLower != L"7z")
            return FailEngine(engine, E_NOTIMPL, L"Encrypting file names is supported only for 7z");
        if (!passwordDefined)
            return FailEngine(engine, E_INVALIDARG, L"Encrypting headers requires a non-empty password");
        OptionSpec spec;
        spec.name = L"he";
        spec.kind = OptKind::Bool;
        spec.boolValue = true;
        out->push_back(std::move(spec));
    }
    return S_OK;
}

bool OptionsRequireZsBackend(const std::vector<OptionSpec>& options)
{
    for (const auto& option : options) {
        if (option.kind != OptKind::String || option.stringValue.empty())
            continue;
        if (hz::routing::ContainsZsMethodMarker(option.stringValue))
            return true;
    }
    return false;
}

HZ_Backend* SelectCreationBackend(
    HZ_Engine* engine, const std::wstring& formatLower, const std::vector<OptionSpec>&)
{
    // Only the 6 single-stream formats (zstd/brotli/lz4/lz5/lizard/lzip) are created
    // through HelloZip.Codecs.dll; ALL container creation (including 7z+ZSTD/BROTLI/
    // LZ4/LZ5/LIZARD) goes through the official 7-Zip 26.06+ DLL via SetCodecs.
    if (hz::routing::IsZsOnlyStreamFormat(formatLower))
        return &engine->zs;
    return &engine->official;
}

HRESULT ApplySetProperties(
    HZ_Engine* engine, hz::IOutArchive* outArchive,
    const std::wstring& formatName, const std::vector<OptionSpec>& options)
{
    if (options.empty())
        return S_OK;
    hz::ISetProperties* rawSetProps = nullptr;
    HRESULT hr = outArchive->QueryInterface(
        hz::iid::ISetProperties, reinterpret_cast<void**>(&rawSetProps));
    if (FAILED(hr) || !rawSetProps) {
        return FailEngine(
            engine, E_NOTIMPL,
            L"Format '%s' does not expose ISetProperties for compression options",
            formatName.c_str());
    }
    hz::ComPtr<hz::ISetProperties> setProps(rawSetProps);
    std::vector<std::wstring> names;
    names.reserve(options.size());
    std::vector<const wchar_t*> namePtrs;
    namePtrs.reserve(options.size());
    std::vector<PROPVARIANT> values(options.size());
    for (size_t i = 0; i < options.size(); ++i)
        hz::InitProp(&values[i]);
    auto clearValues = [&]() {
        for (auto& value : values)
            hz::ClearProp(&value);
    };
    for (const auto& option : options)
        names.push_back(option.name);
    for (size_t i = 0; i < options.size(); ++i) {
        namePtrs.push_back(names[i].c_str());
        const OptionSpec& option = options[i];
        if (option.kind == OptKind::UInt) {
            hz::SetPropU32(&values[i], option.uintValue);
        } else if (option.kind == OptKind::Bool) {
            hz::SetPropBool(&values[i], option.boolValue);
        } else {
            hr = hz::SetPropBstr(&values[i], option.stringValue.c_str());
            if (FAILED(hr)) {
                clearValues();
                return FailEngine(engine, hr, L"Out of memory while building compression options");
            }
        }
    }
    hr = setProps->SetProperties(
        namePtrs.data(), values.data(), static_cast<UInt32>(values.size()));
    clearValues();
    if (FAILED(hr)) {
        return FailEngine(
            engine, hr,
            L"Format '%s' rejected the compression options", formatName.c_str());
    }
    return S_OK;
}

void AppendEncryptionMutationOptions(
    const std::wstring& fmtLower, bool passwordDefined, bool existingHeadersEncrypted,
    int32_t encryptHeadersMode, std::vector<OptionSpec>* options)
{
    if (!passwordDefined)
        return;
    if (fmtLower == L"7z") {
        const bool wantHe = encryptHeadersMode > 0 || (encryptHeadersMode < 0 && existingHeadersEncrypted);
        if (encryptHeadersMode >= 0 || wantHe) {
            OptionSpec he;
            he.name = L"he";
            he.kind = OptKind::Bool;
            he.boolValue = wantHe;
            options->push_back(std::move(he));
        }
    } else if (fmtLower == L"zip") {
        OptionSpec em;
        em.name = L"em";
        em.kind = OptKind::String;
        em.stringValue = L"AES256";
        options->push_back(std::move(em));
    }
}
