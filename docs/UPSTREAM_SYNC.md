# HelloZip 上游同步与安全台账（A4）

本文记录 HelloZip 所依赖的第三方核心二进制与 `HelloZip.Codecs.dll` 内嵌开源编解码库的版本、来源、许可、SHA-256 校验值与安全状态，用于替代此前的“双 7z.dll 内核”台账。

## 1. 架构摘要（单内核 + 自研编解码插件）

自 `feat/single-kernel-codecs`（方案 B）起，HelloZip **已彻底移除预编译的 7-Zip ZS `native/x64/7z.dll`（26.05 · v1.5.7 R1）**：

- **唯一容器内核**：`native/x64/7z-official.dll`（官方未修改 7-Zip `26.06` x64，SHA-256 强制固定），负责全部 60 种容器/归档格式解析与创建（含 `7z+ZSTD/BROTLI/LZ4/LZ5/LIZARD` 与 `ZIP` method-93 `ZSTD` 解码，均通过官方 `SetCodecs` 接口调用插件）。
- **自研轻插件**：`src/HelloZip.Codecs/` → `HelloZip.Codecs.dll`（零容器解析器、零 `Mile.*` / NuGet 依赖，MSVC `/W4 /WX /SDL /guard:cf /CETCOMPAT /guard:ehcont /Brepro` 构建），仅提供 5 个现代开放编解码器与 6 个单流格式 handler（`zstd` 写 / `brotli` / `lz4` / `lz5` / `lizard` / `lzip` 读；`lzip` 的 LZMA1 解码复用官方 `7z-official.dll`）。
- **已退役项**：滞后的预编译 ZS `7z.dll`、`FLZMA2` 编码器、ZS 私有加密算法（`XChaCha20` / `AEGIS` / `Ascon`）、以及 `Zip+ZSTD` 写入。

## 2. 二进制与外部源码清单

| 组件 | 当前版本 | 位置 | 许可 | 校验 / 来源 | 安全状态 |
|---|---|---|---|---|---|
| Official 7-Zip `7z.dll` | `26.06` (2026-11-06) | `native/x64/7z-official.dll` | LGPL 2.1-or-later (+ unRAR / BSD) | SHA-256 `500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e` | 已含 CVE-2026-125742 (CAB/LZX) 修复；升级时同步 `engine_loader.cpp` / `DiagnosticsReport.cs` / `Verify-HelloZip.ps1` / `Package-HelloZip.ps1` / `THIRD_PARTY_NOTICES.md` |
| Official 7-Zip `7z.sfx` | `26.06` | `native/x64/7z.sfx` | LGPL 2.1-or-later | SHA-256 `73af2700392aa92bc9342ae63844dfeed157d8d68bd356326a9bddb5e9e312d7` | 裸 SFX 存根，随官方 `26.06` 同步 |
| Official 7-Zip `7zCon.sfx` | `26.06` | `native/x64/7zCon.sfx` | LGPL 2.1-or-later | SHA-256 `0aee2fc9478ca520068fc758d6b21854fd9993034a045364a8991e068080706c` | 控制台 SFX 存根，随官方 `26.06` 同步 |
| Zstandard | `1.6.0` | `src/HelloZip.Codecs/third_party/zstd/` | BSD-3-Clause | 未包含 `legacy/` 解码器（`ZSTD_LEGACY_SUPPORT=0`） | 无已知高危；随上游发布跟进 |
| Brotli | `1.2.1` | `src/HelloZip.Codecs/third_party/brotli/` | MIT | `common/` + `dec/` + `enc/` + `include/` | 随上游发布跟进 |
| LZ4 | `1.11.1` | `src/HelloZip.Codecs/third_party/lz4/` | BSD-2-Clause | `lz4.c` / `lz4hc.c` / `lz4frame.c` | 随上游发布跟进 |
| LZ5 | `1.5.1` | `src/HelloZip.Codecs/third_party/lz5/` | BSD-2-Clause | `lz5.c` / `lz5hc.c` / `lz5frame.c` | 随上游发布跟进 |
| Lizard | `2.2.0` | `src/HelloZip.Codecs/third_party/lizard/` | BSD-2-Clause | `lizard_compress.c` / `decompress.c` / `frame.c` / `entropy/` | 随上游发布跟进 |
| xxHash | `0.8.4` | `src/HelloZip.Codecs/third_party/xxhash/` | BSD-2-Clause | 供 `lz4frame.c` / `lz5frame.c` 使用 | 随上游发布跟进 |
| zstdmt wrappers | NanaZip `4dde0560` | `src/HelloZip.Codecs/third_party/zstdmt/` | BSD-style | `brotli-mt` / `lz4-mt` / `lz5-mt` / `lizard-mt` / `zstd-mt_threading.c` | 兼容 7-Zip ZS / NanaZip 的多帧 `0x184D2A50` 封装 |
| BLAKE3（C#） | 参考实现 | `src/HelloZip.Core/Utilities/Blake3.cs` | CC0-1.0 / Apache-2.0 | 见 `PROVENANCE.md` | 仅本地文件哈希 |

## 3. 已退役组件记录

| 组件 | 退役版本 | 退役原因 | 替代方案 |
|---|---|---|---|
| 7-Zip ZS `native/x64/7z.dll` | `26.05 · v1.5.7 R1` | 上游同步滞后于官方 7-Zip `26.06` 安全修复，且与官方内核重复打包 60 个容器解析器 | 官方 `7z-official.dll` `26.06+` + 自研 `HelloZip.Codecs.dll`（`SetCodecs`） |
| `FLZMA2` 编码器 | ZS 内置 | 长期未维护，官方 `LZMA2` 性能已足够（与 NanaZip 7.0 决策一致） | 官方 `LZMA2` |
| `XChaCha20` / `AEGIS` / `Ascon` 私有加密 | ZS 内置 | 非 7-Zip 主线标准格式 | 官方标准 `7zAES`（AES-256 + 文件头加密） |
| `Zip+ZSTD` 写入 | ZS 内置 | 官方未修改 `ZipAddCommon.cpp` 不走 `SetCodecs`；保留只读别名 `0x4015D` 兼容旧包解压 | `7z+ZSTD` 或 `.tar.zst` / `.zst` |

## 4. 升级官方 7-Zip 的标准步骤

1. 从 <https://www.7-zip.org/download.html> 或 <https://github.com/ip7z/7zip/releases> 下载新版本 `7zXXXX-x64.msi` / `.exe`，行政解包（不执行安装器）提取 `7z.dll`、`7z.sfx`、`7zCon.sfx`、`License.txt`、`readme.txt`、`History.txt`。
2. 核对 SHA-256 与上游版本，更新 `native/x64/7z-official.dll` 及存根。
3. 同步更新固定值引用位置：`src/HelloZip.Engine/src/engine_loader.cpp`、`src/HelloZip.Core/Diagnostics/DiagnosticsReport.cs`、`tools/Verify-HelloZip.ps1`、`tools/Package-HelloZip.ps1`、`tools/Test-InstallerScripts.ps1`、`THIRD_PARTY_NOTICES.md`、`PROVENANCE.md` 与本文。
4. 运行 `tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`、`tools\Invoke-StressSuite.ps1 -NoBuild` 与 `tools\fuzz_archives.py --structured-seeds --seconds 15`，确认 0 warning / 0 failed / `%TEMP%` `new entries=0`。
