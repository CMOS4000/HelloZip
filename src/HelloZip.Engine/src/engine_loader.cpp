#include "internal.h"
#include "engine_routing.h"

#include <algorithm>
#include <array>
#include <bcrypt.h>
#include <cstdio>
#include <cwchar>
#include <cwctype>
#include <new>
#include <unordered_set>

namespace {

std::mutex g_liveEnginesMutex;
std::vector<HZ_Engine*> g_liveEngines;

thread_local std::wstring g_startupError;

// Holds every directory on a file's ancestor chain open without FILE_SHARE_DELETE for the
// whole verify + load window (see PinAncestorDirectories). Renaming, deleting or replacing
// any ancestor (including swapping it for a junction) requires DELETE access on that
// directory, which the missing share bit denies; so the path LoadLibraryExW resolves cannot
// be redirected after the SHA-256 check. Pinning only the immediate parent left higher
// ancestors swappable.
struct AncestorDirectoryPins
{
    std::vector<HANDLE> handles;

    ~AncestorDirectoryPins()
    {
        for (HANDLE handle : handles) {
            if (handle != INVALID_HANDLE_VALUE)
                ::CloseHandle(handle);
        }
    }
};

// Only the third-party official 7-Zip 26.06 DLL is pinned by SHA-256 here.
// The plugin slot now loads our own self-built HelloZip.Codecs.dll (verified by
// ancestor directory pinning + plugin contract check + Package-HelloZip manifests).
constexpr std::array<unsigned char, 32> kExpectedOfficialSha256 = {
    0x50, 0x0d, 0xb9, 0xeb, 0x17, 0xf3, 0xc2, 0x1b,
    0x72, 0x9b, 0xa4, 0x1d, 0xd0, 0x2e, 0xcf, 0xe1,
    0x82, 0x3d, 0xa0, 0x50, 0x28, 0xc7, 0xe4, 0xba,
    0x12, 0x90, 0x84, 0xcc, 0x74, 0xcc, 0x36, 0x4e,
};

constexpr GUID kIidICompressCodecsInfo = {
    0x23170F69, 0x40C1, 0x278A,
    {0x00, 0x00, 0x00, 0x04, 0x00, 0x60, 0x00, 0x00}};

// Minimal ICompressCodecsInfo bridge exposing a backend's codecs to its peer via SetCodecs.
struct ICompressCodecsInfoAbi : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE GetNumMethods(UInt32* numMethods) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProperty(UInt32 index, PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateDecoder(UInt32 index, const GUID* iid, void** coder) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateEncoder(UInt32 index, const GUID* iid, void** coder) = 0;
};

class BackendCodecsBridge final : public ICompressCodecsInfoAbi {
public:
    explicit BackendCodecsBridge(HZ_Backend* backend) noexcept : backend_(backend) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID r, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (hz::IsIid(r, IID_IUnknown) || hz::IsIid(r, kIidICompressCodecsInfo)) {
            *ppv = static_cast<ICompressCodecsInfoAbi*>(this);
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
    HRESULT STDMETHODCALLTYPE GetNumMethods(UInt32* numMethods) override
    {
        if (!numMethods || !backend_) return E_POINTER;
        *numMethods = backend_->methodCount;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetProperty(UInt32 index, PROPID propID, PROPVARIANT* value) override
    {
        if (!backend_ || !backend_->getMethodProperty) return E_FAIL;
        return backend_->getMethodProperty(index, propID, value);
    }
    HRESULT STDMETHODCALLTYPE CreateDecoder(UInt32 index, const GUID* iid, void** coder) override
    {
        if (!backend_ || !backend_->createDecoder) return E_NOTIMPL;
        return backend_->createDecoder(index, iid, coder);
    }
    HRESULT STDMETHODCALLTYPE CreateEncoder(UInt32 index, const GUID* iid, void** coder) override
    {
        if (!backend_ || !backend_->createEncoder) return E_NOTIMPL;
        return backend_->createEncoder(index, iid, coder);
    }

private:
    HZ_Backend* backend_;
    std::atomic<ULONG> refs_{1};
};

bool HashFileHandleSha256(HANDLE file, std::array<unsigned char, 32>* digest)
{
    if (file == INVALID_HANDLE_VALUE || !digest)
        return false;
    LARGE_INTEGER zero{};
    if (!::SetFilePointerEx(file, zero, nullptr, FILE_BEGIN))
        return false;
    BCRYPT_ALG_HANDLE algorithm = nullptr;
    BCRYPT_HASH_HANDLE hash = nullptr;
    std::vector<unsigned char> hashObject;
    std::vector<unsigned char> buffer(1u << 20);
    NTSTATUS status = BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0);
    if (status >= 0) {
        DWORD objectLength = 0;
        DWORD resultLength = 0;
        status = BCryptGetProperty(
            algorithm, BCRYPT_OBJECT_LENGTH, reinterpret_cast<PUCHAR>(&objectLength),
            sizeof(objectLength), &resultLength, 0);
        if (status >= 0) {
            hashObject.resize(objectLength);
            status = BCryptCreateHash(
                algorithm, &hash, hashObject.data(), objectLength, nullptr, 0, 0);
        }
    }
    if (status >= 0) {
        for (;;) {
            DWORD read = 0;
            if (!::ReadFile(file, buffer.data(), static_cast<DWORD>(buffer.size()), &read, nullptr)) {
                status = -1;
                break;
            }
            if (read == 0)
                break;
            status = BCryptHashData(hash, buffer.data(), read, 0);
            if (status < 0)
                break;
        }
    }
    if (status >= 0) {
        status = BCryptFinishHash(hash, digest->data(), static_cast<ULONG>(digest->size()), 0);
    }
    if (hash)
        BCryptDestroyHash(hash);
    if (algorithm)
        BCryptCloseAlgorithmProvider(algorithm, 0);
    return status >= 0;
}

void FormatToBuffer(wchar_t* buffer, size_t capacity, const wchar_t* format, va_list args)
{
    if (!buffer || capacity == 0)
        return;
    buffer[0] = L'\0';
    _vsnwprintf_s(buffer, capacity, _TRUNCATE, format, args);
}

void CopyToFixed(wchar_t* dest, size_t destChars, const std::wstring& source)
{
    if (!dest || destChars == 0)
        return;
    const size_t length = (source.size() < destChars - 1) ? source.size() : destChars - 1;
    if (length)
        std::wmemcpy(dest, source.data(), length);
    dest[length] = L'\0';
}

bool ReadTextProp(HZ_Backend* backend, uint32_t index, PROPID propId, std::wstring* out)
{
    hz::PropGuard prop;
    const HRESULT hr = ReadHandlerProperty(backend, index, propId, &prop.value);
    if (FAILED(hr))
        return false;
    if (!PropVariantToString(prop.value, out)) {
        out->clear();
        return prop.value.vt == VT_EMPTY;
    }
    return true;
}

bool ReadBoolProp(
    HZ_Backend* backend, uint32_t index, PROPID propId, bool* out, bool* present = nullptr)
{
    hz::PropGuard prop;
    const HRESULT hr = ReadHandlerProperty(backend, index, propId, &prop.value);
    if (FAILED(hr))
        return false;
    if (prop.value.vt == VT_BOOL) {
        *out = prop.value.boolVal != VARIANT_FALSE;
        if (present) *present = true;
        return true;
    }
    if (prop.value.vt == VT_UI4) {
        *out = prop.value.ulVal != 0;
        if (present) *present = true;
        return true;
    }
    if (prop.value.vt == VT_EMPTY) {
        *out = false;
        if (present) *present = false;
        return true;
    }
    return false;
}

HRESULT LoadBackendModule(
    HZ_Backend* backend, const wchar_t* sevenZipDllPath, const wchar_t* label, bool isOfficial)
{
    if (!backend || !sevenZipDllPath || !sevenZipDllPath[0]) {
        SetStartupError(L"%s: a DLL path is required", label);
        return E_INVALIDARG;
    }

    const std::wstring absolute = GetFullPathString(sevenZipDllPath);
    if (absolute.empty()) {
        const DWORD error = GetLastError();
        SetStartupError(
            L"Could not resolve %s path '%s': %s", label, sevenZipDllPath,
            FormatLastWin32Error(error).c_str());
        return HRESULT_FROM_WIN32(error ? error : ERROR_INVALID_PARAMETER);
    }

    const std::wstring extended = ToExtendedPath(absolute);
    const DWORD attributes = GetFileAttributesW(extended.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & FILE_ATTRIBUTE_DIRECTORY)) {
        const DWORD error = attributes == INVALID_FILE_ATTRIBUTES ? GetLastError() : ERROR_FILE_NOT_FOUND;
        SetStartupError(
            L"%s was not found at '%s': %s", label, absolute.c_str(),
            FormatLastWin32Error(error).c_str());
        return HRESULT_FROM_WIN32(error);
    }

    // Pin every ancestor directory without FILE_SHARE_DELETE for the whole verify + load
    // window: a local attacker cannot rename an ancestor (or swap it for a junction) between
    // the SHA-256 check and LoadLibraryExW resolving the path again.
    AncestorDirectoryPins ancestorPins;
    {
        std::wstring failedPath;
        DWORD pinError = 0;
        const HRESULT pinHr = PinAncestorDirectories(
            absolute, /*rejectReparsePoints=*/false, &ancestorPins.handles, &failedPath, &pinError);
        if (FAILED(pinHr)) {
            SetStartupError(
                L"Could not pin the directory of %s '%s': %s",
                label, failedPath.c_str(), FormatLastWin32Error(pinError).c_str());
            return pinHr;
        }
        if (ancestorPins.handles.empty()) {
            // The loader must hold at least the root pin before hashing/loading; a
            // success result with zero pins would silently disable the TOCTOU guard.
            SetStartupError(
                L"Could not pin the directory of %s '%s': %s",
                label, absolute.c_str(), FormatLastWin32Error(ERROR_INVALID_NAME).c_str());
            return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
        }
    }

    // Open the DLL without FILE_SHARE_WRITE or FILE_SHARE_DELETE and verify its
    // pinned SHA-256 over that exact handle BEFORE calling LoadLibraryExW so an
    // unverified or tampered binary can never map or execute DllMain.
    HANDLE pinnedHandle = ::CreateFileW(
        extended.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
        OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (pinnedHandle == INVALID_HANDLE_VALUE) {
        const DWORD error = GetLastError();
        SetStartupError(
            L"Could not open %s '%s' for verification: %s", label, absolute.c_str(),
            FormatLastWin32Error(error).c_str());
        return HRESULT_FROM_WIN32(error);
    }
    std::array<unsigned char, 32> actualHash{};
    if (isOfficial) {
        const bool hashed = HashFileHandleSha256(pinnedHandle, &actualHash);
        if (!hashed) {
            ::CloseHandle(pinnedHandle);
            SetStartupError(
                L"Could not compute the SHA-256 of %s '%s'; refusing to start with an unverified engine",
                label, absolute.c_str());
            return HRESULT_FROM_WIN32(ERROR_BAD_EXE_FORMAT);
        }
        if (actualHash != kExpectedOfficialSha256) {
            ::CloseHandle(pinnedHandle);
            SetStartupError(
                L"The official backend '%s' does not match the pinned 7-Zip 26.06 SHA-256 "
                L"(a renamed or different binary is rejected so all container formats stay on official 26.06). "
                L"Refusing to start.",
                absolute.c_str());
            return HRESULT_FROM_WIN32(ERROR_BAD_EXE_FORMAT);
        }
    }

    const wchar_t* loadPath = absolute.size() >= MAX_PATH ? extended.c_str() : absolute.c_str();
    HMODULE module = ::LoadLibraryExW(
        loadPath, nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    ::CloseHandle(pinnedHandle);
    if (!module) {
        const DWORD error = GetLastError();
        SetStartupError(
            L"LoadLibraryExW failed for %s '%s': %s", label, absolute.c_str(),
            FormatLastWin32Error(error).c_str());
        return HRESULT_FROM_WIN32(error);
    }

    auto cleanupFailure = [&](HRESULT hr) -> HRESULT {
        backend->module = nullptr;
        backend->modulePath.clear();
        backend->createObject = nullptr;
        backend->getNumberOfFormats = nullptr;
        backend->getHandlerProperty2 = nullptr;
        backend->getNumberOfMethods = nullptr;
        backend->getMethodProperty = nullptr;
        backend->getIsArc = nullptr;
        backend->formatCount = 0;
        backend->methodCount = 0;
        ::FreeLibrary(module);
        return hr;
    };

    backend->modulePath = absolute;
    backend->isOfficial = isOfficial;
    backend->createObject = reinterpret_cast<HZ_Backend::Func_CreateObject>(
        reinterpret_cast<void*>(::GetProcAddress(module, "CreateObject")));
    backend->getNumberOfFormats = reinterpret_cast<HZ_Backend::Func_GetNumberOfFormats>(
        reinterpret_cast<void*>(::GetProcAddress(module, "GetNumberOfFormats")));
    backend->getHandlerProperty2 = reinterpret_cast<HZ_Backend::Func_GetHandlerProperty2>(
        reinterpret_cast<void*>(::GetProcAddress(module, "GetHandlerProperty2")));
    backend->getNumberOfMethods = reinterpret_cast<HZ_Backend::Func_GetNumberOfMethods>(
        reinterpret_cast<void*>(::GetProcAddress(module, "GetNumberOfMethods")));
    backend->getMethodProperty = reinterpret_cast<HZ_Backend::Func_GetMethodProperty>(
        reinterpret_cast<void*>(::GetProcAddress(module, "GetMethodProperty")));
    backend->createDecoder = reinterpret_cast<HZ_Backend::Func_CreateDecoder>(
        reinterpret_cast<void*>(::GetProcAddress(module, "CreateDecoder")));
    backend->createEncoder = reinterpret_cast<HZ_Backend::Func_CreateEncoder>(
        reinterpret_cast<void*>(::GetProcAddress(module, "CreateEncoder")));
    backend->setCodecs = reinterpret_cast<HZ_Backend::Func_SetCodecs>(
        reinterpret_cast<void*>(::GetProcAddress(module, "SetCodecs")));
    backend->setHostCodecs = reinterpret_cast<HZ_Backend::Func_SetHostCodecs>(
        reinterpret_cast<void*>(::GetProcAddress(module, "HZ_Codecs_SetHostCodecs")));
    backend->getIsArc = reinterpret_cast<HZ_Backend::Func_GetIsArc>(
        reinterpret_cast<void*>(::GetProcAddress(module, "GetIsArc")));

    if (!backend->createObject || !backend->getNumberOfFormats ||
        !backend->getHandlerProperty2 || !backend->getNumberOfMethods ||
        !backend->getMethodProperty || !backend->createDecoder || !backend->createEncoder) {
        SetStartupError(
            L"%s '%s' does not export the required 7-Zip COM entry points "
            L"(CreateObject/GetNumberOfFormats/GetHandlerProperty2/GetNumberOfMethods/GetMethodProperty/CreateDecoder/CreateEncoder)",
            label, absolute.c_str());
        return cleanupFailure(HRESULT_FROM_WIN32(ERROR_PROC_NOT_FOUND));
    }
    if (isOfficial && !backend->setCodecs) {
        SetStartupError(
            L"%s '%s' does not export SetCodecs required for external codec injection",
            label, absolute.c_str());
        return cleanupFailure(HRESULT_FROM_WIN32(ERROR_PROC_NOT_FOUND));
    }
    if (!isOfficial && !backend->setHostCodecs) {
        SetStartupError(
            L"%s '%s' is not a valid HelloZip.Codecs plugin (missing HZ_Codecs_SetHostCodecs; legacy ZS 7z.dll is no longer accepted)",
            label, absolute.c_str());
        return cleanupFailure(HRESULT_FROM_WIN32(ERROR_BAD_EXE_FORMAT));
    }

    uint32_t formatCount = 0;
    HRESULT hr = backend->getNumberOfFormats(&formatCount);
    if (FAILED(hr) || formatCount == 0 || (!isOfficial && formatCount > 16)) {
        SetStartupError(
            L"%s '%s' returned an invalid format list (hr=0x%08X, count=%u)",
            label, absolute.c_str(), static_cast<unsigned int>(hr), formatCount);
        return cleanupFailure(FAILED(hr) ? hr : E_FAIL);
    }
    uint32_t methodCount = 0;
    hr = backend->getNumberOfMethods(&methodCount);
    if (FAILED(hr) || methodCount == 0) {
        SetStartupError(
            L"%s '%s' returned an invalid method list (hr=0x%08X, count=%u)",
            label, absolute.c_str(), static_cast<unsigned int>(hr), methodCount);
        return cleanupFailure(FAILED(hr) ? hr : E_FAIL);
    }
    backend->formatCount = formatCount;
    backend->methodCount = methodCount;
    backend->module = module;
    return S_OK;
}

std::wstring LowerName(std::wstring value)
{
    for (auto& ch : value)
        ch = static_cast<wchar_t>(std::towlower(ch));
    return value;
}

bool BuildCapabilityMaps(HZ_Engine* engine)
{
    engine->formats.clear();
    engine->methods.clear();

    std::unordered_set<std::wstring> seenFormats;
    std::unordered_set<std::wstring> seenMethods;

    // Single-kernel capability maps: official 7-Zip 26.06+ owns all 60 container
    // formats (except writable zstd metadata comes from HelloZip.Codecs.dll), plus
    // the 5 plugin-only single-stream formats (brotli/lz4/lz5/lizard/lzip).
    for (uint32_t i = 0; i < engine->official.formatCount; ++i) {
        std::wstring name;
        if (!ReadTextProp(&engine->official, i, 0 /* kName */, &name))
            return false;
        uint32_t pluginIndex = 0;
        if (SUCCEEDED(FindBackendFormatIndex(&engine->zs, name, &pluginIndex))) {
            bool pluginCanUpdate = false;
            bool officialCanUpdate = false;
            ReadBoolProp(&engine->zs, pluginIndex, 4 /* kUpdate */, &pluginCanUpdate);
            ReadBoolProp(&engine->official, i, 4 /* kUpdate */, &officialCanUpdate);
            HZ_Backend* owner = (pluginCanUpdate && !officialCanUpdate) ? &engine->zs : &engine->official;
            engine->formats.push_back(HZ_BackendIndex{owner, owner == &engine->zs ? pluginIndex : i});
        } else {
            engine->formats.push_back(HZ_BackendIndex{&engine->official, i});
        }
        seenFormats.insert(LowerName(name));
    }
    for (uint32_t i = 0; i < engine->zs.formatCount; ++i) {
        std::wstring name;
        if (!ReadTextProp(&engine->zs, i, 0 /* kName */, &name))
            return false;
        if (seenFormats.insert(LowerName(name)).second)
            engine->formats.push_back(HZ_BackendIndex{&engine->zs, i});
    }

    for (uint32_t i = 0; i < engine->official.methodCount; ++i) {
        std::wstring name;
        if (!ReadTextProp(&engine->official, i, 1 /* kName */, &name))
            return false;
        engine->methods.push_back(HZ_BackendIndex{&engine->official, i});
        seenMethods.insert(LowerName(name));
    }
    for (uint32_t i = 0; i < engine->zs.methodCount; ++i) {
        hz::PropGuard desc;
        if (SUCCEEDED(engine->zs.getMethodProperty(i, 6 /* kDescription */, &desc.value))) {
            std::wstring descText;
            if (PropVariantToString(desc.value, &descText) && descText == L"zip-zstd-alias")
                continue; // Internal compatibility alias for official ZIP method-93 decoding.
        }
        std::wstring name;
        if (!ReadTextProp(&engine->zs, i, 1 /* kName */, &name))
            return false;
        if (seenMethods.insert(LowerName(name)).second)
            engine->methods.push_back(HZ_BackendIndex{&engine->zs, i});
    }
    return true;
}

} // namespace

HRESULT GuidFromPropVariant(const PROPVARIANT& value, GUID* outGuid)
{
    if (value.vt != VT_BSTR || !value.bstrVal || !outGuid)
        return E_INVALIDARG;

    const UINT charCount = SysStringLen(value.bstrVal);
    const size_t byteCount = static_cast<size_t>(charCount) * sizeof(wchar_t);
    if (byteCount == sizeof(GUID)) {
        std::memcpy(outGuid, value.bstrVal, sizeof(GUID));
        return S_OK;
    }

    const std::wstring raw(value.bstrVal, charCount);
    if (!raw.empty() && raw[0] == L'{')
        return CLSIDFromString(raw.c_str(), outGuid);
    const std::wstring braced = L"{" + raw + L"}";
    return CLSIDFromString(braced.c_str(), outGuid);
}

void EngineAddRef(HZ_Engine* engine) noexcept
{
    if (engine)
        engine->refs.fetch_add(1, std::memory_order_relaxed);
}

void EngineRelease(HZ_Engine* engine) noexcept
{
    if (!engine)
        return;
    if (engine->refs.fetch_sub(1, std::memory_order_acq_rel) == 1) {
        // Keep cross-module codec bridges bound as long as ANY HZ_Engine remains live
        // in this process (7z-official.dll and HelloZip.Codecs.dll store them globally).
        {
            std::lock_guard<std::mutex> lock(g_liveEnginesMutex);
            auto it = std::find(g_liveEngines.begin(), g_liveEngines.end(), engine);
            if (it != g_liveEngines.end())
                g_liveEngines.erase(it);
            if (!g_liveEngines.empty()) {
                HZ_Engine* survivor = g_liveEngines.back();
                if (engine->official.setCodecs)
                    engine->official.setCodecs(survivor->codecsBridge);
                if (engine->zs.setHostCodecs)
                    engine->zs.setHostCodecs(survivor->hostBridge);
            } else {
                if (engine->official.setCodecs)
                    engine->official.setCodecs(nullptr);
                if (engine->zs.setHostCodecs)
                    engine->zs.setHostCodecs(nullptr);
            }
        }
        if (engine->codecsBridge) {
            engine->codecsBridge->Release();
            engine->codecsBridge = nullptr;
        }
        if (engine->hostBridge) {
            engine->hostBridge->Release();
            engine->hostBridge = nullptr;
        }
        // Unload the plugin first so it can never call back into an unloaded official DLL.
        if (engine->zs.module)
            ::FreeLibrary(engine->zs.module);
        if (engine->official.module)
            ::FreeLibrary(engine->official.module);
        delete engine;
    }
}

std::wstring FormatHResult(HRESULT hr)
{
    wchar_t buffer[48];
    swprintf_s(buffer, L"HRESULT 0x%08X", static_cast<unsigned int>(hr));
    return buffer;
}

std::wstring FormatLastWin32Error(DWORD error)
{
    wchar_t* text = nullptr;
    const DWORD flags = FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM |
                        FORMAT_MESSAGE_IGNORE_INSERTS;
    const DWORD length = FormatMessageW(
        flags, nullptr, error, MAKELANGID(LANG_NEUTRAL, SUBLANG_DEFAULT),
        reinterpret_cast<wchar_t*>(&text), 0, nullptr);
    std::wstring result;
    if (length && text)
        result.assign(text, length);
    if (text)
        LocalFree(text);
    while (!result.empty() && (result.back() == L'\r' || result.back() == L'\n' ||
                               result.back() == L' ' || result.back() == L'.'))
        result.pop_back();
    wchar_t code[32];
    swprintf_s(code, L"Win32 error %lu", static_cast<unsigned long>(error));
    result = result.empty() ? code : (result + L" (" + code + L")");
    return result;
}

void SetStartupError(const wchar_t* format, ...)
{
    wchar_t buffer[2048];
    va_list args;
    va_start(args, format);
    FormatToBuffer(buffer, _countof(buffer), format, args);
    va_end(args);
    g_startupError = buffer;
}

void SetEngineError(HZ_Engine* engine, const wchar_t* format, ...)
{
    wchar_t buffer[2048];
    va_list args;
    va_start(args, format);
    FormatToBuffer(buffer, _countof(buffer), format, args);
    va_end(args);
    if (!engine) {
        g_startupError = buffer;
        return;
    }
    std::lock_guard<std::mutex> lock(engine->errorMutex);
    engine->lastError = buffer;
}

HRESULT FailEngine(HZ_Engine* engine, HRESULT hr, const wchar_t* format, ...)
{
    if (hr >= 0)
        hr = E_FAIL; // A failure helper must never report S_OK/S_FALSE to the caller.
    wchar_t buffer[1800];
    va_list args;
    va_start(args, format);
    FormatToBuffer(buffer, _countof(buffer), format, args);
    va_end(args);
    const std::wstring code = FormatHResult(hr);
    SetEngineError(engine, L"%s [%s]", buffer, code.c_str());
    return hr;
}

HRESULT ReadHandlerProperty(
    HZ_Backend* backend, uint32_t formatIndex, PROPID propId, PROPVARIANT* value)
{
    if (!backend || !backend->getHandlerProperty2 || !value)
        return E_INVALIDARG;
    hz::InitProp(value);
    return backend->getHandlerProperty2(formatIndex, propId, value);
}

HRESULT PropVariantToText(const PROPVARIANT& value, HZ_PropText* out)
{
    if (!out)
        return E_INVALIDARG;
    *out = HZ_PropText{};
    switch (value.vt) {
    case VT_EMPTY:
    case VT_NULL:
        return S_OK;
    case VT_BSTR:
        if (value.bstrVal)
            out->text.assign(value.bstrVal, SysStringLen(value.bstrVal));
        return S_OK;
    case VT_LPWSTR:
        if (value.pwszVal)
            out->text = value.pwszVal;
        return S_OK;
    case VT_BOOL:
        out->isBool = true;
        out->boolValue = value.boolVal != VARIANT_FALSE;
        return S_OK;
    case VT_UI4:
        out->isUInt = true;
        out->uintValue = value.ulVal;
        return S_OK;
    case VT_UI8:
        out->isUInt = true;
        out->uintValue = value.uhVal.QuadPart;
        return S_OK;
    case VT_I4:
        if (value.lVal >= 0) {
            out->isUInt = true;
            out->uintValue = static_cast<uint32_t>(value.lVal);
        }
        return S_OK;
    default:
        return E_NOTIMPL;
    }
}

bool PropVariantToString(const PROPVARIANT& value, std::wstring* out)
{
    if (!out)
        return false;
    if (value.vt == VT_BSTR) {
        if (value.bstrVal)
            out->assign(value.bstrVal, SysStringLen(value.bstrVal));
        else
            out->clear();
        return true;
    }
    if (value.vt == VT_LPWSTR) {
        out->assign(value.pwszVal ? value.pwszVal : L"");
        return true;
    }
    return false;
}

bool PropVariantToUInt64(const PROPVARIANT& value, uint64_t* out) noexcept
{
    if (!out)
        return false;
    switch (value.vt) {
    case VT_UI8:
        *out = value.uhVal.QuadPart;
        return true;
    case VT_UI4:
        *out = value.ulVal;
        return true;
    case VT_I8:
        if (value.hVal.QuadPart >= 0) {
            *out = static_cast<uint64_t>(value.hVal.QuadPart);
            return true;
        }
        return false;
    case VT_I4:
        if (value.lVal >= 0) {
            *out = static_cast<uint32_t>(value.lVal);
            return true;
        }
        return false;
    default:
        return false;
    }
}

bool PropVariantToInt64(const PROPVARIANT& value, int64_t* out) noexcept
{
    if (!out)
        return false;
    switch (value.vt) {
    case VT_I8:
        *out = value.hVal.QuadPart;
        return true;
    case VT_UI8:
        if (value.uhVal.QuadPart <= static_cast<uint64_t>(INT64_MAX)) {
            *out = static_cast<int64_t>(value.uhVal.QuadPart);
            return true;
        }
        return false;
    case VT_I4:
        *out = value.lVal;
        return true;
    case VT_UI4:
        *out = value.ulVal;
        return true;
    default:
        return false;
    }
}

HRESULT CreateComObject(
    HZ_Backend* backend, const GUID& clsid, const GUID& iid, void** outObject)
{
    if (!backend || !backend->createObject || !outObject)
        return E_INVALIDARG;
    *outObject = nullptr;
    return backend->createObject(&clsid, &iid, outObject);
}

HRESULT FindBackendFormatIndex(
    HZ_Backend* backend, const std::wstring& formatName, uint32_t* outIndex)
{
    if (!backend || !outIndex || formatName.empty())
        return E_INVALIDARG;
    *outIndex = 0;
    for (uint32_t i = 0; i < backend->formatCount; ++i) {
        std::wstring name;
        if (!ReadTextProp(backend, i, 0 /* kName */, &name))
            continue;
        if (_wcsicmp(name.c_str(), formatName.c_str()) != 0)
            continue;
        *outIndex = i;
        return S_OK;
    }
    return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
}

HRESULT FindFormatClassId(
    HZ_Engine* engine, HZ_Backend* backend, const std::wstring& formatName, GUID* outClsid)
{
    if (!backend || !outClsid || formatName.empty())
        return E_INVALIDARG;

    uint32_t formatIndex = 0;
    HRESULT hr = FindBackendFormatIndex(backend, formatName, &formatIndex);
    if (FAILED(hr)) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_NOT_FOUND), L"Archive format '%s' is not available",
            formatName.c_str());
    }

    hz::PropGuard prop;
    hr = ReadHandlerProperty(backend, formatIndex, 1 /* kClassID */, &prop.value);
    if (FAILED(hr))
        return FailEngine(engine, hr, L"Could not read class id of format '%s'", formatName.c_str());
    const HRESULT guidHr = GuidFromPropVariant(prop.value, outClsid);
    if (FAILED(guidHr))
        return FailEngine(engine, guidHr, L"Format '%s' returned an invalid class id", formatName.c_str());
    return S_OK;
}

extern "C" {

uint32_t HZ_GetAbiVersion(void)
{
    return HZ_ABI_VERSION;
}

int32_t HZ_CreateEngine(
    const wchar_t* sevenZipDllPath, const wchar_t* officialSevenZipDllPath,
    HZ_Engine** outEngine)
{
    if (outEngine)
        *outEngine = nullptr;
    g_startupError.clear();

    if (!sevenZipDllPath || !sevenZipDllPath[0] || !officialSevenZipDllPath ||
        !officialSevenZipDllPath[0] || !outEngine) {
        SetStartupError(
            L"HZ_CreateEngine: both 7z.dll paths (7-Zip ZS and official) and outEngine are required");
        return E_INVALIDARG;
    }

    const std::wstring zsAbsolute = GetFullPathString(sevenZipDllPath);
    const std::wstring officialAbsolute = GetFullPathString(officialSevenZipDllPath);
    if (zsAbsolute.empty() || officialAbsolute.empty()) {
        const DWORD error = GetLastError();
        SetStartupError(
            L"Could not resolve a 7z.dll path: %s", FormatLastWin32Error(error).c_str());
        return HRESULT_FROM_WIN32(error ? error : ERROR_INVALID_PARAMETER);
    }
    if (_wcsicmp(zsAbsolute.c_str(), officialAbsolute.c_str()) == 0) {
        SetStartupError(L"The 7-Zip ZS and official 7z.dll paths must refer to two different files");
        return E_INVALIDARG;
    }

    HZ_Engine* engine = nullptr;
    try {
        engine = new (std::nothrow) HZ_Engine();
        if (!engine) {
            SetStartupError(L"Out of memory while creating HelloZip engine");
            return E_OUTOFMEMORY;
        }

        HRESULT hr = LoadBackendModule(
            &engine->zs, sevenZipDllPath, L"HelloZip.Codecs plugin", false);
        if (FAILED(hr)) {
            EngineRelease(engine);
            return hr;
        }
        hr = LoadBackendModule(
            &engine->official, officialSevenZipDllPath, L"official 7-Zip 7z.dll", true);
        if (FAILED(hr)) {
            EngineRelease(engine);
            return hr;
        }

        // Wire external codecs into official 7-Zip 26.06+ (for 7z+ZSTD/Brotli/LZ4/LZ5/Lizard
        // and ZIP method-93 ZSTD decode) and official LZMA decoder into HelloZip.Codecs (lzip).
        engine->codecsBridge = new (std::nothrow) BackendCodecsBridge(&engine->zs);
        engine->hostBridge = new (std::nothrow) BackendCodecsBridge(&engine->official);
        if (!engine->codecsBridge || !engine->hostBridge) {
            SetStartupError(L"Out of memory while wiring codec bridges");
            EngineRelease(engine);
            return E_OUTOFMEMORY;
        }
        {
            std::lock_guard<std::mutex> lock(g_liveEnginesMutex);
            hr = engine->official.setCodecs(engine->codecsBridge);
            if (SUCCEEDED(hr))
                hr = engine->zs.setHostCodecs(engine->hostBridge);
            if (SUCCEEDED(hr))
                g_liveEngines.push_back(engine);
        }
        if (FAILED(hr)) {
            SetStartupError(L"Failed wiring HelloZip.Codecs bridges (hr=0x%08X)", static_cast<unsigned int>(hr));
            EngineRelease(engine);
            return hr;
        }

        if (!BuildCapabilityMaps(engine)) {
            SetStartupError(L"Could not enumerate the capabilities of the official 7-Zip kernel and HelloZip.Codecs plugin");
            EngineRelease(engine);
            return E_FAIL;
        }

        *outEngine = engine;
        return S_OK;
    } catch (const std::bad_alloc&) {
        if (engine)
            EngineRelease(engine);
        SetStartupError(L"Out of memory while creating HelloZip engine");
        return E_OUTOFMEMORY;
    } catch (...) {
        if (engine)
            EngineRelease(engine);
        SetStartupError(L"Unexpected native error while creating HelloZip engine");
        return E_FAIL;
    }
}

void HZ_DestroyEngine(HZ_Engine* engine)
HZ_EXPORT_TRY
{
    EngineRelease(engine);
}
HZ_EXPORT_CATCH_VOID

int32_t HZ_GetFormatCount(HZ_Engine* engine, uint32_t* outCount)
HZ_EXPORT_TRY
{
    if (!engine || !outCount)
        return E_INVALIDARG;
    *outCount = static_cast<uint32_t>(engine->formats.size());
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_GetFormatInfo(HZ_Engine* engine, uint32_t index, HZ_FormatInfo* outInfo)
HZ_EXPORT_TRY
{
    if (!engine || !outInfo)
        return E_INVALIDARG;
    std::memset(outInfo, 0, sizeof(*outInfo));
    outInfo->index = index;

    if (index >= engine->formats.size())
        return FailEngine(
            engine, E_BOUNDS, L"Format index %u is out of range (count=%zu)",
            index, engine->formats.size());

    const HZ_BackendIndex slot = engine->formats[index];
    HZ_Backend* backend = slot.backend;
    const uint32_t backendIndex = slot.backendIndex;
    std::wstring name;
    std::wstring extension;
    if (!ReadTextProp(backend, backendIndex, 0 /* kName */, &name))
        return FailEngine(engine, E_FAIL, L"Could not read name of format %u", index);
    if (!ReadTextProp(backend, backendIndex, 2 /* kExtension */, &extension))
        return FailEngine(engine, E_FAIL, L"Could not read extension of format %u", index);
    CopyToFixed(outInfo->name, _countof(outInfo->name), name);
    CopyToFixed(outInfo->extension, _countof(outInfo->extension), extension);

    bool canUpdate = false;
    bool present = false;
    if (!ReadBoolProp(backend, backendIndex, 4 /* kUpdate */, &canUpdate, &present))
        return FailEngine(engine, E_FAIL, L"Could not read update flag of format %u", index);
    outInfo->canUpdate = canUpdate ? 1 : 0;

    hz::PropGuard flags;
    const HRESULT flagsHr = ReadHandlerProperty(backend, backendIndex, 11 /* kFlags */, &flags.value);
    if (FAILED(flagsHr))
        return FailEngine(engine, flagsHr, L"Could not read flags of format %u", index);
    uint64_t numeric = 0;
    if (PropVariantToUInt64(flags.value, &numeric))
        outInfo->flags = static_cast<uint32_t>(numeric);
    if (hz::routing::IsAutoOpenAllowedHandler(name))
        outInfo->flags |= HZ_FORMAT_FLAG_AUTO_OPEN;
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_GetMethodCount(HZ_Engine* engine, uint32_t* outCount)
HZ_EXPORT_TRY
{
    if (!engine || !outCount)
        return E_INVALIDARG;
    *outCount = static_cast<uint32_t>(engine->methods.size());
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

int32_t HZ_GetMethodInfo(HZ_Engine* engine, uint32_t index, HZ_MethodInfo* outInfo)
HZ_EXPORT_TRY
{
    if (!engine || !outInfo)
        return E_INVALIDARG;
    std::memset(outInfo, 0, sizeof(*outInfo));
    outInfo->index = index;

    if (index >= engine->methods.size())
        return FailEngine(
            engine, E_BOUNDS, L"Method index %u is out of range (count=%zu)",
            index, engine->methods.size());

    const HZ_BackendIndex slot = engine->methods[index];
    HZ_Backend* backend = slot.backend;
    const uint32_t backendIndex = slot.backendIndex;

    hz::PropGuard name;
    HRESULT hr = backend->getMethodProperty(backendIndex, 1 /* kName */, &name.value);
    if (FAILED(hr))
        return FailEngine(engine, hr, L"Could not read name of method %u", index);
    std::wstring nameText;
    if (!PropVariantToString(name.value, &nameText))
        return FailEngine(engine, E_FAIL, L"Method %u has an invalid name property", index);
    CopyToFixed(outInfo->name, _countof(outInfo->name), nameText);

    hz::PropGuard encoder;
    hr = backend->getMethodProperty(backendIndex, 8 /* kEncoderIsAssigned */, &encoder.value);
    if (FAILED(hr)) {
        // Never report a failed kEncoderIsAssigned query as "no encoder" with S_OK.
        return FailEngine(
            engine, hr, L"Could not read encoder assignment of method %u", index);
    }
    if (encoder.value.vt == VT_BOOL) {
        outInfo->hasEncoder = encoder.value.boolVal != VARIANT_FALSE ? 1 : 0;
    } else if (encoder.value.vt == VT_UI4) {
        outInfo->hasEncoder = encoder.value.ulVal != 0 ? 1 : 0;
    } else if (encoder.value.vt != VT_EMPTY && encoder.value.vt != VT_NULL) {
        return FailEngine(
            engine, E_FAIL, L"Method %u returned an invalid encoder-assignment property", index);
    }
    return S_OK;
}
HZ_EXPORT_CATCH_INT32

uint32_t HZ_GetLastErrorMessage(HZ_Engine* engine, wchar_t* buf, uint32_t maxChars)
HZ_EXPORT_TRY
{
    std::wstring message;
    if (engine) {
        std::lock_guard<std::mutex> lock(engine->errorMutex);
        message = engine->lastError;
    } else {
        message = g_startupError;
    }
    if (buf && maxChars > 0) {
        const size_t copied = (message.size() < maxChars - 1) ? message.size() : maxChars - 1;
        if (copied)
            std::wmemcpy(buf, message.data(), copied);
        buf[copied] = L'\0';
    }
    return static_cast<uint32_t>(message.size());
}
HZ_EXPORT_CATCH_UINT32

uint32_t HZ_GetStartupError(wchar_t* buf, uint32_t maxChars)
HZ_EXPORT_TRY
{
    if (buf && maxChars > 0) {
        const size_t copied = (g_startupError.size() < maxChars - 1) ? g_startupError.size() : maxChars - 1;
        if (copied)
            std::wmemcpy(buf, g_startupError.data(), copied);
        buf[copied] = L'\0';
    }
    return static_cast<uint32_t>(g_startupError.size());
}
HZ_EXPORT_CATCH_UINT32

} // extern "C"
