# 安全策略（Security Policy）

HelloZip 是一个离线运行的 Windows 桌面压缩工具，会处理不可信归档并调用原生的 7-Zip 引擎。我们重视安全问题，也欢迎社区以负责任的方式报告漏洞。

## 支持的版本

| 版本 | 是否接收安全修复 |
|---|---|
| 最新发布版 `0.2.x`（当前为 `0.2.3`；下一正式公开版为 `0.3.0`） | 是 |
| 更早的历史版本 | 否，请升级到最新版本 |
| 预发布版 / 从源码构建的非发布提交 | 尽力而为，建议先在最新 `main` 或最新发布版上复现 |

项目尚处于 `1.0` 之前的阶段，安全修复可能以补丁版本发布，不承诺长期支持分支或固定响应时限。

## 如何报告安全漏洞

**请不要通过公开 Issue、讨论区或 Pull Request 公开漏洞细节、利用代码或受影响用户数据。**

优先使用本仓库的 GitHub 私密漏洞报告入口：

1. 打开仓库页面 → **Security** → **Report a vulnerability**（GitHub Security Advisories 私密报告）。
2. 如果该入口暂不可用，请先通过仓库维护者可用的公开联系方式仅说明“需要私密安全通道”，**不要**在公开渠道描述漏洞本身。

报告中请尽量包含：

- 受影响的 HelloZip 版本（`hz.exe --version`）、构建来源（官方 Releases 还是源码提交）与安装形态（普通安装版 / 自包含安装版 / 便携版）。
- Windows 版本与架构、相关设置或命令行参数。
- 漏洞类型、影响范围与可复现步骤；如可能，提供一个最小化的测试归档或命令（**不要附带真实密码、个人数据或私有归档**）。
- 你已观察到的实际行为与预期安全边界；是否可稳定复现。
- 如方便，可附上修复建议或补丁思路。

请使用自己的测试数据在可控环境中验证；不要测试你无权访问的账户、系统或第三方服务。

### 处理方式

- 维护者会尽力确认报告、评估影响并准备修复；这是开源志愿项目，不提供赏金计划（bug bounty）或固定的 SLA。
- 修复可用后，我们会与你协调披露时间，并可在安全公告或更新日志中致谢（如你愿意）。
- 在公开披露前，请给予维护者合理的调查与修复时间；请勿在修复发布前公开利用细节。
- 欢迎善意的安全研究：请不要进行侵犯隐私、破坏数据、干扰服务或超出必要范围的测试。

## 范围

### 在范围内

- HelloZip 自有代码与资源：GUI（WPF）、`hz.exe` CLI、`HelloZip.Worker.exe` 及 Worker 协议、核心业务与设置/密码本存储、路径校验与 I/O 边界、分卷/合并、SFX 构建、诊断与脱敏、单实例转发、资源管理器右键扩展 `HelloZip.ShellExtension.dll`。
- 安装、打包与校验脚本（`installer\`、`tools\`、`.github\`）中可能影响发布产物完整性或用户系统安全的问题。
- 绕过路径穿越、覆盖策略、目录祖先链固定、重解析点防护、资源上限或 Worker 隔离边界的问题。
- 能导致主机进程被不可信归档影响、Worker 协议被畸形/恶意帧破坏、宿主永久阻塞或敏感凭据泄露的问题。

### 不在范围内（或需要区分）

- **未签名发布产物的身份问题**：当前发布不做 Authenticode 签名，SmartScreen 可能提示“未知发布者”。这属于已披露的已知限制，不是漏洞；请通过 `SHA256SUMS.txt`/`SIGNING.txt` 校验完整性。
- 需要物理访问、已攻陷的同用户桌面会话、管理员权限或恶意本地程序的场景（见下方“信任边界与已知限制”）。
- 第三方引擎（官方 7-Zip `26.06` 与自研编解码插件 `HelloZip.Codecs.dll` 内嵌的上游编解码库）未修改的上游漏洞：请同时报告给上游项目；HelloZip 会对内置官方内核固定哈希与编解码库版本进行跟踪升级（见 [docs/UPSTREAM_SYNC.md](docs/UPSTREAM_SYNC.md)）。通过恶意归档触发上游解析器缺陷仍欢迎通知我们，以便协调升级。
- 社会工程、钓鱼、对已声明已知限制的重复报告，或没有实际安全影响的普通 Bug（普通 Bug 请使用 Issue 模板反馈）。

## 现有安全边界

以下是当前设计中的主要防线。它们是纵深防御措施，而不是“绝对安全”的承诺；欢迎针对这些边界的绕过进行报告。

### 1. 归档路径白名单

- 解压、测试、重命名等统一复用同一套路径名称规则，拒绝：
  - `..` 路径段、绝对路径、盘符路径、UNC 路径；
  - 结尾的点或空格；
  - Windows 保留设备名（如 `CON`、`PRN`、`AUX`、`NUL`、`COM1`–`COM9`、`LPT1`–`LPT9` 等）；
  - 备用数据流（ADS）冒号、通配符与控制字符；
  - 归档内文件与目录树的路径冲突、重命名产生的不合法路径、重名与目录移动到自身子孙等。
- NTFS 8.3 短名别名冲突：解压时按真实句柄路径拒绝不同逻辑路径指向同一对象（`ERROR_DUP_NAME`）。`hz t` 与目标目录无关，无法预测目标目录相关的 8.3 别名，这是已知限制。

### 2. Smart Extract 防目录穿越

由归档文件名派生的子目录会先经过文件名合法性校验，并检查是否严格位于所选输出根目录内；非法目标直接报错，不会写出根目录之外。

### 3. 句柄相对的原生 I/O 与祖先链固定

- 解压、归档创建/覆盖/追加、按索引删除/重命名重写、分卷发布使用句柄相对 I/O：逐级校验并固定输出路径的整条目录祖先链，拒绝重解析点（junction / 符号链接），临时文件与最终改名都基于受保护的父目录句柄完成。
- 防止“检查后被替换”的 TOCTOU 路径绕过；失败时清理已创建的临时对象，原归档保持不变。
- 不会静默覆盖检查之后才出现的同名文件：只有目标事先存在且明确授权覆盖时才替换；检查之后才出现的同名文件在默认、跳过、重命名策略下都会安全失败。显式覆盖只读普通文件会清除只读位，但不跟随符号链接。

### 4. TAR 链接条目

TAR 中的符号链接/硬链接还原为真实 NTFS 重解析点/硬链接，目标会规范化并限制在解压根目录内：拒绝绝对路径、盘符/ADS 冒号、越界 `..`、自引用与非法路径段。缺少符号链接权限时明确报错；创建归档时跳过本机的重解析点输入。

### 5. 原子发布、更新锁与分卷

- 归档先写入唯一临时文件，再以受保护的发布步骤替换；SFX 与分卷在完整生成后才发布（分卷先 `.002…N`，再清单，最后 `.001`）。
- 同一归档的更新通过跨进程更新锁串行化；并发更新冲突返回 HRESULT `0x80070020` 并要求重试。锁基于已校验的父目录句柄，进程退出时由操作系统释放。
- 手工分卷带 `.hz-parts.json` 清单（超长文件名时为 `.hzm`），合并时校验卷数、逐卷长度与总 SHA-256；无清单的旧版多分卷在末卷恰为标准卷长时 fail-closed，避免输出被截断的文件。
- 归档创建/更新拒绝输出路径与任一输入路径相同（含别名），也拒绝输出位于输入目录树内的覆盖/追加，防止自嵌入。

### 6. Worker 进程隔离

- GUI 与 CLI 均通过独立的 `HelloZip.Worker.exe` 调用原生引擎；归档解析、解压、创建、改写与哈希计算不在主界面进程中执行。
- Worker 为同用户独立进程，使用随机私有命名管道与 64 位十六进制握手令牌；令牌与父进程环境信息在 Worker 启动后被清除。
- 宿主通过 Job Object 设置 kill-on-close、子进程限制与内存上限（系统内存的 75%，限制在 2–16 GiB），Worker 启用尽力而为的 DEP/ASLR/CFG 缓解；启动握手设有 30 秒整体期限。
- Worker 对畸形帧、异常响应、连接关闭后的回调等做防护；无帧超时仅在明确请求进度通知时启用，避免等待用户交互、暂停等场景被误杀；Worker 崩溃时宿主报告退出码并可启动新的工作进程。
- **信任边界**：Worker 隔离用于限制不可信归档/原生引擎故障对主进程的影响，**不是**防御恶意本地同用户进程的安全沙箱（同用户进程可访问同一用户资源与管道边界）。Worker 请求队列（256）、宿主未完成请求表（256）、Worker 出站队列（1024）与尽力而为的进度帧队列（64）均已设置上限并支持有界背压/超限快速失败。

### 7. 密码、凭据与隐私

- 密码本使用 Windows DPAPI（CurrentUser）加密后存储；解密失败时进入只读保护状态，不覆盖原有密文。密码本与同一 Windows 用户及同一台机器绑定，换机器/换用户无法解密。
- GUI 密码输入框保持掩码；便携模式不读写 HelloZip 配置注册表项，设置与密码本保存在程序旁 `data\profile.json`。
- CLI 不提供明文回显；推荐使用 `--password-stdin` 或环境变量 `HZ_PASSWORD`（避免 `-p` 留在 shell 历史/进程命令行中）。`HZ_PASSWORD` 会从 Worker 子进程环境中移除。
- 单实例转发在把请求交给已运行实例前，会校验命名管道服务端属于当前用户 SID。
- 诊断信息会掩码密码/令牌赋值与 `-p`/`--password` 参数值，并把当前用户主目录替换为 `%USERPROFILE%`；用户分享前仍应自行检查是否包含个人路径或其他敏感信息。

### 8. 完整性与供应链

- 原生加载器强制校验唯一官方 7-Zip 内核 `engine\7z-official.dll` 的固定 SHA-256；插件槽加载自研 `HelloZip.Codecs.dll` 并校验其桥接导出与格式数，拒绝旧 ZS `7z.dll`；打包脚本同时核对两个官方 SFX 模块（`7z.sfx`、`7zCon.sfx`）的固定哈希。替换官方内核 DLL 需同步修改固定值并重新编译/打包。
- 托管项目启用确定性构建与分析器，原生代码启用 `/Brepro`；发布包含逐文件 payload 清单、`*.sha256`、`SHA256SUMS.txt` 与签名状态披露 `SIGNING.txt`。
- **未签名发布**：`SHA256SUMS.txt` 与产物发布在同一 Release，只能验证完整性，不能替代发布者身份证明，也无法防范仓库/账号本身被攻破。

## 信任边界与已知限制

以下限制已在项目文档中公开披露；除非发现了绕过方式或新影响，否则不作为安全漏洞处理：

- **未签名产物与 SmartScreen 提示**：当前公开构建未做商业 CA Authenticode 签名（个人自签 `CN=HelloZip` 仅用于发布者连续性与防篡改校验，非 CA 签发，其他机器仍可能提示不受信任 / SmartScreen），详见 [README.md](README.md) / [README.en.md](README.en.md)。
- **同用户边界**：同用户恶意进程可抢注单实例命名管道（客户端只校验服务端属于当前用户 SID）；更新锁使用绝对路径 sidecar，subst/8.3 别名可能不共享锁；真实远端 SMB/DFS/ReFS 的锁语义未验证。
- **哈希一致性检查**：文件哈希在读取前后比较大小与创建/修改时间（尽力而为，不强制独占打开），无法检测保持大小并恢复时间戳的并发改写。
- **`hz t` 与 8.3 别名**：`hz t` 不模拟依赖目标目录的 8.3 短名别名。
- **临时文件残留**：进程被强杀或断电可能留下 `.hz-tmp-*`、`.hz-vol-*`、`hz-ext-*`、`.hz-merge-*` 等非最终名文件或缺少 `.001` 的分卷片段；重试前需清理。
- **资源上限**：真实解压默认执行 A3 安全策略：单文件 4 GiB、单次总量 10 GiB、输出 ≥64 MiB 时压缩比 100:1、零字节/未知大小条目 20,000 个；可通过 GUI 二次确认或 CLI `--allow-large` 显式放行。策略放行后仍受 500,000 条目上限、初始可用空间磁盘预算、实际写入硬上限、目录句柄 LRU 1024 与 Worker 内存上限（75% RAM，2–16 GiB）约束；`--allow-large` 下不再有硬性单文件/压缩比上限。Worker 请求队列（256）、宿主未完成请求表（256）与 Worker 出站队列（1024，其中进度/心跳帧上限 64）均有上限；出站队列持续饱和超过背压超时（默认 30 秒）时 fail-closed 终止传输。若能在不绕过上述上限的前提下造成普通的高资源消耗，通常按已知限制评估；若可绕过上限、路径规则、隔离，或导致宿主永久阻塞/崩溃，请报告。
- **外部编辑器/查看器**：只操作临时副本，不回写归档。
- **第三方引擎**：唯一官方 `7z-official.dll` 26.06 经过固定哈希与路由，自研 `HelloZip.Codecs.dll` 承载 Zstd/Brotli/LZ4/LZ5/Lizard 编解码器及 6 个单流 handler；两者均未做源码/内存级审计。第三方许可与 LGPL 相关事项见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 [PROVENANCE.md](PROVENANCE.md)，不属于安全漏洞报告范围。
- **桌面环境矩阵**：右键菜单在不同 Windows 版本、高 DPI、多显示器下的可见性以及安装版 GUI 的交互仍依赖真实环境确认；App/Engine 测试覆盖服务、流程集成与静态契约，不覆盖真实鼠标键盘自动化。

---

## English summary

HelloZip is an offline Windows archive manager that parses untrusted archives through an isolated `HelloZip.Worker.exe` process. Please report security vulnerabilities **privately** via this repository's GitHub **Security → Report a vulnerability** (Security Advisories) entry, not in public issues. Include the HelloZip version, package form (standard installer, self-contained installer, or portable), Windows version, minimal reproduction details, and impact; never include real passwords, private archives, or personal data. Only the latest `0.2.x` release (and `0.3.0` once published) receives security fixes. There is no bug bounty, and fixes are provided on a best-effort basis with coordinated disclosure.

Key security boundaries include: shared archive path validation (rejecting traversal, absolute/UNC paths, reserved device names, ADS, trailing dots/spaces, wildcards and control characters), Smart Extract root containment, handle-relative I/O with pinned directory ancestor chains and reparse-point rejection, no clobbering of later-arriving files, confined TAR link restoration, atomic publish with cross-process update locks and split-volume manifest verification, isolated same-user worker with private pipe/token handshake, Job Object limits, bounded request/pending/outbound IPC queues (256 / 256 / 1024; progress cap 64), DPAPI (CurrentUser) password book, redacted diagnostics, a SHA-256-pinned official 7-Zip 26.06 kernel with a self-built codec plugin (`HelloZip.Codecs.dll`), automatic content-probe allowlist (29 safe handlers, 36 opt-in via `--format`), and default extraction policy limits (single file 4 GiB, total 10 GiB, ratio 100:1 above 64 MiB, 20,000 zero-byte/unknown entries) that require explicit GUI confirmation or `--allow-large`.

Out of scope: complaints about unsigned or personal self-signed builds/SmartScreen (a disclosed limitation), attacks requiring physical access or an already-compromised same-user session, unmodified upstream 7-Zip or codec-library vulnerabilities (report upstream as well), and documented known limitations without a new bypass. See the Chinese sections above for the full boundary definitions and known limitations.
