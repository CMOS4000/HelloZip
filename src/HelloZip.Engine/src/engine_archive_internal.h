#pragma once

#include "internal.h"

#include <string>
#include <vector>

constexpr PROPID kPidPath = 3;
constexpr PROPID kPidName = 4;
constexpr PROPID kPidIsDir = 6;
constexpr PROPID kPidSize = 7;
constexpr PROPID kPidPackSize = 8;
constexpr PROPID kPidAttrib = 9;
constexpr PROPID kPidCTime = 10;
constexpr PROPID kPidATime = 11;
constexpr PROPID kPidMTime = 12;
constexpr PROPID kPidEncrypted = 15;
constexpr PROPID kPidCRC = 19;
constexpr PROPID kPidIsAnti = 21;
// 7-Zip 26.x property ids used by the TAR handler for link entries (VT_BSTR targets).
constexpr PROPID kPidSymLink = 54;
constexpr PROPID kPidHardLink = 90;

// Resource limits and buffer sizes shared across the engine live in internal.h.

// ---- Common helpers (engine_archive.cpp) ----
std::wstring Lower(std::wstring value);
std::wstring ParentDirectory(const std::wstring& fullPath);
std::wstring LeafName(const std::wstring& fullPath);
bool FileExistsAt(const std::wstring& fullPath, WIN32_FILE_ATTRIBUTE_DATA* data);

// ---- Path rules (engine_path_rules.cpp) ----
bool EqualsNoCase(const std::wstring& a, const std::wstring& b);
bool ComputeSingleTopFolder(HZ_Archive* archive);
bool SanitizeEntryPath(
    const std::wstring& raw, bool stripSingleFolder, bool isSingleFolder,
    std::wstring* outRelative, bool* outSkipped);
HRESULT ValidateTestPathTree(
    HZ_Archive* archive, const std::vector<uint32_t>& selected,
    bool stripSingleFolder, bool singleFolder);
std::wstring SynthesizeFallbackEntryName(const HZ_Archive* archive);
