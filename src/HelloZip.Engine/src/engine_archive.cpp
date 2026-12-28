#include "internal.h"
#include "engine_archive_internal.h"

#include <cwchar>
#include <cwctype>

namespace {

bool SplitAbsolutePathComponentsImpl(
    const std::wstring& fullPath, std::wstring* outRoot,
    std::vector<std::wstring>* outParts)
{
    if (!outRoot || !outParts)
        return false;
    outRoot->clear();
    outParts->clear();
    std::wstring path = fullPath;
    if (path.rfind(L"\\\\?\\UNC\\", 0) == 0)
        path = L"\\\\" + path.substr(8);
    else if (path.rfind(L"\\\\?\\", 0) == 0)
        path = path.substr(4);
    if (path.size() >= 3 && path[1] == L':' && path[2] == L'\\') {
        const wchar_t drive = path[0];
        if (!((drive >= L'A' && drive <= L'Z') || (drive >= L'a' && drive <= L'z')))
            return false;
        *outRoot = path.substr(0, 3);
        path.erase(0, 3);
    } else if (path.rfind(L"\\\\", 0) == 0) {
        const size_t serverEnd = path.find(L'\\', 2);
        if (serverEnd == std::wstring::npos)
            return false;
        const size_t shareEnd = path.find(L'\\', serverEnd + 1);
        if (shareEnd == std::wstring::npos) {
            *outRoot = path + L"\\";
            path.clear();
        } else {
            *outRoot = path.substr(0, shareEnd + 1);
            path.erase(0, shareEnd + 1);
        }
    } else {
        return false;
    }
    size_t start = 0;
    while (start < path.size()) {
        size_t slash = path.find_first_of(L"\\/", start);
        if (slash == std::wstring::npos)
            slash = path.size();
        std::wstring part = path.substr(start, slash - start);
        if (!part.empty()) {
            if (part == L"." || part == L"..")
                return false;
            outParts->push_back(std::move(part));
        }
        if (slash == path.size())
            break;
        start = slash + 1;
    }
    return true;
}

} // namespace

std::wstring Lower(std::wstring value)
{
    for (auto& c : value)
        c = static_cast<wchar_t>(std::towlower(c));
    return value;
}

std::wstring ParentDirectory(const std::wstring& fullPath)
{
    const size_t slash = fullPath.find_last_of(L'\\');
    if (slash == std::wstring::npos)
        return {};
    if (slash == 2 && fullPath.size() >= 3 && fullPath[1] == L':')
        return fullPath.substr(0, 3);
    // Extended drive root: the last separator is the root separator of "\\?\X:\...",
    // so the parent of "\\?\X:\file" is the 7-character root "\\?\X:\" (ENG-01).
    if (slash == 6 && fullPath.size() >= 7 && fullPath.rfind(L"\\\\?\\", 0) == 0 &&
        ((fullPath[4] >= L'A' && fullPath[4] <= L'Z') ||
         (fullPath[4] >= L'a' && fullPath[4] <= L'z')) &&
        fullPath[5] == L':' && fullPath[6] == L'\\')
        return fullPath.substr(0, 7);
    return fullPath.substr(0, slash);
}

std::wstring LeafName(const std::wstring& fullPath)
{
    const size_t slash = fullPath.find_last_of(L"\\/");
    return slash == std::wstring::npos ? fullPath : fullPath.substr(slash + 1);
}

bool FileExistsAt(const std::wstring& fullPath, WIN32_FILE_ATTRIBUTE_DATA* data)
{
    WIN32_FILE_ATTRIBUTE_DATA local{};
    WIN32_FILE_ATTRIBUTE_DATA* out = data ? data : &local;
    if (!::GetFileAttributesExW(
            ToExtendedPath(fullPath).c_str(), GetFileExInfoStandard, out))
        return false;
    return true;
}

HRESULT PollControl(const HZ_Control* control)
{
    if (!control)
        return S_OK;
    for (;;) {
        if (control->cancelFlag && *control->cancelFlag != 0)
            return E_ABORT;
        if (!control->pauseFlag || *control->pauseFlag == 0)
            return S_OK;
        ::Sleep(15);
    }
}

HRESULT PasswordFromCallback(
    HZ_PasswordCallback callback, void* userData, BSTR* outPassword)
{
    if (!outPassword)
        return E_POINTER;
    *outPassword = nullptr;
    if (!callback)
        return E_ABORT;
    wchar_t buffer[kMaxPasswordChars]{};
    const int32_t result = callback(userData, buffer, kMaxPasswordChars);
    if (result != 1) {
        ::SecureZeroMemory(buffer, sizeof(buffer));
        return E_ABORT;
    }
    buffer[kMaxPasswordChars - 1] = L'\0';
    const size_t length = std::wcslen(buffer);
    // The buffer is zeroed before the callback and a well-formed callback writes exactly one
    // terminator; any non-zero unit after the first NUL means the host supplied a password with
    // an embedded NUL, which wcslen would otherwise silently truncate. Reject it explicitly.
    for (size_t i = length + 1; i < kMaxPasswordChars; ++i) {
        if (buffer[i] != L'\0') {
            ::SecureZeroMemory(buffer, sizeof(buffer));
            return E_INVALIDARG;
        }
    }
    *outPassword = SysAllocStringLen(buffer, static_cast<UINT>(length));
    ::SecureZeroMemory(buffer, sizeof(buffer));
    return *outPassword ? S_OK : E_OUTOFMEMORY;
}

bool SplitAbsolutePathComponents(
    const std::wstring& fullPath, std::wstring* outRoot,
    std::vector<std::wstring>* outParts)
{
    return SplitAbsolutePathComponentsImpl(fullPath, outRoot, outParts);
}
