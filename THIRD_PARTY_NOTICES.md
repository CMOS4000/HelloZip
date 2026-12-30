# Third-party notices / 第三方许可与来源通知

本文件随 HelloZip 分发，汇总第三方组件、随包许可/文档以及需要披露的历史实现来源。HelloZip 自有源码采用根目录 [LICENSE](LICENSE) 中的 MIT License。工程层面的来源边界、移植清单与不确定性说明见 [PROVENANCE.md](PROVENANCE.md)。本文件与 [PROVENANCE.md](PROVENANCE.md) 均不构成法律意见。

## Official 7-Zip 26.06 (x64)

- Project: <https://www.7-zip.org/>
- Official download page: <https://www.7-zip.org/download.html>
- Release tag: `26.06` (2026-11-06), <https://github.com/ip7z/7zip/releases/tag/26.06>
- Downloaded asset: `7z2606-x64.msi` (official link from 7-zip.org)
  - Asset size: 2,003,456 bytes
  - Asset SHA-256: `6dc822569e777d9a3ecd5ffcbc22b55600af87e6c5d9810a64e8566cf5a4af9f`
- Extracted, unmodified runtime library: [`native/x64/7z-official.dll`](native/x64/7z-official.dll)
  - Size: 1,897,984 bytes
  - SHA-256: `500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e`
  - Version metadata: `26.06`
- Signature status: the downloaded MSI and extracted DLL carried no Authenticode signature observable by `Get-AuthenticodeSignature` (`NotSigned`) on the build machine. The binary is trusted only through the official 7-zip.org download link and the pinned SHA-256; the installer was extracted administratively (`msiexec /a`) and never executed.
- Coverage: mandatory official backend for standard formats and every LZX-capable format (CAB, CHM, HXS/LIT, WIM/SWM/ESD/PPKG); it is never used for the ZS-only codecs. HelloZip loads it dynamically and does not statically link 7-Zip.
- Bundled bare SFX stubs (official `7z2606-x64.exe`, GitHub Release `26.06` asset, SHA-256 `9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec`, matches the GitHub release asset digest; installer never executed):
  - [`native/x64/7z.sfx`](native/x64/7z.sfx) — 214,016 bytes, SHA-256 `73af2700392aa92bc9342ae63844dfeed157d8d68bd356326a9bddb5e9e312d7`
  - [`native/x64/7zCon.sfx`](native/x64/7zCon.sfx) — 193,024 bytes, SHA-256 `0aee2fc9478ca520068fc758d6b21854fd9993034a045364a8991e068080706c`
  - The same installer contains the exact pinned official `7z.dll` (SHA-256 `500db9eb...`) and the identical official `License.txt`; the stubs are unmodified and covered by the official 7-Zip license above. They are shipped under `engine/` in release packages so self-extracting `.exe` archives work out of the box.

Upstream license and documentation are preserved verbatim under [`third_party/7zip-official/`](third_party/7zip-official/) and `native/x64/`:

- [`License.txt`](third_party/7zip-official/License.txt) — GNU LGPL 2.1-or-later for most code, LGPL with unRAR restriction for RAR code, and BSD 3-clause / BSD 2-clause notices for some codecs.
- [`readme.txt`](third_party/7zip-official/readme.txt)
- [`history.txt`](third_party/7zip-official/history.txt)

Release packages include the corresponding copies under `licenses/7z-LICENSE-official.txt`, `licenses/7z-README-official.txt`, and `licenses/7z-History-official.txt`. The official source archive is available from <https://www.7-zip.org/sdk.html> and the release page above.

## HelloZip.Codecs.dll (Embedded Open Codecs; replaces prebuilt 7-Zip ZS `7z.dll`)

自方案 B（单官方内核升级）起，HelloZip 已移除预编译的 7-Zip ZS `native/x64/7z.dll`（`26.05 · v1.5.7 R1`），全部 60 种容器格式均由上方官方 `7z-official.dll` `26.06` 负责；`src/HelloZip.Codecs/` 仅打包以下 MIT / BSD 许可的纯压缩编解码器库（无 7-Zip 容器解析器、无 `FLZMA2`、无非标加密），经 `SetCodecs` 挂载至官方 `7z-official.dll`：

- **Zstandard `1.6.0`**（BSD-3-Clause，`src/HelloZip.Codecs/third_party/zstd/`，未包含 `legacy/` 解码器）
- **Brotli `1.2.1`**（MIT，`src/HelloZip.Codecs/third_party/brotli/`）
- **LZ4 `1.11.1`**（BSD-2-Clause，`src/HelloZip.Codecs/third_party/lz4/`）
- **LZ5 `1.5.1`**（BSD-2-Clause，`src/HelloZip.Codecs/third_party/lz5/`）
- **Lizard `2.2.0`**（BSD-2-Clause，`src/HelloZip.Codecs/third_party/lizard/`）
- **xxHash `0.8.4`**（BSD-2-Clause，`src/HelloZip.Codecs/third_party/xxhash/`，供 `lz4frame.c`/`lz5frame.c` 使用）
- **zstdmt**（BSD-style，`src/HelloZip.Codecs/third_party/zstdmt/`，来自 NanaZip `4dde0560` 中的 `brotli-mt` / `lz4-mt` / `lz5-mt` / `lizard-mt` 封装）

完整版本与同步流程见 [docs/UPSTREAM_SYNC.md](docs/UPSTREAM_SYNC.md)。历史 `v0.2.3` 及更早发布包所携带的 7-Zip ZS `26.05 · v1.5.7 R1` 上游许可与文档仍按历史记录保留在 [`third_party/7zip-zstd/`](third_party/7zip-zstd/)。

## Historical: 7-Zip ZS 26.05 · v1.5.7 R1 (x64, retired after v0.2.3)

- Project: <https://github.com/mcmilk/7-Zip-zstd>
- Release tag: `v26.05-v1.5.7-R1`
- Release page: <https://github.com/mcmilk/7-Zip-zstd/releases/tag/v26.05-v1.5.7-R1>
- Downloaded official asset: `7z26.05-zstd-x64.exe`
  - Release-asset SHA-256: `430e398037520a52a35dedf45472eb3ea62073b7bf53bfdd37d2b663f50f5530`
- Extracted, unmodified runtime library: [`native/x64/7z.dll`](native/x64/7z.dll)
  - Size: 5,186,048 bytes
  - SHA-256: `d480e5f7acf03183dc8cd9fe341a06d34e768b3c6606c0db4aec2a7d0eb5098e`
  - Version metadata: `26.05 ZS v1.5.7 R1`
- The installer was never executed. `7z.dll` and the upstream notices were extracted from it with a file-archiving tool into the new project only.

> **Security note:** `7z.dll` 26.05 R1 仍按原校验值保留。上游 7-Zip 在 26.06 修复了 [CVE-2026-125742](https://www.cve.org/CVERecord?id=CVE-2026-125742)（影响 7-Zip 26.06 之前的 CAB/LZX 解码器，属堆越界写高危漏洞；更新记录见 <https://www.7-zip.org/history.txt>）。HelloZip 自 0.2.0 起把**全部 LZX 格式**（CAB、CHM、HXS/LIT、WIM/SWM/ESD/PPKG，按扩展名、文件头魔数 `MSCF`/`ITSF`/`ITOL`/`ITLS`/`MSWIM` 或 7-Zip handler 名识别）**只交给官方 26.06 后端**，失败时不回退 ZS，且 ZS 后端不会调用任何 LZX handler；两份 DLL 均为必需，缺少或校验失败的官方后端会直接拒绝启动。ZS 二进制本身未升级，仍只用于其额外格式/编解码器及官方未覆盖的内容。

上游许可和文档按原样保存在 [`third_party/7zip-zstd/`](third_party/7zip-zstd/)：

- [`License.txt`](third_party/7zip-zstd/License.txt) — GNU LGPL 2.1-or-later 提示、unRAR 使用限制、BSD 3-clause（LZFSE/ZSTD 解码相关）及 BSD 2-clause（XXH64 相关）条款。
- [`readme.txt`](third_party/7zip-zstd/readme.txt)
- [`History.txt`](third_party/7zip-zstd/History.txt)

发布 ZIP 的 `licenses/` 目录包含上述三份文本的随包副本：`licenses/7z-LICENSE.txt`、`licenses/7z-README.txt`、`licenses/7z-History.txt`（与上游/本项目 `native/x64/` 及 `third_party/7zip-zstd/` 对应文件逐字节相同）。其中 `License.txt` 是 7-Zip 二进制发行包随附的合并通知，包含 LGPL 提示但不是 GNU LGPL 全文，也没有逐一列出所有第三方库（例如 zstd/Brotli 等）的独立许可文本；完整许可正文、源代码对应方式及逐组件义务应以 7-Zip/7-Zip ZS 官方发布物为准。

`HelloZip.Engine.dll` 在运行时动态加载 `7z.dll` 与 `7z-official.dll`，不静态链接这两个库。固定 ZS 二进制对应上面的 release tag；该 tag 的源码归档见 <https://github.com/mcmilk/7-Zip-zstd/archive/refs/tags/v26.05-v1.5.7-R1.tar.gz>。发布打包时将本通知、`licenses/` 下的两套上游文本、MoreModern7Zip 许可，以及 NanaZip/BLAKE3/xxHash 许可文本与 `PROVENANCE.md` 一并纳入 ZIP。

> **LGPL 用户替换权与完整性固定（风险披露，待法务确认，不构成法律结论）：** 官方 7-Zip 与 ZS 的引擎主体按 LGPL 2.1-or-later 分发。`HelloZip.Engine` 当前对 `7z.dll` 与 `7z-official.dll` 均做强制 SHA-256 固定，用户或开发者替换库必须同步修改哈希常量并重新编译 Engine；这种“仅能经重编译替换库”的设计与 LGPL 2.1 §6 允许用户替换可工作修改版库/重链接的要求是否相容，**尚未取得法务结论**，**开发者/用户替换机制待定**。本轮未修改加载器安全 pin，也不声称许可义务已完全履行。此外，随包 `licenses/7z-LICENSE*.txt` 仅为上游合并通知，不是 GNU LGPL 2.1 全文；zstd、Brotli、LZ4、LZ5、Lizard 等实际编入上游二进制的分组件独立许可与版权声明也未随包逐项提供（LGPL 全文与各组件许可可从 7-Zip / 7-Zip ZS 官方源码与发布物取得）。在法务书面确认并补齐随包许可/源码对应材料前，不应把这个披露当作合规完成或分发无风险的意见。相关来源边界见 [PROVENANCE.md](PROVENANCE.md)。

## MoreModern7Zip (File Format Icons)

- Project: <https://github.com/RainCandyTech/MoreModern7Zip>
- License: MIT (`Copyright © 2024 YukiIsait`), preserved under [`third_party/MoreModern7Zip/LICENSE.md`](third_party/MoreModern7Zip/LICENSE.md).
- Usage: 29 per-format archive `.ico` files from `Resources/FileIcons/` were re-encoded/re-packed as PNG-in-ICO into `src/HelloZip/Assets/FormatIcons/` for format-specific archive icons inside HelloZip. The decoded icon pixels match the upstream source; the ICO container bytes do not.
- Upstream note: MoreModern7Zip states its icons were gathered online for personal use and invites original authors to contact the repository if attribution is needed. This original-attribution caveat is part of the upstream source disclosure.

## NanaZip (MIT；移植层归属说明)

- Project: <https://github.com/M2Team/NanaZip>
- Upstream baseline referenced by the old working tree: commit `4dde0560f9926016248a9c7fdc23709f0a99b15e`.
- License: NanaZip's own, non-third-party source is distributed under the MIT License (`Copyright (c) M2-Team and Contributors`); the full old-tree license file is preserved verbatim at [`third_party/NanaZip/LICENSE.md`](third_party/NanaZip/LICENSE.md). That file also contains NanaZip's 7-Zip license text, CC BY-ND 4.0 notice for its original logo/file-association icon assets, and its third-party-library list; those other terms are not represented as applying to HelloZip's own assets.
- Scope of use: no large verbatim copy of the official M2Team/NanaZip upstream body was found in the new project. However, the old HelloZip working tree was based on NanaZip and contains HelloZip-specific self-developed layers (for example `HelloZip.ArchiveTypes.h`, `HelloZip.SettingsStore.h`, `HelloZip.SmartExtractPolicy.h`, `HelloZip.PasswordBook.h`, `HelloZip.CompressPresets.h`, and `NanaZip.Modern/FontResources.cpp`) whose data tables, rules, formulas, and semantics were ported to C#. The MIT text is retained here as a conservative attribution/license notice for that provenance; see [PROVENANCE.md](PROVENANCE.md) for the module list and the distinction between official NanaZip, old HelloZip, and the new WPF code.

## BLAKE3

- Project: <https://github.com/BLAKE3-team/BLAKE3>
- License: dual-licensed by the upstream project as CC0 1.0 Universal or Apache License 2.0. The official `LICENSE_CC0` and `LICENSE_A2` texts are reproduced verbatim in [`third_party/BLAKE3/LICENSE.txt`](third_party/BLAKE3/LICENSE.txt). The official repository also provides `LICENSE_A2LLVM` (Apache 2.0 with LLVM exceptions) at <https://github.com/BLAKE3-team/BLAKE3/blob/master/LICENSE_A2LLVM>.
- Usage/provenance: `src/HelloZip.Core/Utilities/Blake3.cs` is a C# BLAKE3 implementation that is highly structurally isomorphic to the BLAKE3 C reference implementation carried in the NanaZip tree (and upstream NanaZip), with matching constants, message schedule, and compression-function expressions; it may be a direct C-to-C# translation. This is a third-party algorithm implementation and not an original HelloZip hash design. Details and limitations are in [PROVENANCE.md](PROVENANCE.md).

## xxHash (XXH64)

- Project: <https://github.com/Cyan4973/xxHash>
- License: BSD 2-Clause, `Copyright (c) 2012-2021 Yann Collet` in the official `LICENSE`; the old-tree `NanaZip.Codecs/xxHash/xxhash.h` header states `Copyright (C) 2012-2023 Yann Collet` with the same BSD-2-Clause terms. The preserved notice is [`third_party/xxHash/LICENSE.txt`](third_party/xxHash/LICENSE.txt).
- Usage/provenance: `XxHash64Streaming` in `src/HelloZip.Core/Utilities/FileHasher.cs` is a hand-written C# streaming XXH64 implementation (standard seed 0, primes, 32-byte blocks, merge/avalanche finalization). The audit did not establish line-by-line copying from the old `xxhash.h`; if this implementation was written with reference to or ported from the old or official xxHash source, the BSD-2-Clause notice and Yann Collet copyright apply. See [PROVENANCE.md](PROVENANCE.md).

## 其他随包/上游文本

- 官方 7-Zip 26.06 与 7-Zip ZS 的 `License.txt`、`readme.txt`、`History.txt` 已在上面列出，并在发布 ZIP 的 `licenses/` 中随包；它们属于 7-Zip/7-Zip ZS 上游文本，不倒推为 HelloZip 自有内容的许可。
- 新项目自己的来源说明见 [PROVENANCE.md](PROVENANCE.md)，旧工作树完整许可见 [third_party/NanaZip/LICENSE.md](third_party/NanaZip/LICENSE.md)，BLAKE3 与 xxHash 见上。项目根目前不另设 `licenses/` 工作目录；`licenses/` 是发布包内由构建脚本生成的目录名。

本文件与 [PROVENANCE.md](PROVENANCE.md) 不是法律意见，不表示任何上游作者对 HelloZip 的认可或背书，也不表示 LGPL 替换义务已经解决；如权利人对归属、许可适用或文本完整性有补充，请联系维护者更正并保留历史披露。
