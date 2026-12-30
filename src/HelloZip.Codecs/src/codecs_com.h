#pragma once

#include "codecs_abi.h"

#include <atomic>
#include <cstring>
#include <new>
#include <string>

namespace hzc {

inline bool IsIid(REFIID a, REFIID b) noexcept
{
    return std::memcmp(&a, &b, sizeof(GUID)) == 0;
}

template <typename T>
class ComPtr {
public:
    ComPtr() noexcept = default;
    explicit ComPtr(T* p) noexcept : ptr_(p) {}
    ~ComPtr() { reset(); }
    ComPtr(const ComPtr&) = delete;
    ComPtr& operator=(const ComPtr&) = delete;
    ComPtr(ComPtr&& o) noexcept : ptr_(o.ptr_) { o.ptr_ = nullptr; }
    ComPtr& operator=(ComPtr&& o) noexcept
    {
        if (this != &o) {
            reset();
            ptr_ = o.ptr_;
            o.ptr_ = nullptr;
        }
        return *this;
    }
    T* get() const noexcept { return ptr_; }
    T* operator->() const noexcept { return ptr_; }
    explicit operator bool() const noexcept { return ptr_ != nullptr; }
    T** put() noexcept
    {
        reset();
        return &ptr_;
    }
    void reset(T* p = nullptr) noexcept
    {
        if (ptr_)
            ptr_->Release();
        ptr_ = p;
    }
    T* detach() noexcept
    {
        T* p = ptr_;
        ptr_ = nullptr;
        return p;
    }

private:
    T* ptr_ = nullptr;
};

inline HRESULT ReadStreamFully(ISequentialInStream* stream, void* data, size_t* size) noexcept
{
    if (!stream || !size)
        return E_POINTER;
    size_t total = *size;
    size_t done = 0;
    auto* bytes = static_cast<Byte*>(data);
    while (done < total) {
        const size_t remain = total - done;
        const UInt32 chunk = remain > 0x40000000u ? 0x40000000u : static_cast<UInt32>(remain);
        UInt32 got = 0;
        const HRESULT hr = stream->Read(bytes + done, chunk, &got);
        if (FAILED(hr)) {
            *size = done;
            return hr;
        }
        done += got;
        if (got == 0)
            break;
    }
    *size = done;
    return S_OK;
}

inline HRESULT WriteStreamFully(ISequentialOutStream* stream, const void* data, size_t size) noexcept
{
    if (!stream)
        return E_POINTER;
    const auto* bytes = static_cast<const Byte*>(data);
    size_t done = 0;
    while (done < size) {
        const size_t remain = size - done;
        const UInt32 chunk = remain > 0x40000000u ? 0x40000000u : static_cast<UInt32>(remain);
        UInt32 wrote = 0;
        const HRESULT hr = stream->Write(bytes + done, chunk, &wrote);
        if (hr == kWritingWasCut)
            return S_OK;
        if (FAILED(hr))
            return hr;
        if (wrote == 0)
            return E_FAIL;
        done += wrote;
    }
    return S_OK;
}

inline HRESULT SetBstrProp(PROPVARIANT* out, const wchar_t* text) noexcept
{
    if (!out)
        return E_POINTER;
    PropVariantInit(out);
    if (!text)
        return S_OK;
    BSTR b = SysAllocString(text);
    if (!b)
        return E_OUTOFMEMORY;
    out->vt = VT_BSTR;
    out->bstrVal = b;
    return S_OK;
}

inline HRESULT SetByteStringProp(PROPVARIANT* out, const void* data, size_t byteLen) noexcept
{
    if (!out)
        return E_POINTER;
    PropVariantInit(out);
    BSTR b = SysAllocStringByteLen(static_cast<const char*>(data), static_cast<UINT>(byteLen));
    if (!b)
        return E_OUTOFMEMORY;
    out->vt = VT_BSTR;
    out->bstrVal = b;
    return S_OK;
}

inline UInt32 DefaultThreadCount(UInt32 maxThreads) noexcept
{
    SYSTEM_INFO info{};
    GetSystemInfo(&info);
    UInt32 n = info.dwNumberOfProcessors ? info.dwNumberOfProcessors : 1u;
    if (n > maxThreads)
        n = maxThreads;
    return n;
}

inline bool TryReadUInt32Prop(const PROPVARIANT& pv, UInt32* out) noexcept
{
    if (!out)
        return false;
    switch (pv.vt) {
        case VT_UI1: *out = pv.bVal; return true;
        case VT_UI2: *out = pv.uiVal; return true;
        case VT_UI4: *out = pv.ulVal; return true;
        case VT_I4: if (pv.lVal < 0) return false; *out = static_cast<UInt32>(pv.lVal); return true;
        case VT_UI8: if (pv.uhVal.QuadPart > UINT32_MAX) *out = UINT32_MAX; else *out = static_cast<UInt32>(pv.uhVal.QuadPart); return true;
        default: return false;
    }
}

inline bool TryReadUInt64Prop(const PROPVARIANT& pv, UInt64* out) noexcept
{
    if (!out)
        return false;
    switch (pv.vt) {
        case VT_UI1: *out = pv.bVal; return true;
        case VT_UI2: *out = pv.uiVal; return true;
        case VT_UI4: *out = pv.ulVal; return true;
        case VT_UI8: *out = pv.uhVal.QuadPart; return true;
        case VT_I4: if (pv.lVal < 0) return false; *out = static_cast<UInt64>(pv.lVal); return true;
        case VT_I8: if (pv.hVal.QuadPart < 0) return false; *out = static_cast<UInt64>(pv.hVal.QuadPart); return true;
        default: return false;
    }
}

// Shared factory declarations implemented in codec_*.cpp and handler_*.cpp
HRESULT CreateZstdDecoder(REFIID iid, void** out) noexcept;
HRESULT CreateZstdEncoder(REFIID iid, void** out) noexcept;
HRESULT CreateBrotliDecoder(REFIID iid, void** out) noexcept;
HRESULT CreateBrotliEncoder(REFIID iid, void** out) noexcept;
HRESULT CreateLz4Decoder(REFIID iid, void** out) noexcept;
HRESULT CreateLz4Encoder(REFIID iid, void** out) noexcept;
HRESULT CreateLz5Decoder(REFIID iid, void** out) noexcept;
HRESULT CreateLz5Encoder(REFIID iid, void** out) noexcept;
HRESULT CreateLizardDecoder(REFIID iid, void** out) noexcept;
HRESULT CreateLizardEncoder(REFIID iid, void** out) noexcept;

using CodecFactoryFn = HRESULT (*)(REFIID iid, void** out) noexcept;

HRESULT CreateStreamArchiveHandler(
    const wchar_t* formatName,
    CodecFactoryFn createDecoder,
    CodecFactoryFn createEncoder,
    bool isZstdFormat,
    REFIID iid,
    void** out) noexcept;

HRESULT CreateLzipHandler(REFIID iid, void** out) noexcept;

// Optional host codecs pointer (used by lzip handler to reuse official 7z.dll LZMA decoder)
HRESULT CreateHostLzmaDecoder(ICompressCoder** out) noexcept;

// Helper for progress reporting during single-stream handlers
struct ProgressAdapter final : ICompressProgressInfo {
    ComPtr<IProgress> outer;
    std::atomic<ULONG> refs{1};
    bool isPack = false;

    explicit ProgressAdapter(IProgress* p, bool pack) noexcept : isPack(pack)
    {
        if (p) {
            p->AddRef();
            outer.reset(p);
        }
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (IsIid(r, IID_IUnknown) || IsIid(r, iid::ICompressProgressInfo)) {
            *ppv = static_cast<ICompressProgressInfo*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG n = refs.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (n == 0) delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE SetRatioInfo(const UInt64* inSize, const UInt64* outSize) override
    {
        if (!outer) return S_OK;
        const UInt64* val = isPack ? inSize : outSize;
        if (val) return outer->SetCompleted(val);
        return S_OK;
    }
};

// Dummy out-stream used in test mode (Verify / Test archive)
struct DummyOutStream final : ISequentialOutStream {
    UInt64 size = 0;
    std::atomic<ULONG> refs{1};

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (IsIid(r, IID_IUnknown) || IsIid(r, iid::ISequentialOutStream)) {
            *ppv = static_cast<ISequentialOutStream*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return refs.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG n = refs.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (n == 0) delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE Write(const void*, UInt32 cb, UInt32* processed) override
    {
        size += cb;
        if (processed) *processed = cb;
        return S_OK;
    }
};

// Single-method props container used by ISetProperties on stream handlers
struct StreamMethodProps {
    UInt32 level = 3;
    bool hasLevel = false;
    UInt32 numThreads = 0;
    bool hasNumThreads = false;
    UInt32 dictSize = 0;
    bool hasDictSize = false;
};

inline void ApplyStreamCoderProps(ICompressCoder* coder, const StreamMethodProps& mp, bool isZstd) noexcept
{
    if (!coder) return;
    if (mp.hasNumThreads) {
        ComPtr<ICompressSetCoderMt> mt;
        if (SUCCEEDED(coder->QueryInterface(iid::ICompressSetCoderMt, reinterpret_cast<void**>(mt.put()))) && mt)
            mt->SetNumberOfThreads(mp.numThreads);
    }
    PROPID ids[3]{};
    PROPVARIANT vals[3]{};
    UInt32 count = 0;
    if (mp.hasLevel) {
        ids[count] = coder_prop::kLevel;
        PropVariantInit(&vals[count]);
        vals[count].vt = VT_UI4;
        vals[count].ulVal = mp.level;
        ++count;
    }
    if (mp.hasDictSize && !isZstd) {
        ids[count] = coder_prop::kDictionarySize;
        PropVariantInit(&vals[count]);
        vals[count].vt = VT_UI4;
        vals[count].ulVal = mp.dictSize;
        ++count;
    }
    if (count > 0) {
        ComPtr<ICompressSetCoderProperties> sp;
        if (SUCCEEDED(coder->QueryInterface(iid::ICompressSetCoderProperties, reinterpret_cast<void**>(sp.put()))) && sp)
            sp->SetCoderProperties(ids, vals, count);
    }
}

} // namespace hzc
