#include "internal.h"
#include "engine_archive_internal.h"
#include "engine_routing.h"

#include <algorithm>
#include <cwchar>
#include <cwctype>
#include <memory>
#include <new>

namespace {

bool EnvFlagIsOne(const wchar_t* name)
{
    wchar_t value[8]{};
    const DWORD length = ::GetEnvironmentVariableW(name, value, _countof(value));
    return length == 1 && value[0] == L'1';
}

bool TestHooksEnabled()
{
    return EnvFlagIsOne(L"HELLOZIP_ENGINE_TEST_HOOKS");
}

// Test-only: lowers the item limit (only ever lowers) so archive-open limit
// regressions can use small fixtures. Requires the master test switch.
uint64_t MaxArchiveItemsLimit()
{
    if (!TestHooksEnabled())
        return kMaxArchiveItems;
    wchar_t value[32]{};
    const DWORD length = ::GetEnvironmentVariableW(
        L"HELLOZIP_ENGINE_TEST_MAX_ARCHIVE_ITEMS", value, _countof(value));
    if (length == 0 || length >= _countof(value))
        return kMaxArchiveItems;
    uint64_t parsed = 0;
    for (DWORD i = 0; i < length; ++i) {
        if (value[i] < L'0' || value[i] > L'9')
            return kMaxArchiveItems;
        parsed = parsed * 10 + static_cast<uint64_t>(value[i] - L'0');
        if (parsed > kMaxArchiveItems)
            return kMaxArchiveItems;
    }
    return parsed == 0 ? kMaxArchiveItems : parsed;
}

// Test-only: simulates the ZS backend failing after the official backend already
// opened the archive and yielded, to exercise restoring the official result.
bool FailZsAfterYieldInjected()
{
    return TestHooksEnabled() && EnvFlagIsOne(L"HELLOZIP_ENGINE_TEST_FAIL_ZS_AFTER_YIELD");
}

std::wstring ArchiveExtensionOf(const std::wstring& absolutePath)
{
    const size_t slash = absolutePath.find_last_of(L"\\/");
    const size_t dot = absolutePath.find_last_of(L'.');
    if (dot == std::wstring::npos || (slash != std::wstring::npos && dot < slash) ||
        dot + 1 >= absolutePath.size())
        return {};
    return Lower(absolutePath.substr(dot + 1));
}

bool ExtensionListContains(const std::wstring& extensionList, const std::wstring& extension)
{
    if (extension.empty())
        return false;
    size_t pos = 0;
    while (pos < extensionList.size()) {
        while (pos < extensionList.size() && std::iswspace(extensionList[pos]))
            ++pos;
        const size_t end = extensionList.find_first_of(L" \t\r\n", pos);
        const size_t length = (end == std::wstring::npos) ? extensionList.size() - pos : end - pos;
        if (length == extension.size() &&
            _wcsnicmp(extensionList.c_str() + pos, extension.c_str(), length) == 0)
            return true;
        if (end == std::wstring::npos)
            break;
        pos = end + 1;
    }
    return false;
}

// True when the first bytes identify a known archive/container format. A .001 volume set whose
// concatenated stream starts like an archive but failed every real handler must not fall back to
// the raw Split handler: that would report a truncated/damaged volume set as a usable archive.
bool LooksLikeKnownArchiveMagic(const unsigned char* data, size_t size)
{
    if (!data)
        return false;
    const auto startsWith = [data, size](const unsigned char* magic, size_t length) {
        return size >= length && std::memcmp(data, magic, length) == 0;
    };
    static const unsigned char k7z[] = {0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C};
    static const unsigned char kZipLocal[] = {0x50, 0x4B, 0x03, 0x04};
    static const unsigned char kZipEmpty[] = {0x50, 0x4B, 0x05, 0x06};
    static const unsigned char kZipSpanned[] = {0x50, 0x4B, 0x07, 0x08};
    static const unsigned char kRar[] = {0x52, 0x61, 0x72, 0x21, 0x1A, 0x07};
    static const unsigned char kGzip[] = {0x1F, 0x8B, 0x08};
    static const unsigned char kBzip2[] = {0x42, 0x5A, 0x68};
    static const unsigned char kXz[] = {0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00};
    static const unsigned char kZstd[] = {0x28, 0xB5, 0x2F, 0xFD};
    static const unsigned char kLz4[] = {0x04, 0x22, 0x4D, 0x18};
    static const unsigned char kCab[] = {0x4D, 0x53, 0x43, 0x46};
    static const unsigned char kWim[] = {0x4D, 0x53, 0x57, 0x49, 0x4D, 0x00, 0x00, 0x00};
    static const unsigned char kTarUstar[] = {0x75, 0x73, 0x74, 0x61, 0x72};
    return startsWith(k7z, sizeof(k7z)) ||
        startsWith(kZipLocal, sizeof(kZipLocal)) ||
        startsWith(kZipEmpty, sizeof(kZipEmpty)) ||
        startsWith(kZipSpanned, sizeof(kZipSpanned)) ||
        startsWith(kRar, sizeof(kRar)) ||
        startsWith(kGzip, sizeof(kGzip)) ||
        startsWith(kBzip2, sizeof(kBzip2)) ||
        startsWith(kXz, sizeof(kXz)) ||
        startsWith(kZstd, sizeof(kZstd)) ||
        startsWith(kLz4, sizeof(kLz4)) ||
        startsWith(kCab, sizeof(kCab)) ||
        startsWith(kWim, sizeof(kWim)) ||
        (size >= 262 && std::memcmp(data + 257, kTarUstar, sizeof(kTarUstar)) == 0);
}

bool MatchesHandlerSignature(
    HZ_Backend* backend, uint32_t formatIndex,
    const unsigned char* data, size_t dataSize)
{
    if (!data || dataSize == 0)
        return false;
    uint32_t offset = 0;
    hz::PropGuard offProp;
    if (SUCCEEDED(ReadHandlerProperty(backend, formatIndex, 8 /* kSignatureOffset */, &offProp.value))) {
        uint64_t val = 0;
        if (PropVariantToUInt64(offProp.value, &val) && val <= dataSize)
            offset = static_cast<uint32_t>(val);
    }

    hz::PropGuard sigProp;
    if (SUCCEEDED(ReadHandlerProperty(backend, formatIndex, 6 /* kSignature */, &sigProp.value)) &&
        sigProp.value.vt == VT_BSTR && sigProp.value.bstrVal) {
        const size_t len = SysStringByteLen(sigProp.value.bstrVal);
        if (len > 0 && offset + len <= dataSize) {
            if (std::memcmp(data + offset, sigProp.value.bstrVal, len) == 0)
                return true;
        }
    }

    hz::PropGuard msigProp;
    if (SUCCEEDED(ReadHandlerProperty(backend, formatIndex, 7 /* kMultiSignature */, &msigProp.value)) &&
        msigProp.value.vt == VT_BSTR && msigProp.value.bstrVal) {
        const auto* raw = reinterpret_cast<const unsigned char*>(msigProp.value.bstrVal);
        const size_t total = SysStringByteLen(msigProp.value.bstrVal);
        size_t pos = 0;
        while (pos < total) {
            const size_t sigLen = raw[pos++];
            if (sigLen == 0 || pos + sigLen > total)
                break;
            if (offset + sigLen <= dataSize && std::memcmp(data + offset, raw + pos, sigLen) == 0)
                return true;
            pos += sigLen;
        }
    }
    return false;
}

bool LooksLikePeImage(const unsigned char* data, size_t size)
{
    if (!data || size < 0x40)
        return false;
    if (data[0] != 'M' || data[1] != 'Z')
        return false;
    const uint32_t peOffset =
        static_cast<uint32_t>(data[0x3C]) |
        (static_cast<uint32_t>(data[0x3D]) << 8) |
        (static_cast<uint32_t>(data[0x3E]) << 16) |
        (static_cast<uint32_t>(data[0x3F]) << 24);
    if (peOffset < 0x40 || static_cast<size_t>(peOffset) + 4 > size)
        return false;
    return data[peOffset] == 'P' && data[peOffset + 1] == 'E' &&
           data[peOffset + 2] == 0 && data[peOffset + 3] == 0;
}

bool ContainsSevenZipSignature(const unsigned char* data, size_t size)
{
    static constexpr unsigned char kSignature[6] = {0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C};
    if (!data || size <= sizeof(kSignature))
        return false;
    const unsigned char* begin = data + 1; // offset 0 is handled by the normal passes
    const unsigned char* end = data + size;
    return std::search(begin, end, kSignature, kSignature + sizeof(kSignature)) != end;
}

class OpenCallback final : public hz::IArchiveOpenCallback,
                           public hz::ICryptoGetTextPassword
{
public:
    OpenCallback(HZ_PasswordCallback pwdCb, void* userData)
        : pwdCb_(pwdCb), userData_(userData) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) || hz::IsIid(riid, hz::iid::IArchiveOpenCallback)) {
            *ppvObject = static_cast<hz::IArchiveOpenCallback*>(this);
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::ICryptoGetTextPassword)) {
            *ppvObject = static_cast<hz::ICryptoGetTextPassword*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return refs_.fetch_add(1, std::memory_order_relaxed) + 1;
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG remaining = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (remaining == 0)
            delete this;
        return remaining;
    }

    HRESULT STDMETHODCALLTYPE SetTotal(const UInt64*, const UInt64*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64*, const UInt64*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE CryptoGetTextPassword(BSTR* password) override
    {
        HZ_COM_TRY { return CryptoGetTextPasswordImpl(password); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT CryptoGetTextPasswordImpl(BSTR* password)
    {
        if (!password)
            return E_POINTER;
        *password = nullptr;
        passwordRequested_ = true;
        const HRESULT hr = PasswordFromCallback(pwdCb_, userData_, password);
        if (SUCCEEDED(hr) && *password) {
            if (!cachedPassword_.empty())
                ::SecureZeroMemory(cachedPassword_.data(), cachedPassword_.size() * sizeof(wchar_t));
            cachedPassword_.assign(*password, SysStringLen(*password));
            hasCachedPassword_ = true;
        }
        return hr;
    }

    ~OpenCallback()
    {
        if (!cachedPassword_.empty())
            ::SecureZeroMemory(cachedPassword_.data(), cachedPassword_.size() * sizeof(wchar_t));
    }

    bool PasswordRequested() const noexcept { return passwordRequested_; }
    bool HasCachedPassword() const noexcept { return hasCachedPassword_; }
    const std::wstring& CachedPassword() const noexcept { return cachedPassword_; }

private:
    std::atomic<ULONG> refs_{1};
    HZ_PasswordCallback pwdCb_ = nullptr;
    void* userData_ = nullptr;
    bool passwordRequested_ = false;
    bool hasCachedPassword_ = false;
    std::wstring cachedPassword_;
};

class VolumeOpenCallback final : public hz::IArchiveOpenCallback,
                                 public hz::IArchiveOpenVolumeCallback
{
public:
    explicit VolumeOpenCallback(const std::wstring& firstVolumePath)
        : dir_(ParentDirectory(firstVolumePath)),
          firstLeaf_(LeafName(firstVolumePath)),
          firstPath_(firstVolumePath) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) || hz::IsIid(riid, hz::iid::IArchiveOpenCallback)) {
            *ppvObject = static_cast<hz::IArchiveOpenCallback*>(this);
            AddRef();
            return S_OK;
        }
        if (hz::IsIid(riid, hz::iid::IArchiveOpenVolumeCallback)) {
            *ppvObject = static_cast<hz::IArchiveOpenVolumeCallback*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return refs_.fetch_add(1, std::memory_order_relaxed) + 1;
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        const ULONG remaining = refs_.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (remaining == 0)
            delete this;
        return remaining;
    }

    HRESULT STDMETHODCALLTYPE SetTotal(const UInt64*, const UInt64*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64*, const UInt64*) override { return S_OK; }

    HRESULT STDMETHODCALLTYPE GetProperty(PROPID propID, PROPVARIANT* value) override
    {
        HZ_COM_TRY { return GetPropertyImpl(propID, value); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT GetPropertyImpl(PROPID propID, PROPVARIANT* value)
    {
        if (!value)
            return E_POINTER;
        hz::InitProp(value);
        if (propID == kPidName)
            return hz::SetPropBstr(value, firstLeaf_.c_str());
        if (propID == kPidSize) {
            WIN32_FILE_ATTRIBUTE_DATA data{};
            if (FileExistsAt(firstPath_, &data)) {
                const uint64_t size =
                    (static_cast<uint64_t>(data.nFileSizeHigh) << 32) | data.nFileSizeLow;
                hz::SetPropU64(value, size);
            }
            return S_OK;
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetStream(const wchar_t* name, hz::IInStream** inStream) override
    {
        HZ_COM_TRY { return GetStreamImpl(name, inStream); }
        HZ_COM_CATCH_HRESULT
    }

    HRESULT GetStreamImpl(const wchar_t* name, hz::IInStream** inStream)
    {
        if (!inStream)
            return E_POINTER;
        *inStream = nullptr;
        if (!name || !name[0] || dir_.empty())
            return S_FALSE;
        const std::wstring leaf(name);
        if (leaf == L"." || leaf == L".." ||
            leaf.find_first_of(L"\\/:*?\"<>|") != std::wstring::npos) {
            return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
        }
        const std::wstring candidate = dir_ + L"\\" + leaf;
        WIN32_FILE_ATTRIBUTE_DATA data{};
        if (!FileExistsAt(candidate, &data) ||
            (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
            return S_FALSE;
        }
        return OpenInFileStream(candidate, true, inStream);
    }

private:
    std::atomic<ULONG> refs_{1};
    std::wstring dir_;
    std::wstring firstLeaf_;
    std::wstring firstPath_;
};

struct CachedPasswordContext
{
    const std::wstring* password = nullptr;
};

int32_t __stdcall ReplayCachedPasswordCallback(
    void* userData, wchar_t* outPassword, uint32_t maxChars)
{
    if (!userData || !outPassword || maxChars == 0)
        return 0;
    const auto* ctx = static_cast<const CachedPasswordContext*>(userData);
    if (!ctx->password)
        return 0;
    const size_t copied = std::min<size_t>(ctx->password->size(), static_cast<size_t>(maxChars - 1));
    if (copied > 0)
        std::wmemcpy(outPassword, ctx->password->data(), copied);
    outPassword[copied] = L'\0';
    return 1;
}

struct BackendOpenResult
{
    hz::ComPtr<hz::IInArchive> iface;
    std::wstring formatName;
    bool headersEncrypted = false;
    bool pePrefixedContainer = false;
    bool sawAbort = false;
    bool suppressedSplitFallback = false;
    bool hasCachedPassword = false;
    std::wstring cachedPassword;
    HRESULT lastHandlerHr = E_FAIL;

    ~BackendOpenResult()
    {
        if (!cachedPassword.empty())
            ::SecureZeroMemory(cachedPassword.data(), cachedPassword.size() * sizeof(wchar_t));
    }
};

HRESULT OpenOnBackend(
    HZ_Backend* backend, const std::wstring& absolute,
    const std::wstring& archiveExtension, bool volumeSet,
    hz::ComPtr<hz::IInStream>& stream, const std::vector<unsigned char>& prefix,
    size_t prefixSize, HZ_PasswordCallback pwdCb, void* userData,
    const std::wstring& forcedFormat,
    BackendOpenResult* out)
{
    if (!backend || !out)
        return E_INVALIDARG;
    out->iface.reset();
    out->formatName.clear();
    out->headersEncrypted = false;
    out->pePrefixedContainer = false;
    out->sawAbort = false;
    out->suppressedSplitFallback = false;
    out->lastHandlerHr = E_FAIL;

    const std::wstring forcedLower = Lower(forcedFormat);
    const bool explicitFormat = !forcedLower.empty();
    uint32_t forcedIndex = 0;
    if (explicitFormat &&
        FAILED(FindBackendFormatIndex(backend, forcedFormat, &forcedIndex))) {
        // The requested handler lives on the other backend (for example an
        // official container selected on the plugin pass). Do not fall back to
        // another format: the next backend may own the named handler.
        return S_OK;
    }

    const uint32_t formatCount = backend->formatCount;
    bool opened = false;
    bool sawAbort = false;
    HRESULT lastHandlerHr = E_FAIL;
    bool extensionMatchedAny = false;

    // Format probing: stream handlers such as Brotli intentionally return S_OK
    // from Open() without validating input, leaving validation to IsArc().
    // Therefore we must never select a handler from Open() alone.
    for (int pass = 0; pass < (explicitFormat ? 1 : 3) && !out->iface; ++pass) {
        if (pass >= 1 && sawAbort)
            break; // Never probe fallback formats after an encrypted header prompt was rejected/cancelled.
        if (pass == 2 && (extensionMatchedAny || LooksLikeKnownArchiveMagic(prefix.data(), prefixSize)))
            break; // Signature-less stream decoders (e.g. brotli) must not hijack known-extension or known-signature files.
        for (uint32_t i = 0; i < formatCount && !out->iface; ++i) {
            if (explicitFormat && i != forcedIndex)
                continue;
            hz::PropGuard classProp;
            HRESULT hr = ReadHandlerProperty(backend, i, 1 /* kClassID */, &classProp.value);
            if (FAILED(hr) || classProp.value.vt != VT_BSTR)
                continue;
            hz::PropGuard nameProp;
            std::wstring handlerName;
            if (SUCCEEDED(ReadHandlerProperty(backend, i, 0 /* kName */, &nameProp.value)))
                PropVariantToString(nameProp.value, &handlerName);
            // Defense in depth: the ZS 26.05 backend must never invoke any LZX-capable
            // handler (Cab/Chm/Hxs/Wim), even for renamed, PE-prefixed or preferZs opens.
            if (!backend->isOfficial &&
                hz::routing::IsOfficialOnlyLzxHandlerName(handlerName))
                continue;
            hz::PropGuard extProp;
            std::wstring handlerExtensions;
            if (SUCCEEDED(ReadHandlerProperty(backend, i, 2 /* kExtension */, &extProp.value)))
                PropVariantToString(extProp.value, &handlerExtensions);
            const bool extensionMatch = ExtensionListContains(handlerExtensions, archiveExtension);
            if (pass == 0) {
                if (!explicitFormat) {
                    if (!extensionMatch)
                        continue;
                    // Any known handler extension blocks the signature-less pass 2,
                    // even when that handler is opt-in only. A garbage .chm/.msi/.exe
                    // must not fall through to Base64 or another stream decoder.
                    extensionMatchedAny = true;
                    if (!hz::routing::IsAutoOpenAllowedHandler(handlerName))
                        continue;
                }
            } else {
                if (!explicitFormat && !hz::routing::IsAutoOpenAllowedHandler(handlerName))
                    continue;
                if (extensionMatch)
                    continue;
            }

            HZ_Backend::Func_IsArc isArc = nullptr;
            if (backend->getIsArc) {
                HZ_Backend::Func_IsArc resolved = nullptr;
                if (SUCCEEDED(backend->getIsArc(i, &resolved)))
                    isArc = resolved;
            }
            if (explicitFormat || pass == 0) {
                // k_IsArc_Res_NEED_MORE (2) is not a rejection: hand it to Open()
                // and let the real handler decide with the complete stream.
                if (isArc && isArc(prefix.data(), prefixSize) == 0)
                    continue;
            } else if (pass == 1) {
                // Strict magic-signature match (handles misnamed containers like .7z renamed to .zip).
                if (!MatchesHandlerSignature(backend, i, prefix.data(), prefixSize))
                    continue;
            } else {
                // Unknown extension only: allow handlers whose IsArc confirms content.
                if (!isArc || isArc(prefix.data(), prefixSize) == 0)
                    continue;
            }

            GUID clsid{};
            if (FAILED(GuidFromPropVariant(classProp.value, &clsid)))
                continue;
            hz::IInArchive* candidate = nullptr;
            hr = CreateComObject(
                backend, clsid, hz::iid::IInArchive, reinterpret_cast<void**>(&candidate));
            if (FAILED(hr) || !candidate)
                continue;
            hz::ComPtr<hz::IInArchive> candidateHolder(candidate);

            hr = stream->Seek(0, 0, nullptr);
            if (FAILED(hr)) {
                lastHandlerHr = hr;
                continue;
            }
            auto* callback = new (std::nothrow) OpenCallback(pwdCb, userData);
            if (!callback)
                return E_OUTOFMEMORY;
            hz::ComPtr<hz::IArchiveOpenCallback> callbackHolder(callback);
            const UInt64 maxCheckStartPosition = 1ull << 23;
            hr = candidate->Open(stream.get(), &maxCheckStartPosition, callback);
            if (hr == E_ABORT || (hr != S_OK && callback->PasswordRequested()))
                sawAbort = true;
            // Some handlers (notably 7z with bad encrypted headers or corrupt
            // databases) return S_FALSE after partially parsing. Only S_OK is
            // a fully opened archive.
            if (hr == S_OK) {
                out->iface = std::move(candidateHolder);
                out->formatName = std::move(handlerName);
                out->headersEncrypted = callback->PasswordRequested();
                if (callback->HasCachedPassword()) {
                    out->hasCachedPassword = true;
                    out->cachedPassword = callback->CachedPassword();
                }
                opened = true;
                break;
            }
            lastHandlerHr = hr;
            candidate->Close();
            if (sawAbort)
                break;
        }
    }

    // SFX fallback: extension/signature/IsArc probing could not identify the
    // file. If it is a PE image whose first 1 MiB contains the 7z signature at
    // a non-zero offset (i.e. an executable stub prepended to a 7z payload),
    // let this backend's 7z handler itself search for the real header within 8 MiB.
    // A plain PE file without a valid embedded 7z archive still fails here.
    if (!out->iface && !sawAbort && (!explicitFormat || forcedLower == L"7z") &&
        LooksLikePeImage(prefix.data(), prefixSize) &&
        ContainsSevenZipSignature(prefix.data(), prefixSize)) {
        uint32_t sevenZipFormatIndex = 0;
        if (SUCCEEDED(FindBackendFormatIndex(backend, L"7z", &sevenZipFormatIndex))) {
            hz::PropGuard classProp;
            if (SUCCEEDED(ReadHandlerProperty(
                    backend, sevenZipFormatIndex, 1 /* kClassID */, &classProp.value))) {
                GUID clsid{};
                if (SUCCEEDED(GuidFromPropVariant(classProp.value, &clsid))) {
                    hz::IInArchive* candidate = nullptr;
                    if (SUCCEEDED(CreateComObject(
                            backend, clsid, hz::iid::IInArchive,
                            reinterpret_cast<void**>(&candidate))) && candidate) {
                        hz::ComPtr<hz::IInArchive> candidateHolder(candidate);
                        if (SUCCEEDED(stream->Seek(0, 0, nullptr))) {
                            auto* callback = new (std::nothrow) OpenCallback(pwdCb, userData);
                            if (!callback)
                                return E_OUTOFMEMORY;
                            hz::ComPtr<hz::IArchiveOpenCallback> callbackHolder(callback);
                            const UInt64 maxCheckStartPosition = 1ull << 23;
                            const HRESULT sfxHr =
                                candidate->Open(stream.get(), &maxCheckStartPosition, callback);
                            if (sfxHr == E_ABORT ||
                                (sfxHr != S_OK && callback->PasswordRequested()))
                                sawAbort = true;
                            if (sfxHr == S_OK) {
                                out->iface = std::move(candidateHolder);
                                out->formatName = L"7z";
                                out->headersEncrypted = callback->PasswordRequested();
                                if (callback->HasCachedPassword()) {
                                    out->hasCachedPassword = true;
                                    out->cachedPassword = callback->CachedPassword();
                                }
                                out->pePrefixedContainer = true;
                                opened = true;
                            } else {
                                lastHandlerHr = sfxHr;
                                candidate->Close();
                            }
                        }
                    }
                }
            }
        }
    }

    // Raw split-file (.001/.002/...) fallback: when detection over the virtual
    // concatenated stream failed (because the payload itself is not an archive, e.g.
    // movie.mp4.001 + movie.mp4.002), let the Split handler open the literal .001
    // file via IArchiveOpenVolumeCallback so users can inspect and merge/extract it.
    // Known archive signatures or archive extensions are never downgraded to raw Split:
    // a truncated/damaged volume set must fail explicitly instead of exposing its
    // concatenated bytes as a "Split" archive.
    const bool archiveVolumeSet =
        volumeSet && (extensionMatchedAny || LooksLikeKnownArchiveMagic(prefix.data(), prefixSize));
    if (!out->iface && !sawAbort &&
        (!explicitFormat || forcedLower == L"split") && volumeSet &&
        (!archiveVolumeSet || (explicitFormat && forcedLower == L"split"))) {
        uint32_t splitIndex = 0;
        if (SUCCEEDED(FindBackendFormatIndex(backend, L"Split", &splitIndex))) {
            hz::PropGuard classProp;
            if (SUCCEEDED(ReadHandlerProperty(
                    backend, splitIndex, 1 /* kClassID */, &classProp.value))) {
                GUID clsid{};
                if (SUCCEEDED(GuidFromPropVariant(classProp.value, &clsid))) {
                    hz::ComPtr<hz::IInStream> firstStream;
                    if (SUCCEEDED(OpenInFileStream(absolute, true, firstStream.put()))) {
                        hz::IInArchive* candidate = nullptr;
                        if (SUCCEEDED(CreateComObject(
                                backend, clsid, hz::iid::IInArchive,
                                reinterpret_cast<void**>(&candidate))) && candidate) {
                            hz::ComPtr<hz::IInArchive> candidateHolder(candidate);
                            auto* volCb = new (std::nothrow) VolumeOpenCallback(absolute);
                            if (!volCb)
                                return E_OUTOFMEMORY;
                            hz::ComPtr<hz::IArchiveOpenCallback> volHolder(volCb);
                            const UInt64 maxCheckStartPosition = 0;
                            const HRESULT splitHr =
                                candidate->Open(firstStream.get(), &maxCheckStartPosition, volCb);
                            if (splitHr == S_OK) {
                                out->iface = std::move(candidateHolder);
                                stream = std::move(firstStream);
                                out->formatName = L"Split";
                                out->headersEncrypted = false;
                                opened = true;
                            } else {
                                lastHandlerHr = splitHr;
                                candidate->Close();
                            }
                        }
                    }
                }
            }
        }
    }

    // Content-based SFX classification for every successful 7z open, not just the
    // fallback above: a PE image followed by a 7z payload stays an SFX container
    // even when it was opened through another pass (for example a SFX file renamed
    // to ".7z", whose extension matches the 7z handler directly). Mutations must
    // refuse such files so the PE stub can never be dropped by a plain 7z rewrite.
    if (opened && _wcsicmp(out->formatName.c_str(), L"7z") == 0 &&
        LooksLikePeImage(prefix.data(), prefixSize)) {
        out->pePrefixedContainer = true;
    }

    if (!out->iface && !sawAbort && archiveVolumeSet)
        out->suppressedSplitFallback = true;
    out->sawAbort = sawAbort;
    out->lastHandlerHr = lastHandlerHr;
    return S_OK;
}

bool IsSupportedZipCodePage(uint32_t codePage)
{
    switch (codePage) {
    case 437:
    case 932:
    case 936:
    case 949:
    case 950:
    case 1252:
    case 65001:
        return true;
    default:
        return false;
    }
}

} // namespace

extern "C" {

int32_t HZ_OpenArchiveInternal(
    HZ_Engine* engine, const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb, void* userData, HZ_Archive** outArchive, bool preferZs,
    const wchar_t* formatName)
HZ_EXPORT_TRY
{
    if (outArchive)
        *outArchive = nullptr;
    if (!engine || !archivePath || !archivePath[0] || !outArchive)
        return E_INVALIDARG;

    std::wstring forcedFormat;
    if (formatName && formatName[0]) {
        forcedFormat = formatName;
        bool found = false;
        for (const HZ_BackendIndex& slot : engine->formats) {
            hz::PropGuard nameProp;
            std::wstring available;
            if (SUCCEEDED(ReadHandlerProperty(
                    slot.backend, slot.backendIndex, 0 /* kName */, &nameProp.value)) &&
                PropVariantToString(nameProp.value, &available) &&
                _wcsicmp(available.c_str(), forcedFormat.c_str()) == 0) {
                found = true;
                break;
            }
        }
        if (!found) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_NOT_FOUND),
                L"Archive format '%s' is not available; use a format name listed by 'hz formats'",
                forcedFormat.c_str());
        }
    }
    const std::wstring forcedFormatLower = Lower(forcedFormat);

    const std::wstring absolute = GetFullPathString(archivePath);
    if (absolute.empty()) {
        const DWORD error = ::GetLastError();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not resolve archive path '%s'", archivePath);
    }
    const DWORD attrs = ::GetFileAttributesW(ToExtendedPath(absolute).c_str());
    if (attrs == INVALID_FILE_ATTRIBUTES || (attrs & FILE_ATTRIBUTE_DIRECTORY)) {
        const DWORD error = attrs == INVALID_FILE_ATTRIBUTES ? ::GetLastError() : ERROR_FILE_NOT_FOUND;
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Archive file was not found: '%s'", absolute.c_str());
    }

    const std::wstring volumeSuffix = L".001";
    const bool volumeSet = absolute.size() > volumeSuffix.size() &&
        _wcsicmp(absolute.c_str() + absolute.size() - volumeSuffix.size(), volumeSuffix.c_str()) == 0;
    const std::wstring detectionName = volumeSet
        ? absolute.substr(0, absolute.size() - volumeSuffix.size())
        : absolute;
    hz::ComPtr<hz::IInStream> stream;
    HRESULT hr = volumeSet
        ? OpenVolumeSetStream(detectionName, stream.put())
        : OpenInFileStream(absolute, true, stream.put());
    if (FAILED(hr))
        return FailEngine(
            engine, hr, L"Could not open archive file '%s'", absolute.c_str());

    const std::wstring archiveExtension = ArchiveExtensionOf(detectionName);
    std::vector<unsigned char> prefix(1u << 20);
    size_t prefixSize = 0;
    hr = stream->Seek(0, 0, nullptr);
    if (SUCCEEDED(hr)) {
        while (prefixSize < prefix.size()) {
            UInt32 got = 0;
            const UInt32 request = static_cast<UInt32>(
                std::min<size_t>(prefix.size() - prefixSize, 1u << 20));
            hr = stream->Read(prefix.data() + prefixSize, request, &got);
            if (FAILED(hr) || got == 0)
                break;
            prefixSize += got;
        }
    }

    // Single-kernel architecture: ALL container formats (7z, zip, tar, rar, rar5, cab,
    // chm, hxs, wim, iso, udf, gz, bz2, xz, zst, pe, nsis, ...) open exclusively on the
    // pinned official 7-Zip 26.06+ DLL (with SetCodecs wired for ZSTD/Brotli/LZ4/LZ5/Lizard
    // and ZIP method-93 ZSTD decoding). Only the 5 plugin-only single-stream extensions
    // (.br/.lz4/.lz5/.liz/.lz) try HelloZip.Codecs.dll first (and may fall back to official
    // if a container archive was renamed to one of those extensions). Automatic opens are
    // additionally restricted to the safe-archive allowlist; explicit --format opens route
    // directly to the named handler's owning backend.
    const bool officialOnlyLzx =
        hz::routing::IsOfficialOnlyLzxExtension(archiveExtension) ||
        hz::routing::IsOfficialOnlyLzxMagic(prefix.data(), prefixSize);
    HZ_Backend* order[2] = {nullptr, nullptr};
    if (officialOnlyLzx) {
        order[0] = &engine->official;
    } else if (hz::routing::IsPluginOnlyOpenFormat(forcedFormatLower) ||
               hz::routing::IsZsPreferredExtension(archiveExtension) || preferZs) {
        order[0] = &engine->zs;
        order[1] = &engine->official;
    } else {
        order[0] = &engine->official;
        order[1] = nullptr;
    }

    hz::ComPtr<hz::IInArchive> opened;
    std::wstring openedFormatName;
    bool openedHeadersEncrypted = false;
    bool openedPePrefixedContainer = false;
    HZ_Backend* openedBackend = nullptr;
    HRESULT lastHandlerHr = E_FAIL;
    bool sawAbort = false;
    bool suppressedSplitFallback = false;
    bool hasCachedPassword = false;
    std::wstring cachedPassword;
    PasswordZeroGuard cachedPasswordGuard(&cachedPassword);
    auto wipeCachedPassword = [&]() {
        if (!cachedPassword.empty())
            ::SecureZeroMemory(cachedPassword.data(), cachedPassword.size() * sizeof(wchar_t));
        cachedPassword.clear();
        hasCachedPassword = false;
    };
    const uint64_t maxArchiveItems = MaxArchiveItemsLimit();
    // When the official backend opened the archive and yielded to ZS, keep the open
    // official result until ZS is known to succeed; if ZS fails to open, restore it
    // instead of failing the whole open (ENG-06).
    hz::ComPtr<hz::IInArchive> yieldedOfficial;
    std::wstring yieldedFormatName;
    bool yieldedHeadersEncrypted = false;
    bool yieldedPePrefixedContainer = false;
    HZ_Backend* yieldedBackend = nullptr;
    for (int attempt = 0; attempt < 2 && !opened; ++attempt) {
        HZ_Backend* backend = order[attempt];
        if (!backend)
            continue;
        if (backend == &engine->zs)
            engine->zsOpenAttempts.fetch_add(1, std::memory_order_relaxed);
        else
            engine->officialOpenAttempts.fetch_add(1, std::memory_order_relaxed);
        if (backend == &engine->zs && yieldedOfficial && FailZsAfterYieldInjected())
            continue; // Test-only: force the ZS attempt to fail after a yield.
        CachedPasswordContext replayCtx{&cachedPassword};
        HZ_PasswordCallback attemptPwdCb = hasCachedPassword ? ReplayCachedPasswordCallback : pwdCb;
        void* attemptUserData = hasCachedPassword ? &replayCtx : userData;
        BackendOpenResult result;
        hr = OpenOnBackend(
            backend, absolute, archiveExtension, volumeSet, stream,
            prefix, prefixSize, attemptPwdCb, attemptUserData, forcedFormat, &result);
        if (FAILED(hr)) {
            if (yieldedOfficial) {
                // A backend attempted after the official yield failed hard (for example
                // out of memory): fall back to the already-open official result.
                break;
            }
            wipeCachedPassword();
            return hr;
        }
        if (result.lastHandlerHr != E_FAIL || lastHandlerHr == E_FAIL)
            lastHandlerHr = result.lastHandlerHr;
        if (!result.iface && result.suppressedSplitFallback)
            suppressedSplitFallback = true;
        if (result.sawAbort) {
            sawAbort = true;
            // Do not fall back to the second backend after a password prompt was cancelled
            // or rejected: 7z header encryption is standard AES, and re-prompting confuses users.
            if (!result.iface)
                break;
        }
        if (!result.iface)
            continue;
        if (attempt == 0 && !officialOnlyLzx && backend == &engine->official) {
            // Enforce the archive item limit before the pre-yield method scan walks
            // every declared item, so a malicious item count cannot amplify open CPU.
            uint32_t probeCount = 0;
            if (SUCCEEDED(result.iface->GetNumberOfItems(&probeCount)) &&
                probeCount > maxArchiveItems) {
                result.iface->Close();
                wipeCachedPassword();
                return FailEngine(
                    engine, HRESULT_FROM_WIN32(ERROR_NOT_ENOUGH_QUOTA),
                    L"Archive '%s' contains too many items (%u; limit %llu)",
                    absolute.c_str(), probeCount,
                    static_cast<unsigned long long>(maxArchiveItems));
            }
            if (hz::routing::OfficialOpenShouldYieldToZs(result.iface.get(), result.formatName)) {
                if (result.hasCachedPassword) {
                    wipeCachedPassword();
                    cachedPassword = result.cachedPassword;
                    hasCachedPassword = true;
                }
                yieldedOfficial = std::move(result.iface);
                yieldedFormatName = std::move(result.formatName);
                yieldedHeadersEncrypted = result.headersEncrypted;
                yieldedPePrefixedContainer = result.pePrefixedContainer;
                yieldedBackend = backend;
                continue;
            }
        }
        opened = std::move(result.iface);
        openedFormatName = std::move(result.formatName);
        openedHeadersEncrypted = result.headersEncrypted;
        openedPePrefixedContainer = result.pePrefixedContainer;
        openedBackend = backend;
    }
    if (!opened && yieldedOfficial) {
        // The backend that received the yield did not open the archive: restore the
        // official instance that did open successfully.
        opened = std::move(yieldedOfficial);
        openedFormatName = std::move(yieldedFormatName);
        openedHeadersEncrypted = yieldedHeadersEncrypted;
        openedPePrefixedContainer = yieldedPePrefixedContainer;
        openedBackend = yieldedBackend;
    } else if (yieldedOfficial) {
        yieldedOfficial->Close();
        yieldedOfficial.reset();
    }
    wipeCachedPassword();

    if (!opened) {
        if (sawAbort && !pwdCb) {
            return FailEngine(
                engine, HZ_E_CREDENTIAL_FAILURE,
                L"Archive '%s' needs a password (or its format is not recognized)",
                absolute.c_str());
        }
        if (sawAbort) {
            return FailEngine(
                engine, HZ_E_CREDENTIAL_FAILURE,
                L"Opening archive '%s' was cancelled or the password was rejected",
                absolute.c_str());
        }
        if (suppressedSplitFallback) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_FILE_CORRUPT),
                L"Archive '%s' looks like an incomplete or damaged volume set; refusing to fall back to the raw Split format",
                absolute.c_str());
        }
        if (!forcedFormat.empty()) {
            return FailEngine(
                engine, HRESULT_FROM_WIN32(ERROR_BAD_FORMAT),
                L"File '%s' could not be opened as format '%s' (last handler: %s)",
                absolute.c_str(), forcedFormat.c_str(), FormatHResult(lastHandlerHr).c_str());
        }
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_BAD_FORMAT),
            L"File '%s' is not a supported archive (last handler: %s)",
            absolute.c_str(), FormatHResult(lastHandlerHr).c_str());
    }

    uint32_t itemCount = 0;
    hr = opened->GetNumberOfItems(&itemCount);
    if (FAILED(hr)) {
        opened->Close();
        return FailEngine(engine, hr, L"Could not count items in '%s'", absolute.c_str());
    }
    if (itemCount > maxArchiveItems) {
        opened->Close();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_NOT_ENOUGH_QUOTA),
            L"Archive '%s' contains too many items (%u; limit %llu)",
            absolute.c_str(), itemCount,
            static_cast<unsigned long long>(maxArchiveItems));
    }

    auto result = std::unique_ptr<HZ_Archive>(new (std::nothrow) HZ_Archive());
    if (!result) {
        opened->Close();
        return E_OUTOFMEMORY;
    }
    // Fill every potentially-throwing std::wstring field before moving ownership of the
    // opened archive into the result, so a bad_alloc here closes the archive cleanly
    // instead of leaking the HZ_Archive and its engine reference.
    try {
        result->archivePath = absolute;
        result->formatName = std::move(openedFormatName);
    } catch (...) {
        opened->Close();
        throw;
    }
    result->backend = openedBackend;
    result->iface = std::move(opened);
    result->stream = std::move(stream);
    result->itemCount = itemCount;
    result->headersEncrypted = openedHeadersEncrypted;
    result->pePrefixedContainer = openedPePrefixedContainer;
    result->engine = engine;
    EngineAddRef(engine);
    *outArchive = result.release();
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_OpenArchiveWithFormat(
    HZ_Engine* engine, const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb, void* userData,
    const wchar_t* formatName, HZ_Archive** outArchive)
HZ_EXPORT_TRY
{
    if (!formatName || !formatName[0])
        return E_INVALIDARG;
    return HZ_OpenArchiveInternal(
        engine, archivePath, pwdCb, userData, outArchive, false, formatName);
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_OpenArchive(
    HZ_Engine* engine, const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb, void* userData, HZ_Archive** outArchive)
HZ_EXPORT_TRY
{
    return HZ_OpenArchiveInternal(engine, archivePath, pwdCb, userData, outArchive, false, nullptr);
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_SetArchiveCodePage(HZ_Archive* archive, uint32_t codePage)
HZ_EXPORT_TRY
{
    if (!archive || !archive->iface || !archive->engine)
        return E_INVALIDARG;
    // 0 keeps 7-Zip's default heuristic. It must NOT be forwarded as ISetProperties("cp", 0):
    // the ZIP handler treats cp=0 as CP_ACP, not as "automatic".
    if (codePage == 0)
        return S_OK;
    if (_wcsicmp(archive->formatName.c_str(), L"zip") != 0)
        return FailEngine(
            archive->engine, E_NOTIMPL,
            L"File name code page override is supported only for ZIP archives (format: %s)",
            archive->formatName.c_str());
    if (!IsSupportedZipCodePage(codePage) ||
        !::IsValidCodePage(static_cast<UINT>(codePage)))
        return FailEngine(
            archive->engine, E_INVALIDARG,
            L"Unsupported ZIP file name code page %u "
            L"(supported: 437, 932, 936, 949, 950, 1252, 65001)",
            codePage);

    hz::ISetProperties* rawSetProps = nullptr;
    HRESULT hr = archive->iface->QueryInterface(
        hz::iid::ISetProperties, reinterpret_cast<void**>(&rawSetProps));
    if (FAILED(hr) || !rawSetProps)
        return FailEngine(
            archive->engine, E_NOTIMPL,
            L"ZIP handler '%s' does not expose ISetProperties for the 'cp' property",
            archive->formatName.c_str());
    hz::ComPtr<hz::ISetProperties> setProps(rawSetProps);
    const wchar_t* names[] = {L"cp"};
    hz::PropGuard value;
    hz::SetPropU32(&value.value, codePage);
    hr = setProps->SetProperties(names, &value.value, 1);
    if (FAILED(hr))
        return FailEngine(
            archive->engine, hr,
            L"ZIP handler rejected file name code page %u", codePage);

    // A changed code page can change the decoded path set; drop derived state.
    archive->singleTopFolderCache = -1;
    archive->borrowedPath.clear();
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_GetItemCount(HZ_Archive* archive, uint32_t* outCount)
HZ_EXPORT_TRY
{
    if (!archive || !outCount)
        return E_INVALIDARG;
    *outCount = archive->itemCount;
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_GetItemInfo(HZ_Archive* archive, uint32_t index, HZ_EntryInfo* outInfo)
HZ_EXPORT_TRY
{
    if (!archive || !archive->iface || !outInfo)
        return E_INVALIDARG;
    std::memset(outInfo, 0, sizeof(*outInfo));
    if (index >= archive->itemCount) {
        return FailEngine(
            archive->engine, E_BOUNDS, L"Item index %u is out of range (count=%u)",
            index, archive->itemCount);
    }
    auto get = [&](PROPID propId, PROPVARIANT* value) -> HRESULT {
        hz::ClearProp(value);
        hz::InitProp(value);
        return archive->iface->GetProperty(index, propId, value);
    };

    hz::PropGuard path;
    HRESULT hr = get(kPidPath, &path.value);
    if (FAILED(hr))
        return FailEngine(archive->engine, hr, L"Could not read path of item %u", index);
    archive->borrowedPath.clear();
    if (path.value.vt == VT_BSTR || path.value.vt == VT_LPWSTR)
        PropVariantToString(path.value, &archive->borrowedPath);
    outInfo->index = index;
    outInfo->relPath = archive->borrowedPath.c_str();
    outInfo->relPathChars = static_cast<uint32_t>(archive->borrowedPath.size());

    hz::PropGuard prop;
    if (SUCCEEDED(get(kPidIsDir, &prop.value)) && prop.value.vt == VT_BOOL)
        outInfo->isDir = prop.value.boolVal != VARIANT_FALSE ? 1 : 0;

    if (archive->borrowedPath.empty() && !outInfo->isDir && archive->itemCount == 1)
        archive->borrowedPath = SynthesizeFallbackEntryName(archive);
    outInfo->relPath = archive->borrowedPath.c_str();
    outInfo->relPathChars = static_cast<uint32_t>(archive->borrowedPath.size());

    if (SUCCEEDED(get(kPidEncrypted, &prop.value)) && prop.value.vt == VT_BOOL)
        outInfo->isEncrypted = prop.value.boolVal != VARIANT_FALSE ? 1 : 0;
    if (SUCCEEDED(get(kPidSize, &prop.value)))
        PropVariantToUInt64(prop.value, &outInfo->size);
    if (SUCCEEDED(get(kPidPackSize, &prop.value)))
        PropVariantToUInt64(prop.value, &outInfo->packedSize);
    if (SUCCEEDED(get(kPidAttrib, &prop.value))) {
        uint64_t value = 0;
        if (PropVariantToUInt64(prop.value, &value))
            outInfo->attrib = static_cast<uint32_t>(value);
    }
    if (SUCCEEDED(get(kPidMTime, &prop.value)) && prop.value.vt == VT_FILETIME) {
        outInfo->mtimeUtcFileTime = static_cast<int64_t>(
            (static_cast<uint64_t>(prop.value.filetime.dwHighDateTime) << 32) |
            prop.value.filetime.dwLowDateTime);
    }
    if (SUCCEEDED(get(kPidCRC, &prop.value))) {
        uint64_t crc = 0;
        if (PropVariantToUInt64(prop.value, &crc)) {
            outInfo->crc32 = static_cast<uint32_t>(crc);
            outInfo->crcDefined = 1;
        }
    }
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_HasSingleTopLevelItem(HZ_Archive* archive, int32_t* outSingle)
HZ_EXPORT_TRY
{
    if (!archive || !outSingle)
        return E_INVALIDARG;
    *outSingle = ComputeSingleTopFolder(archive) ? 1 : 0;
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

uint32_t HZ_GetArchiveFormatName(HZ_Archive* archive, wchar_t* buf, uint32_t maxChars)
HZ_EXPORT_TRY
{
    if (!archive)
        return 0;
    if (buf && maxChars > 0) {
        const size_t copied = (archive->formatName.size() < maxChars - 1)
            ? archive->formatName.size()
            : static_cast<size_t>(maxChars - 1);
        if (copied)
            std::wmemcpy(buf, archive->formatName.data(), copied);
        buf[copied] = L'\0';
    }
    return static_cast<uint32_t>(archive->formatName.size());
}
HZ_EXPORT_CATCH_UINT32

uint32_t HZ_GetArchiveBackendName(HZ_Archive* archive, wchar_t* buf, uint32_t maxChars)
HZ_EXPORT_TRY
{
    const wchar_t* name = archive && archive->backend && archive->backend->isOfficial
        ? L"official" : L"zs";
    const size_t length = std::wcslen(name);
    if (buf && maxChars > 0) {
        const size_t copied = (length < maxChars - 1) ? length : static_cast<size_t>(maxChars - 1);
        std::wmemcpy(buf, name, copied);
        buf[copied] = L'\0';
    }
    return static_cast<uint32_t>(length);
}
HZ_EXPORT_CATCH_UINT32

uint64_t HZ_GetBackendAttemptCount(HZ_Engine* engine, int32_t official)
HZ_EXPORT_TRY
{
    if (!engine)
        return 0;
    return official
        ? engine->officialOpenAttempts.load(std::memory_order_relaxed)
        : engine->zsOpenAttempts.load(std::memory_order_relaxed);
}
HZ_EXPORT_CATCH_UINT64

int32_t HZ_GetArchiveHeadersEncrypted(HZ_Archive* archive, int32_t* outEncrypted)
HZ_EXPORT_TRY
{
    if (!archive || !outEncrypted)
        return E_INVALIDARG;
    *outEncrypted = archive->headersEncrypted ? 1 : 0;
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

void HZ_CloseArchive(HZ_Archive* archive)
HZ_EXPORT_TRY
{
    if (!archive)
        return;
    if (archive->iface) {
        archive->iface->Close();
        archive->iface.reset();
    }
    archive->stream.reset();
    HZ_Engine* engine = archive->engine;
    delete archive;
    EngineRelease(engine);
}
HZ_EXPORT_CATCH_VOID

} // extern "C"
