# HelloZip 0.1.3 第三轮全量复审与收口报告

- 日期：2026-12-27
- 基线：`HEAD fae574f056fd3a3cb84f6b7280cfc7832f474f26` + 未提交工作树（第二轮整改之后）
- 性质：第三轮从源码/测试/发布脚本重新完整通读，对发现项修复后再次 Clean Verify、定向安全 PoC、fuzz、Clean Package、真实安装/卸载闭环与独立复核
- 当前状态：**源码层面可本地修复的问题已关闭，自动化验证全部通过；未做真实受信任证书签名，发布采用未签名 + `SHA256SUMS.txt` 哈希披露路线（见 [PUBLISH_GUIDE.md](../PUBLISH_GUIDE.md) 第 5A 节）。** 本报告为第三轮快照；后续定稿补充复核（同版本重装、跨版本升级、最终重建包）见第 3、4 节补充说明。最终 Release 包在干净的 `v0.1.3` 提交上重建，哈希以 Release 附件 `SHA256SUMS.txt` 为准。发布步骤见 [PUBLISH_GUIDE.md](../PUBLISH_GUIDE.md)；前两轮报告见 [PRE_RELEASE_AUDIT_2026-12-27.md](PRE_RELEASE_AUDIT_2026-12-27.md) 与 [POST_FIX_REVIEW_2026-12-27.md](POST_FIX_REVIEW_2026-12-27.md)（均保留为历史）。

---

## 1. 结论摘要

| 检查 | 第三轮结果 |
|---|---|
| Clean Release 构建 | 0 warnings / 0 errors |
| 自动化测试（Clean Verify，含 WPF 自检） | **317 passed / 0 failed（251 个用例）**：Engine 148（66 in-process + 82 worker，0 跳过）/ Core 61 / App 78 / CLI 22 / ShellExtension 8；WPF `status=OK`、65 格式 / 36 编解码器 |
| 安装/打包脚本静态检查 | `Test-InstallerScripts.ps1` PASS |
| 最终未签名验证包 | ALL PASS；`SIGNING.txt` 为 `UNSIGNED`、工作树 dirty；`SHA256SUMS.txt` 7/7 与 5 个侧 `.sha256` 全部一致（哈希见第 4 节） |
| 真实安装→校验→重装→卸载闭环 | **PASS（460 checks）**：框架依赖版/自包含版的 MSI、Burn 与同版本重装全部闭环，安装版自检 `status=OK`；另有 0.1.2→0.1.3 跨版本升级实测（见第 3 节补充） |
| 三模式 fuzz（当前最终二进制） | `t` / `l` / `x` 各 504 个变异归档、`anomalies=0`、退出码 0 |
| 定向安全 PoC | link-escape 拒绝、既有硬链接目标不改写、磁盘预算超限拒绝且无临时残留；CLI 硬链接别名自嵌入已由 PoC 复现并修复为退出码 2、原文件不变 |
| 独立哈希向量 | 6 算法 × 26 长度 = 156/156 一致 |
| MSVC `/analyze`（Engine / ShellExtension） | 0 告警 0 错误 |
| 自签测试证书签名管线（仅测试，产物不发布） | 成功；4 个容器与便携 ZIP 内 8 个项目二进制均 `UnknownError`（未受信任链，符合预期）、指纹一致、带时间戳；`SIGNING.txt` 标记 `UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE`；测试证书已删除并恢复未签名验证包 |
| 全仓源文档本地 Markdown 链接 | 290 个本地链接，0 死链 |

> 说明：以上计数为按执行次数；Engine 套件的 66 个用例会在 in-process 与 worker 各执行一次。第三轮不再引用第二轮的 311/245 或旧包哈希。

---

## 2. 第三轮发现与修复

### 2.1 原生引擎（`src/HelloZip.Engine`）

| 编号 | 发现 | 修复与回归 |
|---|---|---|
| N1 | 同名条目批量重命名时冲突查找呈 O(k²)，30,000 个同名条目可导致长时间占用 | 引入 `NewKeySummary` 一次汇总目标键，重命名冲突检查降为 O(n)；30,000 同名条目回归在 3 秒内完成 |
| N2 | `overwrite=1` 对分卷首卷 `.001` 或只剩 `.002` 的残缺卷集可能只覆盖一卷，破坏原有卷集 | 覆盖前识别卷集并拒绝；缺少 `.001` 但存在 `.002` 同样拒绝，原卷哈希不变；普通单文件覆盖正例保留 |
| N3 | FAT/exFAT 无稳定 FileId（卷序列非零但 index 为 0）时，提取的目录钉住与身份比较可能误判/重开父链 | `index==0` 走无稳定 FileId 分支；合成 identity 使用单调递增 token 不复用；`RememberHeldDirectory` 不关闭当前 pinned 父句柄，延后到 `deferredDirectoryHandles_` 统一回收；`PinSymlinkTarget` 先无跟随打开叶再决定目录；1030 层深树在合成 identity 注入下回归通过。测试开关 `HELLOZIP_ENGINE_TEST_FORCE_SYNTHETIC_FILE_IDENTITY` 与既有测试总闸 `HELLOZIP_ENGINE_TEST_HOOKS=1` 双重门控，默认 fail-closed |
| N4 | `raw` / `he` 的布尔值 `0/no/off/false` 未统一归一，明文追加边界不一致 | 统一布尔解析：`0/no/off/false` 为 false，`1/yes/on/true` 为 true；明文 append 允许、加密要求仍拒绝；新增 `AppendEncryptionBoundary` 回归 |
| N5 | 压缩流格式合成单流名（如 `CON.gz`）未走归档路径段校验，保留设备名可落盘 | 合成名改走 `ValidateArchivePathSegment`，`CON/aux` 等回退为 `data`；`AllWritableFormatsRoundtrip` 覆盖 |
| N6 | 取消后仍可能应用延迟的目录元数据；最终全量验证还发现 7-Zip 在进度回调已请求取消后仍可能返回 `S_OK`，导致取消被报告为成功 | `E_ABORT` 后不应用延迟目录元数据；延迟元数据应用前后与循环内检查取消；在 `Extract` 返回后直接检查 control 的 cancelFlag，即使底层返回 `S_OK` 也以 `E_ABORT` 结束且不再改写输出。`pause / resume / cancel` 回归（in-process + worker）通过 |

补充：测试 runner 增加条件跳过统计（Result 尾缀 `N conditional check(s) skipped`），第三轮实际为 0 跳过；Verify 的 `Result:\s+(\d+) passed` 解析仍兼容。

### 2.2 Core / Worker / CLI

| 编号 | 发现 | 修复与回归 |
|---|---|---|
| C1 | FAT/exFAT 不支持 `FileDispositionInfoEx`（class 21）时，复制失败后的回滚无法删除已创建目录/只读文件 | 回滚增加 `FileDispositionInfo`（class 4）回退；仅对不支持类错误（如 87/50/1）回退，真实访问拒绝（5）不回退并向上报告未回滚条目；强制错误注入测试覆盖根目录回滚、只读文件/嵌套目录回滚、真实失败不静默 |
| C2 | `SettingsStore.Save` 全量写回会覆盖并发写入的其他字段；列顺序第 4 项（index 3）在归一化时丢失；损坏 profile 上的保存可能因“全默认=无变化”误报成功 | 增加 baseline 与选择性保存，只写相对上次读取/成功写入有变化的字段；部分失败时仅已成功字段更新 baseline；列顺序保留 0..3；无 baseline 时先做结构化读取探测，损坏/只读 profile 返回 `ReadOnly` 失败且不覆盖原文件。新增 `SettingsColumnOrderRoundtrip`、`SettingsStoreBaselineSelectiveSave` 回归，原 `ErrorSemanticsAndRegistryResults` 仍通过 |
| C3 | `CredentialErrors` 把包含撇号的普通路径误判为密码/凭据错误 | 收紧路径短语排除规则；新增 `CredentialPathPhraseExclusion` |
| C4 | `DiagnosticsReport` 未脱敏 Config/Log/LastError 中的用户目录；`Redact` 对尾部反斜杠的 profile 路径漏脱敏 | 所有路径型字段统一按当前 profile 根脱敏，覆盖末尾反斜杠变体；新增 `DiagnosticsUserProfileRedaction`、`DiagnosticsRedactionVariants`，原脱敏测试继续通过 |
| C5 | Worker 活性只依赖原生 progress；加密 delete/rename/append 等在 verify 阶段可长时间无 progress，被宿主 inactivity 误杀；响应已到但本地 progress 回调尚未排空时也会被误杀 | Worker 为显式 `heartbeat=true` 的请求启动独立 `RequestHeartbeat`（默认 30s，测试可用 `HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS` 缩短），随请求 finally 停止；宿主将 heartbeat 进度作为活性信号但不调用用户回调。`WorkerConnection` 记录已响应请求，响应已到而 progress 尚未 drain 时不再触发 inactivity 杀 worker，Dispose 可取消已响应但未排空的请求。新增专用心跳、响应排空、Dispose 回归，全部通过 |
| C6 | CLI/GUI 的“输出位于输入目录内”只比较路径；输出若是指向输入目录内文件的**外部硬链接别名**，路径检查通过，覆盖时仍把旧归档读入新归档（第三轮 PoC 复现：退出码 0，生成包内出现 `in/old.zip` 旧归档） | `ArchiveWorkflowHelper.IsInsideAnyInputTree` 对已存在的文件输出读取文件身份，并在目录输入树中只对同长度文件比较 volume serial + file index；命中硬链接别名即视为位于输入树内；无法读取/完整枚举时 fail-closed。`PathSafety` 抽出可复用的文件身份读取。新增 Core 回归断言：外部硬链接别名被检测、同长度无关外部文件仍允许。复测 CLI 退出码 2、错误明确、`in/old.zip` 与原别名内容/大小均未改写（均 187 字节，无新归档生成） |

Core 测试由 56 增至 61；以上新增测试均纳入默认 Verify。CLI 黑盒仍为 22 项。

### 2.3 WPF 应用（`src/HelloZip`）

| 编号 | 发现 | 修复与回归 |
|---|---|---|
| U1 | 列顺序归一化丢失第 4 列 | 见 C2（`SettingsStore.NormalizeColumnOrder` 保留 0..3），`SettingsColumnOrderRoundtrip` 覆盖 |
| U2 | 地址栏导航的旧 continuation 可覆盖新导航；归档内双击目录使用可变的 `ArchivePrefix + item.Name`，A/B 目录同名/重复条目时打开错误位置；打开归档后刷新失败被忽略 | 导航请求版本/取消令牌丢弃过期结果；归档目录改用 `ArchiveSessionController.DirectoryPrefixForRelativePath(item.RelativePath)` 并验证 `ArchivePrefixExists`；`OpenArchiveWithPromptAsync` 返回实际刷新结果，不再吞掉失败 |
| U3 | 可见主窗口转发无头命令期间可被关闭，导致命令/对话框失去 owner 或竞态 | `DialogOwner` 对可见主窗口返回自身（不再因 `_externalActionDepth>0` 置 null）；新增 `OnClosing`：可见且仍有活动无头命令/外部动作深度时取消本次关闭，待命令结束后再允许关闭；WPF 自检通过 |
| U4 | 选择键只用显示名/路径，归档模式下同名文件与目录、重复条目冲突 | `SelectionKey` 归档模式改为 `A|{D/F}|{ArchiveIndex or -}|{RelativePath}`，区分类型、归档索引与路径 |
| U5 | 单实例管道负载上限 65,536 字符，CJK 经 JSON 转义 + 32,767 命令行上限可截断 | `MaxPayloadChars` 提高到 262,144，并加注释说明 CJK/JSON 膨胀；反射契约测试覆盖 |
| U6 | 拖出多个文件夹时排序按原始名称，反斜杠分隔的深层目录可能排在浅层前 | 排序改为先按名称中的 `/` 数量（深度）再按名称，保持父目录在子目录前 |

App 测试由 77 增至 78；新增 `Round3NavigationAndForwardingContracts` 覆盖静态契约、helper 与 `MaxPayloadChars`。WPF `--self-test` 在 Clean Verify 中 `status=OK`，65 格式 / 36 编解码器，`window_visible` / 对话框与工作流字段全部通过。

### 2.4 发布工程、脚本与文档

| 编号 | 发现 | 修复与回归 |
|---|---|---|
| R1 | `Test-InstallFlow` 的 Burn 卸载失败后 fallback `msiexec /x` 成功清理，会把失败的 Burn 卸载变成 PASS | 新增 `Invoke-BurnUninstall`：先按 Burn 自身退出码（必须 0）与产品是否已移除双重判定；失败时 `msiexec /x` 仅做清理，并**无条件记录 Burn 失败**，清理错误附加在失败信息中；两处 Burn 卸载（框架依赖版、自包含版）统一调用 |
| R2 | fuzz 启动 `hz` 后、assign 到 Job Object 前存在子进程逃逸窗口 | 改为 `CREATE_SUSPENDED` 启动，先创建并 assign Job Object，再 `ResumeThread`；assign 失败抛错；语法/AST 校验通过 |
| R3 | GitHub Actions 使用可变 tag，供应链未固定 | 所有 job 的 checkout/setup-dotnet/setup-python/upload-artifact 均 pin 40 位 commit SHA；Python 固定 `3.13`；新增 `.github/dependabot.yml` 每周检查 GitHub Actions 更新。**已在 GitHub 托管 runner 实跑通过**（verify 与 package 均 `success`，run `52078251348`；首次运行暴露的测试时序问题已修复，见 CHANGELOG 与第 5 节） |
| R4 | Package 中途失败可能留下新产物与旧 checksum/manifest/SIGNING 混合 | 外层 try/catch 维护当前版本产物列表，失败时只删除该版本的 ZIP/MSI/Setup、对应 `.sha256`、两个 manifest、`SHA256SUMS.txt`、`SIGNING.txt`；删除失败会警告列出，原异常重抛；`-Clean` 先移除当前版本两个旧 manifest 再重建 |
| R5 | ShellExtension 的 `lpVerb == null`（偏移 0）回归依赖测试输出目录中是否恰有 `HelloZip.exe`，可能跳过或误启动应用 | 测试在独立临时目录复制 DLL（无任何父/兄弟 `HelloZip.exe`），加载隔离副本，断言命令被接受并到达 `CreateProcess` 后返回 `HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND)`；不再条件跳过。测试进程对真实 `HKCU\Software\HelloZip\Options` 做前后快照，使用临时根重定向并在 finally 清理 |
| R6 | 签名校验仅警告，可能发布非 `Valid` 产物 | `Assert-HelloZipSignedFile` 默认要求 `Status=Valid`（受信任链、哈希匹配、证书有效），否则终止打包；仅显式 `-AllowUntrustedTestCertificate` 时接受自签测试证书的 `NotTrusted`/`UnknownError`，并贯穿 Package/Build/Common；`SIGNING.txt` 标记 `SIGNED WITH UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE`。正常发布不得使用该开关。**第三轮实跑测试**：用临时自签 CodeSigning 证书（`CurrentUser\My`，SHA-1 `699425DB3EDC6B786C86B6385DD1AB45B3445243`，测试后已删除）运行 `Package-HelloZip.ps1 -Clean -CertificateThumbprint <sha1> -AllowUntrustedTestCertificate` 成功；4 个容器和便携 ZIP 内 8 个项目二进制经 `Get-AuthenticodeSignature` 均为 `UnknownError`、证书指纹一致且带时间戳；Build-HelloZipInstallers 在签名前后两次 Burn 提取均确认 Setup 内嵌 MSI 与独立签名 MSI SHA-256 相同；`SIGNING.txt` 首行为 `SIGNED WITH UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE`。测试后已恢复未签名验证包并删除测试证书。**真实受信任证书与受信任链 `Valid` 仍需维护者用自己的证书实跑** |
| R7 | 文档中旧报告数字/哈希无历史限定；README 未链接最新报告；缺少简单发布指南 | 第二轮报告、第一轮审阅、0.1.3 旧 Release Record 顶部加历史说明并链接本报告；README/EN、CHANGELOG、RELEASING、RELEASE_CHECKLIST 统一第三轮数字与链接；新增 [PUBLISH_GUIDE.md](../PUBLISH_GUIDE.md) |

### 2.5 最终验证过程中新发现的问题

1. **提取取消被 7-Zip 返回 `S_OK` 吞掉**：见 N6，已修复并在 in-process/worker 两模式回归通过。
2. **CLI 硬链接别名自嵌入**：见 C6，已修复，PoC 复测拒绝。
3. **一次并发覆盖测试瞬态失败**：首次全量 Engine 运行时，`OVERWRITE_ALL late-appearing target collision` 在覆盖已有 `a.txt` 时一次返回 `ERROR_ACCESS_DENIED`（0x80070005），而同一测试的其它运行均通过。随后该测试定向连续 8 次（in-process + worker 共 16 次执行）全部通过，两轮完整 Clean Verify 的 Engine 148 也全部通过。测试观察者以 `ReadWrite | Delete` 共享打开目标，未发现产品逻辑的确定性缺陷；保留为时序敏感的回归，后续如再出现应优先检查测试观察者句柄与杀毒/索引器干扰。

---

## 3. 最终验证记录

以下全部在最终源码状态（含 N6 取消修复与 C6 CLI 硬链接别名修复）上重新执行；日志在 `artifacts\`（不入库）。

| 验证 | 实际结果 | 证据 |
|---|---|---|
| `pwsh -File tools\Verify-HelloZip.ps1 -Clean` | **ALL PASS**，0 warning / 0 error；Engine 148（0 跳过）/ Core 61 / App 78 / CLI 22 / ShellExtension 8 = **317 passed / 0 failed（251 个用例）**；WPF `status=OK`、`window_visible=True`、65 格式 / 36 编解码器 | `artifacts\round3-verify.log`、`artifacts\verify\logs\run-*.log`、`artifacts\verify\wpf-self-test-Release.txt` |
| `powershell.exe -File tools\Package-HelloZip.ps1 -Clean`（内部用 Windows PowerShell 5.1 再次 Clean Verify，随后 WiX 打包） | **ALL PASS**；Windows PowerShell 5.1 的 Clean Verify 同样 148/61/78/22/8；生成 ZIP、框架依赖版 MSI/Setup、自包含版 MSI/Setup、两个清单、`.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`；MSI ICE 与 Burn 内嵌 MSI 一致性自检通过 | `artifacts\round3-package.log` |
| `powershell.exe -File tools\Test-InstallerScripts.ps1` | **PASS**；PS 5.1 解析、WiX XML、payload 白名单、65 文件/460 文件清单与生成 `Payload.wxi` 一致、71 扩展与 Shell CLSID 对齐 | `artifacts\round3-installer-scripts.log` |
| `powershell.exe -File tools\Test-InstallFlow.ps1` | **PASS（460 checks）**；框架依赖版与自包含版的 MSI、Burn 均完成静默安装→文件/CLI/注册表/启动菜单/旧注册项清理校验→同版本重装→卸载；安装版 `HelloZip.exe --self-test` `status=OK`；脚本结束时产品已卸载 | `artifacts\final-installflow-precommit.log`（最终脚本与最终包复跑） |
| 默认 fuzz（最终二进制） | `--mode t` / `l` / `x` 各 `seeds=14 expected=14`、`mutants=504`、`anomalies=0`、退出码 0；默认临时根自动清理 | `artifacts\round3-evidence\fuzz-{t,l,x}-final.log` |
| 独立哈希向量 | **156/156 一致**（CRC32/CRC64/SHA-1/SHA-256/BLAKE3/xxHash64 × 26 个长度边界，含 0/1/2,500,000 字节） | `artifacts\round3-evidence\hash-check-final.log` |
| link-escape PoC | 退出码 1，明确拒绝符号链接；`a.txt` 未创建，既有外部目标未被改写 | `artifacts\round3-evidence\link-escape-final.log` |
| 既有硬链接目标 PoC | 退出码 1，拒绝硬链接到非本次提取创建的既有文件；`sentinel.txt` 内容保持 `ORIGINAL-SENTINEL`、无 `alias.txt`、未建立同 inode | `artifacts\round3-evidence\hardlink-existing-final.log` |
| 磁盘预算 PoC | 退出码 1（`0x80070070`）；第 4 块被拒绝，前 3 块与硬链接共享 inode，无 `hz-*` 临时残留 | `artifacts\round3-evidence\budget-final.log` |
| CLI 硬链接别名自嵌入 PoC | 修复前退出码 0，生成包含 `in/old.zip` 的新归档；修复后退出码 2、错误明确，`in/old.zip` 与外部别名保持 187 字节且内容未变 | `artifacts\round3-evidence\cli-hardlink-run.log`、`cli-hardlink-fixed.log` |
| MSVC `/analyze`（Engine / ShellExtension，`NativeRecommendedRules.ruleset`） | 两个项目均 **0 告警 0 错误**（`/t:Rebuild /p:RunCodeAnalysis=true`，已清除重复大小写代理变量） | `artifacts\round3-evidence\msvc-analyze-engine.log`、`msvc-analyze-shellext.log` |
| 自签测试证书签名管线（仅测试） | `Package -Clean -CertificateThumbprint <临时证书> -AllowUntrustedTestCertificate` 退出码 0；4 个容器（MSI/Setup × 2）与便携 ZIP 内 8 个项目二进制 `Status=UnknownError`（不受信任链的预期状态）、证书指纹一致、`TimeStamperCertificate` 非空；两次 Burn 提取确认内嵌签名 MSI 与独立 MSI 哈希一致；`SIGNING.txt` 明确 NOT FOR RELEASE。随后恢复未签名验证包、删除 `CurrentUser\My` 测试证书；测试签名包不保留为交付物 | `artifacts\round3-package-testsigned.log`、`artifacts\round3-evidence\testsigned-SIGNING.txt`、`testsigned-SHA256SUMS.txt` |
| Portable ZIP 自检 | 解压后 `HelloZip.exe --self-test` `status=OK`、`window_visible=True`、`abi=3`、65 格式 / 36 编解码器；`hz --version` 输出 `hz 0.1.3`；存在 `portable.mode` | `artifacts\round3-evidence\portable-selftest.txt` |
| 全仓源文档本地 Markdown 链接（排除生成目录/历史产物） | **290 个本地链接，0 个死链** | `artifacts\round3-evidence\markdown-links.log` |
| 校验和一致性 | `SHA256SUMS.txt` 7/7 一致；5 个产物侧 `.sha256` 与目标字节一致 | 本轮命令输出，见下文哈希 |

说明：Windows PowerShell 5.1 的 Clean Verify 结果来自 Package 内部的 Verify；最终打包后单独重跑了 `Test-InstallerScripts.ps1` 与安装流程。`fuzz` 的最终重跑日志文件名带 `-final`，早先一轮同参数结果保留为 `fuzz-{t,l,x}.log`。

**定稿后的补充复核（round4/round5）**：第三轮报告定稿后，在最终脚本与安装定义上又执行了一轮本机复核：`Test-InstallFlow.ps1` 覆盖同版本重装并支持 `-OldMsiPath` 跨版本升级检查，在最终脚本与最终包上复跑结果为 **460 checks PASS**（`artifacts\final-installflow-precommit.log`；早先 round4 中间脚本版本的 `round4-installflow.log` 为 490 checks，脚本定稿后为 460）；另用合成 0.1.2 旧版包演练了 0.1.2→0.1.3 跨版本升级路径（退出码 0，证据：`artifacts\round3-evidence\round4-synthetic-012-build.log`、`round4-upgrade-final-clsid.log`、`artifacts\round4-sameversion\upgrade-sameversion.log`）；`Test-InstallerScripts.ps1` 在最终脚本上复跑 PASS（`artifacts\round3-evidence\round4-installer-scripts.log`）。最终本地验证包于 14:28–14:29 由 `Package-HelloZip.ps1 -Clean` 重新生成，第 4 节哈希/大小已更新为该次重建值。

---

## 4. 最终未签名验证包

包目录：`artifacts\package\`（被 `.gitignore` 忽略，不入库）。最终本地验证包重建自 `HEAD fae574f056fd3a3cb84f6b7280cfc7832f474f26` + **dirty 工作树**（14:28–14:29 重建），`SIGNING.txt` 首行为 `HelloZip 0.1.3 Authenticode signing status: UNSIGNED`。**这些哈希只对应本机未提交工作树验证包，不是最终 Release 包哈希**；干净提交/标签后重新打包会得到新的哈希，届时以 Release 附件 `SHA256SUMS.txt` 为准。

| 文件 | 字节数 | SHA-256 |
|---|---:|---|
| `HelloZip-0.1.3-x64-portable.zip` | 4,900,320 | `37e63717dbf3f8447c451cab6f93d762634cf08a9b98ecae0e8c363416dfc1ec` |
| `HelloZip-0.1.3-x64.msi` | 5,377,425 | `84665a90420b800b72e000f6227f83c3296a8c9b2ff03e83ce2abff153a87144` |
| `HelloZip-0.1.3-x64-setup.exe` | 6,492,137 | `71bfc4f5a0b9ae93ae3592fb49a8aa74749951cade418aec89accf7338297737` |
| `HelloZip-0.1.3-x64-selfcontained.msi` | 55,221,714 | `5d7012b256e1c5b04a59cfa96a245ff99014a6a50b26b8040454ac297ec1bd75` |
| `HelloZip-0.1.3-x64-selfcontained-setup.exe` | 55,863,481 | `28e4437c8da990a95aea73ffff1098e94907e1b26152b50d7dba96b0b98e94e9` |
| `HelloZip-0.1.3-x64-manifest.txt`（65 文件） | 5,712 | `57030e9937cbfb9dbcf1a2cd380b75c2ef0fce0b37c40d77124d58182f2c8517` |
| `HelloZip-0.1.3-x64-selfcontained-manifest.txt`（460 文件） | 45,167 | `e633adad57c85e6e7feb4f38fe24a034165ff2cf2b36196fbfb4d85e7a264722` |

`SHA256SUMS.txt`（711 字节）覆盖以上 7 项并已逐项复核一致；5 个产物的同名 `.sha256` 也与产物一致。`SIGNING.txt`（1,258 字节）明确披露：5 个容器、全部项目自有 payload PE、第三方 `7z*.dll`/`*.sfx` 与自包含运行时均未签名；`working tree dirty`；未附任何旧提交后缀。该包已用于安装流程与 Portable 自检；**不得直接上传为 Release**。

---

## 5. 仍需人工/外部处理的门禁

以下事项**无法在本机由源码修复或替代**，发布前必须由维护者/法务处理：

1. **提交、标签与发布**：全部改动仍在工作树；需要维护者审阅后提交、在干净提交上重建并打 `v0.1.3` 附注标签、推送、创建 GitHub Release（见 [PUBLISH_GUIDE.md](../PUBLISH_GUIDE.md)）。
2. **真实受信任证书签名与时间戳**：需要发布者自己的受信任代码签名证书。未签名发布必须明确披露并公布校验和；不能用 `-AllowUntrustedTestCertificate` 的产物发布。
3. **法律/许可 gate（LGPL 2.1 §6 等）**：`7z*.dll` 固定哈希与用户替换机制是否满足 LGPL、随包第三方许可材料是否完整，需要法务/维护者书面结论；本轮只做技术披露与文档，不构成法律意见。
4. **真实桌面/Explorer 与系统矩阵**：右键菜单在更多 Windows 版本/高 DPI/多显示器下的可见性、安装版 GUI 人工走查、旧版本跨版本升级、慢盘/UNC/SMB、50,000+ 文件目录、非中英文区域设置，按 [RELEASE_CHECKLIST.md](../RELEASE_CHECKLIST.md) 人工确认。
5. **GitHub 托管 runner（已关闭）**：`.github/workflows/verify.yml` 的 verify 与 package 已于 2026-12-27 在 GitHub 托管 runner 上实跑成功（verify 与 package 均 `success`，run `52078251348`）；首次运行暴露的两处测试时序问题（Worker 心跳/回调人工超时被误杀、提取提交竞态观察器启动过晚）已修复。nightly 已有成功运行记录，后续按每日定时任务继续观察。
6. **最终干净提交后的重建**：本报告的包哈希只对应本机未提交工作树，**不是发布包哈希**；干净提交/标签后必须重新执行 Clean Verify 与 Package，并重新生成 `SIGNING.txt`、`SHA256SUMS.txt`。

---

## 6. 证据与日志

- 本机验证日志（不入库）：`artifacts\round3-verify.log`、`artifacts\verify\logs\`、`artifacts\verify\wpf-self-test-Release.txt`
- 打包日志：`artifacts\round3-package.log`（最终）
- 安装流程日志：`artifacts\round3-installflow.log`（最终）
- 第三轮定向证据：`artifacts\round3-evidence\`（fuzz 三模式、hash-check、link-escape、hardlink-existing、budget、CLI hardlink 自嵌入前后、MSVC `/analyze`、Markdown 链接检查）
- 静态检查：`artifacts\round3-installer-scripts.log`
- 第一轮/第二轮历史报告与证据：`docs\archive\PRE_RELEASE_AUDIT_2026-12-27.md`、`docs\archive\POST_FIX_REVIEW_2026-12-27.md` 及其中引用的旧日志（旧包哈希已失效，不得复用）

**最终意见**：第三轮发现的可本地修复项已关闭并通过当前工作树的全量自动化验证；在完成提交/干净重建/真实受信任签名/法务与人工桌面确认之前，不宣称已发布或可直接上传现有 `artifacts\package`。
