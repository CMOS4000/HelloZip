#include "internal.h"

#include <algorithm>
#include <new>

namespace {

std::wstring ToBackslashes(std::wstring value)
{
    std::replace(value.begin(), value.end(), L'/', L'\\');
    return value;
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

    bool Open(const std::wstring& path, bool overwrite, bool transactional = false)
    {
        const std::wstring extended = ToExtendedPath(path);
        DWORD access = GENERIC_WRITE | GENERIC_READ;
        DWORD share = FILE_SHARE_READ;
        if (transactional) {
            // Extraction keeps this handle open until the verified temp file has
            // been renamed through the handle itself. DELETE access is required
            // for SetFileInformationByHandle(FileRenameInfo); excluding
            // FILE_SHARE_DELETE keeps other processes from replacing the temp file.
            access |= DELETE;
            share |= FILE_SHARE_WRITE;
        }
        handle_ = ::CreateFileW(
            extended.c_str(), access,
            share, nullptr, overwrite ? CREATE_ALWAYS : CREATE_NEW,
            FILE_ATTRIBUTE_NORMAL, nullptr);
        return handle_ != INVALID_HANDLE_VALUE;
    }

    HANDLE NativeHandle() const noexcept { return handle_; }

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
};

} // namespace

std::wstring GetFullPathString(const std::wstring& path)
{
    if (path.empty())
        return {};
    const DWORD needed = ::GetFullPathNameW(path.c_str(), 0, nullptr, nullptr);
    if (needed == 0)
        return {};
    std::vector<wchar_t> buffer(static_cast<size_t>(needed) + 1);
    const DWORD written = ::GetFullPathNameW(
        path.c_str(), static_cast<DWORD>(buffer.size()), buffer.data(), nullptr);
    if (written == 0 || written >= buffer.size())
        return {};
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
    if (absolute.empty())
        return HRESULT_FROM_WIN32(::GetLastError());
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

HRESULT CreateOutFileStream(
    const std::wstring& path, bool overwrite, hz::IOutStream** outStream)
{
    if (!outStream)
        return E_POINTER;
    *outStream = nullptr;
    const std::wstring absolute = GetFullPathString(path);
    if (absolute.empty())
        return HRESULT_FROM_WIN32(::GetLastError());
    auto* stream = new (std::nothrow) OutFileStream();
    if (!stream)
        return E_OUTOFMEMORY;
    if (!stream->Open(absolute, overwrite)) {
        const DWORD error = ::GetLastError();
        stream->Release();
        return HRESULT_FROM_WIN32(error);
    }
    *outStream = stream;
    return S_OK;
}

HRESULT CreateTransactionalOutFileStream(
    const std::wstring& path, hz::IOutStream** outStream, HANDLE* outHandle)
{
    if (!outStream || !outHandle)
        return E_POINTER;
    *outStream = nullptr;
    *outHandle = INVALID_HANDLE_VALUE;
    const std::wstring absolute = GetFullPathString(path);
    if (absolute.empty())
        return HRESULT_FROM_WIN32(::GetLastError());
    auto* stream = new (std::nothrow) OutFileStream();
    if (!stream)
        return E_OUTOFMEMORY;
    if (!stream->Open(absolute, false, true)) {
        const DWORD error = ::GetLastError();
        stream->Release();
        return HRESULT_FROM_WIN32(error);
    }
    *outHandle = stream->NativeHandle();
    *outStream = stream;
    return S_OK;
}

HRESULT RenameOutFileStreamHandle(
    HANDLE fileHandle, const std::wstring& targetPath, bool replace) noexcept
{
    if (fileHandle == INVALID_HANDLE_VALUE || targetPath.empty())
        return E_INVALIDARG;
    if (!::FlushFileBuffers(fileHandle))
        return HRESULT_FROM_WIN32(::GetLastError());
    const std::wstring extendedTarget = ToExtendedPath(targetPath);
    const size_t nameChars = extendedTarget.size();
    const size_t infoSize =
        offsetof(FILE_RENAME_INFO, FileName) + (nameChars + 1) * sizeof(wchar_t);
    std::vector<unsigned char> buffer(infoSize, 0);
    auto* info = reinterpret_cast<FILE_RENAME_INFO*>(buffer.data());
    info->Flags = replace ? FILE_RENAME_FLAG_REPLACE_IF_EXISTS : 0;
    info->RootDirectory = nullptr;
    info->FileNameLength = static_cast<DWORD>(nameChars * sizeof(wchar_t));
    std::memcpy(info->FileName, extendedTarget.c_str(), (nameChars + 1) * sizeof(wchar_t));
    if (!::SetFileInformationByHandle(
            fileHandle, FileRenameInfoEx, info, static_cast<DWORD>(buffer.size())))
        return HRESULT_FROM_WIN32(::GetLastError());
    return S_OK;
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
    if (base.empty())
        return HRESULT_FROM_WIN32(::GetLastError());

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
