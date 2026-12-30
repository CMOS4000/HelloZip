#include "codec_mt_template.h"

extern "C" {
#include "lz5.h"
#include "lz5-mt.h"
}

namespace {
struct Lz5Traits {
    using DCtx = LZ5MT_DCtx;
    using CCtx = LZ5MT_CCtx;
    using Buf = LZ5MT_Buffer;
    using RdWr = LZ5MT_RdWr_t;
    static constexpr size_t kPropsSize = 5;
    static constexpr Byte kVerMajor = LZ5_VERSION_MAJOR;
    static constexpr Byte kVerMinor = LZ5_VERSION_MINOR;
    static constexpr UInt32 kDefaultLevel = 1;
    static constexpr UInt32 kMaxThreads = LZ5MT_THREAD_MAX;
    static constexpr bool kAllowZeroThread = false;
    static constexpr int kLevelMin = LZ5MT_LEVEL_MIN;
    static constexpr int kLevelMax = LZ5MT_LEVEL_MAX;
    static DCtx* CreateD(int t) { return LZ5MT_createDCtx(t, /*inputsize=*/0); }
    static void FreeD(DCtx* c) { LZ5MT_freeDCtx(c); }
    static size_t Decompress(DCtx* c, RdWr* rw) { return LZ5MT_decompressDCtx(c, rw); }
    static bool IsErrD(size_t r) { return LZ5MT_isError(r) != 0; }
    static CCtx* CreateC(int t, int lvl, UInt64) { return LZ5MT_createCCtx(t, lvl, /*inputsize=*/0); }
    static void FreeC(CCtx* c) { LZ5MT_freeCCtx(c); }
    static size_t Compress(CCtx* c, RdWr* rw) { return LZ5MT_compressCCtx(c, rw); }
    static bool IsErrC(size_t r) { return LZ5MT_isError(r) != 0; }
    static int Read(void* a, Buf* b) { return hzc::mt::Read(a, b); }
    static int Write(void* a, Buf* b) { return hzc::mt::Write(a, b); }
};
} // namespace

namespace hzc {
HRESULT CreateLz5Decoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Decoder<Lz5Traits>>(iid, out); }
HRESULT CreateLz5Encoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Encoder<Lz5Traits>>(iid, out); }
} // namespace hzc
