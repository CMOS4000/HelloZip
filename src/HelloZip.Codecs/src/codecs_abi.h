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

#include <cstdint>

using Int32 = int32_t;
using UInt32 = uint32_t;
using Int64 = int64_t;
using UInt64 = uint64_t;
using Byte = unsigned char;

/*
 * Independently written minimal subset of the public 7-Zip COM codec &
 * single-stream archive ABI (vtable layouts match 7-Zip 26.06).
 */
namespace hzc {

namespace iid {

constexpr GUID MakeIid(unsigned char group, unsigned char sub) noexcept
{
    return GUID{
        0x23170F69, 0x40C1, 0x278A,
        {0x00, 0x00, 0x00, group, 0x00, sub, 0x00, 0x00}};
}

inline constexpr GUID IProgress = MakeIid(0x00, 0x05);
inline constexpr GUID ISequentialInStream = MakeIid(0x03, 0x01);
inline constexpr GUID ISequentialOutStream = MakeIid(0x03, 0x02);
inline constexpr GUID IInStream = MakeIid(0x03, 0x03);
inline constexpr GUID IOutStream = MakeIid(0x03, 0x04);
inline constexpr GUID ICompressProgressInfo = MakeIid(0x04, 0x04);
inline constexpr GUID ICompressCoder = MakeIid(0x04, 0x05);
inline constexpr GUID ICompressSetCoderPropertiesOpt = MakeIid(0x04, 0x1F);
inline constexpr GUID ICompressSetCoderProperties = MakeIid(0x04, 0x20);
inline constexpr GUID ICompressSetDecoderProperties2 = MakeIid(0x04, 0x22);
inline constexpr GUID ICompressWriteCoderProperties = MakeIid(0x04, 0x23);
inline constexpr GUID ICompressGetInStreamProcessedSize = MakeIid(0x04, 0x24);
inline constexpr GUID ICompressSetCoderMt = MakeIid(0x04, 0x25);
inline constexpr GUID ICompressSetInStream = MakeIid(0x04, 0x31);
inline constexpr GUID ICompressSetOutStreamSize = MakeIid(0x04, 0x34);
inline constexpr GUID ICompressCodecsInfo = MakeIid(0x04, 0x60);
inline constexpr GUID ISetProperties = MakeIid(0x06, 0x03);
inline constexpr GUID IArchiveOpenCallback = MakeIid(0x06, 0x10);
inline constexpr GUID IArchiveExtractCallback = MakeIid(0x06, 0x20);
inline constexpr GUID IInArchive = MakeIid(0x06, 0x60);
inline constexpr GUID IArchiveOpenSeq = MakeIid(0x06, 0x61);
inline constexpr GUID IArchiveUpdateCallback = MakeIid(0x06, 0x80);
inline constexpr GUID IOutArchive = MakeIid(0x06, 0xA0);

} // namespace iid

namespace clsid {

constexpr GUID MakeArchiveClsid(unsigned char id) noexcept
{
    return GUID{
        0x23170F69, 0x40C1, 0x278A,
        {0x10, 0x00, 0x00, 0x01, 0x10, id, 0x00, 0x00}};
}

constexpr GUID MakeCodecClsid(uint32_t methodId) noexcept
{
    // Matches 7-Zip's standard codec CLSID encoding (bytes 8..15 carry method ID in LE)
    return GUID{
        0x23170F69, 0x40C1, 0x2790,
        {static_cast<unsigned char>(methodId & 0xFF),
         static_cast<unsigned char>((methodId >> 8) & 0xFF),
         static_cast<unsigned char>((methodId >> 16) & 0xFF),
         static_cast<unsigned char>((methodId >> 24) & 0xFF),
         0x00, 0x00, 0x00, 0x00}};
}

inline constexpr GUID Zstd = MakeArchiveClsid(0x0E);
inline constexpr GUID Lz4 = MakeArchiveClsid(0x0F);
inline constexpr GUID Lz5 = MakeArchiveClsid(0x10);
inline constexpr GUID Lizard = MakeArchiveClsid(0x11);
inline constexpr GUID Lzip = MakeArchiveClsid(0x12);
inline constexpr GUID Brotli = MakeArchiveClsid(0x1F);

} // namespace clsid

inline constexpr uint64_t kMethodIdLzma = 0x30101;
inline constexpr uint64_t kMethodIdZstd = 0x4F71101;
inline constexpr uint64_t kMethodIdBrotli = 0x4F71102;
inline constexpr uint64_t kMethodIdLz4 = 0x4F71104;
inline constexpr uint64_t kMethodIdLz5 = 0x4F71105;
inline constexpr uint64_t kMethodIdLizard = 0x4F71106;
inline constexpr uint64_t kMethodIdZipZstdAlias = 0x4015D; // ZIP method 93 (read-only)

inline constexpr HRESULT kWritingWasCut = static_cast<HRESULT>(0x20000010L);

inline constexpr PROPID kPropIdPackSize = 8;
inline constexpr PROPID kPropIdSize = 7;
inline constexpr PROPID kPropIdNumStreams = 35;
inline constexpr PROPID kPropIdNumBlocks = 36;

namespace coder_prop {
inline constexpr PROPID kDefaultProp = 0;
inline constexpr PROPID kDictionarySize = 1;
inline constexpr PROPID kUsedMemorySize = 2;
inline constexpr PROPID kOrder = 3;
inline constexpr PROPID kBlockSize = 4;
inline constexpr PROPID kPosStateBits = 5;
inline constexpr PROPID kLitContextBits = 6;
inline constexpr PROPID kLitPosBits = 7;
inline constexpr PROPID kNumFastBytes = 8;
inline constexpr PROPID kMatchFinder = 9;
inline constexpr PROPID kMatchFinderCycles = 10;
inline constexpr PROPID kNumPasses = 11;
inline constexpr PROPID kAlgorithm = 12;
inline constexpr PROPID kNumThreads = 13;
inline constexpr PROPID kEndMarker = 14;
inline constexpr PROPID kLevel = 15;
inline constexpr PROPID kReduceSize = 16;
inline constexpr PROPID kExpectedDataSize = 17;
inline constexpr PROPID kBlockSize2 = 18;
inline constexpr PROPID kCheckSize = 19;
inline constexpr PROPID kFilter = 20;
inline constexpr PROPID kMemUse = 21;
inline constexpr PROPID kAffinity = 22;
} // namespace coder_prop

namespace method_prop {
inline constexpr PROPID kID = 0;
inline constexpr PROPID kName = 1;
inline constexpr PROPID kDecoder = 2;
inline constexpr PROPID kEncoder = 3;
inline constexpr PROPID kPackStreams = 4;
inline constexpr PROPID kUnpackStreams = 5;
inline constexpr PROPID kDescription = 6;
inline constexpr PROPID kDecoderIsAssigned = 7;
inline constexpr PROPID kEncoderIsAssigned = 8;
inline constexpr PROPID kDigestSize = 9;
inline constexpr PROPID kIsFilter = 10;
} // namespace method_prop

namespace arc_prop {
inline constexpr PROPID kName = 0;
inline constexpr PROPID kClassID = 1;
inline constexpr PROPID kExtension = 2;
inline constexpr PROPID kAddExtension = 3;
inline constexpr PROPID kUpdate = 4;
inline constexpr PROPID kKeepName = 5;
inline constexpr PROPID kSignature = 6;
inline constexpr PROPID kMultiSignature = 7;
inline constexpr PROPID kSignatureOffset = 8;
inline constexpr PROPID kAltStreams = 9;
inline constexpr PROPID kNtSecure = 10;
inline constexpr PROPID kFlags = 11;
} // namespace arc_prop

namespace op_result {
inline constexpr Int32 kOK = 0;
inline constexpr Int32 kUnsupportedMethod = 1;
inline constexpr Int32 kDataError = 2;
inline constexpr Int32 kCRCError = 3;
inline constexpr Int32 kUnavailable = 4;
inline constexpr Int32 kUnexpectedEnd = 5;
inline constexpr Int32 kDataAfterEnd = 6;
inline constexpr Int32 kIsNotArc = 7;
inline constexpr Int32 kHeadersError = 8;
inline constexpr Int32 kWrongPassword = 9;
} // namespace op_result

namespace ask_mode {
inline constexpr Int32 kExtract = 0;
inline constexpr Int32 kTest = 1;
inline constexpr Int32 kSkip = 2;
} // namespace ask_mode

struct IProgress : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetTotal(UInt64 total) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64* completeValue) = 0;
};

struct ISequentialInStream : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Read(void* data, UInt32 size, UInt32* processedSize) = 0;
};

struct ISequentialOutStream : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Write(const void* data, UInt32 size, UInt32* processedSize) = 0;
};

struct IInStream : ISequentialInStream {
    virtual HRESULT STDMETHODCALLTYPE Seek(Int64 offset, UInt32 seekOrigin, UInt64* newPosition) = 0;
};

struct IOutStream : ISequentialOutStream {
    virtual HRESULT STDMETHODCALLTYPE Seek(Int64 offset, UInt32 seekOrigin, UInt64* newPosition) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetSize(UInt64 newSize) = 0;
};

struct ICompressProgressInfo : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetRatioInfo(const UInt64* inSize, const UInt64* outSize) = 0;
};

struct ICompressCoder : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Code(
        ISequentialInStream* inStream,
        ISequentialOutStream* outStream,
        const UInt64* inSize,
        const UInt64* outSize,
        ICompressProgressInfo* progress) = 0;
};

struct ICompressSetCoderPropertiesOpt : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetCoderPropertiesOpt(
        const PROPID* propIDs, const PROPVARIANT* props, UInt32 numProps) = 0;
};

struct ICompressSetCoderProperties : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetCoderProperties(
        const PROPID* propIDs, const PROPVARIANT* props, UInt32 numProps) = 0;
};

struct ICompressSetDecoderProperties2 : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetDecoderProperties2(const Byte* data, UInt32 size) = 0;
};

struct ICompressWriteCoderProperties : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE WriteCoderProperties(ISequentialOutStream* outStream) = 0;
};

struct ICompressGetInStreamProcessedSize : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE GetInStreamProcessedSize(UInt64* value) = 0;
};

struct ICompressSetCoderMt : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetNumberOfThreads(UInt32 numThreads) = 0;
};

struct ICompressSetInStream : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetInStream(ISequentialInStream* inStream) = 0;
    virtual HRESULT STDMETHODCALLTYPE ReleaseInStream() = 0;
};

struct ICompressSetOutStreamSize : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetOutStreamSize(const UInt64* outSize) = 0;
};

struct ICompressCodecsInfo : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE GetNumMethods(UInt32* numMethods) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProperty(UInt32 index, PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateDecoder(UInt32 index, const GUID* iid, void** coder) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateEncoder(UInt32 index, const GUID* iid, void** coder) = 0;
};

struct ISetProperties : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetProperties(
        const wchar_t* const* names, const PROPVARIANT* values, UInt32 numProps) = 0;
};

struct IArchiveOpenCallback : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetTotal(const UInt64* files, const UInt64* bytes) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetCompleted(const UInt64* files, const UInt64* bytes) = 0;
};

struct IArchiveExtractCallback : IProgress {
    virtual HRESULT STDMETHODCALLTYPE GetStream(
        UInt32 index, ISequentialOutStream** outStream, Int32 askExtractMode) = 0;
    virtual HRESULT STDMETHODCALLTYPE PrepareOperation(Int32 askExtractMode) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetOperationResult(Int32 opRes) = 0;
};

struct IArchiveUpdateCallback : IProgress {
    virtual HRESULT STDMETHODCALLTYPE GetUpdateItemInfo(
        UInt32 index, Int32* newData, Int32* newProperties, UInt32* indexInArchive) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProperty(UInt32 index, PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetStream(UInt32 index, ISequentialInStream** inStream) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetOperationResult(Int32 operationResult) = 0;
};

struct IInArchive : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Open(
        IInStream* stream, const UInt64* maxCheckStartPosition, IArchiveOpenCallback* openCallback) = 0;
    virtual HRESULT STDMETHODCALLTYPE Close() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfItems(UInt32* numItems) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProperty(UInt32 index, PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE Extract(
        const UInt32* indices, UInt32 numItems, Int32 testMode, IArchiveExtractCallback* extractCallback) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetArchiveProperty(PROPID propID, PROPVARIANT* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfProperties(UInt32* numProps) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetPropertyInfo(
        UInt32 index, BSTR* name, PROPID* propID, VARTYPE* varType) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfArchiveProperties(UInt32* numProps) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetArchivePropertyInfo(
        UInt32 index, BSTR* name, PROPID* propID, VARTYPE* varType) = 0;
};

struct IArchiveOpenSeq : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE OpenSeq(ISequentialInStream* stream) = 0;
};

struct IOutArchive : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE UpdateItems(
        ISequentialOutStream* outStream, UInt32 numItems, IArchiveUpdateCallback* updateCallback) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetFileTimeType(UInt32* type) = 0;
};

} // namespace hzc
