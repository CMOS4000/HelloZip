#include "codecs_com.h"

#include <cstring>
#include <cwchar>
#include <cwctype>

namespace {

// Minimal single-stream IInArchive / IOutArchive / IArchiveOpenSeq / ISetProperties
// handler wrapping one codec (zstd, brotli, lz4, lz5, lizard).
class StreamArchiveHandler final :
    public hzc::IInArchive,
    public hzc::IArchiveOpenSeq,
    public hzc::IOutArchive,
    public hzc::ISetProperties {
public:
    StreamArchiveHandler(
        const wchar_t* formatName,
        hzc::CodecFactoryFn createDecoder,
        hzc::CodecFactoryFn createEncoder,
        bool isZstdFormat) noexcept
        : formatName_(formatName),
          createDecoder_(createDecoder),
          createEncoder_(createEncoder),
          isZstdFormat_(isZstdFormat)
    {
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hzc::IsIid(r, IID_IUnknown) || hzc::IsIid(r, hzc::iid::IInArchive)) {
            *ppv = static_cast<hzc::IInArchive*>(this);
        } else if (hzc::IsIid(r, hzc::iid::IArchiveOpenSeq)) {
            *ppv = static_cast<hzc::IArchiveOpenSeq*>(this);
        } else if (hzc::IsIid(r, hzc::iid::IOutArchive)) {
            *ppv = static_cast<hzc::IOutArchive*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ISetProperties)) {
            *ppv = static_cast<hzc::ISetProperties*>(this);
        } else {
            return E_NOINTERFACE;
        }
        AddRef();
        return S_OK;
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
        if (!stream)
            return E_POINTER;

        UInt64 startPos = 0;
        if (FAILED(stream->Seek(0, STREAM_SEEK_CUR, &startPos)))
            return S_FALSE;
        UInt64 endPos = 0;
        if (FAILED(stream->Seek(0, STREAM_SEEK_END, &endPos)))
            return S_FALSE;
        if (endPos < startPos)
            return S_FALSE;
        const UInt64 size = endPos - startPos;
        if (FAILED(stream->Seek(static_cast<Int64>(startPos), STREAM_SEEK_SET, nullptr)))
            return S_FALSE;

        if (!CheckHeader(stream, size))
            return S_FALSE;

        if (FAILED(stream->Seek(static_cast<Int64>(startPos), STREAM_SEEK_SET, nullptr)))
            return S_FALSE;

        stream->AddRef();
        stream_.reset(stream);
        packSize_ = size;
        packSizeDefined_ = true;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OpenSeq(hzc::ISequentialInStream* stream) override
    {
        Close();
        if (!stream)
            return E_POINTER;
        stream->AddRef();
        seqStream_.reset(stream);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Close() override
    {
        stream_.reset();
        seqStream_.reset();
        packSize_ = 0;
        packSizeDefined_ = false;
        unpackSize_ = 0;
        unpackSizeDefined_ = false;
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
        switch (propID) {
            case hzc::kPropIdPackSize:
                if (packSizeDefined_) {
                    value->vt = VT_UI8;
                    value->uhVal.QuadPart = packSize_;
                }
                break;
            case hzc::kPropIdSize:
                if (unpackSizeDefined_) {
                    value->vt = VT_UI8;
                    value->uhVal.QuadPart = unpackSize_;
                }
                break;
            default:
                break;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Extract(
        const UInt32* indices, UInt32 numItems, Int32 testMode,
        hzc::IArchiveExtractCallback* extractCallback) override
    {
        if (!extractCallback)
            return E_POINTER;
        const bool allItems = (numItems == static_cast<UInt32>(-1));
        if (!allItems) {
            if (numItems == 0)
                return S_OK;
            if (numItems != 1 || (indices && indices[0] != 0))
                return E_INVALIDARG;
        }

        hzc::ISequentialInStream* inStream = stream_ ? static_cast<hzc::ISequentialInStream*>(stream_.get()) : seqStream_.get();
        if (!inStream)
            return E_FAIL;

        if (packSizeDefined_)
            extractCallback->SetTotal(packSize_);

        hzc::ComPtr<hzc::ISequentialOutStream> outStream;
        const Int32 askMode = testMode ? hzc::ask_mode::kTest : hzc::ask_mode::kExtract;
        HRESULT hr = extractCallback->GetStream(0, outStream.put(), askMode);
        if (FAILED(hr))
            return hr;
        if (!testMode && !outStream)
            return S_OK;

        hr = extractCallback->PrepareOperation(askMode);
        if (FAILED(hr))
            return hr;

        hzc::ComPtr<hzc::DummyOutStream> dummy;
        hzc::ISequentialOutStream* target = outStream.get();
        if (!target) {
            dummy.reset(new (std::nothrow) hzc::DummyOutStream());
            if (!dummy) return E_OUTOFMEMORY;
            target = dummy.get();
        }

        if (stream_) {
            const HRESULT seekHr = stream_->Seek(0, STREAM_SEEK_SET, nullptr);
            if (FAILED(seekHr)) {
                extractCallback->SetOperationResult(hzc::op_result::kDataError);
                return S_OK;
            }
        }

        hzc::ComPtr<hzc::ICompressCoder> decoder;
        hr = createDecoder_(hzc::iid::ICompressCoder, reinterpret_cast<void**>(decoder.put()));
        if (FAILED(hr) || !decoder) {
            extractCallback->SetOperationResult(hzc::op_result::kUnsupportedMethod);
            return S_OK;
        }

        // Single-stream standalone files always prefer single-threaded standard decoding.
        // Brotli uses thread count 0 for raw RFC 7932 streams.
        hzc::ComPtr<hzc::ICompressSetCoderMt> mt;
        if (SUCCEEDED(decoder->QueryInterface(hzc::iid::ICompressSetCoderMt, reinterpret_cast<void**>(mt.put()))) && mt)
            mt->SetNumberOfThreads((isZstdFormat_ || _wcsicmp(formatName_, L"brotli") == 0) ? 0u : 1u);

        hzc::ComPtr<hzc::ProgressAdapter> progress(new (std::nothrow) hzc::ProgressAdapter(extractCallback, /*isPack=*/false));
        const HRESULT codeHr = decoder->Code(
            inStream, target,
            packSizeDefined_ ? &packSize_ : nullptr,
            nullptr,
            progress.get());

        if (codeHr == E_ABORT || codeHr == E_OUTOFMEMORY)
            return codeHr;

        Int32 opRes = hzc::op_result::kOK;
        if (codeHr == S_FALSE)
            opRes = hzc::op_result::kDataError;
        else if (FAILED(codeHr))
            opRes = hzc::op_result::kDataError;

        outStream.reset();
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
        *numProps = 2;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetPropertyInfo(UInt32 index, BSTR* name, PROPID* propID, VARTYPE* varType) override
    {
        if (!name || !propID || !varType) return E_POINTER;
        *name = nullptr;
        switch (index) {
            case 0: *propID = hzc::kPropIdSize; *varType = VT_UI8; return S_OK;
            case 1: *propID = hzc::kPropIdPackSize; *varType = VT_UI8; return S_OK;
            default: return E_INVALIDARG;
        }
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

    HRESULT STDMETHODCALLTYPE GetFileTimeType(UInt32* type) override
    {
        if (!type) return E_POINTER;
        *type = 0; // kWindows (unused by single-stream formats)
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetProperties(
        const wchar_t* const* names, const PROPVARIANT* values, UInt32 numProps) override
    {
        if (numProps > 0 && (!names || !values))
            return E_POINTER;
        props_ = {};
        for (UInt32 i = 0; i < numProps; ++i) {
            if (!names[i]) continue;
            if (_wcsicmp(names[i], L"x") == 0) {
                UInt32 v = 0;
                if (hzc::TryReadUInt32Prop(values[i], &v)) {
                    props_.level = v;
                    props_.hasLevel = true;
                }
            } else if (_wcsicmp(names[i], L"mt") == 0) {
                if (values[i].vt == VT_BOOL) {
                    props_.numThreads = (values[i].boolVal != VARIANT_FALSE) ? hzc::DefaultThreadCount(64) : 1u;
                    props_.hasNumThreads = true;
                } else {
                    UInt32 v = 0;
                    if (hzc::TryReadUInt32Prop(values[i], &v)) {
                        props_.numThreads = v;
                        props_.hasNumThreads = true;
                    }
                }
            } else if (_wcsicmp(names[i], L"d") == 0) {
                UInt32 v = 0;
                if (hzc::TryReadUInt32Prop(values[i], &v)) {
                    props_.dictSize = v;
                    props_.hasDictSize = true;
                }
            }
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE UpdateItems(
        hzc::ISequentialOutStream* outStream, UInt32 numItems,
        hzc::IArchiveUpdateCallback* updateCallback) override
    {
        if (!outStream || !updateCallback)
            return E_POINTER;
        if (numItems != 1)
            return E_INVALIDARG;

        Int32 newData = 0;
        Int32 newProps = 0;
        UInt32 indexInArchive = 0;
        HRESULT hr = updateCallback->GetUpdateItemInfo(0, &newData, &newProps, &indexInArchive);
        if (FAILED(hr))
            return hr;

        if (!newData)
            return E_NOTIMPL;

        PROPVARIANT sz{};
        PropVariantInit(&sz);
        UInt64 inSize = 0;
        bool hasSize = false;
        if (SUCCEEDED(updateCallback->GetProperty(0, hzc::kPropIdSize, &sz))) {
            hasSize = hzc::TryReadUInt64Prop(sz, &inSize);
            PropVariantClear(&sz);
        }
        if (hasSize)
            updateCallback->SetTotal(inSize);

        hzc::ComPtr<hzc::ISequentialInStream> fileIn;
        hr = updateCallback->GetStream(0, fileIn.put());
        if (FAILED(hr))
            return hr;
        if (!fileIn)
            return E_FAIL;

        hzc::ComPtr<hzc::ICompressCoder> encoder;
        hr = createEncoder_(hzc::iid::ICompressCoder, reinterpret_cast<void**>(encoder.put()));
        if (FAILED(hr) || !encoder)
            return FAILED(hr) ? hr : E_FAIL;

        hzc::StreamMethodProps encodeProps = props_;
        if (!encodeProps.hasNumThreads && _wcsicmp(formatName_, L"brotli") == 0) {
            encodeProps.hasNumThreads = true;
            encodeProps.numThreads = 0u;
        }
        hzc::ApplyStreamCoderProps(encoder.get(), encodeProps, isZstdFormat_);

        hzc::ComPtr<hzc::ProgressAdapter> progress(new (std::nothrow) hzc::ProgressAdapter(updateCallback, /*isPack=*/true));
        hr = encoder->Code(
            fileIn.get(), outStream,
            hasSize ? &inSize : nullptr,
            nullptr,
            progress.get());

        fileIn.reset();
        if (FAILED(hr)) {
            updateCallback->SetOperationResult(hzc::op_result::kDataError);
            return hr;
        }
        return updateCallback->SetOperationResult(hzc::op_result::kOK);
    }

private:
    bool CheckHeader(hzc::IInStream* stream, UInt64 size) noexcept
    {
        if (size == 0)
            return false;
        if (_wcsicmp(formatName_, L"brotli") == 0) {
            // Brotli has no fixed magic signature; accept non-empty streams (extension-routed).
            return true;
        }
        if (size < 4)
            return false;
        Byte hdr[4]{};
        size_t got = 4;
        if (FAILED(hzc::ReadStreamFully(stream, hdr, &got)) || got < 4)
            return false;
        const UInt32 magic =
            static_cast<UInt32>(hdr[0]) |
            (static_cast<UInt32>(hdr[1]) << 8) |
            (static_cast<UInt32>(hdr[2]) << 16) |
            (static_cast<UInt32>(hdr[3]) << 24);
        // zstdmt skippable frame magic range: 0x184D2A50..0x184D2A5F
        const bool isSkippable = (magic >= 0x184D2A50u && magic <= 0x184D2A5Fu);
        if (isZstdFormat_) {
            // RFC 8878 Zstandard frame magic (0xFD2FB528) or legacy v0.1..v0.7 (0xFD2FB51E..27)
            return magic == 0xFD2FB528u ||
                   magic == 0xFD2FB51Eu ||
                   (magic >= 0xFD2FB522u && magic <= 0xFD2FB527u) ||
                   isSkippable;
        }
        if (_wcsicmp(formatName_, L"lz4") == 0)
            return magic == 0x184D2204u || isSkippable;
        if (_wcsicmp(formatName_, L"lz5") == 0)
            return magic == 0x184D2205u || isSkippable;
        if (_wcsicmp(formatName_, L"lizard") == 0)
            return magic == 0x184D2206u || isSkippable;
        return false;
    }

    const wchar_t* formatName_;
    hzc::CodecFactoryFn createDecoder_;
    hzc::CodecFactoryFn createEncoder_;
    bool isZstdFormat_;
    hzc::ComPtr<hzc::IInStream> stream_;
    hzc::ComPtr<hzc::ISequentialInStream> seqStream_;
    UInt64 packSize_ = 0;
    bool packSizeDefined_ = false;
    UInt64 unpackSize_ = 0;
    bool unpackSizeDefined_ = false;
    hzc::StreamMethodProps props_{};
    std::atomic<ULONG> refs_{1};
};

} // namespace

namespace hzc {

HRESULT CreateStreamArchiveHandler(
    const wchar_t* formatName,
    CodecFactoryFn createDecoder,
    CodecFactoryFn createEncoder,
    bool isZstdFormat,
    REFIID iid,
    void** out) noexcept
{
    if (!out) return E_POINTER;
    *out = nullptr;
    auto* obj = new (std::nothrow) StreamArchiveHandler(formatName, createDecoder, createEncoder, isZstdFormat);
    if (!obj) return E_OUTOFMEMORY;
    const HRESULT hr = obj->QueryInterface(iid, out);
    obj->Release();
    return hr;
}

} // namespace hzc
