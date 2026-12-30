#include "codec_mt_template.h"

extern "C" {
#include "lz4.h"
#include "lz4-mt.h"
}

namespace {
struct Lz4Traits {
    using DCtx = LZ4MT_DCtx;
    using CCtx = LZ4MT_CCtx;
    using Buf = LZ4MT_Buffer;
    using RdWr = LZ4MT_RdWr_t;
    static constexpr size_t kPropsSize = 5;
    static constexpr Byte kVerMajor = LZ4_VERSION_MAJOR;
    static constexpr Byte kVerMinor = LZ4_VERSION_MINOR;
    static constexpr UInt32 kDefaultLevel = 1;
    static constexpr UInt32 kMaxThreads = LZ4MT_THREAD_MAX;
    static constexpr bool kAllowZeroThread = false;
    static constexpr int kLevelMin = LZ4MT_LEVEL_MIN;
    static constexpr int kLevelMax = LZ4MT_LEVEL_MAX;
    static DCtx* CreateD(int t) { return LZ4MT_createDCtx(t, /*inputsize=*/0); }
    static void FreeD(DCtx* c) { LZ4MT_freeDCtx(c); }
    static size_t Decompress(DCtx* c, RdWr* rw) { return LZ4MT_decompressDCtx(c, rw); }
    static bool IsErrD(size_t r) { return LZ4MT_isError(r) != 0; }
    static CCtx* CreateC(int t, int lvl, UInt64) { return LZ4MT_createCCtx(t, lvl, /*inputsize=*/0); }
    static void FreeC(CCtx* c) { LZ4MT_freeCCtx(c); }
    static size_t Compress(CCtx* c, RdWr* rw) { return LZ4MT_compressCCtx(c, rw); }
    static bool IsErrC(size_t r) { return LZ4MT_isError(r) != 0; }
    static int Read(void* a, Buf* b) { return hzc::mt::Read(a, b); }
    static int Write(void* a, Buf* b) { return hzc::mt::Write(a, b); }
};
} // namespace

namespace hzc {
HRESULT CreateLz4Decoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Decoder<Lz4Traits>>(iid, out); }
HRESULT CreateLz4Encoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Encoder<Lz4Traits>>(iid, out); }
} // namespace hzc
