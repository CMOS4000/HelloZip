#include "internal.h"

#include <array>
#include <bcrypt.h>
#include <cwchar>
#include <new>
#include <vector>

namespace {

const std::array<uint32_t, 256>& Crc32Table()
{
    static const std::array<uint32_t, 256> table = [] {
        std::array<uint32_t, 256> result{};
        for (uint32_t i = 0; i < 256; ++i) {
            uint32_t value = i;
            for (int bit = 0; bit < 8; ++bit)
                value = (value & 1u) ? ((value >> 1) ^ 0xEDB88320u) : (value >> 1);
            result[i] = value;
        }
        return result;
    }();
    return table;
}

const std::array<uint64_t, 256>& Crc64Table()
{
    static const std::array<uint64_t, 256> table = [] {
        std::array<uint64_t, 256> result{};
        for (uint64_t i = 0; i < 256; ++i) {
            uint64_t value = i;
            for (int bit = 0; bit < 8; ++bit)
                value = (value & 1ull) ? ((value >> 1) ^ 0xC96C5795D7870F42ull) : (value >> 1);
            result[i] = value;
        }
        return result;
    }();
    return table;
}

HRESULT WriteHex(
    HZ_Engine* engine, const unsigned char* digest, size_t digestLength,
    wchar_t* outHex, uint32_t maxChars)
{
    const size_t required = digestLength * 2 + 1;
    if (!outHex || maxChars < required) {
        return FailEngine(
            engine, E_INVALIDARG,
            L"Hash output buffer is too small (requires %zu wchar_t)", required);
    }
    static constexpr wchar_t kHex[] = L"0123456789abcdef";
    for (size_t i = 0; i < digestLength; ++i) {
        outHex[i * 2] = kHex[digest[i] >> 4];
        outHex[i * 2 + 1] = kHex[digest[i] & 0x0F];
    }
    outHex[digestLength * 2] = L'\0';
    return S_OK;
}

HRESULT ComputeBcryptHash(
    HZ_Engine* engine, HANDLE file, LPCWSTR algorithmId, bool sha256,
    std::vector<unsigned char>* digest)
{
    BCRYPT_ALG_HANDLE algorithm = nullptr;
    BCRYPT_HASH_HANDLE hash = nullptr;
    DWORD objectLength = 0;
    DWORD digestLength = 0;
    DWORD resultLength = 0;
    std::vector<unsigned char> object;
    NTSTATUS status = BCryptOpenAlgorithmProvider(&algorithm, algorithmId, nullptr, 0);
    if (status >= 0) {
        status = BCryptGetProperty(
            algorithm, BCRYPT_OBJECT_LENGTH,
            reinterpret_cast<PUCHAR>(&objectLength), sizeof(objectLength), &resultLength, 0);
    }
    if (status >= 0) {
        status = BCryptGetProperty(
            algorithm, BCRYPT_HASH_LENGTH,
            reinterpret_cast<PUCHAR>(&digestLength), sizeof(digestLength), &resultLength, 0);
    }
    if (status >= 0) {
        object.resize(objectLength);
        digest->resize(digestLength);
        status = BCryptCreateHash(
            algorithm, &hash, object.data(), objectLength, nullptr, 0, 0);
    }
    std::vector<unsigned char> buffer(1u << 20);
    while (status >= 0) {
        DWORD read = 0;
        if (!::ReadFile(file, buffer.data(), static_cast<DWORD>(buffer.size()), &read, nullptr)) {
            const DWORD error = ::GetLastError();
            if (hash)
                BCryptDestroyHash(hash);
            if (algorithm)
                BCryptCloseAlgorithmProvider(algorithm, 0);
            return FailEngine(
                engine, HRESULT_FROM_WIN32(error),
                L"Reading file for %s hash failed: %s",
                sha256 ? L"SHA-256" : L"SHA-1", FormatLastWin32Error(error).c_str());
        }
        if (read == 0)
            break;
        status = BCryptHashData(hash, buffer.data(), read, 0);
    }
    if (status >= 0)
        status = BCryptFinishHash(hash, digest->data(), digestLength, 0);
    if (hash)
        BCryptDestroyHash(hash);
    if (algorithm)
        BCryptCloseAlgorithmProvider(algorithm, 0);
    if (status < 0) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(ERROR_GEN_FAILURE),
            L"BCrypt %s hashing failed (NTSTATUS 0x%08lX)",
            sha256 ? L"SHA-256" : L"SHA-1", static_cast<unsigned long>(status));
    }
    return S_OK;
}

} // namespace

extern "C" {

int32_t HZ_ComputeFileHash(
    HZ_Engine* engine, const wchar_t* filePath, HZ_HashAlgorithm algorithm,
    wchar_t* outHex, uint32_t maxChars)
{
    if (!engine || !filePath || !filePath[0] || !outHex || maxChars == 0)
        return E_INVALIDARG;
    outHex[0] = L'\0';
    const std::wstring absolute = GetFullPathString(filePath);
    if (absolute.empty()) {
        return FailEngine(
            engine, HRESULT_FROM_WIN32(::GetLastError()),
            L"Could not resolve hash input path '%s'", filePath);
    }
    HANDLE file = ::CreateFileW(
        ToExtendedPath(absolute).c_str(), GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        const DWORD error = ::GetLastError();
        return FailEngine(
            engine, HRESULT_FROM_WIN32(error),
            L"Could not open file for hashing '%s': %s", absolute.c_str(),
            FormatLastWin32Error(error).c_str());
    }

    HRESULT hr = E_INVALIDARG;
    if (algorithm == HZ_HASH_CRC32 || algorithm == HZ_HASH_CRC64) {
        hr = S_OK;
        std::vector<unsigned char> buffer(1u << 20);
        uint32_t crc32 = 0xFFFFFFFFu;
        uint64_t crc64 = UINT64_MAX;
        const auto& table32 = Crc32Table();
        const auto& table64 = Crc64Table();
        for (;;) {
            DWORD read = 0;
            if (!::ReadFile(file, buffer.data(), static_cast<DWORD>(buffer.size()), &read, nullptr)) {
                const DWORD error = ::GetLastError();
                hr = FailEngine(
                    engine, HRESULT_FROM_WIN32(error),
                    L"Reading file for CRC failed: %s", FormatLastWin32Error(error).c_str());
                break;
            }
            if (read == 0)
                break;
            if (algorithm == HZ_HASH_CRC32) {
                for (DWORD i = 0; i < read; ++i)
                    crc32 = (crc32 >> 8) ^ table32[(crc32 ^ buffer[i]) & 0xFF];
            } else {
                for (DWORD i = 0; i < read; ++i)
                    crc64 = (crc64 >> 8) ^ table64[(crc64 ^ buffer[i]) & 0xFF];
            }
        }
        if (SUCCEEDED(hr)) {
            wchar_t bufferHex[32]{};
            if (algorithm == HZ_HASH_CRC32)
                swprintf_s(bufferHex, L"%08x", crc32 ^ 0xFFFFFFFFu);
            else
                swprintf_s(bufferHex, L"%016llx", static_cast<unsigned long long>(crc64 ^ UINT64_MAX));
            const size_t length = std::wcslen(bufferHex);
            if (maxChars < length + 1) {
                hr = FailEngine(
                    engine, E_INVALIDARG,
                    L"Hash output buffer is too small (requires %zu wchar_t)", length + 1);
            } else {
                std::wmemcpy(outHex, bufferHex, length + 1);
                hr = S_OK;
            }
        }
    } else if (algorithm == HZ_HASH_SHA1 || algorithm == HZ_HASH_SHA256) {
        std::vector<unsigned char> digest;
        hr = ComputeBcryptHash(
            engine, file, algorithm == HZ_HASH_SHA256 ? BCRYPT_SHA256_ALGORITHM : BCRYPT_SHA1_ALGORITHM,
            algorithm == HZ_HASH_SHA256, &digest);
        if (SUCCEEDED(hr))
            hr = WriteHex(engine, digest.data(), digest.size(), outHex, maxChars);
    } else {
        hr = FailEngine(engine, E_INVALIDARG, L"Unknown hash algorithm id %d", static_cast<int>(algorithm));
    }
    ::CloseHandle(file);
    return hr;
}

} // extern "C"
