# HelloZip 第三轮安全与质量审计报告

- 日期：2026-12-26（Asia/Shanghai）
- 审计基线：`HEAD 126aa5d`（已包含前两轮修复，版本号 `0.0.1`）
- 结论：本轮独立确认并修复 4 项 P2、5 项 P3；修复后 Clean Verify 全绿，剩余项均为已披露的发布待办或低风险限制。

## 1. 范围与方法

本轮复审了整个工作区：`src/HelloZip.Engine/**` 原生层、`src/HelloZip.Core/**`、`src/HelloZip.Worker/**`、`src/HelloZip/**` WPF 客户端、`src/HelloZip.Cli/**`、`src/HelloZip.ShellExtension/**`、`installer/**`、`tools/**`、`build/**`、资源文件与全部公开文档。前两轮报告仅作为线索，所有结论均以当前源码、独立复现或既有测试为依据。

执行了多轮工作：

1. 基线 `tools\Verify-HelloZip.ps1 -Clean`：212 项测试通过，WPF 自检正常。
2. 三路独立审查（原生、托管核心/Worker、前端/CLI/打包）加主代理交叉复核与动态探针。
3. 针对崩溃一致性、并发、Unicode/8.3 名字别名、取消语义、测试判定语义、CLI/UI 规则一致性进行破坏性测试。
4. 实施修复、补充回归用例，并执行最终 Clean Verify、PowerShell 7 Verify、专项探针、格式矩阵与变异归档模糊测试。

本轮发现均以当前代码可复现为前提；没有把仅有猜测的静态问题当作已确认缺陷。

## 2. 发现总表（按优先级）

| 编号 | 优先级 | 问题 | 状态 |
|---|---|---|---|
| R3-01 | **P2** | `FileSplitter.Split` / `Combine` 直接写最终名；强杀会留下最终名半成品，`Combine` 会把不完整/截断分卷当成功输出 | ✅ 已修 |
| R3-02 | **P2** | 新建归档的输入去重只用 ASCII 折叠，`Ä.txt`/`ä.txt` 等可同时入包；显式覆盖解压会静默丢一份 | ✅ 已修 |
| R3-03 | **P2** | NTFS 8.3 短名别名（`LONGFI~1.TXT` 与 `LongFileNameForAlias.txt`，含父目录别名）绕过重复检查；提取会静默覆盖第一份内容 | ✅ 已修（提取时按真实句柄路径拒绝） |
| R3-04 | **P2** | `TestOnly` / `hz t` 不检查文件与子项树冲突，对无法解压的归档仍报告“校验通过” | ✅ 已修 |
| R3-05 | **P3** | 手工分卷 / 合并以及原生 `volume=` 拆分不响应取消/暂停；原生取消后仍发布 49 个最终卷 | ✅ 已修 |
| R3-06 | **P3** | CLI `hz a` 未拒绝输出与输入同路径，与 GUI 守卫不一致；可覆盖唯一源或将旧归档嵌进自身 | ✅ 已修（写入前 exit 2） |
| R3-07 | **P3** | Worker 请求 id 每连接重置，重连时旧请求的 `finally` 可反注册新请求的回调上下文 | ✅ 已修（进程级唯一 id） |
| R3-08 | **P3** | SFX 成功后清理临时源失败会报“压缩失败”，尽管有效 EXE 已发布 | ✅ 已修（GUI 调用方统一清理临时源） |
| R3-09 | **P3** | Shell 扩展在平铺布局先探测上两级目录的 `HelloZip.exe`，可能启动错误程序 | ✅ 已修（优先同目录 exe） |

### 2.1 P2 发现详述

#### R3-01 手工分卷/合并缺少事务发布，可把截断输出报成功

- 位置：`src/HelloZip.Core/Utilities/FileSplitter.cs`（旧实现 `:62-113`、`:151-228`）；调用点 `src/HelloZip/MainWindow.Commands.cs` 的 Split/Combine 流程。
- 根因：`Split` 直接以最终 `.001…N` 为写入名；`Combine` 直接写最终输出。`Split` 遇异常可清理，但进程被强杀/掉电时清理不会运行；`Combine` 对“末卷长度小于标准卷长”的截断末卷和“致命中断后 .001…K 全部完整但后续卷缺失”的集合无法判断，仍返回成功。
- 复现（修复前基线）：
  - 96 MiB 源、1 MiB 卷，在写入第 6 个最终卷后杀掉进程：留下完整编号的 `source.bin.001…006`；随后 `Combine(.001)` 返回成功，输出 6 MiB，而源为 96 MiB。
  - 合并 32 MiB / 1 MiB 卷时杀进程：最终名 `combined.bin` 留下 6 MiB 截断文件，重试报“目标已存在”。
- 影响：用户看到“合并完成”却在无提示情况下丢失尾部数据。
- 修复：
  - `Split` 先把全部卷写入同目录唯一临时名 `.hz-vol-*` 并 `Flush(flushToDisk: true)`，写入 `.hz-manifest-*.tmp` 清单，随后按 `.002…N` → 清单 → `.001` 的顺序无替换发布；任何失败只回滚本次已发布的文件。
  - 完成清单 `.hz-parts.json` 记录卷数、总长度、标准卷长与原始数据 SHA-256。
  - `Combine` 先在输出同目录写临时文件，校验清单声明（卷数、逐卷长度、总 SHA-256）后无替换发布；失败或竞态时删除临时文件，保留外部新出现的输出。
  - 旧版无清单分卷：末卷短于标准卷长时保持兼容；**含多卷且末卷恰好等于标准卷长**时无法排除缺失尾卷，改为 fail-closed（单卷旧集合无法观察标准卷长，维持兼容）。
- 验证：新增 `FileSplitterTransactionalSafety`（截断末卷、同长度损坏、孤立清单、旧集合、全卷长歧义、预取消、进度异常、并发生成输出等），Core 40 通过；真实强杀探针在修复后只留下随机 staging 文件名，最终 `.001` 与合并输出均不存在。

#### R3-02 新建归档的 Unicode 大小写重复输入未被拒绝

- 位置：`src/HelloZip.Engine/src/engine_compress.cpp` 的 `AddUniqueItem`（旧行 `:257`）。
- 根因：其他路径（提取、rename、append）已改为 `ArchivePathKey`（分隔符统一 + BMP Unicode 折叠），但新建/首次收集输入仍使用 `Lower()`（`towlower` 在当前 C locale 只可靠折叠 ASCII）。从不同父目录选择 `Ä.txt` 与 `ä.txt`，或从 per-directory case-sensitive 目录收集两者时，两条都会进入新归档。
- 复现：`hz a case.7z one\Ä.txt two\ä.txt` exit 0，`hz l` 显示两条；解压到 NTFS 时默认策略以冲突失败；`hz x --overwrite` exit 0 但只留下 `ä.txt`，第一份内容丢失；`hz t` 仍通过。
- 修复：`AddUniqueItem` 使用 `ArchivePathKey`；重复时向上传播 `ERROR_DUP_NAME`，不再吞成 `E_FAIL`。`AppendDirectoryContents` / `AddUniqueItem` 的错误码现在正确保留。
- 验证：新增 `UnicodeCaseDuplicateInputsRejectedAtCreation`（7z/zip、文件与目录根、反例 astral 字符不折叠），in-process 与 worker 均通过；Core/Engine 全套回归通过。

#### R3-03 NTFS 8.3 短名别名可让提取静默覆盖第一份内容

- 位置：`src/HelloZip.Engine/src/engine_archive.cpp` 的提取提交流程；相关别名同样出在旧 `engine_compress.cpp` 的 rename 冲突判定。
- 根因：路径比较键只做词法折叠；NTFS 8.3 短名（`LONGFI~1.TXT` 对 `LongFileNameForAlias.txt`，或目录 `LONGDI~1` 对 `Long Directory Name`）是内核解析阶段的名字别名，能被正常打开/写入但不被键察觉。归档先写长名、再写其短别名时，第二次提交被视为普通“已存在文件覆盖”，最终只剩后一份。
- 复现（修复前 DLL）：zip 同时含 `LongFileNameForAlias.txt`（OLD）与 `LONGFI~1.TXT`（Z），`TestOnly=S_OK`、`Extract` 无回调覆盖模式返回 `S_OK`，目录只有一份且内容为 Z；父目录使用短别名的变体同样成功覆盖；rename 可把 `z.txt` 改名为该短名并成功制造这种归档。
- 修复：`ExtractCallback` 在每个文件成功提交后，通过仍打开的最终文件句柄调用 `GetFinalPathNameByHandleW`，记录展开 8.3 组件后的实际路径键；后续条目在真正提交前通过已有目标句柄解析真实路径，若命中本次已提交对象则返回 `ERROR_DUP_NAME`，无论覆盖策略为默认、覆盖还是重命名。该检查也覆盖仅父目录走短别名的情形。重复写入不再发生，第一条内容保留。
- 验证：新增 `NtfsAliasAndTestTreeValidation`（真实 `GetShortPathNameW` 探测、文件与父目录别名两种，in-process/worker），旧探针复测由“S_OK 且丢失 OLD”变为 `0x80070034` 且 OLD 保留。
- 边界：`TestOnly`/`hz t` 不依赖目标目录，无法预测目录相关的 8.3 别名；rename 仍可写入这种别名对，但提取会明确拒绝而非丢数据。上述边界已写入 README。根本替代方案（重写 8.3 名字分配模拟器）不适合作为发布前补丁，故未做。

#### R3-04 `TestOnly` 漏报文件/子项树冲突

- 位置：`src/HelloZip.Engine/src/engine_archive.cpp` 旧 `GetStream` 的测试分支只做单条路径清洗。
- 复现：zip 含 `a`（文件）与 `a/b.txt`；修复前 `hz t` 报告“校验通过”exit 0，而 `hz x` 必然失败 `0x8007010B`。
- 修复：`HZ_ExtractArchiveEx` 在 `testOnly` 时先对选中条目做树冲突预检，使用与提取相同的 `SanitizeEntryPath`、BMP Unicode 折叠及同一/父子路径关系；只对本次真正新出现的父子冲突/文件-目录类型冲突报错，路径语法错误仍由原回调保留详细信息。错误码 `ERROR_ALREADY_EXISTS`。
- 验证：新增 `NtfsAliasAndTestTreeValidation` 覆盖 `a` + `a/b.txt`：`TestOnly` 返回 `0x800700B7`，`Extract` 仍保持原失败；相关既有 rename 历史冲突测试继续通过。

### 2.2 P3 发现详述

- **R3-05 取消/暂停语义不完整**：`SplitArchiveIntoVolumes` 的读取、写入、发布循环没有 `PollControl`，在后台设置取消标志后 3/3 仍成功发布 49 卷；托管 `FileSplitter` 的 `CancellationToken` 未由 SplitWindow 传入，Pause 也未接入。修复：原生函数接收并轮询 `HZ_Control`，取消时删除临时/已发布卷返回 `E_ABORT`；`FileSplitter.Split/Combine` 增加可选 `ArchiveControl` 并接入；UI 调用传入 `ctx.Control`。复测：原生 3/3 取消返回 `0x80004004`、最终卷 0 个；Core 预取消用例无最终/临时残留。
- **R3-06 CLI 输出与输入同路径**：GUI 有 `OutputPathSafety.Validate`，CLI 没有。`hz a s.txt s.txt -f zstd --overwrite` 会先压缩再替换唯一源；`hz a self.7z self.7z --overwrite` 会把旧 7z 当成员嵌入自身。独立复验认为流格式首次结果仍是可解压的有效 zstd 帧（并非某些初报所说的损坏帧），但同路径替换/旧包自嵌套仍是明确误用面。修复：`AddArchive` 写入前对所有输入做 `PathSafety.IsSamePath`（经 junction/8.3/大小写解析）；命中即用法错误退出 2。验证：新 CLI 断言及手动探针均显示源 SHA 不变。
- **R3-07 Worker 回调上下文编号复用**：`WorkerConnection._nextId` 每连接从 1 重新开始，而 `WorkerEngine._callbackContexts` 是引擎级 requestId 字典；重连窗口内旧请求的 `finally` 可能删除新请求的上下文，旧延迟回调也可能命中新上下文。未作出确定性动态复现，按静态并发缺陷修复为进程级 `Interlocked` 请求 id；全套 Worker 回归通过。
- **R3-08 SFX 发布后清理失败误报**：`SfxBuilder.Build` 先发布最终 EXE，再删除源；后者若瞬时失败（如杀毒扫描占用）异常会让 GUI 显示“压缩失败”，但有效输出已在磁盘。修复：GUI 两处 SFX 调用改传 `deleteSourceArchive: false`，临时源归档由调用方已有的 `finally` 统一尽力清理；SfxBuilder 对直接 API 调用方仍保留原有删除语义。
- **R3-09 Shell 扩展平铺布局 exe 解析**：旧 `GetSiblingAppExe` 先探测 DLL 上两级目录的 `HelloZip.exe`，再回退同目录；平铺布局下若上两级恰好存在同名程序会被优先启动。修复：先返回同目录且非目录的 `HelloZip.exe`，不存在时才走上两级（版本化 MSI 布局）。独立平铺布局探针在同目录与上两级各放一个占位 `HelloZip.exe`，`GetIcon` 返回同目录路径，PASS。未安装/注册 Shell 扩展；该探针直接加载构建产物验证。

## 3. 最终验证

最终工作树通过：

| 检查 | 结果 |
|---|---|
| Clean Release 构建（PowerShell 5.1 驱动） | 0 warnings / 0 errors；`HelloZip verification: ALL PASS (Release, clean full rebuild)` |
| 自动化测试 | **224 passed / 0 failed**：Engine 123（56 in-process + 67 worker）/ Core 40 / App 36 / CLI 16 / ShellExtension 9 |
| WPF `--self-test` | `status=OK`，65 formats / 36 codecs / ABI 3 |
| PowerShell 7 Verify | ALL PASS |
| 变异归档模糊测试 | 基线（126aa5d）1,960 个新变异，0 异常；修复后另跑 504 个回归变异，0 异常 |
| 全格式矩阵 | 7z 13 种方法、zip 8 种方法、tar 3 种、wim 1 种、8 种流格式（含真实 TAR 层）全部创建/测试/列表/解压往返通过 |

关键修复回归：

- 真实强杀 Split：只留下随机 `.hz-vol-*` 临时文件，无任何最终 `.001…N`；强杀 Combine：无最终输出，只有随机 `.hz-merge-*` 临时文件。
- NTFS 8.3 别名：提取返回 `0x80070034`，首条 `OLD` 内容保留；同长度损坏/截断/卷数不符由清单拒绝，旧版多卷满末卷 fail-closed。
- `volume=` 取消：3/3 返回 `E_ABORT`，最终卷 0 个；托管分卷/合并预取消与进度异常无残留。
- TestOnly 树冲突返回 `0x800700B7`；Unicode 大小写重复输入在 7z/zip、两种传输下均拒绝且不产生归档；astral 名字保持可共存。
- CLI 自覆盖：exit 2 且源文件 SHA-256 不变。

## 4. 保留的已知限制与发布待办

### 4.1 第三轮结论后的补充修复（2026-12-26，同轮续修）

- **修复 8.3 别名保护的回归（自查发现）**：R3-03 最初把“解析到同一真实路径”的所有条目都当作别名碰撞。独立复测发现这误伤了普通归档中的**同名重复条目**（`a.txt` 出现两次），使默认/`--overwrite`/`--skip`/`--rename` 全部报 `ERROR_DUP_NAME`。现在 `committedPathOwners_` 同时记录真实路径与产生它的逻辑归档键（均做 Unicode 大小写折叠）：真实路径已属于**另一个逻辑键**才按别名碰撞拒绝；同一逻辑键的后续条目按调用方的覆盖策略正常处理。新增 Engine 测试 `DuplicateEntryPathsFollowOverwritePolicy`（默认取后者、`Skip` 保留首份、`Rename` 写到备用名），in-process 与 worker 两种传输均通过。
- **UI 单一操作串行门重构（对应 FRONT-R3-04）**：新增 `src/HelloZip/Services/OperationGate.cs`（令牌化租约 + FIFO `EnterAsync` 等待队列，过期租约不能释放新租约）。`MainWindow` 的 `_operationBusy` 布尔值已移除；工具栏/右键菜单/双击与回车打开/拖放/删除/重命名/粘贴/新建文件夹/分卷与合并/属性/哈希/外部编辑器与比较/选项/前进后退、地址栏/刷新等入口统一走 `ExecuteSafeAsync`（异步命令）、`ExecuteExclusive`（同步阻塞命令）或 `ExecuteNavigation`（导航在忙时忽略）；内层 helper 一律 raw，避免嵌套调用把自身租约判为忙。持有租约期间 `RootLayout.IsEnabled=false`，模态进度窗口的嵌套消息循环也无法触发第二个操作；`StartDragOut` 在整个 OLE 拖放期间持有租约。外部转交（`HandleExternalArgs`）与启动命令（`RunStartupCommandAsync`）改用 `ExecuteWhenIdleAsync`，在当前操作结束后按 FIFO 执行，不再因忙被弹窗后静默丢弃；headless 的 `_activeHeadlessCommands`/关闭逻辑保持。`DialogOwner` 语义保持原样（`IsVisible && _externalActionDepth == 0`）；`_externalActionDepth` 的“外部请求执行期间隐藏 owner”语义不变，只是把自增/自减移到拿到租约之后（排队等待期间不再提前占位）。新增 App 测试 `OperationGateExclusivity`、`MainWindowOperationGate`（反射调用真实入口、根布局禁用/恢复、排队执行）。
- **Worker 握手整体 deadline（对应 HZ-25 的启动部分）**：`WorkerConnection.StartAsync` 用一个覆盖连接 + `hello` + `createEngine` 的 `StartupTimeout`（默认 30 s，internal 可调）；超时通过取消令牌结束等待，走既有清理路径杀掉子进程、释放 Job/管道并抛 `HelloZipException 0x80004005`，详细信息指出启动超时。新增 Engine 测试 `StartupHandshakeDeadline`（测试进程以 `--pipe` + 环境标记模拟只握不回的工作进程，1.5 s 截止内失败且子进程被终止）；为此给 `HelloZip.Core` 增加 `InternalsVisibleTo("HelloZip.Engine.Tests")`。**未处理**：业务请求无 deadline、Worker `_requests`/`_outbound` 仍为无界 `Channel`。
- **CLI 显式 `-f` 与输出扩展名一致性（FRONT-R3-11 / 旧 L-03）**：新增 `ArchiveWorkflowHelper.TryGetFormatFromOutputExtension`，与 `InferFormat` 共用同一张后缀映射；`hz a` 在显式给出 `-f` 且输出名带有可识别的归档扩展名承诺了不同格式时，以用法错误（exit 2）在任何写入前拒绝。`mismatch.tar.gz -f zstd` 原先会生成 zstd 内容却保留 `.gz` 名（复合后缀还会额外套 TAR 层），现拒绝且不生成文件；`containerMismatch.7z -f zip` 同样拒绝；不认识的扩展名（`.bin`）不推断，显式 `-f` 照常生效。断言已加入现有 CLI 测试 `StreamTarWrapping`。

这些补充修复不改变原第三轮 R3-01…R3-09 的结论与证据。

### 4.2 第四轮审查与修复（2026-12-26，同轮续修）

第四轮做了四路独立审查（原生引擎、Core/Worker、WPF、CLI/Shell/安装/打包）加主线动态探针，基线为上一节的 222 项测试。审查报告与证据在 `audit/round4/{native,core,ui,cli}/`（本地，不入 Git）。**没有 P1**；确认并修复的问题如下（按修复前的严重度，原报告 ID 一并列出）：

- **N4-01…N4-04（P2，8.3 别名归属）**：上轮 `committedPathOwners_` 以“逻辑归档路径”为 owner 造成三处误判/漏判——(a) RENAME 写到备用目标后，后续与目标同名的归档条目被误报为 8.3 别名（`renameowner`/`guiauto`）；(b) SKIP 的既有目标未登记，后续 8.3 别名可覆盖用户选择保留的文件；(c) RENAME 保留的原目标同样未登记；(d) RENAME 目标完全不登记，目标的 8.3 别名可覆盖刚写出的文件。修复：现有目标在 SKIP/OVERWRITE 之后立即登记；RENAME 时登记**原目标**；RENAME 目标用它自己的**目标相对路径**作键（`currentOwnerKey_`，`\\?\` 前缀先归一），成功提交后用该键登记。最终语义：同名/大小写折叠相同的逻辑条目走覆盖策略，不同拼写经别名到达同一对象一律 `ERROR_DUP_NAME`。新增 Engine 测试 `RenameTargetsAndSkipAliasesStayCorrect`。
- **N4-05（P2，栈溢出）**：`engine_compress.cpp::AppendDirectoryContents` 递归扫描在 3000 层目录（约 6 KB 路径）触发 `0xC00000FD`；归档可先植入该目录树再让用户重压缩。改为显式栈迭代先序遍历（保持 `FindNextFile` 顺序），深层树再次压缩成功。`EnsureDirectoryRecursive` 仍递归（仅涉及用户提供的输出路径）。
- **N4-06 / 尾部反斜杠（P2）**：`destDir` 带尾 `\` 时子路径出现 `\\`，`FileExistsAt` 与最终 rename 解析不一致，四策略中显式 OVERWRITE 失败 `0x80070050`。在 `GetStream` 用 `destBase` 归一（保留 `C:\` 根）后拼接；`HZ_ExtractArchiveEx` 入口的 `destAbs` 也去尾部 `\`（保留 drive root）。
- **N4-07（P3，扩展长度 RENAME 目标）**：`\\?\C:\...` 形式的目标前缀不匹配相对键而回退为绝对键，后续同名条目再次被误报；提取 `\\?\`/`\\?\UNC\` 后比较。已用原生探针 `renameextended` 复验通过。
- **U4-01 / U4-02（P2，UI 门收尾）**：禁用的 `RootLayout` 会丢键盘焦点且不恢复（F2 重命名栏打开但无法输入；按钮/导航后列表失焦）。`SetOperationBusy` 记录并在释放时恢复先前焦点（不可用则 `FileList.Focus()`），`FocusWhenIdle` 用于重命名栏。另：`OperationGate.EnterAsync` 的排队者无关闭/取消路径，headless 实例的排队命令会让 `_activeHeadlessCommands` 不归零而无法 `Shutdown()`；新增 `OperationGate.Close()`（取消全部排队、拒绝新获取、跳过已取消 waiter 不泄漏 token）并在窗口 `Closed` 调用，`ExecuteWhenIdleAsync` 捕获取消后返回。App 测试补充 Close 语义。
- **C4-01（P3 回归）**：Worker 提前退出时 shared `startupCts` 唯一 deadline 使错误要等满 30 s 才上报；恢复 linked connect CTS，`exitedTcs` 胜出后立即取消再等待 `connectTask`。
- **C4-02（P3）**：Split/Combine/SFX 的暂存名把合法长 leaf 撑过 255 字符上限。Core 与原生临时名全部改为目录内短随机 leaf（`.hz-vol-*`/`.hz-manifest-*`/`.hz-merge-*`/`.hz-sfx-*`/`.hz-tmp-*`）；相关测试与清理断言同步改名。
- **C4-03（P3 回归）**：带清单的 `Combine` 不再检查“缺 N 但存在更高编号”的陈旧分卷；将缺口扫描移到分支之前对两种情况统一执行。
- **C4-04 / S4-03（P3）**：`TryGetFormatFromOutputExtension` 未做 Windows 尾部点/空格 Trim，`out.7z `、`out.7z.` 可绕过 `-f` 一致性检查；现在先 Trim 再匹配（同 `PathSafety` 的规则）。
- **C4-05 / S4-05（P3）**：`PathSafety.IsSamePath` 只比路径串，硬链接（不同目录项、同一文件）绕过“输出==输入”。现在两路径都存在时用 `GetFileInformationByHandle` 比较卷序列号 + 文件索引；Core 测试加硬链接断言。无数值损失路径，仅守卫语义。
- **S4-01（P2，测试工具）**：`tools/fuzz_archives.py` 种子失败/零变异/发现异常时仍 exit 0。现在种子全部创建 + 基线 `hz t` 成功才继续（否则 exit 2），`mutants=0` 也 exit 2，异常 exit 1，并识别 Worker 启动失败；`HZ_FUZZ_HZ` 可指定被测 exe。
- **S4-02（P3）**：`.tar.tzst`/`.tar.txz`/`.tar.tbz2`/`.tzst` 单文件流输出未包 TAR 层；`ArchivePathSplitter` 补全复合别名表，并新增共享 `RequestsTarLayer`，CLI 的 `OutputNameRequestsTar` 改调它。CLI 测试加别名 TAR magic 断言。
- **S4-04（P3，未修，仅披露）**：上一轮新增的 `-f` 一致性检查使旧版生成的“名实不符”归档（如 7z 内容存成 `.zip`）无法再用 `--append -f 7z` 追加（exit 2）或省略 `-f`（exit 1），只能改名。这是有意的 fail-closed 行为；本版不放松规则，用户可先重命名到正确扩展名。
- **U4-05（P3）**：分别压缩时 `dialog.Run()` 的取消/失败被忽略，已完成条目的源文件仍会被删除。现在仅 `dialog.Succeeded && !dialog.WasCancelled` 时才做源删除（回收站/永久删除同规则）。
- **U4-04**：`Toolbar.Hash` 在两份 resw 中都缺失（英文界面罕见错误标题回退中文）；已补 `Hash`/`哈希校验`。

已核实但未改的项：`GetTitle/GetToolTip` 的 `std::wstring` 异常未越过捕获边界；`-f` 的规则没有错误拒绝 `-f gzip out.tar.gz`/`-f zstd out.tar.zst`/大写扩展名/`out.zipx -f zip`；`--append` 到不存在输出报明确错误；验证脚本、打包脚本、安装脚本断言未发现掩盖失败；本地化键/占位符全量扫描（0 缺失、0 越界，修复后 500 键两语一致）；WPF 自检正常。

**第四轮仍保留的已知限制**：Worker 业务请求/出站队列仍无界；部分密码临时缓冲区未清零；`ProgressWindow` 取消/完成极小窗口状态机未整体重写；`EnsureDirectoryRecursive` 仍递归；TAR 链接条目不建真实链接；`-f` 规则与旧版名实不符归档的兼容性（见 S4-04）；未签名产物与发布包重建待办；未做真实 MSI/Burn 安装、Explorer 注册与人工点击的 UI 并发验证。

> 第四轮文档与说明中，README 的“1,960 个变异用例”是历史累计数；`tools/fuzz_archives.py` 的默认值（36/seed × 14 seed = 504）与本次修复后的实测会在交付说明中给出。

这些不构成本轮引入的回归，但发布前应知悉：

1. **未签名构建产物**：MSI / Setup 默认没有 Authenticode 签名；发布前应使用受信任证书签名，或在 Release 页面明确披露并公布 SHA-256。README / README.en 已披露。
2. **发布包需在最终提交后重建**：`artifacts/package` 位于 `.gitignore` 中，不随仓库发布；现有包是在此前提交阶段生成的。完成最终提交后请重跑 `tools\Package-HelloZip.ps1 -Clean` 并重新计算 `.sha256`。
3. **同用户单实例抢注 DoS**：客户端已校验服务端 SID，跨用户参数泄露已阻断；同用户进程仍可抢占管道名导致转发不可用或冒充，这属于同用户信任域内限制，README 已如实降级描述。
4. **`TestOnly` 的目录依赖别名**：8.3 别名碰撞在提取时动态拒绝；`hz t` 不做目标目录模拟。
5. **旧版无清单分卷**：单卷旧集合无法观察标准卷长，仍按旧行为接受；多卷满末卷无法排除缺失尾卷，按 fail-closed。建议保留 Split 生成的 `.hz-parts.json`。
6. **既有低风险项**：TAR 链接条目不建立真实链接；`FileTreeCopier` 对超大文件树句柄/时间开销高；Worker 请求/出站队列仍无界；部分密码临时副本未清零；`ProgressWindow` 的取消/完成极小窗口状态机尚未整体重写；CLI 退出码 3 仍依赖英文错误短语分类。以上均不影响本轮 P2 数据完整性修复，但属于后续常规迭代议题。
7. **未做的人工/环境验证**：未实际安装/卸载/升级 MSI 或 Burn、未注册 Shell 扩展、未进行完整人工点击 UI 流程；真实远端 SMB/DFS/ReFS、FAT、磁盘满、ACL 拒绝、多用户单实例抢注未实测；未对第三方 7z.dll 做内存级模糊测试。

## 5. 证据与改动索引

- 回归入口：`tools\Verify-HelloZip.ps1`（阈值 Engine 123 / Core 40 / App 36 / CLI 16 / Shell 9）、`tools\Test-InstallerScripts.ps1`。
- 核心修复：`src/HelloZip.Core/Utilities/FileSplitter.cs`、`src/HelloZip.Engine/src/engine_compress.cpp`、`src/HelloZip.Engine/src/engine_archive.cpp`、`src/HelloZip.Cli/CliApplication.cs`、`src/HelloZip.Core/Worker/WorkerConnection.cs`、`src/HelloZip.ShellExtension/ShellExtension.cpp`、`src/HelloZip/MainWindow.Commands.cs`。
- 新增测试：`tests/HelloZip.Core.Tests/Program.cs` 的 `FileSplitterTransactionalSafety`；`tests/HelloZip.Engine.Tests/EngineTests.cs` 的 `UnicodeCaseDuplicateInputsRejectedAtCreation`、`NtfsAliasAndTestTreeValidation`；CLI 的 `AppendAndOverwrite` 自覆盖断言。
- 工作区本地取证（未纳入 Git）：`audit/round3/` 下三路审计报告、强杀探针、原生 8.3/取消/树冲突探针、格式矩阵、模糊测试与 Verify 日志；这些文件含本机路径，`.gitignore` 已排除。

> 本轮没有发现新的、未修复的 P1；4 项新增 P2 已全部修复并由自动化测试或独立探针复验。发布前剩余动作主要是签名/披露与在最终提交后重建发布包。

## 0.1.0 发布前定向风险复核（2026-12-26）

- **复核范围**：仅 P0/P1/P2（数据丢失、路径/权限边界、并发/协议、安装/卸载），不重复通读 P3。基线为 Phase 1–4 全部改动 + 0.1.0 版本号/打包/文档调整（工作树基于 `HEAD 126aa5d`）。
- **结论**：未发现未关闭的 P0/P1/P2。

**1. 数据丢失**
- 归档创建/覆盖/追加/删除/重命名/分卷/解压/删除源文件路径在 Phase 3/4 未改变核心语义；A3 的句柄相对发布、非替换发布、更新锁与失败清理保持；Q2 新增的 5 条真实引擎流程测试覆盖“打开→解压冲突（跳过/重命名/覆盖）→完成对话框删除原包”“覆盖当前打开归档自动重开（单归档与分别压缩）”“解压后删除当前归档退出归档模式”，全部 PASS。
- Q6 的 Portable ZIP 固定时间戳只改变 ZIP 条目元数据（2000-01-01），不改变文件内容、清单与校验和；解压出的文件时间固定为 2000-01-01，属可接受的低风险元数据变化，已在发布记录中说明。
- Q5 诊断信息为只读采集，不写配置或归档。

**2. 路径/权限边界**
- P3/P4 未修改解压/创建路径白名单、8.3 别名拒绝、TAR 自包含/自覆盖拒绝、分卷事务发布与更新锁逻辑。原生改动仅限 Q4 告警修复：ntdll 模块句柄判空、`BCryptHashData`/`BCryptFinishHash` 失败时摘要清零、CRC 查表循环等价改写、ShellExtension 导出 SAL 批注；经 Engine 141 / Core 47 / ShellExtension 9 测试与 MSVC `/analyze` 复核。
- 托管 P/Invoke 在 Core/Worker/App 三个程序集统一限定 `DefaultDllImportSearchPaths(System32)`，降低 DLL 搜索路径劫持面；`HelloZip.Engine.dll` 仍由 `NativeMethods` 显式解析器加载。
- CLI 密码：`--password-stdin` / `HZ_PASSWORD` 不回显；启动 Worker 前从子进程环境移除 `HZ_PASSWORD`。诊断文本对 `HZ_PASSWORD`、`HELLOZIP_WORKER_TOKEN`、password/token 赋值、`-p` 密码与用户目录脱敏，并有 Core/App 测试覆盖。

**3. 并发/协议**
- Worker 协议帧格式、握手与 ABI 3 未改变。Q4 资源释放修复中，`WorkerConnection`/`WorkerEngine`/`JsonFrameStream` 在 Dispose 后释放 CTS/Semaphore，并对并发 `Release`/`Cancel` 做 `ObjectDisposedException` 防护；`WorkerServer`/`Program` 实现 `IDisposable` 并在退出或 `using` 中释放；`MainWindow` 的视图请求 CTS 在取消后释放（在途操作只读取 `IsCancellationRequested` 或使用已调度的 `Task.Run` 令牌，未发现释放后注册路径；WPF 自检与 App 59 项测试覆盖导航/取消/过期结果丢弃）。
- Q2 的测试 seam（`TestUiMode`、完成对话框/回收覆盖、`ProgressWindow.RunWorkHeadlessForTests`、`MessageDialog` sinks）默认关闭/为空，仅测试设置，不影响生产默认行为。

**4. 安装/卸载**
- 版本号统一由 `Directory.Build.props` 驱动；`installer/Payload.wxi` 重新生成 `shell\0.1.0`；MSI/Burn 的 perUser 范围、MajorUpgrade、版本化 Shell DLL 目录通过 `tools\Test-InstallFlow.ps1` 131 项检查（MSI 安装→校验→同版本重装→卸载清理→Burn 安装→卸载清理），本机保持未安装状态。
- 0.1.0 安装包默认未签名，`SIGNING.txt` 标注 `UNSIGNED`，`SHA256SUMS.txt` 覆盖 ZIP/MSI/Setup EXE/安装清单并逐项复核一致。
- 已记录限制：未执行 0.0.1→0.1.0 跨版本升级实测（旧版产物已清理，需要旧 MSI 才能验证；同版本重装 PASS）；Explorer 右键菜单视觉可见性需在桌面会话人工确认（注册表项已由脚本验证）。

**发布前检查结果**：Clean Verify ALL PASS（0 警告 0 错误；Engine 141 / Core 47 / App 59 / CLI 21 / ShellExtension 9 = 277 项；WPF 自检 `status=OK`）；`Test-InstallerScripts.ps1` PASS；`fuzz_archives.py --mode t|l|x` 各 504 例 `anomalies=0`；`Test-InstallFlow.ps1` 131 项检查 PASS；Portable ZIP 自检 PASS（`portable.mode`、`hz 0.1.0`、GUI 自检 `status=OK`）；原生 `/analyze` 0 告警；`Test-ReproducibleBuild.ps1` 12/12 `MATCH`。详见 `docs/RELEASE_RECORD_0.1.0.md`。

**待发布者执行**：最终 `git commit`、`git tag -a v0.1.0`、`git push`（需用户明确授权）；并在最终提交后按 `docs/RELEASING.md` 重建 `artifacts/package` 与校验和（当前产物基于未提交工作树，程序集 `InformationalVersion` 仍含 `HEAD 126aa5d` 的提交信息）。
