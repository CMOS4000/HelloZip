#pragma once

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif

#include <windows.h>
#include <objbase.h>
#include <oleauto.h>
#include <propidl.h>

#include <atomic>
#include <cstdarg>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

#include "../include/hello_zip_engine.h"

// 7-Zip's public interface headers spell the fixed-width integer types this way.
// These aliases keep our hand-written ABI declarations readable without pulling
// in any 7-Zip implementation headers.
using Int32 = int32_t;
using UInt32 = uint32_t;
using Int64 = int64_t;
using UInt64 = uint64_t;

/*
 * The declarations below are an independently written, minimal subset of the
 * public 7-Zip client ABI (IUnknown-derived interfaces and their vtable order).
 * They declare only the minimal client contract and include no engine
 * implementation headers. The DLL remains dynamically loaded and replaceable.
 */
namespace hz {

namespace iid {

constexpr GUID MakeIid(unsigned char group, unsigned char sub) noexcept
{
    return GUID{
        0x23170F69, 0x40C1, 0x278A,
        {0x00, 0x00, 0x00, group, 0x00, sub, 0x00, 0x00}};
}

inline constexpr GUID IProgress = MakeIid(0x00, 0x05);
inline constexpr GUID ICryptoGetTextPassword = MakeIid(0x05, 0x10);
inline constexpr GUID ICryptoGetTextPassword2 = MakeIid(0x05, 0x11);
inline constexpr GUID ISequentialInStream = MakeIid(0x03, 0x01);
inline constexpr GUID ISequentialOutStream = MakeIid(0x03, 0x02);
inline constexpr GUID IInStream = MakeIid(0x03, 0x03);
inline constexpr GUID IOutStream = MakeIid(0x03, 0x04);
inline constexpr GUID ISetProperties = MakeIid(0x06, 0x03);
inline constexpr GUID IArchiveOpenCallback = MakeIid(0x06, 0x10);
inline constexpr GUID IArchiveExtractCallback = MakeIid(0x06, 0x20);
inline constexpr GUID IArchiveOpenVolumeCallback = MakeIid(0x06, 0x30);
inline constexpr GUID IInArchive = MakeIid(0x06, 0x60);
inline constexpr GUID IArchiveUpdateCallback = MakeIid(0x06, 0x80);
inline constexpr GUID IArchiveUpdateCallback2 = MakeIid(0x06, 0x82);
inline constexpr GUID IOutArchive = MakeIid(0x06, 0xA0);

} // namespace iid

struct IProgress : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE SetTotal(UInt64 total) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64* completeValue) = 0;
};

struct ICryptoGetTextPassword : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE CryptoGetTextPassword(BSTR* password) = 0;
};

struct ICryptoGetTextPassword2 : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE CryptoGetTextPassword2(
        Int32* passwordIsDefined, BSTR* password) = 0;
};

struct ISequentialInStream : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE Read(
        void* data, UInt32 size, UInt32* processedSize) = 0;
};

struct IInStream : public ISequentialInStream
{
    virtual HRESULT STDMETHODCALLTYPE Seek(
        Int64 offset, UInt32 seekOrigin, UInt64* newPosition) = 0;
};

struct ISequentialOutStream : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE Write(
        const void* data, UInt32 size, UInt32* processedSize) = 0;
};

struct IOutStream : public ISequentialOutStream
{
    virtual HRESULT STDMETHODCALLTYPE Seek(
        Int64 offset, UInt32 seekOrigin, UInt64* newPosition) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetSize(UInt64 newSize) = 0;
};

struct IArchiveOpenCallback : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE SetTotal(
        const UInt64* files, const UInt64* bytes) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetCompleted(
        const UInt64* files, const UInt64* bytes) = 0;
};

struct IArchiveOpenVolumeCallback : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE GetProperty(
        PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetStream(
        const wchar_t* name, IInStream** inStream) = 0;
};

struct IArchiveExtractCallback : public IProgress
{
    virtual HRESULT STDMETHODCALLTYPE GetStream(
        UInt32 index, ISequentialOutStream** outStream, Int32 askExtractMode) = 0;
    virtual HRESULT STDMETHODCALLTYPE PrepareOperation(Int32 askExtractMode) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetOperationResult(Int32 opRes) = 0;
};

struct IArchiveUpdateCallback : public IProgress
{
    virtual HRESULT STDMETHODCALLTYPE GetUpdateItemInfo(
        UInt32 index, Int32* newData, Int32* newProps, UInt32* indexInArchive) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProperty(
        UInt32 index, PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetStream(
        UInt32 index, ISequentialInStream** inStream) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetOperationResult(Int32 operationResult) = 0;
};

struct IArchiveUpdateCallback2 : public IArchiveUpdateCallback
{
    virtual HRESULT STDMETHODCALLTYPE GetVolumeSize(UInt32 index, UInt64* size) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetVolumeStream(
        UInt32 index, ISequentialOutStream** volumeStream) = 0;
};

struct IInArchive : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE Open(
        IInStream* stream, const UInt64* maxCheckStartPosition,
        IArchiveOpenCallback* openCallback) = 0;
    virtual HRESULT STDMETHODCALLTYPE Close() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfItems(UInt32* numItems) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProperty(
        UInt32 index, PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE Extract(
        const UInt32* indices, UInt32 numItems, Int32 testMode,
        IArchiveExtractCallback* extractCallback) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetArchiveProperty(
        PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfProperties(UInt32* numProps) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetPropertyInfo(
        UInt32 index, BSTR* name, PROPID* propID, VARTYPE* varType) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfArchiveProperties(UInt32* numProps) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetArchivePropertyInfo(
        UInt32 index, BSTR* name, PROPID* propID, VARTYPE* varType) = 0;
};

struct IOutArchive : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE UpdateItems(
        ISequentialOutStream* outStream, UInt32 numItems,
        IArchiveUpdateCallback* updateCallback) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetFileTimeType(UInt32* type) = 0;
};

struct ISetProperties : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE SetProperties(
        const wchar_t* const* names, const PROPVARIANT* values,
        UInt32 numProps) = 0;
};

template <class T>
class ComPtr
{
public:
    ComPtr() noexcept = default;
    explicit ComPtr(T* p) noexcept : p_(p) {}
    ComPtr(const ComPtr&) = delete;
    ComPtr& operator=(const ComPtr&) = delete;
    ComPtr(ComPtr&& other) noexcept : p_(other.p_) { other.p_ = nullptr; }
    ComPtr& operator=(ComPtr&& other) noexcept
    {
        if (this != &other) {
            reset();
            p_ = other.p_;
            other.p_ = nullptr;
        }
        return *this;
    }
    ~ComPtr() { reset(); }

    void reset(T* p = nullptr) noexcept
    {
        if (p_) p_->Release();
        p_ = p;
    }
    T* get() const noexcept { return p_; }
    T* operator->() const noexcept { return p_; }
    explicit operator bool() const noexcept { return p_ != nullptr; }
    T** put() noexcept
    {
        reset();
        return &p_;
    }
private:
    T* p_ = nullptr;
};

inline ULONG AddRefRelease(IUnknown* p) noexcept
{
    if (!p) return 0;
    p->AddRef();
    return p->Release();
}

inline bool IsIid(const GUID& a, const GUID& b) noexcept
{
    return std::memcmp(&a, &b, sizeof(GUID)) == 0;
}

// Minimal manual PROPVARIANT helpers (avoids propsys/propvarutil dependencies).
inline void InitProp(PROPVARIANT* v) noexcept
{
    std::memset(v, 0, sizeof(*v));
    v->vt = VT_EMPTY;
}

inline void SetPropBool(PROPVARIANT* v, bool value) noexcept
{
    v->vt = VT_BOOL;
    v->boolVal = value ? VARIANT_TRUE : VARIANT_FALSE;
}

inline void SetPropU32(PROPVARIANT* v, UInt32 value) noexcept
{
    v->vt = VT_UI4;
    v->ulVal = value;
}

inline void SetPropU64(PROPVARIANT* v, UInt64 value) noexcept
{
    v->vt = VT_UI8;
    v->uhVal.QuadPart = value;
}

inline void SetPropFileTime(PROPVARIANT* v, const FILETIME& ft) noexcept
{
    v->vt = VT_FILETIME;
    v->filetime = ft;
}

inline HRESULT SetPropBstr(PROPVARIANT* v, const wchar_t* text) noexcept
{
    BSTR b = SysAllocString(text ? text : L"");
    if (!b) return E_OUTOFMEMORY;
    v->vt = VT_BSTR;
    v->bstrVal = b;
    return S_OK;
}

inline void ClearProp(PROPVARIANT* v) noexcept
{
    PropVariantClear(v);
}

struct PropGuard
{
    PROPVARIANT value;
    PropGuard() noexcept { InitProp(&value); }
    ~PropGuard() { ClearProp(&value); }
    PropGuard(const PropGuard&) = delete;
    PropGuard& operator=(const PropGuard&) = delete;
};

} // namespace hz

// A minimal result of a 7-Zip handler property lookup.
struct HZ_PropText
{
    std::wstring text;
    bool isBool = false;
    bool boolValue = false;
    bool isUInt = false;
    uint64_t uintValue = 0;
};

struct HZ_Backend
{
    HMODULE module = nullptr;
    std::wstring modulePath;
    bool isOfficial = false;

    using Func_CreateObject = HRESULT (WINAPI*)(const GUID*, const GUID*, void**);
    using Func_GetNumberOfFormats = HRESULT (WINAPI*)(UInt32*);
    using Func_GetHandlerProperty2 = HRESULT (WINAPI*)(UInt32, PROPID, PROPVARIANT*);
    using Func_GetNumberOfMethods = HRESULT (WINAPI*)(UInt32*);
    using Func_GetMethodProperty = HRESULT (WINAPI*)(UInt32, PROPID, PROPVARIANT*);
    using Func_IsArc = UInt32 (WINAPI*)(const unsigned char*, size_t);
    using Func_GetIsArc = HRESULT (WINAPI*)(UInt32, Func_IsArc*);

    Func_CreateObject createObject = nullptr;
    Func_GetNumberOfFormats getNumberOfFormats = nullptr;
    Func_GetHandlerProperty2 getHandlerProperty2 = nullptr;
    Func_GetNumberOfMethods getNumberOfMethods = nullptr;
    Func_GetMethodProperty getMethodProperty = nullptr;
    Func_GetIsArc getIsArc = nullptr;

    uint32_t formatCount = 0;
    uint32_t methodCount = 0;
};

struct HZ_BackendIndex
{
    HZ_Backend* backend = nullptr;
    uint32_t backendIndex = 0;
};

struct HZ_Engine
{
    // Both backends are mandatory. 7-Zip ZS supplies the additional codecs,
    // while the official upstream build owns CAB/LZX and the standard formats.
    HZ_Backend zs;
    HZ_Backend official;
    std::vector<HZ_BackendIndex> formats;
    std::vector<HZ_BackendIndex> methods;
    std::atomic<uint64_t> zsOpenAttempts{0};
    std::atomic<uint64_t> officialOpenAttempts{0};

    std::atomic<uint32_t> refs{1};
    mutable std::mutex errorMutex;
    std::wstring lastError;
};

struct HZ_Archive
{
    HZ_Engine* engine = nullptr;
    // Borrowed; the backend is owned by engine and this archive keeps engine alive.
    HZ_Backend* backend = nullptr;
    hz::ComPtr<hz::IInArchive> iface;
    hz::ComPtr<hz::IInStream> stream;
    std::wstring archivePath;
    std::wstring formatName;
    std::wstring borrowedPath; // backing storage for HZ_EntryInfo::relPath
    uint32_t itemCount = 0;
    // -1 = unknown, 0 = no, 1 = yes
    int32_t singleTopFolderCache = -1;
    bool headersEncrypted = false;
    // True only when the archive was opened through the PE/SFX fallback
    // (PE stub followed by an embedded 7z payload found within the 1 MiB
    // prefix). Such containers must never be rewritten as plain 7z archives.
    bool pePrefixedContainer = false;
};

// ---- Engine lifetime / errors (engine_loader.cpp) ----
void EngineAddRef(HZ_Engine* engine) noexcept;
void EngineRelease(HZ_Engine* engine) noexcept;
void SetEngineError(HZ_Engine* engine, const wchar_t* format, ...);
HRESULT FailEngine(HZ_Engine* engine, HRESULT hr, const wchar_t* format, ...);
std::wstring FormatHResult(HRESULT hr);
std::wstring FormatLastWin32Error(DWORD error);
void SetStartupError(const wchar_t* format, ...);

// ---- Handler discovery (engine_loader.cpp) ----
HRESULT CreateComObject(
    HZ_Backend* backend, const GUID& clsid, const GUID& iid, void** outObject);
HRESULT FindFormatClassId(
    HZ_Engine* engine, HZ_Backend* backend, const std::wstring& formatName, GUID* outClsid);
HRESULT FindBackendFormatIndex(
    HZ_Backend* backend, const std::wstring& formatName, uint32_t* outIndex);
HRESULT ReadHandlerProperty(
    HZ_Backend* backend, uint32_t formatIndex, PROPID propId, PROPVARIANT* value);
HRESULT PropVariantToText(const PROPVARIANT& value, HZ_PropText* out);
bool PropVariantToUInt64(const PROPVARIANT& value, uint64_t* out) noexcept;
bool PropVariantToInt64(const PROPVARIANT& value, int64_t* out) noexcept;
bool PropVariantToString(const PROPVARIANT& value, std::wstring* out);
HRESULT GuidFromPropVariant(const PROPVARIANT& value, GUID* outGuid);

// ---- Paths, files and streams (engine_streams.cpp) ----
std::wstring GetFullPathString(const std::wstring& path);
std::wstring ToExtendedPath(const std::wstring& absolutePath);
bool EnsureDirectoryRecursive(const std::wstring& absolutePath);
HRESULT OpenInFileStream(
    const std::wstring& path, bool randomAccess, hz::IInStream** outStream);
HRESULT OpenVolumeSetStream(const std::wstring& baseArchivePath, hz::IInStream** outStream);
HRESULT CreateOutFileStream(
    const std::wstring& path, bool overwrite, hz::IOutStream** outStream);

// ---- Handle-relative extraction I/O (engine_streams.cpp) ----
//
// Every extraction write is anchored at a directory handle that was opened
// component by component from the volume/share root. The kernel resolves the
// leaf name relative to that handle, so a directory that is converted in place
// to a junction (FSCTL_SET_REPARSE_POINT) after it was guarded cannot redirect
// the operation: NtCreateFile returns STATUS_REPARSE_POINT_ENCOUNTERED and
// creates nothing outside the guarded tree.
HRESULT OpenRootDirectory(const std::wstring& rootPath, HANDLE* outHandle) noexcept;
HRESULT OpenDirectoryRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool createIfMissing,
    HANDLE* outHandle) noexcept;
HRESULT CreateTransactionalOutFileStreamRelative(
    HANDLE parentDirectory, const std::wstring& leafName,
    hz::IOutStream** outStream, HANDLE* outHandle);
HRESULT RenameOutFileStreamHandle(
    HANDLE fileHandle, HANDLE parentDirectory, const std::wstring& leafName,
    bool replace) noexcept;
HRESULT DeleteFileByHandle(HANDLE fileHandle) noexcept;
// Toggles only FILE_ATTRIBUTE_READONLY on a regular-file leaf that is opened
// relative to the guarded parent directory handle. The leaf is opened with
// FILE_OPEN_REPARSE_POINT | OBJ_DONT_REPARSE, so a symbolic link/junction is
// never followed; directories and reparse points are rejected without being
// modified. *outChanged is true only when the attribute actually changed.
HRESULT SetReadOnlyAttributeRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool readOnly,
    bool* outChanged) noexcept;

namespace hz {
// Shared archive-relative path rules used by extraction (SanitizeEntryPath)
// and by rename (HZ_RenameArchiveItemEx).
bool IsReservedWindowsDeviceName(const std::wstring& segment) noexcept;
bool ValidateArchivePathSegment(const std::wstring& segment, const wchar_t** outReason) noexcept;
bool ValidateStrictArchiveRelativePath(const std::wstring& path, std::wstring* outReason);
// Unicode-aware simple uppercase folding (LCMapStringEx with
// LOCALE_NAME_INVARIANT | LCMAP_UPPERCASE) for case-insensitive path keys, so
// names NTFS considers equal (e.g. "Ä"/"ä", Cyrillic, Greek) collide here too.
std::wstring FoldUnicodeCase(const std::wstring& value);
// 128-bit cryptographic random suffix source (BCryptGenRandom).
bool GenerateRandomHex(std::wstring* out, size_t hexDigits);
}

// ---- Shared callback helpers (engine_archive.cpp) ----
HRESULT PollControl(const HZ_Control* control);
HRESULT PasswordFromCallback(
    HZ_PasswordCallback callback, void* userData, BSTR* outPassword);

// Internal open entry point used by HZ_CreateOrUpdateArchive when an append requests
// ZS-only codecs and therefore must obtain the update handler from the ZS backend.
extern "C" int32_t HZ_OpenArchiveInternal(
    HZ_Engine* engine, const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb, void* userData, HZ_Archive** outArchive, bool preferZs);
