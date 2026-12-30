# HelloZip 演进路线图（v0.2.x / v0.3.0）

> 本文是 HelloZip 面向贡献者与后续开发会话的**唯一演进真源**，替代已归档的
> `docs/archive/ARCHITECTURE_ROADMAP.md`（归档文本仅作历史记录，不再作为实现依据）。
> 基线：`dev/v0.2.0` 的 `v0.2.0` RC（见 `docs/RELEASE_RECORD_0.2.0.md` 与
> `night_reports/v0.2.0_packaging_and_repro.md`）。
> 依据：`night_reports/backlog_v0.2.x_v0.3.0/` 下留存的两轮审计与设计报告（`audit_*`、
> `design_fuzzing_and_coverage.md`、`oss_ci_and_pkg_managers.md`、`v0.2.0_perf_baseline.md`）。
>
> 优先级：**P0** 下一个补丁优先，**P1** 高价值迭代，**P2** 按需/先测量。
> 每项均写明范围、前置条件与验收口径；未满足前置条件不启动实现。

## 1. 当前基线（v0.2.0）

`v0.2.0` 已闭环“全部 LZX 格式锁定官方 26.06 后端 + 解压实际写入硬上限/fail-closed + 压缩 reparse point/部分失败禁止删源 + CLI UTF-8 stdin 与优雅取消”的安全底盘，完成 7 页设置与工具栏重组、术语统一、高 DPI/便携只读降级、无障碍基础补齐与列零重建/诊断异步，并建立原生 `/analyze`、9 个托管工程 0 警告、5 个测试 runner 367 passed、Stress 8/8、三形态 Clean 打包、绝对路径 0 泄露与两次干净构建可复现的质量门禁（明细见 `CHANGELOG.md`，不在本文重复）。

### 1.1 0.2.1 收口核对（2026-12-29）

> 当前 `work/r6-stability` 基于 `dev/v0.2.1@9cbf00e` 收口 R6-D0–D5、S01–S14、R7-D0–D5 与 R8-D1–D7；**版本号已由 R8-D7 升至 `0.2.1`（未合并 `main`、未打 Tag、未 push/发布）**。以下条目按实际交付区分“已修 / 已有覆盖 / 未达成 / 待确认”；已标注 Done 的条目为 0.2.1 收口成果，实际对外能力以正式发布为准，详细变更与验证见 `CHANGELOG.md` 的 `0.2.1 (2026-12-29)` 区、`docs/RELEASE_RECORD_0.2.1.md` 与 `night_reports/R7/`、`night_reports/R8/`。

| 类别 | 路线图编号 / 卡 | 实际结果 |
|---|---|---|
| 已修（R6 及 0.2.1 开发线） | R6-D0、R6-S01、R6-S04、R6-S10、R6-S11、R6-S12、R6-S13、R6-S14 | 修复便携横幅按钮垂直居中、安装预检失败误清理已有安装、无扩展名缺尾 7z 分卷误入 brotli 解码、App `--paths-file` 严格 UTF-8/32 MiB 边界、密码显示切换焦点转移、设置页四个浏览按钮可区分名称与输入/组合按钮键盘焦点样式、主窗最小化绕过 `DialogOwner` 与最小化退出覆盖位置、夜间汇总阶段大小写不一致导致重复计数；R6-D1/D2/D3/D4 另修复夜间逐行汇总、默认 fuzz 临时目录归属、`formats --json` 版本字段与 `--files-from` 严格读取、覆盖归档后残留自定义编码、目录子项名称校验不对称及重写零字节产物校验。 |
| 已修（R7，0.2.1） | R7-D1、R7-D2、R7-D3 | Split/AdvancedOptions/Hash 表单 9 控件 `LabeledBy` 真实标签；密码本/哈希结果/创建预览列表行与行容器的可读名称仅用显示名/算法/项目名（不朗读密码、掩码、Hex、路径或对象转储）；Slider 与 `SettingsNavItemStyle` 可见键盘焦点与选中/悬停/禁用/焦点四态区分且不挤动布局；Message/TextInput 标题、Hash 进度文字、密码本上下移按钮改动态字号/`AppIconFont`/`AppIconSize` 并在 6/10/13/32pt 断言名称不丢；密码本只读横幅按读取失败/无法解密区分并完整原因仅一次（不截断/不切割）；ProgressWindow 进度条读屏名、`LiveSetting=Polite` 与阶段/25-50-75 里程碑（3 秒节流）/取消/终态克制通知，未知总量不伪造百分比；`formats --json` 新增 `extensionList`（空格分词、保序、空值 `[]`）并保留 `extensions` 原串/`schemaVersion=1`/`l --json`/文本输出。 |
| 已有覆盖 / 质量工程（R7，0.2.1） | R7-D0、R7-D1–D4 回归、D5 | 五测试 runner 成功回收自身临时根、失败保留证据并打印 `EVIDENCE_DIR`/`TEMP_CLEANUP_FAILED`，Verify/Stress 增加 `%TEMP%` 前后只读残留审计；App 无头套件 112→116，CLI 36，Test-NightSummary 83→110；FZ-03 归档字节/元数据变异（Worker Job Object 隔离、连接超时/墙钟、看门狗、哨兵/残留/崩溃重启、最小复现/`--replay`）与 FZ-07 CLI 端到端变异（`--seconds`、18 个结构化/多卷种子、越界哨兵/残留/孤儿 Worker、最小复现/`--replay`）补齐，夜间编排扩为 5 阶段；真实 5 分钟档 seed 20261228 共 **14,874,581 cases、0 anomalies、0 残留 Worker/临时目录**，Test-NightSummary 历史合计仍 6,769,866。 |
| 已修（R8，0.2.1） | R8-D1–D7 | R8-D1 修复 32pt 主窗 `FitColumnsToViewport` 崩溃（6/10/13/32pt × 760/1800 DIP 真控件 16 组回归）；R8-D2 修复 `%TEMP%` 不可写时光标构造导致的只读降级启动崩溃（系统光标兜底 + 临时目录/横幅回归）；R8-D3 定性 Engine `[worker] A3 concurrent target appearance` 为测试时序 flaky 并隔离出日常 runner（保留 `--include-flaky` 独立回归）；R8-D4 修复 32pt `HashWindow` 塌陷与 `CreateArchiveWindow` 裁切重叠（实机截图自验，新增 6/10/13/32pt 布局回归）；R8-D5 修复三窗密码显隐切换焦点（实机 33/33）；R8-D6 三处窗口构造签名改 `Window?`、`Test-InstallFlow.ps1` 退出码契约注释、`CLI_REFERENCE` 补 `--paths-file` 截断边界、确认 F6 tar 魔数偏移 257 已由既有提交修正（无代码改动）；R7-G1 实机结论修正为 **FAIL**（5 项缺陷，D-1..D-5 已由 R8-D1/D2/D4/D5 修复），R8-G1 整轮复验尚未执行；R8-D7 升版 `0.2.1` / `0.2.1.0`，对齐 README/CHANGELOG/ROADMAP，完成完整 Clean Verify（含可见 WPF 自检）、默认 fuzz 三模式、`Package-HelloZip.ps1 -Clean`、SHA-256 核对与可复现构建核验（结果见 `docs/RELEASE_RECORD_0.2.1.md`；未合并 `main`、未打 Tag、未 push/发布）。 |
| 已实现（前序提交，含于 0.2.1） | A1、A5、B1、B2、B3、B4、B5、D1、D2、D4 | ZIP 代码页覆盖（ABI 3）、`SetSize/Seek` 预算计费、CLI 参数/退出码/取消统一、JSON `schemaVersion` 与路径清单、窗口 DIP 位置持久化与夹紧、统一弹窗归属/工作区夹紧、英文文案润色均已落地并有自动化测试；B3 的 `schemaVersion`/`mtimeUtc` 由 R6-D2 补齐、`extensionList` 由 R7-D3 补齐；B4 的严格读取与边界由 R6-D2/S10 补齐。 |
| 已有覆盖（未发现产品缺陷，仅补回归） | R6-S02、R6-S03、R6-S05、R6-S06、R6-S07、R6-S08、R6-S09 | 重写归档暂存产物校验与失败保留原件、CLI 覆盖解压失败/取消/重试、配置多编码/重复键/保存失败保留原字节、归档打开失败/枚举失败/迟到切换状态、主窗 `ExecuteSafeAsync` 错误/取消/重试、分别压缩部分成功与删源/编码决策、传统 ZIP 编码列表/落盘/选中解压/重开均已由新增或既有无头用例确认。 |
| 部分完成 / 继续跟进 | E1 | E1 已有主要 P0 覆盖但逐编号对账待规划者核对；D3 的无头实现与回归、E2 的 FZ-03/FZ-07 补齐与 5 分钟实跑已在 R7-D1–D4 完成（见上两行），仅真实读屏/前台视觉与 FZ 真实异常 finding 的失败保留路径待实机或后续确认。 |
| 待确认 / 未达成（实机 / 规划） | 实机视觉与读屏（R7-G1 FAIL，R8 部分修复）、32pt 全窗布局、D1/D2 多屏、C1–C4、A2–A4、v0.3.0 | **R7-G1 实机结论为 FAIL**（D-1..D-5）；R8-D1/D2/D4/D5 已修复 `%TEMP%` 光标崩溃、32pt 主窗崩溃、32pt `HashWindow`/`CreateArchiveWindow` 布局与三窗密码显隐焦点，R8-G1 整轮复验尚未执行。**6/10/13/32pt 全窗口（含 `SettingsWindow`/`PasswordBookWindow`）无截断/无重叠仍未达成**，待 R8-G1 复验；Narrator/NVDA 真实播报、Tab 可见焦点渲染/高对比度、进度通知真实接收体验仍需实机复验；R8-D3 已将 Engine A3 偶发定性为测试时序 flaky 并隔离出日常 runner（`--include-flaky` 独立回归保留）；R7-D4 正式 5 分钟档 0 anomaly 未产出真实 finding，失败保留/异常 finding 路径待确认；D0/D3 真实窗口表现、S11/S12/S13 实机项与 32pt 设置窗/密码本窗待复验；D1 存储口径为 DIP 而非物理像素待确认；A2/A3 未实现、A4 持续跟踪；C1/C3/C4 在独立分支 `chore/ci-and-pkg-managers` 未合并，C2 Setup 自定义目录未实现；深色模式 Phase 0–2 未实施（仅保留草案于 `night_reports/R6/preserve/Palette.Dark.xaml`）。 |

## 2. 短期演进（v0.2.x 高价值迭代）

### A. 归档与安全纵深

#### A1. 传统非 UTF-8 ZIP 文件名编码覆盖（P1，Done · 0.2.1）
- **范围**：原生新增加法式导出 `HZ_SetArchiveCodePage(HZ_Archive*, uint32_t)`，对 ZIP handler 的 `ISetProperties("cp", VT_UI4)` 做转发；**保持 `HZ_ABI_VERSION = 3`**。非 ZIP 格式返回 `E_NOTIMPL`，Core 只在用户显式指定编码时调用。
- **链路**：Worker 协议 `openArchive` 增加可选 `codePage` 字段；Core `OpenArchive(..., uint codePage = 0)` 透传；GUI 打开/解压窗增加“文件名编码”（自动/UTF-8/GBK/Shift-JIS/Big5/CP437/Windows-1252）；CLI 增加对应选项并同步 `docs/CLI_REFERENCE.md`。
- **语义**：`cp` 只作用于未设置 UTF-8 flag 且无匹配 Info-ZIP Unicode Path（`0x7075`）的 ZIP 条目；`65001` 按 UTF-8；默认 0 保持现行 7-Zip HostOS/OEMCP 启发式不变。重命名/解压冲突仍走既有覆盖策略，不静默覆盖。
- **前置条件**：ABI 3 兼容性测试 + 双后端固定哈希不漂移；不引入第三方编码库（使用 Windows `MultiByteToWideChar` 由 7-Zip 内部完成）。
- **验收**：GBK/Shift-JIS/Big5 构造 ZIP 的列表与解压文件名正确；UTF-8 flag 与 `0x7075` 优先规则回归；非 ZIP 指定 `cp` 明确报错；CLI 与 GUI 编码选择路径均有自动化测试。

#### A2. 60 handler 内容探测白名单与高危二进制解析器显式开启（P1，Done · `feat/single-kernel-codecs`）
- **范围**：将 `OpenOnBackend` pass 0/1/2 的自动内容探测收敛到**安全归档 allowlist**（7z/zip/tar/rar/rar5/cab/iso/udf/wim/gz/bz2/xz/zst/br/lz4/lz5/lizard/lzip/lzma/base64/split/rpm/cpio/ar/arj/lzh/xar 等）。
- **显式开启**：PE/COFF/ELF/MachO/TE/UEFIc/UEFIf/NSIS/Compound/SWF/SWFc/FLV/MsLZ/Mub/PPMd/LP/Sparse/IHex/APM/GPT/MBR/CHM/HXS 等可执行/固件/文档/多媒体解析器默认不参与自动探测，仅通过 `--format <name>` 或 GUI“以归档方式打开（高级）”显式 opt-in。
- **前置条件**：确定高级入口的产品交互与 CLI 错误文案（未知扩展名给出清晰拒绝）；不删除 65 格式能力，仅收紧默认探测面。
- **验收**：`foo.bin`（PE/ELF/NSIS 内容）默认被拒绝，MZ 文件改名为 `.zip` 不落入 PE handler；显式 `--format PE` 可打开；60 共享 handler 表逐项标注 allowlist/opt-in 并纳入自动测试。
- **已完成**：自动探测收敛为 29 个安全归档/压缩流 handler（7z/zip/tar/Rar/Rar5/Cab/Iso/Udf/wim/gzip/bzip2/xz/zstd/brotli/lz4/lz5/lizard/lzip/lzma/lzma86/Base64/Split/Rpm/Cpio/Ar/Arj/Lzh/Xar/Z）；其余 36 个 handler（PE/COFF/ELF/MachO/TE/UEFIc/UEFIf/NSIS/Compound/SWF/SWFc/FLV/MsLZ/Mub/Ppmd/LP/Sparse/IHex/APM/GPT/MBR/CHM/HXS/APFS/HFS/FAT/NTFS/Ext/CramFS/SquashFS/Dmg/QCOW/VDI/VHD/VHDX/VMDK）默认不参与自动探测。新增附加导出 `HZ_OpenArchiveWithFormat`（保留 `HZ_OpenArchive` 原签名与 `HZ_ABI_VERSION=3`）、Worker 可选 `format` 字段、CLI `l/t/x -f/--format` 与 GUI“更多 → 以压缩包格式打开...”入口；`HZ_GetFormatInfo` 的 `flags` 最高位 `HZ_FORMAT_FLAG_AUTO_OPEN` 标注自动探测资格。合法 PE+7z SFX 仍自动以 7z 打开；65 个 handler 的分类、PE/ELF/NSIS 默认拒绝、MZ 改名 `.zip` 与显式 PE 均有回归测试。

#### A3. 解压压缩比与零字节洪水上限（P1，Done · `feat/single-kernel-codecs`）
- **范围**：在已落地的“实际写入字节硬上限”之上，增加可配置的默认上限：单文件解压上限、单次操作总解压上限、压缩比阈值（建议 >100:1 或总输出 >10 GiB 触发警告/拒绝）。
- **交互**：GUI 可确认继续，CLI 提供 `--allow-large` 显式覆盖（默认拒绝）；零字节条目也计入条目/元数据预算，避免 500k 空条目仅耗时间与 MFT 不计费。
- **前置条件**：保留现有磁盘预算/实时空间/Worker 内存上限，计费在覆盖/跳过决策后执行且失败退款；阈值常量与设置模型可测试；不得误杀正常大归档（覆盖开关可解除）。
- **验收**：高压缩比全零样本、声明大小偏小样本、大量零字节条目均在超限时立即 E_ABORT 并清理临时文件；`--allow-large`/确认路径有测试；`SECURITY.md` 已知限制条目同步更新。
- **已完成**：默认策略为单文件 4 GiB、单次总量 10 GiB、输出 ≥64 MiB 时压缩比 100:1、零字节/未知大小条目 20,000 个；真实解压预检（写盘前）与 `BudgetedOutStream` 实时检查（含 `SetSize`/`Seek` 空洞扩张）双重生效，拒绝返回 `HZ_E_EXTRACT_POLICY_LIMIT (0x8004F001)`。新增 `HZ_SetExtractAllowLarge`（`HZ_ABI_VERSION` 仍为 3）；Core `ExtractOptions.AllowLarge`、Worker 可选 `allowLarge`、CLI `x --allow-large` 与 GUI 二次确认贯通；`--allow-large` 只跳过 A3 策略，磁盘预算、实际写入硬上限、500,000 条目上限与 Worker 内存上限仍生效。`hz t`/纯数据校验不触发策略。Engine/Core/CLI/GUI 回归与 Stress 已覆盖高压缩比、伪造声明大小、零字节洪水、SetSize/Seek 旁路与确认/拒绝路径。

#### A4. 单官方 7-Zip 26.06+ 内核与 `HelloZip.Codecs.dll` 插件解耦 + 上游同步台账（P1，Done · `feat/single-kernel-codecs`）
- **已完成（方案 B）**：移除预编译且滞后的 7-Zip ZS `native/x64/7z.dll`（26.05 · v1.5.7 R1），全部 60 种容器格式（含 `7z+ZSTD/BROTLI/LZ4/LZ5/LIZARD` 及 `ZIP` method-93 `ZSTD` 解码）统一走固定官方 `native/x64/7z-official.dll`（26.06+）；新建轻插件 `src/HelloZip.Codecs/`（编译为 `HelloZip.Codecs.dll`，`/W4 /WX /SDL /guard:cf /CETCOMPAT /guard:ehcont /Brepro`），经 `SetCodecs` 挂载 Zstd `1.6.0` / Brotli `1.2.1` / LZ4 `1.11.1` / LZ5 `1.5.1` / Lizard `2.2.0` 及 6 个单流 handler（`lzip` 复用官方 LZMA 解码）。
- **已退役**：`FLZMA2` 编码器、ZS 私有加密（`XChaCha20`/`AEGIS`/`Ascon`）、`Zip+ZSTD` 写入。能力清单收敛为 **65 格式 / 30 编解码器**，保持 `HZ_ABI_VERSION = 3`。
- **持续项**：新增 [docs/UPSTREAM_SYNC.md](UPSTREAM_SYNC.md) 上游版本与 CVE 同步台账；官方 7-Zip 发布新版本后按台账升级固定 SHA-256 并通过全量验证。

#### A5. 收紧 `BudgetedOutStream` 的接口级预算计费（P2，Done · 0.2.1，Round 3 F-2）
- **范围**：让 `BudgetedOutStream` 对 `IOutStream` / `SetSize` / 越界 `Seek` 引发的文件增长同样计入实际写入硬上限（或仅暴露 `ISequentialOutStream`、对 `SetSize` 返回 `E_NOTIMPL`）；当前 7-Zip 解压路径通常只顺序 `Write`，属防御性加固。
- **验收**：构造调用 `SetSize`/越界 `Seek` 的回归测试，超预算时立即失败并清理临时文件；常规解压与可复现哈希不变。

#### A6. 原生安全编译选项与 Worker 进程缓解（P1，Done（ASan 脚本已交付，本机缺 x64 ASan 组件未实跑） · `feat/single-kernel-codecs`）
- **范围**：为 `HelloZip.Engine.vcxproj` / `HelloZip.ShellExtension.vcxproj` 增加 `/CETCOMPAT`、`/guard:ehcont`、`/Qspectre`；在 `ProcessMitigations.cs` 启用 StrictHandleCheck（无效句柄引用抛异常且永久启用）与 ImageLoadPolicy（NoRemoteImages / NoLowMandatoryLabelImages）；新增可选 `tools\Invoke-ASanBuild.ps1`，在独立 `Release-ASan` 输出与暂存 Worker 中配合 `HelloZip.Engine.Tests --fuzz archive-bytes`，不改变默认 Release 可复现构建。
- **验收**：原生构建 0 warnings / 0 errors；`dumpbin /headers` 显示 `CET compatible`、`/loadconfig` 显示 CFG 与 EH Continuation table；Worker 启动后可查询到 StrictHandle 与 ImageLoad 标志并完成 7z+ZSTD 创建/读取/校验；ASan 脚本在缺少 x64 ASan 运行时的机器上提前失败并给出组件安装提示，正常机器上可执行 fuzz。
- **本机结果**：Engine / ShellExtension 已开启并构建通过，`dumpbin` 已确认 CET/CFG/EHCONT；Worker 缓解测试通过；本机 Visual Studio 18 未安装 x64 ASan 运行时，ASan 脚本 `-CheckOnly` 明确报缺组件（未改动默认 Release）。

### B. CLI 与脚本体验

#### B1. `rn` 与非空路径退出码统一（P1，Done · 0.2.1）
- **范围**：CLI 用共享 Core `PathNameRules` 对所有位置参数做纯语法预校验（空/空白路径、`..`、绝对路径、冒号/ADS、通配符、尾点尾空格、保留设备名）→ 统一**本地化**退出 `2`。
- **边界**：引擎返回的重复路径、目录树冲突、目录移入子孙、格式拒绝仍映射 `1`；`l/t/x/h` 空路径与 `a` 空输入不再落到英文 .NET 异常（1）。
- **前置条件**：纯语法校验与引擎规则共用同一真源，禁止匹配引擎错误字符串；同步 `docs/CLI_REFERENCE.md` 第 5/6 节。
- **验收**：`rn`/`l/t/x/h/a` 空路径与非法语法均退出 2 且输出本地化；冲突/越界/保留名矩阵测试补齐；不改变正常成功路径。

#### B2. `-v --lang` 与 stdin 前纯参数校验顺序（P1，Done · 0.2.1）
- **范围**：修正 `ExtractLanguageOption` 仅当已识别到 `a` 子命令语境时才把 `-v` 当带值选项，顶层 `-v` 不再吞掉 `--lang`（`hz -v --lang en`、`hz -v --lang=zh` 正常）。
- **校验顺序**：把 `x`/`a` 中不依赖密码的校验（`-o` 空值、覆盖策略互斥、`--quiet`+`--progress`、`--append`+`--overwrite`、`-v` 冲突、append 格式限制）全部移到 `ReadPassword` 之前，避免 `--password-stdin` 先阻塞再报用法错误。
- **前置条件**：补 CLI 参数解析表驱动测试；保持 `-p --lang` 语义（值是密码）与 `--` 边界不变。
- **验收**：`-v --lang` 组合退出 0；`x/a` 用法错误 + 未关闭 stdin 管道时立即退出 2 不等待输入；文档示例与测试一致。

#### B3. `l --json` 增补 `schemaVersion` 与 ISO `mtimeUtc`（P1，Done · 0.2.1；R6-D2 补齐 `formats --json` schemaVersion，R7-D3 补齐 `extensionList`）
- **范围**：`l --json` 与 `formats --json` 增加 `schemaVersion: 1`；`entries[]` 在保留 `mtimeUtcFileTime`（FILETIME 数值）兼容字段的同时新增 `mtimeUtc`（ISO 8601 `O` 字符串）。
- **文档**：明确 `mtimeUtcFileTime` 超出 `2^53` 精度限制与 `formats[].extensions` 为空格分隔字符串，并补充 `extensionList` 字符串数组（按空格分词、保序、空值 `[]`；`extensions` 原串保留）。
- **前置条件**：不删除既有字段、不改变字段顺序承诺前先文档化；`Cli.Tests` JSON 形状断言更新。
- **验收**：JS/jq 可安全使用 `mtimeUtc`；`schemaVersion` 存在且旧字段保留；`formats[].extensions` 原串、`l --json` 与 `formats` 文本输出不变且 `extensionList` 与之一致（R7-D3 测试遍历 65 个格式并覆盖空值/多空格/保序）；文档与 `--json` 测试同步。

#### B4. `@file` / `--files-from` 响应文件（P1，Done · 0.2.1；R6-D2/S10 补齐严格读取与边界）
- **范围**：在 `Run` 入口支持 `@responsefile` 展开（UTF-8 读取、Windows 命令行/每行一参数规则明确、`@@` 表示字面 `@`、`--` 后不展开）。
- **替代**：或为 `a` 增加 `--files-from <file>`（UTF-8 每行一个路径，自动追加为 inputs；明确 BOM/空行/注释/重复路径规则）；展开后限制总参数数量/长度，超限退出 `2` 并本地化报错。
- **前置条件**：不破坏现有 `-` 字面文件名与 `--` 语义；更新 `docs/CLI_REFERENCE.md` 用法与安全限制。
- **验收**：构造 >32K 命令行长度的文件清单可成功压缩；`@@`、空行、BOM、超限与非法 UTF-8 矩阵测试通过。

#### B5. 首次 Ctrl+C 全路径优雅退出 3（P2，Done · 0.2.1，Round 3 F-3）
- **范围**：让 CLI `--password-stdin` 等待输入阶段与 `l`/`formats`/`diag` 等只读命令同样响应首次 Ctrl+C（打断阻塞读取并打印取消消息退出 `3`），避免首按被吞掉或落到退出码 `2`。
- **验收**：交互终端/未关闭管道等待密码输入时按一次 Ctrl+C 立即优雅退出 `3`；只读命令取消有自动化测试且不破坏无参数/正常输出路径。

### C. 安装器与开源分发

#### C1. 确定性 `ProductCode` / `ProviderKey` 与同版本重建语义评估（P1）
- **范围**：`HelloZip.wxs` 显式 `ProductCode="$(var.ProductCode)"`（按 `version + variant` 派生稳定 GUID）；`Bundle.wxs` 显式 `ProviderKey="$(var.ProviderKey)"`（同一变体跨版本固定、普通/自包含互异）；`Build-HelloZipInstallers.ps1` 生成并传递。Winget 的 MSI/Burn ARP key 由此长期稳定。
- **关键权衡（必须先决策再合入）**：同 `ProductCode` 的同版本重建会从当前“随机 ProductCode + `AllowSameVersionUpgrades` 触发 MajorUpgrade 替换”变成 Windows Installer 同产品维护/重装语义；推荐接受该语义并立发版规范“**任何重建必须升版本**”，禁止同版本重发不同字节的 MSI/Setup；若业务要求同版本重建仍可覆盖，则把内容哈希加入派生（会破坏 Winget 稳定化，不推荐）。
- **前置条件**：先写升级/同版本重建/变体切换测试与 `Test-InstallFlow.ps1` 扩展；确认旧 0.1.x 自动 ProviderKey 升级到 author ProviderKey 的 ARP 清理行为；清理 `installer/` 与 `Test-InstallerScripts.ps1` 固定值。
- **验收**：同版本变体切换、跨版本升级、同版本重装矩阵符合选定语义；`winget` 清单的 `ProductCode` 不再随构建变化。

#### C2. Setup 选项页 `INSTALLFOLDER` 接线（P1）
- **范围**：在 `Bundle.wxs` 声明 `Variable Name="InstallFolder" Type="string" Value="[LocalAppDataFolder]Programs\HelloZip" bal:Overridable="yes"`，`MsiPackage` 增加 `<MsiProperty Name="INSTALLFOLDER" Value="[InstallFolder]" />`。
- **升级协同**：与既有 R-01 `PinInstallFolderToPrevious` 联合：首次安装可由命令行/选项页传目录，升级仍固定沿用旧目录并明确忽略新路径；同步 `README-INSTALL` 与 CLI/安装文档。
- **前置条件**：回归 `Test-InstallFlow.ps1` 自定义目录升级（旧 A → 新传 B 被 Pin 到 A）、旧目录缺失/ACL 拒绝/盘符消失的失败提示与文档逃生路径；不破坏每用户无提权安装。
- **验收**：Setup 选项页/命令行首次自定义目录生效；升级目录固定有测试；静默安装与交互安装行为一致。

#### C3. GitHub Actions PR / Tag Draft 双流水线落地（P1）
- **范围**：按 `night_reports/backlog_v0.2.x_v0.3.0/oss_release_kit/release_workflow_draft.yml` 与 `oss_ci_and_pkg_managers.md` §2：PR 门禁收敛为单 job（`windows-latest` + `global.json` 固定 SDK + MSVC，`Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`，不上 WiX）。
- **Tag 发布**：校验标签/版本/干净树/CHANGELOG → 固定 WiX 5.0.2 → `Package-HelloZip.ps1 -Clean` → `Test-InstallerScripts.ps1` + 独立校验 7 行 `SHA256SUMS.txt`/侧文件/`SIGNING.txt` → 上传 artifact → `gh release create --draft --verify-tag`；`nightly`（完整 Verify + WPF 自检 + 三模式 fuzz）拆独立工作流；为 `v*` 标签配置 ruleset。
- **前置条件**：先在测试仓库/测试标签实跑一次 Draft Release，核对附件清单与哈希；`Publish` 人工门保留（未签名阶段不得自动公开）。
- **验收**：PR 仅跑 Verify 且 0 failed；推送 `v0.2.0` 类测试标签自动产出完整 Draft Release，失败任一步不创建 Release。

#### C4. Scoop 与 Winget 清单提审（P1，外部仓库人工门）
- **范围**：在最终 GitHub Release 产物生成后，从实际 `SHA256SUMS.txt` 与 MSI/ARP 读取最终哈希与 `ProductCode`/Burn ARP key，按 `night_reports/backlog_v0.2.x_v0.3.0/oss_ci_and_pkg_managers.md` §3/§4 的清单规范生成最终 Scoop `hellozip.json` 与 Winget 清单。
- **变体策略**：Winget 主推自包含每用户 MSI；普通版如并存使用独立 `PackageIdentifier`，避免依赖 .NET 运行时问题；Scoop 针对便携 ZIP（`persist: data`、`checkver/autoupdate`）。
- **前置条件**：C1 已落地或明确从最终产物读取占位符的发布流水线；未签名披露在 Release/Scoop notes/Winget `InstallationNotes` 一致。
- **验收**：本地 `scoop install` / `winget validate` / `winget install` / `winget upgrade` / `winget uninstall` 全流程验证后提交外部 PR；清单哈希/ProductCode 与同一批 Release 产物一致。

### D. 桌面体验与文案

#### D1. 窗口位置 / 尺寸 / 最大化持久化（含多屏/拔屏夹紧）（P1，已实现 · 0.2.1；DIP 口径与实机混合 DPI 待确认）
- **范围**：设置模型新增物理像素级 `WindowLeftPx/TopPx/WidthPx/HeightPx`、`WindowMaximized`、可选 `WindowMonitorDevice` 与保存时 `WindowDpiScale`。
- **恢复算法（纯函数可测）**：校验保存显示器是否存在 → 不存在时落到主屏/最近屏 → 按当前工作区（复用 16 DIP 边距）夹紧尺寸与位置 → 最大化仅在位置校验通过后恢复 → 最小化状态不持久化。
- **运行中响应**：监听显示设置变更（分辨率/任务栏/显示器增删）重新夹紧，避免拔副屏或改缩放后落到屏外。
- **前置条件**：不改主窗现有工作区约束与每用户 profile 兼容（旧配置无字段走默认）；多屏/混合 DPI 需 VM 或实机验证。
- **验收**：纯函数覆盖正常、越界、拔屏、跨 DPI、最大化和最小化场景；实机验证副屏拔出/分辨率变化重启后窗口在主屏可见且尺寸合理。

#### D2. 多屏弹窗归属细节（P1，已实现 · 0.2.1；真实多屏/任务栏变更待确认）
- **范围**：按 `audit_wpf_a11y_multidpi.md` §1：`ApplyDialogOwner` 对最小化主窗返回 `null`（独立居中 + `ShowInTaskbar=true`）或先恢复主窗；把仍直接 `Owner = owner` 的 7 个弹窗统一收口到 `ApplyDialogOwner`。
- **位置策略**：`ConstrainToWorkArea` 夹紧 `Left/Top` 而不只 Min/Max；`LocationChanged` 重算合并节流并按目标显示器 DPI（`MonitorFromWindow`/`DpiChanged`）计算；监听 `SystemEvents.DisplaySettingsChanged` 处理同 DPI 工作区变化；修正 `SourceInitialized` 计算时机与启动期原生 `MessageBox` owner 一致性。
- **前置条件**：D1 的窗口放置模型与工作区纯函数先行；交互决策“跨屏拖拽时是否延迟恢复声明尺寸”需产品确认。
- **验收**：主窗最小化时右键菜单触发弹窗可见且不屏外；全部弹窗走统一归属；多屏/改缩放/任务栏变更矩阵无屏外弹窗。

#### D3. 剩余无障碍 P1（P1，Done · 0.2.1；无头实现与回归完成，真实读屏/前台视觉待 R8-G1 实机复验）
- **范围**：按 `audit_wpf_a11y_multidpi.md` §2.8：补齐 5 处无可见焦点样式（Slider、设置导航项、2 个创建窗按钮样式、`JoinedInputButtonStyle`）。
- **标注与命名**：`PasswordBookWindow`/`HashWindow`/`CreateArchiveWindow` 列表行补 `AutomationProperties.Name`；4 个浏览按钮给可区分名称；密码显示切换后焦点转移合理；`SplitWindow`/`AdvancedOptionsWindow`/`HashWindow` 表单补齐 `LabeledBy`。
- **字号与图标**：4 处硬编码字号（含密码本上移/下移按钮图标字体与字号）改动态资源并走 `AppIconFont` 或 Fluent 图标。
- **前置条件**：沿用已有无头 STA 测试结构；新增文案同步 zh-Hans/en `.resw` 与 C# 回退文案。
- **验收**：上述每项有静态/无头测试守护；键盘 Tab 全链路可见焦点；屏幕阅读器名称与标签无歧义；6–32pt 字号无截断。**R7 落地**：R6-S11/S12 完成密码显示焦点、浏览按钮名称与关键组合按钮局部无障碍；R7-D1 完成 Split/AdvancedOptions/Hash 9 控件 `LabeledBy`、密码本/哈希结果/创建预览列表行与容器可读名称、Slider 与 `SettingsNavItemStyle` 可见键盘焦点/禁用态/四态区分且不挤动布局；R7-D2 完成标题/进度文字/密码本上下移按钮动态字号/`AppIconFont`/`AppIconSize`、只读横幅原因去重与 ProgressWindow 读屏名/克制通知，并在 zh-Hans/en 与 6/10/13/32pt 真实控件上断言名称不丢。无头 App 套件 112→116、最终 R7-D5 统一门禁 403 passed / 0 failed。**R7-G1 实机 FAIL**（D-3 32pt 主窗崩溃、D-4 32pt `HashWindow` 塌陷、D-5 32pt `CreateArchiveWindow` 裁切重叠等）；R8-D1 修复 32pt 主窗崩溃、R8-D4 修复 `HashWindow`/`CreateArchiveWindow` 32pt 布局并实机截图自验、R8-D5 修复三窗密码显隐焦点（实机 33/33）；**6–32pt 全窗口（含 `SettingsWindow`/`PasswordBookWindow`）无截断/无重叠仍未达成**，需 R8-G1 整轮复验；真实屏幕阅读器播报与 Tab 可见焦点渲染仍待实机确认。

#### D4. 择优合入 70 条英文母语润色建议（P1，Done · 0.2.1，分批）
- **范围**：从 `night_reports/backlog_v0.2.x_v0.3.0/audit_en_ux_copy.md` 的 70 条建议（术语一致性、中式英语/直译、单复数与标点）中择优分批合入 `en/HelloZip.resw`，优先 P0/高频界面。
- **约束**：避让测试固定文案（`Open archive`/`Test archive`/`Smart extract`/`Smart extract to folder`/`File hashes`/`New archive`）与 `Settings.ZoneIdTitle` 必须保留 `Zone.Identifier` 子串；每条同时核对 `zh-Hans` 含义与 `{0}` 占位符一致。
- **前置条件**：逐条评审不改变功能语义/安全提示；保留 `CodeFallbackTextsMatchZhHans`、`ZhEnResourceParity` 等本地化守卫。
- **验收**：每批仅改 `.resw` 与必要回退文案；全量本地化测试与 UI 防截断测试通过；剩余条目在报告中标记接受/拒绝及原因。

### E. 质量与防回归

#### E1. 补齐 P0 测试盲区（P0，已有覆盖 · 部分编号待核对；0.2.1）
- **范围 1 — Worker 中途被杀 GUI/CLI 恢复（WB-01/02/03/06/07）**：`openArchive`/`getEntries` 中途杀 Worker 后保留原视图/地址栏还原/加载态消失/可重试；压缩与解压中途杀 Worker 后 CLI 退出码、暂存 `.hz-tmp-*`/`hz-ext-*` 提示与清理、无孤儿 Worker；GUI 错误弹窗/状态机复位。
- **范围 2 — 真实多卷缺卷/损坏（MV-01/02）**：引擎级真实 7z/zip 分卷缺 `.002`/缺尾卷/零字节卷/多余 `.005`/同长度损坏/加密头卷集；断言 `t` 失败、`x` 不留下已提交损坏文件、CLI 退出码 `1`（不得误报 `3` 密码错误）、输出目录零文件。
- **范围 3 — `profile.json` 异常变体（PR-01/PR-07 等）**：UTF-8/UTF-16/UTF-32 BOM 合法 profile 正常加载；超大 profile（如 64 MB/512 MB）在读取前设合理上限（建议 4–16 MiB）fail-closed，不 OOM/不长时间卡启动；同步盘点仅空白/仅 BOM/重复键/深嵌套/尾随垃圾。
- **范围 4 — NUL 与特殊字符密码（PW-01 及周边）**：嵌入 `\0` 必须显式拒绝（避免 C 回调 `wcslen` 静默截断），CR/LF/Tab、首尾空格、引号/反斜杠/分号/等号、`-` 开头、孤立代理/组合字符/双向控制符、4096 多字节密码跨 GUI/CLI/Worker/7z 往返与不回显；`--password-stdin` 的 BOM/空行/超长/多行边界。
- **范围 5 — 协议/解析层 P0（OT-01~05）**：Worker 帧畸形矩阵、C++ `ParseOptions`、`HZ_GetItemInfo` 元数据、C# `CliArguments`/`ExtractLanguageOption`/`AppOptions` 的表驱动边界。
- **前置条件**：仅加测试与必要的 fail-closed 小修复；不修改既有行为除非确认缺陷；压测/慢用例用 Trait/Category 隔离，避免拖慢日常 `dotnet test`。
- **验收**：每个编号至少有 1 个确定性回归用例；全部在 5 个 runner 中通过；发现的缺陷记录到报告并按最小修复单独提交。

#### E2. 零新依赖的 5 分钟夜间 Fuzzing（FZ-01~07，P1，Done · 0.2.1；R7-D4 补齐 FZ-03/FZ-07 与 5 阶段编排，5 分钟实跑通过）
- **范围**：按 `design_fuzzing_and_coverage.md` §3 落地 `tools/Invoke-NightFuzz.ps1 -Minutes 5 -Seed <date>`（墙钟硬截止、隔离 `%TEMP%\HelloZip.NightFuzz\<run>\`、异常/超时/残留/新增 Worker 校验、失败保存最小复现），在现有测试 exe 增加 `--fuzz` 模式，不引入新外部依赖：
  - `FZ-01` C++ 路径规则（`SanitizeEntryPath`/`ValidateArchivePathSegment`/`SplitLinkPath` 等，in-process 快速循环）；
  - `FZ-02` C++ 选项解析（`ParseOptions` 及 `raw=`/分卷/线程/等级边界）；
  - `FZ-03` 归档字节/元数据变异（Worker Job Object 隔离、独立超时）；
  - `FZ-04` C# CLI 参数（`CliArguments`/`ExtractLanguageOption`/`AppOptions`，in-process + 抽样 `hz`）；
  - `FZ-05` Worker 协议帧（`JsonFrameStream` 进程内 + 真实管道畸形帧）；
  - `FZ-06` profile/分卷清单/密码本 JSON 与 `.resw` XML/SFX PE 文档解析（Core 进程内）；
  - `FZ-07` CLI 端到端变异（增强 `tools/fuzz_archives.py`：`--seconds`、结构化恶意种子、越界哨兵、残留检查、最小复现）。
- **前置条件**：`HelloZip.Cli.Tests` 获得必要 `InternalsVisibleTo`/内部入口；保持 `fuzz_archives.py` 默认 504 例语义与夜间 CI 兼容；新增 fuzz 为 opt-in，不进入日常 `Verify` 门禁，稳定后接入 nightly。
- **验收**：5 分钟档 0 anomaly 或产出可复现最小样本；结束时无 `HelloZip.Worker.exe` 残留与 `%TEMP%` 残留；报告记录每阶段例数/种子/耗时。**R7-D4 落地与实跑（2026-12-29）**：Engine `--fuzz archive-bytes`（FZ-03，Worker Job Object 隔离、4 秒连接超时/12 秒墙钟、14 个种子、字节+结构化元数据变异、看门狗/哨兵/残留/Worker 崩溃重启检测、最小复现与 `--replay`）；`tools/fuzz_archives.py`（FZ-07，`--seconds`/`--structured-seeds`/`--findings-dir`/`--replay`，18 个结构化/多卷种子，越界哨兵/残留/孤儿 Worker 检查）；`Invoke-NightFuzz.ps1` 5 阶段顺序单并发（engine 50s / archive 90s / cli 30s / core 60s / e2e 70s），`Test-NightSummary.ps1` 110 passed / 0 failed、历史规范合计仍 6,769,866；最终 HEAD `76898ad` 的 5 分钟档 `-Minutes 5 -Seed 20261228`：**14,874,581 cases、0 anomalies、0 崩溃/挂起、RESIDUE workers=0 staging=0 temp=0**。真实异常 finding 的失败保留路径未在正式全绿档触发，留待确认。

## 3. 中期大版本规划（v0.3.0）

### 3.1 深色模式与系统高对比度三阶段路线（不引入第三方主题库）

- **Phase 0：调色板解耦与动态化（无视觉变化，先立架构）**
  - 将 `Theme.xaml` 调色板拆出为 `Palette.Light.xaml`（语义 key 约 25–35 个），`App.xaml` 合并 `Theme.xaml` + `Palette.Light.xaml`。
  - 将 `Theme.xaml` 123 处 + 15 个窗口 XAML 130 处调色板画刷引用全部由 `StaticResource` 改为 `DynamicResource`（只动画刷 key，不动样式/模板/字体/Effect 的 262 处 `StaticResource`）。
  - 清理 60 处调色板外硬编码 hex（含 `PrimaryButtonTemplate`/`DangerButtonTemplate` 焦点边框与主窗图标画刷），统一语义焦点环 `FocusRingBrush`/`FocusRingOnAccentBrush`。
  - 测试断言调色板 key 集合一致、XAML 无调色板外 hex、画刷引用均为 `DynamicResource`。
- **Phase 1：跟随系统 / 手动深色（v0.3.0 主体）**
  - 设置模型增加 `ThemeMode`（`0=跟随系统`、`1=浅色`、`2=深色`，默认 0），`SettingsStore` 读写 `Options\ThemeMode` 并按既有 `Normalize`/diff/重置约定处理；zh-Hans/en 各补约 6–8 个 `Loc.Settings.Theme*` 键（1:1 对齐）。
  - 新增 `ThemeService`：解析系统深浅色（`AppsUseLightTheme` 注册表/`SystemParameters` 回退）、按 `(ThemeMode, systemDark)` 解析 effectiveDark 纯函数、应用调色板；订阅 `SystemEvents.UserPreferenceChanged` 实时跟随。
  - `WindowAppearanceHelper.ApplyModernChrome` 支持 dark 参数与 `DWMWA_USE_IMMUTABLE_DARK_MODE`，已开窗口 `ReapplyChrome`（含标题栏/`WM_ERASEBKGND` 无白闪）；`MessageDialog` 与 7 处启动 `MessageBox` 一致。
  - 深色半透明填充改浅色 alpha（如 `#14FFFFFF`/`#3DFFFFFF`），逐窗口实机验收无不可见控件。
- **Phase 2：高对比度与无障碍补齐**
  - 检测 `SystemParameters.HighContrast`（及 `SystemParameters.HighContrastKey`），高对比度下使用系统 `SystemColors`/专用 HC 调色板，跳过 DWM 标题栏颜色覆盖。
  - 逐控件验证按钮/输入框/列表/菜单/焦点环/ToolTip/进度条/滚动条可辨识；补自动化契约（主题切换往返、HC 解析纯函数、chrome 重刷）。
- **前置条件与验收**：按 Phase 0 → 1 → 2 独立原子提交，每阶段全量测试与 0 警告；不引入第三方主题库；不改变浅色外观与现有交互习惯；每阶段给出实机多屏/深色/高对比度验收截图。

### 3.2 网络共享 / 慢盘场景的按需异步防抖（P2，先测量后立项）

- **现状实测**（`night_reports/backlog_v0.2.x_v0.3.0/v0.2.0_perf_baseline.md`）：本地列表选中 `Directory.Exists/GetLastWriteTime` 仅 **0.027–0.055 ms/次**，创建窗逐键 `File.Exists` 均值 **0.076 ms/次**（微基准命中 13.86 µs/未命中 9.92 µs），本地处于噪声级；仅 UNC/离线重定向/慢网络共享有放大为数十毫秒至超时级卡顿的静态风险。
- **触发条件**：仅在取得真实 SMB/离线网络目录测量数据（例如单次 >50 ms 或 UI 帧掉 >100 ms）后启动，不在本地路径上做无收益改动。
- **计划**：列表选中改为缓存目录时间戳或异步/非关键状态更新；创建窗 `TextChanged` 的 `File.Exists` 改为异步/防抖并丢弃过期结果。
- **验收**：本地交互保持即时响应；慢网络模拟下无 UI 线程长阻塞；取消/关闭无悬挂、无临时线程泄漏测试。

## 4. 明确不做与条件延后项（Non-Goals / 决策备忘）

以下决策已有实测或架构依据，除非前提发生根本变化（商业签名到位、打包形态改变、慢网络实测数据成立），否则**不重复立项**：

| 项目 | 结论 | 依据 / 重新评估条件 |
|---|---|---|
| Windows 11 一级右键菜单（Sparse Package / MSIX `IExplorerCommand`） | **No-Go（当前不做）** | 稀疏包/一级菜单需商业可信 Authenticode 签名；自签名需管理员导入证书并破坏现有每用户无提权安装模型，且带来侧载/长期维护成本。继续使用单一 `ContextMenuHandlers` 经典菜单（Win11 在“显示更多选项”中可见）。仅当获得商业证书且安装模型可接受改变时重评。 |
| `PublishReadyToRun`（R2R） | **不启用** | A/B 实测便携冷启动仅省 **15–33 ms（约 3–5%）**，全量 R2R 包体增 **10–14%**；干净构建可一致但非干净增量构建导致 `Core.dll` 哈希漂移，破坏可复现门禁。首窗 ~580 ms 主导成本仍在 XAML/资源/系统初始化，收益不抵代价；仅当启动策略整体重做且坚持干净构建门禁时评估 App+Core 子集。 |
| `FontHelper.GetSystemFontMap` 重写 | **不优先折腾** | UI 线程实测仅约 **12 ms（启动 ~2%）**，收益极低；改字体枚举/缓存会引入多语言字体回退风险。仅在启动剖析出现新的字体瓶颈证据时再看。 |
| 32 位 / ARM64 / 纯 MSIX 形态 | **维持不做** | 双 7-Zip 原生后端与 Shell 扩展为固定 x64 PE；项目定位 Windows x64 桌面归档工具。纯 MSIX 与每用户无提权/CLI 便携分发及 Shell 集成目标冲突；ARM64/32 位需上游原生二进制与完整测试矩阵，当前无需求与维护能力。 |

---

**维护约定**：路线图条目完成后移入 `CHANGELOG.md` 并在此标记 Done/移除；新增决策先改第 4 节并附测量或审计依据；实现计划引用本文件编号（A1/B3/FZ-05 等），避免在多个文档复制路线图。
