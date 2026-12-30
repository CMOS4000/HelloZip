#pragma once

#include "codecs_com.h"

#include <algorithm>
#include <cstring>

namespace hzc::mt {

struct StreamCtx {
    hzc::ISequentialInStream* inStream = nullptr;
    hzc::ISequentialOutStream* outStream = nullptr;
    hzc::ICompressProgressInfo* progress = nullptr;
    UInt64* processedIn = nullptr;
    UInt64* processedOut = nullptr;
    const UInt64* inSizeLimit = nullptr;
};

template <typename BufT>
int Read(void* arg, BufT* in) noexcept
{
    auto* x = static_cast<StreamCtx*>(arg);
    size_t req = in->size;
    if (x->inSizeLimit) {
        if (*x->processedIn >= *x->inSizeLimit) {
            in->size = 0;
            return 0;
        }
        const UInt64 rem = *x->inSizeLimit - *x->processedIn;
        if (rem < req)
            req = static_cast<size_t>(rem);
    }
    const HRESULT hr = hzc::ReadStreamFully(x->inStream, in->buf, &req);
    if (hr == E_ABORT) return -2;
    if (hr == E_OUTOFMEMORY) return -3;
    if (hr != S_OK) return -1;
    in->size = req;
    *x->processedIn += req;
    return 0;
}

template <typename BufT>
int Write(void* arg, BufT* out) noexcept
{
    auto* x = static_cast<StreamCtx*>(arg);
    const HRESULT hr = hzc::WriteStreamFully(x->outStream, out->buf, out->size);
    if (hr == E_ABORT) return -2;
    if (hr == E_OUTOFMEMORY) return -3;
    if (FAILED(hr)) return -1;
    *x->processedOut += out->size;
    if (x->progress) {
        const HRESULT pr = x->progress->SetRatioInfo(x->processedIn, x->processedOut);
        if (pr == E_ABORT) return -2;
        if (FAILED(pr)) return -1;
    }
    return 0;
}

template <typename Traits>
class Decoder final :
    public hzc::ICompressCoder,
    public hzc::ICompressSetDecoderProperties2,
    public hzc::ICompressSetCoderMt,
    public hzc::ICompressGetInStreamProcessedSize,
    public hzc::ICompressSetOutStreamSize {
public:
    Decoder() noexcept : numThreads_(hzc::DefaultThreadCount(Traits::kMaxThreads)) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hzc::IsIid(r, IID_IUnknown) || hzc::IsIid(r, hzc::iid::ICompressCoder)) {
            *ppv = static_cast<hzc::ICompressCoder*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetDecoderProperties2)) {
            *ppv = static_cast<hzc::ICompressSetDecoderProperties2*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressSetCoderMt)) {
            *ppv = static_cast<hzc::ICompressSetCoderMt*>(this);
        } else if (hzc::IsIid(r, hzc::iid::ICompressGetInStreamProcessedSize)) {
            *ppv = static_cast<hzc::ICompressGetInStreamProcessedSize*>(this);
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
        if (size != Traits::kPropsSize)
            return E_NOTIMPL;
        if (!prop)
            return E_POINTER;
        std::memcpy(props_, prop, Traits::kPropsSize);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetNumberOfThreads(UInt32 numThreads) override
    {
        numThreads_ = std::min<UInt32>(numThreads, Traits::kMaxThreads);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetInStreamProcessedSize(UInt64* value) override
    {
        if (!value) return E_POINTER;
        *value = processedIn_;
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
        const UInt64*,
        hzc::ICompressProgressInfo* progress) override
    {
        if (!inStream || !outStream)
            return E_POINTER;
        processedIn_ = 0;
        processedOut_ = 0;
        auto* ctx = Traits::CreateD(static_cast<int>(numThreads_));
        if (!ctx)
            return E_OUTOFMEMORY;
        StreamCtx sc{inStream, outStream, progress, &processedIn_, &processedOut_, inSize};
        typename Traits::RdWr rw{};
        rw.fn_read = &Traits::Read;
        rw.fn_write = &Traits::Write;
        rw.arg_read = &sc;
        rw.arg_write = &sc;
        const size_t r = Traits::Decompress(ctx, &rw);
        Traits::FreeD(ctx);
        return Traits::IsErrD(r) ? S_FALSE : S_OK;
    }

private:
    UInt32 numThreads_ = 1;
    Byte props_[Traits::kPropsSize]{};
    UInt64 processedIn_ = 0;
    UInt64 processedOut_ = 0;
    std::atomic<ULONG> refs_{1};
};

template <typename Traits>
class Encoder final :
    public hzc::ICompressCoder,
    public hzc::ICompressSetCoderMt,
    public hzc::ICompressSetCoderProperties,
    public hzc::ICompressWriteCoderProperties {
public:
    Encoder() noexcept
        : numThreads_(hzc::DefaultThreadCount(Traits::kMaxThreads)),
          level_(Traits::kDefaultLevel)
    {
        props_[0] = Traits::kVerMajor;
        props_[1] = Traits::kVerMinor;
        props_[2] = static_cast<Byte>(level_);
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
        const UInt32 n = (Traits::kAllowZeroThread || numThreads >= 1u) ? numThreads : 1u;
        numThreads_ = std::min<UInt32>(n, Traits::kMaxThreads);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetCoderProperties(
        const PROPID* propIDs, const PROPVARIANT* props, UInt32 numProps) override
    {
        if (numProps > 0 && (!propIDs || !props))
            return E_POINTER;
        for (UInt32 i = 0; i < numProps; ++i) {
            UInt32 u32 = 0;
            switch (propIDs[i]) {
                case hzc::coder_prop::kLevel:
                    if (!hzc::TryReadUInt32Prop(props[i], &u32)) return E_INVALIDARG;
                    level_ = static_cast<UInt32>(std::clamp<int>(
                        static_cast<int>(u32), Traits::kLevelMin, Traits::kLevelMax));
                    props_[2] = static_cast<Byte>(level_);
                    break;
                case hzc::coder_prop::kNumThreads:
                    if (!hzc::TryReadUInt32Prop(props[i], &u32)) return E_INVALIDARG;
                    SetNumberOfThreads(u32);
                    break;
                default:
                    break;
            }
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE WriteCoderProperties(hzc::ISequentialOutStream* outStream) override
    {
        props_[0] = Traits::kVerMajor;
        props_[1] = Traits::kVerMinor;
        props_[2] = static_cast<Byte>(level_);
        return hzc::WriteStreamFully(outStream, props_, Traits::kPropsSize);
    }

    HRESULT STDMETHODCALLTYPE Code(
        hzc::ISequentialInStream* inStream,
        hzc::ISequentialOutStream* outStream,
        const UInt64* inSize,
        const UInt64*,
        hzc::ICompressProgressInfo* progress) override
    {
        if (!inStream || !outStream)
            return E_POINTER;
        UInt64 processedIn = 0;
        UInt64 processedOut = 0;
        auto* ctx = Traits::CreateC(static_cast<int>(numThreads_), static_cast<int>(level_), inSize ? *inSize : 0);
        if (!ctx)
            return E_OUTOFMEMORY;
        StreamCtx sc{inStream, outStream, progress, &processedIn, &processedOut, inSize};
        typename Traits::RdWr rw{};
        rw.fn_read = &Traits::Read;
        rw.fn_write = &Traits::Write;
        rw.arg_read = &sc;
        rw.arg_write = &sc;
        const size_t r = Traits::Compress(ctx, &rw);
        Traits::FreeC(ctx);
        return Traits::IsErrC(r) ? S_FALSE : S_OK;
    }

private:
    UInt32 numThreads_ = 1;
    UInt32 level_ = Traits::kDefaultLevel;
    Byte props_[Traits::kPropsSize]{};
    std::atomic<ULONG> refs_{1};
};

template <typename T>
HRESULT MakeCom(REFIID iid, void** out) noexcept
{
    if (!out) return E_POINTER;
    *out = nullptr;
    auto* obj = new (std::nothrow) T();
    if (!obj) return E_OUTOFMEMORY;
    const HRESULT hr = obj->QueryInterface(iid, out);
    obj->Release();
    return hr;
}

} // namespace hzc::mt
