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
#include <new>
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

// ---- Export-boundary exception guards ----
// C++ exceptions must never cross the extern "C" ABI boundary of
// hello_zip_engine.h. Every HZ_* export wraps its body as a function-try-block
// (`<signature> HZ_EXPORT_TRY { ... } HZ_EXPORT_CATCH_<kind>`, with the macro
// placed on the line before the opening brace). std::bad_alloc maps to
// E_OUTOFMEMORY for int32_t/HRESULT results and to 0 (or is swallowed) for
// uint32_t/uint64_t/void results; any other exception maps to E_FAIL / 0 / void.
// HZ_GetAbiVersion cannot throw and HZ_CreateEngine has its own guarded body.
#define HZ_EXPORT_TRY try
#define HZ_EXPORT_CATCH_INT32                               \
    catch (const std::bad_alloc&) { return E_OUTOFMEMORY; } \
    catch (...) { return E_FAIL; }
#define HZ_EXPORT_CATCH_UINT32                              \
    catch (const std::bad_alloc&) { return 0; }             \
    catch (...) { return 0; }
#define HZ_EXPORT_CATCH_UINT64                              \
    catch (const std::bad_alloc&) { return 0; }             \
    catch (...) { return 0; }
#define HZ_EXPORT_CATCH_VOID                                \
    catch (const std::bad_alloc&) {}                        \
    catch (...) {}

// ---- COM callback boundary guards ----
// 7-Zip invokes our COM callbacks from its own separately built frames, so a C++
// exception (for example std::bad_alloc while copying a path) must never unwind
// into 7z.dll. Allocation-heavy callbacks delegate to an Impl method wrapped as:
//     HZ_COM_TRY { return Impl(...); } HZ_COM_CATCH_HRESULT
#define HZ_COM_TRY try
#define HZ_COM_CATCH_HRESULT                                  \
    catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }   \
    catch (...) { return E_FAIL; }

// ---- Shared resource limits and buffer sizes ----
// Single source for the native limits that are mirrored by the managed side
// (HelloZip.Core PathNameRules / ArchiveWorkflowHelper) and asserted by the
// Core consistency test (NativeLimitsConsistency).
constexpr uint32_t kMaxPasswordLength = 4096; // maximum password characters (NUL not included)
constexpr uint32_t kMaxPasswordChars = 4097;  // callback buffer: 4096 chars plus trailing NUL
constexpr uint32_t kMaxRenameChars = 1024;    // overwrite-callback rename buffer (wchar_t, incl. NUL)
// Conservative extraction resource ceilings to prevent zip-bomb / handle-exhaustion
// denial of service while remaining far above normal desktop archives.
constexpr uint64_t kMaxArchiveItems = 500000;
constexpr uint64_t kMaxExtractItems = 500000;
// A3 default extraction policy limits. These are enforced for real extraction
// only (not test/validation passes) and can be bypassed by the caller through
// HZ_SetExtractAllowLarge; disk budget, actual-write hard cap, item limits and
// Worker memory limits remain in force even when this policy is bypassed.
constexpr uint64_t kMaxSingleFileExtractBytes = 4294967296ull;   // 4 GiB
constexpr uint64_t kMaxTotalExtractBytes = 10737418240ull;       // 10 GiB
constexpr uint64_t kExtractRatioThreshold = 100ull;              // 100:1
constexpr uint64_t kExtractRatioMinOutputBytes = 67108864ull;    // 64 MiB
constexpr uint64_t kMaxZeroByteExtractEntries = 20000ull;
// Directory handles are kept in a bounded LRU cache; evicted directories are
// reopened component-by-component (validating reparse points) on demand, so
// large legitimate trees are never rejected by an artificial handle ceiling.
constexpr size_t kDirectoryHandleCacheSize = 1024;
// NTFS limits a single path component to 255 UTF-16 code units; mirrored by the
// managed PathNameRules / ArchiveWorkflowHelper leaf-length checks.
constexpr size_t kMaxFileNameChars = 255;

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
    using Func_CreateDecoder = HRESULT (WINAPI*)(UInt32, const GUID*, void**);
    using Func_CreateEncoder = HRESULT (WINAPI*)(UInt32, const GUID*, void**);
    using Func_SetCodecs = HRESULT (WINAPI*)(IUnknown*);
    using Func_SetHostCodecs = HRESULT (WINAPI*)(IUnknown*);
    using Func_IsArc = UInt32 (WINAPI*)(const unsigned char*, size_t);
    using Func_GetIsArc = HRESULT (WINAPI*)(UInt32, Func_IsArc*);

    Func_CreateObject createObject = nullptr;
    Func_GetNumberOfFormats getNumberOfFormats = nullptr;
    Func_GetHandlerProperty2 getHandlerProperty2 = nullptr;
    Func_GetNumberOfMethods getNumberOfMethods = nullptr;
    Func_GetMethodProperty getMethodProperty = nullptr;
    Func_CreateDecoder createDecoder = nullptr;
    Func_CreateEncoder createEncoder = nullptr;
    Func_SetCodecs setCodecs = nullptr;
    Func_SetHostCodecs setHostCodecs = nullptr;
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
    // Single-kernel architecture: the pinned official 7-Zip 26.06+ DLL owns ALL 60
    // container/archive formats (including 7z+ZSTD/Brotli/LZ4/LZ5/Lizard and ZIP+ZSTD
    // decoding via SetCodecs). The `zs` slot holds HelloZip.Codecs.dll, a minimal
    // self-built plugin providing only the 5 open codecs and 6 single-stream handlers
    // (zero container parsers, zero legacy ZS 7z.dll).
    HZ_Backend zs;
    HZ_Backend official;
    IUnknown* codecsBridge = nullptr;
    IUnknown* hostBridge = nullptr;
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
    // Per-session A3 opt-in set by HZ_SetExtractAllowLarge. Never inherited by
    // another archive handle; Core sets it before every Extract/Test call.
    bool allowLargeExtraction = false;
};

// Zeroes a password copy's characters when the guard leaves scope (including
// exception unwinding). The string itself is not resized; callers keep using it.
class PasswordZeroGuard
{
public:
    explicit PasswordZeroGuard(std::wstring* target) noexcept : target_(target) {}
    ~PasswordZeroGuard()
    {
        if (target_ && !target_->empty())
            ::SecureZeroMemory(target_->data(), target_->size() * sizeof(wchar_t));
    }
    PasswordZeroGuard(const PasswordZeroGuard&) = delete;
    PasswordZeroGuard& operator=(const PasswordZeroGuard&) = delete;
private:
    std::wstring* target_;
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
// Wraps an already-open input file handle in a seekable IInStream. The stream takes
// ownership of the handle on success and reads exclusively through it; it never
// re-resolves a path, so a link/junction swapped in after the handle was validated
// cannot redirect the read. On failure the caller still owns the handle.
HRESULT CreateInFileStreamFromHandle(
    HANDLE fileHandle, hz::IInStream** outStream);
HRESULT OpenVolumeSetStream(const std::wstring& baseArchivePath, hz::IInStream** outStream);

// ---- Handle-relative output I/O (engine_streams.cpp) ----
//
// Every extraction write and every archive create/update/split staging write is
// anchored at a directory handle that was opened component by component from the
// volume/share root. The kernel resolves the leaf name relative to that handle,
// so a directory that is converted in place to a junction
// (FSCTL_SET_REPARSE_POINT) after it was guarded cannot redirect the operation:
// NtCreateFile returns STATUS_REPARSE_POINT_ENCOUNTERED and creates nothing
// outside the guarded tree. Promotion and cleanup use the open file handle
// (FILE_RENAME_INFO::RootDirectory / FileDispositionInfo), never a path.
HRESULT OpenRootDirectory(const std::wstring& rootPath, HANDLE* outHandle);
HRESULT OpenDirectoryRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool createIfMissing,
    HANDLE* outHandle) noexcept;
// Opens the immediate parent directory of absoluteFilePath component by
// component from the volume/share root (every component validated as a plain
// directory) and returns the guarded directory handle.
HRESULT OpenParentDirectoryForPath(
    const std::wstring& absoluteFilePath, HANDLE* outHandle);
// Creates a regular file leaf relative to a guarded parent directory handle.
// overwrite=false uses FILE_CREATE (exclusive; never overwrites an existing
// file). overwrite=true uses FILE_OVERWRITE_IF (normal create/overwrite
// semantics). Access includes read/write/delete so the returned handle can be
// promoted by RenameOutFileStreamHandle or removed by DeleteFileByHandle.
HRESULT CreateOutFileHandleRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool overwrite,
    HANDLE* outHandle, ULONG share = FILE_SHARE_READ, bool deleteOnClose = false) noexcept;
// Same as CreateOutFileHandleRelative, wrapped in an IOutStream that owns the
// handle until released.
HRESULT CreateOutFileStreamRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool overwrite,
    hz::IOutStream** outStream, HANDLE* outHandle, bool deleteOnClose = false);
HRESULT CreateTransactionalOutFileStreamRelative(
    HANDLE parentDirectory, const std::wstring& leafName,
    hz::IOutStream** outStream, HANDLE* outHandle);
// Sidecar update-lock file open relative to a guarded parent directory handle:
// createNew=true uses FILE_CREATE + FILE_DELETE_ON_CLOSE (exclusive share 0);
// createNew=false opens a pre-existing file with FILE_OPEN and share 0 without
// delete-on-close. Returns the raw NTSTATUS so callers can distinguish a name
// collision, a sharing violation and a delete-pending retry.
long OpenLockFileRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool createNew,
    HANDLE* outHandle) noexcept;
HRESULT HResultFromNtStatus(long status) noexcept;
// FlushFileBuffers before the rename makes the published file durable (used for archive
// creates/updates and volume publishing). Extraction passes false: per-file write-through
// costs ~1.5 ms per file on NTFS while extracted files can always be recreated from the
// archive, and skipping it does not weaken the handle-relative rename guarantees.
HRESULT RenameOutFileStreamHandle(
    HANDLE fileHandle, HANDLE parentDirectory, const std::wstring& leafName,
    bool replace, bool flushData = true);
// Marks the open object for deletion on its last handle close (FileDispositionInfo;
// falls back to FileDispositionInfoEx with IGNORE_READONLY_ATTRIBUTE so a temporary
// hard link that inherited READONLY from its target can be removed without changing
// the READONLY bit on the shared inode).
HRESULT DeleteFileByHandle(HANDLE fileHandle) noexcept;
// Clears FILE_DELETE_ON_CLOSE / delete disposition on a staging handle before it is
// renamed to its final name. Must succeed before publishing a delete-on-close temp file.
HRESULT ClearDeleteOnClose(HANDLE fileHandle);
// Removes the leaf with the given name below an already-guarded parent directory
// handle. The leaf is opened relative to that handle without following reparse
// points (OBJ_DONT_REPARSE + FILE_OPEN_REPARSE_POINT) and deleted through the opened
// handle, never through a re-resolved path. Used only to roll back a random temporary
// hard-link name that this module created; a directory at the name is never deleted.
HRESULT DeleteRegularFileRelative(
    HANDLE parentDirectory, const std::wstring& leafName) noexcept;
// Opens an existing regular-file leaf relative to a guarded parent directory handle
// using the supplied access mask and share mode (FILE_OPEN_REPARSE_POINT +
// OBJ_DONT_REPARSE). Directories and reparse points (including symbolic links) are
// rejected without being modified. Passing a share mode without FILE_SHARE_DELETE
// pins the leaf: it cannot be renamed, deleted or replaced until the handle is closed.
HRESULT OpenRegularFileRelativeValidated(
    HANDLE parentDirectory, const std::wstring& leafName, ACCESS_MASK access,
    HANDLE* outHandle,
    ULONG share = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE) noexcept;
// Opens a leaf relative to a validated directory handle without following it. With
// FILE_OPEN_REPARSE_POINT + OBJ_DONT_REPARSE a symbolic link or junction is opened as
// the reparse object itself (the supplied access must be valid for that object), so the
// caller can inspect FileAttributeTagInfo and FSCTL_GET_REPARSE_POINT; ordinary files
// and directories open normally. No FILE_NON_DIRECTORY_FILE option is applied. The
// supplied share mode applies: pass READ|WRITE without DELETE to pin the leaf name
// while the handle is held. Used to re-verify the actual on-disk link object of a
// trusted chain hop before following the target recorded for it.
HRESULT OpenLeafObjectRelative(
    HANDLE parentDirectory, const std::wstring& leafName, ACCESS_MASK access,
    ULONG share, HANDLE* outHandle) noexcept;
// Creates a relative symbolic link leaf below a guarded parent directory handle. The
// placeholder file and the reparse data are created handle-relative; the caller promotes
// the returned handle to its final name with RenameOutFileStreamHandle.
HRESULT CreateSymbolicLinkHandleRelative(
    HANDLE parentDirectory, const std::wstring& leafName,
    const std::wstring& relativeTarget, HANDLE* outHandle);
// Creates a hard link leaf in parentDirectory pointing at the object behind
// existingFileHandle (NtSetInformationFile FileLinkInformation with RootDirectory).
HRESULT SetHardLinkRelative(
    HANDLE existingFileHandle, HANDLE parentDirectory, const std::wstring& leafName,
    bool replaceIfExists);
// Toggles only FILE_ATTRIBUTE_READONLY on a regular-file leaf that is opened
// relative to the guarded parent directory handle. The leaf is opened with
// FILE_OPEN_REPARSE_POINT | OBJ_DONT_REPARSE, so a symbolic link/junction is
// never followed; directories, reparse points and files with more than one hard link
// (a shared inode whose other names would be modified too) are rejected without
// being modified. *outChanged is true only when the attribute actually changed.
HRESULT SetReadOnlyAttributeRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool readOnly,
    bool* outChanged) noexcept;

namespace hz {
// Shared archive-relative path rules used by extraction (SanitizeEntryPath)
// and by rename (HZ_RenameArchiveItemEx).
bool IsReservedWindowsDeviceName(const std::wstring& segment);
bool ValidateArchivePathSegment(const std::wstring& segment, const wchar_t** outReason);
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
    HZ_PasswordCallback pwdCb, void* userData, HZ_Archive** outArchive, bool preferZs,
    const wchar_t* formatName);

bool SplitAbsolutePathComponents(
    const std::wstring& fullPath, std::wstring* outRoot,
    std::vector<std::wstring>* outParts);

// Opens every ancestor directory of absoluteFilePath (volume/share root through the
// immediate parent) with FILE_READ_ATTRIBUTES|SYNCHRONIZE and share mode READ|WRITE but
// NOT DELETE, so none of them can be renamed, deleted or replaced by a junction while the
// returned handles stay open. When rejectReparsePoints is true every opened directory is
// also verified to be a plain directory (a reparse point fails with ERROR_CANT_ACCESS_FILE).
// Handles are appended to outHandles; the caller closes them. Returns S_OK on success, or
// the failing HRESULT with *outFailedPath / *outError describing the directory that failed.
HRESULT PinAncestorDirectories(
    const std::wstring& absoluteFilePath, bool rejectReparsePoints,
    std::vector<HANDLE>* outHandles, std::wstring* outFailedPath, DWORD* outError);

// Data-only verification used before mutating an encrypted archive: tests the selected
// items (decryption + CRC) without applying extraction path rules or touching the disk.
// A failure is reported like an extraction failure; E_ABORT means cancellation.
HRESULT HZ_ExtractArchiveVerifyData(
    HZ_Archive* archive, const uint32_t* indices, uint32_t indexCount,
    HZ_PasswordCallback pwdCb, void* userData, const HZ_Control* control);
