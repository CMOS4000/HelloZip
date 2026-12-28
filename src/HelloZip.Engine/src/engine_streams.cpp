#include "internal.h"

#include <algorithm>
#include <bcrypt.h>
#include <new>
#include <winioctl.h>

namespace {

std::wstring ToBackslashes(std::wstring value)
{
    std::replace(value.begin(), value.end(), L'/', L'\\');
    return value;
}

// ---------------------------------------------------------------------------
// Handle-relative NT primitives.
//
// The Win32 API only offers path-based creation. To anchor a create/rename at
// an already-validated directory object we call NtCreateFile directly with
// OBJECT_ATTRIBUTES.RootDirectory set to the held directory handle. ntdll.dll
// is a KnownDLL and always present, so the entry points are resolved lazily.
// ---------------------------------------------------------------------------

struct NtUnicodeString
{
    USHORT Length = 0;
    USHORT MaximumLength = 0;
    PWSTR Buffer = nullptr;
};

struct NtObjectAttributes
{
    ULONG Length = 0;
    HANDLE RootDirectory = nullptr;
    NtUnicodeString* ObjectName = nullptr;
    ULONG Attributes = 0;
    PVOID SecurityDescriptor = nullptr;
    PVOID SecurityQualityOfService = nullptr;
};

struct NtIoStatusBlock
{
    union {
        NTSTATUS Status;
        PVOID Pointer;
    };
    ULONG_PTR Information;
};

static_assert(sizeof(void*) == 8, "HelloZip.Engine is x64-only; NT structure layouts below assume 64-bit");
static_assert(sizeof(NtObjectAttributes) == 48, "OBJECT_ATTRIBUTES layout mismatch");
static_assert(offsetof(NtObjectAttributes, RootDirectory) == 8, "OBJECT_ATTRIBUTES::RootDirectory offset mismatch");
static_assert(offsetof(NtObjectAttributes, ObjectName) == 16, "OBJECT_ATTRIBUTES::ObjectName offset mismatch");
static_assert(sizeof(NtUnicodeString) == 16, "UNICODE_STRING layout mismatch");
static_assert(sizeof(NtIoStatusBlock) == 16, "IO_STATUS_BLOCK layout mismatch");

using NtCreateFileFn = NTSTATUS (NTAPI*)(
    PHANDLE, ACCESS_MASK, NtObjectAttributes*, NtIoStatusBlock*, PLARGE_INTEGER,
    ULONG, ULONG, ULONG, ULONG, PVOID, ULONG);
using NtSetInformationFileFn = NTSTATUS (NTAPI*)(
    HANDLE, NtIoStatusBlock*, PVOID, ULONG, ULONG);
using RtlNtStatusToDosErrorFn = ULONG (NTAPI*)(NTSTATUS);

template <typename T>
T NtdllProcedure(const char* name) noexcept
{
    const HMODULE ntdll = ::GetModuleHandleW(L"ntdll.dll");
    if (!ntdll)
        return nullptr;
    return reinterpret_cast<T>(reinterpret_cast<void*>(::GetProcAddress(ntdll, name)));
}

constexpr NTSTATUS kStatusObjectNameCollision = static_cast<NTSTATUS>(0xC0000035);
constexpr NTSTATUS kStatusObjectNameNotFound = static_cast<NTSTATUS>(0xC0000034);
constexpr NTSTATUS kStatusObjectPathNotFound = static_cast<NTSTATUS>(0xC000003A);
constexpr NTSTATUS kStatusAccessDenied = static_cast<NTSTATUS>(0xC0000022);

constexpr ULONG kNtObjCaseInsensitive = 0x00000040;
constexpr ULONG kNtObjDontReparse = 0x00001000;

constexpr ULONG kNtFileOpen = 1;
constexpr ULONG kNtFileCreate = 2;
constexpr ULONG kNtFileOverwriteIf = 5;

constexpr ULONG kNtFileDirectoryFile = 0x00000001;
constexpr ULONG kNtFileNonDirectoryFile = 0x00000040;
constexpr ULONG kNtFileSynchronousIoNonAlert = 0x00000020;
constexpr ULONG kNtFileDeleteOnClose = 0x00001000;
constexpr ULONG kNtFileOpenReparsePoint = 0x00200000;

constexpr ACCESS_MASK kGuardDirectoryAccess =
    FILE_LIST_DIRECTORY | FILE_TRAVERSE | FILE_READ_ATTRIBUTES |
    FILE_WRITE_ATTRIBUTES | SYNCHRONIZE;
constexpr ACCESS_MASK kGuardDirectoryReadOnlyAccess =
    FILE_LIST_DIRECTORY | FILE_TRAVERSE | FILE_READ_ATTRIBUTES | SYNCHRONIZE;
constexpr ACCESS_MASK kTransactionalFileAccess =
    0x0012019F /* explicit FILE_GENERIC_READ | FILE_GENERIC_WRITE rights (GENERIC_* bits are rejected with RootDirectory) */ |
    DELETE | SYNCHRONIZE;
constexpr ACCESS_MASK kReadWriteFileAccess =
    0x0012019F | SYNCHRONIZE; // FILE_GENERIC_READ | FILE_GENERIC_WRITE without DELETE

NTSTATUS CreateRelative(
    HANDLE rootDirectory, const std::wstring& leafName,
    ACCESS_MASK access, ULONG share, ULONG disposition, ULONG options,
    ULONG attributes, HANDLE* outHandle) noexcept
{
    if (outHandle)
        *outHandle = INVALID_HANDLE_VALUE;
    // UNICODE_STRING::Length/MaximumLength are USHORT byte counts: the leaf plus
    // its terminating NUL must fit in 0xFFFE bytes.
    if (!outHandle || rootDirectory == nullptr || rootDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty() || leafName.size() > 0x7FFE ||
        leafName.find_first_of(L"\\/") != std::wstring::npos)
        return static_cast<NTSTATUS>(0xC000000D); // STATUS_INVALID_PARAMETER
    static const NtCreateFileFn createFile = NtdllProcedure<NtCreateFileFn>("NtCreateFile");
    if (!createFile)
        return static_cast<NTSTATUS>(0xC0000002); // STATUS_NOT_IMPLEMENTED

    NtUnicodeString name;
    name.Buffer = const_cast<PWSTR>(leafName.c_str());
    name.Length = static_cast<USHORT>(leafName.size() * sizeof(wchar_t));
    name.MaximumLength = static_cast<USHORT>((leafName.size() + 1) * sizeof(wchar_t));
    NtObjectAttributes objectAttributes;
    objectAttributes.Length = sizeof(objectAttributes);
    objectAttributes.RootDirectory = rootDirectory;
    objectAttributes.ObjectName = &name;
    objectAttributes.Attributes = kNtObjCaseInsensitive | kNtObjDontReparse;
    NtIoStatusBlock ioStatus{};
    HANDLE handle = INVALID_HANDLE_VALUE;
    const NTSTATUS status = createFile(
        &handle, access, &objectAttributes, &ioStatus, nullptr, attributes,
        share, disposition, options, nullptr, 0);
    if (status < 0) {
        if (handle != INVALID_HANDLE_VALUE && handle != nullptr)
            ::CloseHandle(handle);
        return status;
    }
    *outHandle = handle;
    return status;
}

HRESULT ValidateGuardedDirectoryHandle(HANDLE handle) noexcept
{
    FILE_ATTRIBUTE_TAG_INFO tag{};
    if (!::GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, sizeof(tag)))
        return HRESULT_FROM_WIN32(::GetLastError());
    if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
    if ((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
        return HRESULT_FROM_WIN32(ERROR_DIRECTORY);
    return S_OK;
}

class InFileStream final : public hz::IInStream
{
public:
    InFileStream() = default;
    ~InFileStream()
    {
        if (handle_ != INVALID_HANDLE_VALUE)
            ::CloseHandle(handle_);
    }

    bool Open(const std::wstring& path, bool randomAccess)
    {
        const std::wstring extended = ToExtendedPath(path);
        const DWORD flags = randomAccess ? FILE_FLAG_RANDOM_ACCESS : 0;
        handle_ = ::CreateFileW(
            extended.c_str(), GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr, OPEN_EXISTING, flags, nullptr);
        return handle_ != INVALID_HANDLE_VALUE;
    }

    // Takes ownership of an already-open (and validated) file handle.
    void Adopt(HANDLE handle) noexcept { handle_ = handle; }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) ||
            hz::IsIid(riid, hz::iid::ISequentialInStream) ||
            hz::IsIid(riid, hz::iid::IInStream)) {
            *ppvObject = static_cast<hz::IInStream*>(this);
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

    HRESULT STDMETHODCALLTYPE Read(
        void* data, UInt32 size, UInt32* processedSize) override
    {
        if (processedSize)
            *processedSize = 0;
        if (!data && size != 0)
            return E_POINTER;
        if (size == 0)
            return S_OK;
        if (handle_ == INVALID_HANDLE_VALUE)
            return E_HANDLE;
        const DWORD request = size > MAXDWORD ? MAXDWORD : static_cast<DWORD>(size);
        DWORD received = 0;
        if (!::ReadFile(handle_, data, request, &received, nullptr))
            return HRESULT_FROM_WIN32(::GetLastError());
        if (processedSize)
            *processedSize = received;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Seek(
        Int64 offset, UInt32 seekOrigin, UInt64* newPosition) override
    {
        if (handle_ == INVALID_HANDLE_VALUE)
            return E_HANDLE;
        DWORD method = FILE_BEGIN;
        switch (seekOrigin) {
        case 0: method = FILE_BEGIN; break;
        case 1: method = FILE_CURRENT; break;
        case 2: method = FILE_END; break;
        default: return STG_E_INVALIDFUNCTION;
        }
        LARGE_INTEGER distance;
        distance.QuadPart = offset;
        LARGE_INTEGER result{};
        if (!::SetFilePointerEx(handle_, distance, &result, method))
            return HRESULT_FROM_WIN32(::GetLastError());
        if (newPosition)
            *newPosition = static_cast<UInt64>(result.QuadPart);
        return S_OK;
    }

private:
    std::atomic<ULONG> refs_{1};
    HANDLE handle_ = INVALID_HANDLE_VALUE;
};

class OutFileStream final : public hz::IOutStream
{
public:
    OutFileStream() = default;
    ~OutFileStream()
    {
        if (handle_ != INVALID_HANDLE_VALUE)
            ::CloseHandle(handle_);
    }

    // Staging output (extraction temp files and archive create/update/split
    // temp files): created relative to a verified parent directory handle.
    // overwrite=false uses FILE_CREATE (exclusive, never overwrites); true uses
    // FILE_OVERWRITE_IF for normal create/overwrite semantics. The handle keeps
    // DELETE access for handle-based promotion/cleanup, while the share mode
    // excludes FILE_SHARE_DELETE so nobody else can rename or replace the file
    // while it is being written.
    bool OpenRelative(
        HANDLE parentDirectory, const std::wstring& leafName, bool overwrite)
    {
        const NTSTATUS status = CreateRelative(
            parentDirectory, leafName, kTransactionalFileAccess,
            FILE_SHARE_READ, overwrite ? kNtFileOverwriteIf : kNtFileCreate,
            kNtFileNonDirectoryFile | kNtFileOpenReparsePoint |
                kNtFileSynchronousIoNonAlert,
            FILE_ATTRIBUTE_NORMAL, &handle_);
        lastStatus_ = status;
        if (status < 0) {
            handle_ = INVALID_HANDLE_VALUE;
            return false;
        }
        return true;
    }

    HANDLE NativeHandle() const noexcept { return handle_; }
    NTSTATUS LastStatus() const noexcept { return lastStatus_; }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) ||
            hz::IsIid(riid, hz::iid::ISequentialOutStream) ||
            hz::IsIid(riid, hz::iid::IOutStream)) {
            *ppvObject = static_cast<hz::IOutStream*>(this);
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

    HRESULT STDMETHODCALLTYPE Write(
        const void* data, UInt32 size, UInt32* processedSize) override
    {
        if (processedSize)
            *processedSize = 0;
        if (!data && size != 0)
            return E_POINTER;
        if (size == 0)
            return S_OK;
        if (handle_ == INVALID_HANDLE_VALUE)
            return E_HANDLE;
        const DWORD request = size > MAXDWORD ? MAXDWORD : static_cast<DWORD>(size);
        DWORD written = 0;
        if (!::WriteFile(handle_, data, request, &written, nullptr))
            return HRESULT_FROM_WIN32(::GetLastError());
        if (processedSize)
            *processedSize = written;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Seek(
        Int64 offset, UInt32 seekOrigin, UInt64* newPosition) override
    {
        if (handle_ == INVALID_HANDLE_VALUE)
            return E_HANDLE;
        DWORD method = FILE_BEGIN;
        switch (seekOrigin) {
        case 0: method = FILE_BEGIN; break;
        case 1: method = FILE_CURRENT; break;
        case 2: method = FILE_END; break;
        default: return STG_E_INVALIDFUNCTION;
        }
        LARGE_INTEGER distance;
        distance.QuadPart = offset;
        LARGE_INTEGER result{};
        if (!::SetFilePointerEx(handle_, distance, &result, method))
            return HRESULT_FROM_WIN32(::GetLastError());
        if (newPosition)
            *newPosition = static_cast<UInt64>(result.QuadPart);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE SetSize(UInt64 newSize) override
    {
        if (handle_ == INVALID_HANDLE_VALUE)
            return E_HANDLE;
        if (newSize > static_cast<UInt64>(INT64_MAX))
            return E_INVALIDARG;
        LARGE_INTEGER zero{};
        LARGE_INTEGER saved{};
        if (!::SetFilePointerEx(handle_, zero, &saved, FILE_CURRENT))
            return HRESULT_FROM_WIN32(::GetLastError());
        LARGE_INTEGER target{};
        target.QuadPart = static_cast<LONGLONG>(newSize);
        if (!::SetFilePointerEx(handle_, target, nullptr, FILE_BEGIN))
            return HRESULT_FROM_WIN32(::GetLastError());
        if (!::SetEndOfFile(handle_))
            return HRESULT_FROM_WIN32(::GetLastError());
        if (!::SetFilePointerEx(handle_, saved, nullptr, FILE_BEGIN))
            return HRESULT_FROM_WIN32(::GetLastError());
        return S_OK;
    }

private:
    std::atomic<ULONG> refs_{1};
    HANDLE handle_ = INVALID_HANDLE_VALUE;
    NTSTATUS lastStatus_ = 0;
};

} // namespace

HRESULT HResultFromNtStatus(long status) noexcept
{
    if (status >= 0)
        return S_OK;
    switch (static_cast<ULONG>(status)) {
    case 0xC0000035u: // STATUS_OBJECT_NAME_COLLISION
        return HRESULT_FROM_WIN32(ERROR_FILE_EXISTS);
    case 0xC0000034u: // STATUS_OBJECT_NAME_NOT_FOUND
    case 0xC000003Au: // STATUS_OBJECT_PATH_NOT_FOUND
        return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
    case 0xC0000022u: // STATUS_ACCESS_DENIED
        return HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED);
    case 0xC0000280u: // STATUS_REPARSE_POINT_ENCOUNTERED
        return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
    default:
        break;
    }
    static const RtlNtStatusToDosErrorFn toDos =
        NtdllProcedure<RtlNtStatusToDosErrorFn>("RtlNtStatusToDosError");
    const ULONG error = toDos ? toDos(status) : ERROR_GEN_FAILURE;
    return HRESULT_FROM_WIN32(error ? error : ERROR_GEN_FAILURE);
}

std::wstring GetFullPathString(const std::wstring& path)
{
    if (path.empty()) {
        ::SetLastError(ERROR_INVALID_PARAMETER);
        return {};
    }
    const DWORD needed = ::GetFullPathNameW(path.c_str(), 0, nullptr, nullptr);
    if (needed == 0) {
        if (::GetLastError() == 0)
            ::SetLastError(ERROR_INVALID_NAME);
        return {};
    }
    std::vector<wchar_t> buffer(static_cast<size_t>(needed) + 1);
    const DWORD written = ::GetFullPathNameW(
        path.c_str(), static_cast<DWORD>(buffer.size()), buffer.data(), nullptr);
    if (written == 0 || written >= buffer.size()) {
        if (::GetLastError() == 0)
            ::SetLastError(ERROR_INSUFFICIENT_BUFFER);
        return {};
    }
    return std::wstring(buffer.data(), written);
}

std::wstring ToExtendedPath(const std::wstring& absolutePath)
{
    if (absolutePath.empty())
        return {};
    if (absolutePath.rfind(L"\\\\?\\", 0) == 0)
        return ToBackslashes(absolutePath);
    std::wstring path = ToBackslashes(absolutePath);
    if (path.rfind(L"\\\\", 0) == 0)
        return L"\\\\?\\UNC\\" + path.substr(2);
    if (path.size() >= 3 && path[1] == L':' && path[2] == L'\\')
        return L"\\\\?\\" + path;
    return path;
}

bool EnsureDirectoryRecursive(const std::wstring& absolutePath)
{
    if (absolutePath.empty())
        return false;
    std::wstring path = ToBackslashes(absolutePath);
    while (path.size() > 3 && path.back() == L'\\')
        path.pop_back();

    const std::wstring extended = ToExtendedPath(path);
    const DWORD attributes = ::GetFileAttributesW(extended.c_str());
    if (attributes != INVALID_FILE_ATTRIBUTES)
        return (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;

    const size_t slash = path.find_last_of(L'\\');
    if (slash == std::wstring::npos)
        return false;
    const bool isDriveRoot = slash == 2 && path.size() >= 3 && path[1] == L':';
    if (!isDriveRoot) {
        std::wstring parent = path.substr(0, slash);
        if (parent.size() == 2 && parent[1] == L':')
            parent += L"\\";
        if (parent.empty() || !EnsureDirectoryRecursive(parent))
            return false;
    }
    if (::CreateDirectoryW(extended.c_str(), nullptr))
        return true;
    const DWORD error = ::GetLastError();
    if (error == ERROR_ALREADY_EXISTS) {
        const DWORD after = ::GetFileAttributesW(extended.c_str());
        return after != INVALID_FILE_ATTRIBUTES && (after & FILE_ATTRIBUTE_DIRECTORY) != 0;
    }
    return false;
}

HRESULT OpenInFileStream(
    const std::wstring& path, bool randomAccess, hz::IInStream** outStream)
{
    if (!outStream)
        return E_POINTER;
    *outStream = nullptr;
    const std::wstring absolute = GetFullPathString(path);
    if (absolute.empty()) {
        const DWORD error = ::GetLastError();
        return HRESULT_FROM_WIN32(error ? error : ERROR_INVALID_NAME);
    }
    auto* stream = new (std::nothrow) InFileStream();
    if (!stream)
        return E_OUTOFMEMORY;
    if (!stream->Open(absolute, randomAccess)) {
        const DWORD error = ::GetLastError();
        stream->Release();
        return HRESULT_FROM_WIN32(error);
    }
    *outStream = stream;
    return S_OK;
}

HRESULT CreateInFileStreamFromHandle(
    HANDLE fileHandle, hz::IInStream** outStream)
{
    if (!outStream)
        return E_POINTER;
    *outStream = nullptr;
    if (fileHandle == nullptr || fileHandle == INVALID_HANDLE_VALUE)
        return E_HANDLE;
    auto* stream = new (std::nothrow) InFileStream();
    if (!stream)
        return E_OUTOFMEMORY;
    stream->Adopt(fileHandle);
    *outStream = stream;
    return S_OK;
}

HRESULT OpenRootDirectory(const std::wstring& rootPath, HANDLE* outHandle)
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    if (rootPath.empty())
        return E_INVALIDARG;
    // A volume root ("C:\\") or a UNC share root ("\\\\server\\share\\") cannot
    // be swapped by a local actor, so it is the one component opened by path.
    // It is still checked for reparse points before anything is resolved
    // relative to it.
    const std::wstring extended = ToExtendedPath(rootPath);
    HANDLE handle = ::CreateFileW(
        extended.c_str(), kGuardDirectoryAccess,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
        FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (handle == INVALID_HANDLE_VALUE && ::GetLastError() == ERROR_ACCESS_DENIED) {
        // Directories without write-attribute permission can still be used for
        // traversal; metadata restoration will report the missing right later.
        handle = ::CreateFileW(
            extended.c_str(), kGuardDirectoryReadOnlyAccess,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    }
    if (handle == INVALID_HANDLE_VALUE)
        return HRESULT_FROM_WIN32(::GetLastError());
    const HRESULT validated = ValidateGuardedDirectoryHandle(handle);
    if (FAILED(validated)) {
        ::CloseHandle(handle);
        return validated;
    }
    *outHandle = handle;
    return S_OK;
}

HRESULT OpenDirectoryRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool createIfMissing,
    HANDLE* outHandle) noexcept
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    if (parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return E_INVALIDARG;
    const ULONG share = FILE_SHARE_READ | FILE_SHARE_WRITE;
    const ULONG options = kNtFileDirectoryFile | kNtFileOpenReparsePoint |
                          kNtFileSynchronousIoNonAlert;
    HANDLE handle = INVALID_HANDLE_VALUE;
    NTSTATUS status = CreateRelative(
        parentDirectory, leafName, kGuardDirectoryAccess, share,
        kNtFileOpen, options, 0, &handle);
    if (status == kStatusAccessDenied) {
        status = CreateRelative(
            parentDirectory, leafName, kGuardDirectoryReadOnlyAccess, share,
            kNtFileOpen, options, 0, &handle);
    }
    if (status == kStatusObjectNameNotFound || status == kStatusObjectPathNotFound) {
        if (!createIfMissing)
            return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
        // FILE_CREATE (never FILE_OPEN_IF): creation is exclusive, so a
        // directory that appears concurrently is re-opened and validated
        // instead of being adopted. If the name exists (FILE_CREATE fails
        // with STATUS_OBJECT_NAME_COLLISION) the follow-up open decides
        // whether it is an acceptable plain directory.
        status = CreateRelative(
            parentDirectory, leafName, kGuardDirectoryAccess, share,
            kNtFileCreate, options, FILE_ATTRIBUTE_NORMAL, &handle);
        if (status == kStatusObjectNameCollision) {
            status = CreateRelative(
                parentDirectory, leafName, kGuardDirectoryAccess, share,
                kNtFileOpen, options, 0, &handle);
            if (status == kStatusAccessDenied) {
                status = CreateRelative(
                    parentDirectory, leafName, kGuardDirectoryReadOnlyAccess, share,
                    kNtFileOpen, options, 0, &handle);
            }
        }
    }
    if (status < 0)
        return HResultFromNtStatus(status);
    const HRESULT validated = ValidateGuardedDirectoryHandle(handle);
    if (FAILED(validated)) {
        ::CloseHandle(handle);
        return validated;
    }
    *outHandle = handle;
    return S_OK;
}

HRESULT OpenParentDirectoryForPath(
    const std::wstring& absoluteFilePath, HANDLE* outHandle)
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    std::wstring root;
    std::vector<std::wstring> parts;
    if (!SplitAbsolutePathComponents(absoluteFilePath, &root, &parts) || parts.empty())
        return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
    HANDLE current = INVALID_HANDLE_VALUE;
    HRESULT hr = OpenRootDirectory(root, &current);
    if (FAILED(hr))
        return hr;
    // Walk every directory component except the file leaf. Each step is
    // resolved relative to the previous directory handle and validated as a
    // plain directory, so an existing junction/symlink is rejected.
    for (size_t i = 0; i + 1 < parts.size(); ++i) {
        HANDLE next = INVALID_HANDLE_VALUE;
        hr = OpenDirectoryRelative(current, parts[i], false, &next);
        ::CloseHandle(current);
        if (FAILED(hr))
            return hr;
        current = next;
    }
    *outHandle = current;
    return S_OK;
}

HRESULT PinAncestorDirectories(
    const std::wstring& absoluteFilePath, bool rejectReparsePoints,
    std::vector<HANDLE>* outHandles, std::wstring* outFailedPath, DWORD* outError)
{
    if (!outHandles)
        return E_POINTER;
    std::wstring root;
    std::vector<std::wstring> parts;
    if (!SplitAbsolutePathComponents(absoluteFilePath, &root, &parts) || parts.empty()) {
        // Fail closed: a path form the component splitter cannot express (for example
        // "\\?\Volume{GUID}\...") must never be treated as "successfully pinned" with
        // zero ancestor handles held (ENG-02).
        if (outFailedPath)
            *outFailedPath = absoluteFilePath;
        if (outError)
            *outError = ERROR_INVALID_NAME;
        return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
    }
    const size_t baseCount = outHandles->size();
    auto fail = [&](const std::wstring& path, DWORD error) -> HRESULT {
        for (size_t i = baseCount; i < outHandles->size(); ++i) {
            if ((*outHandles)[i] != INVALID_HANDLE_VALUE)
                ::CloseHandle((*outHandles)[i]);
        }
        outHandles->resize(baseCount);
        if (outFailedPath)
            *outFailedPath = path;
        if (outError)
            *outError = error;
        return HRESULT_FROM_WIN32(error);
    };
    std::wstring current = root;
    // The volume/share root plus every directory component, excluding the file leaf.
    for (size_t i = 0; i < parts.size(); ++i) {
        if (i > 0) {
            if (!current.empty() && current.back() != L'\\')
                current.push_back(L'\\');
            current += parts[i - 1];
        }
        HANDLE handle = ::CreateFileW(
            ToExtendedPath(current).c_str(), FILE_READ_ATTRIBUTES | SYNCHRONIZE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
        if (handle == INVALID_HANDLE_VALUE)
            return fail(current, ::GetLastError());
        if (rejectReparsePoints) {
            FILE_ATTRIBUTE_TAG_INFO tag{};
            if (!::GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, sizeof(tag))) {
                const DWORD error = ::GetLastError();
                ::CloseHandle(handle);
                return fail(current, error);
            }
            if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 ||
                (tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) {
                ::CloseHandle(handle);
                return fail(current, ERROR_CANT_ACCESS_FILE);
            }
        }
        outHandles->push_back(handle);
    }
    return S_OK;
}

HRESULT CreateOutFileHandleRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool overwrite,
    HANDLE* outHandle, ULONG share, bool deleteOnClose) noexcept
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    if (parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return E_INVALIDARG;
    const NTSTATUS status = CreateRelative(
        parentDirectory, leafName, kTransactionalFileAccess, share,
        overwrite ? kNtFileOverwriteIf : kNtFileCreate,
        kNtFileNonDirectoryFile | kNtFileOpenReparsePoint |
            kNtFileSynchronousIoNonAlert,
        FILE_ATTRIBUTE_NORMAL, outHandle);
    if (status < 0) {
        *outHandle = INVALID_HANDLE_VALUE;
        return HResultFromNtStatus(status);
    }
    if (deleteOnClose) {
        // Arm delete-on-close through the normal delete disposition (not the NT
        // FILE_DELETE_ON_CLOSE flag, which cannot be cleared later): a killed process
        // closes the handle and the kernel removes the staging file; ClearDeleteOnClose
        // removes the disposition right before a successful publish.
        const HRESULT arm = DeleteFileByHandle(*outHandle);
        if (FAILED(arm)) {
            ::CloseHandle(*outHandle);
            *outHandle = INVALID_HANDLE_VALUE;
            return arm;
        }
    }
    return S_OK;
}

HRESULT CreateOutFileStreamRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool overwrite,
    hz::IOutStream** outStream, HANDLE* outHandle, bool deleteOnClose)
{
    if (!outStream || !outHandle)
        return E_POINTER;
    *outStream = nullptr;
    *outHandle = INVALID_HANDLE_VALUE;
    if (parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return E_INVALIDARG;
    auto* stream = new (std::nothrow) OutFileStream();
    if (!stream)
        return E_OUTOFMEMORY;
    if (!stream->OpenRelative(parentDirectory, leafName, overwrite)) {
        const NTSTATUS status = stream->LastStatus();
        stream->Release();
        return HResultFromNtStatus(status);
    }
    if (deleteOnClose) {
        const HRESULT arm = DeleteFileByHandle(stream->NativeHandle());
        if (FAILED(arm)) {
            stream->Release();
            return arm;
        }
    }
    *outHandle = stream->NativeHandle();
    *outStream = stream;
    return S_OK;
}

HRESULT CreateTransactionalOutFileStreamRelative(
    HANDLE parentDirectory, const std::wstring& leafName,
    hz::IOutStream** outStream, HANDLE* outHandle)
{
    // Arm delete-on-close through the normal delete disposition at creation: a killed worker
    // closes the handle and the kernel removes the staging file (hz-ext-*.tmp). The commit path
    // clears the disposition with ClearDeleteOnClose right before the handle-relative rename;
    // a failed rename re-arms DeleteFileByHandle via DiscardCurrentTemp.
    return CreateOutFileStreamRelative(
        parentDirectory, leafName, false, outStream, outHandle, /*deleteOnClose=*/true);
}

long OpenLockFileRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool createNew,
    HANDLE* outHandle) noexcept
{
    if (outHandle)
        *outHandle = INVALID_HANDLE_VALUE;
    if (!outHandle || parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return static_cast<NTSTATUS>(0xC000000D); // STATUS_INVALID_PARAMETER
    const ULONG options = kNtFileNonDirectoryFile | kNtFileOpenReparsePoint |
        kNtFileSynchronousIoNonAlert | (createNew ? kNtFileDeleteOnClose : 0);
    const NTSTATUS status = CreateRelative(
        parentDirectory, leafName,
        createNew ? kTransactionalFileAccess : kReadWriteFileAccess,
        0 /* exclusive: serialize against other updaters */,
        createNew ? kNtFileCreate : kNtFileOpen, options,
        createNew ? FILE_ATTRIBUTE_NORMAL : 0, outHandle);
    if (status < 0 && outHandle)
        *outHandle = INVALID_HANDLE_VALUE;
    return status;
}

HRESULT RenameOutFileStreamHandle(
    HANDLE fileHandle, HANDLE parentDirectory, const std::wstring& leafName,
    bool replace, bool flushData)
{
    if (fileHandle == INVALID_HANDLE_VALUE || fileHandle == nullptr ||
        parentDirectory == INVALID_HANDLE_VALUE || parentDirectory == nullptr ||
        leafName.empty() || leafName.find_first_of(L"\\/") != std::wstring::npos)
        return E_INVALIDARG;
    if (flushData && !::FlushFileBuffers(fileHandle))
        return HRESULT_FROM_WIN32(::GetLastError());
    // The destination is expressed as a leaf name relative to the guarded
    // parent directory handle (FILE_RENAME_INFO::RootDirectory). The kernel
    // never re-parses the destination path, so a parent converted in place to
    // a junction cannot redirect the promotion: the rename fails instead.
    const size_t nameChars = leafName.size();
    const size_t infoSize =
        offsetof(FILE_RENAME_INFO, FileName) + (nameChars + 1) * sizeof(wchar_t);
    std::vector<unsigned char> buffer(infoSize, 0);
    auto* info = reinterpret_cast<FILE_RENAME_INFO*>(buffer.data());
    info->Flags = replace ? FILE_RENAME_FLAG_REPLACE_IF_EXISTS : 0;
    info->RootDirectory = parentDirectory;
    info->FileNameLength = static_cast<DWORD>(nameChars * sizeof(wchar_t));
    std::memcpy(info->FileName, leafName.c_str(), (nameChars + 1) * sizeof(wchar_t));
    // SetFileInformationByHandle(FileRenameInfoEx) rejects a non-NULL
    // RootDirectory with ERROR_INVALID_PARAMETER, so issue the rename through
    // NtSetInformationFile directly (the same call the .NET runtime uses for
    // handle-relative moves). FileRenameInformation (10, ReplaceIfExists) is
    // used instead of the Ex variant (65): the SMB redirector rejects a
    // RootDirectory handle with FileRenameInformationEx and
    // STATUS_INVALID_PARAMETER, while the classic form works on local volumes
    // and UNC shares alike.
    static const NtSetInformationFileFn setInformation =
        NtdllProcedure<NtSetInformationFileFn>("NtSetInformationFile");
    if (!setInformation)
        return HRESULT_FROM_WIN32(ERROR_CALL_NOT_IMPLEMENTED);
    NtIoStatusBlock ioStatus{};
    constexpr ULONG kFileRenameInformation = 10;
    const NTSTATUS status = setInformation(
        fileHandle, &ioStatus, buffer.data(), static_cast<ULONG>(buffer.size()),
        kFileRenameInformation);
    if (status < 0)
        return HResultFromNtStatus(status);
    return S_OK;
}

HRESULT DeleteFileByHandle(HANDLE fileHandle) noexcept
{
    if (fileHandle == INVALID_HANDLE_VALUE || fileHandle == nullptr)
        return E_INVALIDARG;
    // Mark the temporary file for deletion on its last handle close. Cleanup
    // never re-resolves a path, so it cannot be redirected by a junction.
    FILE_DISPOSITION_INFO disposition{};
    disposition.DeleteFile = TRUE;
    if (!::SetFileInformationByHandle(
            fileHandle, FileDispositionInfo, &disposition, sizeof(disposition))) {
        const DWORD error = ::GetLastError();
        if (error != ERROR_ACCESS_DENIED)
            return HRESULT_FROM_WIN32(error);
        // A temporary hard link inherits READONLY from its target. Clearing READONLY
        // on the shared inode would modify the target itself, so delete just this
        // link name instead by ignoring the READONLY attribute for the disposition.
        FILE_DISPOSITION_INFO_EX dispositionEx{};
        dispositionEx.Flags = FILE_DISPOSITION_FLAG_DELETE |
                              FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
        if (!::SetFileInformationByHandle(
                fileHandle, FileDispositionInfoEx, &dispositionEx, sizeof(dispositionEx)))
            return HRESULT_FROM_WIN32(::GetLastError());
    }
    return S_OK;
}

HRESULT ClearDeleteOnClose(HANDLE fileHandle)
{
    if (fileHandle == INVALID_HANDLE_VALUE || fileHandle == nullptr)
        return E_INVALIDARG;
    FILE_DISPOSITION_INFO disposition{};
    disposition.DeleteFile = FALSE;
    if (!::SetFileInformationByHandle(
            fileHandle, FileDispositionInfo, &disposition, sizeof(disposition)))
        return HRESULT_FROM_WIN32(::GetLastError());
    return S_OK;
}

HRESULT DeleteRegularFileRelative(
    HANDLE parentDirectory, const std::wstring& leafName) noexcept
{
    if (parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return E_INVALIDARG;
    // Open the exact leaf relative to the guarded parent handle with
    // OBJ_DONT_REPARSE + FILE_OPEN_REPARSE_POINT: reparse points are opened as
    // themselves (never followed) and directories fail the non-directory option.
    HANDLE handle = INVALID_HANDLE_VALUE;
    const NTSTATUS status = CreateRelative(
        parentDirectory, leafName,
        DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        kNtFileOpen, kNtFileNonDirectoryFile | kNtFileOpenReparsePoint |
            kNtFileSynchronousIoNonAlert,
        0, &handle);
    if (status < 0)
        return HResultFromNtStatus(status);
    const HRESULT deleted = DeleteFileByHandle(handle);
    ::CloseHandle(handle);
    return deleted;
}

HRESULT OpenRegularFileRelativeValidated(
    HANDLE parentDirectory, const std::wstring& leafName, ACCESS_MASK access,
    HANDLE* outHandle, ULONG share) noexcept
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    if (parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return E_INVALIDARG;
    // OBJ_DONT_REPARSE (CreateRelative) plus FILE_OPEN_REPARSE_POINT guarantees a
    // link/junction leaf is opened as itself and never followed to its target.
    const NTSTATUS status = CreateRelative(
        parentDirectory, leafName, access,
        share,
        kNtFileOpen, kNtFileNonDirectoryFile | kNtFileOpenReparsePoint |
            kNtFileSynchronousIoNonAlert,
        0, outHandle);
    if (status < 0)
        return HResultFromNtStatus(status);
    FILE_ATTRIBUTE_TAG_INFO tag{};
    if (!::GetFileInformationByHandleEx(
            *outHandle, FileAttributeTagInfo, &tag, sizeof(tag))) {
        const DWORD error = ::GetLastError();
        ::CloseHandle(*outHandle);
        *outHandle = INVALID_HANDLE_VALUE;
        return HRESULT_FROM_WIN32(error);
    }
    if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
        ::CloseHandle(*outHandle);
        *outHandle = INVALID_HANDLE_VALUE;
        return HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
    }
    if ((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
        ::CloseHandle(*outHandle);
        *outHandle = INVALID_HANDLE_VALUE;
        return HRESULT_FROM_WIN32(ERROR_DIRECTORY);
    }
    return S_OK;
}

HRESULT OpenLeafObjectRelative(
    HANDLE parentDirectory, const std::wstring& leafName, ACCESS_MASK access,
    ULONG share, HANDLE* outHandle) noexcept
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    if (parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return E_INVALIDARG;
    // CreateRelative always sets OBJ_DONT_REPARSE. Together with FILE_OPEN_REPARSE_POINT
    // the leaf is opened as itself: a symbolic link/junction becomes an inspectable
    // reparse object and is never resolved to its target. FILE_NON_DIRECTORY_FILE is
    // deliberately absent so directory reparse points (junctions/mount points) can be
    // opened too; the caller decides from FileAttributeTagInfo what it actually got.
    const NTSTATUS status = CreateRelative(
        parentDirectory, leafName, access, share,
        kNtFileOpen, kNtFileOpenReparsePoint | kNtFileSynchronousIoNonAlert,
        0, outHandle);
    if (status < 0) {
        *outHandle = INVALID_HANDLE_VALUE;
        return HResultFromNtStatus(status);
    }
    return S_OK;
}

HRESULT CreateSymbolicLinkHandleRelative(
    HANDLE parentDirectory, const std::wstring& leafName,
    const std::wstring& relativeTarget, HANDLE* outHandle)
{
    if (!outHandle)
        return E_POINTER;
    *outHandle = INVALID_HANDLE_VALUE;
    if (relativeTarget.empty() || relativeTarget.size() > 4000 ||
        relativeTarget.find(L'\0') != std::wstring::npos)
        return E_INVALIDARG;

    // IO_REPARSE_TAG_SYMLINK with SYMLINK_FLAG_RELATIVE. The substitute and print
    // names both carry the normalized relative target; the kernel resolves it
    // against the link's own directory.
    struct alignas(4) SymlinkReparseData
    {
        ULONG ReparseTag;
        USHORT ReparseDataLength;
        USHORT Reserved;
        USHORT SubstituteNameOffset;
        USHORT SubstituteNameLength;
        USHORT PrintNameOffset;
        USHORT PrintNameLength;
        ULONG Flags;
        WCHAR PathBuffer[1];
    };
    static_assert(offsetof(SymlinkReparseData, PathBuffer) == 20,
        "IO_REPARSE_TAG_SYMLINK header layout mismatch");
    const size_t targetChars = relativeTarget.size();
    const size_t oneNameBytes = (targetChars + 1) * sizeof(wchar_t);
    const size_t reparseDataLength = 12 + oneNameBytes * 2;
    if (reparseDataLength > 0xFFF0 || 8 + reparseDataLength > 16384)
        return E_INVALIDARG;
    // Build the reparse buffer before creating the placeholder handle so an
    // allocation failure cannot leak an unpublished temporary link (ENG-05).
    std::vector<unsigned char> buffer(8 + reparseDataLength, 0);
    auto* reparse = reinterpret_cast<SymlinkReparseData*>(buffer.data());
    reparse->ReparseTag = IO_REPARSE_TAG_SYMLINK;
    reparse->ReparseDataLength = static_cast<USHORT>(reparseDataLength);
    reparse->SubstituteNameOffset = 0;
    reparse->SubstituteNameLength = static_cast<USHORT>(targetChars * sizeof(wchar_t));
    reparse->PrintNameOffset = static_cast<USHORT>(oneNameBytes);
    reparse->PrintNameLength = static_cast<USHORT>(targetChars * sizeof(wchar_t));
    reparse->Flags = 1; // SYMLINK_FLAG_RELATIVE
    std::memcpy(reparse->PathBuffer, relativeTarget.c_str(), oneNameBytes);
    std::memcpy(reparse->PathBuffer + targetChars + 1, relativeTarget.c_str(), oneNameBytes);

    HANDLE handle = INVALID_HANDLE_VALUE;
    const HRESULT createHr = CreateOutFileHandleRelative(
        parentDirectory, leafName, /*overwrite=*/false, &handle, FILE_SHARE_READ);
    if (FAILED(createHr))
        return createHr;
    DWORD returned = 0;
    if (!::DeviceIoControl(
            handle, FSCTL_SET_REPARSE_POINT, buffer.data(),
            static_cast<DWORD>(buffer.size()), nullptr, 0, &returned, nullptr)) {
        const DWORD error = ::GetLastError();
        DeleteFileByHandle(handle);
        ::CloseHandle(handle);
        return HRESULT_FROM_WIN32(error ? error : ERROR_GEN_FAILURE);
    }
    *outHandle = handle;
    return S_OK;
}

HRESULT SetHardLinkRelative(
    HANDLE existingFileHandle, HANDLE parentDirectory, const std::wstring& leafName,
    bool replaceIfExists)
{
    if (existingFileHandle == nullptr || existingFileHandle == INVALID_HANDLE_VALUE ||
        parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty() || leafName.size() > 0x7FFE ||
        leafName.find_first_of(L"\\/") != std::wstring::npos)
        return E_INVALIDARG;
    // NT FILE_LINK_INFORMATION (class 11) has no public user-mode wrapper; the
    // layout is stable on x64 (BOOLEAN, padding, HANDLE, ULONG, WCHAR[]).
    struct FileLinkInformation
    {
        BOOLEAN ReplaceIfExists;
        HANDLE RootDirectory;
        ULONG FileNameLength;
        WCHAR FileName[1];
    };
    static_assert(offsetof(FileLinkInformation, FileName) == 20,
        "FILE_LINK_INFORMATION layout mismatch");
    const size_t nameChars = leafName.size();
    const size_t infoSize =
        offsetof(FileLinkInformation, FileName) + (nameChars + 1) * sizeof(wchar_t);
    std::vector<unsigned char> buffer(infoSize, 0);
    auto* info = reinterpret_cast<FileLinkInformation*>(buffer.data());
    info->ReplaceIfExists = replaceIfExists ? TRUE : FALSE;
    info->RootDirectory = parentDirectory;
    info->FileNameLength = static_cast<ULONG>(nameChars * sizeof(wchar_t));
    std::memcpy(info->FileName, leafName.c_str(), (nameChars + 1) * sizeof(wchar_t));
    static const NtSetInformationFileFn setInformation =
        NtdllProcedure<NtSetInformationFileFn>("NtSetInformationFile");
    if (!setInformation)
        return HRESULT_FROM_WIN32(ERROR_CALL_NOT_IMPLEMENTED);
    NtIoStatusBlock ioStatus{};
    constexpr ULONG kFileLinkInformation = 11;
    const NTSTATUS status = setInformation(
        existingFileHandle, &ioStatus, buffer.data(), static_cast<ULONG>(buffer.size()),
        kFileLinkInformation);
    if (status < 0)
        return HResultFromNtStatus(status);
    return S_OK;
}

HRESULT SetReadOnlyAttributeRelative(
    HANDLE parentDirectory, const std::wstring& leafName, bool readOnly,
    bool* outChanged) noexcept
{
    if (!outChanged)
        return E_POINTER;
    *outChanged = false;
    if (parentDirectory == nullptr || parentDirectory == INVALID_HANDLE_VALUE ||
        leafName.empty())
        return E_INVALIDARG;
    // Attribute-only rights. FILE_SHARE_DELETE lets the caller replace the file
    // right after this handle is closed. CreateRelative always sets
    // OBJ_DONT_REPARSE and this open adds FILE_OPEN_REPARSE_POINT, so a symbolic
    // link or junction leaf is never followed: reparse points are rejected
    // below without their attributes being touched.
    constexpr ACCESS_MASK kAccess =
        FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | SYNCHRONIZE;
    HANDLE handle = INVALID_HANDLE_VALUE;
    const NTSTATUS status = CreateRelative(
        parentDirectory, leafName, kAccess,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        kNtFileOpen, kNtFileOpenReparsePoint | kNtFileSynchronousIoNonAlert,
        0, &handle);
    if (status < 0)
        return HResultFromNtStatus(status);
    HRESULT result = S_OK;
    FILE_ATTRIBUTE_TAG_INFO tag{};
    FILE_STANDARD_INFO standard{};
    if (!::GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, sizeof(tag))) {
        result = HRESULT_FROM_WIN32(::GetLastError());
    } else if ((tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
        result = HRESULT_FROM_WIN32(ERROR_CANT_ACCESS_FILE);
    } else if ((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
        result = HRESULT_FROM_WIN32(ERROR_DIRECTORY);
    } else if (!::GetFileInformationByHandleEx(handle, FileStandardInfo, &standard, sizeof(standard))) {
        result = HRESULT_FROM_WIN32(::GetLastError());
    } else if (standard.Directory || standard.NumberOfLinks != 1) {
        // READONLY is an attribute of the inode, not of one name: clearing it on a
        // hard-linked file would silently change every other link (SEC-03). Only an
        // object that is demonstrably exclusive may have its attribute toggled here.
        result = HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION);
    } else if (((tag.FileAttributes & FILE_ATTRIBUTE_READONLY) != 0) != readOnly) {
        FILE_BASIC_INFO basic{};
        if (!::GetFileInformationByHandleEx(handle, FileBasicInfo, &basic, sizeof(basic))) {
            result = HRESULT_FROM_WIN32(::GetLastError());
        } else {
            DWORD attributes = tag.FileAttributes & ~static_cast<DWORD>(FILE_ATTRIBUTE_READONLY);
            if (readOnly)
                attributes |= FILE_ATTRIBUTE_READONLY;
            if (attributes == 0)
                attributes = FILE_ATTRIBUTE_NORMAL;
            basic.FileAttributes = attributes;
            if (!::SetFileInformationByHandle(handle, FileBasicInfo, &basic, sizeof(basic)))
                result = HRESULT_FROM_WIN32(::GetLastError());
            else
                *outChanged = true;
        }
    }
    ::CloseHandle(handle);
    return result;
}

std::wstring hz::FoldUnicodeCase(const std::wstring& value)
{
    if (value.empty())
        return {};
    // NTFS compares names with its 16-bit $UpCase table: only BMP code units are
    // folded; surrogate code units (astral characters) are compared verbatim.
    // LCMapStringEx's invariant uppercase mapping also knows astral case pairs
    // (e.g. Deseret U+10428 -> U+10400), which would merge names NTFS keeps
    // distinct. Fold runs of BMP code units and copy surrogate code units
    // (0xD800..0xDFFF) unchanged.
    auto isSurrogate = [](wchar_t c) noexcept {
        return c >= 0xD800 && c <= 0xDFFF;
    };
    auto foldRun = [](const wchar_t* text, size_t length, std::wstring* out) {
        if (length == 0)
            return;
        if (length <= static_cast<size_t>(INT_MAX)) {
            const int count = static_cast<int>(length);
            // LOCALE_NAME_INVARIANT uses the locale-independent simple uppercase
            // table (e.g. 'ä' -> 'Ä', Cyrillic/Greek letters fold as well).
            const int required = ::LCMapStringEx(
                LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE, text, count,
                nullptr, 0, nullptr, nullptr, 0);
            if (required == count) {
                std::wstring folded(static_cast<size_t>(required), L'\0');
                const int written = ::LCMapStringEx(
                    LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE, text, count,
                    folded.data(), required, nullptr, nullptr, 0);
                if (written == count) {
                    out->append(folded);
                    return;
                }
            }
        }
        // Length-changing (or failed) mapping: NTFS's table is strictly 1:1 per
        // UTF-16 code unit, so fold each BMP code unit individually and keep the
        // original code unit whenever the mapping would change its length.
        for (size_t i = 0; i < length; ++i) {
            wchar_t mapped = text[i];
            wchar_t buffer[8]{};
            const int one = ::LCMapStringEx(
                LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE, text + i, 1,
                buffer, static_cast<int>(_countof(buffer)), nullptr, nullptr, 0);
            if (one == 1)
                mapped = buffer[0];
            out->push_back(mapped);
        }
    };

    std::wstring folded;
    folded.reserve(value.size());
    size_t i = 0;
    while (i < value.size()) {
        if (isSurrogate(value[i])) {
            folded.push_back(value[i]);
            ++i;
            continue;
        }
        size_t end = i + 1;
        while (end < value.size() && !isSurrogate(value[end]))
            ++end;
        foldRun(value.c_str() + i, end - i, &folded);
        i = end;
    }
    return folded;
}

bool hz::GenerateRandomHex(std::wstring* out, size_t hexDigits)
{
    if (!out || hexDigits == 0 || (hexDigits % 2) != 0)
        return false;
    out->clear();
    std::vector<unsigned char> bytes(hexDigits / 2);
    const NTSTATUS status = ::BCryptGenRandom(
        nullptr, bytes.data(), static_cast<ULONG>(bytes.size()),
        BCRYPT_USE_SYSTEM_PREFERRED_RNG);
    if (status != 0)
        return false;
    static constexpr wchar_t kHex[] = L"0123456789abcdef";
    out->reserve(hexDigits);
    for (unsigned char value : bytes) {
        out->push_back(kHex[value >> 4]);
        out->push_back(kHex[value & 0x0F]);
    }
    return true;
}

bool hz::IsReservedWindowsDeviceName(const std::wstring& segment)
{
    const size_t dot = segment.find(L'.');
    const std::wstring stem = (dot == std::wstring::npos) ? segment : segment.substr(0, dot);
    std::wstring base = stem;
    while (!base.empty() && base.back() == L' ')
        base.pop_back();
    if (base.size() == 3) {
        if (_wcsicmp(base.c_str(), L"CON") == 0 ||
            _wcsicmp(base.c_str(), L"PRN") == 0 ||
            _wcsicmp(base.c_str(), L"AUX") == 0 ||
            _wcsicmp(base.c_str(), L"NUL") == 0)
            return true;
    } else if (base.size() == 6 &&
               (_wcsicmp(base.c_str(), L"CONIN$") == 0 ||
                _wcsicmp(base.c_str(), L"CLOCK$") == 0)) {
        return true;
    } else if (base.size() == 7 && _wcsicmp(base.c_str(), L"CONOUT$") == 0) {
        return true;
    } else if (base.size() == 4) {
        const wchar_t last = base[3];
        if ((last >= L'1' && last <= L'9') || last == 0x00B9 || last == 0x00B2 || last == 0x00B3) {
            if (_wcsnicmp(base.c_str(), L"COM", 3) == 0 ||
                _wcsnicmp(base.c_str(), L"LPT", 3) == 0)
                return true;
        }
    }
    return false;
}

bool hz::ValidateArchivePathSegment(const std::wstring& segment, const wchar_t** outReason)
{
    auto fail = [&](const wchar_t* reason) {
        if (outReason)
            *outReason = reason;
        return false;
    };
    if (segment.empty())
        return fail(L"empty path segment");
    if (segment == L"." || segment == L"..")
        return fail(L"relative path segment");
    if (segment.back() == L'.' || segment.back() == L' ')
        return fail(L"segment ends with a dot or a space");
    for (wchar_t c : segment) {
        if (c < 0x20)
            return fail(L"control character in segment");
        if (c == L':')
            return fail(L"alternate data stream separator");
        if (c == L'<' || c == L'>' || c == L'"' || c == L'|')
            return fail(L"invalid Windows filename character");
        if (c == L'?' || c == L'*')
            return fail(L"wildcard in segment");
    }
    if (IsReservedWindowsDeviceName(segment))
        return fail(L"reserved Windows device name");
    if (outReason)
        *outReason = nullptr;
    return true;
}

bool hz::ValidateStrictArchiveRelativePath(const std::wstring& path, std::wstring* outReason)
{
    auto fail = [&](const wchar_t* reason) {
        if (outReason)
            *outReason = reason;
        return false;
    };
    if (path.empty())
        return fail(L"path is empty");
    if (path.front() == L'/' || path.front() == L'\\')
        return fail(L"path is absolute");
    size_t start = 0;
    while (start <= path.size()) {
        size_t end = path.find_first_of(L"/\\", start);
        if (end == std::wstring::npos)
            end = path.size();
        const std::wstring part = path.substr(start, end - start);
        const wchar_t* reason = nullptr;
        if (!ValidateArchivePathSegment(part, &reason))
            return fail(reason);
        if (end == path.size())
            break;
        start = end + 1;
    }
    if (outReason)
        outReason->clear();
    return true;
}

namespace {

class MultiVolumeStream final : public hz::IInStream
{
public:
    MultiVolumeStream(
        std::vector<hz::ComPtr<hz::IInStream>> parts,
        std::vector<uint64_t> starts,
        std::vector<uint64_t> sizes,
        uint64_t totalSize)
        : parts_(std::move(parts)), starts_(std::move(starts)), sizes_(std::move(sizes)),
          totalSize_(totalSize) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override
    {
        if (!ppvObject)
            return E_POINTER;
        *ppvObject = nullptr;
        if (hz::IsIid(riid, IID_IUnknown) ||
            hz::IsIid(riid, hz::iid::ISequentialInStream) ||
            hz::IsIid(riid, hz::iid::IInStream)) {
            *ppvObject = static_cast<hz::IInStream*>(this);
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

    HRESULT STDMETHODCALLTYPE Read(
        void* data, UInt32 size, UInt32* processedSize) override
    {
        if (processedSize)
            *processedSize = 0;
        if (!data && size != 0)
            return E_POINTER;
        if (size == 0)
            return S_OK;
        uint32_t done = 0;
        while (size > 0 && position_ < totalSize_) {
            const auto upper = std::upper_bound(starts_.begin(), starts_.end(), position_);
            if (upper == starts_.begin())
                break;
            const size_t partIndex = static_cast<size_t>((upper - starts_.begin()) - 1);
            if (partIndex >= parts_.size() || position_ >= starts_[partIndex] + sizes_[partIndex])
                break;
            const uint64_t local = position_ - starts_[partIndex];
            const uint64_t available = std::min<uint64_t>(
                sizes_[partIndex] - local, static_cast<uint64_t>(size));
            HRESULT hr = parts_[partIndex]->Seek(
                static_cast<Int64>(local), 0 /* FILE_BEGIN */, nullptr);
            if (FAILED(hr)) {
                if (processedSize)
                    *processedSize = done;
                return hr;
            }
            UInt32 got = 0;
            hr = parts_[partIndex]->Read(
                static_cast<unsigned char*>(data) + done,
                static_cast<UInt32>(available), &got);
            if (FAILED(hr)) {
                if (processedSize)
                    *processedSize = done;
                return hr;
            }
            if (got == 0)
                break;
            done += got;
            position_ += got;
            size -= got;
        }
        if (processedSize)
            *processedSize = done;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Seek(
        Int64 offset, UInt32 seekOrigin, UInt64* newPosition) override
    {
        __int64 base = 0;
        switch (seekOrigin) {
        case 0: base = 0; break;
        case 1: base = static_cast<__int64>(position_); break;
        case 2: base = static_cast<__int64>(totalSize_); break;
        default: return STG_E_INVALIDFUNCTION;
        }
        if (offset > 0 && base > INT64_MAX - offset)
            return E_INVALIDARG;
        const __int64 target = base + offset;
        if (target < 0)
            return HRESULT_FROM_WIN32(ERROR_NEGATIVE_SEEK);
        position_ = static_cast<uint64_t>(target);
        if (newPosition)
            *newPosition = position_;
        return S_OK;
    }

private:
    std::atomic<ULONG> refs_{1};
    std::vector<hz::ComPtr<hz::IInStream>> parts_;
    std::vector<uint64_t> starts_;
    std::vector<uint64_t> sizes_;
    uint64_t totalSize_ = 0;
    uint64_t position_ = 0;
};

} // namespace

HRESULT OpenVolumeSetStream(const std::wstring& baseArchivePath, hz::IInStream** outStream)
{
    if (!outStream)
        return E_POINTER;
    *outStream = nullptr;
    const std::wstring base = GetFullPathString(baseArchivePath);
    if (base.empty()) {
        const DWORD error = ::GetLastError();
        return HRESULT_FROM_WIN32(error ? error : ERROR_INVALID_NAME);
    }

    std::vector<hz::ComPtr<hz::IInStream>> parts;
    std::vector<uint64_t> starts;
    std::vector<uint64_t> sizes;
    uint64_t total = 0;
    for (int index = 1; index <= 9999; ++index) {
        wchar_t suffix[16]{};
        swprintf_s(suffix, L".%03d", index);
        const std::wstring volumePath = base + suffix;
        if (::GetFileAttributesW(ToExtendedPath(volumePath).c_str()) == INVALID_FILE_ATTRIBUTES) {
            if (index == 1)
                return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
            for (int later = index + 1; later <= 9999; ++later) {
                wchar_t laterSuffix[16]{};
                swprintf_s(laterSuffix, L".%03d", later);
                if (::GetFileAttributesW(ToExtendedPath(base + laterSuffix).c_str()) != INVALID_FILE_ATTRIBUTES)
                    return HRESULT_FROM_WIN32(ERROR_FILE_CORRUPT);
            }
            break;
        }
        hz::ComPtr<hz::IInStream> part;
        HRESULT hr = OpenInFileStream(volumePath, true, part.put());
        if (FAILED(hr))
            return hr;
        UInt64 size = 0;
        hr = part->Seek(0, 2 /* FILE_END */, &size);
        if (FAILED(hr))
            return hr;
        if (size == 0) {
            // A zero-byte middle part contributes no bytes; skipping it avoids duplicate
            // offsets in starts_ that used to look like EOF before later volumes.
            continue;
        }
        if (total > UINT64_MAX - size)
            return HRESULT_FROM_WIN32(ERROR_ARITHMETIC_OVERFLOW);
        starts.push_back(total);
        sizes.push_back(size);
        total += size;
        parts.push_back(std::move(part));
    }
    if (parts.empty())
        return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
    auto* stream = new (std::nothrow) MultiVolumeStream(
        std::move(parts), std::move(starts), std::move(sizes), total);
    if (!stream)
        return E_OUTOFMEMORY;
    *outStream = stream;
    return S_OK;
}
