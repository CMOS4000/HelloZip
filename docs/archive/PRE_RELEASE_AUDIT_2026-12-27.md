# HelloZip 0.1.3 上架前独立审阅报告与整改计划

> **历史基线说明（2026-12-27 后续补记）**：本文保留第一次审阅时的问题证据、整改计划与当时结论，其中的“当前/现状”均指整改前，不再代表最终状态。按本文完成的修复与第二轮复审见 [POST_FIX_REVIEW_2026-12-27.md](POST_FIX_REVIEW_2026-12-27.md)；后续第三轮全量复审、最终 317/251 验证与最新验证包见 [ROUND3_FINAL_REVIEW_2026-12-27.md](ROUND3_FINAL_REVIEW_2026-12-27.md)。本文唯一因此产生的失效文件链接已改成文字说明：原 `installer/Payload.wxi` 已删除，现在由构建生成到 `artifacts\obj\installer\Payload.wxi`。

- 审阅日期：2026-12-27
- 审阅对象：`main` 分支 `fae574f` 之上的当前未提交工作树（`Directory.Build.props` 版本 `0.1.3`；以下行号均指此次实际读取的工作树，而不是 Git HEAD）
- 审阅性质：只读代码审阅 + 干净构建/既有测试复跑 + 针对边界条件的黑盒/定向 PoC；**本报告不修改产品源码**
- 总结论：**NO-GO——当前不建议直接把现有 `artifacts\package` 或当前工作树作为 `v0.1.3` 正式上架。** 基础质量不差（构建、现有测试、哈希向量、模糊测试、包内哈希均通过），但仍有已复现的解压安全边界问题、一个影响 U 盘的明确功能故障，以及未收口的发布/签名/许可链路。

---

## 1. 执行摘要

### 1.1 基础面（通过的部分）

| 检查 | 本轮实际结果 |
|---|---|
| Clean Release 构建 + 五套既有测试 | **ALL PASS，0 warnings / 0 errors**；Engine 148、Core 51、App 68、CLI 22、ShellExtension 8，合计 **297 passed / 0 failed** |
| WPF 进程内自检（隔离数据目录） | `status=OK`；65 格式 / 36 编解码器；`window_visible/dialogs_ok/workflow_ok/virtual_drag_ok/ui_fixes_ok/cancel_workflow_ok/startup_command_ok/language_switch_ok/screenshot_ok` 均为 True |
| 独立哈希参考值 | 6 种算法 × 26 个大小（0 B 至 2.5 MB，含 63/64/65、1023/1024/1025、2048/2049、1 MiB±1 边界）共 **156 项，对比 `hashlib`、官方 `blake3` 包、`xxhash` 包和逐位 CRC64，全部一致** |
| 模糊测试 | `--mode t` / `l` / `x` 各 **504 例，均 `anomalies=0`**（默认种子，x 模式受大小/文件数/超时看门狗约束） |
| 原生静态分析 | 清掉代理环境变量重复项后，Engine 与 ShellExtension 的 MSVC `/analyze` 均 **0 warning / 0 error** |
| 现有发布包内部一致性 | `SHA256SUMS.txt` **7/7** 匹配；五个 `.sha256` **5/5** 匹配；便携包中 6 个关键二进制与本次 Clean 重建逐字节一致 |
| MSI 结构（WiX decompile 只读核对） | 框架依赖 MSI **65 `File`**（含 2 个 SFX stub、Shell 扩展、Engine，无 coreclr）；自包含 MSI **460 `File`**（含 2 个 SFX stub、coreclr）；均 `Version=0.1.3` |
| 现有包签名状态 | 两个 MSI、两个 Burn Setup 均 `NotSigned`，`SIGNING.txt` 如实写 `UNSIGNED` |

### 1.2 上架前必须收口的事项

| 编号 | 等级 | 状态 | 一句话结论 |
|---|---|---|---|
| REL-01 | **P0 Blocker** | 已复现 | 75 个已跟踪文件发生变化、另有 9 个未跟踪交付文件未入库；旧包 `ProductVersion=0.1.3+fae574f` 指向旧提交，README 仍让维护者打 `v0.1.0` |
| REL-02 | **P0 合规风险** | 静态 + 外部佐证；待法务结论 | SHA-256 强固定 7z.dll 与 LGPL 用户替换权存在冲突；随包许可披露也不完整 |
| SEC-01 | **P0 High** | 源码证明 + 小规模 PoC 验证前提 | 重复「硬链接别名 → 覆盖同名普通文件」可让累计磁盘预算一直返还已占用空间，绕过上限耗尽目标卷 |
| SEC-02 | **P0 High** | 已动态复现 | 符号链接目标只做词法检查；目标目录中既有指向根外的链接 `b` 时，归档只含 `a → b` 即可产出读到根外文件的 `a` |
| FUNC-01 | **P0 High** | 静态 + 外部实证；本机无 exFAT 卷 | `FileTreeCopier` 在 FAT32/exFAT 上调用 `FileAttributeTagInfo` 必然失败，**U 盘/移动盘上的文件夹复制完全不可用** |
| REL-03 | **P1 High（启用签名即 P0）** | 已证实 | 签名模式漏签自包含 payload 中的全部应用二进制；Burn 内嵌的是签名前的 MSI，和最终独立签名 MSI 不同哈希；`SIGNING.txt` 表述过度乐观 |

> 其他中等/低优先级问题见第 3–6 节；每项都有精确位置、触发条件、整改方向与验收断言。

### 1.3 证据边界与未完成项（诚实披露）

- 本轮尝试过 CUA 启动隔离便携 GUI，但系统授权请求超时（`APP_ACCESS_TIMED_OUT`）；遵守工具规则未再次尝试、也未用脚本冒充真实键鼠操作。因此**没有真实鼠标键盘、拖放、DPI 缩放、Narrator、Explorer 右键菜单的人工交互结论**。GUI 结论来源是自带 `--self-test`（含隔离 profile 和截图）、现有 68 项 WPF 进程内测试、源码调用链和静态 XAML 检查。真实桌面走查仍需在发布验收中补做。
- 本机只有 NTFS 卷且当前进程非提权；FAT32/exFAT 结论来自 API 行为、第三方公开复现和本机代码路径，**未在本机真实 exFAT 介质上执行**。上架前必须以 exFAT VHD/真实 U 盘补测。
- 本机已有 HelloZip 0.1.3 安装记录（`%LOCALAPPDATA%\Programs\HelloZip` 存在）。为避免改动用户现有安装，本轮未重跑 MSI/Burn 安装、重装、卸载与原地升级；仅只读校验了包哈希、MSI 文件表和签名元数据。安装矩阵必须在干净 VM/一次性用户配置中验收。
- 未取得证书/签名私钥，未实际运行签名构建；REL-03 为脚本控制流已证实。也未在无 .NET 运行时的干净机器实跑自包含安装版。
- 未对 7z.dll 内部实现做二进制级漏洞审计；哈希、核心解析安全仍部分依赖上游。已确认的两项原生问题均在本项目自己的边界封装中。

---

## 2. P0：上架前必须完成

### REL-01｜发布工作树未定版，产物版本串指向旧提交，发布指令互相冲突

- **等级/状态**：Blocker；Git 状态、产物版本资源、README 均直接核实。
- **位置**：`git status`；[Directory.Build.props:8–12](../../Directory.Build.props#L8-L12)；[README.md:19](../../README.md#L19)、[README.en.md:19](../../README.en.md#L19)；`artifacts/package/*`。
- **事实**：
  - `main` 与 `origin/main` 在 `fae574f`，工作树有大量未提交改动（`git diff --stat` 为 75 个已跟踪文件变化，另 9 个未跟踪文件包含 `docs/` 新记录、`CoreText.cs`、两个 SFX stub），其中部分是发布所必需的源码和资产。当前 CI 在提交前无法编译这些改动；现有包也不能由一个可复现的干净提交重建。
  - 旧包内 `HelloZip.dll` 的 `ProductVersion` 是 `0.1.3+fae574f056fd3a3cb84f6b7280cfc7832f474f26`，即携带旧提交标识。虽然便携包 6 个关键二进制与本次 Clean 重建逐字节一致（二进制确定性良好），但版本元数据不会随当前工作树内容自动正确。
  - README 同时写当前版本 `0.1.3`，又写“可生成 `0.1.0` 的 Portable ZIP / MSI / Setup”并要求打 `v0.1.0` 标签；`git ls-remote --tags origin` 仅有 `v0.0.1`。按该说明发布会出现错误标签/说明，或 `-Version 0.1.0` 被脚本拒绝。
- **影响**：产物不可溯源、安装版“关于/诊断”展示错误提交、自动更新/问题定位混淆；若直接上传当前包，后续无法证明它来自哪个发布提交。
- **整改**：
  1. 收口全部改动后先 commit，再在**干净工作树**按该 commit 打 `v0.1.3`（或决定新版本号后统一改 `Directory.Build.props`、README、CHANGELOG、安装器）。
  2. 在提交之后执行 Clean Verify、全量打包，检查产物 `ProductVersion` 不再含旧 hash、`SIGNING.txt`/`SHA256SUMS.txt` 重新生成；不要把旧包改名复用。
  3. 修正 README 两处“0.1.0/v0.1.0”说明；发布记录中不要再声称“当前产物已是最终包”。
- **验收**：`git status --porcelain` 为空；`git rev-parse HEAD` 与产物 `ProductVersion` 后缀/`git describe --tags` 一致；按 README 逐条可执行；新包哈希与发布清单一致。

### REL-02｜7-Zip/ZS 再分发的 LGPL 与哈希强固定需法务定性，许可披露不完整

- **等级/状态**：High 合规风险（不是对违法性的最终法律意见）；源码、许可文本和随包文件清单均已核对。
- **位置**：[engine_loader.cpp:198–235](../../src/HelloZip.Engine/src/engine_loader.cpp#L198-L235)、[README.md:260](../../README.md#L260)、[THIRD_PARTY_NOTICES.md:45](../../THIRD_PARTY_NOTICES.md#L45)、[:53](../../THIRD_PARTY_NOTICES.md#L53)、[PROVENANCE.md](../../PROVENANCE.md)、[native/x64/License.txt:24–38](../../native/x64/License.txt#L24-L38)、`tools/Package-HelloZip.ps1` 的 `disclosureDocs`。
- **事实**：项目动态链接/加载 7z.dll，7-Zip 主体为 LGPL 2.1-or-later；加载器拒绝任何 SHA-256 不匹配的 7z.dll，README 要求修改 DLL 时同步改哈希再重编 Engine。LGPL 2.1 §6 通常要求允许用户以可工作的修改版库替换，这种“只有重编译本项目才能改库”的设计很可能与之冲突。随包 `licenses/` 仅有约 6 KB 的 7-Zip `License.txt` 合并通知；通知自己承认没有列出 zstd/Brotli/LZ4 等分组件各自的独立许可，也未随包提供 LGPL 全文/对应源码或重链接材料。
- **影响**：开源/商店法务审核不通过、被要求撤包或补证；这是上架风险而非运行时漏洞。
- **整改建议**：
  1. 法务确认 LGPL 是否适用于当前链接/分发方式；在加载器设计中提供既保完整性又不阻断合法替换的路径（如开发者/用户显式信任的替换机制、签名策略与 LGPL 例外分离），或取得上游/权利人的明确许可/例外。
  2. 随包补齐 LGPL-2.1 全文及每个实际分发的第三方组件许可、版权声明和源码来源；评估已修改部分（若有）的披露与重链接义务。
  3. 未经法务书面确认前，不要在 README/发布页声称“许可已完全核实”。
- **验收**：法务书面结论；仓库与两个安装形态的 `licenses/`/`THIRD_PARTY_NOTICES` 覆盖全部分发组件；用户替换场景有可操作说明或正式豁免。

### SEC-01｜硬链接别名可重复返还磁盘预算，耗尽目标卷空间

- **等级/状态**：High（资源耗尽型安全缺陷）；源码证明 + 定向 TAR PoC 验证关键前提。
- **位置**：[engine_extract.cpp:677–700](../../src/HelloZip.Engine/src/engine_extract.cpp#L677-L700)（实时可用空间检查）、[:933–946](../../src/HelloZip.Engine/src/engine_extract.cpp#L933-L946)（按 `existingSizeBytes` 返还 credit）、[:1550–1607](../../src/HelloZip.Engine/src/engine_extract.cpp#L1550-L1607)（硬链接不记账）；[engine_compress.cpp](../../src/HelloZip.Engine/src/engine_compress.cpp) 仅提供累计预算的初始值。
- **触发**：解压到空间有限卷，TAR 条目顺序为 `A.bin (普通文件，例如 256 KB) → H1.bin (硬链接到 A.bin) → A.bin (再次普通文件) → H2.bin (硬链接到 A.bin) → …`。条目远少于 500,000 上限，单文件也远小于常见单文件限制。
- **为什么绕过**：每次再次写 `A.bin` 时，逻辑上都以新临时文件替换了旧 `A.bin`，所以代码把旧文件 `existingSizeBytes` 加回 `projectedAvailableBytes_`。但旧 inode 仍被 `H1/H2/...` 引用，**旧磁盘块并没有释放**。硬链接条目自身又直接跳过文件字节预算。`lastLiveAvailableBytes_` 只缓存实际卷余量并和当前单文件大小比较，不累计这一差额，因此可不断逼近余量归零。
- **本轮 PoC**：5 轮 × 262,156 字节的归档成功解出，目录中实际保留 **5 个不同 inode**、总计 1,572,936 字节唯一块；按预算逻辑只有第一轮 `A.bin` 的 262,156 字节被累计计入（后续每轮 credit 抵消新写入，硬链接不计）。这证明每轮都会留下旧块而预算不减少；重复即可把卷填到不足一个小文件。未在实际卷上故意填满，以免破坏本机。
- **影响**：恶意归档可绕过 README 宣称的“起始可用空间磁盘预算”，耗尽用户卷；另外还会放大中小文件解压的磁盘写放大/I/O DoS，影响同机其他程序。
- **整改方向**：
  - 最保守做法：**覆盖目标若是重解析点，或旧对象 `NumberOfLinks > 1`（含硬链接），credit 一律为 0**；无法通过安全句柄确认旧对象独占时也不返还。
  - 以句柄查询标准信息（`FileStandardInfo` 的 `NumberOfLinks`）而非路径；在旧句柄被替换前判断。为硬链接创建/删除维护本进程内的引用计数只作优化，不能作为唯一依据（目录中已有外部硬链接也要计入）。
  - 补充“受控初始可用空间/可注入预算”的单元与原生测试，断言上述序列在安全阈值处失败、无残留临时文件、最终实际占用不超初始预算。
- **验收**：在受配额限制的 NTFS VHD 或可注入预算的测试夹具中跑多轮序列，必须在到达阈值时失败，且回滚/清理后卷余量符合预期；普通单次覆盖的既有行为不回归。

### SEC-02｜符号链接目标仅做词法包含检查，既有重解析点链可逃出提取根

- **等级/状态**：High；已动态复现（安全、无外联）。
- **位置**：[engine_extract.cpp:182–249](../../src/HelloZip.Engine/src/engine_extract.cpp#L182-L249)（`ResolveSafeSymlinkTarget` 纯字符串解析）、[:1389–1436](../../src/HelloZip.Engine/src/engine_extract.cpp#L1389-L1436)（直接写相对 reparse data）。
- **触发**：目标目录非空，已有 `out\b.txt` 是指向根外文件 `outside-secret.txt` 的符号链接。归档 TAR 仅含一个符号链接 `a.txt → b.txt`（相对目标，不越界、不以斜杠/冒号开头，完全通过当前检查）。`hz x link.tar -o out --overwrite`：退出码 0，生成 `out\a.txt` 的真实符号链接，`LinkTarget=b.txt`；随后读取 `out\a.txt` 得到 `OUTSIDE-SENTINEL`。参见本轮 PoC 归档与日志 `artifacts/audit-20261227/link_escape_poc.py`、`link-escape.log`（清理后会保留精简证据）。
- **原因**：`ResolveSafeSymlinkTarget` 只按字符串把 `a` 所在目录与 `b.txt` 合并、拼接 `..`；没有像普通写入路径那样用受保护句柄检查目标链上的既有重解析点，也没有要求目标对象属于本次提取。它只检查最终重解析点本身是否“词法在根内”，Windows 实际解析 `a→b` 时会继续沿 `b` 走到根外。
- **影响**：破坏“符号链接目标严格限制在解压根内”的安全承诺。恶意归档在用户选择非空目录（Downloads、已有工作目录、二次解压目录）时可产出通向根外文件的链接；随后打开/保存该链接的应用可能访问或改写根外对象。空目录/新建目录默认不触发（攻击者需要预先存在根外链接）。
- **整改方向**：
  - 目标必须按**实际对象**校验：解析链接目标时，逐段打开并确认没有 reparse point，最终普通文件/目录属于提取根且符合允许策略；不要在可被替换的路径上仅调用 `GetFinalPathName`。
  - 更稳妥的最小安全模型：符号链接只允许指向**本次提取已提交、已记录对象身份（卷序列号+FileId）**的文件/目录，或本次提取创建的目录；拒绝既有任意目标。若产品坚持允许指向目标目录中原有普通文件，必须明确这一信任边界并做完整句柄校验，同时在 README 中写清“同目录既有符号链接/junction 不在安全承诺内”是不接受的——应修到承诺成立。
  - 加入本轮 PoC 为回归测试：预置根外链接，归档 `a→b`，必须拒绝且不创建 `a`；覆盖目录 junction、链式 symlink、相对/绝对、Unicode、`--overwrite` 与改名策略。
- **验收**：上述 PoC 变为拒绝（非 0 退出、无 `a` 产物、根外文件不可经新产物读取）；无既有链接的合法 TAR 链接/硬链接测试继续通过。

### FUNC-01｜FAT32/exFAT 上复制文件夹必然失败

- **等级/状态**：High 功能故障；源码路径与第三方复现明确，本机无 exFAT，需实盘确认。
- **位置**：[FileTreeCopier.cs:395–396](../../src/HelloZip.Core/Utilities/FileTreeCopier.cs#L395-L396)、[:599–617](../../src/HelloZip.Core/Utilities/FileTreeCopier.cs#L599-L617)（根目录 `AdoptDirectory`）、[:269–286](../../src/HelloZip.Core/Utilities/FileTreeCopier.cs#L269-L286)（源文件）、[:547–565](../../src/HelloZip.Core/Utilities/FileTreeCopier.cs#L547-L565)（目标文件）；GUI 调用入口 [FileOperationService.cs:284](../../src/HelloZip/Services/FileOperationService.cs#L284) 的 `FileTreeCopier.CopyDirectory`。
- **事实**：该复制器所有目录/文件打开校验都调用 `GetFileInformationByHandleEx(FileAttributeTagInfo)`。在 exFAT/FAT32 上此信息类返回 `ERROR_INVALID_PARAMETER`（87）；项目只在 ADS 枚举处容忍此错误（[FileTreeCopier.cs:933–943](../../src/HelloZip.Core/Utilities/FileTreeCopier.cs#L933-L943)），而 `GetTagInfo` 调用方在失败时直接抛 IOException。Boost.Filesystem 的 [issue #236](https://github.com/boostorg/filesystem/issues/236) 与修复提交记录了完全相同的 exFAT 行为（作者实测 `GetFileInformationByHandle` 可用），可用于确认 API 语义。
- **影响**：这是“复制/粘贴、拖入文件夹到 U 盘、从 U 盘复制文件夹”等常见路径的完全阻断；单文件走 `File.Copy` 不受影响，因此表现为“文件能复制，文件夹一复制就报无法读取属性”。界面把错误显示为普通失败，用户难以理解仅某些卷发生。
- **整改方向**：`GetTagInfo` 失败且错误为 87/50/1 时回退 `GetFileInformationByHandle` 的 `dwFileAttributes`（reparse tag 视为 0）；或先取属性，只有属性含 `FILE_ATTRIBUTE_REPARSE_POINT` 才需 tag info。跨卷 ADS 已尽力而为，属性校验仍需拒绝真实的 junction/symlink。保留“不跟随重解析点”的全部安全边界。
- **验收**：在 exFAT（及 FAT32）VHD/真实 U 盘分别测 NTFS→exFAT、exFAT→NTFS、exFAT→exFAT 的 `CopyDirectory` 与 GUI 粘贴/拖放；空目录、嵌套、长文件名、Unicode、只读文件、时间戳保留、取消/回滚、真实 junction 注入拒绝、目标被抢占均通过。现有 NTFS 安全测试不能回归。

---

## 3. P1：安全、可靠性与发布链路（建议上架前一并修复）

### REL-03｜签名流程漏签自包含 payload，Burn 包内 MSI 与独立 MSI 不一致（仅在启用 `-CertificateThumbprint` 时）

- **位置**：[Package-HelloZip.ps1:715–725](../../tools/Package-HelloZip.ps1#L715-L725) 只签便携/框架依赖 staging；[:777–814](../../tools/Package-HelloZip.ps1#L777-L814) 重新 self-contained publish 并复制 ShellExtension，之后没有对其中应用/shell 文件签名；[:865–874](../../tools/Package-HelloZip.ps1#L865-L874) 才签两个 MSI 与 Setup；[Build-HelloZipInstallers.ps1:311–339](../../tools/Build-HelloZipInstallers.ps1#L311-L339) 先用未签名 MSI 构建 Burn，再由 Package 外部签名独立 MSI。
- **影响**：使用证书构建时，自包含安装包内 `HelloZip.exe/.dll/Core/Worker/hz/Engine/ShellExtension` 仍未签名；`SIGNING.txt:907` 的 “Signed files: staged …” 会让人误以为两个安装形态的应用文件都已签；Setup 内嵌 MSI 是签名前版本，解包/比对独立 `.msi` 会不一致（当前 `Build` 脚本的 embedded-self-check 只验证签名前临时 MSI，无法发现）。未启用签名时不受影响，但这是发布者很可能使用的官方发布路径。
- **整改**：自包含 staging 完成、manifest 前，对同一批应用二进制和 shell DLL 执行签名并逐项 `Get-AuthenticodeSignature`；先完成 MSI 签名，再以签名后的 MSI 构建 Burn，或明确不承诺字节一致并修改内嵌验证/发布说明；`SIGNING.txt` 展开逐变体、逐文件清单和未签文件（包括第三方 7z DLL/未签辅助程序）披露。
- **验收**：用测试证书完整执行签名打包；解出两个 Setup 的 MSI 与独立 MSI 比较（若选择同字节承诺）；安装两个变体后对全部自有 PE 验证 `Valid`；篡改/无证书状态按预期失败且不生成“SIGNED”说明。若最终仍不签名，发布页必须明确 `UNSIGNED` 与哈希校验流程，不可宣称已签名。

### SEC-03｜硬链接可绑定无关既有文件；后续覆盖别名会清掉原文件只读属性

- **等级/状态**：Medium；已动态复现。
- **位置**：[engine_extract.cpp:1484–1549](../../src/HelloZip.Engine/src/engine_extract.cpp#L1484-L1549)、[:1550–1607](../../src/HelloZip.Engine/src/engine_extract.cpp#L1550-L1607)、目标覆盖时清只读的逻辑 [:1066–1084](../../src/HelloZip.Engine/src/engine_extract.cpp#L1066-L1084) 与 `SetReadOnlyAttributeRelative`。
- **触发/PoC**：非空输出目录预置只读 `sentinel.txt`（内容 `ORIGINAL-SENTINEL`，只读）。TAR 先有硬链接条目 `alias.txt → sentinel.txt`，再有同名普通文件 `alias.txt`（新内容），用 `--overwrite` 解压：退出码 0；`alias.txt` 确实替换为新内容，`sentinel.txt` 内容未变，但只读属性被清除（实测只读 True→False，模式 0444→0666）。因为第一步硬链接让旧 `sentinel.txt` inode 被别名引用，普通覆盖别名时清只读是针对共享 inode 生效，随后才改别名。见 `hardlink_existing_poc.py` / `hardlink-existing.log`。
- **影响**：归档能改变目标目录中与本归档无关的既有文件的保护属性；文件内容未被覆盖，但只读/完整性保护被悄悄降级。若同目录原文件是只读配置/证据，这是未授权修改。
- **整改**：把硬链接目标限制为**本次已提取并记录身份的普通文件**（README 现有“已存在的普通文件”需同步收紧）；或至少禁止对共享 inode 直接清只读（先验证 `NumberOfLinks==1`，只对独占对象做覆盖）。补充只读哨兵回归，断言解压后内容、只读位、inode 关系均保持。
- **验收**：该 PoC 被拒绝或原文件只读位始终不变；本次提取文件之间合法硬链接（含后续普通覆盖其别名）仍按正确策略工作。

### SEC-04｜`hz t` / `Test()` 对链接目标不做安全检查，出现“测试通过、提取失败”

- **等级/状态**：Medium；已动态复现。
- **位置**：[engine_extract.cpp:593–645](../../src/HelloZip.Engine/src/engine_extract.cpp#L593-L645)、[:724–736](../../src/HelloZip.Engine/src/engine_extract.cpp#L724-L736)、[engine_path_rules.cpp:188–243](../../src/HelloZip.Engine/src/engine_path_rules.cpp#L188-L243)。
- **事实**：本轮 TAR 样例 `l.txt → ../d/t.txt`（从根逃出）与 `a/link.txt`（硬链接指向后文不存在目标）均 `hz t` 返回 0，而 `hz x` 返回 1 并明确拒绝；现有测试只断言 Extract 抛错。Test 模式在调用 `GetStream`/链接属性解析前返回，路径树预检只检查条目名/文件目录冲突，不检查 `kPidSymLink`/`kPidHardLink` 目标。
- **影响**：CLI/用户把“测试通过”当安全/可提取保证，实际随后失败；批处理/验收脚本会漏掉恶意或不完整 TAR。硬链接“目标必须已存在”依赖目标目录，无法完全静态判定，但绝对路径/上跳/非法目标的词法拒绝完全可提前做。
- **整改**：Test 只读预检也读取链接属性；先复用纯路径安全校验（绝对、盘符/ADS、越界、非法段、自引用、同时声明两类链接）并在发现即失败；硬链接的存在性/归属校验可在 Extract 保持，并在 README/CLI 帮助明确 `t` 的边界，避免暗示其保证可提取成功。为每个现有恶意目标例加 `Test()` 失败断言，为硬链接缺失目标加文档化/期望断言。
- **验收**：上述两个样例 `hz t` 至少对词法危险链接退出非 0；合法安全 TAR 链接/硬链接仍测试通过；CLI 帮助和测试覆盖一致。

### SEC-05｜创建归档时“扫描跳过 reparse，读取流时按路径重新跟随”的 TOCTOU

- **位置**：[engine_compress.cpp:124–145](../../src/HelloZip.Engine/src/engine_compress.cpp#L124-L145)、[:451–459](../../src/HelloZip.Engine/src/engine_compress.cpp#L451-L459)、[engine_streams.cpp:165–173](../../src/HelloZip.Engine/src/engine_streams.cpp#L165-L173)。
- **事实**：扫描阶段用目录项属性跳过当时识别的 junction/symlink，但后续由 7-Zip 取流时仅存名称，`OpenInFileStream` 用普通路径 `CreateFileW`；在两者窗口内把已列出的普通子文件替换成指向根外目录/文件的链接或 junction，取流会跟随它，将外部可读内容写入归档。属本地共享目录/并发改写者才能触发的 TOCTOU，不是远程归档解析漏洞。
- **影响**：压缩用户受信任目录到共享位置时，可被同目录恶意进程把未授权文件内容带入归档（信息泄露），同时归档元数据与实际内容不一致。
- **整改方向**：扫描时打开并持有输入句柄/身份（拒绝 reparse），取流以该句柄或其复制/相对句柄读取，按文件 ID+属性复核；不要按名称二次解析。对超大树采用安全句柄预算/分批，但不得退化为不校验的路径读取。加“先锁定后替换其中一个源文件”的并发回归与取消/清理测试。
- **验收**：受控并发测试中取流前替换为指向哨兵的外部链接，压缩必须失败且归档不含哨兵；正常目录/文件、链接跳过、取消、磁盘瞬间变更按既有语义。

### FUNC-02｜FAT32/exFAT 上 Zone.Identifier 读取报“失败”，无标记的包也会每文件弹警告

- **位置**：[ZoneIdHelper.cs:82–107](../../src/HelloZip.Core/Utilities/ZoneIdHelper.cs#L82-L107)、`ZoneIdPropagator` 构造器与 `Propagate`（[同文件:280–345](../../src/HelloZip.Core/Utilities/ZoneIdHelper.cs#L280-L345)）。
- **事实**：`ReadZoneStream` 只把 Win32 错误 2/3/50 当“没有流”；FAT/exFAT 不支持 ADS，打开 `:Zone.Identifier` 可能返回 `ERROR_INVALID_NAME`（123）。异常使 Propagator 记 `_zoneReadFailed`，`IsActive=true`，之后每个提交文件都按失败计数；mode 2 下扩展名过滤在失败计数之后，`.txt` 等不匹配类型也被计入。GUI 会因 `zoneFailures>0` 对“根本没有 zone 标记”的归档弹出“有 N 个已解压文件未能写入来源区域标记”。
- **等级/状态**：Medium；静态链路明确，FAT 错误码需实盘确认。
- **整改**：把 123（以及必要时的 1）纳入“卷不支持 ADS/不存在”返回 null；先做 mode 2 扩展名过滤再计失败；保持“真实读取错误必须报告”的区分。验收：exFAT 上无标记包 `IsActive=false`、`Propagate` 返回 0、GUI/CLI 无警告；带真实 zone 标记的包在 NTFS 正常传播、在 exFAT 给出一次清晰可理解的降级提示而非逐文件误报。

### WORKER-01｜只有批量提交回调、没有 Progress 时，正常长提取会在 10 分钟被误杀为无响应

- **位置**：[WorkerArchiveSession.cs:95–115](../../src/HelloZip.Core/Worker/WorkerArchiveSession.cs#L95-L115)、[WorkerServer.cs:420–453](../../src/HelloZip.Worker/WorkerServer.cs#L420-L453)、[WorkerConnection.cs:335–369](../../src/HelloZip.Core/Worker/WorkerConnection.cs#L335-L369)、[MainWindow.EdgeFeatures.cs:629–643](../../src/HelloZip/MainWindow.EdgeFeatures.cs#L629-L643)。
- **事实**：调用只给 `FileCommitted`、设 `FileCommittedSynchronous=false` 且不给 `Progress` 时，Worker 只设 `batchFileCommitted`，所有路径攒到提取结束的 `finally` 才发送；Host 按 `callbacks?.Progress is not null` 选择超时策略，没有 Progress 时不因无帧而刷新活动时间，10 分钟到达即 `FaultUnresponsiveWorker()` 杀 Worker。1 GiB 大文件从网盘/慢盘解压，或大量文件全量解压到禁用 Zone 传播的环境，可能正常耗时超过 10 分钟；拖出单文件路径正是该调用形态。
- **独立定向复现**：审阅协作者用现有 Release 产物、临时外部 harness 通过反射将超时降为 100 ms，2 GiB stored ZIP 只带批量回调：约 1023 ms 失败 `0x800705B4` 并杀 Worker；重开 Worker 后加 Progress 的对照约 1659 ms 成功。既有 Worker 测试总附带 `Progress`，未覆盖此分支。
- **影响**：正常慢操作被误判为卡死，留下部分解压文件并显示模糊错误；重试可能继续进入下一段 10 分钟后被杀，像“无法解压大文件”。
- **整改**：批量模式在提取期间周期性发送心跳/已提交数量（不要求用户提供 Progress），或让超时监控显式识别 `batchFileCommitted` 并按实际活动（文件创建/已提交批次）刷新；不要靠“无进度就是死”推断。新增无 Progress 的批量长提取回归（降低/注入超时），断言不杀 Worker、全部文件提交并成功返回。

### WORKER-02｜Worker 放弃的回调仍占 Host pending 计数，后续请求超时保护失效

- **位置**：[WorkerConnection.cs:411–428](../../src/HelloZip.Core/Worker/WorkerConnection.cs#L411-L428)（回调 Task 结束才递减 `_pendingHostCallbacks`）、[:358–369](../../src/HelloZip.Core/Worker/WorkerConnection.cs#L358-L369)（pending>0 时跳过超时）；[WorkerServer.cs:604–633](../../src/HelloZip.Worker/WorkerServer.cs#L604-L633)（10 分钟超时后直接取消等待并退出）。
- **事实/定向证据**：Worker 等待 Host 回调超过 10 分钟（或测试缩短为数百毫秒）即放弃并返回错误，但 Host 端执行回调的 Task 可能仍卡在 UI/外部处理。定向 harness 阻塞回调使 Worker 635 ms 超时失败后，反射读到 `_pendingHostCallbacks=1`，释放回调才归零。期间 Host 对所有新请求都认为“有用户回调所以无响应正常”，不再触发 10 分钟监控；处置不当还可能在回调 Task 仍运行时释放同步对象。
- **影响**：一旦回调失联/用户离开未关闭的提示框，Worker 后续真正卡死也不会被恢复，只能重启 GUI；退出清理可能与迟到回调竞争。单用户、需先有超时回调才触发，因此列 Medium。
- **整改**：pending 的语义应只代表“Worker 仍在等待的 Host 回调”，Worker 超时/连接关闭时应取消或结清该 pending，而不是等用户处理 Task 结束；集中管理回调 CTS/处理任务，确保 dispose 前回收或安全 abandon；对迟到响应幂等丢弃。补“回调超时后下一条静默请求仍能按超时被杀死/恢复”的回归。

### REL-04｜被跟踪的 `installer/Payload.wxi` 是过期生成物，与真实 payload 不一致

- **位置**：原被跟踪的 `installer/Payload.wxi`（整改时仅 63 个 `<File>`、engine 只有 7z、official、Engine；整改后该文件已删除，现在由构建生成到 `artifacts\obj\installer\Payload.wxi`）；[Build-HelloZipInstallers.ps1:84](../../tools/Build-HelloZipInstallers.ps1#L84)、[:151–250](../../tools/Build-HelloZipInstallers.ps1#L151-L250) 每次构建直接覆盖仓库内该文件；[Test-InstallerScripts.ps1:47–53](../../tools/Test-InstallerScripts.ps1#L47-L53) 未校验该 include。
- **事实**：两个随包 manifest 是 65/460 条；两个 MSI 的 File 表也是 65/460；当前仓库中的 include 是 63 条，缺 `7z.sfx`/`7zCon.sfx` 和自包含 `coreclr.dll` 等运行时。正常 `Package-HelloZip.ps1` 会先重新生成它，所以现有 MSI 正确；但直接从当前 WiX 源码构建或用过期缓存会产出缺 SFX/运行时的包，且任何打包都会把已跟踪文件改脏。
- **整改**：将生成文件输出到 `artifacts/obj`/构建临时目录并从 Git 移除跟踪；若坚持跟踪，构建后断言其与 staging 清单逐文件一致，不允许静默覆盖。CI 增加至少 MSI 构建与 `File` 表覆盖 SFX/coreclr 的断言。
- **验收**：干净树构建不产生 tracked 变更；直接 `wix build` 路径与一键打包都能生成含 SFX 的包；`Test-InstallerScripts` 能发现故意删除/篡改 include 的错误。

### REL-05｜默认验证套件会改真实用户 `HKCU\Software\HelloZip\Options`

- **位置**：[tests/HelloZip.ShellExtension.Tests/Program.cs:564–570](../../tests/HelloZip.ShellExtension.Tests/Program.cs#L564-L570)、[:706–770](../../tests/HelloZip.ShellExtension.Tests/Program.cs#L706-L770)（`Registry.CurrentUser.CreateSubKey(OptionsKey, true)` at :720/:728/:748）、[Verify-HelloZip.ps1:548–553](../../tools/Verify-HelloZip.ps1#L548-L553) 默认运行。
- **事实/影响**：ShellExtension 测试为配置菜单/语言，直接改写真实当前用户安装版的选项键，退出时才恢复。若本机已安装并配置 HelloZip，运行 Verify 期间右键菜单/语言可被测试值覆盖；Verify 超时会 `Kill` 测试进程且不执行恢复，进程崩溃/断电也留下测试值，甚至删除原值；与用户同时修改设置会互相覆盖。本轮为不扰动现有安装没有重新运行该套件，但路径静态确定。
- **整改**：抽象 Options 读取/写入后端供测试注入（InMemory/临时文件），或至少在隔离用户/一次性 VM 中运行；如果必须触碰注册表，应从默认 Verify 移出、完整快照并在 `try/finally` 外由父进程恢复，且不得在用户正运行 HelloZip 时执行。
- **验收**：在装有 HelloZip 的桌面运行默认 Verify 前后对比 HKCU 相关键完全一致；强制杀测试进程不留下测试值。

### REL-06｜干净检出执行“一键打包”缺 WiX 工具/扩展；CI 从不验证安装包

- **位置**：[.gitignore:2、9–10](../../.gitignore#L2)、[Build-HelloZipInstallers.ps1:30–35](../../tools/Build-HelloZipInstallers.ps1#L30-L35)、[:277–284](../../tools/Build-HelloZipInstallers.ps1#L277-L284)、[README.md:87–108](../../README.md#L87-L108)、[.github/workflows/verify.yml](../../.github/workflows/verify.yml)。
- **事实**：[`tools\.tools\wix`、`.wix` 扩展缓存均被忽略，仓库/README 没有预置安装/下载步骤；干净克隆按 README 第 3 步执行 Build 会在 WiX not found 处失败。扩展若被脚本自动 `wix extension add` 需要联网，脚本只校验 `wix.exe` 版本/包摘要，不校验扩展包哈希。CI 只有 Verify+nightly fuzz，没有任何 MSI/Burn 构建、payload 内容、签名或安装器静态测试，REL-03/REL-04 这类回归只能在本地发现。
- **整改**：提供可重复的 bootstrap（固定 WiX 5.0.2 与扩展版本/哈希、离线缓存说明），README 列出步骤并注明网络前提；在 CI 新增打包实跑与关键断言（SFX、coreclr、签名策略、embedded-MSIL 一致性），上传包供复现。若短期不把打包进 CI，至少 `Test-InstallerScripts` 必须紧随打包后校验生成的 include/清单一致性。
- **验收**：新机器双路径（在线/预置离线缓存）按 README 一次成功；CI 的 PR 或 release job 产出并验证两个变体。

---

## 4. UI / 用户操作问题

> 本节除特别注明外是当前工作树源码/XAML 调用链静态证实。由于 C 小节描述的 CUA 授权超时，未在真实桌面逐项回放；建议全部补进固定的 GUI 用例/人工验收表。

### UI-01｜修改数据加密归档输错一次密码后，错误密码会被缓存，后续不再提示

- **等级**：Medium；高置信源码链路。
- **位置**：[MainWindow.EdgeFeatures.cs:435–449](../../src/HelloZip/MainWindow.EdgeFeatures.cs#L435-L449)（输入后立刻写入 `ArchivePassword`）；[MainWindow.Commands.cs:1492–1515](../../src/HelloZip/MainWindow.Commands.cs#L1492-L1515)（删除失败仍用 pwd 重开）；[:1667–1687](../../src/HelloZip/MainWindow.Commands.cs#L1667-L1687)（重命名同样）；[MainWindow.xaml.cs:1941–1950](../../src/HelloZip/MainWindow.xaml.cs#L1941-L1950)（拖入追加）；[ArchiveSessionController.cs:422](../../src/HelloZip/Services/ArchiveSessionController.cs#L422)（打开成功即缓存传入密码）。
- **触发**：打开只加密数据、未加密文件头的 7z/zip（可免密码列出内容）→ 删除/重命名条目或拖入项目追加 → 输入错误密码 → 修改失败。重开这种归档不需要正确密码就能列目录，因此 `ReopenArchiveOrFallbackAsync(arcPath,pwd)` 成功并把错误密码重新写回；以后 `EnsureArchivePasswordForMutation` 看到缓存非空就不再提示，用户每次修改都重复失败，只能关闭并重新打开归档。读路径（测试等）已有失败清空逻辑，修改路径缺失。
- **整改/验收**：修改失败且 `NeedsPassword` 时清空缓存（在重开之前；或重开仅用 known-good 密码/不覆盖已清缓存），连续两次输错必须每次重新提示，正确密码一次成功；不再把未验证的输入在失败后写回。

### UI-02｜文件系统模式多选后，提取/测试/解压到当前目录/哈希/分卷只处理第一项且无提示

- **等级**：Medium；静态证实（按钮启用条件已核对）。
- **位置**：[MainWindow.Commands.cs:913–921](../../src/HelloZip/MainWindow.Commands.cs#L913-L921)（`selectedArchives[0]`）、[:1322–1330](../../src/HelloZip/MainWindow.Commands.cs#L1322-L1330)、[:1429–1436](../../src/HelloZip/MainWindow.Commands.cs#L1429-L1436)、[:1980](../../src/HelloZip/MainWindow.Commands.cs#L1980)（分卷第一项）、[:2106–2111](../../src/HelloZip/MainWindow.Commands.cs#L2106-L2111)（哈希第一项）；启用判断 [MainWindow.xaml.cs:1498–1509](../../src/HelloZip/MainWindow.xaml.cs#L1498-L1509) 及 [:1530–1531](../../src/HelloZip/MainWindow.xaml.cs#L1530-L1531) 只要求“任选中有归档/文件”即启用。
- **影响**：选择 4 个压缩包点“测试/提取”，只有第一个被处理，其余静默忽略；多选文件“哈希/分卷”同样。用户会误以为全部完成，属数据校验/操作可信度问题。
- **整改/验收**：要么按钮仅在恰好 1 个适用项时启用、多选显示明确“一次仅支持一个”提示；要么实现批量队列并展示每项成败汇总，取消时报告已完成项。为多选（含混合文件+目录）加断言：绝不静默忽略用户选中的第二项。

### UI-03｜新建同名文件夹静默“成功”，实际复用旧目录

- **等级**：Medium；静态证实 + 现有测试只覆盖非法/空/父路径为文件。
- **位置**：[FileOperationService.cs:151–165](../../src/HelloZip/Services/FileOperationService.cs#L151-L165)（直接 `Directory.CreateDirectory`，已存在也返回成功）；调用 [MainWindow.Commands.cs:1704–1718](../../src/HelloZip/MainWindow.Commands.cs#L1704-L1718) 随后刷新并选中旧目录。
- **触发**：当前目录已有 `新建文件夹`，打开新建并接受默认名。界面刷新后旧目录被选中，像新建成功，但内容/时间都是旧的，用户可能向错误位置继续放文件。
- **整改/验收**：创建前用不跟随重解析点的存在性检查（目录或同名文件都要报冲突），明确提示“同名项目已存在”并保留输入让用户改名；测试同名目录、同名文件、大小写差异、尾点别名、并发创建。

### UI-04｜行内重命名不随选择/焦点变化取消，可能改名用户没看见的旧目标

- **等级**：Medium；静态证实。
- **位置**：[MainWindow.xaml:350–351](../../src/HelloZip/MainWindow.xaml#L350-L351)（重命名栏）；[MainWindow.xaml.cs:1441–1447](../../src/HelloZip/MainWindow.xaml.cs#L1441-L1447)（`SelectionChanged` 只刷新状态，不取消重命名）；[MainWindow.Commands.cs:1560–1565](../../src/HelloZip/MainWindow.Commands.cs#L1560-L1565)、[:1631–1637](../../src/HelloZip/MainWindow.Commands.cs#L1631-L1637)（只核对旧目标仍在列表/目录未变，不核对它仍选中）。
- **触发**：选中 A → F2 输入新名（不 Enter）→ 单击 B 使 B 高亮 → 再点重命名栏“确定”。`_renameTarget` 仍为 A，上下文校验通过，A 被改名而屏幕高亮的是 B；同时重命名栏仍可滞留。右键“更多→重命名”禁用条件虽要求单选，但进入行内编辑后的上下文变化未处理。
- **整改/验收**：选择变化/丢失焦点/打开上下文菜单时显式提交或取消行内重命名；提交前要求 `_renameTarget` 仍在当前选择且等于选中项。增加 A→B 切换后按 Enter/点确定的行为测试；重命名条不得跨选择存活。

### UI-05｜错误/完成对话框高度无限增长，长列表会把确认按钮挤出屏幕

- **等级**：Medium；静态证实，长度实际值待 GUI/Measure 验证。
- **位置**：[MessageDialog.xaml:6–8、26–37](../../src/HelloZip/Windows/MessageDialog.xaml#L6-L37)（460 宽、`SizeToContent=Height`、`NoResize`、正文 `StackPanel` 无滚动/限高）；[OperationCompleteDialog.xaml:6–8、26–65](../../src/HelloZip/Windows/OperationCompleteDialog.xaml#L6-L65)；长度来源如 [MainWindow.Commands.cs:1528–1529](../../src/HelloZip/MainWindow.Commands.cs#L1528-L1529)（一次删除多项目每项一行错误）、[MainWindow.xaml.cs:2001–2002](../../src/HelloZip/MainWindow.xaml.cs#L2001-L2002)。
- **触发**：一次删除/拖入/压缩几十项多处失败，或完成警告含几十条路径。`StackPanel` 不受限增长，窗口向上下扩展超过工作区，底部主按钮/取消键落到屏幕外；虽然 Esc/Enter 可能可用，但鼠标用户无法点到，标题栏也可能被截。
- **整改/验收**：正文放入 `ScrollViewer` 并设相对/固定 `MaxHeight`（随工作区/字号约束），底部按钮固定可见；大量错误优先“摘要 + 可展开完整列表/复制诊断”，限制每行长度并虚拟化；用 20/100/1000 条错误和长路径断言窗口 DesiredSize 不超工作区、按钮始终可访问。

### UI-06｜固定尺寸/最小尺寸对话框在小屏高缩放下可能超出工作区（待实机）

- **等级/状态**：Medium（布局风险，非本轮动态确认）。
- **位置**：[CreateArchiveWindow.xaml:7–10](../../src/HelloZip/Windows/CreateArchiveWindow.xaml#L7-L10)（980×590，最小 960×550）；[SettingsWindow.xaml:7–10](../../src/HelloZip/Windows/SettingsWindow.xaml#L7-L10)（860×660，最小 740×520）；全局字号可到 32pt（[SettingsWindow.xaml:282–284](../../src/HelloZip/Windows/SettingsWindow.xaml#L282-L284)）。
- **依据**：1366×768 @150% 的可用逻辑区域约 911×480 DIP，小于新建窗的最小值；常见 1920×1080 @200% 约 960×540，也低于新建窗最小高度。固定布局未用滚动容器；32pt 还会放大全部文字。底部高级选项/确定/取消可能不可达，用户无法完成操作。
- **整改/验收**：使用 `MinWidth/MinHeight` 不超过可用工作区、设置 `MaxHeight`/纵向 `ScrollViewer` 或分区自适应；在小屏/DPI 100%、125%、150%、200%、32pt 字体下实机或 UI 自动化确认所有按钮/错误文本可访问，保存布局恢复默认。此项应进入发布人工验收，不应只靠 `dialogs_ok=True` 构造成功判断。

### 其余 WPF 低优先级项（已静态复核）

| 编号 | 位置 | 问题与建议 |
|---|---|---|
| UI-07 | [ArchiveSessionController.cs:55–82](../../src/HelloZip/Services/ArchiveSessionController.cs#L55-L82)、[FileOperationService.cs:61–72](../../src/HelloZip/Services/FileOperationService.cs#L61-L72)、[MainWindow.Commands.cs:1660–1666](../../src/HelloZip/MainWindow.Commands.cs#L1660-L1666) | ZIP 等只有 `dir/file.txt`、没有单独目录条目时，UI 投影出的 `dir` 没有 `ArchiveIndex`，F2 重命名会报“无法定位虚拟目录对应的归档条目”。应支持按前缀批量重命名，或禁用/隐藏重命名并给出原因。 |
| UI-08 | [MainWindow.xaml.cs:1390–1393](../../src/HelloZip/MainWindow.xaml.cs#L1390-L1393)、[:1116–1127](../../src/HelloZip/MainWindow.xaml.cs#L1116-L1127) | 列头排序/刷新会重置 `ItemsSource`，丢失全部选择和滚动位置；批量选择后误点列头就得重选。记录选中项逻辑键+首个可见项并在重建后恢复。 |
| UI-09 | [MainWindow.xaml:313–317、350–351](../../src/HelloZip/MainWindow.xaml#L313-L351)、[CreateArchiveWindow.xaml:268–273、330–331](../../src/HelloZip/Windows/CreateArchiveWindow.xaml#L268-L331)、[ExtractWindow.xaml:41–52](../../src/HelloZip/Windows/ExtractWindow.xaml#L41-L52)、[SettingsWindow.xaml:210–213、225–231](../../src/HelloZip/Windows/SettingsWindow.xaml#L210-L231) | 字段标签是独立 `TextBlock`，缺 `Label.Target`/`AutomationProperties.LabeledBy`；地址栏、重命名框和多个下拉/文本框及列表项缺少可访问名称。`SmartExtractStrategyWindow` 的“?”仅 ToolTip 且不可键盘聚焦。补 Automation Name/LabeledBy、可聚焦帮助按钮，用 Narrator 实测。 |
| UI-10 | 见下 | 低优先级一致性问题：① [HashWindow.xaml.cs:149–164](../../src/HelloZip/Windows/HashWindow.xaml.cs#L149-L164) 设置不确定进度时，[Theme.xaml:926–943](../../src/HelloZip/Themes/Theme.xaml#L926-L943) 的自定义 ProgressBar 模板无 `PART_IsIndeterminate`/动画，0 字节或首包前只显示空轨道；② 对纯空格密码，[TextInputDialog.xaml.cs:55–62](../../src/HelloZip/Windows/TextInputDialog.xaml.cs#L55-L62) 用 `IsNullOrWhiteSpace` 拒绝，而创建界面允许空格密码，密码本外无法打开/测试；③ 压缩 `.gitignore` 这类点文件时 [CreateArchiveWindow.xaml.cs:224–234](../../src/HelloZip/Windows/CreateArchiveWindow.xaml.cs#L224-L234) 默认名为空，确定后才报“请输入有效名称”；④ 地址栏输入不存在的归档子路径被当空文件夹而非错误（[MainWindow.xaml.cs:1637–1645](../../src/HelloZip/MainWindow.xaml.cs#L1637-L1645)）；⑤ 归档内选中条目点“属性”仍展示全归档概览（[MainWindow.Commands.cs:2061–2073](../../src/HelloZip/MainWindow.Commands.cs#L2061-L2073)），建议改名“压缩包信息”或显示条目属性；⑥ 中文资源有 `Zone.Id` 错字、word size 译文“单词大小”、以及“单独压缩每个文件”与工具提示范围不一致（[zh-Hans/HelloZip.resw:403、541、481–482](../../src/HelloZip/Resources/Strings/zh-Hans/HelloZip.resw)）。 |

---

## 5. Core / 可靠性 / 安全卫生问题

### CORE-01｜FileHasher 在最后一块读完后不再观察取消，取消可被忽略并返回“成功哈希”

- **等级/状态**：Low；源码证实。
- **位置**：[FileHasher.cs:53–109](../../src/HelloZip.Core/Utilities/FileHasher.cs#L53-L109)、[:132–154](../../src/HelloZip.Core/Utilities/FileHasher.cs#L132-L154)。
- **触发**：≤1 MiB 文件只读一次；在 `IProgress<HashProgress>` 同步回调收到最终 `BytesProcessed==TotalBytes` 时 `cts.Cancel()`（或任意大小文件在最后一次 `Read` 后取消）。`ThrowIfCancellationRequested` 只在每次 `Read` 前调用，循环退出后直接 `after` 校验并 `Finish`，取消被漏掉。现有测试用 3 MiB 在下一轮 Read 前取消，覆盖不到尾块。
- **影响**：取消后 UI 仍可能短暂写入成功结果/返回摘要；对于首包前就奇大的未知长度进度也有先 100% 后报“被修改”的误导性顺序。
- **整改/验收**：循环退出后、最终进度回调前/后、Finish 前补取消检查；把最终进度更新放到一致性校验成功之后或明确标注校验阶段；新增 4 KiB 文件最终进度回调取消必须抛 `OperationCanceledException` 的测试。

### CORE-02｜诊断脱敏对 JSON 形式口令和带空格引号口令漏脱敏

- **等级/状态**：Low 安全卫生；本轮已用 Release `HelloZip.Core.dll` 动态调用确认。
- **位置**：[DiagnosticsReport.cs:40–46](../../src/HelloZip.Core/Diagnostics/DiagnosticsReport.cs#L40-L46)、[:70–83](../../src/HelloZip.Core/Diagnostics/DiagnosticsReport.cs#L70-L83)、[:117–121](../../src/HelloZip.Core/Diagnostics/DiagnosticsReport.cs#L117-L121)。
- **实测输出**：`{"password":"hunter2","user":"x"}` 原样保留；`--password "hunter2 secret" tail` → `--password *** secret" tail`（泄露后半段）；`--password="hunter2 secret"` 原样保留。单值 `-p secret` 与 `HZ_PASSWORD=secretvalue` 正常遮蔽。
- **影响**：Worker stderr/错误文本若包含此类形状，用户点“复制诊断”会外发口令残片/全文；当前原生错误通常不回显密码，所以是纵深防御缺口而不是已证实泄露路径。
- **整改/验收**：先解析带引号值（到配对引号/转义）和 JSON 字符串键值，再处理普通 assignment/switch；不要用“到下一个空白”截断引号内空格；对键名带引号、`=`/`:` 邻接等变体做回归；彻底原则是 stderr 永不输出敏感输入。

### CORE-03｜FileRegistryBackend 仅进程内锁，跨进程读改写会静默丢更新

- **等级/状态**：Low（当前 GUI 单实例/CLI 不读 profile，降低触发面）；源码证实。
- **位置**：[RegistryBackends.cs:122–135](../../src/HelloZip.Core/Storage/RegistryBackends.cs#L122-L135)、[:199–243](../../src/HelloZip.Core/Storage/RegistryBackends.cs#L199-L243)、[:339–376](../../src/HelloZip.Core/Storage/RegistryBackends.cs#L339-L376)。
- **触发**：两进程共享同一 `profile.json`（GUI + 调试/嵌入/未来 CLI --data-dir，或两个不同 scope 的实例），各自启动时载入旧快照，分别写不同键；后写者整文件原子替换，前者更新丢失且两边都返回成功。
- **整改/验收**：写前命名互斥体+重新读取/版本校验/合并，或按键分文件，检测外部变更并拒绝/重试；写临时文件+原子替换的现有优点保留。并发两进程写不同键，最终两键都在。

### CORE-04｜哈希“并发修改必检出”的注释/文档强于实现，FAT/SMB/同大小替换是已知缺口

- **等级/状态**：Medium（契约/文档偏差；README L3 已披露接受 size+time 的 best-effort，因此不重复算作新的底层漏洞，但代码摘要与用户可见保证必须收紧）。
- **位置**：[FileHasher.cs:31–35、91–105](../../src/HelloZip.Core/Utilities/FileHasher.cs#L31-L105)，[engine_hash.cpp:169–182、237–251](../../src/HelloZip.Engine/src/engine_hash.cpp#L169-L251)，README L3。
- **事实**：打开时允许 `FILE_SHARE_DELETE`，前后只比较大小/创建/修改时间（不校验 file ID/卷序列，也不拒绝并发写）；FAT 修改时间颗粒度较粗、或攻击者在同一时间粒度内等长改写/恢复时间，不会触发 IOException。原生哈希句柄同理；路径被替换为新文件时仍哈希旧对象，可能返回与当前路径不符的摘要。
- **影响**：安全性校验可能给出错误“通过”，属于已接受但应准确披露的限制，不应在注释里承诺“never reported as valid digest”。
- **整改方向**：若可接受不如提供独占读/拒绝 DELETE（失败即请用户关闭写者）或前后比较文件 ID/ChangeTime/重新打开路径；至少把 API 注释、UI 文案、README L3 统一为“仅检测大小/时间变化，不保证检测等大小原地改写/路径替换”，并补并发回归明确期望。

### CORE-05｜原生硬链接临时叶在打开校验失败时可能残留

- **等级**：Low；源码中错误分支已证实。
- **位置**：[engine_extract.cpp:1564–1574](../../src/HelloZip.Engine/src/engine_extract.cpp#L1564-L1574)、`OpenRegularFileRelativeValidated` 在 [engine_streams.cpp:812–851](../../src/HelloZip.Engine/src/engine_streams.cpp#L812-L851)。
- **事实**：`SetHardLinkRelative` 成功创建 `hz-lnk-*.tmp` 后，若随后打开该校验句柄失败（ACL/过滤驱动/瞬时错误），代码只记录失败并 break，没有句柄/名称可删；随机临时硬链接遗留在目标目录，之后覆盖原目标仍可能保留旧数据。属低概率清理缺口，不是常见路径。
- **整改**：创建后立刻用可清理的方式打开并持有；失败分支按已验证父句柄删除临时名（不要路径式删除）；加可注入打开失败测试，断言目录无残留。

---

## 6. CLI、文档与工程卫生（低优先级，但上架应清理）

| 编号 | 等级 | 位置与事实 | 建议/验收 |
|---|---|---|---|
| DOC-01 | Low | 文档/版本漂移：[CONTRIBUTING.md:53](../../CONTRIBUTING.md#L53) 与英文版写 Shell 扩展 CLSID“7 项”，实际 1 项；[THIRD_PARTY_NOTICES.md:45](../../THIRD_PARTY_NOTICES.md#L45)、[PROVENANCE.md:12](../../PROVENANCE.md#L12) 的“HelloZip 1.6.0 起”是旧产品版本；[README.md:284](../../README.md#L284) L14 仍写“跨版本升级未在最终轮次重测”而 0.1.3 记录称已测；[CHANGELOG.md:358、368](../../CHANGELOG.md#L358) 链接已删除的 `docs/SECURITY_AUDIT.md` 为死链；打包 README 生成器（[Package-HelloZip.ps1:686](../../tools/Package-HelloZip.ps1#L686)）的命令列表仍只有 `l/t/x/a/h/formats`，缺 `d/rn/combine`。 | 用脚本扫描本地 Markdown 链接、版本字符串、CLSID 数与 CLI 帮助生成器，统一修订；将“已删除历史报告”改为说明而非悬空链接。 |
| DOC-02 | Low | [docs/STATIC_ANALYSIS.md:74–82](../STATIC_ANALYSIS.md#L74-L82) 的 MSVC `/analyze` 命令照搬到本机失败：`MSB6001 ... 字典中的关键字“HTTP_PROXY”所添加的关键字:“http_proxy”`。Verify 脚本在 [:314–318](../../tools/Verify-HelloZip.ps1#L314-L318) 已专门清理这些环境变量，但文档没有；MSVC 直接分析需清掉代理变量重复键后执行，本轮清后两项目均 0 warning。 | 把清代理变量的说明/封装补进文档或脚本；记录命令是否真的可照抄执行。 |
| DOC-03 | Low | [fuzz_archives.py:422、433–435、500–504](../../tools/fuzz_archives.py#L422) 使用 `tempfile.mkdtemp("hz-fuzz-")` 后从不在成功/异常时清理，只打印 `BASE=`；三模式夜间任务长期会堆积大量 seeds/mutants/extract 临时树。 | 默认 `try/finally` 清理临时根（例如 `TemporaryDirectory`/`shutil.rmtree`），保留显式 `HZ_FUZZ_KEEP=1` 排障；本轮运行已把 TEMP 重定向到审计目录并人工清理。 |
| CLI-01 | Low | [CliApplication.cs:943–962](../../src/HelloZip.Cli/CliApplication.cs#L943-L962) 的 `EscapeControlCharacters` 仅用于 `l` 的列表路径（[:274](../../src/HelloZip.Cli/CliApplication.cs#L274)）；`hz h` 成功行（[:751](../../src/HelloZip.Cli/CliApplication.cs#L751)）等直接拼路径。定向运行确认文件名含 U+202E 时 stdout 原样输出 RLO，可造成终端/日志视觉欺骗。 | 所有输出（stdout/stderr 成功/错误/进度）统一用同一个转义器；对确认、哈希、异常消息里的路径补测试。JSON 输出保留原始字符串语义（消费者负责处理）即可，但要文档说明。 |
| CLI-02 | Low | `CliArguments.Parse` 对重复 `-o/-f/-l/-p` 等直接覆盖（最后值生效）；`-p`/`--password-stdin`/`HZ_PASSWORD` 优先级固定，与参数位置无关。脚本封装追加参数可能无提示改变目标/格式/凭据。 | 明确采用“冲突重复报退出码 2”或正式文档 last-wins；测试重复值、短/长别名混合、与 `--` 边界；不要允许选项注入分隔符（现有校验保留）。 |
| WORKER-03 | Low | [WorkerServer.cs:590–601](../../src/HelloZip.Worker/WorkerServer.cs#L590-L601) 的同步 `RequestFileCommitted` 超时或 Host 返回 `ok:false` 都被吞掉，提取仍成功；需要 Zone 标记时可能丢失 MOTW 而 CLI 退出 0/无警告。 | 让提交回调失败向上传播使操作失败（或至少明确 warning/非零），测试阻塞/抛错/超时回调与真实 Zone.Identifier 包。 |
| WORKER-04 | Low（已接受 L25 范围） | [_outbound 为无界 Channel（WorkerServer.cs:47–48）](../../src/HelloZip.Worker/WorkerServer.cs#L47-L48)，批量模式把全部提交路径攒到结束（[:420–453](../../src/HelloZip.Worker/WorkerServer.cs#L420-L453)），数百万条目/慢 Host 推高内存，最终 Job 杀 Worker 而非有界背压。 | 边提取边分批发送有界队列并限流，避免积累或整包一次性快照；与 WORKER-01 心跳方案一起设计。 |

---

## 7. 整改开发计划（可直接作为上架前 backlog）

> 工期为单人估算的净开发/验证时间（不含等待法务/证书）；顺序按依赖排列。**Gate = 全部验收通过才可进入下一阶段正式打标签**。

### Wave 0｜发布定性和版本冻结（0.5–1 人日 + 外部等待）

- **负责人建议**：Release Lead + 法务/所有者。
- **任务**：
  1. 法务对 REL-02 给出书面结论；决定本轮是签名发布还是明确未签名发布。
  2. 收口并提交当前工作树（不可漏 `CoreText.cs`、SFX stub、docs），决定最终版本号；用单一来源生成 README/CHANGELOG/安装器/文档版本与标签示例。修复 README 的 `0.1.0/v0.1.0` 矛盾。
  3. 把发布工作树冻结为仅审计整改 commit；禁止在上架包上“边改边发”。
- **Gate**：`git status` 干净；版本/标签/许可路线已决策并记录 ADR。

### Wave 1｜解压安全边界（2–4 人日）

- **任务**：SEC-01 预算 credit 只对独占旧对象；SEC-02 链接目标实际对象校验/仅本次提交对象；SEC-03 硬链接目标归属与只读位保护；SEC-04 Test 对链接目标的词法预检与文档化；SEC-05 输入句柄化 / 去掉扫描后路径重解析；CORE-05 临时链接失败清理。
- **测试交付**：把本报告 `budget-cycles`、`link-escape`、`hardlink-existing` 三个 PoC 转为仓库内自动回归（受控卷/夹具）；新增恶意 TAR/ZIP 路径 + link 矩阵；`--overwrite/-skip/-rename`、in-place junction、取消、故障注入、NTFS 8.3/有既有文件目录都跑。
- **Gate**：Clean Verify 通过；预算攻击在安全阈值失败且无残留；既有链接 PoC 被拒绝；既有合法 TAR 链接语义、普通覆盖和所有旧测试不回归。

### Wave 2｜文件系统兼容 + Worker/Hash 韧性（2–3 人日）

- **任务**：FUNC-01/02 属性读取回退与 ADS 错误分类；WORKER-01 批量心跳/超时策略、WORKER-02 pending 生命周期、WORKER-03 回调失败传播；CORE-01 尾块取消、CORE-02 诊断脱敏、CORE-03 profile 锁、CORE-04 文档保证对齐；WORKER-04 有界批次（至少与 01 一起）。
- **测试交付**：exFAT/FAT32 VHD 或 U 盘矩阵（文件/文件夹复制、MOTW）；降低/注入超时的长批量提取；回调超时后下一次静默请求验证；0 B 至 2 MiB 哈希最终回调取消；多形态脱敏；跨进程 profile 并发。
- **Gate**：Clean Verify、exFAT 矩阵、定向 worker harness/收购回归全部通过；无 10 分钟误杀，无 pending 泄漏，无脱敏漏网。

### Wave 3｜WPF 交互与可访问性（2–3 人日）

- **任务**：UI-01…UI-06 必做；UI-07…UI-10 按价值分到 0.1.4/0.2 backlog（若本轮排期允许一并做低成本项）。
- **测试交付**：把 Prompt/Overwrite 回调与 Confirm 做成可注入，增加 GUI 流程级测试：错误密码连续两次修改、多选仅一个/明确提示、同名新文件夹、输入后切换选中、100 条错误对话框测量、DPI/字体矩阵；在真实 Windows 桌面至少完成一次键盘、读屏、Explorer 菜单与拖出/拖入走查。
- **Gate**：用户可见路径不再静默成功/改错对象；所有按钮在工作区可访问；CUA 或人工验收有截图/录屏/步骤记录。

### Wave 4｜发布工程、许可、签名与文档（2–3 人日，可与 Wave 1–3 并行）

- **任务**：REL-03 签名全链路覆盖 + 自包含/Burn 同字节验收；REL-04 generated include 移出 Git 或严格断言；REL-05 测试不再写真实 HKCU；REL-06 WiX bootstrap/CI 打包 job；REL-02 法务整改与许可文件补齐；DOC-01…03、CLI-01/02、WORKER 文档修订；`fuzz_archives.py` 默认清理临时目录。
- **Gate**：在干净 VM/临时用户上 `Verify` 前后无真实 HKCU 变化；打包脚本不弄脏 tracked 文件；签名测试证书全链验证；CI 生成两变体并校验；新克隆按 README 一次成功。

### Wave 5｜最终发布验收（1–2 人日，需干净环境）

1. 在最终 commit+tag 的干净检出执行 Clean Verify（建议同时跑一次 Windows PowerShell 5.1 与 pwsh）、Test-InstallerScripts、三个 fuzz 模式、Test-ReproducibleBuild（可选但建议）。
2. `Package-HelloZip.ps1 -Clean` 从该提交生成最终包；核对 `SHA256SUMS`、逐文件 `.sha256`、manifest、`SIGNING.txt`、两个 MSI File 表；校验 ProductVersion 与 tag 一致。
3. 在**干净 Windows 10/11 x64 VM（无已装 HelloZip、无 .NET 10、无本机缓存）**：框架依赖版在有/无运行时时正确引导；自包含版独立安装；MSI/Burn 静默安装→首次启动→压缩/解压/哈希→重装→升级自旧版本→卸载无残留（保留用户数据）全部通过；安装后逐 PE 验证签名（若签）。
4. 执行 [docs/RELEASE_CHECKLIST.md](../RELEASE_CHECKLIST.md) 的真实场景与人工项：UNC/慢共享、大目录、取消/暂停/恢复、加密包、TAR links、分卷、SFX 覆盖竞争、8.3/长路径、Zone.Identifier、虚拟拖出、Explorer 经典/层叠菜单与图标、多实例、DPI/32pt 字号、Narrator/键盘。
5. 发布说明只引用**本次最终哈希/版本/已知限制**；更新先前 `docs/RELEASE_RECORD_0.1.3.md` 或新建 final record，勿继续保留“全部已通过”的历史口吻。

**粗估总工期**：8–12 人日（不含法务/证书等待与干净 VM 准备）。若只处理 P0 最低限度约 2–4 人日，但 REL-01 的干净重建和发布验收仍需额外 0.5–1 人日，且不建议跳过 Wave 2 的 U 盘阻断项。

---

## 8. 本轮复核记录与工作区清理

### 8.1 关键实测证据（清理后保留的位置）

- `artifacts/audit-20261227/audit-verify-initial.log`：本次 Clean Verify 完整输出。
- `artifacts/audit-20261227/hash-check.log`：156 项独立哈希比对，`HASH_CHECKS=156 FAILURES=0`。
- `artifacts/audit-20261227/fuzz-t.log`、`fuzz-l.log`、`fuzz-x.log`：各 504 例、0 anomalies。
- `artifacts/audit-20261227/wpf-self-test.txt`、`wpf-self-test.png`：隔离 profile 的 WPF 自检结果与截图（不是人工 CUA 操作）。
- `artifacts/audit-20261227/malformed-check.log`：13 个恶意 ZIP 条目名全部被 t/x 拒绝；TAR link 用例与测试差异。
- `artifacts/audit-20261227/link-escape.log`、`budget-cycles.log`、`hardlink-existing.log`：SEC-02、SEC-01 前提、SEC-03 的定向 PoC。
- `artifacts/audit-20261227/msvc-analyze-*-cleanenv.log`：清除代理变量后两原生项目 `/analyze` 0 warning / 0 error；`msvc-analyze-*.log` 为文档原命令因环境重复键失败的原始证据。

> 隐私/清理：测试数据中的路径仅是本机工作区临时目录；PoC 的“外部哨兵”是审计专用虚构字符串，不含真实用户文档。测试结束后已删除临时登录/隔离 profile、外置 PoC 载荷、fuzz 临时树和重复的便携 staging；不删用户文档、项目源码、发布包或文档引用的真实截图。

### 8.2 工作区复盘与清理决定

报告初稿完成后重新检查了工作区、忽略项和证据引用，再执行以下清理（删除前均 `Resolve-Path` 确认位于工作区内、且属于本轮审计生成物或明确未被引用的旧临时项）：

- **删除的旧冗余项（清理前已确认未被当前文档/构建引用）**：
  - `.trae/`（54,575 字节，Trae 的旧 MCP schema 附件缓存；已被 `.gitignore` 忽略）；
  - `.screenshots/`（仅含空的 `.tmp`，与 0.1.0 审阅记录中“已删除”的说法不符，本次真正删除）；
  - `artifacts/manual-acceptance/`（4,052 字节，旧人工验收的样例 ZIP/源码/注册表前快照，未被文档引用，不属于当前交付或测试证据）；
  - `artifacts/verify/wpf-profile-Release/`（旧 WPF 自检临时 profile）与 `artifacts/verify/fuzz-l.out`（零散旧输出）；最终 Verify 重新生成的临时 profile 也再次清除。
- **删除的本轮临时数据**：`artifacts/audit-20261227/` 下近 30 MB 的可重建/重复中间物：便携 GUI staging 副本、解出的包副本、独立哈希用数据文件、fuzz 临时树（`fuzz-tmp`）、定向预算/链接/恶意归档的输入输出、两个 MSI 的 decompile 目录、隔离 profile、原始 diff 补丁；并把最初误放在 `artifacts/` 根部的 Verify 日志移入证据目录。
- **有意保留**：
  - 全部项目源码、资产、许可/来源文档、现有发布包及 `artifacts/verify/manual-fix-2026-12-27/` 等被现有发布记录引用的截图；
  - `artifacts/audit-20261227/` 的精简证据（清理后约 **0.7 MiB**）：关键日志、PoC 小脚本、WPF 自检报告与主窗口/对话框/设置页截图；解析后的自检临时 profile 已删除；
  - 正常构建输出/`bin`/`obj`/`.wix`/`tools/.tools` 本地依赖（可重新生成，但保留能直接复现；`.wix` 与本地工具也是离线打包前提）。
- **未改动**：没有修改任何既有产品源码、文档、安装器脚本或发布包来“顺手修复”问题；本轮对已跟踪内容只新增了本报告。`git status` 中仍保留原工作树的全部未提交改动（REL-01 正是要把它们收口、提交、重建后再发布），以及本报告的未跟踪状态。
- **最终清理后复验**：重新执行完整 `pwsh -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean`（含 WPF smoke），再次 **ALL PASS**：Engine 148、Core 51、App 68、CLI 22、ShellExtension 8，共 297 通过/0 失败；WPF `status=OK`、窗口可见、65 格式/36 编解码器、screenshot_ok=True。完整输出见 `artifacts/audit-20261227/final-verify.log`；操作后无残留 HelloZip/hz 进程。

---

## 9. 优先级总表（一页速览）

| 优先级 | 项 |
|---|---|
| P0 | REL-01 未提交/旧版本元数据与错误标签说明；REL-02 LGPL/第三方许可风险；SEC-01 硬链接预算绕过；SEC-02 既有 reparse 链接逃逸；FUNC-01 FAT/exFAT 文件夹复制不可用 |
| P1（启用签名即 P0） | REL-03 签名漏项与 Burn 内嵌不一致 |
| P1 | SEC-03 硬链接清原文件只读位；SEC-04 `t` 与 `x` 对链接校验不一致；SEC-05 创建归档 reparse TOCTOU；WORKER-01 无 Progress 批量误杀；WORKER-02 回调 pending 泄漏；FUNC-02 FAT ZoneId 误报 |
| P2 | UI-01 错密码缓存；UI-02 多选仅第一项；UI-03 同名新建静默复用；UI-04 改名旧目标；UI-05 对话框溢出；UI-06 高 DPI/大字布局；REL-04 过期 Payload.wxi；REL-05 测试写真实 HKCU；REL-06 打包前提/CI；CORE-04 哈希并发修改承诺偏差 |
| P3 | CORE-01、CORE-02、CORE-03、CORE-05、UI-07…10、DOC-01…03、CLI-01/02、WORKER-03/04 |

**最终意见**：基础工程纪律和回归网已相当好，不能因为“现有 297 项全绿”而直接放行；本轮新增的定向 PoC 正好命中现有测试没有覆盖的非空目录链接、硬链接预算/属性、FAT 兼容和真实界面状态。先按 Wave 0–1 关闭 P0（尤其 REL-01/02 与两个解压边界），再完成后续 Wave 和最终干净 VM/人工验收，届时 `v0.1.3` 才具备上架条件。
