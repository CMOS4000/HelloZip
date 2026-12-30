> **归档副本说明**：本文是 `night_reports/helium_nanazip_comparison_20261230.md` 的产品文档副本，保留 2026-12-30 的对比快照；A4/A2/P1-1 的落地状态见 [README](README.md)。本地原始报告保持未改动。

# HelloZip 与 NanaZip（7.0 / `4dde0560`）源码对比与借鉴清单

- **整理时间**：`2026-12-30`（本地协作文档，不进入产品提交与发布包）
- **对比基线**：
  - **HelloZip**：`feat/phase1-enhancements@ef968a6e493c4c9cc9610af7c527824c01d231f5`（当前 `Directory.Build.props` 为 `0.2.2`）
  - **NanaZip**：官方 `M2Team/NanaZip` `4dde0560f9926016248a9c7fdc23709f0a99b15e`（**7.0 / 2612.1**，`2026-12-19`）
- **注**：HelloZip 的 `PROVENANCE.md` 所记录的旧工作树上游基线同为 `4dde0560f9926016248a9c7fdc23709f0a99b15e`。本文仅作工程与产品规划参考，不改变 `docs/ROADMAP.md` 已确认的 Non-Goals；如需将任一条目立项，请先更新 `docs/ROADMAP.md`。

---

## 一、NanaZip 如此出名的核心原因

1. **零门槛分发 + Windows 11 一级右键菜单**：Microsoft Store（Release/Preview 双通道）+ 签名 MSIX + Winget 官方包，无 SmartScreen 警告、可自动更新；通过 MSIX `windows.fileExplorerContextMenus` 与原生 `IExplorerCommand` 实现合法的 Windows 11 一级右键菜单（`NanaZip.UI.Modern/NanaZip.ShellExtension.cpp`、`NanaZipPackage/Package.appxmanifest`）。
2. **零成本替代 7-Zip**：清单注册 `7zFM.exe` 执行别名（`uap8:AllowOverride="true"`），同时支持 **x64 + ARM64** 与 **79 种语言**（`NanaZipPackage/Strings/`）。
3. **现代 Windows 观感与原生深耕**：Mica 材质、XAML Islands、Per-Monitor DPI、多语言 GUI SFX，并以 1,398 行 `K7User/K7UserDarkMode.cpp` 给经典 Win32 控件补齐深色模式。
4. **比 7-Zip 更全的算法与只读格式矩阵**：源码级同步 7-Zip 26.06，集成 Windows CNG + RHash v1.4.7 + xxHash v0.8.4 + GmSSL SM3 提供 **40+ 种哈希算法**，并新增 **18+ 种只读镜像/现代格式**（`exFAT`、`ZFS`、`littlefs v1/v2`、`ZealFS v1/v2`、`Storage Spaces`、`WOF`、`SafeTensors`、`GGUF`、`PRI`、`Registry Hive`、`.NET Single File`、`asar`、`WASM`、`NE/LE`、`SxS`）。
5. **企业级安全治理与长期信用**：持续迭代 5 年（自 2021-08-31），提供 `HKLM\Software\Policies\M2Team\NanaZip` 组策略（含 ADMX/ADML 模板）、`Section 508` 无障碍符合性报告、`Documents/UpstreamSynchronization.md` 上游与 CVE 回移植台账、ASan 构建脚本（`BuildAllTargetsWithSanitizers.cmd`），以及完整的二进制利用缓解。

---

## 二、核心维度对比

| 维度 | HelloZip（`ef968a6`） | NanaZip（7.0 / `4dde0560`） | 优势方 |
|---|---|---|---|
| **体量与依赖** | `src/` 约 54.5k 行、**0 第三方 NuGet**；`tests/` 约 34.4k 行 | 庞大的 C++/WinRT + Mile.* + NuGet 生态；外置 `M2Team/K7Tests` | 各有侧重（HelloZip 极简自闭环） |
| **分发与签名** | 未签名 MSI/Setup/便携 ZIP | Microsoft Store + 签名 MSIX + Winget | NanaZip |
| **Win11 右键菜单** | 经典 `ContextMenuHandlers`（二级菜单） | MSIX + `IExplorerCommand` 一级菜单 | NanaZip |
| **便携 / 离线体验** | 一等公民（含 `TempFallback` / `ReadOnlyMemory` 降级） | 官方明确便携版仅调试/WinPE 用，无菜单/关联；Store 曾踩 Desktop Bridge 文件虚拟化坑（7.0 再次关闭 `FileSystemWriteVirtualization`） | HelloZip |
| **CPU 架构 / 语言** | x64 / 2 种语言（`zh-Hans`、`en`） | x64 + ARM64 / 79 种语言 | NanaZip |
| **7-Zip 内核维护** | 固定双二进制 DLL（官方 26.06 + **滞后的 ZS 26.05**），且留有 LGPL 固定哈希用户替换合规待办 | 源码级同步 26.06；7.0 重构出 `NanaZip.ZS.Codecs` 隔离额外编解码器并移除未维护的 FLZMA2 编码器 | NanaZip |
| **进程隔离 / 沙箱** | **独立 `HelloZip.Worker.exe`** + Job Object + 管道服务端 PID 校验 + 崩溃不影响 UI | 同进程解析；靠禁动态代码/子进程与硬件缓解防护 | HelloZip |
| **原生二进制缓解** | `/guard:cf`（CFG）、`SDLCheck`；缺 `/CETCOMPAT`、`/guard:ehcont`、ASan 脚本 | CFG + CET 影子栈 + EHCont + Signed Returns + StrictHandleCheck + NoRemoteImages + NoLowMandatoryLabelImages + ASan 脚本 | NanaZip |
| **攻击面策略控制** | 靠代码固定 LZX 路由，缺通用 allowlist/blocklist（路线图 `A2`） | `K7Base/K7BasePolicies.cpp`：`AllowedHandlers`/`BlockedHandlers`、`AllowedCodecs`/`BlockedCodecs` + ADMX/ADML | NanaZip |
| **解压/写入纵深安全** | 句柄相对创建/解压/发布（`FILE_RENAME_INFO::RootDirectory` + `OBJ_DONT_REPARSE`）、`BudgetedOutStream` 写入硬上限、`.hz-lock` 锁、DPAPI 密码本、同步 `FileCommitted` 写 MotW | 依赖 7-Zip 主线修复 + CVE 回移植 + `WriteZoneIdExtract` 策略 | HelloZip |
| **UI 与日常功能** | 统一自研 WPF（主窗/创建/解压/设置/密码本/哈希/分卷）；设置导出导入、排除规则、自动测试、一步复合 TAR、固实块大小推荐 | 7-Zip 22.01 文件管理器骨架 + XAML Islands 外壳 + Mica | HelloZip |
| **自动化质量门禁** | 仓库内一键 Clean 构建 + 424 单测 + Stress + 5 阶段 Fuzz + `%TEMP%` 残留审计 | 外置 `M2Team/K7Tests`（x64/ARM64 CI）+ ASan 构建 | 各有千秋 |

---

## 三、HelloZip 值得借鉴的清单（按 ROI 与优先级排序）

### P0（建议在 `0.3.x` 优先立项）
1. **Handler / Codec 白名单与显式 opt-in（对应 `ROADMAP.md` `A2`）**
   - 借鉴 `K7Base/K7BasePolicies.cpp` 的 `AllowedHandlers` / `BlockedHandlers` 模型。
   - 在 `HelloZip.Engine` 的自动探测入口收敛为安全归档 allowlist；PE/ELF/MachO/NSIS/Compound/SWF 等非归档二进制解析器默认不参与自动探测，仅通过 `--format <name>` 或高级入口显式 opt-in。
2. **上游同步台账与 ZS 解耦方案（对应 `ROADMAP.md` `A4`）**
   - 短期：建立类似 `Documents/UpstreamSynchronization.md` 的版本与 CVE 同步台账，明确官方 7-Zip、7-Zip ZS、BLAKE3、xxHash 版本与安全状态。
   - 长期：评估借鉴 `NanaZip.ZS.Codecs` 思路——以官方 7-Zip 26.06+ 为核心，将 Zstd/Brotli/LZ4/LZ5/Lizard 作为独立编解码器插件集成，彻底消除“滞后 ZS `7z.dll`”与 LGPL 固定哈希替换争议；同时实测评估是否需要保留 FLZMA2（NanaZip 7.0 因官方 LZMA2 已足够快而移除了它）。

### P1（高价值安全与体验加固）
3. **原生安全编译选项 + ASan Fuzz 构建门禁**
   - 在 `HelloZip.Engine.vcxproj` / `HelloZip.ShellExtension.vcxproj` 评估开启 `/CETCOMPAT`、`/guard:ehcont`（以及 `/Qspectre` 兼容性评估）。
   - 新增类似 `BuildAllTargetsWithSanitizers.cmd` 的可选 ASan 构建脚本，配合 `HelloZip.Engine.Tests --fuzz archive-bytes` 提升原生内存漏洞检出率。
   - 在 `HelloZip.Worker/ProcessMitigations.cs` 实测评估补充 `ProcessStrictHandleCheckPolicy` 与 `ProcessImageLoadPolicy`（`NoRemoteImages` / `NoLowMandatoryLabelImages`），确认与 .NET CLR 及本地 DLL 加载兼容。
4. **补齐高频哈希算法**
   - HelloZip 现有 6 种（CRC32/CRC64/SHA-1/SHA-256/BLAKE3/XXH64）；优先评估补充 **MD5、SHA-512、BLAKE2b、XXH3**（不必追求 40+ 冷门算法）。
5. **Winget 稳定性与无障碍声明（对应 `ROADMAP.md` `C1`）**
   - 落地确定性 `ProductCode` / `ProviderKey`，为后续 Winget/Scoop 分发铺路；在完成前台读屏实机复验后补充精简的无障碍说明文档（借鉴 `Section508` 意识）。

### P2（按需评估）
6. **社区多语言扩展机制**：若开放社区翻译，借鉴 `NanaZipPackage/Strings/` 的目录化 `.resw` 贡献与校对流程。
7. **按需求审慎增加少量只读格式**（如 `.asar`、`exFAT`）：仅在明确用户需求且配合 `A2` allowlist/opt-in 后再引入，避免盲目扩大解析器攻击面。

---

## 四、明确不照搬的部分（保护 HelloZip 自身优势）
- **不照搬 `K7BaseMitigations.cpp` 的 `Detours` 挂钩拦截表**（为全进程禁用动态代码而挂钩 `NtMapViewOfSection` / `VirtualAlloc` 并硬编码拦截输入法/Proxifier/ExplorerPatcher）：HelloZip 已拥有更干净的独立 `HelloZip.Worker.exe` 沙箱隔离。
- **不盲目堆砌 18+ 种小众文件系统/AI/可执行镜像只读 handler**（如 `ZealFS`、`littlefs`、`Storage Spaces`、`GGUF`、`SafeTensors`）：与聚焦安全归档的定位不符，且显著增加解析器攻击面。
- **不放弃纯 WPF 与一等公民便携模式**：NanaZip 依赖 7-Zip 22.01 老主窗 + XAML Islands；HelloZip 统一的 WPF 界面与无虚拟化坑的便携/MSI 体验本身就是差异化亮点。
- **在商业签名/Store 决策前不切换 MSIX、暂不立项 ARM64**：继续遵循 `docs/ROADMAP.md` 第 4 节已确认的 Non-Goals。
- **不与本次 `0.3.0` 发版捆绑大重构**：先闭环 `P2-1`～`P2-7` 并冻结功能、验收发版，再按 `0.3.x` / `0.4.0` 节奏分批实施上述借鉴项。

---

## 五、参考来源
- 本地只读参考克隆：`NanaZip`（commit `4dde0560f9926016248a9c7fdc23709f0a99b15e`）
- 重点核对文件：`ReadMe.md`、`NanaZipPackage/Package.appxmanifest`、`NanaZip.UI.Modern/NanaZip.ShellExtension.cpp`、`K7Base/K7BaseMitigations.cpp`、`K7Base/K7BasePolicies.cpp`、`Documents/Policies.md`、`Documents/UpstreamSynchronization.md`、`Documents/ReleaseNotes.md`、`BuildAllTargetsWithSanitizers.cmd`、`NanaZip.Project/NanaZip.Project.Runtime.props`、`.github/workflows/BuildBinaries.yml`。
