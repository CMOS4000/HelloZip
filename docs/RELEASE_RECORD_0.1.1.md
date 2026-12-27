# HelloZip 0.1.1 发布验收记录（Release Record）

- **适用版本**：`0.1.1`（补丁版本，上一版本 `0.1.0`；0.1.0 完整记录见 [RELEASE_RECORD_0.1.0.md](RELEASE_RECORD_0.1.0.md)）
- **验收日期**：2026-12-27
- **代码基线**：`HEAD fae574f` + 未提交工作树（0.1.1 修复：哈希校验单遍多算法与进度、经典 `IContextMenu` 右键菜单去闪烁、版本号与文档同步；未执行 `git commit` / `tag` / `push`，见第 5 节）
- **构建机**：Windows 11 IoT 企业版 LTSC `10.0.26100`（x64）；Intel Core Ultra 5 228V；31.5 GiB RAM
- **工具链**：.NET SDK `11.0.101`（`global.json`）、MSVC `PlatformToolset v145`（VS 18）、Windows SDK `10.0.26100.0`、WiX `5.0.2`、Python `3.14.10`
- **产物目录**：`artifacts\package\`（`artifacts/` 不入库）
- **填写说明**：本记录在 0.1.0 验收记录基础上按 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) 复测更新，用于 0.1.1 补丁交付。自动化/脚本可验证项均已执行并记录实际结果；未在本轮重复执行的可选项明确标注沿用基线；用户明确暂缓的签名仍披露为 `UNSIGNED`。问题背景与修复记录见 [PRE_RELEASE_REVIEW.md](archive/PRE_RELEASE_REVIEW.md) 第七节。

---

## 1. 构建与测试

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 1.1 | Clean 全量验证 | `tools\Package-HelloZip.ps1 -Clean` 内部调用 `tools\Verify-HelloZip.ps1 -Clean` | 退出码 0；原生与托管 0 警告 0 错误；Engine 148 / Core 51 / App 68 / CLI 22 / ShellExtension 8 = 297 次执行（231 个用例）；WPF 自检 `status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`cancel_workflow_ok=True`、`startup_command_ok=True`、`language_switch_ok=True`、`screenshot_ok=True`、`abi=3`、65 格式 / 36 编解码器 | 全部满足；`HelloZip verification: ALL PASS (Release, clean full rebuild)`；日志见 `artifacts\verify\logs\` 与 `artifacts\verify\wpf-self-test-Release.txt` | PASS |
| 1.2 | 安装脚本静态检查 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1` | 退出码 0，输出 `PASS  Build/packaging/WiX checks...` | 退出码 0，断言全部通过（含 SFX 固定哈希、自包含变体预处理条件、payload 白名单、扩展名/CLSID 对齐、Test-InstallFlow 自包含覆盖断言） | PASS |
| 1.3 | 模糊测试（三种模式） | 先完成构建 `hz.exe`，依次运行 `python tools\fuzz_archives.py --mode t`、`--mode l`、`--mode x` | 每种模式 `seeds=14 expected=14`、`mutants=504`、`anomalies=0`、退出码 0 | 本轮修复未改动归档引擎/解析路径，未重跑；沿用 0.1.0 基线结果（`t` / `l` / `x` 各 504 例、`anomalies=0`） | 沿用基线 |
| 1.4 | 模糊测试（加量，可选） | `HZ_FUZZ_PER_SEED=144` 运行 | 可选 | 未执行（可选加量；默认三模式已通过） | N/A |
| 1.5 | 版本号一致 | `hz --version`；核对 `Directory.Build.props`、`HelloZip.exe` 产品版本、安装器与 `artifacts\package\` 文件名、`installer\Payload.wxi` | 输出 `hz 0.1.1`；`ProductVersion` 以 `0.1.1` 开头；`Directory.Build.props`、MSI/Burn、ZIP/清单文件名为 `0.1.1`；`Payload.wxi` 使用 `shell\0.1.1` | `hz 0.1.1`；`HelloZip.exe` `ProductVersion=0.1.1+fae574f056fd3a3cb84f6b7280cfc7832f474f26`（`+` 后为当前 HEAD；最终提交后必须重建）、`FileVersion=0.1.1.0`；产物名均为 `HelloZip-0.1.1-x64-*`；`installer\Payload.wxi` 已更新为 `shell\0.1.1\HelloZip.ShellExtension.dll` | PASS（待最终提交后重建） |
| 1.6 | 打包与校验和 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean` | 退出码 0；生成 Portable ZIP、框架依赖版与自包含版 MSI/Setup EXE、两个 payload 清单及校验和文件；自包含 payload 校验 `coreclr.dll`/`hostfxr.dll`/`hostpolicy.dll`/`PresentationFramework.dll` 与三份 `includedFrameworks` runtimeconfig；MSI ICE 校验通过；Burn 内嵌 MSI 与产物 SHA-256 一致 | 退出码 0；生成全部 7 类发布文件（见第 4 节）及 5 个 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`；框架依赖 payload 65 文件/16 目录，自包含 payload 460 文件/29 目录；ICE 校验与 Burn 一致性检查通过；`SHA256SUMS.txt` 7 项逐个复核一致 | PASS |
| 1.7 | 可复现构建（可选） | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1` | 退出码 0；12 个关键二进制在连续两次 Clean 构建中全部 `MATCH` | 可选脚本本轮未重跑（0.1.0 基线 12/12 `MATCH`；本次改动后的二进制已通过 Verify/Package 复核但未做双 Clean 对比） | 沿用基线（可选） |
| 1.8 | 原生静态分析（可选） | 按 `docs\STATIC_ANALYSIS.md` 第 2 节命令对 Engine 与 ShellExtension 运行 MSVC `/analyze` | 0 告警 0 错误（或记录告警与处理结论） | ShellExtension（重写后的 `IContextMenu` 实现）按命令复跑并修复 `C26813` 后 0 告警 0 错误；Engine 未改动，沿用 0.1.0 基线 0 告警 | PASS |

---

## 2. 真实场景

> 自动化测试/基线脚本覆盖的条目给出证据；依赖真实桌面交互或外部环境的条目明确标注未执行。详细自动化覆盖见 `README.md`“质量验证”与 `CHANGELOG.md` 0.1.1 章节。

### 2.1 大目录、归档浏览与慢共享

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.1.1 | ≥5 万文件目录浏览与归档切目录 | 准备 5 万文件目录/大归档并浏览、滚动、切换目录、取消 | 界面保持响应；取消保持原视图；目录切换不重复全量扫描 | 自动化覆盖：App `FileSystemListServiceBackgroundAndCancellation`、`MainWindowDirectoryLoadsDiscardStaleAndCanceledResults`、`ArchiveEntryIndexMatchesProjectionAndCaches`（40,000 条目 4,000 次前缀查找、20 次导航仅构建一次索引）通过；GUI 人工滚动/取消走查未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.1.2 | 5 万文件压缩与解压 | 对大目录执行压缩/解压 | 进度正常、可取消；结果一致 | CLI/Core/基准路径：`Measure-Baseline.ps1` `small-7z-create` 2.62 s、`small-7z-test` 0.51 s、`small-7z-extract` 19.40 s（优化后；rc=0，Worker 峰值 WS 102.3 MB，50,000 文件）；GUI 人工走查未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.1.3 | 慢盘或 UNC 共享（人工确认；需可用 SMB 共享或限速磁盘） | 在 UNC/慢盘浏览、打开归档、解压 | 界面不长时间无响应；失败明确提示并保持原视图 | 本机无可用 SMB 共享/限速盘，未执行；失败保留原视图逻辑由 App 异步测试覆盖 | 未执行（需环境人工确认） |

### 2.2 取消 / 暂停 / 恢复

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.2.1 | 压缩取消/暂停/恢复 | GUI 对 ≥1 GB 数据创建 7z/zip，暂停→恢复→完成；再中途取消 | 暂停/恢复有效；`hz t` 通过；取消无最终名半成品 | Engine 交互/暂停、`ProgressWindow` 取消工作流（WPF 自检 `cancel_workflow_ok=True`）与 CLI 创建/取消测试通过；GUI 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.2.2 | 解压取消/暂停/恢复 | GUI 大归档解压暂停/恢复/取消 | 暂停/恢复有效；结果一致；取消无半写最终文件 | Engine 取消/暂停回归与 Core 分卷/临时文件清理测试通过；GUI 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.2.3 | 测试取消 | 对大归档执行测试并取消 | 立即停止并提示取消，不报成功 | WPF 自检 `cancel_workflow_ok=True` 与 Engine 取消测试覆盖；GUI 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |

### 2.3 加密归档

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.3.1 | 7z 头部加密（`he`） | GUI/CLI 错误密码→正确密码；`hz t` 错误密码退出码 3 | 错误密码可重试；正确密码成功；退出码 3 | CLI `PasswordFailures` 与 `MaintenanceAndOutputOptions`（`hz d`/`hz rn` 错误密码 exit 3 且归档哈希不变）通过；Engine 加密用例通过 | PASS（自动化） |
| 2.3.2 | ZIP AES | GUI/CLI 加密 zip 错误/正确密码流程 | 与 2.3.1 一致；内容一致 | CLI `PasswordFailures` 与 Engine 加密用例通过 | PASS（自动化） |
| 2.3.3 | 加密归档追加/删除/重命名 | 正确/错误密码执行追加、删除、重命名 | 正确密码成功；错误密码拒绝且归档不变 | Engine `EncryptedAppendIgnoresExtractionPathRules`、CLI `PasswordFailures` 与 `MaintenanceAndOutputOptions`（`d`/`rn` 正确密码成功、错误密码 exit 3）通过 | PASS（自动化） |

### 2.4 分卷与合并

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.4.1 | 创建分卷 | 创建分卷归档并打开/校验 | 生成完整编号卷；可打开/校验 | CLI `CompressionOptionsAndVolumes` 与 Engine 分卷测试通过 | PASS（自动化） |
| 2.4.2 | 手工分卷 / 合并 | 分卷并合并，校验清单与 SHA-256 | 合并结果与原文件 SHA-256 一致 | Core `FileSplitter*`、`SfxBuilder*` 与 CLI `MaintenanceAndOutputOptions`（`hz combine` 清单校验、SHA-256 一致、`--quiet`/`--progress`）通过；GUI SplitWindow 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.4.3 | 分卷缺失 / 截断 | 删除/截断卷后合并 | 明确失败并提示；无最终名半成品 | Core 分卷校验/事务测试与 CLI `combine` 缺失卷英文报错（exit 1，无输出残留）通过 | PASS（自动化） |

### 2.5 SFX 自解压

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.5.1 | 生成并运行 SFX | 使用随包 `engine\7z.sfx` / `7zCon.sfx` 生成并运行 | 能自解压出完整内容；默认模块发现与固定哈希通过 | 官方 7-Zip 26.06 裸模块已随仓库/输出/安装包分发（SHA-256 固定）；Engine `RealSfxStubBuildsRunnableArchive` 在 in-process 与 worker 两种模式下验证真实模块校验、默认模块发现、生成 SFX 并实际运行 `7zCon` 自解压出原文；GUI 手工点击未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.5.2 | 无 SFX 模块 / 非法模块 | 指定不存在或非法模块尝试生成 | 明确提示模块无效，不生成损坏 EXE | Core `SfxBuilderValidation` / `SfxBuilderStrictValidation` / `SfxBuilderOverwriteExistingSafety` 通过 | PASS（自动化） |

### 2.6 长路径与特殊文件名 / 2.7 归档模式与删除 / 2.8 多实例 / 2.9 Zone 与虚拟拖出

| 编号 | 检查项 | 实际结果 | 结果 |
|---|---|---|---|
| 2.6.1 | 长路径（>260） | `Measure-Baseline.ps1` 1000 层目录（总路径 2064 字符）`deep-7z-create/test/extract` 全部 rc=0；Engine 长路径回归通过 | PASS（自动化） |
| 2.6.2 | 255 字符叶名 | Engine/Core 长叶名与 255 字符上限回归通过；GUI 人工未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.6.3 | 大小写重命名 | App `UserFlowCaseOnlyRenameFileAndDirectory` 通过 | PASS（自动化） |
| 2.6.4 | 保留名 / ADS / 尾点 | Core `PathNameRules*` 与 Engine 路径规则回归通过 | PASS（自动化） |
| 2.7.1 | 覆盖当前归档后自动重开 | App `UserFlowOverwriteOpenArchiveReopens` 通过 | PASS（自动化） |
| 2.7.2 | 解压完成后删除原包 | App `UserFlowOpenExtractConflictsAndCompleteDialog`、`UserFlowDeleteOpenArchiveAfterExtractExitsArchiveMode` 通过 | PASS（自动化） |
| 2.7.3 | 删除源文件策略 | Core `DeleteSourcePolicy*` / `SourceDeletionServiceReportsFailures`、App `CompletionDeleteStateTransitions` 通过；GUI 确认框人工未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.8.1–2.8.4 | 多实例转发 / 启动期间转发 / 无头主实例 / 管道身份 | App `UserFlowStartupOpenAndForwardedOpen`、`SingleInstancePipeServerIdentity`、`SingleInstancePipeLoopback` 通过 | PASS（自动化） |
| 2.9.1 | Zone 传播 | CLI `FollowupHardening` 与 Core `ZoneId*` 测试通过 | PASS（自动化） |
| 2.9.2 | 超限提示 | Core Zone.Identifier 超限失败回归通过 | PASS（自动化） |
| 2.9.3 | 虚拟拖出 | WPF 自检 `virtual_drag_ok=True`；真实 Explorer 拖放人工未执行 | 自动化 PASS；GUI 人工待确认 |

### 2.10 TAR 链接语义

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.10.1 | 真实符号链接/硬链接 | 解压含相对符号链接、指向父目录的符号链接与硬链接的 TAR | 生成真实重解析点/硬链接；读取正确；写入硬链接共享同一文件对象 | Engine `TarLinksExtraction` 在 in-process 与 worker 模式通过；`LinkTarget` 为规范化相对目标，写入硬链接后目标内容同步变化 | PASS（自动化） |
| 2.10.2 | 危险/缺失链接目标 | 解压含绝对符号链接、越界 `..` 符号链接、越界/缺失硬链接目标的 TAR | 明确失败，不创建链接/目标外文件 | 同一测试断言全部抛错并解释 `symbolic link`/硬链接目标，且不产生目标文件 | PASS（自动化） |
| 2.10.3 | 剥离单顶层目录 | 对含链接的 TAR 使用 `--strip` 解压 | 链接与硬链接目标同步剥离并保持正确 | 同一测试的 strip 场景通过 | PASS（自动化） |

---

## 3. 安装链路

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.1.1 | 默认目录静默安装（框架依赖 MSI） | `tools\Test-InstallFlow.ps1` | 退出码 0；文件/CLI/注册表/快捷方式齐全 | `Test-InstallFlow.ps1` 通过（含 SFX stub、`hz --version` 0.1.1 校验、新 `ContextMenuHandlers` 注册与旧注册项清除断言） | PASS |
| 3.1.2 | 自定义目录安装 | `Test-InstallFlow.ps1 -InstallDir` 自定义目录 | 文件落到指定目录；`InstallerState\InstallDir` 记录；卸载清理 | 通过；共享父目录保留 | PASS |
| 3.1.3 | 安装后 CLI | 校验已安装 `hz.exe --version` | 版本正确 | 版本 0.1.1 检查通过（0.1.0→0.1.1 升级后手工验证及 `Test-InstallFlow.ps1` 各安装路径均校验） | PASS |
| 3.1.4 | 安装后 GUI | 启动已安装 `HelloZip.exe` 浏览/打开/设置/哈希校验 | 主窗口正常；功能可用；退出干净 | 已安装 0.1.1 运行 `--self-test` 退出码 0：`status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`cancel_workflow_ok=True`、`startup_command_ok=True`、`language_switch_ok=True`、`screenshot_ok=True`、`virtual_drag_ok=True`、`abi=3`（65 格式 / 36 编解码器）。桌面实测：`HelloZip.exe --hash -- <512 MB 文件>` 计算中显示进度条与“正在计算哈希：3%（16 MB / 512 MB）”（UIA 同步可读），约 3.5 s 后 6 行哈希全部显示；0.1.0 验收时的主窗口浏览/语言切换/新建压缩对话框/正常退出结果仍有效。解压/暂停/取消等重交互仍由自动化测试覆盖 | 自检与哈希窗口桌面实测 PASS；其余 GUI 重交互由自动化覆盖 |
| 3.2.1 | 框架依赖 Burn 静默安装/卸载 | `HelloZip-0.1.1-x64-setup.exe /quiet /norestart`，再静默卸载 | 退出码 0；安装结果等价；卸载清理干净 | `Test-InstallFlow.ps1` PASS（本次共 460 项检查，含两个变体 MSI/Burn 静默安装→重装→卸载、安装后 `--self-test`、新注册检查与旧注册项清除断言） | PASS |
| 3.3.1 | 跨版本升级 | 在已安装 `0.1.0`（旧版 `HelloZip.ShellExtension.dll` 仍被 Explorer 加载）的机器上直接安装 `0.1.1` MSI | 退出码 0；新程序集/文件版本写入，扩展 DLL 安装到新 `shell\0.1.1\` 目录；旧 `shell\0.1.0\` 与旧 CLSID/顶层动词被清除或不再被引用；`InstallDir` 保留 | 实测 `msiexec /i HelloZip-0.1.1-x64.msi /qn` 退出码 0；`HelloZip.Core.dll`/`HelloZip.dll`/`HelloZip.exe`/`hz.exe` 哈希均更新；`shell\` 仅剩 `0.1.1`（旧目录移除）；旧 CLSID `{...1001..1007}` 与 `*\shell\HelloZip*` 全部不存在，新 CLSID `{...1008}` 与两个 `ContextMenuHandlers\HelloZip` 已注册并指向 `shell\0.1.1`；用户 `Options` 保留；`hz --version` 输出 `0.1.1` | PASS（实测） |
| 3.3.2 | 同版本重装 | 对 `0.1.1` 再次执行 MSI 安装 | 安装成功且文件一致 | 框架依赖版与自包含版均由 `Test-InstallFlow.ps1` 复测通过 | PASS |
| 3.4.1 | 静默卸载 | MSI `/x` 静默卸载 | 安装目录及自有子目录删除；共享 `Programs` 保留 | 两个变体均通过 | PASS |
| 3.4.2 | 注册表清理 | 卸载后检查 CLSID/ContextMenuHandlers/旧版 verb/ProgID/InstallerState | 安装写入项被清理；旧版注册项已移除；用户设置保留 | 两个变体检查均通过（新 CLSID×1、ContextMenuHandlers×2、旧版 CLSID×7 与顶层 verb、ProgID、Capabilities、InstallerState、Start Menu 全部移除） | PASS |
| 3.4.3 | 用户配置保留 | 卸载后检查用户设置/密码本 | 用户设置与密码本未删除 | 0.1.0→0.1.1 升级后 `HKCU\Software\HelloZip\Options`（含用户关闭层叠的 `CascadedExplorerMenu=0`）保留；0.1.0 验收时已实测卸载后 `Options`/`FM`/`FontSettings` 保留且安装写入项全部清除 | PASS（实测） |
| 3.5.1 | Shell 注册表检查 | 检查单一 CLSID `{...1008}` 的 `InprocServer32` 与 `*\shellex\ContextMenuHandlers\HelloZip` / `Directory\shellex\ContextMenuHandlers\HelloZip` 默认值，并断言旧 CLSID/顶层动词不存在 | 指向 `shell\0.1.1\HelloZip.ShellExtension.dll`；两个 `ContextMenuHandlers` 指向该 CLSID；旧注册项已清除 | 0.1.0→0.1.1 原地升级后实测：`InprocServer32=...\shell\0.1.1\HelloZip.ShellExtension.dll`；`reg query` 两个 `ContextMenuHandlers\HelloZip` 默认值均为 `{6f2d8c10-3a41-4b9e-9c11-417209551008}`；旧 CLSID×7 与 `*\shell\HelloZip*` 均为不存在；`Test-InstallFlow.ps1` 两个变体共 460 项检查 PASS，亦断言新注册存在与旧注册项不存在 | PASS（实测） |
| 3.5.2–3.5.4 | Explorer 右键菜单可见性/防闪烁/卸载消失 | 真实桌面右键检查（本机 Win11 24H2 经典菜单直接显示） | 层叠模式仅一个 HelloZip 根项及适用子项；平铺模式第一层仅适用项、无根项/多余项；菜单同步成形不闪烁；卸载后消失 | 桌面实测：右键 `sample.zip`（层叠开启）直接显示经典菜单，其中仅一个带子菜单箭头的 `HelloZip` 项，无任何 `HelloZip.*` 平铺项；悬停展开子菜单为“打开压缩包 / 测试压缩包 / 智能解压 / 智能解压到文件夹 / 哈希校验”且图标正常（单压缩包默认不显示“新建压缩包”）；将 `CascadedExplorerMenu` 置 0 后重开菜单，第一层直接显示上述 5 项、无 `HelloZip` 根项/多余项。`Test-InstallFlow.ps1` 复测卸载清理 PASS（两个变体卸载后新 CLSID、两个 `ContextMenuHandlers\HelloZip`、旧注册项均不存在）；文件夹/多选右键视觉未逐一人工执行（由 ShellExtension 选择规则测试覆盖） | PASS（文件右键层叠/平铺实测；其余由自动化覆盖） |
| 3.6.1 | 自包含 MSI 安装/重装/卸载 | `Test-InstallFlow.ps1`（自动覆盖） | 安装目录含 `coreclr.dll`/`hostfxr.dll`/`hostpolicy.dll`/`System.Private.CoreLib.dll`/`PresentationFramework.dll`/`WindowsBase.dll`；三份 `.runtimeconfig.json` 含 `includedFrameworks` 且无共享 `framework`；安装后 `--self-test` 为 `status=OK`；卸载清理干净 | 全部通过（`Test-InstallFlow.ps1` 自动断言） | PASS |
| 3.6.2 | 自包含 Burn 静默安装/卸载 | `HelloZip-0.1.1-x64-selfcontained-setup.exe /quiet`，再静默卸载 | 退出码 0；结果等价；卸载干净 | `Test-InstallFlow.ps1` 复测通过（含自包含 MSI/Burn 静默安装→重装→卸载、安装后 `--self-test` 与卸载清理断言） | PASS |

---

## 4. 产物完整性与披露

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 4.1 | 产物清单 | 列出 `artifacts\package\` | 存在 Portable ZIP、框架依赖/自包含 MSI 与 Setup EXE、两个安装清单、`SHA256SUMS.txt`、`SIGNING.txt` 及 `.sha256` | 见下表（7 个主要文件 + 5 个 `.sha256` + `SHA256SUMS.txt` + `SIGNING.txt`） | PASS |
| 4.2 | SHA-256 校验 | 逐个 `Get-FileHash -Algorithm SHA256` 与 `SHA256SUMS.txt` / `.sha256` 比对 | 全部一致；覆盖 ZIP、两个 MSI、两个 Setup EXE 与两个安装清单 | 7/7 一致（`all_sums_ok=True`） | PASS |
| 4.3 | 签名状态 | 查看 `SIGNING.txt`；`Get-AuthenticodeSignature` | 已签名：Valid 且记录指纹/时间戳；未签名：`UNSIGNED` 明确披露 | `SIGNING.txt` 标注 `UNSIGNED`；两个 MSI 与两个 Setup EXE 均为 `NotSigned`；`SHA256SUMS.txt` 已公布 | PASS（未签名披露，用户明确暂缓签名） |
| 4.4 | Portable ZIP 自检 | 解压 ZIP 到空目录，检查 `portable.mode`、运行 `hz.exe --version` 与 `HelloZip.exe --self-test` | 正常启动；便携模式；自检 OK | 解压后 `portable.mode=True`；`hz 0.1.1`；自检退出码 0，`status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`cancel_workflow_ok=True`、`startup_command_ok=True`、`language_switch_ok=True`、`virtual_drag_ok=True`、`screenshot_ok=True`、`abi=3`（65 格式 / 36 编解码器） | PASS |
| 4.5 | 文档一致性 | 核对 README / README.en / CHANGELOG / 本记录 / PRE_RELEASE_REVIEW / RELEASING / RELEASE_CHECKLIST / ROADMAP | 版本号 `0.1.1`、测试数 297 执行/231 用例、产物清单、限制表一致；CHANGELOG 无“未发布”标题；历史过程文档无残留引用 | 已同步；CHANGELOG 顶部为 `## 0.1.1 (2026-12-27)`；历史过程文档已清理（见 PRE_RELEASE_REVIEW 清理记录） | PASS |

**产物明细（2026-12-27 最终打包）**：

| 文件 | 大小（字节） | SHA-256 |
|---|---:|---|
| `HelloZip-0.1.1-x64-portable.zip` | 4,870,179 | `21cbe71a5c908773cdd27311ab4b357f62bfb3bb929d2125dbe6f7cd73e87941` |
| `HelloZip-0.1.1-x64.msi` | 5,352,849 | `0b55d5b67f5c937849a1153b73b9f602852a674481ea1bb6e0b7ef2bbb32f152` |
| `HelloZip-0.1.1-x64-setup.exe` | 6,468,073 | `663ff359ec184823ed8478dc37aac282249752d01fd7ab7e165ae7d4795e2cd4` |
| `HelloZip-0.1.1-x64-selfcontained.msi` | 55,188,946 | `98c114062f93e9679123376215c9878815b48e61d17f3102dc1828f53dea0f10` |
| `HelloZip-0.1.1-x64-selfcontained-setup.exe` | 55,835,029 | `5a408b0826267341eee7c87070740df44be7b5909d7b9bc2e55cd66ce205ad13` |
| `HelloZip-0.1.1-x64-manifest.txt` | 5,712 | `d3dd3e8dbec631ef35476a8b6732ae7a82f79eceeb6266d9479901a3a3ff5263` |
| `HelloZip-0.1.1-x64-selfcontained-manifest.txt` | 45,167 | `2a2114f27fbcf7fb155c3a7b174f6c302cfe44dee46a4c3de6649393de6ade18` |

> 手工验证截图证据见 `artifacts\verify\manual-fix-2026-12-27\`（`explorer-menu-cascaded.png`、`explorer-menu-flat.png`、`hash-progress-512mb.png`、`hash-results-512mb.png`）。

---

## 5. 发布结论

- **自动化与本地安装链路**：`tools\Verify-HelloZip.ps1 -Clean` ALL PASS（0 警告 0 错误；Engine 148 / Core 51 / App 68 / CLI 22 / ShellExtension 8 = **297 次执行 / 231 个用例**，297 passed / 0 failed；WPF 自检 `status=OK`、65 格式 / 36 编解码器）；`Test-InstallerScripts.ps1` PASS；`Package-HelloZip.ps1 -Clean` 生成 Portable ZIP、框架依赖版/自包含版 MSI 与 Burn Setup、两个安装清单及校验和，`SHA256SUMS.txt` 7/7 复核一致；`Test-InstallFlow.ps1` **460 项检查 PASS**（两个变体的 MSI/Burn 安装→校验→同版本重装→卸载闭环、安装后 `--self-test`、新 `ContextMenuHandlers` 注册与旧注册项清除断言）；Portable ZIP 自检 `portable.mode=True`、`hz 0.1.1`、`status=OK`；`SIGNING.txt` 明确 `UNSIGNED` 披露。
- **本次补丁修复**：大文件哈希校验窗口改为单次读取多算法 + 确定进度百分比/字节 + CRC slicing-by-8 + 零分配 BLAKE3 流式实现（512 MB 实测 6 算法合计 7.92 s→3.47 s，约 2.3×；窗口计算中显示“正在计算哈希：3%（16 MB / 512 MB）”，完成后 6 行哈希完整显示）；Explorer 右键扩展从静态 `ExplorerCommandHandler` + `GetState` 动态隐藏改为单一 `IContextMenu` 同步构造（层叠仅 1 个 `HelloZip` 根项与适用子项、无平铺残留/闪烁；关闭层叠时第一层直接为适用项），并完成 `0.1.0 → 0.1.1` 原地升级实测（Explorer 加载旧 DLL 时仍成功替换文件与新 `shell\0.1.1\`、清除旧 CLSID/顶层动词、保留用户配置）。
- **已通过桌面/脚本实测补充的项目**：安装版 `--self-test` 全项 `True`；`--hash` 512 MB 文件进度与结果（截图见上）；Explorer 经典菜单层叠/平铺两种模式右键 `sample.zip`（截图见上，图标正常、无多余项）；`0.1.0 → 0.1.1` 原地升级与中间 0.1.1 卸载清理。
- **仍未人工执行/环境项（已记录为待发布者确认，非自动化失败）**：签名（用户明确暂缓）、慢盘/UNC 共享、文件夹/多选右键逐项视觉、安装版 GUI 重交互（解压/暂停/取消/SFX 默认模块交互）逐项点击（由自动化测试与 WPF 自检覆盖）、无 .NET 运行时的干净机自包含安装验证。
- **发布决定**：☑ 有条件通过 —— 自动化门禁、打包、校验和、双变体安装/卸载闭环及 0.1.0→0.1.1 原地升级全部 PASS；发布者完成上述桌面人工项确认后，执行最终 `git commit`、`git tag -a v0.1.1`、`git push`（需明确授权），并按 `docs\RELEASING.md` 在最终提交后重建 `artifacts\package` 与校验和。当前产物基于未提交工作树（`HEAD fae574f` + 未提交改动），`InformationalVersion` 仍带旧提交信息，因此最终提交后必须重建。
- **备注**：验证日志与截图位于 `artifacts\verify\`（不入库）；本记录、`docs\RELEASE_RECORD_0.1.0.md`（历史）、`docs\archive\PRE_RELEASE_REVIEW.md` 与 0.1.1 改动随仓库提交。
