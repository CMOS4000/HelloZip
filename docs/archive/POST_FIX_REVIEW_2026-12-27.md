# HelloZip 0.1.3 上架前整改结果与第二轮完整复审报告

> **历史第二轮报告说明（2026-12-27 后续补记）**：本文的 311/245 测试数字、包哈希、已关闭问题清单和“最终冻结说明”只代表第二轮收口时的状态，已被后续第三轮全量复审取代。第三轮新发现、修复、最终 317/251 验证与最新验证包哈希见 [ROUND3_FINAL_REVIEW_2026-12-27.md](ROUND3_FINAL_REVIEW_2026-12-27.md)；照着做的发布步骤见 [PUBLISH_GUIDE.md](../PUBLISH_GUIDE.md)。

- 日期：2026-12-27
- 基线：[第一轮上架前独立审阅报告与整改计划](PRE_RELEASE_AUDIT_2026-12-27.md)（审阅快照为 `HEAD fae574f` + 当时未提交工作树）
- 性质：按第一轮报告逐类修复，随后进行独立只读复审、全量自动化回归、定向安全 PoC 与干净打包验证
- 总结论：**源码层面的可本地修复项已完成并通过 311 项自动化测试；定向安全 PoC 全部被封堵。当前剩余事项均是明确的外部/人工发布门禁，不是已知高危源码缺陷。当前干净重建的包用于验证，仍不可直接作为最终 Release 包发布**（原因见“仍需人工/外部完成”）。

---

## 1. 最终结论

| 维度 | 整改后结论 |
|---|---|
| Clean Release 构建 + 自动化测试 | **ALL PASS**：0 warning / 0 error；Engine 148 / Core 56 / App 77 / CLI 22 / ShellExtension 8 = **311 passed / 0 failed（245 个用例）** |
| WPF 自检（隔离 profile） | `status=OK`、窗口可见、65 格式 / 36 编解码器、`dialogs_ok` / `workflow_ok` / `cancel_workflow_ok` / `screenshot_ok` 等全部 True |
| 独立参考哈希 | 6 算法 × 26 个大小 = **156/156** 与 `hashlib` / `blake3` / `xxhash` / 逐位 CRC64 一致 |
| 恶意/边界归档黑盒 | 13 种 ZIP 路径攻击全部拒绝；TAR 合法链式/硬链接保留；越界、自引用、锚点跳板、既有 sentinel、预算耗尽均按设计失败且无临时残留 |
| 模糊测试（最终逻辑） | `t` / `l` / `x` 各 **504 例，anomalies=0**；正常清理、失败退出码与 `KEEP` 语义另测通过 |
| 原生 MSVC `/analyze` | 最终 Engine（清堆上 reparse buffer 后）与 ShellExtension 均 **0 warning / 0 error** |
| 完整 Clean 打包 | `Package-HelloZip.ps1 -Clean` **退出码 0**；生成 Portable ZIP、两个 MSI/Burn 对、两个 manifest、校验和与 `SIGNING.txt`；SHA-256 汇总 **7/7**、逐文件 `.sha256` **5/5** 全匹配；MSI File 表 65 / 460、含 2 SFX / 自包含 coreclr |
| 发布状态 | **仍为未签名验证包**：`SIGNING.txt=UNSIGNED`，工作树未提交（`source commit fae574f…; working tree dirty`），`ProductVersion=0.1.3` 不再附旧 hash。最终发布须提交、打 `v0.1.3` 标签、在该干净提交上重建并重核哈希 |
| 仍需外部/人工 | 法务确认 LGPL 用户替换/许可材料；真实证书签名构建；物理 exFAT/FAT32 盘；真实桌面交互/DPI/Narrator/Explorer/拖出；干净 Windows VM 安装/升级/卸载；托管 CI `package` job 首跑；提交/标签/发布 |

**工程评价**：第一轮指出的 P0/P1/P2 源码问题均已修复或针对明确外部条件保留，未发现尚未关闭的高/中危源码缺陷。整改尽量沿用原有边界：原生改动集中在已有 `engine_extract.cpp` / `engine_compress.cpp` / `engine_streams.cpp` 原语中；托管层没有新增服务层级；UI 规则集中到已有 helper；Worker 只新增一个向后兼容的可选 `heartbeat` 字段。复审也明确记录：原生提取文件已增至约 2850 行、信任表增多，后续应做非紧急的结构拆分，而不是继续叠逻辑。

---

## 2. 第一轮问题的逐项关闭情况

### 2.1 P0 发布与安全

| 编号 | 状态 | 整改与证据 |
|---|---|---|
| REL-01 版本/工作树 | **Party 关闭：代码与文档已修；提交/标签/最终重建待维护者** | `Directory.Build.props` 设 `IncludeSourceRevisionInInformationalVersion=false`，重新构建后 `hz.exe`/`HelloZip.dll` ProductVersion 均为 `0.1.3`；README/EN 删除生成 `0.1.0`、`v0.1.0` 旧说明；`Test-InstallerScripts` 扫描版本/产物/tag 事实；最终包仍如实记录 `working tree dirty`，这是验证包不是 Release 包。剩余动作只能由维护者执行，见第 7 节 |
| REL-02 LGPL/许可 | **外部法务项仍开放；披露已加严** | 没有伪造“已合规”。README/EN、THIRD_PARTY_NOTICES、PROVENANCE、RELEASING、RELEASE_CHECKLIST 明确写：7-Zip LGPL 2.1-or-later；当前 SHA-256 强固定/重编译替换与 LGPL §6 的相容性待法务；现有 `licenses/` 非 LGPL 全文、分组件许可/源码材料未补齐。未改安全 pin；待法务决定后补许可正文与替换机制 |
| SEC-01 硬链接预算绕过 | **关闭** | 覆盖时仅当 reparse-safe 句柄确认旧对象为普通非重解析文件、`NumberOfLinks==1` 且可回收实际分配量 `min(AllocationSize, EndOfFile) > 0` 才 credit；pin 写入期间阻止替换，rename 前用同一函数复算，不再符合则撤销 credit；失败退款。含普通覆盖正控、重复硬链接别名反控、稀疏文件测试。最终 CLI PoC 在 3×64 KiB 预算下于第 4 轮 `A.bin` 失败（`0x80070070`），只留下 A/H1/H2/H3、无临时残留 |
| SEC-02 既有链接跳板逃逸 | **关闭（剩余仅本地同权限并发残余，已注释）** | 词法解析后按实际目标链：祖先/最终对象用 reparse-safe 句柄校验并 pin，拒绝既有 symlink/junction、悬空目标；本次创建的链式 symlink 用 `createdSymlinks_` 记录目标，后续 hop 经 `OpenLeafObjectRelative` + `FSCTL_GET_REPARSE_POINT` 复读并比对 target，发布前再次复验。最终 PoC `a→既有 b→根外` 退出 1、不创建 `a`；合法链/跨目录链/目录链/1030 层深树通过；本地 hop 被换成 junction 的测试拒绝 |
| FUNC-01 FAT/exFAT 复制文件夹 | **关闭（物理盘待人工验证）** | `FileTreeCopier.GetTagInfo` 仅对 87/50/1 回退 `GetFileInformationByHandle` 取属性，真实 junction 仍被 `FILE_ATTRIBUTE_REPARSE_POINT` 拒绝；针对回退的强制错误测试与原 NTFS 安全测试通过。物理 exFAT/FAT32 无法在本机非提权环境挂载，保留为发布前实盘验收 |
| REL-03 签名链路 | **脚本已修；真实证书未实测** | 统一 `HelloZipSignablePayloadRelativePaths`，便携/框架/自包含三个 staging 在写 manifest 前均调用 `Invoke-HelloZipSignPayload`；`Build-HelloZipInstallers` 在构建 Burn 前签临时 MSI、之后对已签 MSI 建 Burn，再签 Setup 并无二次修改 MSI；Burn 解包后再次确认内嵌已签 MSI 字节一致；Package 最终只验证四个容器签名、不重签 MSI；`SIGNING.txt` 逐变体列出已签项目二进制、未签第三方/runtime/非 PE 文件、证书算法、时间戳、构建来源与工作树状态。检查了未签名路径实际成功；签名路径无证书未运行 |

### 2.2 P1 安全、可靠性与发布链路

| 编号 | 状态 | 整改与验证 |
|---|---|---|
| SEC-03 既有只读文件被硬链接/清只读 | **关闭** | 仅允许硬链接指向本次提取已提交的普通文件身份（卷序列+FileId）；新硬链接登记身份；`SetReadOnlyAttributeRelative` 只在 `NumberOfLinks==1` 时操作。最终 PoC 指向既有只读 `sentinel.txt` 退出 1、别名不存在、原文件内容与 0444 权限均不变；合法 A→H1→H2 链与随后覆盖 A 的测试通过 |
| SEC-04 `t` 不校验链接目标 | **关闭（硬链接存在性为明确设计边界）** | `LinkProperties` + `ValidateLinkTargetLexical` 同时在 Test/Extract 的词法路径运行：危险 symlink 目标、越界/自引用/冒号、同时声明两类链接都会使 `t`/Test 失败；缺失硬链接目标在 Test 仍只能通过（无目标目录），README/Engine ABI 注释/CLI 契约已说明仅在 Extract 校验存在性/归属。最终 `symlink-root-relative` 等 `t=1,x=1`；合法链 `t=0,x=0` |
| SEC-05 压缩扫描→取流 TOCTOU | **关闭** | 扫描每个输入根时以 `FILE_FLAG_OPEN_REPARSE_POINT` 打开并持有 `ScanRootAnchor`（根自身非 reparse）；`OpenScannedInputFile` 对目录根后代按句柄逐级拒绝 reparse，对单文件根复制锚句柄重置偏移；`CreateInFileStreamFromHandle` 让 7z 只读已打开句柄；叶校验 tag + size + mtime。扫描后把子目录换成外部 junction 或把文件叶换成外部 symlink 的 watcher 测试（in-process/worker）均失败且无归档/staging；以 junction 作为输入根祖先的正常归档/单文件回归成功 |
| FUNC-02 FAT Zone.Identifier 误报 | **关闭（实盘待人工）** | `IsMissingZoneStreamError` 把 1/2/3/50/123 视为无流；mode2 先扩展名过滤，再按规范路径 `_seen.TryAdd` 去重，最后才对 `_zoneReadFailed` 计数；真实读取错误仍报告。错误分类/重复计数的回归通过 |
| WORKER-01 长操作误杀 | **关闭** | 协议新增可选 `Heartbeat`；Host `extract/test/create/delete/rename` 都显式发送 `heartbeat=true`；Worker 在无用户 Progress 时仍发既有 `progress` 通知作心跳，Host 不调用用户回调；旧 raw 请求未带 heartbeat 保持“一请求一响应”。缩短超时回归覆盖无 Progress 的 Extract、CreateArchive、Raw 协议；最终 2GiB Extraction 与 12000 文件创建类用例通过 |
| WORKER-02 pending 回调孤儿 | **关闭** | `ActiveHostCallback` 租约同时管理 pending 与 gate 槽位，一次发放一次释放；Worker 等待超时发 `callbackAbandoned` 通知，Host 立即释放该回调 pending/gate；主请求结束 finally 按 context 清理遗留、迟到完成幂等；dispose 竞态安全。回归：超时后仍阻塞的 overwrite handler 不再阻止后续静默请求超时杀 worker，Dispose 立即返回 |
| REL-04 过期生成 `Payload.wxi` | **关闭** | 删除被跟踪静态文件；Build 每次从真实 payload 生成到 `artifacts\obj\installer\Payload.wxi`，通过 WiX `-i` 定位；`Test-InstallerScripts` 阻止静态文件重现、验证生成路径且打包后逐文件对比 manifest（当前版本 manifest 存在而 include 缺失则失败）。`Verify -Clean` 保留该生成 include；`Package -Clean` 在 Verify 前清当前版本旧 manifest，修复了“清单存在但 include 缺失导致 Verify/Package 互锁”的恢复问题。真实完整打包并二次静态检查通过 |
| REL-05 Shell 测试写真实 HKCU | **关闭** | `RegOverridePredefKey(HKCU,tempRoot)` 将整个测试进程 HKCU 重定向；创建前记录 `Tests`/`HelloZip` 是否已存在；退出时检查恢复 RC、关闭句柄、`RegDeleteTreeW` 后补 `RegDeleteKeyW` 删除临时根，再校验根不存在，并按记录只删除本次新建的空父键；真实 Options 前后快照完全相同。最终 8 项 Shell 测试通过并输出 cleanup 成功，运行前后 `HKCU\Software\HelloZip\Tests` 均不存在 |
| REL-06 WiX 前置/CI 打包 | **关闭（托管 runner 待首跑）** | README/EN/RELEASING 提供固定版本 WiX 5.0.2 与三个 5.0.2 扩展的可复制安装命令、联网/离线缓存说明；Build 校验扩展 DLL SHA-256；workflow 新增 `package` job（工具链、WiX、`Package -Clean`、打包后静态检查、产物上传），YAML 解析确认 3 jobs。本机完整 Package 通过，GitHub 托管 runner 尚未运行 |

### 2.3 Core、CLI、UI 与文档

| 范围 | 处理结果 |
|---|---|
| CORE-01 FileHasher 尾块取消 | 最后 Read 后、after 校验后、最终进度回调后、Finish 前后均检查取消；最终 100% 进度移到一致性校验成功后；4KiB/1MiB/0B 在最终进度取消、并发改写先报 IOException 等回归通过 |
| CORE-02 诊断脱敏 | 支持 JSON 字符串值、单/双引号带空格、反斜杠、JSON 转义、PowerShell `''` 与反引号/`""` 转义；普通值/幂等/不误伤上下文回归通过 |
| CORE-03 profile 并发保存 | 写入前获取按规范路径 SHA-256 命名的 `Local\` Mutex、重新载入最新磁盘状态、只合并当前键、原子替换后 adopt；覆盖顺序合并、两实例并发各 25 键、陈旧实例续写、损坏转只读、锁超时/AbandonedMutex。跨 Windows 会话/路径别名仍为低风险残余（见第 7 节） |
| CORE-04 哈希承诺 | README/代码注释统一：仅 same-handle 大小/时间戳一致性 best-effort，不保证等长原地改写、恢复时间或同大小路径替换；不再写“绝不返回”的过度承诺 |
| CORE-05 硬链接临时叶残留 | 创建后打开校验失败时经 `DeleteRegularFileRelative(parent, tempLeaf)` 相对父句柄清理；新增故障注入回归断言无 `hz-lnk-*` 残留、目标完好、别名未发布 |
| CLI-01 控制/双向字符转义 | 统一 `EscapeUntrustedText` 覆盖 C0/C1、全部 Unicode Format 类、U+202A–E/2066–69/200E/F/061C/200B、U+2028/2029，运用于列出、哈希、创建、提取、删除、重命名、合并及全部 catch；JSON 保留原始字符串语义；诊断逐行转义。RLO 文件名黑盒 `hz h` 实测不再输出裸 RLO |
| CLI-02 重复选项/边界 | 同一 canonical 的重复（短/长别名、重复 flag、`--lang`/`--lang=`）退出 2；`--` 后仍为字面路径；顶层 `help/version` 的多余参数/重复 `--verbose` 也校验；合法 `hz --version --verbose`、`--help --lang en` 保持。CLI 黑盒 22 项内含新增断言全部通过 |
| UI-01 错误密码缓存 | 修改密码 prompt 不再立即缓存；新增 `SelectPasswordForReopenAfterMutation` 纯策略：成功沿用本次输入、凭据失败返回 null 不写回、非凭据失败最多复用操作前旧缓存；删除、重命名、拖入追加、分别压缩/ Rewrite 恢复统一接入；连续错→重试→成功的无头流程与 header-encrypted 回归通过 |
| UI-02 多选只处理第一项 | 新增 `FileSelectionRules`：Extract/Test 仅单选归档模式；Hash/Split/Combine 仅选中 1 个适用文件或空选择打开选择器；Rename 单选且目录可定位。工具栏/上下文菜单/More 菜单/ handlers 双层执行；多选禁用并尝试直接调用给明确提示，不静默丢项 |
| UI-03 同名新建文件夹 | `CreateDirectoryW` 原子创建（`\\?\` 长路径），返回结构化 `NewFolderResult`；同名目录/文件/大小写/尾点/并发创建严格报冲突；UI 保留输入重新提示，不再复用旧目录 |
| UI-04 重命名陈旧目标 | SelectionChanged 与列表上下文菜单打开时，若当前选中不是 `_renameTarget` 则取消重命名条；Commit 再核对“唯一选中==目标”；A→选 B/清空选择后强制提交均 no-op，文件不变 |
| UI-05/06 对话框与自适应 | 全部 15 个顶层对话框接入 `WindowAppearanceHelper.ConstrainToWorkArea(capHeight:true)`；MessageDialog、OperationCompleteDialog、CreateArchive、Settings 及本轮补齐的 Extract、AdvancedOptions、ArchiveInfo、Overwrite、PasswordEntry、Progress、SmartStrategy、Split、TextInput 等正文可滚动、footer 在滚动区外；HashWindow 改确定进度+pending 文案；helper 只改 Min*/Max* 不覆盖声明 Width/Height，在 SourceInitialized/Loaded/DpiChanged/LocationChanged 按当前显示器重算，HWND=0 不应用主屏猜测。真实 150%/200%/32pt 渲染仍需桌面人工确认 |
| UI-07 虚拟目录重命名 | menu 禁用 + RenameSelectedCore 进入编辑条前 fail-fast 并解释；仅含 `dir/file.txt` 的 ZIP 回归断言不开条、不调引擎、显示一次提示 |
| UI-08 排序/刷新选择 | ApplySort 保存逻辑键/滚动偏移，同目录/归档上下文才恢复；重建期间 `_refreshingList` 防二次事件；列表选择/状态计数回归通过，滚动恢复为 best-effort 需实机确认 |
| UI-09 可访问性 | 地址栏/重命名框/文件列表/创建/解压/设置表单增加资源名称或 `LabeledBy`；文件列表行样式绑定 `Name`；“?”说明改可聚焦按钮；消息框主按钮默认焦点；中英 551 个 key 一致。Narrator 真实朗读仍待人工 |
| UI-10 低优先 | 中文资源更正 Zone.Identifier/字大小/“每个项目单独压缩”；密码输入允许纯空格；点文件 `.gitignore` 默认名回退完整名称；地址栏不存在归档子路径报错不伪装空目录；归档模式“属性”菜单改为“压缩包信息”；HashWindow 不再依赖无动画的不确定进度条 |
| DOC/工程卫生 | 修复 CLSID 7→1、旧版“1.6.0 起”表述、README 升级状态、CHANGELOG 死链、打包 README 命令列表、STATIC_ANALYSIS 的 MSVC 代理变量 MSB6001 复现与清理步骤；RELEASING 不再虚称扫描自身；fuzz 临时根默认清理、清理失败退出 1、`KEEP=1` 只打印 KEEP_BASE；当前中英 README/CHANGELOG/验收清单/RELEASING 数字统一 311/245；历史版本里的旧 297 等作为历史保留。全仓源文档本地 Markdown 链接检查零死链（不含生成 bin/obj 中复制的说明文档） |
| WORKER-03/04 | 同步 FileCommitted 首次失败设粘性标志，只向 Host 询问一次，之后短路并在返回后抛根因；新增 Worker 本地 ArchiveControl 使无 control 调用也能在失败时取消后续解压；批量 committed 路径按 256 条/512K 字符增量入 outbound，finally 只补尾批。outbound Channel 无界仍为已知接受项 |

---

## 3. 复审过程与发现闭环

整改不是一次成型，最终结果经过以下独立复核：

1. **第一轮原审**发现 P0/P1/P2 问题，见第一轮报告。
2. **第一轮修复**后由 3 名独立只读复审员分别复查原生、托管/WPF、发布/CLI。复审抓到并推动修复的二次问题包括：
   - 测试阈值脚本未同步（Verify 与 Package 会在构建前失败）；
   - `RegDeleteTreeW` 不删临时根自身，Registry 隔离仍有空键/父键残留；
   - fuzz 清理失败仍返回 0、KEEP 文案误导；
   - Worker 心跳只覆盖 extract/test，Create/Rename/Delete 仍可 10 分钟误杀；同步 FileCommitted 失败后后续文件仍逐个等待；
   - WPF 三条同步 Zone 回调吞失败；Extract 等对话框仍无滚动/高度上限；工作区约束 helper 会按主屏永久缩小窗口；ArchivePrefixExists 把文件当目录；
   - SEC-01 对稀疏/压缩旧目标按逻辑大小高估 credit；符号链接父句柄在 >1024 层可能被 LRU 驱逐；SEC-05 以卷根逐级拒绝导致输入根之上有 junction/卷挂载点的合法压缩回归；信任表陈旧 hop 可被本地替换；测试无法判别旧记录是否更新；
   - CHANGELOG 抢跑/数字不一致、CONTRIBUTING 隔离描述过时、清单存在而 include 缺失时 Verify 与 Package 互锁；
   - PowerShell 5.1 下 `SIGNING.txt` 未签名分支字符串数组拼接被解析为多个元素，导致 `shell\0.1.3\...` 路径被拆三行（实际完整打包时发现并修复，加括号后重建核验）；
   - MSVC `/analyze` 对 16 KiB 栈上 reparse buffer 报 C6262（实际最终分析发现，改 `std::vector<unsigned char>` 堆存储后两个原生项目均 0 warning）。
3. **最终只读复审结论**：
   - 原生复审（修正后快照）：前轮 1–4、6 全部关闭；未发现新中/高危缺陷；只剩本地同权限并发窗口、压缩文件 AllocationSize 未实盘、Worker TAR 直接测试缺失等低风险/覆盖残余；
   - 托管/WPF 复审：上轮 1–5、7、9、10 关闭，6/8 为低风险残余；未发现新的中/高风险，认为心跳 opt-in、粘性失败、Zone 事后计数、helper 只改限制并按事件重算均为可解释的单一策略；
   - 发布复审：阈值、fuzz、CLI、Registry 清理、临时根删除等关闭；其发现的恢复互锁已在本轮补修并最终 Package 实测；文档抢跑在全量 311 实测通过后成为真实记录；CONTRIBUTING 过时措辞已修。

> 结论：最终源码没有已知的阻塞性高/中危问题；保留的是低风险残余与明确不能在本机完成的人工/外部验证，不是把“未验证”写成“已通过”。

---

## 4. 最终实际测试记录

### 4.1 构建与自动化

- `tools\Verify-HelloZip.ps1 -Clean`（Release x64，重新构建全部原生与 8 个 .NET 项目）：
  - 原生 Engine/ShellExtension 0 warning / 0 error；Core/App/Worker/CLI 及测试项目 0 warning / 0 error；
  - Engine 148 / Core 56 / App 77 / CLI 22 / ShellExtension 8 = **311 passed / 0 failed**；
  - WPF `status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`screenshot_ok=True`、65 formats / 36 codecs；
  - 最终 `Package-HelloZip.ps1 -Clean` 内部再次完整执行同一 Clean Verify 全绿，随后生成全部产物。
- `tools\Test-InstallerScripts.ps1`：PowerShell 5.1 解析全部工具脚本通过；静态断言通过；打包后再次运行确认生成的 `artifacts\obj\installer\Payload.wxi` 与最终 self-contained manifest 460 文件逐项一致。
- 原生 `/analyze`：最终 Engine / ShellExtension 均 0 warning / 0 error（清除重复代理环境变量后执行）。
- 最终哈希参考：`HASH_CHECKS=156 FAILURES=0`（结果来自本轮 Release `hz.exe`）。
- 最终 fuzz：见 4.2。

### 4.2 最终模糊测试

- `python tools\fuzz_archives.py --mode t` / `l` / `x`，默认每 seed 36、14 seeds，每个模式 **504 例**。
- 结果：
  - `mode=t`: `seeds=14 expected=14`, `done mode=t cases=504 elapsed=178.6s ... anomalies=0`；
  - `mode=l`: `done mode=l cases=504 elapsed=163.4s ... anomalies=0`；
  - `mode=x`: `done mode=x cases=504 elapsed=167.5s ... anomalies=0`；
  - 三种模式均退出码 0，脚本自己的 `hz-fuzz-*` 临时根已清理（重定向的父目录为空）。
- 说明：fuzz 之后仅做一处无语义变化的告警修复——把 `HopIsRecordedRelativeSymlink` 的 16 KiB reparse buffer 从栈移到等大小堆 `std::vector<unsigned char>` 以消除 MSVC C6262；随后最终源码重新执行完整 Clean Verify + Package 全绿，原生 `/analyze` 也重新为 0 warning。此为验证用未签名构建，不称作签名发布包。

### 4.3 最终定向安全与负向结果

| 场景 | 最终行为 |
|---|---|
| 既有根外链接 `b.txt` + 归档 `a.txt→b.txt` | `hz x` 退出 1：`target 'b.txt' does not resolve to an existing plain file or directory inside extraction root without untrusted reparse points`；不创建 `a.txt`，根外文件未动 |
| 预置只读 `sentinel.txt` + TAR 硬链接 `alias→sentinel` + 普通覆盖 alias | `hz x` 退出 1：`pre-existing files cannot be hard-linked`；`alias` 不存在，`sentinel` 内容与 0444 权限保持 |
| 4 轮硬链接覆盖 + 3×64KiB 测试预算 | 在第 4 轮 `A.bin` 退出 1（`0x80070070`）；留下 A/H1/H2/H3 且内容/身份对应各轮，无 `hz-ext-*` 临时残留；预算封顶生效 |
| 恶意 ZIP 路径（../、盘符、UNC、ADS、CON/NUL、尾点空格、中间..、控制字符共 13 类） | 全部 `hz t` / `hz x` 退出 1，无根外文件 |
| 合法 TAR 链 `d/real.txt`、`to-real→real.txt`、`to-link→to-real`、硬链接 `h/real-hard→d/real.txt` | `hz t` 与 `hz x` 退出 0；真实 symlink 链、硬链接与内容保留 |
| 词法危险 TAR 链接（上跳、自引用、目录根 .. 等） | `hz t` 也退出 1（此前只 x 拒绝）；缺失硬链接目标仍 t=0 / x=1 属文档化的存在性限制 |
| 扫描后子目录换 junction / 文件叶换 symlink | Engine 测试（in-process + worker）确定失败、无归档与 staging 残留 |
| junction/挂载点作为输入根祖先（正常输入） | 目录根与单文件根均成功创建并 round-trip 验证；仅根以下 reparse 被拒 |
| 1030 层深目录 symlink | in-process + worker 成功，链接落在正确父目录，证明 LRU pin 修复有效 |
| 预算正控：普通独占覆盖 A,A,B 在 2 块预算内 | 成功（证明只对明确独占旧对象 credit，而非粗暴关闭 credit） |
| 预算稀疏文件：1 MiB 逻辑、0 分配预置 X + 64KiB B + 单块预算 | X 覆盖成功、B 因预算不足失败，无临时残留；旧逻辑会错误让 B 通过 |

### 4.4 最终发布包（由最终源码 Clean 重建，验证用非 Release）

| 产物 | 大小（字节） | SHA-256（`SHA256SUMS.txt` 复核一致） |
|---|---:|---|
| `HelloZip-0.1.3-x64-portable.zip` | 4,895,057 | `b34db84e988c36018421075757e161a9637667de628fcd34d728477edebea1ed` |
| `HelloZip-0.1.3-x64.msi` | 5,373,329 | `a33f63713fae236f5f51ba36ba287decbbd29ed0997f1eaae00073f6516d5747` |
| `HelloZip-0.1.3-x64-setup.exe` | 6,488,795 | `1fe87f9489de49447cd3599653df9d5bf08ad772d99ac59fc8e60534681160a7` |
| `HelloZip-0.1.3-x64-selfcontained.msi` | 55,209,426 | `89783e4a60073293a2a8672c9de5483fed6e1ea96b1d85d619d21eb031560c00` |
| `HelloZip-0.1.3-x64-selfcontained-setup.exe` | 55,852,631 | `da0f342efe20a920f95d346c761add0013f5743880ad9da4b34a7c5e084e9f67` |
| `HelloZip-0.1.3-x64-manifest.txt` | 5,712 | `4832d7907ff6f92f78c52925dba396a46dfcbb7020baee10ec6ff7fb260c229f` |
| `HelloZip-0.1.3-x64-selfcontained-manifest.txt` | 45,167 | `4cdcd6b797728d11fa42e25bc02918aaac7914499a3c15c5fd2d35f141ffb29e` |

核对结果：`SHA256SUMS.txt` **7/7 OK**；五个单产物 `.sha256` **5/5 OK**；WiX decompile 确认最终 MSI File 表：框架版 65 文件（2 个 SFX stub、0 coreclr）、自包含版 460 文件（2 个 SFX stub、1 coreclr、全部运行时/Shell 扩展），`Version=0.1.3`。四个 `.msi/.exe` 容器 `Get-AuthenticodeSignature = NotSigned`；`SIGNING.txt` 逐项披露 `UNSIGNED`、全部自有 PE、第三方/runtime 未签、`source commit fae574f…; working tree dirty`、ProductVersion `0.1.3`。这些哈希只对应本次 dirty 验证构建，**提交/打标签后必须重建并更新**，不得当作最终 Release 哈希。

---

## 5. 架构与代码质量评价

### 5.1 保持清晰的部分

- **信任边界仍在原处**：原生安全修复仍使用原有 `OBJ_DONT_REPARSE`、受保护目录句柄、临时叶 → rename 发布模型，没有引入第二套路径库或外部安全服务；新增 helper 都在 `ExtractCallback`/压缩回调内，单一职责可读（`ReclaimableReplacementBytes`、`ActiveParentPin`、`ScanRootAnchor`、`OpenScannedInputFile`、`ValidateLinkTargetLexical`）。
- **没有新增层层服务**：WPF 使用已有 `FileOperationService` / `ArchiveSessionController` / `WindowAppearanceHelper` 承载单一规则；`FileSelectionRules` 是一组纯函数，不是新框架。
- **协议向后兼容**：Worker `heartbeat` 为可选参数，默认旧客户端帧形状不变；回调放弃通知 `callbackAbandoned` 对旧 Host 是未知 notification，可安全忽略；长操作心跳复用已有 progress 帧，不另造 RPC。
- **发布脚本复用**：签名清单/helper 在 Installer.Common 统一，避免框架/自包含各自一份名单；生成 include 移出源码目录并受 manifest 对比保护。

### 5.2 仍需记录的技术债（不阻塞，但不宜继续堆叠）

1. `engine_extract.cpp` 约 2850 行，`ExtractCallback` 内三套信任表（committed path owner、owned file identities、created symlinks）、普通文件与链接覆盖决策存在重复逻辑。后续可抽独立 `ExtractFileTransaction/ExtractLinkPolicy` 单元或内部 header，在保持同一安全策略下减重；**本轮不冒险大拆**，避免最后阶段引入未知。
2. 原生扫描枚举仍按路径（FindFirstFileEx）而后读取用锚句柄；本地并发写者在扫描期间改变输入根未受影响对象可能只造成扫描失败/不一致，未发现把根外字节写入归档的路径。后续可将枚举也句柄化。
3. 测试仍以自研 console runner + WPF 无头/源码契约为主要形式；未加入真实桌面 UI 自动化。
4. `Directory.Build.props` 关闭 InformationalVersion 自动附提交，最终来源依靠 `SIGNING.txt` 记录的 commit/dirty 与发布标签；这是为防止旧提交假信息的有意选择。

---

## 6. 仍需人工/外部完成的事项（不应伪造为已修）

| 事项 | 原因/影响的验收 |
|---|---|
| 最终提交、`v0.1.3` 标签、干净提交重建 | 当前 `git status` 仍为 109 个已跟踪改动（含删 3 个历史文档、删 `installer/Payload.wxi` 等）+ 11 个未跟踪交付文件（含本报告、原审核报告、发布记录、新资产与 CoreText 等）；本次不代替维护者 commit/tag/push。现有新包是 dirty 验证包，`SIGNING.txt` 如实记录。必须在提交后重跑 Package、重核哈希再发布 |
| LGPL/第三方许可法务 | REL-02 需法务书面结论；开发者/用户替换机制待定；随包 LGPL 全文、zstd/Brotli/LZ4/LZ5/Lizard 等分组件许可与源码材料尚未补入。本轮仅披露与提升透明度 |
| 真实证书签名 | 需测试证书与正式证书各跑一次 `Package -CertificateThumbprint ...`；实际验证 `signtool`/时间戳/Burn detach-reattach/Setup 解包内嵌已签 MSI/各 PE `Get-AuthenticodeSignature=Valid`。本轮未持证书，未实跑 |
| 物理 exFAT/FAT32 | FileTreeCopier 回退仅用强制 87/50/1 测试；ZoneId 123 分类纯 helper；需真实 U 盘或 exFAT VHD 验证 NTFS↔exFAT 文件/文件夹复制、MOTW 无警告、取消回滚 |
| 真实桌面 UI/EXE | CUA 授权此前超时，未重试。需人工/桌面自动化确认：全部窗口 1366×768@150%、1920×1080@200%、32pt 字号滚动与 footer 可见（尤其 OverwriteWindow 6 按钮）、多显示器移动/DpiChanged、Narrator 表单与文件列表、键盘编辑重命名/排序选择恢复、拖出文件 COM 实际触发、失败 Zone 提示、Explorer 菜单 |
| 干净 VM 安装矩阵 | 本机已有 HelloZip 0.1.3，为避免覆盖未重跑安装/卸载/升级。需在干净 Windows 10/11 x64 VM：框架依赖版有/无 .NET 10 运行时、自包含独立安装、MSI 与 Burn、重装、0.1.2→0.1.3 升级、卸载无残留/保留用户数据；现有 `Test-InstallFlow` 可在一次性环境执行 |
| GitHub 托管 CI `package` job | YAML 已校验但尚未 push 到仓库，未在 GitHub `windows-latest` 上运行；需观察 .NET SDK 11.0.101/VS18/v143 回退、WiX 联网安装、完整打包耗时与上传 |
| 原生低风险残余 | (a) 预算 credit 在 close pin→rename 的极短窗口、或旧对象仍有其他 share-delete 句柄时可能延迟释放/高估；(b) 可信 hop 在最终复读后到 publish 的极短窗口、或提取结束后目标被本地有权限者改写，超出归档防护；(c) 压缩文件 AllocationSize 语义未实盘，稀疏已测；(d) 测试环境变量钩子 Release 仍存在但均显式 opt-in/fail-closed。这些不阻塞归档威胁模型，但应在 README/限制表保持披露。 |
| 其他低风险 | `FileRegistryBackend` 锁为 `Local\` 且按词法大路径散列，跨会话/8.3 别名/联接路径可绕开（需同 profile 高并发才触发）；Worker outbound 仍无界 Channel（既有 L25 接受）；OverwriteWindow 极端 32pt footer 高度仍是人工重点；CLI 诊断多行保留所有换行的潜在字段注入目前 CLI 未填错误/stderr 字段，未可达；测试 `HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS` 仍单变量开发旋钮。 |

---

## 7. 建议的最终发布操作顺序（给人执行）

1. 审阅本报告与 `git diff`；确认不再需要改动后 `git add` 全部项目文件/测试/文档/新资产，提交为一个发布 commit；确认 `git status --porcelain` 为空。
2. `git tag v0.1.3`（或决定的新版本并同步 `Directory.Build.props`/README/CHANGELOG/RELEASE_RECORD），不要移动已存在旧标签。不要 push 前复用当前 dirty 验证包。
3. 在该干净提交上运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean`（含 WPF smoke）与 `tools\Test-InstallerScripts.ps1`。
4. 若发布签名版：准备受信任证书与 `signtool`，执行 `tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <SHA1>`；完整核验签名、时间戳、Burn 内嵌同字节，更新 `SIGNING.txt`/哈希。若坚持未签名，保留 `UNSIGNED` 并公开发布校验和。
5. 在干净 VM/物理 exFAT/真实桌面完成第 6 节人工矩阵，填 `docs\RELEASE_CHECKLIST.md` 并新建/更新最终发布记录（当前 0.1.3 记录旧哈希仅历史，不得当最终包）。
6. 发布前逐项重新计算 `SHA256SUMS.txt` 与单文件 `.sha256`，只上传该干净提交的产物；记录 CI run 链接/结果。
7. 法务许可书面结论与许可文件补入若尚未完成，应在 Release notes/项目主页如实披露，不应宣称完全合规。

---

## 8. 成果文件与清理

- 主要交付：本报告、[第一轮审核报告](PRE_RELEASE_AUDIT_2026-12-27.md)、更新后的 README/EN、CHANGELOG、RELEASING、RELEASE_CHECKLIST、CONTRIBUTING、发布/构建/验证脚本、源代码与回归测试、重新生成的 `artifacts\package` 验证包。
- 已清理的本轮临时物：删除整个 `artifacts\audit-fix-integration`；删除 `artifacts\audit-20261227` 中被 PoC 重新生成的 `hash-vectors/`、`link-escape/`、`malformed/` 数据树；删除 `artifacts\audit-fix-final` 中的 PoC 输入输出、WiX decompile 临时文件、`fuzz-tmp`、较早中间构建日志与同义重复日志；删除 `artifacts\verify\wpf-profile-Release` 临时 profile。保留精简、可复核的证据：`artifacts\audit-20261227` 原审 38 个文件（约 746 KB，含原审脚本、日志、PoC 与截图）；`artifacts\audit-fix-final` 12 个文件（约 35 KB：最终 `package-release-candidate.log`、早期 `final-verify.log`、fuzz t/l/x 日志、最终 PoC 日志、原生分析日志、hash-check）。最终 Package 生成的 `artifacts\obj\installer\Payload.wxi` 保留用于打包后静态校验（ignored 中间物）。
- 最终工作树没有被删除任何源码、测试、发布脚本、许可/来源文档、`artifacts\package` 新产物或 `docs/` 报告；上一轮已清理的 `.trae/`、`.screenshots/`、`artifacts/manual-acceptance/` 等继续保持不存在。
- 没有修改既有产品源码来伪造报告，也没有更改/删除用户现有安装、真实证书、用户文档或发布历史；git 历史未提交、未打 tag。

**最终冻结说明**：本报告记录的哈希、日志与 311/245 测试结果对应最后一轮已执行的工程状态；此后只做报告/证据文件收尾，不再改动源码、测试、发布脚本或发布包。
