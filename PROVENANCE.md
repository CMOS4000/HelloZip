# HelloZip 来源与实现披露

> 本文件是工程来源说明，不是法律意见，也不构成对任何第三方权利的最终判断。  
> 配套的第三方许可文本与组件通知见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 1. 披露范围

本文说明当前 HelloZip 开源项目在实现界面和业务层时，与下列来源之间的关系：

- 官方 M2Team/NanaZip 上游；
- 旧 HelloZip 工作树（以 NanaZip `4dde0560f9926016248a9c7fdc23709f0a99b15e` 为基线，带有未提交的 HelloZip 改造）；
- 官方 7-Zip `26.06` 运行时内核（唯一必需的容器内核；历史 `<= v0.2.3` 曾同时携带 7-Zip ZS `26.05`，现已移除并由自研轻插件 `HelloZip.Codecs.dll` 替代）；
- MoreModern7Zip 图标素材；
- BLAKE3 与 xxHash 算法实现。

新项目不是官方 NanaZip 的分支发布物，也未发现官方 M2Team/NanaZip 上游主体代码被大段逐字复制进新项目。**但新项目也不是与旧工作树、第三方参考实现无关的“从零独立重写”**：确有旧 HelloZip 自研层代码的 C++→C# 语义移植，以及与 BLAKE3 参考实现的 C/C# 高度同构。下面分别说明。

## 2. 旧 HelloZip 工作树的自研层移植

旧工作树中的下列 HelloZip 自研模块（位于 NanaZip 工作树内，多数是 untracked 的 HelloZip 改造文件，而非官方 NanaZip 上游原有文件）是当前新项目相应模块的直接来源。新文件使用 C# 重写，未保留逐字节文件或 C++ 标识语法，但保留了旧文件的数据表、字段布局、常量、规则和流程：

| 新项目 | 旧工作树来源 | 移植内容 |
| --- | --- | --- |
| `src/HelloZip.Core/Utilities/ArchiveTypes.cs` | `NanaZip.Project/HelloZip.ArchiveTypes.h` | 扩展名表及顺序（旧版 64 项；1.2.1 移除当前内核不支持的 `.asar` 及由 handler 管理的分卷后缀 `.r00/.swm/.z01` 后为 60 项；当前版本扩展名表为 71 项）、扩展名判断、文件名/文件系统判断 |
| `src/HelloZip/Services/FontHelper.cs` | `NanaZip.Modern/FontResources.cpp`（及旧 `NanaZip.Project/NanaZip.FontSettings.h` 的换算规则） | 显式字体回退、字重后缀/别名、字体测量与 `GlyphLiftDip` 补偿公式、`MakeCenteredPadding` |
| `src/HelloZip.Core/Settings/SettingsStore.cs`、`HelloZipSettings.cs` | `NanaZip.Project/HelloZip.SettingsStore.h` | `FontSettings`/`FM`/`Options` 键、默认值、18 位上下文菜单掩码及默认排除项、字体/列顺序/大小单位规范化、智能解压模式 |
| `src/HelloZip.Core/Utilities/SmartExtractPolicy.cs` | `NanaZip.Project/HelloZip.SmartExtractPolicy.h` | 单包/多包直解、建文件夹、收拢到同一文件夹的判定和默认文件夹名 |
| `src/HelloZip.Core/Storage/PasswordBookStore.cs`、`TextFieldCodec.cs` | `NanaZip.Project/HelloZip.PasswordBook.h`（反斜杠转义规则与旧 `HelloZip.CompressPresets.h` 同源） | 旧 `PasswordBook\Entries` 的加载/保存、tab 分隔、反斜杠转义规则；1.2.1 新增 Windows DPAPI（CurrentUser）保护的 `EntriesProtected`，读取旧明文并在成功保存后清除 |

**已移除功能的历史披露（不属于当前代码清单）**：

- **压缩预设**：在审计修复前的工作树中曾移植过自研层的 `src/HelloZip.Core/Storage/CompressPresetStore.cs` 与 `TextFieldCodec.cs`，旧工作树来源为 `NanaZip.Project/HelloZip.CompressPresets.h`：旧版 19 个 tab 字段（8 个头字段 + 11 个 combo）的兼容解析；1.2.1 扩展为 24 字段（12 个 combo + 4 个扩展字段）；转义/反转义、大小写不敏感 Upsert。对应的 `PresetMapping.cs`、`PresetManagerWindow.*`、`SavePresetWindow.*` 亦为旧自研层的 C# 实现。这些源码、设置字段、界面入口与相关测试已在当前 `0.1.0` 工作树中删除，当前版本不再提供压缩预设，也不再读取旧预设存储；此处仅保留来源披露以备审计，不再指向任何现存文件。

这些是 HelloZip 在旧工作树中的自研层，不应误记为“抄了官方 NanaZip 上游主体代码”；但也不应把当前的 C# 版本描述成仅保持文件格式兼容的独立实现。审计时，旧工作树中的 `ArchiveTypes` 扩展名列表与新 C# 存在 128 个连续 token 的相同块；`FontHelper` 与旧 `FontResources.cpp` 的注释、公式和常量对应；其余模块在跨语言语法差异下 token 命中很低，但字段/规则/默认值逐项对应。

新项目保留 `HKCU\Software\HelloZip` 的配置兼容性，但没有复制旧 `HelloZip.Registry.h` 中从 `Software\NanaZip` 旧键迁移的逻辑；因此不能把当前实现理解为完整保留了旧分支的所有注册表迁移行为。

## 3. BLAKE3

`src/HelloZip.Core/Utilities/Blake3.cs` 是一个 C# 版的未密钥 BLAKE3 实现。审计比对显示，其初始化向量、flags（1/2/4/8）、消息排列、`G` 的旋转/加常量、`ChunkState`/`Output`/`ParentOutput`/`RootOutput` 结构，与旧工作树和官方 NanaZip 上游共同携带的 `NanaZip.Codecs/BLAKE3` C 参考实现高度同构；存在 31-token 的排列表连续匹配及 29-token 的压缩函数表达式连续匹配。**它可能是对该 C 参考实现的直接翻译，至少是紧贴参考实现结构和表达式的改写**；无法仅从当前源码证明具体取得路径，但这不影响“非独立于 BLAKE3 参考实现”的披露。

BLAKE3 官方仓库（<https://github.com/BLAKE3-team/BLAKE3>）提供 CC0 1.0 与 Apache License 2.0 两种许可选择，并另有一个带 LLVM 例外的 Apache 文本。随包的真实许可文本保存在 [third_party/BLAKE3/LICENSE.txt](third_party/BLAKE3/LICENSE.txt)。

## 4. xxHash64 与手写 C# 实现

`src/HelloZip.Core/Utilities/FileHasher.cs` 中的 `XxHash64Streaming` 是标准的 seed 0 流式 XXH64 C# 手写实现（包含标准素数、32 字节块、merge/avalanche 终结算）。本次审计没有发现它从旧 `NanaZip.Codecs/xxHash/xxhash.h` 逐行复制的证据；它也可能直接依据公开算法规范编写。**如果该实现参考或移植了旧工作树的 `xxhash.h` 或官方 xxHash 源码，则应遵循其 BSD-2-Clause 条款并保留 Yann Collet 的版权声明。** 相关许可文本已随附在 [third_party/xxHash/LICENSE.txt](third_party/xxHash/LICENSE.txt)。

## 5. 第三方运行时、图标与其他新写部分

- **官方 7-Zip 26.06**：`native/x64/7z-official.dll` 是从官方发布页指向的 `7z2606-x64.msi`（2026-11-06）管理解包得到的未修改 `7z.dll`（1,897,984 B，SHA-256 `500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e`，文件版本 26.06）。它是当前 HelloZip 的唯一容器/归档内核，负责全部 60 种容器格式（含 LZX 格式与 `7z+ZSTD/BROTLI/LZ4/LZ5/LIZARD`、`ZIP` method-93 `ZSTD` 解码）；未执行官方安装器。该 MSI、DLL 在当前机器上均未被 Authenticode 签名验证为已签名（`Get-AuthenticodeSignature` 返回 `NotSigned`），来源信任基于 `7-zip.org` 的官方下载链接与固定哈希。
- **官方 7-Zip 26.06 裸 SFX 模块**：`native/x64/7z.sfx`（214,016 B，SHA-256 `73af2700392aa92bc9342ae63844dfeed157d8d68bd356326a9bddb5e9e312d7`）与 `native/x64/7zCon.sfx`（193,024 B，SHA-256 `0aee2fc9478ca520068fc758d6b21854fd9993034a045364a8991e068080706c`）从官方 `7z2606-x64.exe`（GitHub Release `26.06` 资产，SHA-256 `9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec`，与 GitHub Release 资产摘要一致）中管理解包得到，未修改、未执行安装器；同一安装包内的 `7z.dll` 与已固定的官方后端哈希一致，`License.txt` 与 `third_party/7zip-official/License.txt` 逐字节一致。两者遵循官方 7-Zip 许可（见 `third_party/7zip-official/License.txt`），用于在无额外手工准备时生成自解压归档。
- **7-Zip ZS（已于方案 B 单内核升级中移除运行时二进制）**：此前 `native/x64/7z.dll`（7-Zip ZS 26.05 · v1.5.7 R1）已从运行时与仓库 `native/x64/` 移除，不再随新构建分发。现改由自研轻插件 `src/HelloZip.Codecs/`（编译为 `HelloZip.Codecs.dll`，无任何 7-Zip 容器解析器、无 `FLZMA2`、无非标加密）通过官方 `7z-official.dll` 导出的 `SetCodecs` 接口提供 **Zstandard `1.6.0`（BSD-3）、Brotli `1.2.1`（MIT）、LZ4 `1.11.1`（BSD-2）、LZ5 `1.5.1`（BSD-2）、Lizard `2.2.0`（BSD-2）、xxHash `0.8.4`（BSD-2）** 及 `zstdmt`（BSD）封装和 6 个极简单流 handler（其中 `lzip` 的 LZMA1 解码复用官方 `7z-official.dll`）。上述 C 库源码当前源自只读参考基线 NanaZip `4dde0560f9926016248a9c7fdc23709f0a99b15e` 所携带的上游版本，详情见 [docs/UPSTREAM_SYNC.md](docs/UPSTREAM_SYNC.md) 与 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。全部 60 种容器格式（包括 `7z+ZSTD/BROTLI/LZ4/LZ5/LIZARD` 与 `ZIP` method-93 `ZSTD` 解码）均由官方 `7z-official.dll` 26.06 独家负责。
- **MoreModern7Zip**：`src/HelloZip/Assets/FormatIcons/` 的 29 个格式图标是 MoreModern7Zip `Resources/FileIcons/` 图标的重新编码打包；解码 RGBA 帧逐像素相同，MIT 许可见 `third_party/MoreModern7Zip/LICENSE.md`。图标收集与原始署名限制以上游 README 的说明为准。新项目没有打包字体文件；`HelloZip.ico`/`HelloZip.png` 未在相同性比较中命中 MoreModern7Zip、旧树或官方 NanaZip 资产，但这不构成对其潜在其他来源的绝对保证。
- **代码层面的其他部分**：新原生引擎包装、ShellExtension（raw COM 重写）、VirtualFileDataObject、WPF 页面/主题、项目脚本/测试与新的本地化资源，未发现与旧树/上游存在实质性长代码块复制。该观察不等于对独立重写或 clean-room 的声明；尤其 `ShellExtension` 与旧 C++/WinRT 文件在接口、GUID 和实现结构上不同，但业务命令集合与旧产品兼容。

## 6. 说明与限制

1. 本文只描述工程来源与可复核的相似性，不作侵权、违约或“已满足全部许可义务”的法律结论；是否构成 substantial portion、旧 untracked 文件的著作权归属、各许可的选择与履行方式，应以权利文件和专业法律意见为准。
2. 官方 NanaZip、HelloZip 旧工作树与当前新项目之间的名称关系仅是来源说明，不表示 M2Team 或 NanaZip 作者对当前 HelloZip 的认可、赞助或背书。
3. 如后续取得更早的实现历史、对话记录或第三方权利人的通知，应据此更新本文件与 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)，而不是删除现有披露。
4. **7-Zip 的 LGPL 用户替换问题待法务确认**：7-Zip 官方引擎主体按 LGPL 2.1-or-later 分发（预编译 7-Zip ZS `7z.dll` 已从运行时移除，`HelloZip.Codecs.dll` 内嵌编解码库均为 MIT/BSD 许可）。当前 `HelloZip.Engine` 加载器对 `7z-official.dll` 做 SHA-256 强制固定，替换 DLL 需修改哈希常量并重编 Engine。该做法与 LGPL 2.1 §6 用户替换/重链接要求是否相容尚无结论，**用户/开发者替换机制待定**；本轮未改动加载器安全 pin。随包提供的上游 `License.txt` 只是合并通知，不是 GNU LGPL 全文；完整许可正文和源码对应方式可从 7-Zip 官方发布物取得。详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 的对应说明。

最后更新：2026-12-30（对齐 `main` 单官方 7-Zip `26.06` 内核 + `HelloZip.Codecs.dll` 插件架构；移除过期双引擎/ZS 运行时表述；保留 LGPL 用户替换待办与历史来源披露，不构成法律结论）。
