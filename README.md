# HelloZip

**现代、轻量、重视安全的 Windows 压缩文件管理器。**

[简体中文](README.md) | [English](README.en.md) | [更新日志](CHANGELOG.md) | [参与贡献](CONTRIBUTING.md) | [第三方许可](THIRD_PARTY_NOTICES.md)

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)
![.NET](https://img.shields.io/badge/.NET-10%20Desktop%20Runtime-512BD4)
![Formats](https://img.shields.io/badge/format-65%20%2F%2036%20codecs-2E8B57)
![License](https://img.shields.io/badge/license-MIT-green)

HelloZip 是一款面向 Windows 10/11（x64）的桌面压缩与解压工具。它把 **7-Zip 26.06** 与 **7-Zip ZS 26.05** 两套原生引擎整合进简洁的 WPF 界面，同时提供零 WPF 依赖的命令行工具 `hz.exe`。界面、引擎与工作进程分层清晰：GUI 和 CLI 都通过隔离的 `HelloZip.Worker.exe` 调用原生引擎，既方便日常使用，也便于脚本自动化。

<p align="center">
  <img src="docs/screenshots/main-window.png" width="760" alt="HelloZip 主界面：浏览文件夹与压缩包">
</p>
<p align="center"><sub>主界面 · 本地文件、压缩包与常用操作一屏完成</sub></p>

> **版本说明**：当前版本号为 `0.1.3`（见 [CHANGELOG.md](CHANGELOG.md)）。`main` 分支已包含多轮独立安全审计与复审修复以及 Phase 1–5 发布工程、架构收敛、测试质量与产品体验改进（历史审计与旧计划文档已清理；当前状态与整改记录以 [CHANGELOG.md](CHANGELOG.md)、[docs/PRE_RELEASE_REVIEW.md](docs/PRE_RELEASE_REVIEW.md)、[docs/PRE_RELEASE_AUDIT_2026-12-27.md](docs/PRE_RELEASE_AUDIT_2026-12-27.md)、[docs/POST_FIX_REVIEW_2026-12-27.md](docs/POST_FIX_REVIEW_2026-12-27.md)、[docs/ROUND3_FINAL_REVIEW_2026-12-27.md](docs/ROUND3_FINAL_REVIEW_2026-12-27.md) 与本文件为准，最新为第三轮报告；照着做的发布步骤见 [docs/PUBLISH_GUIDE.md](docs/PUBLISH_GUIDE.md)）。可按[从源码构建](#从源码构建)与发布流程在本地生成 `0.1.3` 的 Portable ZIP / MSI / Setup EXE（`artifacts\package` 不入库）；预构建二进制发布在 [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest)（`v0.1.3` 及其 `SHA256SUMS.txt`、`SIGNING.txt`）；发布包由维护者在干净的 `v0.1.3` 提交上重建，旧工作树生成的包不可复用。应用 `ProductVersion` 固定为 `0.1.3`，不再自动附加可能指向旧提交的 `+<sha>`（`Directory.Build.props` 设置 `IncludeSourceRevisionInInformationalVersion=false`）；构建来源以干净提交/标签、`SIGNING.txt` 记录的提交与工作树状态、`SHA256SUMS.txt` 为准。由源码生成的 MSI / Setup **未做 Authenticode 代码签名**；本次发布采用未签名路线，Release 页面与 `SIGNING.txt` 明确披露该状态，并公布 `SHA256SUMS.txt` 供下载后校验（方法见“校验发布产物（SHA-256）”）。

---

## 核心特性

- **双引擎、全格式覆盖**：官方 **7-Zip 26.06** 负责标准格式及 CAB/LZX 等场景；**7-Zip ZS 26.05 · v1.5.7 R1** 提供 Zstd / Brotli / LZ4 / LZ5 / Lizard 等扩展编解码器。合计支持 **65 种格式 / 36 种编解码器**。
- **进程隔离**：GUI 与 CLI 都通过独立的 `HelloZip.Worker.exe`（命名管道 + Job Object 限制）调用原生引擎，恶意归档或原生异常不会直接拖垮主界面进程。
- **简洁的 WPF 界面**：卡片化设置、即时生效、中英文双语、29 种分格式归档图标、自定义字体与 CJK 回退链。保留常用操作，去掉不必要的配置负担。
- **完整的日常工具**：智能解压策略、DPAPI 加密密码本、SFX 自解压包生成（随包提供官方 7-Zip 26.06 裸 `7z.sfx` / `7zCon.sfx` 模块）、分卷创建与合并、TAR 符号链接/硬链接安全还原、文件哈希校验（CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64）、Zone.Identifier 标记传播、虚拟拖出解压。
- **便携与安装形态**：安装版（MSI / Setup EXE）为每用户安装，默认 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限；另发布**内含 .NET 10 运行时的自包含安装版**（`-x64-selfcontained.msi` / `-x64-selfcontained-setup.exe`），无运行时前置；便携版（ZIP）内含 `portable.mode`，设置与密码本保存在程序旁的 `data\profile.json`，不读写系统注册表。
- **命令行 `hz.exe`**：零 WPF 依赖，适合脚本、批处理与自动化流水线；支持列出、测试、解压、创建/追加、按索引删除/重命名归档条目、合并分卷、哈希与格式查询，统一退出码；支持 `--quiet` 静默与 `--progress` 进度输出，以及 `--lang zh|en`。
- **可验证的构建与测试**：`tools\Verify-HelloZip.ps1` 一条命令完成全量构建、脚本检查、自动化测试、WPF 自检；当前包含 **317 次自动化测试执行（251 个用例）**（Engine 148 / Core 61 / App 78 / CLI 22 / ShellExtension 8）与三种模式（`t`/`l`/`x`）各 504 个变异归档模糊测试（默认种子；历史累计 1,960 仅指 `hz t`）。

---

## 界面预览

### 新建压缩文件

<p align="center">
  <img src="docs/screenshots/create-archive.png" width="760" alt="新建压缩文件对话框：选择格式、压缩算法、分卷、密码与高级选项">
</p>
<p align="center"><sub>选择输入、输出位置与格式；右侧实时显示算法、字典、线程与内存占用</sub></p>

### 解压文件

<p align="center">
  <img src="docs/screenshots/extract-archive.png" width="560" alt="解压文件对话框：目标目录、覆盖模式、密码与子文件夹选项">
</p>
<p align="center"><sub>解压前即可选择目标目录、覆盖策略、密码、子文件夹与是否移除重复顶层文件夹</sub></p>

### 高级选项与设置

<p align="center">
  <img src="docs/screenshots/advanced-options.png" width="430" alt="高级选项：更新方式、加密算法、SFX 模块、算法参数与时间元数据">
  &nbsp;&nbsp;
  <img src="docs/screenshots/settings.png" width="430" alt="选项：安装版集成、右键菜单与恢复默认设置">
</p>
<p align="center"><sub>左：高级选项（SFX、加密算法、自定义参数、时间元数据）；右：选项（便携模式提示、菜单、恢复默认）</sub></p>

### 智能解压策略

<p align="center">
  <img src="docs/screenshots/smart-extract.png" width="420" alt="智能解压策略：单压缩包/多压缩包处理方式">
</p>
<p align="center"><sub>智能解压：按单个/多个压缩包自动决定直接解压或建子文件夹，并可收拢到同一文件夹</sub></p>

---

## 安全设计

HelloZip 在处理不可信归档和本地并发操作时采用“默认安全”的边界，而不是依赖调用方自觉：

- **归档路径白名单**：提取、重命名与校验共用同一套规则，拒绝 `..`、绝对路径/盘符/UNC、尾点或尾空格、Windows 保留设备名（`CON`、`NUL`、`COM1` 等）、替代数据流（ADS）、通配符与控制字符；并检查文件/子项树冲突。NTFS 8.3 短名别名（例如 `LONGFI~1.TXT` 与 `LongFileNameForAlias.txt`）取决于目标目录内容，提取时会按真实句柄解析路径并拒绝同一对象被重复写入，不会静默覆盖（`hz t` 不依赖目标目录，无法预测这一类别名）。
- **Smart Extract 防目录穿越**：由归档名派生的子目录先做文件名校验和根目录包含性检查（例如 `...zip` 派生的 `..` 回退为 `Extracted`），非法目标直接报错而不是继续写入。
- **句柄相对的原生 I/O**：解压与归档创建/覆盖/追加、删除/重命名重写及分卷发布统一采用句柄相对模型：输出目录从卷/共享根逐级以目录句柄打开并校验（拒绝 junction/symbolic link），临时文件创建、最终改名（`NtCreateFile` / `NtSetInformationFile` + `RootDirectory`）、失败清理及属性/时间戳写回都基于这些句柄。目录被并发替换为 junction/symbolic link 时在写入前失败；整条祖先链 pin 与重解析点校验仍保留为纵深防御。
- **不覆盖“后来出现”的文件**：解压只在目标事先存在且明确选择覆盖时才替换；创建/更新/分卷发布同样仅在调用方明确确认覆盖既有目标（`overwrite=1`/`append=1` 且目标在取得更新锁时已存在）时才使用替换式发布，否则使用非替换发布，存在性检查之后出现的同名文件不会被覆盖。显式覆盖只读普通文件会通过句柄相对方式清除只读位，不跟随符号链接。
- **原子发布与更新串行化**：归档先写入唯一临时文件再发布；SFX、分卷同样只在完整生成后发布，分卷先发布 `.002…N`、最后发布 `.001`。对同一归档的 append / overwrite / rename / delete 通过跨进程更新锁串行化，冲突明确返回 `0x80070020`，强杀后由操作系统自动释放锁。SplitWindow 的手工分卷会同时写入 `.hz-parts.json` 完成清单；合并先写临时文件，再校验清单中的卷数、逐卷长度和总 SHA-256 后才发布，失败或不完整时绝不留下最终名半成品。
- **解压与发布的落盘语义**：归档创建/更新、分卷、SFX 与分卷合并发布前仍执行落盘刷新（`FlushFileBuffers` / `Flush(flushToDisk: true)`）；解压完成的小文件不再逐文件强制刷新（该调用占小文件解压基准约 78% 耗时），因此断电后刚解压的文件可能尚未完全落盘；句柄相对写入/改名与“不覆盖后来出现的文件”等安全边界不变，重新解压即可恢复。
- **源文件默认送回收站**：压缩后删除源文件默认进入 Windows 回收站；只有关闭该选项后才永久删除，并在创建前再次确认。删除失败或跳过会逐项提示，不会伪报成功；追加到已有归档时不会删除源文件。
- **密码与隐私**：密码本使用 Windows DPAPI（CurrentUser）保护；密码输入框保持掩码；便携模式不写注册表。单实例转发前校验管道服务端进程属于当前用户 SID，避免向抢注管道泄露参数。
- **完整性与构建校验**：原生加载器固定校验两份 7z 后端 DLL 的 SHA-256；`Verify-HelloZip.ps1` 同时检查 PE x64 头、payload 白名单、WPF 自检、MSI/Burn 打包一致性。托管项目启用 `Deterministic=true` 与 .NET 分析器，原生 Engine/ShellExtension 启用 `/Brepro`，Portable ZIP 固定条目顺序与时间戳；`tools\Test-ReproducibleBuild.ps1` 用连续两次 Clean 构建验证 12 个关键二进制 SHA-256 完全一致（本机实测 PASS）。不声称 MSI/Burn 安装包、PDB 或签名后的产物逐字节一致。

更完整的边界说明与已知限制见[安全校验说明](#安全校验说明)与 [CHANGELOG.md](CHANGELOG.md)。

---

## 从源码构建

GitHub Releases 提供预构建安装包（当前 `v0.1.3`，未签名，发布说明附 SHA-256 校验方法）；也可以按以下步骤从源码构建。需要：

- Windows 10/11 x64（Windows PowerShell 5.1 或 PowerShell 7）
- .NET SDK `11.0.101`（由 `global.json` 固定，`rollForward=latestFeature`；项目目标框架为 `net10.0-windows`，运行需要 .NET 10 Desktop Runtime）
- Visual Studio 18 / Build Tools（MSVC `PlatformToolset v145`，C++20 x64 桌面开发工具链）与 Windows SDK `10.0.26100.0`；若本机只有 VS 2022 工具集，可设环境变量 `HZ_PLATFORM_TOOLSET=v143` 覆盖
- WiX Toolset `5.0.2` 与 `WixToolset.UI` / `WixToolset.Netfx` / `WixToolset.BootstrapperApplications` 扩展 `5.0.2`（仅生成 MSI / Burn Setup 时需要；安装/缓存步骤见下，脚本校验 `wix.exe --version`、NuGet 包哈希与扩展 DLL 哈希）
- Python 3（仅 `tools\fuzz_archives.py` 模糊测试需要）

```powershell
# 1) 脚本、WiX XML、路径安全与扩展名/CLSID 一致性检查
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# 2) 全量构建、静态检查、自动化测试与隔离 WPF 自检（推荐先跑）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# 3) 一键验证并打包 Portable ZIP + 框架依赖版/自包含版 MSI 与 Burn Setup 到 artifacts\package\
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

干净检出首次打包前，先安装固定版本的 WiX 工具与扩展（**需要联网访问 NuGet**；仅生成 MSI/Burn Setup 时需要）：

```powershell
# 安装 WiX 5.0.2 到仓库本地 tools\.tools\wix（被 .gitignore 忽略）
dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2

# 把三个固定版本扩展缓存到仓库本地 .wix\extensions（被 .gitignore 忽略）；请在仓库根目录执行
& tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2

# 可选：确认缓存内容
& tools\.tools\wix\wix.exe extension list
```

`tools\Build-HelloZipInstallers.ps1` 会校验 `wix.exe` 版本、`wix.5.0.2.nupkg.sha512`，以及三个扩展 `wixext5\*.dll` 的 SHA-256；缓存缺失时脚本会尝试自动执行 `wix extension add`（同样需要联网），校验失败则终止。**离线/CI**：在联网机器按上述命令准备 `tools\.tools\wix` 与 `.wix\extensions` 后把这两个被忽略的目录原样带到离线机器（或使用相同版本/哈希的 NuGet 缓存）即可；只做 Verify 不需要 WiX。`installer\Payload.wxi` 不再是仓库文件，每次打包由脚本按实际 payload 生成到 `artifacts\obj\installer\Payload.wxi` 并通过 `-i` 包含路径使用，不会弄脏被跟踪文件。**同一工作区同一时间只支持一个打包流程**（生成 include/临时输出约定在同一目录）：不要并发运行多个 `Package-HelloZip.ps1`/`Build-HelloZipInstallers.ps1`；当前版本 payload 清单已存在而生成 include 缺失时，`Test-InstallerScripts.ps1` 会直接失败而不是跳过（首次打包前、尚无清单的 Verify 才跳过该打包后检查）；`Verify -Clean` 会保留该生成 include，`Package` 会重新生成清单与 include。

发布流程与版本策略见 [docs/RELEASING.md](docs/RELEASING.md)，发布前人工验收按 [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) 执行。

打包完成后，在 `artifacts\package\` 中获取：

| 产物 | 用途 |
|---|---|
| `HelloZip-0.1.3-x64-portable.zip` | 解压即用；配置和密码本在程序旁 `data\profile.json`，适合便携/测试 |
| `HelloZip-0.1.3-x64.msi` | 每用户安装包（需系统已装 .NET 10 Desktop Runtime x64）；开始菜单快捷方式、经典右键菜单与文件关联能力；可原地升级 0.1.0–0.1.2 |
| `HelloZip-0.1.3-x64-setup.exe` | WiX Burn 引导安装器，内嵌同一 MSI |
| `HelloZip-0.1.3-x64-selfcontained.msi` | 每用户自包含安装包，内含 .NET 10 运行时，无需预装运行时 |
| `HelloZip-0.1.3-x64-selfcontained-setup.exe` | 自包含版的 WiX Burn 引导安装器，内嵌自包含 MSI |
| `HelloZip-0.1.3-x64-manifest.txt` / `HelloZip-0.1.3-x64-selfcontained-manifest.txt` | 两个安装器 payload 的文件清单（每个文件的 SHA-256） |
| `SHA256SUMS.txt` | Portable ZIP / 两个 MSI / 两个 Setup EXE / 两个安装清单的统一 SHA-256 汇总 |
| `SIGNING.txt` | 签名状态披露（已签名证书指纹或 `UNSIGNED` 说明） |
| `*.sha256` | 对应产物的单独 SHA-256 校验值（与 `SHA256SUMS.txt` 从最终字节同步生成） |

安装版默认安装到 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限。静默安装或自定义目录示例：

```powershell
msiexec /i HelloZip-0.1.3-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
# 目标机器未安装 .NET 10 Desktop Runtime 时，改用自包含安装版：
msiexec /i HelloZip-0.1.3-x64-selfcontained.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

便携版与框架依赖版直接解压/安装后运行 `HelloZip.exe`；自包含安装版自带 .NET 10 运行时（约 150 MB 展开体积，安装包更大），无需预先安装运行时。命令行工具 `hz.exe` 同时包含在每种形态中。

### 校验发布产物（SHA-256）

当前发布采用**未签名构建**（`SIGNING.txt` 标注 `UNSIGNED`），Windows SmartScreen 可能提示“未知发布者”。请只从官方 GitHub Release 下载，并用 `SHA256SUMS.txt`（或同目录的单个 `*.sha256`）核对下载文件：

```powershell
# 查看单个文件的 SHA-256
Get-FileHash .\HelloZip-0.1.3-x64-setup.exe -Algorithm SHA256

# 或使用 certutil
certutil -hashfile .\HelloZip-0.1.3-x64-setup.exe SHA256

# 批量核对 SHA256SUMS.txt 的全部 7 个条目（把它与下载的文件放在同一目录）
Get-Content .\SHA256SUMS.txt | ForEach-Object {
    $expected, $name = $_ -split '\s+', 2
    $actual = (Get-FileHash -LiteralPath $name.Trim() -Algorithm SHA256).Hash
    if ($actual -ne $expected) { "MISMATCH  $name" } else { "OK        $name" }
}
```

哈希用于确认文件与发布内容一致（防下载损坏或传输替换）；`SHA256SUMS.txt` 与产物发布在同一个 Release，因此它只能校验完整性，不能替代发布者身份证明，也无法防范 GitHub 账号或仓库本身被攻破。

> 框架依赖的便携版与标准安装版需要 **.NET 10 Desktop Runtime**（构建机已装 .NET 10 SDK 时可直接运行）；自包含安装版不依赖系统运行时。`tools\Verify-HelloZip.ps1` 同时支持 Windows PowerShell 5.1 与 PowerShell 7（`pwsh`）；x64 检查直接读取 EXE/DLL 的 PE Machine 头（`0x8664`）。
>
> 上述 MSI / Setup 由源码构建，默认**未做 Authenticode 代码签名**：`SIGNING.txt` 明确标注 `UNSIGNED`，并说明项目自有二进制、第三方 `7z` 文件、自包含运行时与容器本身均未被本构建签名。项目方可使用受信任证书签名：`tools\Package-HelloZip.ps1 -CertificateThumbprint <SHA-1> [-SignTool <signtool.exe>] [-TimestampServer <url>]`。启用签名后，便携 staging 与两个安装器 staging 都会在写清单前对同一批项目自有二进制执行 SHA-256 + 时间戳 Authenticode 签名：`HelloZip.exe`/`HelloZip.dll`/`HelloZip.Core.dll`/`hz.exe`/`hz.dll`/`HelloZip.Worker.exe`/`HelloZip.Worker.dll`/`engine\HelloZip.Engine.dll`，安装器 payload 另有 `shell\<version>\HelloZip.ShellExtension.dll`。`Build-HelloZipInstallers.ps1` 在构建 Burn **之前**签好临时 MSI，再把同一份已签 MSI 嵌入 Burn，最后对 Setup EXE 做 detach/reattach 签名；因此每个 Setup 内嵌的 MSI 与独立 MSI 字节相同，Package 不再二次修改已签 MSI。`SIGNING.txt` 逐项披露每个形态的已签与未签文件（第三方 `7z.dll`/`7z-official.dll`、`7z.sfx`/`7zCon.sfx` 与自包含运行时不在本证书签名范围；便携 ZIP、清单与校验文本本身不被 Authenticode 签名），随后从最终字节重算 `.sha256` 与 `SHA256SUMS.txt`。**签名校验默认要求每个签名都是 `Status=Valid`（受信任证书链、文件哈希匹配且证书在有效期内）；`HashMismatch`、`NotTrusted`、`Expired` 等非 Valid 状态一律失败。** 只有自签测试证书才可显式加 `-AllowUntrustedTestCertificate`（贯穿 Package/Build/Common），且仅接受 `NotTrusted`/`UnknownError`；此时 `SIGNING.txt` 首行标注 `SIGNED WITH UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE` 并明确写明未受信，**正常发布不得使用该开关**。**自签测试证书的完整签名管线（含时间戳与 Setup 内嵌 MSI 比对）已实跑演练；真实受信任证书的 `Status=Valid` 签名尚未实跑**。当前发布采用未签名路线：Release 页面与 `SIGNING.txt` 明确披露“未做 Authenticode 签名”，并公布 `SHA256SUMS.txt`；启用真实证书签名后必须按 `docs/RELEASING.md` 实跑并核对 `Status=Valid`。用户请只从官方 Release 页面下载，并先核对 SHA-256 哈希（见上文“校验发布产物（SHA-256）”，`SHA256SUMS.txt` 是统一汇总源）。

---

## 命令行 `hz.exe`

`hz.exe` 不依赖 WPF，可用于资源管理器外部、计划任务、批处理与 CI：

```powershell
# 查看归档内容（JSON 便于程序处理）
hz l archive.7z --json

# 测试完整性
hz t archive.7z

# 解压到指定目录（覆盖策略显式指定）
hz x archive.7z -o output_dir --overwrite

# 创建归档：支持 7z / zip / tar / wim 与单流格式（zstd/gzip/bzip2/xz/brotli/lz4/lz5/lizard）
hz a out.7z file1.txt dir1 -m ZSTD -l 3

# 单文件流格式；输出名以 .tar.<ext> 结尾时会生成真实 TAR 层
hz a backup.tar.zst data\ --format zstd -l 5

# 追加到已有归档（并发更新时冲突方会得到明确锁错误 0x80070020，重试即可）
hz a archive.7z newfile.txt --append

# 按索引删除 / 重命名归档条目（原子重写；加密归档校验密码）
hz d archive.7z 3 5
hz rn archive.7z 1 docs/readme.md

# 合并手工分卷（存在 .hz-parts.json 清单时校验卷数、长度与 SHA-256）
hz combine backup.bin.001 -o backup-restored.bin

# 静默/进度：--quiet 抑制成功状态与进度；--progress 向 stderr 输出进度（二者互斥）
hz a backup.7z data\ --quiet
hz x backup.7z -o restored --progress

# 文件哈希与格式查询
hz h file.bin --algo sha256
hz formats --json
```

统一退出码：`0` 成功 / `1` 操作或校验失败 / `2` 参数错误 / `3` 密码错误或取消。

**文本输出安全**：所有人类可读输出（`l` 列表、`h` 哈希、`a`/`x`/`d`/`rn`/`combine` 的成功状态、错误/用法/警告，以及 `diag`/`--version --verbose` 诊断）都会把文件名、路径与错误文本中的 C0/C1 控制字符、Unicode 格式字符（包括 U+202E 等双向覆盖、嵌入、隔离与标记）以及 U+2028/U+2029 转义为 `\xNN`/`\uNNNN`，避免终端/日志视觉欺骗与换行注入。`--json` 有意保留原始字符串值（合法 JSON 转义，不做上述可见转义），供程序按不可信数据处理。

**选项唯一性**：每个选项最多指定一次；短/长别名视为同一选项（如 `-o` 与 `--output`、`-p` 与 `--password`、`--lang zh` 与 `--lang=en`）。重复给出（含重复开关）按用法错误退出 `2`，不会静默采用最后一个值；`--` 之后的 token 一律视为路径，不再按选项解析。顶层 `help`（`-h`/`--help`/`help`）不接受额外参数；`--version`/`-v`/`version` 最多只能跟一次 `--verbose`（`hz --version --verbose` 仍有效）。因此 `hz --help --help`、`hz --version --verbose --verbose` 或 help/version 后跟未知参数都按用法错误退出 `2`，不会被静默忽略。

**密码输入安全**：除 `-p <pwd>` 外，`hz` 支持 `--password-stdin`（从标准输入读取一行密码并去除行尾换行）与环境变量 `HZ_PASSWORD`；优先级为 `-p` > `--password-stdin` > `HZ_PASSWORD`。密码不会回显到标准输出/错误，启动 `HelloZip.Worker.exe` 时会从子进程环境中移除 `HZ_PASSWORD`。示例：`Get-Content secret.txt | hz t archive.7z --password-stdin`。

**输出语言**：`--lang zh|en`（也可写作 `--lang=en`）选择 CLI 自身提示、帮助以及 Core/Worker 错误文案的语言（默认中文；`CoreText` 统一提供中英双语消息，并通过握手/`setLanguage` 同步到运行中的 Worker）；`--json` 输出结构与退出码语义不随语言变化。

**诊断信息**：`hz diag`（或 `hz --version --verbose`）输出版本、ABI、双后端路径与固定 SHA-256 匹配、运行时/OS；GUI 错误对话框与“选项 → 关于”提供“复制诊断信息”（已脱敏密码/令牌，附最近错误、Worker 重启次数与 stderr 尾部）。

`-f` 显式指定格式时必须与输出文件名承诺的格式一致（如 `-f zstd` 配 `.zst` 或 `.tar.zst`）；例如 `mismatch.tar.gz -f zstd` 会在写入前以退出码 `2` 拒绝，而不是生成扩展名与内容不符的文件。不认识的扩展名（如 `.bin`）不做推断，显式 `-f` 照常生效。

> 说明：部分只加密数据、不加密文件名的 7z 在密码错误或密文损坏时，底层都会报告同类 data error；这类格式下退出码 `3` 表示“密码缺失/错误、取消或无法解密数据”，与数据损坏无法总是区分。

---

## 质量验证

多轮审计与复审修复后的当前工作树已通过（测试数按执行计数；Engine 套件中同一原生测试会在 in-process 与 worker 两种模式各运行一次）：

| 检查 | 结果 |
|---|---|
| Clean 全量构建（Release） | 0 warnings / 0 errors |
| 自动化测试 | **317 passed / 0 failed**：Engine 148（66 in-process + 82 worker）/ Core 61 / App 78 / CLI 22 / ShellExtension 8（251 个用例，按执行计数） |
| Windows PowerShell 5.1 Verify | ALL PASS（含 WPF `--self-test` `status=OK`） |
| PowerShell 7 Verify | ALL PASS |
| 并发更新回归 | 32/32 并发 append 恰一方成功、一方明确 `0x80070020`，归档完整无残留（第二轮验证） |
| 第三轮定向复测 | 新增 FAT 回滚、Worker 独立心跳/响应排空、设置选择性保存、诊断脱敏、UI 导航/转发/选择键与发布脚本回归全部通过；link-escape / 既有硬链接 / 磁盘预算 PoC 全部被封堵，哈希向量 156/156 一致（见第三轮报告） |
| 模糊测试 | `--mode t` / `--mode l` / `--mode x` 各 504 个变异归档（默认 36/种子 × 14 种子），全部 0 异常；`hz t` 历史累计 1,960 |
| 静态分析 | 交付项目启用 .NET 分析器（`latest-recommended` + CA2000/CA2213/CA1001/CA5392）0 警告；原生 MSVC `/analyze` 0 警告（见 `docs/STATIC_ANALYSIS.md`） |
| 可复现构建 | 第二轮实测 `tools\Test-ReproducibleBuild.ps1` 12/12 `MATCH`；第三轮未重跑（非默认门禁，且会清理生成的打包 include，需随后重新执行 Package） |

测试覆盖包括：原生句柄相对 I/O（解压与创建/更新/分卷发布）与 junction/父目录替换攻击、路径保留名/ADS/Unicode 大小写、8.3 短名别名碰撞、TestOnly 树冲突、Smart Extract 目录穿越、归档临时发布与分卷强杀/取消、并发 append 更新锁、SFX 覆盖竞态、手工分卷清单与截断/损坏检测、Worker 长名响应与超限帧隔离、单实例管道 SID 校验、删除确认/部分失败刷新、流格式 tar 命名、UNC/映射盘/subst 复制、异步目录枚举/归档打开与过期结果丢弃、错误语义分类与结构化注册表结果，以及真实用户流程集成测试（打开→解压冲突/完成对话框/删除原包、启动与转发 `--open`（含无头主实例期间）、覆盖当前归档自动重开、仅大小写重命名、删除当前归档退出归档模式）、诊断信息脱敏与“更多”菜单/无障碍契约等。

可选复现模糊测试：先执行 Verify 构建 `hz.exe`，再运行 `python tools\fuzz_archives.py`（默认 `--mode t` 测 `hz t`；`--mode l` 测 `hz l --json` 并校验 JSON 输出；`--mode x` 测 `hz x --overwrite` 并强制限制解压目录大小/文件数/超时）。`HZ_FUZZ_PER_SEED` 控制每个种子变异数（默认 36），`HZ_FUZZ_SEED` 固定随机种子，`HZ_FUZZ_PASSWORD` 覆盖加密种子密码，`HZ_FUZZ_TIMEOUT`/`HZ_FUZZ_MAX_EXTRACT_BYTES`/`HZ_FUZZ_MAX_EXTRACT_FILES` 调整单例超时与解压上限。脚本默认在正常结束、失败或异常时删除自己的 `%TEMP%\hz-fuzz-*` 临时根；仅在排障时用 `HZ_FUZZ_KEEP=1` 保留（此时只输出 `KEEP_BASE=` 路径，不打印“removed”）。若默认清理后临时根仍存在，脚本打印 `ERROR: could not fully remove fuzz temp root ...` 并以退出码 `1` 结束（即使所有变异用例均无异常）。

### 静态分析与可复现构建

- **托管分析器**：非测试项目启用 `EnableNETAnalyzers=true`、`AnalysisLevel=latest-recommended`，并保留 `TreatWarningsAsErrors=true`；`.editorconfig` 额外启用 `CA2000`/`CA2213`/`CA1001`/`CA5392` 高价值规则，其余风格规则的关闭理由与修复记录见 [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md)。
- **原生分析**：发布前按 [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md) 的命令对 Engine/ShellExtension 运行 MSVC `/analyze`（`NativeRecommendedRules.ruleset`），当前实测 0 告警；该检查不加入默认 Verify 门禁。若同时存在大小写不同的代理变量（如 `HTTP_PROXY` 与 `http_proxy`），MSBuild 可能以 `MSB6001` 失败；按该文档与 `Verify-HelloZip.ps1` 的做法在子进程/当前会话先清除重复的代理键后再执行。
- **可复现构建**：运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1`，脚本会连续两次清理生成目录并重建 Engine/ShellExtension/Core/Worker/App/CLI，比较 12 个关键二进制的 SHA-256（本机实测全部 `MATCH`），日志写入 `artifacts\verify\reproducible-build.log`。该脚本不属于 Verify 默认门禁。

### 持续集成（CI）

`.github/workflows/verify.yml` 在 GitHub Actions（`windows-latest`）上运行：

- **push / pull_request**：`tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`（构建、静态检查与全部 317 项测试；WPF 自检在夜间任务执行），并上传 `artifacts/verify` 日志。
- **push / pull_request 的 `package` 任务**：沿用同一 `global.json` 与 MSVC 工具集选择步骤，联网安装固定版本 WiX `5.0.2` 及三个扩展，实跑 `tools\Package-HelloZip.ps1 -Clean`（完整 Clean Verify、自包含发布、两个变体的 MSI/Burn 构建、ICE 校验与 Burn 内嵌 MSI 字节一致性自检），随后再次运行 `tools\Test-InstallerScripts.ps1` 校验生成的 `artifacts\obj\installer\Payload.wxi` 与当前 payload 清单一致，并上传 `artifacts/package` 与 `artifacts/verify`。已在 GitHub 托管 runner 上实跑通过（verify 与 package 均 `success`，2026-12-27，run `52078251348`；runner 检测到 VS 18 并使用 `HZ_PLATFORM_TOOLSET=v145`）。
- **schedule（每日 03:17 UTC）/ 手动触发**：完整 `tools\Verify-HelloZip.ps1 -Clean`（含 WPF `--self-test` 与截图）以及 `python tools\fuzz_archives.py --mode t`、`--mode l` 与 `--mode x`（`HZ_FUZZ_PER_SEED=72`）。
- **工具链**：`global.json` 固定 .NET SDK；工作流按 runner 上是否存在 VS 18 自动设置 `HZ_PLATFORM_TOOLSET=v145` 或回退 `v143`。**Actions 供应链固定**：所有 job 的 `actions/checkout`、`setup-dotnet`、`setup-python`、`upload-artifact` 均锁定到经 `git ls-remote` 核对的 40 位 commit SHA（注释版本 `v4.4.0`/`v4.3.1`/`v5.6.0`/`v4.6.2`），`setup-python` 固定 Python `3.13`（不再用 `3.x`）；`.github/dependabot.yml` 每周检查 `github-actions` 更新。上述固定值已与上游标签核对，并随 verify/package 在 GitHub 托管 runner 上实跑通过；托管 runner 首次运行时暴露的两处测试时序问题（Worker 心跳/回调超时与提取提交竞态观察器）已修复，详见 [CHANGELOG.md](CHANGELOG.md)。
- **前提**：工作树中的全部源码与脚本（含此前未跟踪文件）需先提交到仓库，否则 CI 在 HEAD 上无法编译。

---

## 仓库结构

```text
HelloZip/
├─ Directory.Build.props             # 统一版本号与编译选项
├─ HelloZip.slnx                     # 解决方案
├─ build/                            # 共享 MSBuild 资产与目标
├─ docs/                             # 发布流程、验收记录、已知问题整改、架构路线图与README 截图
├─ installer/                        # WiX v5 安装包定义
├─ native/x64/                       # 双 7-Zip 原生内核与上游许可文本
├─ third_party/                      # 第三方组件许可文本
├─ src/
│  ├─ HelloZip.Engine/               # 纯 C ABI 双引擎路由包装层（C++）
│  ├─ HelloZip.ShellExtension/       # 资源管理器经典右键扩展 COM DLL
│  ├─ HelloZip.Core/                 # 核心业务、配置存储、DPAPI、I/O 边界与 Worker 协议
│  ├─ HelloZip.Worker/               # 隔离工作进程
│  ├─ HelloZip.Cli/                  # 独立命令行工具 hz.exe
│  └─ HelloZip/                      # WPF 桌面客户端
├─ tests/                            # Engine / Core / App / CLI / ShellExtension 测试套件
├─ tools/                            # 验证与打包脚本
├─ CHANGELOG.md                      # 更新日志（含多轮审计与修复摘要）
├─ CONTRIBUTING.md                   # 贡献指南（English: CONTRIBUTING.en.md）
├─ PROVENANCE.md                     # 工程来源与实现披露
└─ THIRD_PARTY_NOTICES.md            # 第三方组件许可说明
```

---

## 安全校验说明

- **引擎完整性**：原生加载器 [`engine_loader.cpp`](src/HelloZip.Engine/src/engine_loader.cpp) 强制校验 `native/x64/7z-official.dll`（7-Zip 26.06）与 `native/x64/7z.dll`（7-Zip ZS 26.05 · v1.5.7 R1）的固定 SHA-256，以防引擎被替换或降级。如果你自行替换 `7z.dll` 进行测试，需要同步更新哈希常量并重新编译 `HelloZip.Engine`。
- **不覆盖后来出现的目标**：解压仅在目标事先存在且用户/调用方明确选择覆盖时替换；检查之后才出现的同名文件在默认、跳过或重命名策略下都不会被覆盖（该条目安全失败）。显式覆盖可替换只读普通文件，但不会跟随符号链接。SFX、普通新建归档和分卷同样只在明确确认覆盖后才替换已存在的目标；分卷先写入临时卷，全部完成后才发布最终卷名。归档创建/覆盖/追加、删除/重命名重写与分卷发布的临时文件、最终改名、失败清理和更新锁都相对已校验的父目录/文件句柄完成（整条祖先链 pin 与重解析点校验保留为纵深防御）。
- **删除源文件**：压缩后删除源文件默认送入 Windows 回收站（设置“删除源文件时将其放入回收站”默认开启）；只有关闭该选项后才会永久删除，此时界面会明确标注并二次确认。追加到已有归档时不会删除源文件；删除失败或跳过时会如实提示，不会显示成功。
- **TAR 链接条目**：解压 TAR 时，符号链接与硬链接会还原为真实的 NTFS 重解析点/硬链接，创建过程仍走句柄相对 I/O（先写随机临时叶名，再经受保护父目录句柄改名发布，遵守覆盖/重命名策略）。符号链接目标会规范化并限制在解压根内：绝对路径、盘符/ADS 冒号、越界 `..`、指向自身及非法段一律明确失败，不会写出普通文本文件或越界链接；硬链接目标必须是解压根内已存在的普通文件（拒绝重解析点、目录与自引用），缺失或越界时明确失败而非生成空文件。没有 Developer Mode 或 `SeCreateSymbolicLinkPrivilege` 时创建符号链接会明确报错。创建归档时仍会跳过本机重解析点输入。
- **NTFS 8.3 别名与手工分卷**：提取时会记录本次已提交文件的真实句柄路径；**逻辑路径不同**的后续条目若通过 8.3 短名（含父目录别名）解析到同一对象，立即以 `ERROR_DUP_NAME` 失败，不会因覆盖策略而静默替换；同一逻辑路径的重复条目（如归档里 `a.txt` 出现两次）仍按 `--overwrite`/`--skip`/`--rename` 等覆盖策略正常处理。`hz t` 与目标目录无关，无法预测这类别名。SplitWindow 生成的分卷必须与 `.hz-parts.json` 清单一起保留；无清单的旧分卷仍可合并，但**包含多卷**且末卷恰好为标准卷长时因无法排除缺失尾卷而 fail-closed。CLI 的 `hz a` 拒绝输出与任一输入同路径（含别名），避免覆盖唯一源或把旧归档嵌进自身。
### 已知限制（Known limitations）

下表逐条记录限制、影响范围、当前缓解与决策（接受 / 缓解 / 修复中，括号内为对应任务卡）。历史审计与旧计划文档已在 0.1.0 发布前清理；当前状态以本文件、[CHANGELOG.md](CHANGELOG.md)、[docs/PRE_RELEASE_REVIEW.md](docs/PRE_RELEASE_REVIEW.md)、[docs/PRE_RELEASE_AUDIT_2026-12-27.md](docs/PRE_RELEASE_AUDIT_2026-12-27.md) 与 [docs/POST_FIX_REVIEW_2026-12-27.md](docs/POST_FIX_REVIEW_2026-12-27.md) 为准（最新主审报告优先）。

| 编号 | 限制 | 影响范围 | 当前缓解 | 决策 |
|---|---|---|---|---|
| L1 | 创建/更新/分卷发布已改为句柄相对（原路径解析限制） | 输出目录被并发替换为 junction/symlink 的 TOCTOU 暴露面 | 句柄相对临时文件/发布/清理 + 整条祖先链 pin + 重解析点校验 + 更新锁 | 已修复（A3） |
| L2 | 目录枚举、打开归档、读取条目列表在 UI 线程同步执行 | 大目录或慢共享下界面可能短暂假死 | 后台枚举/打开（`FileSystemListService`、`ArchiveSessionController` 异步入口）+ 请求版本取消、加载状态与过期结果丢弃；图标仅按需获取 | 已修复（A4、A5） |
| L3 | 哈希一致性校验为“大小 + 创建/修改时间”前后比对 | 无法检测保持大小且时间戳被回写的并发改写 | best-effort 比对；不强制独占打开（避免拒绝哈希正在使用的文件） | 接受（S1） |
| L4 | 原生导出函数异常边界；密码副本清零 | 低内存下 C++ 异常可能跨越 C ABI 边界；密码内存驻留 | 全部 `HZ_*` 导出加 try/catch 边界宏；密码副本由 RAII/析构清零（托管不可变 `string` 已在代码注释记录限制） | 已修复（A9） |
| L5 | TAR 符号链接创建受 Windows 权限约束（需 Developer Mode 或 `SeCreateSymbolicLinkPrivilege`）；创建归档时本机重解析点输入仍被跳过 | 无符号链接权限的环境无法还原符号链接；归档创建不记录本机链接 | 解压时创建真实符号链接/硬链接并严格限制目标在解压根内；无权限或目标非法时明确失败（不再静默写入目标文本或空文件）；硬链接目标缺失/越界明确失败 | 已修复（0.1.0） |
| L6 | `EnsureDirectoryRecursive` 为递归实现（仅用于用户提供的输出目录） | 极深路径理论上受栈深限制 | 深度受路径长度约束 | 接受（S1） |
| L7 | CLI 密码曾仅支持 `-p` 命令行明文 | 密码可能出现在进程参数/命令历史 | 新增 `--password-stdin` 与 `HZ_PASSWORD`（优先级 `-p` > stdin > 环境变量）；不回显密码，Worker 子进程环境移除 `HZ_PASSWORD`；`-p` 仍保留兼容 | 已缓解（U3） |
| L8 | 单实例命名管道可被同用户进程抢注 | 同用户信任域内的转发 DoS/冒充；非跨用户隔离边界 | 转发前校验服务端进程属于当前用户 SID | 接受（S1） |
| L9 | `TestOnly` / `hz t` 不做目标目录相关的 8.3 短名别名模拟 | `hz t` 无法预测别名碰撞 | 提取时按真实句柄路径动态拒绝重复对象 | 接受（S1） |
| L10 | CLI 退出码 3 对 `E_ACCESSDENIED` 仍依赖英文错误短语分类 | 原生错误文案变化可能影响分类 | 原生凭据失败返回 `HZ_E_CREDENTIAL_FAILURE`（`0x8007052E`）；`ErrorSemantics`/`HelloZipException.Category` 与 `CredentialErrors` 优先按 HRESULT 判定，英文短语仅兼容兜底 | 已修复（A7） |
| L11 | 第三方 `7z.dll` / `7z-official.dll` 仅做 SHA-256 固定与路由，未做源码/内存级审计；ZS 停留在 26.05 R1 | 上游组件缺陷依赖上游修复 | SHA-256 pin + 路由测试 + 文档 | 接受并跟踪供应链（S1） |
| L12 | 构建产物默认未签名；发布包需在最终提交后重建 | 用户无法验证发布者身份 | 打包生成 `SHA256SUMS.txt`、安装清单与 `SIGNING.txt`；可选 `-CertificateThumbprint` 签名（Burn 经 detach/reattach）；默认未签名并明确披露 | 修复/披露（R3 完成；P1 发布时执行） |
| L13 | 构建环境漂移（历史：无 CI / 无 `global.json` / WiX 未校验） | 打包前提不一致导致失败或产物不可复现 | `global.json` 固定 SDK；脚本校验 WiX 5.0.2 版本、NuGet 包哈希与三个扩展 DLL 的 SHA-256；README/RELEASING 给出联网安装/离线缓存步骤；CI 含 Verify、fuzz 与 `package` 实跑任务（已在 GitHub 托管 runner 实跑通过，run `52078251348`） | 已修复/CI 已验证（R1、R2、REL-06） |
| L14 | Explorer 右键菜单可见性与升级覆盖矩阵仍需人工确认 | 安装链路缺少全量桌面/版本矩阵实证 | `tools\Test-InstallFlow.ps1` 覆盖两变体的 MSI 安装→重装→卸载与 Burn 闭环（含安装后 `--self-test`）；0.1.3 记录含桌面右键菜单图标/“新建压缩包”实测（`artifacts\verify\manual-fix-2026-12-27\`）与 0.1.2→0.1.3 原地升级实测；更早版本组合与其他机器矩阵按发布验收人工确认 | 自动化通过；0.1.3 桌面菜单与相邻版本升级已实测，其余人工项待确认 |
| L15 | 巨型文件：原生已拆分为 `engine_extract.cpp` 1415 行、`engine_streams.cpp` 1145 行、`engine_compress.cpp` 1007 行等；`MainWindow` 4 个 partial 合计约 5290 行 | 单文件复杂度高 | A1/A2 原生按职责拆分；A6 抽出 `ArchiveSessionController`/`FileOperationService`/`NavigationService` 三个编排服务（MainWindow 合计约 5554 → 5290 行） | 已修复（A1、A2、A6） |
| L16 | App 套件仍以服务/选项/构造与流程集成测试为主，缺少真实鼠标键盘桌面交互自动化 | 极端 UI 交互回归保障有限 | App 78 项（含真实用户流程集成、归档前缀索引性能、审计整改交互回归与源码双语/无障碍约束扫描）+ WPF 自检工作流；桌面人工走查保留在发布验收 | 已缓解（Q2 完成） |
| L17 | fuzz 曾只覆盖 `hz t` | 列表/解压路径缺少模糊覆盖 | `fuzz_archives.py --mode t|x|l` 覆盖测试/列表/解压；`l` 校验 JSON 输出，`x` 强制限制目录大小、文件数与超时；CI 夜间运行 t、l 与 x | 已修复（Q1） |
| L18 | 桌面端键盘/读屏细节仍需持续人工检查 | 键盘/读屏体验提升空间 | 已补充可发现性工具栏文字、键盘焦点样式、密码按钮读屏名称与 `Alt+Left` 后退；WPF 自检覆盖无障碍契约 | 已修复（U1、U2） |
| L19 | CLI 输出曾仅中文 | 英文用户与脚本阅读不便 | 新增 `--lang zh|en`（默认 zh），CLI 提示与帮助双语；`--json` 与退出码语义不变 | 已修复（U4） |
| L20 | 外部编辑器/查看器打开归档条目仅操作临时副本、不回写 | 编辑结果不写回归档 | 已提示临时只读 | 接受（0.2+ 再评估回写） |
| L21 | 归档创建流 `OutFileStream::Open` 共享模式为 `FILE_SHARE_READ` | 创建临时/最终文件期间拒绝并发写 | 既有设计 | 接受（S1） |
| L22 | 强杀/掉电可能留下随机命名的 `.hz-tmp-*` / `.hz-vol-*` / `.hz-sfx-*` / `.hz-tar-*` / `.hz-merge-*` / `.hz-manifest-*.tmp` 以及 `hz-ext-*` / `hz-lnk-*` 临时叶；分卷发布窗口被强杀可能留下 `.002…N`（无 `.001`） | 残留临时/分卷文件，重试前需清理 | 非最终名；分卷先发 `.002…N` 最后 `.001` | 接受（S1） |
| L23 | `FileTreeCopier` 对超大文件树占用较多句柄与时间 | 超大目录复制耗时/句柄峰值 | 迭代遍历、跳过重解析点、支持取消 | 接受（S1） |
| L24 | 归档更新锁按绝对路径 sidecar 实现 | subst/8.3 别名可能不共享锁；真实远端 SMB/DFS/ReFS 锁语义未验证 | 整条祖先链 pin + 更新锁串行化 | 接受（S1） |
| L25 | Worker 出站队列与宿主未完成请求表仍无界（入站请求队列有界 256） | 极端并发下内存增长 | 主界面单一操作串行门；单用户本地进程 | 接受（S1） |
| L26 | Worker 启动握手（连接 + `hello` + `createEngine`）有 30 秒整体期限 | 极慢机器启动可能超时失败 | `StartupTimeout` 可测试调整 | 接受（S1） |
| L27 | 历史审计报告与旧计划文档（含根目录过程文件）曾造成仓库冗余与口径漂移 | 维护者与外部读者易被过时结论误导 | 0.1.0 发布前已清理全部历史过程文档；当前验收与整改证据见本文件、CHANGELOG 与 `docs/PRE_RELEASE_REVIEW.md` | 已修复 |
| L28 | 解压未设压缩比/单文件大小硬上限（仅有 500000 条目上限、起始可用空间磁盘预算、目录句柄 LRU 1024、Worker Job 内存上限） | 极端压缩炸弹仍可能耗尽磁盘/内存/时间 | 条目上限、磁盘预算、句柄 LRU 与 Job 内存上限（75% RAM，2–16 GiB） | 接受（S1） |

---

## 许可与致谢

- HelloZip 自有源码与资源基于 **[MIT License](LICENSE)** 开源（Copyright © 2026 太极 & CMOS4000）。
- 第三方组件与上游许可详情见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)；工程来源与实现披露见 [PROVENANCE.md](PROVENANCE.md)。
- 参与开发请查阅 [CONTRIBUTING.md](CONTRIBUTING.md)（[English](CONTRIBUTING.en.md)）。
- 本项目使用了 7-Zip（官方版与 ZS 分支）及其生态的开源组件，感谢上游作者与维护者。

> **LGPL 与用户替换权（待法务确认，非法律结论）**：官方与 ZS 的 7-Zip 主体按 LGPL 2.1-or-later 分发。当前加载器对 `7z.dll`/`7z-official.dll` 做 SHA-256 固定，用户替换库需要同步修改哈希并重新编译 Engine；该设计与 LGPL 2.1 §6 的“可替换库/重链接”要求是否一致尚无定论，**开发者/用户替换机制待定**（本轮未改动加载器安全 pin）。随包 `licenses/` 提供的是上游合并通知文本，不是 GNU LGPL 全文，也未逐一列出 zstd/Brotli/LZ4 等分组件许可；完整许可正文与源码对应方式以 7-Zip / 7-Zip ZS 官方发布物为准。详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 [PROVENANCE.md](PROVENANCE.md)；在取得法务书面结论并补齐材料前，不声称许可已完全核实。

---

<p align="center"><sub>HelloZip · 让压缩与解压既简单又安心</sub></p>
