#include "codec_mt_template.h"

extern "C" {
#include "brotli/decode.h"
#include "brotli/encode.h"
#include "brotli-mt.h"
}

namespace {
struct BrotliTraits {
    using DCtx = BROTLIMT_DCtx;
    using CCtx = BROTLIMT_CCtx;
    using Buf = BROTLIMT_Buffer;
    using RdWr = BROTLIMT_RdWr_t;
    static constexpr size_t kPropsSize = 3;
    static constexpr Byte kVerMajor = 1;
    static constexpr Byte kVerMinor = 2;
    static constexpr UInt32 kDefaultLevel = 5;
    static constexpr UInt32 kMaxThreads = BROTLIMT_THREAD_MAX;
    static constexpr bool kAllowZeroThread = true;
    static constexpr int kLevelMin = BROTLIMT_LEVEL_MIN;
    static constexpr int kLevelMax = BROTLIMT_LEVEL_MAX;
    static DCtx* CreateD(int t) { return BROTLIMT_createDCtx(t, /*threadsset=*/1, /*inputsize=*/0); }
    static void FreeD(DCtx* c) { BROTLIMT_freeDCtx(c); }
    static size_t Decompress(DCtx* c, RdWr* rw) { return BROTLIMT_decompressDCtx(c, rw); }
    static bool IsErrD(size_t r) { return BROTLIMT_isError(r) != 0; }
    static CCtx* CreateC(int t, int lvl, UInt64 unpackSize) { return BROTLIMT_createCCtx(t, unpackSize, lvl, /*inputsize=*/0, /*lgwin=*/0); }
    static void FreeC(CCtx* c) { BROTLIMT_freeCCtx(c); }
    static size_t Compress(CCtx* c, RdWr* rw) { return BROTLIMT_compressCCtx(c, rw); }
    static bool IsErrC(size_t r) { return BROTLIMT_isError(r) != 0; }
    static int Read(void* a, Buf* b) { return hzc::mt::Read(a, b); }
    static int Write(void* a, Buf* b) { return hzc::mt::Write(a, b); }
};
} // namespace

namespace hzc {
HRESULT CreateBrotliDecoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Decoder<BrotliTraits>>(iid, out); }
HRESULT CreateBrotliEncoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Encoder<BrotliTraits>>(iid, out); }
} // namespace hzc
