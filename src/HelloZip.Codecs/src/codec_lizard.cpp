#include "codec_mt_template.h"

extern "C" {
#include "lizard_compress.h"
#include "lizard-mt.h"
}

namespace {
struct LizardTraits {
    using DCtx = LIZARDMT_DCtx;
    using CCtx = LIZARDMT_CCtx;
    using Buf = LIZARDMT_Buffer;
    using RdWr = LIZARDMT_RdWr_t;
    static constexpr size_t kPropsSize = 3;
    static constexpr Byte kVerMajor = LIZARD_VERSION_MAJOR;
    static constexpr Byte kVerMinor = LIZARD_VERSION_MINOR;
    static constexpr UInt32 kDefaultLevel = 10;
    static constexpr UInt32 kMaxThreads = LIZARDMT_THREAD_MAX;
    static constexpr bool kAllowZeroThread = false;
    static constexpr int kLevelMin = LIZARDMT_LEVEL_MIN;
    static constexpr int kLevelMax = LIZARDMT_LEVEL_MAX;
    static DCtx* CreateD(int t) { return LIZARDMT_createDCtx(t, /*inputsize=*/0); }
    static void FreeD(DCtx* c) { LIZARDMT_freeDCtx(c); }
    static size_t Decompress(DCtx* c, RdWr* rw) { return LIZARDMT_decompressDCtx(c, rw); }
    static bool IsErrD(size_t r) { return LIZARDMT_isError(r) != 0; }
    static CCtx* CreateC(int t, int lvl, UInt64) { return LIZARDMT_createCCtx(t, lvl, /*inputsize=*/0); }
    static void FreeC(CCtx* c) { LIZARDMT_freeCCtx(c); }
    static size_t Compress(CCtx* c, RdWr* rw) { return LIZARDMT_compressCCtx(c, rw); }
    static bool IsErrC(size_t r) { return LIZARDMT_isError(r) != 0; }
    static int Read(void* a, Buf* b) { return hzc::mt::Read(a, b); }
    static int Write(void* a, Buf* b) { return hzc::mt::Write(a, b); }
};
} // namespace

namespace hzc {
HRESULT CreateLizardDecoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Decoder<LizardTraits>>(iid, out); }
HRESULT CreateLizardEncoder(REFIID iid, void** out) noexcept { return mt::MakeCom<mt::Encoder<LizardTraits>>(iid, out); }
} // namespace hzc
