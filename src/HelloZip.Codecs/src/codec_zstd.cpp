#include "codecs_com.h"

#define ZSTD_STATIC_LINKING_ONLY
#include <zstd.h>
#include <zstd_errors.h>

#include <algorithm>
#include <climits>
#include <vector>

namespace {

HRESULT ZstdResultToHResult(size_t result) noexcept
{
    if (!ZSTD_isError(result))
        return S_OK;
    switch (ZSTD_getErrorCode(result)) {
        case ZSTD_error_no_error:
            return S_OK;
        case ZSTD_error_prefix_unknown:
        case ZSTD_error_corruption_detected:
        case ZSTD_error_checksum_wrong:
        case ZSTD_error_literals_headerWrong:
        case ZSTD_error_dictionary_corrupted:
        case ZSTD_error_dictionary_wrong:
            return S_FALSE;
        case ZSTD_error_version_unsupported:
        case ZSTD_error_frameParameter_unsupported:
        case ZSTD_error_parameter_unsupported:
        case ZSTD_error_parameter_combination_unsupported:
            return E_NOTIMPL;
        case ZSTD_error_frameParameter_windowTooLarge:
        case ZSTD_error_parameter_outOfBound:
        case ZSTD_error_tableLog_tooLarge:
        case ZSTD_error_maxSymbolValue_tooLarge:
        case ZSTD_error_maxSymbolValue_tooSmall:
        case ZSTD_error_workSpace_tooSmall:
        case ZSTD_error_dstSize_tooSmall:
        case ZSTD_error_srcSize_wrong:
        case ZSTD_error_dstBuffer_null:
            return E_INVALIDARG;
        case ZSTD_error_memory_allocation:
            return E_OUTOFMEMORY;
        default:
            return E_FAIL;
    }
}

int LevelToZstdLevel(UInt32 level) noexcept
{
    switch (level) {
        case 0:
        case 1: return 1;
        case 2: return 2;
        case 3: return 3;
        case 4: return 4;
        case 5: return 6;
        case 6: return 10;
        case 7: return 15;
        case 8: return 19;
        case 9: return ZSTD_maxCLevel();
        default: return static_cast<int>(std::min<UInt32>(level, static_cast<UInt32>(ZSTD_maxCLevel())));
    }
}

int ClampParam(ZSTD_bounds bounds, int value) noexcept
{
    if (ZSTD_isError(bounds.error))
        return 0;
    if (value != 0 && value < bounds.lowerBound)
        return bounds.lowerBound;
    if (value > bounds.upperBound)
        return bounds.upperBound;
    return value;
}

class ZstdDecoder final :
    public hzc::ICompressCoder,
    public hzc::ICompressSetDecoderProperties2,
    public hzc::ICompressGetInStreamProcessedSize,
    public hzc::ICompressSetInStream,
    public hzc::ICompressSetOutStreamSize {
public:
    ~ZstdDecoder()
    {
        if (ctx_)
            ZSTD_freeDCtx(ctx_);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hzc::IsIid(r, IID_IUnknown) || hzc::IsIid(r, hzc::iid::ICompressCoder)) {
            *ppv = static_cast<hzc::ICompressCoder*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetDecoderProperties2)) {
            *ppv = static_cast<hzc::ICompressSetDecoderProperties2*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressGetInStreamProcessedSize)) {
            *ppv = static_cast<hzc::ICompressGetInStreamProcessedSize*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetInStream)) {
            *ppv = static_cast<hzc::ICompressSetInStream*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetOutStreamSize)) {
            *ppv = static_cast<hzc::ICompressSetOutStreamSize*>(this);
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

    HRESULT STDMETHODCALLTYPE SetDecoderProperties2(const Byte* prop, UInt32 size) override
    {
        if (!prop && size != 0)
            return E_POINTER;
        // 1-byte flags (current 7-Zip ZS / NanaZip format); 3 and 5 accepted for legacy archives.
        if (size == 1 || size == 3 || size == 5)
            return S_OK;
        return E_NOTIMPL;
    }

    HRESULT STDMETHODCALLTYPE GetInStreamProcessedSize(UInt64* value) override
    {
        if (!value) return E_POINTER;
        *value = processedIn_;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetInStream(hzc::ISequentialInStream* inStream) override
    {
        if (inStream) inStream->AddRef();
        inStream_.reset(inStream);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE ReleaseInStream() override
    {
        inStream_.reset();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetOutStreamSize(const UInt64*) override
    {
        processedIn_ = 0;
        processedOut_ = 0;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Code(
        hzc::ISequentialInStream* inStream,
        hzc::ISequentialOutStream* outStream,
        const UInt64* inSize,
        const UInt64* outSize,
        hzc::ICompressProgressInfo* progress) override
    {
        try {
            return CodeImpl(inStream ? inStream : inStream_.get(), outStream, inSize, outSize, progress);
        } catch (const std::bad_alloc&) {
            return E_OUTOFMEMORY;
        } catch (...) {
            return E_FAIL;
        }
    }

private:
    HRESULT CodeImpl(
        hzc::ISequentialInStream* inStream,
        hzc::ISequentialOutStream* outStream,
        const UInt64* inSize,
        const UInt64* outSize,
        hzc::ICompressProgressInfo* progress)
    {
        if (!inStream || !outStream)
            return E_POINTER;
        if (!ctx_) {
            ctx_ = ZSTD_createDCtx();
            if (!ctx_)
                return E_OUTOFMEMORY;
            const size_t r = ZSTD_DCtx_setParameter(ctx_, ZSTD_d_windowLogMax, ZSTD_WINDOWLOG_MAX);
            if (ZSTD_isError(r))
                return E_OUTOFMEMORY;
            inBuf_.resize(ZSTD_DStreamInSize());
            outBuf_.resize(ZSTD_DStreamOutSize());
        } else {
            const size_t r = ZSTD_DCtx_reset(ctx_, ZSTD_reset_session_only);
            if (ZSTD_isError(r))
                return E_FAIL;
        }

        processedIn_ = 0;
        processedOut_ = 0;
        bool inEof = false;
        size_t lastResult = 0;
        bool sawAnyInput = false;

        for (;;) {
            size_t toRead = inBuf_.size();
            if (inSize) {
                if (processedIn_ >= *inSize) {
                    toRead = 0;
                } else {
                    const UInt64 rem = *inSize - processedIn_;
                    if (rem < toRead)
                        toRead = static_cast<size_t>(rem);
                }
            }
            size_t got = toRead;
            if (toRead > 0 && !inEof) {
                const HRESULT hr = hzc::ReadStreamFully(inStream, inBuf_.data(), &got);
                if (FAILED(hr))
                    return hr;
                if (got == 0)
                    inEof = true;
                else {
                    processedIn_ += got;
                    sawAnyInput = true;
                }
            } else {
                got = 0;
                inEof = true;
            }

            if (got == 0 && !sawAnyInput) {
                // Empty input stream is valid only when expected outSize is 0.
                return (outSize && *outSize != 0) ? S_FALSE : S_OK;
            }
            if (got == 0) {
                return (lastResult == 0) ? S_OK : S_FALSE;
            }

            ZSTD_inBuffer zIn{inBuf_.data(), got, 0};
            while (zIn.pos < zIn.size) {
                ZSTD_outBuffer zOut{outBuf_.data(), outBuf_.size(), 0};
                if (outSize && processedOut_ >= *outSize) {
                    // Output already reached caller's declared size; drain/finish safely.
                    zOut.size = 0;
                } else if (outSize) {
                    const UInt64 rem = *outSize - processedOut_;
                    if (rem < zOut.size)
                        zOut.size = static_cast<size_t>(rem);
                }

                lastResult = ZSTD_decompressStream(ctx_, &zOut, &zIn);
                if (ZSTD_isError(lastResult))
                    return ZstdResultToHResult(lastResult);

                if (zOut.pos > 0) {
                    const HRESULT hr = hzc::WriteStreamFully(outStream, outBuf_.data(), zOut.pos);
                    if (FAILED(hr))
                        return hr;
                    processedOut_ += zOut.pos;
                    if (progress) {
                        const HRESULT pr = progress->SetRatioInfo(&processedIn_, &processedOut_);
                        if (FAILED(pr))
                            return pr;
                    }
                } else if (zOut.size == 0 && outSize && processedOut_ >= *outSize) {
                    return S_OK;
                }
            }

            if (lastResult == 0) {
                // End of frame; reset to allow concatenated ZSTD frames (e.g. multi-frame .zst).
                const size_t r = ZSTD_DCtx_reset(ctx_, ZSTD_reset_session_only);
                if (ZSTD_isError(r))
                    return E_FAIL;
            }
        }
    }

    ZSTD_DCtx* ctx_ = nullptr;
    std::vector<Byte> inBuf_;
    std::vector<Byte> outBuf_;
    hzc::ComPtr<hzc::ISequentialInStream> inStream_;
    UInt64 processedIn_ = 0;
    UInt64 processedOut_ = 0;
    std::atomic<ULONG> refs_{1};
};

class ZstdEncoder final :
    public hzc::ICompressCoder,
    public hzc::ICompressSetCoderMt,
    public hzc::ICompressSetCoderProperties,
    public hzc::ICompressSetCoderPropertiesOpt,
    public hzc::ICompressWriteCoderProperties {
public:
    ZstdEncoder() = default;
    ~ZstdEncoder()
    {
        if (ctx_)
            ZSTD_freeCCtx(ctx_);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hzc::IsIid(r, IID_IUnknown) || hzc::IsIid(r, hzc::iid::ICompressCoder)) {
            *ppv = static_cast<hzc::ICompressCoder*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetCoderMt)) {
            *ppv = static_cast<hzc::ICompressSetCoderMt*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetCoderProperties)) {
            *ppv = static_cast<hzc::ICompressSetCoderProperties*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetCoderPropertiesOpt)) {
            *ppv = static_cast<hzc::ICompressSetCoderPropertiesOpt*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressWriteCoderProperties)) {
            *ppv = static_cast<hzc::ICompressWriteCoderProperties*>(this);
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

    HRESULT STDMETHODCALLTYPE SetNumberOfThreads(UInt32 numThreads) override
    {
        if (!EnsureContext())
            return E_OUTOFMEMORY;
        const int clamped = ClampParam(
            ZSTD_cParam_getBounds(ZSTD_c_nbWorkers),
            static_cast<int>(std::min<UInt32>(numThreads, static_cast<UInt32>(INT_MAX))));
        const size_t r = ZSTD_CCtx_setParameter(ctx_, ZSTD_c_nbWorkers, clamped);
        if (!ZSTD_isError(r))
            numWorkers_ = clamped;
        return ZstdResultToHResult(r);
    }

    HRESULT STDMETHODCALLTYPE SetCoderProperties(
        const PROPID* propIDs, const PROPVARIANT* props, UInt32 numProps) override
    {
        if (!EnsureContext())
            return E_OUTOFMEMORY;
        if (numProps > 0 && (!propIDs || !props))
            return E_POINTER;
        for (UInt32 i = 0; i < numProps; ++i) {
            const HRESULT hr = ApplyProperty(propIDs[i], props[i]);
            if (FAILED(hr))
                return hr;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetCoderPropertiesOpt(
        const PROPID* propIDs, const PROPVARIANT* props, UInt32 numProps) override
    {
        if (numProps > 0 && (!propIDs || !props))
            return E_POINTER;
        for (UInt32 i = 0; i < numProps; ++i) {
            if (propIDs[i] == hzc::coder_prop::kExpectedDataSize && props[i].vt == VT_UI8)
                expectedDataSize_ = props[i].uhVal.QuadPart;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE WriteCoderProperties(hzc::ISequentialOutStream* outStream) override
    {
        const Byte properties = 0;
        return hzc::WriteStreamFully(outStream, &properties, sizeof(properties));
    }

    HRESULT STDMETHODCALLTYPE Code(
        hzc::ISequentialInStream* inStream,
        hzc::ISequentialOutStream* outStream,
        const UInt64* inSize,
        const UInt64*,
        hzc::ICompressProgressInfo* progress) override
    {
        try {
            return CodeImpl(inStream, outStream, inSize, progress);
        } catch (const std::bad_alloc&) {
            return E_OUTOFMEMORY;
        } catch (...) {
            return E_FAIL;
        }
    }

private:
    bool EnsureContext() noexcept
    {
        if (ctx_)
            return true;
        ctx_ = ZSTD_createCCtx();
        if (!ctx_)
            return false;
        ZSTD_CCtx_setParameter(ctx_, ZSTD_c_checksumFlag, 1);
        return true;
    }

    HRESULT ApplyProperty(PROPID propId, const PROPVARIANT& pv) noexcept
    {
        UInt32 u32 = 0;
        switch (propId) {
            case hzc::coder_prop::kLevel: {
                if (!hzc::TryReadUInt32Prop(pv, &u32)) return E_INVALIDARG;
                const int level = LevelToZstdLevel(u32);
                return ZstdResultToHResult(
                    ZSTD_CCtx_setParameter(ctx_, ZSTD_c_compressionLevel, level));
            }
            case hzc::coder_prop::kDictionarySize: {
                if (!hzc::TryReadUInt32Prop(pv, &u32)) return E_INVALIDARG;
                int log = 0;
                while (u32 > (1u << log) && log < 31)
                    ++log;
                log = ClampParam(ZSTD_cParam_getBounds(ZSTD_c_windowLog), log);
                return ZstdResultToHResult(
                    ZSTD_CCtx_setParameter(ctx_, ZSTD_c_windowLog, log));
            }
            case hzc::coder_prop::kBlockSize:
            case hzc::coder_prop::kBlockSize2: {
                UInt64 u64 = 0;
                if (!hzc::TryReadUInt64Prop(pv, &u64)) return E_INVALIDARG;
                const int job = ClampParam(
                    ZSTD_cParam_getBounds(ZSTD_c_jobSize),
                    static_cast<int>(std::min<UInt64>(u64, static_cast<UInt64>(INT_MAX))));
                return ZstdResultToHResult(
                    ZSTD_CCtx_setParameter(ctx_, ZSTD_c_jobSize, job));
            }
            case hzc::coder_prop::kNumThreads: {
                if (!hzc::TryReadUInt32Prop(pv, &u32)) return E_INVALIDARG;
                return SetNumberOfThreads(u32);
            }
            case hzc::coder_prop::kCheckSize: {
                if (!hzc::TryReadUInt32Prop(pv, &u32)) return E_INVALIDARG;
                return ZstdResultToHResult(
                    ZSTD_CCtx_setParameter(ctx_, ZSTD_c_checksumFlag, u32 != 0 ? 1 : 0));
            }
            case hzc::coder_prop::kReduceSize:
            case hzc::coder_prop::kAffinity:
            case hzc::coder_prop::kAlgorithm:
            case hzc::coder_prop::kNumFastBytes:
            case hzc::coder_prop::kMatchFinder:
            case hzc::coder_prop::kOrder:
            case hzc::coder_prop::kDefaultProp:
            case hzc::coder_prop::kMemUse:
            case hzc::coder_prop::kExpectedDataSize:
                if (propId == hzc::coder_prop::kExpectedDataSize && pv.vt == VT_UI8)
                    expectedDataSize_ = pv.uhVal.QuadPart;
                return S_OK;
            default:
                return S_OK;
        }
    }

    HRESULT CodeImpl(
        hzc::ISequentialInStream* inStream,
        hzc::ISequentialOutStream* outStream,
        const UInt64* inSize,
        hzc::ICompressProgressInfo* progress)
    {
        if (!inStream || !outStream)
            return E_POINTER;
        if (!EnsureContext())
            return E_OUTOFMEMORY;

        const size_t resetR = ZSTD_CCtx_reset(ctx_, ZSTD_reset_session_only);
        if (ZSTD_isError(resetR))
            return E_FAIL;

        const UInt64 pledged = inSize ? *inSize : expectedDataSize_;
        if (pledged != UINT64_MAX)
            ZSTD_CCtx_setPledgedSrcSize(ctx_, pledged);

        if (inBuf_.empty())
            inBuf_.resize(ZSTD_CStreamInSize());
        if (outBuf_.empty())
            outBuf_.resize(ZSTD_CStreamOutSize());

        UInt64 processedIn = 0;
        UInt64 processedOut = 0;
        bool lastChunk = false;

        while (!lastChunk) {
            size_t toRead = inBuf_.size();
            if (inSize) {
                const UInt64 rem = (*inSize > processedIn) ? (*inSize - processedIn) : 0;
                if (rem < toRead)
                    toRead = static_cast<size_t>(rem);
            }
            size_t got = toRead;
            if (toRead > 0) {
                const HRESULT hr = hzc::ReadStreamFully(inStream, inBuf_.data(), &got);
                if (FAILED(hr))
                    return hr;
                processedIn += got;
            } else {
                got = 0;
            }
            lastChunk = (got < inBuf_.size()) || (inSize && processedIn >= *inSize);
            const ZSTD_EndDirective mode = lastChunk ? ZSTD_e_end : ZSTD_e_continue;
            ZSTD_inBuffer zIn{inBuf_.data(), got, 0};

            for (;;) {
                ZSTD_outBuffer zOut{outBuf_.data(), outBuf_.size(), 0};
                const size_t remaining = ZSTD_compressStream2(ctx_, &zOut, &zIn, mode);
                if (ZSTD_isError(remaining))
                    return ZstdResultToHResult(remaining);
                if (zOut.pos > 0) {
                    const HRESULT hr = hzc::WriteStreamFully(outStream, outBuf_.data(), zOut.pos);
                    if (FAILED(hr))
                        return hr;
                    processedOut += zOut.pos;
                    if (progress) {
                        const HRESULT pr = progress->SetRatioInfo(&processedIn, &processedOut);
                        if (FAILED(pr))
                            return pr;
                    }
                }
                const bool finished = lastChunk ? (remaining == 0) : (zIn.pos == zIn.size);
                if (finished)
                    break;
            }
        }
        return S_OK;
    }

    ZSTD_CCtx* ctx_ = nullptr;
    std::vector<Byte> inBuf_;
    std::vector<Byte> outBuf_;
    UInt64 expectedDataSize_ = UINT64_MAX;
    int numWorkers_ = 0;
    std::atomic<ULONG> refs_{1};
};

} // namespace

namespace hzc {

HRESULT CreateZstdDecoder(REFIID iid, void** out) noexcept
{
    if (!out) return E_POINTER;
    *out = nullptr;
    auto* obj = new (std::nothrow) ZstdDecoder();
    if (!obj) return E_OUTOFMEMORY;
    const HRESULT hr = obj->QueryInterface(iid, out);
    obj->Release();
    return hr;
}

HRESULT CreateZstdEncoder(REFIID iid, void** out) noexcept
{
    if (!out) return E_POINTER;
    *out = nullptr;
    auto* obj = new (std::nothrow) ZstdEncoder();
    if (!obj) return E_OUTOFMEMORY;
    const HRESULT hr = obj->QueryInterface(iid, out);
    obj->Release();
    return hr;
}

} // namespace hzc
