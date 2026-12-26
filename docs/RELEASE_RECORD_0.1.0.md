# HelloZip 0.1.0 发布验收记录（Release Record）

- **适用版本**：`0.1.0`（上一版本 `0.0.1`）
- **验收日期**：2026-12-26
- **代码基线**：工作树基于 `HEAD 126aa5d`，包含尚未提交的 Phase 1–4 与 0.1.0 定版改动（本轮未执行 git commit / tag / push，见第 5 节）
- **构建机**：Windows 11 IoT 企业版 LTSC `10.0.26100`（x64）；Intel Core Ultra 5 228V；31.5 GiB RAM
- **工具链**：.NET SDK `11.0.101`（`global.json`）、MSVC `PlatformToolset v145`（VS 18）、Windows SDK `10.0.26100.0`、WiX `5.0.2`、Python `3.14.10`
- **产物目录**：`artifacts\package\`（`artifacts/` 不入库）
- **填写说明**：本记录按 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) 填写。自动化/脚本可验证项均已执行并记录实际结果；纯桌面人工项（慢 UNC 共享、GUI 点击/取消/暂停、Explorer 右键菜单视觉可见性、安装版 GUI 人工点击、SFX 实际模块运行等）在自动化会话中未执行，明确列为“未执行（需发布者人工确认）”，不影响自动化门禁结论。

---

## 1. 构建与测试

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 1.1 | Clean 全量验证 | `tools\Package-HelloZip.ps1 -Clean` 内部调用 `tools\Verify-HelloZip.ps1 -Clean` | 退出码 0；原生与托管 0 警告 0 错误；Engine 141 / Core 47 / App 59 / CLI 21 / ShellExtension 9 = 277 项；WPF 自检 `status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`ui_fixes_ok=True`、`cancel_workflow_ok=True`、`startup_command_ok=True`、`language_switch_ok=True`、`screenshot_ok=True`、`abi=3`、65 格式 / 36 编解码器 | 全部满足；`HelloZip verification: ALL PASS (Release, clean full rebuild)`；日志见 `artifacts\verify\logs\` 与 `artifacts\verify\wpf-self-test-Release.txt` | PASS |
| 1.2 | 安装脚本静态检查 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1` | 退出码 0，输出 `PASS  Build/packaging/WiX checks...` | 退出码 0，断言全部通过（含扩展名/CLSID 对齐、分析器/可复现/基线脚本契约） | PASS |
| 1.3 | 模糊测试（三种模式） | 先构建 `hz.exe`，依次运行 `python tools\fuzz_archives.py --mode t`、`--mode l`、`--mode x` | 每种模式 `seeds=14 expected=14`、`mutants=504`、`anomalies=0`、退出码 0 | `t` / `l` / `x` 各 504 例，均 `anomalies=0`、退出码 0；日志 `artifacts\verify\fuzz-0.1.0.log` | PASS |
| 1.4 | 模糊测试（加量，可选） | `HZ_FUZZ_PER_SEED=144` 运行 | 可选 | 未执行（可选加量；默认三模式已通过） | N/A |
| 1.5 | 版本号一致 | `hz --version`；核对 `Directory.Build.props`、`HelloZip.exe` 产品版本、安装器与 `artifacts\package\` 文件名、`installer\Payload.wxi` | 输出 `hz 0.1.0`；`ProductVersion` 以 `0.1.0` 开头；`Directory.Build.props`、MSI/Burn、ZIP/清单文件名为 `0.1.0`；`Payload.wxi` 使用 `shell\0.1.0` | `hz 0.1.0`；`HelloZip.exe` `ProductVersion=0.1.0+126aa5d…`（`+` 前为 `0.1.0`，`+` 后为 git 提交信息）、`FileVersion=0.1.0.0`；产物名均为 `HelloZip-0.1.0-x64-*`；`Payload.wxi` 已生成 `shell\0.1.0\HelloZip.ShellExtension.dll` | PASS |
| 1.6 | 打包与校验和 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean` | 退出码 0；生成 Portable ZIP / MSI / Setup EXE / 清单 / `SHA256SUMS.txt` / `SIGNING.txt`；MSI ICE 校验通过；Burn 内嵌 MSI 与产物 SHA-256 一致 | 退出码 0；生成 `HelloZip-0.1.0-x64-portable.zip`（4,619,782 B）、`-x64.msi`（4,573,252 B）、`-x64-setup.exe`（5,425,145 B）、`-x64-manifest.txt`（5,547 B）及对应 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`；脚本内置 ICE 校验与 Burn 内嵌 MSI 一致性检查通过 | PASS |
| 1.7 | 可复现构建（可选） | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1` | 退出码 0；12 个关键二进制在连续两次 Clean 构建中全部 `MATCH` | 退出码 0，12/12 `MATCH`；日志 `artifacts\verify\reproducible-build.log` | PASS |
| 1.8 | 原生静态分析（可选） | 按 `docs\STATIC_ANALYSIS.md` 第 2 节命令对 Engine 与 ShellExtension 运行 MSVC `/analyze` | 0 告警 0 错误（或记录告警与处理结论） | Engine 与 ShellExtension 均 0 告警 0 错误（此前 5 + 2 条告警已修复） | PASS |

---

## 2. 真实场景

> 自动化测试/基线脚本覆盖的条目给出证据；依赖真实桌面交互或外部环境的条目明确标注未执行。详细自动化覆盖见 `README.md`“质量验证”与 `CHANGELOG.md` 0.1.0 章节。

### 2.1 大目录与慢共享

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.1.1 | ≥5 万文件目录浏览 | 准备 5 万文件目录并运行 GUI 浏览/滚动/取消 | 界面保持响应；取消保持原视图 | 自动化覆盖：App `FileSystemListServiceBackgroundAndCancellation` / `MainWindowDirectoryLoadsDiscardStaleAndCanceledResults` 通过；`Measure-Baseline.ps1` 生成并处理 50,000 个 4 KiB 文件成功；GUI 人工滚动/取消走查未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.1.2 | 5 万文件压缩与解压 | 对上述目录执行压缩/解压 | 进度正常、可取消；结果一致 | CLI/Core 路径：`Measure-Baseline.ps1` `small-7z-create` 2.62 s、`small-7z-test` 0.51 s、`small-7z-extract` 108.43 s（rc=0，Worker 峰值 WS 102.3 MB，50,000 文件）；GUI 人工走查未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.1.3 | 慢盘或 UNC 共享（人工确认；需可用 SMB 共享或限速磁盘） | 在 UNC/慢盘浏览、打开归档、解压 | 界面不长时间无响应；失败明确提示并保持原视图 | 本机无可用 SMB 共享/限速盘，未执行；失败保留原视图逻辑由 App 异步测试覆盖 | 未执行（需环境人工确认） |

### 2.2 取消 / 暂停 / 恢复

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.2.1 | 压缩取消/暂停/恢复 | GUI 对 ≥1 GB 数据创建 7z/zip，暂停→恢复→完成；再中途取消 | 暂停/恢复有效；`hz t` 通过；取消无最终名半成品 | Engine `InteractiveCallbackAndPauseSurviveInactivityTimeout`、`ProgressWindow` 取消工作流（WPF 自检 `cancel_workflow_ok=True`）与 CLI 创建/取消测试通过；GUI 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.2.2 | 解压取消/暂停/恢复 | GUI 大归档解压暂停/恢复/取消 | 暂停/恢复有效；结果一致；取消无半写最终文件 | Engine 取消/暂停回归与 Core 分卷/临时文件清理测试通过；`Measure-Baseline.ps1` 1 GiB 解压 1.46 s；GUI 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.2.3 | 测试取消 | 对大归档执行测试并取消 | 立即停止并提示取消，不报成功 | WPF 自检 `cancel_workflow_ok=True` 与 Engine 取消测试覆盖；GUI 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |

### 2.3 加密归档

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.3.1 | 7z 头部加密（`he`） | GUI/CLI 错误密码→正确密码；`hz t` 错误密码退出码 3 | 错误密码可重试；正确密码成功；退出码 3 | CLI `PasswordFailures`（7z `--he` 缺失/错误密码 exit 3、正确密码成功、不回显密码）与 `PasswordInputSources` 通过；Engine 加密用例通过；GUI 重试对话框由 App `ArchiveSessionControllerPasswordRetries` 覆盖 | PASS（自动化） |
| 2.3.2 | ZIP AES | GUI/CLI 加密 zip 错误/正确密码流程 | 与 2.3.1 一致；内容一致 | CLI `PasswordFailures`（zip 加密、错误密码 exit 3）与 Engine 加密用例通过 | PASS（自动化） |
| 2.3.3 | 加密归档追加/删除/重命名 | 正确/错误密码执行追加、删除、重命名 | 正确密码成功；错误密码拒绝且归档不变 | Engine `EncryptedAppendIgnoresExtractionPathRules`、CLI `PasswordFailures`（错误密码 append 退出 3 且归档哈希不变）通过 | PASS（自动化） |

### 2.4 分卷与合并

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.4.1 | 创建分卷 | 创建分卷归档并打开/校验 | 生成完整编号卷；可打开/校验 | CLI `CompressionOptionsAndVolumes`（`-v 16k` 生成 `.001/.002`，`hz l/t/x` 通过）与 Engine 分卷测试通过 | PASS（自动化） |
| 2.4.2 | 手工分卷 / 合并（SplitWindow） | 分卷并合并，校验清单与 SHA-256 | 合并结果与原文件 SHA-256 一致 | Core `FileSplitterRoundtrip`、`FileSplitterVolumeValidation`、`FileSplitterTransactionalSafety`、`SfxBuilder*` 等测试通过；GUI SplitWindow 人工点击未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.4.3 | 分卷缺失 / 截断 | 删除/截断卷后合并 | 明确失败并提示；无最终名半成品 | Core `FileSplitterSafety` / `FileSplitterVolumeValidation`（缺失/截断/fail-closed）通过 | PASS（自动化） |

### 2.5 SFX 自解压

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.5.1 | 生成并运行 SFX | 提供真实 `7z.sfx` 模块后生成并运行 | 能自解压出完整内容 | 仓库未附带 `native\x64\7z.sfx`（`Test-Path native\x64\7z.sfx = False`），无法在本次自动化中生成真实 SFX，未执行 | 未执行（需 7z.sfx 模块人工确认） |
| 2.5.2 | 无 SFX 模块 | 不提供模块时尝试生成 | 明确提示缺少模块，不生成损坏 EXE | Core `SfxBuilderValidation` / `SfxBuilderStrictValidation` / `SfxBuilderOverwriteExistingSafety` 通过 | PASS（自动化） |

### 2.6 长路径与特殊文件名

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.6.1 | 长路径（>260） | 构造超长路径执行压缩、解压、浏览 | 成功或明确错误；不得静默截断 | `Measure-Baseline.ps1` 1000 层目录（总路径 2064 字符）`deep-7z-create/test/extract` 全部 rc=0（解压峰值句柄 1271）；Engine 长路径回归通过 | PASS（自动化） |
| 2.6.2 | 255 字符叶名 | 255 字符文件名执行压缩/解压/分卷/重命名 | 成功；252+ 字符叶名分卷给出 251 字符上限提示 | Engine/Core 长叶名与 255 字符组件校验回归通过（`PathNameRules` 255 字符上限、分卷长叶名测试）；GUI 人工未执行 | 自动化 PASS；GUI 人工待确认 |
| 2.6.3 | 大小写重命名 | 文件与目录仅大小写不同重命名 | 成功且内容不丢失 | App 用户流程集成测试 `UserFlowCaseOnlyRenameFileAndDirectory` 通过（文件/目录两步改名并保留内容） | PASS（自动化） |
| 2.6.4 | 保留名 / ADS / 尾点 | 重命名/新建/新建压缩输入 `CON`、`a.txt:ads`、`a.` | 按 `PathNameRules` 明确拒绝并提示 | Core `PathNameRulesRejectsUnsafe`、`PathNameRulesAcceptsNormal`、Engine 路径规则回归通过 | PASS（自动化） |

### 2.7 归档模式与删除

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.7.1 | 覆盖当前归档后自动重开 | 浏览 `a.7z` 时对其执行压缩覆盖（含分别压缩覆盖） | 成功后自动重开新归档；失败/取消回退原视图 | App `UserFlowOverwriteOpenArchiveReopens` 通过（单归档覆盖与分别压缩覆盖均自动重开并显示新条目） | PASS（自动化） |
| 2.7.2 | 解压完成后删除原包 | 打开归档→解压→完成对话框选择删除原压缩包 | 删除当前归档后退出归档模式并显示父目录 | App `UserFlowOpenExtractConflictsAndCompleteDialog` 与 `UserFlowDeleteOpenArchiveAfterExtractExitsArchiveMode` 通过 | PASS（自动化） |
| 2.7.3 | 删除源文件策略 | 分别开启/关闭“放入回收站”后压缩 | 默认回收站；关闭后永久删除并二次确认；失败逐项提示 | Core `DeleteSourcePolicy*` / `SourceDeletionServiceReportsFailures`、App `CompletionDeleteStateTransitions` 等测试通过；GUI 确认对话框人工未执行 | 自动化 PASS；GUI 人工待确认 |

### 2.8 多实例转发

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.8.1 | 转发打开文件夹/归档 | 主实例运行后 `--open <文件夹>` / `--open <归档>` | 主实例打开目标，不新开窗口 | App `UserFlowStartupOpenAndForwardedOpen` 覆盖转发归档与目录 | PASS（自动化） |
| 2.8.2 | 启动期间转发 | `--open A` 后立即 `--open B` | 最终停在 B | App `UserFlowStartupOpenAndForwardedOpen` 覆盖启动 A 后转发 B | PASS（自动化） |
| 2.8.3 | 无头主实例期间转发 | 无头命令运行期间转发目录 | 无头命令结束后显示正确目标，不重置 | App `UserFlowStartupOpenAndForwardedOpen` 覆盖无头主实例期间转发目录 | PASS（自动化） |
| 2.8.4 | 管道身份校验 | 记录 `SingleInstance` 测试结论 | 仅当前用户 SID 服务端收到转发参数 | App `SingleInstancePipeServerIdentity`、`SingleInstancePipeLoopback` 通过 | PASS（自动化） |

### 2.9 Zone.Identifier 与虚拟拖出

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.9.1 | Zone 传播 | GUI/`hz x` 解压带 Zone.Identifier 归档 | 解出文件带相同 Zone 标记 | CLI `FollowupHardening`（Zone.Identifier 传播断言）与 Core `ZoneIdHelperRoundtrip` / `ZoneIdReadOnlyPropagation` / `ZoneIdPropagatorPerFileAndThreaded` 通过 | PASS（自动化） |
| 2.9.2 | 超限提示 | 构造超过大小上限的 Zone.Identifier 流后解压 | 明确警告/记录传播失败 | Core Zone.Identifier 超限失败回归（`ZoneIdHelper` 循环读取与超限处理）通过 | PASS（自动化） |
| 2.9.3 | 虚拟拖出 | 从归档拖出文件到资源管理器 | 解出临时副本并提示不写回；描述符名称合法 | WPF 自检 `virtual_drag_ok=True`（虚拟文件描述符校验）；真实 Explorer 拖放人工未执行 | 自动化 PASS；GUI 人工待确认 |

---

## 3. 安装链路

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.1.1 | 默认目录静默安装 | `tools\Test-InstallFlow.ps1`（MSI `/qn`） | 退出码 0；安装到 `%LOCALAPPDATA%\Programs\HelloZip`；文件/CLI/注册表/快捷方式齐全 | `Test-InstallFlow.ps1` 通过（MSI 安装、文件清单、`hz --version` 0.1.0、Start Menu、CLSID/ProgID/Capabilities 检查均 PASS） | PASS |
| 3.1.2 | 自定义目录安装 | `tools\Test-InstallFlow.ps1 -InstallDir %LOCALAPPDATA%\Programs\HelloZipCustomTest -SkipBurn` | 文件落到指定目录；`InstallerState\InstallDir` 记录该目录；卸载清理 | 退出码 0，`Install flow PASS (83 checks)`；安装目录记录并清理（卸载后目录不存在），共享父目录保留 | PASS |
| 3.1.3 | 安装后 CLI | 运行已安装 `hz.exe --version` / `hz formats --json` | 版本正确；JSON 合法 | `Test-InstallFlow.ps1` 校验 `hz 0.1.0` 通过 | PASS |
| 3.1.4 | 安装后 GUI | 启动已安装 `HelloZip.exe` 浏览/打开/设置 | 主窗口正常；功能可用；退出干净 | 安装版 GUI 人工点击未执行；Portable 包内 `HelloZip.exe --self-test` 通过（`status=OK`、截图成功） | 未执行（安装版 GUI 人工确认；Portable 自检 PASS） |
| 3.2.1 | Burn 静默安装 | `HelloZip-0.1.0-x64-setup.exe /quiet /norestart`，再静默卸载 | 退出码 0；安装结果等价；卸载清理干净 | `Test-InstallFlow.ps1` Burn 安装/卸载全部检查 PASS | PASS |
| 3.3.1 | 跨版本升级 | 先安装 `0.0.1`，再安装 `0.1.0` MSI | 文件版本更新；旧 `shell\<oldver>\` 按 MajorUpgrade 处理；`InstallDir` 保留；不强制重启 Explorer | 旧版 `0.0.1` 安装包已按发布流程清理，本轮未执行跨版本实测；同版本重装（3.3.2）通过 | 未执行（需旧版 MSI 人工确认） |
| 3.3.2 | 同版本重装 | 对 `0.1.0` 再次执行 MSI 安装 | 安装成功且文件一致 | `Test-InstallFlow.ps1` 同版本重装全部检查 PASS | PASS |
| 3.4.1 | 静默卸载 | MSI `/x` 静默卸载 | 安装目录及自有子目录删除；共享 `Programs` 保留 | `Test-InstallFlow.ps1` PASS（安装目录删除、共享父目录保留） | PASS |
| 3.4.2 | 注册表清理 | 卸载后检查 CLSID/verb/ProgID/InstallerState | 安装写入项被清理；用户设置保留 | `Test-InstallFlow.ps1` 检查 CLSID×7、verb、ProgID、Capabilities、InstallerState、Start Menu 全部移除 PASS | PASS |
| 3.4.3 | 用户配置保留 | 卸载后检查用户设置/密码本 | 用户设置与密码本未删除 | 安装脚本仅清理 `InstallerState` 与安装写入项，不触碰 `Options`/`FM`/密码本；本轮未单独写入用户设置做实测 | 设计/脚本核对通过；未单独实测 |
| 3.5.1 | Shell 注册表检查 | 检查 CLSID `InprocServer32` 与 `ExplorerCommandHandler` | 指向 `shell\0.1.0\HelloZip.ShellExtension.dll`；CLSID 对应 | `Test-InstallFlow.ps1` 7 个 CLSID `InprocServer32` 均指向 `shell\0.1.0\HelloZip.ShellExtension.dll`，`ExplorerCommandHandler` 注册 PASS | PASS |
| 3.5.2 | Explorer 右键菜单 | 新开 Explorer 右键文件/文件夹/多选 | 出现 HelloZip 级联菜单及子项 | 需真实桌面会话人工查看；注册表已校验 | 未执行（人工确认） |
| 3.5.3 | 菜单设置生效 | 切换右键菜单显示项后再次右键 | 可见性随之变化 | 设置界面逻辑由 WPF 自检/App 测试覆盖；Explorer 视觉人工未执行 | 未执行（人工确认） |
| 3.5.4 | 卸载后菜单消失 | 卸载后右键文件/文件夹 | 不再出现 HelloZip 菜单 | 卸载后注册表项移除已由 `Test-InstallFlow.ps1` 验证；Explorer 视觉人工未执行 | 自动化注册表 PASS；视觉人工待确认 |

---

## 4. 产物完整性与披露

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 4.1 | 产物清单 | 列出 `artifacts\package\` | 存在 Portable ZIP / MSI / Setup EXE / 安装清单 / `SHA256SUMS.txt` / `SIGNING.txt` 及 `.sha256` | 存在 `HelloZip-0.1.0-x64-portable.zip`（4,619,782 B）、`HelloZip-0.1.0-x64.msi`（4,573,252 B）、`HelloZip-0.1.0-x64-setup.exe`（5,425,145 B）、`HelloZip-0.1.0-x64-manifest.txt`（5,547 B）、`SHA256SUMS.txt`、`SIGNING.txt` 及三个 `.sha256` | PASS |
| 4.2 | SHA-256 校验 | 逐个 `Get-FileHash -Algorithm SHA256` 与 `SHA256SUMS.txt` / `.sha256` 比对 | 全部一致；覆盖 ZIP、MSI、Setup EXE、安装清单 | 逐项复核全部一致：`HelloZip-0.1.0-x64.msi` `8f6139143f6dc53fccc5cee336e41370b19d976c7295e339d5ee315851f560c3`；`HelloZip-0.1.0-x64-manifest.txt` `8cac220dc8c2f965301220ea14c53430094977fcf50311fd7717243d7c4b5159`；`HelloZip-0.1.0-x64-portable.zip` `0b5829dabadaaf1ec2228a06934c32528e2f758b2193dc0f842e3ab5eca88241`；`HelloZip-0.1.0-x64-setup.exe` `6b62081ea9fa3f4265c78eb3f32c6300e22d043bae03472b9099a1dd7883d712` | PASS |
| 4.3 | 签名状态 | 查看 `SIGNING.txt`；`Get-AuthenticodeSignature` | 已签名：Valid 且记录指纹/时间戳；未签名：`UNSIGNED` 明确披露 | `SIGNING.txt` 标注 `HelloZip 0.1.0 Authenticode signing status: UNSIGNED`；`Get-AuthenticodeSignature`：MSI `NotSigned`、Setup EXE `NotSigned`；`SHA256SUMS.txt` 已公布 | PASS（未签名披露） |
| 4.4 | Portable ZIP 自检 | 解压 ZIP 到空目录，检查 `portable.mode`、运行 `hz.exe --version` 与 `HelloZip.exe --self-test --screenshot` | 正常启动；便携模式不读写注册表；自检 OK | 解压后 `portable.mode=True`；`hz.exe --version` → `hz 0.1.0`；`HelloZip.exe --self-test` 退出码 0，报告 `status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`ui_fixes_ok=True`、`startup_command_ok=True`、`language_switch_ok=True`、`screenshot_ok=True`、`abi=3`；未生成 `data\profile.json`（自检使用隔离临时目录） | PASS |
| 4.5 | 文档一致性 | 核对 README / README.en / CHANGELOG / 本记录 | 版本号 `0.1.0`、测试数字 277、已知限制一致；CHANGELOG 无“未发布”标题 | README/README.en 版本说明与产物名更新为 `0.1.0`、测试数 277；`CHANGELOG.md` 顶部为 `## 0.1.0 (2026-12-26)` 且无“未发布”标题；`docs\PERFORMANCE.md` 标注采样版本；本记录与 `docs\SECURITY_AUDIT.md` 复核章节已更新 | PASS |

---

## 5. 发布结论

- **自动化与本地安装链路**：Clean Verify ALL PASS（0 警告 0 错误；277 项测试；WPF 自检 `status=OK`）；`Test-InstallerScripts.ps1` PASS；`fuzz_archives.py --mode t|l|x` 各 504 例 `anomalies=0`；`Test-ReproducibleBuild.ps1` 12/12 `MATCH`；`Test-InstallFlow.ps1` 131 项检查 PASS；Portable ZIP 自检 PASS；产物 SHA-256 全部一致；`SIGNING.txt` 明确 `UNSIGNED` 披露。
- **未执行的人工/环境项（已记录为待发布者确认，非自动化失败）**：慢盘/UNC 共享（2.1.3）、真实 Explorer 右键菜单视觉可见性（3.5.2–3.5.4）、安装版 GUI 人工点击（3.1.4）、SFX 实际 `7z.sfx` 模块生成运行（2.5.1，仓库未带模块）、0.0.1→0.1.0 跨版本升级（3.3.1，旧版产物已清理）、用户配置保留单独实测（3.4.3）。
- **发布前定向风险复核**：见 `docs\SECURITY_AUDIT.md` 末尾“0.1.0 发布前定向风险复核（2026-12-26）”；未发现未关闭的 P0/P1/P2。
- **发布决定**：☑ 有条件通过 —— 自动化门禁、打包、校验和、安装/卸载闭环全部 PASS；发布者完成上述桌面人工项确认后，执行最终 `git commit`、`git tag -a v0.1.0`、`git push`（需明确授权），并按 `docs\RELEASING.md` 在最终提交后重建 `artifacts\package` 与校验和。当前产物基于未提交工作树（`HEAD 126aa5d` + 未提交改动），`InformationalVersion` 仍带旧提交信息，因此最终提交后必须重建。
- **备注**：原始日志位于 `artifacts\verify\`（不入库）；本记录随仓库提交。
