#include "codecs_com.h"

#include <atomic>
#include <cstring>

namespace {

struct CodecEntry {
    uint64_t id;
    const wchar_t* name;
    hzc::CodecFactoryFn createDecoder;
    hzc::CodecFactoryFn createEncoder; // nullptr for read-only alias
    bool hideFromList;                 // true for ZIP method-93 compatibility alias
};

static constexpr CodecEntry kCodecs[] = {
    {hzc::kMethodIdZstd,         L"ZSTD",   &hzc::CreateZstdDecoder,   &hzc::CreateZstdEncoder,   false},
    {hzc::kMethodIdBrotli,       L"BROTLI", &hzc::CreateBrotliDecoder, &hzc::CreateBrotliEncoder, false},
    {hzc::kMethodIdLz4,          L"LZ4",    &hzc::CreateLz4Decoder,    &hzc::CreateLz4Encoder,    false},
    {hzc::kMethodIdLz5,          L"LZ5",    &hzc::CreateLz5Decoder,    &hzc::CreateLz5Encoder,    false},
    {hzc::kMethodIdLizard,       L"LIZARD", &hzc::CreateLizardDecoder, &hzc::CreateLizardEncoder, false},
    // Read-only alias so official 7z.dll can still extract method-93 ZSTD ZIP entries via SetCodecs.
    {hzc::kMethodIdZipZstdAlias, L"ZSTD",   &hzc::CreateZstdDecoder,   nullptr,                   true},
};

struct FormatEntry {
    const wchar_t* name;
    const GUID* clsid;
    const wchar_t* ext;
    const wchar_t* addExt;
    bool update;
    bool keepName;
    const Byte* sig;
    UINT sigLen;
    const Byte* multiSig;
    UINT multiSigLen;
    hzc::CodecFactoryFn createDecoder;
    hzc::CodecFactoryFn createEncoder;
    bool isZstd;
    bool isLzip;
};

static constexpr Byte kLzipSig[] = {'L', 'Z', 'I', 'P', 1};
static constexpr Byte kZstdMultiSig[] = {
    4, 0x28, 0xB5, 0x2F, 0xFD,
    4, 0x1E, 0xB5, 0x2F, 0xFD,
    4, 0x22, 0xB5, 0x2F, 0xFD,
    4, 0x23, 0xB5, 0x2F, 0xFD,
    4, 0x24, 0xB5, 0x2F, 0xFD,
    4, 0x25, 0xB5, 0x2F, 0xFD,
    4, 0x26, 0xB5, 0x2F, 0xFD,
    4, 0x27, 0xB5, 0x2F, 0xFD,
    4, 0x50, 0x2A, 0x4D, 0x18,
};
static constexpr Byte kLz4MultiSig[] = {4, 0x04, 0x22, 0x4D, 0x18, 4, 0x50, 0x2A, 0x4D, 0x18};
static constexpr Byte kLz5MultiSig[] = {4, 0x05, 0x22, 0x4D, 0x18, 4, 0x50, 0x2A, 0x4D, 0x18};
static constexpr Byte kLizardMultiSig[] = {4, 0x06, 0x22, 0x4D, 0x18, 4, 0x50, 0x2A, 0x4D, 0x18};

static constexpr FormatEntry kFormats[] = {
    {L"zstd",   &hzc::clsid::Zstd,   L"zst zstd tzst tzstd", L"* * .tar .tar", true,  true, nullptr, 0, kZstdMultiSig,   sizeof(kZstdMultiSig),   &hzc::CreateZstdDecoder,   &hzc::CreateZstdEncoder,   true,  false},
    {L"brotli", &hzc::clsid::Brotli, L"br brotli tbr",       L"",              true,  true, nullptr, 0, nullptr,         0,                       &hzc::CreateBrotliDecoder, &hzc::CreateBrotliEncoder, false, false},
    {L"lz4",    &hzc::clsid::Lz4,    L"lz4 tlz4",            L"* .tar",        true,  true, nullptr, 0, kLz4MultiSig,    sizeof(kLz4MultiSig),    &hzc::CreateLz4Decoder,    &hzc::CreateLz4Encoder,    false, false},
    {L"lz5",    &hzc::clsid::Lz5,    L"lz5 tlz5",            L"* .tar",        true,  true, nullptr, 0, kLz5MultiSig,    sizeof(kLz5MultiSig),    &hzc::CreateLz5Decoder,    &hzc::CreateLz5Encoder,    false, false},
    {L"lizard", &hzc::clsid::Lizard, L"liz tliz",            L"* .tar",        true,  true, nullptr, 0, kLizardMultiSig, sizeof(kLizardMultiSig), &hzc::CreateLizardDecoder, &hzc::CreateLizardEncoder, false, false},
    {L"lzip",   &hzc::clsid::Lzip,   L"lz tlz",              L"* .tar",        false, true, kLzipSig, sizeof(kLzipSig), nullptr, 0, nullptr, nullptr, false, true},
};

// Host codec table (used solely by the lzip handler to reuse official 7z.dll's LZMA decoder).
std::atomic<hzc::ICompressCodecsInfo*> g_hostCodecs{nullptr};

bool CheckMultiSig(const Byte* multi, UINT multiLen, const Byte* data, size_t size) noexcept
{
    size_t pos = 0;
    while (pos < multiLen) {
        const size_t len = multi[pos++];
        if (len == 0 || pos + len > multiLen)
            break;
        if (size >= len && std::memcmp(data, multi + pos, len) == 0)
            return true;
        pos += len;
    }
    return false;
}

} // namespace

namespace hzc {

HRESULT CreateHostLzmaDecoder(ICompressCoder** out) noexcept
{
    if (!out) return E_POINTER;
    *out = nullptr;
    ICompressCodecsInfo* host = g_hostCodecs.load(std::memory_order_acquire);
    if (!host)
        return E_NOTIMPL;
    UInt32 count = 0;
    if (FAILED(host->GetNumMethods(&count)))
        return E_FAIL;
    for (UInt32 i = 0; i < count; ++i) {
        PROPVARIANT pid{};
        PropVariantInit(&pid);
        const HRESULT hr = host->GetProperty(i, method_prop::kID, &pid);
        uint64_t id = 0;
        const bool ok = SUCCEEDED(hr) && TryReadUInt64Prop(pid, &id);
        PropVariantClear(&pid);
        if (ok && id == kMethodIdLzma) {
            return host->CreateDecoder(i, &iid::ICompressCoder, reinterpret_cast<void**>(out));
        }
    }
    return E_NOTIMPL;
}

} // namespace hzc

extern "C" {

HRESULT WINAPI HZ_Codecs_SetHostCodecs(hzc::ICompressCodecsInfo* hostCodecs)
{
    if (hostCodecs)
        hostCodecs->AddRef();
    hzc::ICompressCodecsInfo* prev = g_hostCodecs.exchange(hostCodecs, std::memory_order_acq_rel);
    if (prev)
        prev->Release();
    return S_OK;
}

HRESULT WINAPI GetNumberOfMethods(UInt32* numMethods)
{
    if (!numMethods) return E_POINTER;
    *numMethods = static_cast<UInt32>(sizeof(kCodecs) / sizeof(kCodecs[0]));
    return S_OK;
}

HRESULT WINAPI GetMethodProperty(UInt32 index, PROPID propID, PROPVARIANT* value)
{
    if (!value) return E_POINTER;
    PropVariantInit(value);
    if (index >= (sizeof(kCodecs) / sizeof(kCodecs[0])))
        return E_INVALIDARG;
    const auto& c = kCodecs[index];
    switch (propID) {
        case hzc::method_prop::kID:
            value->vt = VT_UI8;
            value->uhVal.QuadPart = c.id;
            return S_OK;
        case hzc::method_prop::kName:
            return hzc::SetBstrProp(value, c.name);
        case hzc::method_prop::kDecoder: {
            if (!c.createDecoder) return S_OK;
            const GUID g = hzc::clsid::MakeCodecClsid(static_cast<uint32_t>(c.id));
            return hzc::SetByteStringProp(value, &g, sizeof(g));
        }
        case hzc::method_prop::kEncoder: {
            if (!c.createEncoder) return S_OK;
            const GUID g = hzc::clsid::MakeCodecClsid(static_cast<uint32_t>(c.id));
            return hzc::SetByteStringProp(value, &g, sizeof(g));
        }
        case hzc::method_prop::kDecoderIsAssigned:
            value->vt = VT_BOOL;
            value->boolVal = c.createDecoder ? VARIANT_TRUE : VARIANT_FALSE;
            return S_OK;
        case hzc::method_prop::kEncoderIsAssigned:
            value->vt = VT_BOOL;
            value->boolVal = c.createEncoder ? VARIANT_TRUE : VARIANT_FALSE;
            return S_OK;
        case hzc::method_prop::kIsFilter:
            value->vt = VT_BOOL;
            value->boolVal = VARIANT_FALSE;
            return S_OK;
        case hzc::method_prop::kPackStreams:
        case hzc::method_prop::kUnpackStreams:
            value->vt = VT_UI4;
            value->ulVal = 1;
            return S_OK;
        case hzc::method_prop::kDescription:
            // Mark compatibility alias in description so callers can skip duplicating it in UI lists.
            return hzc::SetBstrProp(value, c.hideFromList ? L"zip-zstd-alias" : L"");
        default:
            return S_OK;
    }
}

HRESULT WINAPI CreateDecoder(UInt32 index, const GUID* iid, void** outObject)
{
    if (!iid || !outObject) return E_POINTER;
    *outObject = nullptr;
    if (index >= (sizeof(kCodecs) / sizeof(kCodecs[0])) || !kCodecs[index].createDecoder)
        return E_NOTIMPL;
    return kCodecs[index].createDecoder(*iid, outObject);
}

HRESULT WINAPI CreateEncoder(UInt32 index, const GUID* iid, void** outObject)
{
    if (!iid || !outObject) return E_POINTER;
    *outObject = nullptr;
    if (index >= (sizeof(kCodecs) / sizeof(kCodecs[0])) || !kCodecs[index].createEncoder)
        return E_NOTIMPL;
    return kCodecs[index].createEncoder(*iid, outObject);
}

HRESULT WINAPI GetNumberOfFormats(UInt32* numFormats)
{
    if (!numFormats) return E_POINTER;
    *numFormats = static_cast<UInt32>(sizeof(kFormats) / sizeof(kFormats[0]));
    return S_OK;
}

HRESULT WINAPI GetHandlerProperty2(UInt32 index, PROPID propID, PROPVARIANT* value)
{
    if (!value) return E_POINTER;
    PropVariantInit(value);
    if (index >= (sizeof(kFormats) / sizeof(kFormats[0])))
        return E_INVALIDARG;
    const auto& f = kFormats[index];
    switch (propID) {
        case hzc::arc_prop::kName:
            return hzc::SetBstrProp(value, f.name);
        case hzc::arc_prop::kClassID:
            return hzc::SetByteStringProp(value, f.clsid, sizeof(GUID));
        case hzc::arc_prop::kExtension:
            return hzc::SetBstrProp(value, f.ext);
        case hzc::arc_prop::kAddExtension:
            return f.addExt[0] ? hzc::SetBstrProp(value, f.addExt) : S_OK;
        case hzc::arc_prop::kUpdate:
            value->vt = VT_BOOL;
            value->boolVal = f.update ? VARIANT_TRUE : VARIANT_FALSE;
            return S_OK;
        case hzc::arc_prop::kKeepName:
            value->vt = VT_BOOL;
            value->boolVal = f.keepName ? VARIANT_TRUE : VARIANT_FALSE;
            return S_OK;
        case hzc::arc_prop::kSignature:
            return (f.sig && f.sigLen > 0) ? hzc::SetByteStringProp(value, f.sig, f.sigLen) : S_OK;
        case hzc::arc_prop::kMultiSignature:
            return (f.multiSig && f.multiSigLen > 0) ? hzc::SetByteStringProp(value, f.multiSig, f.multiSigLen) : S_OK;
        case hzc::arc_prop::kSignatureOffset:
            value->vt = VT_UI4;
            value->ulVal = 0;
            return S_OK;
        case hzc::arc_prop::kFlags:
            value->vt = VT_UI4;
            value->ulVal = 0;
            return S_OK;
        default:
            return S_OK;
    }
}

UInt32 WINAPI GetIsArc(UInt32 index, const Byte* data, size_t size)
{
    if (!data || size == 0 || index >= (sizeof(kFormats) / sizeof(kFormats[0])))
        return 0;
    const auto& f = kFormats[index];
    if (f.sig && f.sigLen > 0)
        return (size >= f.sigLen && std::memcmp(data, f.sig, f.sigLen) == 0) ? 1u : 0u;
    if (f.multiSig && f.multiSigLen > 0)
        return CheckMultiSig(f.multiSig, f.multiSigLen, data, size) ? 1u : 0u;
    return 0;
}

HRESULT WINAPI CreateObject(const GUID* clsid, const GUID* iid, void** outObject)
{
    if (!clsid || !iid || !outObject) return E_POINTER;
    *outObject = nullptr;
    for (const auto& f : kFormats) {
        if (hzc::IsIid(*clsid, *f.clsid)) {
            if (f.isLzip)
                return hzc::CreateLzipHandler(*iid, outObject);
            return hzc::CreateStreamArchiveHandler(
                f.name, f.createDecoder, f.createEncoder, f.isZstd, *iid, outObject);
        }
    }
    return CLASS_E_CLASSNOTAVAILABLE;
}

} // extern "C"
