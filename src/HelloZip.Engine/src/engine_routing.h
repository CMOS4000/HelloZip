#pragma once

#include "internal.h"

#include <string>

namespace hz::routing {

// Single source of truth for dual-backend routing, ZS-only stream formats,
// compound tar aliases, and ZS codec markers used across archive open/create/append.
bool IsZsOnlyStreamFormat(const std::wstring& formatLower);
bool IsZsPreferredExtension(const std::wstring& extensionLower);
bool IsTarCompoundAliasExtension(const std::wstring& extensionLower);
bool ContainsZsMethodMarker(const std::wstring& text);
bool MethodStringNeedsZs(const std::wstring& method, bool sevenZipContainer);
bool OfficialOpenShouldYieldToZs(hz::IInArchive* iface, const std::wstring& formatName);
// LZX-capable formats (CAB, CHM, HXS/LIT, WIM/SWM/ESD/PPKG) must always be
// handled by the official 26.06 backend: the ZS 26.05 LZX decoder is vulnerable.
bool IsOfficialOnlyLzxExtension(const std::wstring& extensionLower);
bool IsOfficialOnlyLzxMagic(const unsigned char* data, size_t size);
bool IsOfficialOnlyLzxHandlerName(const std::wstring& handlerName);

} // namespace hz::routing
