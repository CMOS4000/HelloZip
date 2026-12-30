#include "codecs_com.h"

#include <array>
#include <cstring>

namespace {

constexpr Byte kLzipMagic[5] = {'L', 'Z', 'I', 'P', 1};
constexpr size_t kLzipHeaderSize = 6;
constexpr size_t kLzipTrailerSize = 20;

UInt32 ReadLe32(const Byte* p) noexcept
{
    return static_cast<UInt32>(p[0]) |
           (static_cast<UInt32>(p[1]) << 8) |
           (static_cast<UInt32>(p[2]) << 16) |
           (static_cast<UInt32>(p[3]) << 24);
}

UInt64 ReadLe64(const Byte* p) noexcept
{
    return static_cast<UInt64>(ReadLe32(p)) |
           (static_cast<UInt64>(ReadLe32(p + 4)) << 32);
}

UInt32 Crc32Update(UInt32 crc, const Byte* data, size_t len) noexcept
{
    static const std::array<UInt32, 256> kTable = []() {
        std::array<UInt32, 256> t{};
        for (UInt32 i = 0; i < 256; ++i) {
            UInt32 v = i;
            for (int b = 0; b < 8; ++b)
                v = (v & 1u) ? ((v >> 1) ^ 0xEDB88320u) : (v >> 1);
            t[i] = v;
        }
        return t;
    }();
    for (size_t i = 0; i < len; ++i)
        crc = (crc >> 8) ^ kTable[(crc ^ data[i]) & 0xFFu];
    return crc;
}

class OutStreamWithCrc final : public hzc::ISequentialOutStream {
public:
    explicit OutStreamWithCrc(hzc::ISequentialOutStream* inner) noexcept : inner_(inner)
    {
        if (inner_) inner_->AddRef();
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hzc::IsIid(r, IID_IUnknown) || hzc::IsIid(r, hzc::iid::ISequentialOutStream)) {
            *ppv = static_cast<hzc::ISequentialOutStream*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs_.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG n = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (n == 0) delete this;
        return n;
    }

    HRESULT STDMETHODCALLTYPE Write(const void* data, UInt32 size, UInt32* processed) override
    {
        UInt32 wrote = 0;
        const HRESULT hr = inner_ ? inner_->Write(data, size, &wrote) : S_OK;
        if (wrote > 0 && data) {
            crc_ = Crc32Update(crc_, static_cast<const Byte*>(data), wrote);
            size_ += wrote;
        }
        if (processed) *processed = inner_ ? wrote : size;
        return hr;
    }

    UInt32 GetCrc() const noexcept { return crc_ ^ 0xFFFFFFFFu; }
    UInt64 GetSize() const noexcept { return size_; }
    void ResetStats() noexcept { crc_ = 0xFFFFFFFFu; size_ = 0; }

private:
    hzc::ComPtr<hzc::ISequentialOutStream> inner_;
    UInt32 crc_ = 0xFFFFFFFFu;
    UInt64 size_ = 0;
    std::atomic<ULONG> refs_{1};
};

// Wraps an lzip payload stream, stripping the 1 leading range-coder byte expected
// by official 7-Zip's raw LZMA1 decoder (Wait: lzip uses standard 5-byte initial
// range-coder byte 0x00 followed by 4-byte code, which IS identical to 7-Zip LZMA1!).
class LimitedInStream final : public hzc::ISequentialInStream {
public:
    LimitedInStream(hzc::ISequentialInStream* inner, UInt64 limit) noexcept
        : inner_(inner), remaining_(limit)
    {
        if (inner_) inner_->AddRef();
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hzc::IsIid(r, IID_IUnknown) || hzc::IsIid(r, hzc::iid::ISequentialInStream)) {
            *ppv = static_cast<hzc::ISequentialInStream*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs_.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG n = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (n == 0) delete this;
        return n;
    }

    HRESULT STDMETHODCALLTYPE Read(void* data, UInt32 size, UInt32* processed) override
    {
        if (remaining_ == 0) {
            if (processed) *processed = 0;
            return S_OK;
        }
        const UInt32 req = (size > remaining_) ? static_cast<UInt32>(remaining_) : size;
        UInt32 got = 0;
        const HRESULT hr = inner_->Read(data, req, &got);
        if (got > 0)
            remaining_ -= got;
        if (processed) *processed = got;
        return hr;
    }

private:
    hzc::ComPtr<hzc::ISequentialInStream> inner_;
    UInt64 remaining_;
    std::atomic<ULONG> refs_{1};
};

// Minimal read-only lzip (.lz) handler delegating LZMA1 decoding to the host's
// official 7z-official.dll CreateDecoder (zero duplicated LZMA C code).
class LzipHandler final : public hzc::IInArchive {
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hzc::IsIid(r, IID_IUnknown) || hzc::IsIid(r, hzc::iid::IInArchive)) {
            *ppv = static_cast<hzc::IInArchive*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs_.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG n = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (n == 0) delete this;
        return n;
    }

    HRESULT STDMETHODCALLTYPE Open(
        hzc::IInStream* stream, const UInt64*, hzc::IArchiveOpenCallback*) override
    {
        Close();
        if (!stream) return E_POINTER;

        UInt64 startPos = 0;
        if (FAILED(stream->Seek(0, STREAM_SEEK_CUR, &startPos))) return S_FALSE;
        UInt64 endPos = 0;
        if (FAILED(stream->Seek(0, STREAM_SEEK_END, &endPos))) return S_FALSE;
        if (endPos < startPos || (endPos - startPos) < kLzipHeaderSize + kLzipTrailerSize)
            return S_FALSE;
        const UInt64 totalSize = endPos - startPos;
        if (FAILED(stream->Seek(static_cast<Int64>(startPos), STREAM_SEEK_SET, nullptr)))
            return S_FALSE;

        Byte hdr[kLzipHeaderSize]{};
        size_t got = kLzipHeaderSize;
        if (FAILED(hzc::ReadStreamFully(stream, hdr, &got)) || got != kLzipHeaderSize)
            return S_FALSE;
        if (std::memcmp(hdr, kLzipMagic, sizeof(kLzipMagic)) != 0)
            return S_FALSE;

        UInt32 dicSize = 0;
        if (!ParseDictSize(hdr[5], &dicSize))
            return S_FALSE;

        if (FAILED(stream->Seek(static_cast<Int64>(startPos), STREAM_SEEK_SET, nullptr)))
            return S_FALSE;

        stream->AddRef();
        stream_.reset(stream);
        startPos_ = startPos;
        packSize_ = totalSize;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Close() override
    {
        stream_.reset();
        startPos_ = 0;
        packSize_ = 0;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetNumberOfItems(UInt32* numItems) override
    {
        if (!numItems) return E_POINTER;
        *numItems = 1;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetProperty(UInt32, PROPID propID, PROPVARIANT* value) override
    {
        if (!value) return E_POINTER;
        PropVariantInit(value);
        if (propID == hzc::kPropIdPackSize && packSize_ > 0) {
            value->vt = VT_UI8;
            value->uhVal.QuadPart = packSize_;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Extract(
        const UInt32* indices, UInt32 numItems, Int32 testMode,
        hzc::IArchiveExtractCallback* extractCallback) override
    {
        if (!extractCallback || !stream_) return E_POINTER;
        const bool allItems = (numItems == static_cast<UInt32>(-1));
        if (!allItems) {
            if (numItems == 0) return S_OK;
            if (numItems != 1 || (indices && indices[0] != 0)) return E_INVALIDARG;
        }

        extractCallback->SetTotal(packSize_);
        hzc::ComPtr<hzc::ISequentialOutStream> rawOut;
        const Int32 askMode = testMode ? hzc::ask_mode::kTest : hzc::ask_mode::kExtract;
        HRESULT hr = extractCallback->GetStream(0, rawOut.put(), askMode);
        if (FAILED(hr)) return hr;
        if (!testMode && !rawOut) return S_OK;

        hr = extractCallback->PrepareOperation(askMode);
        if (FAILED(hr)) return hr;

        hzc::ComPtr<hzc::ICompressCoder> lzma;
        hr = hzc::CreateHostLzmaDecoder(lzma.put());
        if (FAILED(hr) || !lzma) {
            extractCallback->SetOperationResult(hzc::op_result::kUnsupportedMethod);
            return S_OK;
        }

        hzc::ComPtr<hzc::ICompressSetDecoderProperties2> setDecProps;
        if (FAILED(lzma->QueryInterface(hzc::iid::ICompressSetDecoderProperties2, reinterpret_cast<void**>(setDecProps.put()))) || !setDecProps) {
            extractCallback->SetOperationResult(hzc::op_result::kUnsupportedMethod);
            return S_OK;
        }

        hzc::ComPtr<OutStreamWithCrc> crcOut(new (std::nothrow) OutStreamWithCrc(rawOut.get()));
        if (!crcOut) return E_OUTOFMEMORY;

        hzc::ComPtr<hzc::ProgressAdapter> progress(new (std::nothrow) hzc::ProgressAdapter(extractCallback, /*isPack=*/false));
        UInt64 memberOffset = 0;
        Int32 opRes = hzc::op_result::kOK;

        while (memberOffset < packSize_) {
            if (packSize_ - memberOffset < kLzipHeaderSize + kLzipTrailerSize) {
                opRes = hzc::op_result::kDataError;
                break;
            }
            if (FAILED(stream_->Seek(static_cast<Int64>(startPos_ + memberOffset), STREAM_SEEK_SET, nullptr))) {
                opRes = hzc::op_result::kDataError;
                break;
            }
            Byte hdr[kLzipHeaderSize]{};
            size_t got = kLzipHeaderSize;
            if (FAILED(hzc::ReadStreamFully(stream_.get(), hdr, &got)) || got != kLzipHeaderSize) {
                opRes = hzc::op_result::kDataError;
                break;
            }
            UInt32 dicSize = 0;
            if (std::memcmp(hdr, kLzipMagic, sizeof(kLzipMagic)) != 0 || !ParseDictSize(hdr[5], &dicSize)) {
                opRes = (memberOffset == 0) ? hzc::op_result::kDataError : hzc::op_result::kDataAfterEnd;
                break;
            }

            // Standard lzip LZMA1 properties: lc=3, lp=0, pb=2 -> byte 0x5D (93)
            const Byte lzmaProps[5] = {
                93,
                static_cast<Byte>(dicSize & 0xFFu),
                static_cast<Byte>((dicSize >> 8) & 0xFFu),
                static_cast<Byte>((dicSize >> 16) & 0xFFu),
                static_cast<Byte>((dicSize >> 24) & 0xFFu),
            };
            if (FAILED(setDecProps->SetDecoderProperties2(lzmaProps, sizeof(lzmaProps)))) {
                opRes = hzc::op_result::kUnsupportedMethod;
                break;
            }

            crcOut->ResetStats();
            const UInt64 dataStart = memberOffset + kLzipHeaderSize;
            const UInt64 maxPayload = packSize_ - memberOffset - kLzipHeaderSize - kLzipTrailerSize;
            hzc::ComPtr<LimitedInStream> limited(new (std::nothrow) LimitedInStream(stream_.get(), maxPayload));
            if (!limited) return E_OUTOFMEMORY;

            const HRESULT codeHr = lzma->Code(limited.get(), crcOut.get(), &maxPayload, nullptr, progress.get());
            if (codeHr == E_ABORT || codeHr == E_OUTOFMEMORY)
                return codeHr;
            if (FAILED(codeHr)) {
                opRes = hzc::op_result::kDataError;
                break;
            }

            hzc::ComPtr<hzc::ICompressGetInStreamProcessedSize> getIn;
            UInt64 consumed = 0;
            if (SUCCEEDED(lzma->QueryInterface(hzc::iid::ICompressGetInStreamProcessedSize, reinterpret_cast<void**>(getIn.put()))) && getIn) {
                getIn->GetInStreamProcessedSize(&consumed);
            } else {
                opRes = hzc::op_result::kUnsupportedMethod;
                break;
            }
            if (consumed > maxPayload) {
                opRes = hzc::op_result::kDataError;
                break;
            }
            const UInt64 trailerOffset = dataStart + consumed;
            if (FAILED(stream_->Seek(static_cast<Int64>(startPos_ + trailerOffset), STREAM_SEEK_SET, nullptr))) {
                opRes = hzc::op_result::kDataError;
                break;
            }
            Byte trailer[kLzipTrailerSize]{};
            got = kLzipTrailerSize;
            if (FAILED(hzc::ReadStreamFully(stream_.get(), trailer, &got)) || got != kLzipTrailerSize) {
                opRes = hzc::op_result::kUnexpectedEnd;
                break;
            }
            const UInt32 expectedCrc = ReadLe32(trailer);
            const UInt64 expectedSize = ReadLe64(trailer + 4);
            const UInt64 expectedMemberSize = ReadLe64(trailer + 12);
            const UInt64 actualMemberSize = kLzipHeaderSize + consumed + kLzipTrailerSize;
            if (crcOut->GetSize() != expectedSize || actualMemberSize != expectedMemberSize) {
                opRes = hzc::op_result::kDataError;
                break;
            }
            if (crcOut->GetCrc() != expectedCrc) {
                opRes = hzc::op_result::kCRCError;
                break;
            }
            memberOffset += actualMemberSize;
        }

        rawOut.reset();
        return extractCallback->SetOperationResult(opRes);
    }

    HRESULT STDMETHODCALLTYPE GetArchiveProperty(PROPID, PROPVARIANT* value) override
    {
        if (!value) return E_POINTER;
        PropVariantInit(value);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetNumberOfProperties(UInt32* numProps) override
    {
        if (!numProps) return E_POINTER;
        *numProps = 1;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetPropertyInfo(UInt32 index, BSTR* name, PROPID* propID, VARTYPE* varType) override
    {
        if (!name || !propID || !varType) return E_POINTER;
        *name = nullptr;
        if (index == 0) { *propID = hzc::kPropIdPackSize; *varType = VT_UI8; return S_OK; }
        return E_INVALIDARG;
    }
    HRESULT STDMETHODCALLTYPE GetNumberOfArchiveProperties(UInt32* numProps) override
    {
        if (!numProps) return E_POINTER;
        *numProps = 0;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetArchivePropertyInfo(UInt32, BSTR*, PROPID*, VARTYPE*) override
    {
        return E_INVALIDARG;
    }

private:
    static bool ParseDictSize(Byte coded, UInt32* outSize) noexcept
    {
        UInt32 dic = 1u << (coded & 0x1Fu);
        dic -= (dic / 16u) * ((coded >> 5) & 7u);
        if (dic < (1u << 12) || dic > (1u << 29))
            return false;
        *outSize = dic;
        return true;
    }

    hzc::ComPtr<hzc::IInStream> stream_;
    UInt64 startPos_ = 0;
    UInt64 packSize_ = 0;
    std::atomic<ULONG> refs_{1};
};

} // namespace

namespace hzc {

HRESULT CreateLzipHandler(REFIID iid, void** out) noexcept
{
    if (!out) return E_POINTER;
    *out = nullptr;
    auto* obj = new (std::nothrow) LzipHandler();
    if (!obj) return E_OUTOFMEMORY;
    const HRESULT hr = obj->QueryInterface(iid, out);
    obj->Release();
    return hr;
}

} // namespace hzc
