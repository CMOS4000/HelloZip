# HelloZip 0.1.0 发布前审阅问题清单与整改计划

- 日期：2026-12-26
- 来源：对 `0.1.0` 预发布工作树的全量代码审阅（Engine / Core / Worker / CLI / WPF / ShellExtension / 安装与打包脚本 / 测试）
- 目标：解决发布前阻塞项与影响日常舒适度的问题，同时保持“双 7z 后端 + C ABI + Worker 隔离 + 托管壳层”的简洁架构，不引入新漏洞
- 范围约定：
  - 用户明确忽略：代码签名、桌面人工验收、归档模式操作偏少、自动更新/更新检查、设为默认关联
  - 技术债：只要不影响稳定性与安全，本轮暂不处理；实现本轮功能时只做必要的最小收敛

---

## 一、发布前必须处理

| 编号 | 问题 | 处理决定 | 措施 | 验收标准 | 状态 |
|---|---|---|---|---|---|
| R-1 | 工作树未提交、`artifacts\package` 产物早于最新源码（20:36 包 vs 22:04 源码），`InformationalVersion` 带旧提交 | 修复 | 完成全部改动与文档同步后执行 Clean Verify 并重新打包；提交/标签仍由维护者显式执行 | Clean Verify 全部通过；重新生成全部产物并复核 `SHA256SUMS.txt`；提交/标签由维护者执行 | 部分完成（当前工作树产物已重建并 7/7 复核；未执行 git commit/tag，最终提交后需再重建） |
| R-2 | 发布文档漂移：RELEASE_RECORD 仍写 277 项测试与旧状态，CHANGELOG 顶部仍有“未发布”，RELEASING 夜间 CI 描述缺少 `--mode x` | 修复 | 统一 README / README.en / CHANGELOG / RELEASE_RECORD / RELEASE_CHECKLIST / RELEASING 的测试数、状态与产物清单；0.1.0 定版 | 所有文档版本号、测试数（295 执行/229 用例）、产物名、限制表一致 | 完成 |
| R-3 | 产物未签名 | 暂不处理（用户指定） | 保留 `SIGNING.txt = UNSIGNED` 与 `SHA256SUMS.txt` 披露 | — | 已忽略 |
| R-4 | 仅框架依赖版；.NET 10 Desktop Runtime 只检查不引导安装 | 修复 | 新增“内含 .NET 10 运行时”的自包含安装版（自包含发布 + 独立命名 MSI / Burn Setup），与框架依赖版并列发布；打包脚本、校验和、安装测试与文档同步 | 干净环境仅运行自包含 Setup 即可启动并通过压缩/解压/卸载；自包含产物包含 `coreclr.dll/hostfxr.dll` 等运行时文件且不再依赖系统已装运行时 | 完成（460 文件自包含 payload；MSI/Burn 安装/重装/卸载与安装后 `--self-test` 通过） |
| R-5 | 真实桌面人工验收项（Explorer 菜单视觉、安装版 GUI 点击、慢 UNC 共享） | 暂不处理（用户指定） | 在发布记录中保留“需发布者人工确认” | — | 已忽略 |
| R-6 | SFX 开箱不可用：`native\x64` 与安装包均未携带 `7z.sfx` / `7zCon.sfx` | 修复 | 引入官方 7-Zip 26.06（`7z2606-x64.exe`，GitHub Release 摘要一致）中的裸 SFX stub，固定 SHA-256 并记录来源/许可；随运行时与安装包分发，打包/验证脚本校验哈希；补充真实生成并运行 SFX 的自动化测试 | 无额外手工准备时 GUI/核心库可直接生成 SFX；生成的 EXE 能自解压出完整内容；Engine 测试 in-process/worker 均通过，打包产物哈希校验通过 | 完成 |
| R-7 | 仓库根目录堆积历史审计报告与旧计划文档，部分未被跟踪或被忽略；`Documents/` 仅一份 UI 规范；`artifacts/verify` 留有旧轮次日志与截图；`.screenshots/.tmp` 为空 | 修复（已完成清理） | 保留当前发布文档与必要的许可/来源文档；删除历史审计与旧计划文件、`audit/`、旧验证日志与空目录；`Documents/UI_DESIGN_SYSTEM.md` 移入 `docs/` 并更新贡献指南链接 | 工作区无过时/冗余文件；当前文档无死链 | 完成 |

---

## 二、日常舒适度

| 编号 | 问题 | 处理决定 | 措施 | 验收标准 | 状态 |
|---|---|---|---|---|---|
| D-1 | 大归档浏览：打开时一次性拉取全部条目；每次进出目录都对全部条目做 O(N) 扫描 | 修复 | 为 `ArchiveSessionController` 增加不可变 `ArchiveEntryIndex`（惰性构建一次、按目录前缀分桶），`MainWindow` 后台刷新使用捕获快照的缓存索引；行为/排序/虚拟目录去重与旧实现一致；补充分桶语义、单次构建与 40,000 条目性能守卫 | 现有 App 测试全部通过（68 项）；新增测试证明 20 次往返导航只构建一次索引、4,000 次前缀查找达标且结果与原投影一致 | 完成 |
| D-2 | 英文界面/CLI 遇到 Core/Worker 错误时混入中文硬编码文案 | 修复 | 在 Core 引入 `CoreText`（`L`/`F` 中英双语），CLI `CliText` 与 GUI `AppSession` 共享语言状态；Worker 经 `HELLOZIP_LANG` 握手与 `setLanguage` 同步；全部 Core/Worker 用户可见错误改造；新增源码中文字符串扫描测试拦截回归 | `--lang en` 与英文界面下 Core/Worker 错误全英文；中文模式保持原中文；扫描测试与 `CoreTextLanguageSwitch` / `WorkerLanguageSync` 通过 | 完成 |
| D-3 | TAR 符号链接/硬链接不还原为真实链接，硬链接条目可能得到空文件 | 修复 | 原生引擎读取 7-Zip 属性 `kPidSymLink(54)`/`kPidHardLink(90)`：句柄相对占位文件 + `FSCTL_SET_REPARSE_POINT` 创建相对重解析点；`NtSetInformationFile(FileLinkInformation)` 相对受保护父目录句柄创建硬链接；统一走随机临时叶名 + `RenameOutFileStreamHandle` 发布并复用覆盖/重命名/别名冲突策略；目标严格限制在解压根内，无权限/非法/缺失目标明确失败 | Engine 测试覆盖真实符号链接/硬链接（含写入共享验证）、绝对/越界/缺失拒绝与 strip 场景，in-process 与 worker 均通过；`hz t` 路径规则保持 | 完成 |
| D-4 | CLI 覆盖偏窄：无归档删除/重命名、无合并分卷、无进度/静默控制 | 修复 | 新增 `hz d`（按索引删除归档条目，复用加密校验与更新锁）、`hz rn`（重命名条目）、`hz combine`（合并 `.001` 分卷并校验清单）、`--quiet` 与 `--progress`（stderr 进度，兼容 `--json`）；帮助、README、退出码与测试同步 | CLI 测试 22 项通过：删除/重命名/加密密码错误 exit 3 且归档不变/分卷合并/清单缺失英文报错/静默/进度/`--quiet --progress` 冲突 exit 2 | 完成 |
| D-5 | 归档模式可执行操作偏少（归档内新建文件夹、按钮追加等） | 暂不处理（用户指定） | — | — | 已忽略 |
| D-6 | 无自动更新 / 更新检查 | 暂不处理（用户指定，且为项目 non-goal） | — | — | 已忽略 |
| D-7 | 未注册为默认关联 | 暂不处理（用户指定；保持不抢占默认关联） | — | — | 已忽略 |

---

## 三、暂不处理的技术债（仅记录）

只要不影响稳定性与安全，本轮不做大规模重构：

- `MainWindow` 四个 partial 约 5300 行、命令流程偏长、测试 seam 属性较多（后续可做 B2 收敛）。
- 测试为自研 console runner，单文件 3000–5000 行，无过滤/并行；UI 交互自动化以自检与 seam 为主。
- `SfxBuilder` / `FileSplitter` 的托管侧发布为路径式 `File.Move`，与 native 句柄相对模型不完全对称（本地窄窗口，已披露）。
- 仓库过程文档已清理，后续不再在根目录堆放历史审计/计划文档；长期架构路线图保留于 `docs/archive/ARCHITECTURE_ROADMAP.md`。
- README L1–L28 已披露的已接受限制保持原状态（如强杀残留随机临时文件、压缩比/单文件硬上限、Worker 出站队列无界等）。

---

## 四、验证与验收标准（每项修复完成后统一执行）

1. `tools\Verify-HelloZip.ps1 -Clean`：0 warning / 0 error，全部测试套件与 WPF 自检通过（阈值随新增用例同步）。
2. `tools\Test-InstallerScripts.ps1`：全部断言通过（含新增自包含变体、SFX 固定哈希、CLI 帮助契约）。
3. `python tools\fuzz_archives.py --mode t` / `--mode l` / `--mode x`：`anomalies=0`。
4. `tools\Test-ReproducibleBuild.ps1`：12 个关键二进制全部 `MATCH`。
5. `tools\Package-HelloZip.ps1 -Clean`：生成便携 ZIP、框架依赖版 MSI / Setup、自包含版 MSI / Setup、安装清单与全部校验和；逐项复核 `SHA256SUMS.txt`。
6. `tools\Test-InstallFlow.ps1`（必要时扩展）验证框架依赖版与自包含版安装/卸载闭环。
7. 新增能力逐项自动化验证：SFX 真实生成运行、TAR 链接解压、CLI 新子命令、英文错误文案、大归档目录切换逻辑。

---

## 五、本轮清理记录

已删除（历史过程文档/旧计划/本地审计原始材料/旧验证日志与空目录）：

- 根目录：`审计报告1.md`、`未来进展.md`、`走向成熟计划.md`、`AUDIT_REPORT.md`、`FIX_REPORT.md`、`ROUND2_REPORT.md`
- `docs/SECURITY_AUDIT.md`（历史第三轮审计报告）
- `audit/`（本地审计原始材料）
- `artifacts/verify/` 旧轮次日志与截图（最终验证将重新生成）
- `.screenshots/`（仅含空 `.tmp`）

已整理：

- `Documents/UI_DESIGN_SYSTEM.md` → `docs/UI_DESIGN_SYSTEM.md`（删除空目录 `Documents/`，更新 CONTRIBUTING 链接）
- README / README.en / CHANGELOG / RELEASE_RECORD / RELEASING 中指向已删除历史文档的引用改为当前文档或移除死链

---

## 六、最终验证结果（2026-12-26）

- `tools\Verify-HelloZip.ps1 -Clean`：ALL PASS；Engine 148 / Core 48 / App 68 / CLI 22 / ShellExtension 9 = **295 次执行 / 0 失败（229 个用例）**；WPF 自检 `status=OK`（65 格式 / 36 编解码器）。
- `tools\Test-InstallerScripts.ps1`：PASS。
- `tools\fuzz_archives.py --mode t|l|x`：各 504 例，`anomalies=0`。
- `tools\Test-ReproducibleBuild.ps1`：12/12 `MATCH`。
- MSVC `/analyze`（Engine / ShellExtension）：0 告警 0 错误。
- `tools\Package-HelloZip.ps1 -Clean`：生成 Portable ZIP、框架依赖版/自包含版 MSI 与 Setup EXE、两个安装清单及校验和；`SHA256SUMS.txt` 7/7 复核一致；自包含 payload 460 文件 / 29 目录。
- `tools\Test-InstallFlow.ps1`：**310 项检查 PASS**（两变体 MSI/Burn 安装→重装→卸载 + 安装后 `--self-test`）。
- Portable ZIP：`portable.mode=True`，`hz 0.1.0`，自带 `--self-test` `status=OK`。
- 未完成/需维护者执行：`git commit` / `v0.1.0` 标签 / 最终提交后的产物重建；签名、Explorer 菜单视觉与安装版 GUI 人工走查（用户明确暂缓/人工项）。
- 详细产物大小与哈希见 [RELEASE_RECORD_0.1.0.md](../RELEASE_RECORD_0.1.0.md)。

---

## 七、发布后测试反馈修复（2026-12-27）

### 7.1 大文件哈希校验“不显示结果”（高优先级体验缺陷）

- **现象**：压缩完成后在完成弹窗点击“压缩包哈希”，对约 13.8 GB 的归档勾选 6 种算法时，窗口只有不确定进度条、结果列表长时间为空，看起来像卡死。
- **根因**：`FileHasher.ComputeFile` 对每个算法分别完整顺序读文件，6 算法合计在 512 MB 上需约 7.92 s（BLAKE3 约 120 MB/s、CRC 约 420–460 MB/s），13.8 GB 约需 3.6 分钟且没有任何百分比/字节进度。
- **修复**：`FileHasher` 新增单次读取同时计算多算法并去重保序的 `ComputeFile(path, kinds, progress, ct)` 与 `HashProgress` 进度回调（1 MB 池化缓冲、100 ms 节流、前后文件大小/时间戳一致性校验、取消）；CRC32/CRC64 改 slicing-by-8；`Blake3Hasher` 重写为零逐块/逐 chunk 堆分配流式实现；`HashWindow` 使用确定进度条并显示 `Hash.Progress`（zh-Hans/en：“正在计算哈希：xx%（已处理 / 总计）”），关闭窗口仍立即取消并丢弃迟到回调。512 MB 实测：CRC32 1.12→0.35 s、CRC64 1.22→0.36 s、BLAKE3 4.27→2.17 s、6 算法合计 7.92→3.47 s（约 2.3×）。
- **测试**：新增 Core `FileHasherMultiHashSinglePass`、`Blake3StreamingBoundaries`、`CrcSlicingMatchesBitwise`；Core 48→51。

### 7.2 Explorer 右键菜单闪烁（高优先级体验缺陷）

- **现象**：Windows 11 在压缩包上右键（“显示更多选项”）时，先闪出平铺菜单/多余一项，再变成层叠菜单；关闭层叠后仍会多出一项后快速消失。
- **根因**：旧实现静态注册 1 个 `ExplorerCommandHandler` 根动词 + 6 个平铺动词，靠 `IExplorerCommand::GetState` 动态隐藏；Windows 11 先按静态注册项渲染再异步应用动态状态，导致可见闪烁。
- **修复**：ShellExtension 重写为单一 CLSID `{6f2d8c10-3a41-4b9e-9c11-417209551008}` 实现 `IShellExtInit`+`IContextMenu`，注册到 `*\shellex\ContextMenuHandlers\HelloZip` 与 `Directory\shellex\ContextMenuHandlers\HelloZip`；`QueryContextMenu` 同步一次构造最终菜单（层叠/平铺、仅适用项、空子菜单省略），保留掩码、`CompressSingleArchive`、语言、图标开关与 `--` 引用语义。`installer\Registry.wxi` 改为新组件/新 CLSID，旧 7 个 CLSID/顶层动词在 MajorUpgrade 卸载旧产品时清除。
- **测试**：ShellExtension 测试重写为 8 项 `IContextMenu` 行为断言；`Test-InstallerScripts.ps1`、`Test-InstallFlow.ps1` 校验新注册与旧项清除；MSVC `/analyze` 修复 `C26813` 后 0 告警 0 错误。

### 7.3 复测结果

- `tools\Verify-HelloZip.ps1 -Clean`：ALL PASS；Engine 148 / Core 51 / App 68 / CLI 22 / ShellExtension 8 = **297 次执行 / 0 失败（231 个用例）**；WPF 自检 `status=OK`（65 格式 / 36 编解码器）。
- `tools\Test-InstallerScripts.ps1`：PASS。
- 本次修复以 `0.1.1` 补丁版本发布（原因：同版本 MSI 不会可靠覆盖已安装文件，且旧 `shell\0.1.0\` 扩展 DLL 已被 Explorer 锁定；`0.1.1` 使用新目录 `shell\0.1.1\` 与文件版本 `0.1.1.0`，MajorUpgrade 可正常替换并清理旧注册项）。
- `tools\Package-HelloZip.ps1 -Clean`：PASS，生成 0.1.1 Portable ZIP、框架依赖版/自包含版 MSI 与 Burn Setup、两个安装清单及校验和（`SHA256SUMS.txt` 7/7 一致）。
- `tools\Test-InstallFlow.ps1`：**460 项检查 PASS**（两变体 MSI/Burn 安装→重装→卸载 + 安装后 `--self-test` + 新 `ContextMenuHandlers` 注册与旧注册项清除）。
- 额外实测：Explorer 已加载旧版 `shell\0.1.0\HelloZip.ShellExtension.dll` 时直接安装 `0.1.1` MSI，退出码 0，新文件/新 `shell\0.1.1\` 生效、旧 CLSID/顶层动词清除、用户 `Options` 保留；桌面右键 `sample.zip` 在层叠/平铺两种设置下菜单均正确且无多余项/闪烁；512 MB 文件哈希窗口计算中显示确定进度条与“正在计算哈希：3%（16 MB / 512 MB）”，完成后 6 行哈希完整显示（截图见 `artifacts\verify\manual-fix-2026-12-27\`）。
- 详细记录与产物哈希见 [RELEASE_RECORD_0.1.1.md](../RELEASE_RECORD_0.1.1.md)。

### 7.4 送交反馈修复：移除压缩参数界面的“再次输入密码”（2026-12-27，0.1.2）

- **需求**：彻底移除压缩参数界面中的“再次输入密码/确认密码”字段及相关校验；密码默认掩码不可见，需要核对时由用户主动勾选“显示密码”，密码本加载密码不需要二次确认；以后不得重新加入。
- **改动**：`CreateArchiveWindow.xaml` 删除 `ConfirmPasswordRow`/`ConfirmPasswordInput`；`CreateArchiveWindow.xaml.cs` 删除密码同步、`Create.PasswordMismatch` 不一致校验与焦点跳转，不再随输入动态插入/移除该行；zh-Hans/en `HelloZip.resw` 移除 `Create.ConfirmPassword`、`Create.PasswordMismatch`；`tests\HelloZip.Tests` 的 `Theme and XAML accessibility contracts` 增加静态回归断言，禁止重新引入确认密码字段、代码或资源。
- **版本**：以 `0.1.2` 补丁发布（文件版本 `0.1.2.0`、扩展目录 `shell\0.1.2\`），确保已安装 0.1.0/0.1.1 的机器可原地升级生效。
- **验证**：`tools\Verify-HelloZip.ps1 -Clean` ALL PASS（297 通过 / 0 失败，68 个 App 测试含新回归断言）；`tools\Test-InstallerScripts.ps1` PASS；`tools\Package-HelloZip.ps1 -Clean` 生成 0.1.2 全部产物；`tools\Test-InstallFlow.ps1` 460 项检查 PASS；产物哈希与复测记录见 [RELEASE_RECORD_0.1.2.md](../RELEASE_RECORD_0.1.2.md)。

### 7.5 0.1.2 反馈修复：右键菜单图标黑框与“新建压缩包”无响应（2026-12-27，0.1.3）

- **图标黑框根因**：`CreateMenuIconBitmap` 用 `BITMAPV5HEADER` + `BI_BITFIELDS` 创建 32bpp DIB 后 `DrawIconEx` 未得到有效 alpha，经典菜单将透明像素按黑色绘制。改为 `BITMAPINFOHEADER` + `BI_RGB` 32bpp DIB；实测图标像素 alpha 正确（36×36 中 1075 个非零 alpha，四角透明），桌面菜单根项/子项均无黑框。
- **新建压缩包无响应根因**：`InvokeCommand` 将 `lpVerb == nullptr` 判为非法参数，但偏移 0 的菜单命令正是以 `MAKEINTRESOURCEA(0)`（空指针）传递；层叠菜单下“新建压缩包”是单文件/文件夹的首个且唯一项，因此被静默拒绝，而第二项“哈希校验”正常。现允许空 `lpVerb` 并按偏移 0 映射，仅拒绝空 `lpCMINVOKECOMMANDINFO`；ShellExtension 测试新增偏移 0 断言（`InvokeValidation`）。
- **版本**：以 `0.1.3` 发布（文件版本 `0.1.3.0`，扩展目录 `shell\0.1.3\`），保证 0.1.0–0.1.2 原地升级生效。
- **验证**：桌面实测右键 `plain.txt` → HelloZip 子菜单图标透明无黑框 → 点击“新建压缩包”成功启动并弹出“新建压缩文件”对话框；完整门禁/安装复测与产物哈希见 [RELEASE_RECORD_0.1.3.md](../RELEASE_RECORD_0.1.3.md)。
