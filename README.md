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

> **版本说明**：当前版本号为 `0.2.2`，本地已构建并校验全部发布产物（尚未推送远端；最新已推送版本见 [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest)），采用**未签名 + `SHA256SUMS.txt` 哈希披露**路线（见“[校验发布产物（SHA-256）](#校验发布产物sha-256)”）。完整变更见 [CHANGELOG.md](CHANGELOG.md)，发布流程与后续路线见 [docs/RELEASING.md](docs/RELEASING.md) 与 [docs/ROADMAP.md](docs/ROADMAP.md)。

---

## 核心特性

- **双引擎、全格式覆盖**：官方 **7-Zip 26.06** 负责标准格式，并独占处理全部 LZX 格式（CAB、CHM、HXS/LIT、WIM/SWM/ESD/PPKG 等）；**7-Zip ZS 26.05 · v1.5.7 R1** 提供 Zstd / Brotli / LZ4 / LZ5 / Lizard 等扩展编解码器，且不参与任何 LZX 解码。合计支持 **65 种格式 / 36 种编解码器**。
- **进程隔离**：GUI 与 CLI 都通过独立的 `HelloZip.Worker.exe`（命名管道 + Job Object 限制）调用原生引擎，恶意归档或原生异常不会直接拖垮主界面进程。
- **简洁的 WPF 界面**：卡片化设置、即时生效、中英文双语、29 种分格式归档图标、自定义字体与 CJK 回退链，只保留实用操作。
- **完整的日常工具**：智能解压策略、DPAPI 加密密码本、SFX 自解压包（随包提供官方 `7z.sfx` / `7zCon.sfx`）、分卷创建与合并、TAR 符号链接/硬链接安全还原、多算法文件哈希（CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64，大文件单遍读取并行计算并显示进度）、Zone.Identifier 标记传播、虚拟拖出解压。
- **便携与安装形态**：安装版（MSI / Setup EXE）为每用户安装（默认 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限），另提供内含 .NET 10 运行时的自包含安装版；便携版（ZIP）含 `portable.mode`，设置与密码本保存在程序旁的 `data\profile.json`，不读写注册表。
- **命令行 `hz.exe`**：零 WPF 依赖，支持列表/测试/解压/创建/追加/按索引删除与重命名/合并分卷/哈希/格式查询，统一退出码，支持 `--quiet`、`--progress`、`--lang zh|en`。
- **可验证的构建与测试**：一条 `tools\Verify-HelloZip.ps1 -Clean` 完成全量构建、脚本检查、405 项自动化测试通过（Engine 174 / Core 66 / App 120 / CLI 36 / ShellExtension 9；Engine 另 2 条 Flaky 定时用例按设计由日常门禁跳过，`--include-flaky` 保留独立回归）与 WPF 自检；三模式（`t`/`l`/`x`）各 504 例模糊测试 0 异常。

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

HelloZip 在处理不可信归档和本地并发操作时采用“默认安全”的边界：

- **归档路径白名单**：提取、重命名与校验共用同一套规则，拒绝 `..`、绝对路径/盘符/UNC、尾点或尾空格、Windows 保留设备名、ADS、通配符与控制字符，并检查文件/子项树冲突；NTFS 8.3 短名别名碰撞按真实句柄路径拒绝。
- **Smart Extract 防目录穿越**：由归档名派生的子目录先做文件名校验和根目录包含性检查，非法目标直接报错。
- **句柄相对的原生 I/O**：解压、归档创建/覆盖/追加、删除/重命名重写及分卷发布统一使用句柄相对模型（逐级校验目录句柄、拒绝 junction/symbolic link，临时文件与最终改名基于父句柄），并对目录祖先链做固定与重解析点校验。
- **不覆盖“后来出现”的文件**：只有目标事先存在且明确授权覆盖时才替换；检查之后才出现的同名文件在默认、跳过、重命名策略下都安全失败；显式覆盖只读普通文件不跟随符号链接。
- **原子发布与更新串行化**：归档先写唯一临时文件再发布；SFX 与分卷在完整生成后发布（分卷先 `.002…N` 后 `.001`）；同一归档的更新经跨进程锁串行化，冲突返回 `0x80070020`；手工分卷带 `.hz-parts.json` 清单校验。
- **落盘语义**：归档创建/更新/分卷/SFX/合并发布前执行落盘刷新；解压完成的小文件不再逐文件强制 Flush（断电后刚解压的文件可能未完全落盘，重新解压即可恢复）。
- **源文件默认送回收站**：压缩后删除源文件默认进入 Windows 回收站，关闭该选项后需二次确认；追加到已有归档时不删除源文件。
- **密码与隐私**：密码本使用 Windows DPAPI（CurrentUser）保护；密码输入框保持掩码；便携模式不写注册表；单实例转发前校验管道服务端属于当前用户 SID。
- **完整性与构建校验**：原生加载器固定校验两份 7z 后端 DLL 的 SHA-256；`Verify-HelloZip.ps1` 检查 PE x64 头、payload 白名单、WPF 自检与 MSI/Burn 打包一致性；托管项目启用 `Deterministic=true`、`ContinuousIntegrationBuild=true`、`PathMap` 与分析器（Release 不嵌入 PDB 路径），原生代码启用 `/Brepro` 与 `/PDBALTPATH:%_PDB%`，跨检出路径构建保持可复现。

更完整的边界说明与已知限制见[安全校验说明](#安全校验说明)、[CHANGELOG.md](CHANGELOG.md) 与 [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md)。

---

## 从源码构建

GitHub Releases 提供预构建安装包（当前源码版本 `v0.2.2`，未签名，发布说明附 SHA-256 校验方法）；也可以按以下步骤从源码构建。需要：

- Windows 10/11 x64（Windows PowerShell 5.1 或 PowerShell 7）
- .NET SDK `11.0.101`（由 `global.json` 固定；项目目标框架为 `net10.0-windows`，运行需要 .NET 10 Desktop Runtime）
- Visual Studio 18 / Build Tools（MSVC `PlatformToolset v145`，C++20 x64）与 Windows SDK `10.0.26100.0`；只有 VS 2022 工具集时可设 `HZ_PLATFORM_TOOLSET=v143`
- WiX Toolset `5.0.2` 与 `WixToolset.UI` / `WixToolset.Netfx` / `WixToolset.BootstrapperApplications` 扩展 `5.0.2`（仅生成 MSI / Burn Setup 时需要，脚本会校验版本、NuGet 哈希与扩展 DLL 哈希）
- Python 3（仅 `tools\fuzz_archives.py` 模糊测试需要）

```powershell
# 1) 脚本、WiX XML、路径安全与扩展名/CLSID 一致性检查
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# 2) 全量构建、静态检查、自动化测试与隔离 WPF 自检
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# 3) 一键验证并打包 Portable ZIP + 框架依赖版/自包含版 MSI 与 Burn Setup 到 artifacts\package\
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

干净检出首次打包前需联网安装固定版本 WiX 到仓库本地缓存（`tools\.tools\wix` 与 `.wix\extensions` 已被忽略；离线环境可整体拷贝这两个目录）：

```powershell
dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2
```

`installer\Payload.wxi` 由打包脚本按实际 payload 生成到 `artifacts\obj\installer\`，不污染被跟踪文件；同一工作区同一时间只支持一个打包流程。发布流程与验收项见 [docs/RELEASING.md](docs/RELEASING.md) 与 [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md)。

打包完成后，在 `artifacts\package\` 中获取：

| 产物 | 用途 |
|---|---|
| `HelloZip-0.2.2-x64-portable.zip` | 解压即用；设置与密码本在程序旁 `data\profile.json` |
| `HelloZip-0.2.2-x64.msi`、`HelloZip-0.2.2-x64-setup.exe` | 每用户安装包（需 .NET 10 Desktop Runtime x64）及其 Burn 引导安装器 |
| `HelloZip-0.2.2-x64-selfcontained.msi`、`HelloZip-0.2.2-x64-selfcontained-setup.exe` | 内含 .NET 10 运行时的自包含安装包及引导安装器 |
| `HelloZip-0.2.2-x64-manifest.txt`、`HelloZip-0.2.2-x64-selfcontained-manifest.txt` | 两个安装器 payload 的文件清单（逐文件 SHA-256） |
| `SHA256SUMS.txt` / `SIGNING.txt` / `*.sha256` | 统一校验和汇总、签名状态披露与单文件校验值 |

安装版默认安装到 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限；静默安装示例：

```powershell
msiexec /i HelloZip-0.2.2-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
# 目标机器未安装 .NET 10 Desktop Runtime 时改用自包含安装版：
msiexec /i HelloZip-0.2.2-x64-selfcontained.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

### 校验发布产物（SHA-256）

当前发布采用**未签名构建**（`SIGNING.txt` 标注 `UNSIGNED`），Windows SmartScreen 可能提示“未知发布者”。请只从官方 GitHub Release 下载，并用 `SHA256SUMS.txt`（或同目录的单个 `*.sha256`）核对下载文件：

```powershell
# 查看单个文件的 SHA-256
Get-FileHash .\HelloZip-0.2.2-x64-setup.exe -Algorithm SHA256

# 或使用 certutil
certutil -hashfile .\HelloZip-0.2.2-x64-setup.exe SHA256

# 批量核对 SHA256SUMS.txt 的全部 7 个条目（把它与下载的文件放在同一目录）
Get-Content .\SHA256SUMS.txt | ForEach-Object {
    $expected, $name = $_ -split '\s+', 2
    $actual = (Get-FileHash -LiteralPath $name.Trim() -Algorithm SHA256).Hash
    if ($actual -ne $expected) { "MISMATCH  $name" } else { "OK        $name" }
}
```

哈希用于确认文件与发布内容一致（防下载损坏或传输替换）；`SHA256SUMS.txt` 与产物发布在同一 Release，只能校验完整性，不能替代发布者身份证明，也无法防范 GitHub 账号或仓库本身被攻破。维护者可使用受信任证书签名：`tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <SHA-1> -TimestampServer <url>`（默认要求受信任 `Valid` 签名；`-AllowUntrustedTestCertificate` 仅用于自签测试，其产物不得发布）。

---

## 命令行 `hz.exe`

`hz.exe` 不依赖 WPF，可用于脚本、计划任务、批处理与 CI：

```powershell
hz l archive.7z --json                 # 列出内容（JSON）
hz t archive.7z                        # 测试完整性
hz x archive.7z -o output_dir --overwrite
hz a out.7z file1.txt dir1 -m ZSTD -l 3
hz a backup.tar.zst data\ --format zstd -l 5   # 单流格式；.tar.<ext> 生成真实 TAR 层
hz a archive.7z newfile.txt --append   # 追加（并发冲突返回锁错误 0x80070020，可重试）
hz d archive.7z 3 5                    # 按索引删除
hz rn archive.7z 1 docs/readme.md      # 按索引重命名
hz combine backup.bin.001 -o backup-restored.bin
hz h file.bin --algo sha256            # 文件哈希
hz formats --json                      # 格式/编解码器查询
```

统一退出码：`0` 成功 / `1` 操作或校验失败 / `2` 参数错误 / `3` 密码错误或取消。

- **输出与参数安全**：人类可读输出会转义控制字符、Unicode 双向/格式字符与 U+2028/U+2029（`--json` 保留原始字符串值）；每个选项最多指定一次，`--` 之后一律视为路径；`-f` 必须与输出扩展名承诺的格式一致。
- **密码输入**：支持 `-p <pwd>`、`--password-stdin`（从 stdin 读一行）与 `HZ_PASSWORD`（优先级 `-p` > stdin > 环境变量）；密码不回显，Worker 子进程环境会移除 `HZ_PASSWORD`。
- **语言与诊断**：`--lang zh|en` 切换提示与错误语言；`hz diag`（或 `--version --verbose`）输出版本、ABI、后端路径与固定哈希匹配；GUI 提供“复制诊断信息”（已脱敏）。
- **说明**：部分仅加密数据的 7z 在密码错误或密文损坏时底层都报告 data error，退出码 `3` 无法总是区分两者。

---

## 质量验证

- **自动化测试**：`tools\Verify-HelloZip.ps1 -Clean`（含可见 WPF 自检）全绿——Engine **174**（in-process + worker；另 2 条 R8-D3 标记的 Flaky 定时用例按设计由日常门禁跳过，`--include-flaky` 独立回归保留）/ Core **66** / App **120** / CLI **36** / ShellExtension **9** = **405 passed / 0 failed**，0 警告 0 错误，WPF 自检 `status=OK`（65 格式 / 36 编解码器）。
- **安装流程**：0.2.0 验收时 `tools\Test-InstallFlow.ps1` 曾在自主卸载后的环境完成两变体 MSI/Burn 安装→同版本重装→卸载，**460 checks PASS**；0.2.1 的真实安装/卸载尚未执行，发布前需按 [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) 在真实用户配置实跑（见 [docs/RELEASE_RECORD_0.2.1.md](docs/RELEASE_RECORD_0.2.1.md)）。
- **模糊测试**：`python tools\fuzz_archives.py --mode t|l|x` 各 504 个变异归档，`anomalies=0`；支持 `HZ_FUZZ_PER_SEED`、`HZ_FUZZ_SEED`、`HZ_FUZZ_PASSWORD`、`HZ_FUZZ_TIMEOUT` 等调节；默认自动清理临时根（`HZ_FUZZ_KEEP=1` 保留排障）。
- **静态分析与可复现性**：交付项目启用 .NET 分析器（`latest-recommended` + CA2000/CA2213/CA1001/CA5392）0 警告，原生 Engine/ShellExtension MSVC `/analyze` 0 警告，详见 [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md)；性能基线见 [docs/PERFORMANCE.md](docs/PERFORMANCE.md)。
- **持续集成**：`.github/workflows/verify.yml` 在 `windows-latest` 上运行 `verify`（`Verify -Clean -SkipWpfSmoke`）、`package`（真实打包并复核 `Payload.wxi`）与每日 `nightly`（含 WPF 自检与扩展 fuzz）；Actions 全部固定 commit SHA，`.github/dependabot.yml` 每周检查更新。`verify` 与 `package` 已在托管 runner 实跑通过（2026-12-27，run `52082836048`）。

历史审计、整改与逐项验证记录见 [CHANGELOG.md](CHANGELOG.md) 与 `docs/archive/` 下的各轮报告。

---

## 仓库结构

```text
HelloZip/
├─ Directory.Build.props             # 统一版本号与编译选项
├─ HelloZip.slnx                     # 解决方案
├─ build/                            # 共享 MSBuild 资产与目标
├─ docs/                             # 发布流程、验收、性能与 UI 设计；archive/ 归档历史审计与旧路线图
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
├─ tools/                            # 验证、安装流程测试与打包脚本
├─ CHANGELOG.md / CONTRIBUTING*.md   # 更新日志与贡献指南
└─ PROVENANCE.md / THIRD_PARTY_NOTICES.md
```

---

## 安全校验说明

- **引擎完整性**：原生加载器 [`engine_loader.cpp`](src/HelloZip.Engine/src/engine_loader.cpp) 强制校验 `native/x64/7z-official.dll`（7-Zip 26.06）与 `native/x64/7z.dll`（7-Zip ZS 26.05 · v1.5.7 R1）的固定 SHA-256；自行替换 DLL 需同步更新哈希并重新编译 Engine。
- **不覆盖后来出现的目标**：解压仅在目标事先存在且明确授权覆盖时替换；检查之后出现的同名文件在默认/跳过/重命名策略下都会安全失败。创建/更新/分卷发布同样只在明确确认覆盖时替换；失败清理与更新锁均基于已校验的父句柄。显式覆盖只读普通文件会清除只读位，但不跟随符号链接。
- **TAR 链接条目**：符号链接/硬链接还原为真实 NTFS 重解析点/硬链接，目标规范化并限制在解压根内（拒绝绝对路径、盘符/ADS 冒号、越界 `..`、自引用与非法段）；缺少符号链接权限时明确报错；创建归档时仍跳过本机重解析点输入。
- **8.3 别名与分卷**：提取时按真实句柄路径拒绝不同逻辑路径指向同一对象（`ERROR_DUP_NAME`），同一逻辑路径的重复条目仍按覆盖策略处理；`hz t` 与目标目录无关，无法预测别名。手工分卷需保留 `.hz-parts.json` 清单；无清单多卷且末卷恰为标准卷长时 fail-closed。`hz a` 拒绝输出与任一输入同路径（含别名）。

### 已知限制（Known limitations）

- **未签名构建**：发布产物默认未做 Authenticode 签名，`SIGNING.txt`/Release 说明披露并公布 `SHA256SUMS.txt`；无证书时不提供发布者身份保证。
- **0.2.1 实机验收状态**：R7-G1 实机验收 **FAIL**（D-1 `%TEMP%` 光标崩溃、D-2 密码显隐焦点、D-3 32pt 主窗崩溃、D-4 32pt `HashWindow` 塌陷、D-5 32pt `CreateArchiveWindow` 裁切重叠）；R8-D1/D2/D4/D5 已修复，但 **R8-G1 整轮复验尚未执行**，**6–32pt 全窗口（含 `SettingsWindow`/`PasswordBookWindow`）无截断/无重叠仍未达成**。真实读屏（Narrator/NVDA）、混合 DPI/真实拔屏、真实安装/卸载、受信任证书签名及 [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) 中的多项人工确认尚未执行，详见 [docs/RELEASE_RECORD_0.2.1.md](docs/RELEASE_RECORD_0.2.1.md)，发布前须补齐。
- **哈希一致性**：前后比对大小与创建/修改时间（best-effort，不强制独占打开），无法检测保持大小且回写时间戳的并发改写。
- **TAR 符号链接**：创建符号链接依赖 Windows Developer Mode 或 `SeCreateSymbolicLinkPrivilege`；创建归档不记录本机链接。
- **`hz t` 与 8.3 别名**：`TestOnly`/`hz t` 不做目标目录相关的 8.3 短名别名模拟。
- **单实例管道**：同用户进程可抢注命名管道（仅校验服务端属于当前用户 SID，属同用户信任域边界）。
- **更新锁**：按绝对路径 sidecar 实现，subst/8.3 别名可能不共享锁；真实远端 SMB/DFS/ReFS 锁语义未验证。
- **临时文件残留**：强杀或掉电可能留下 `.hz-tmp-*` / `.hz-vol-*` / `hz-ext-*` 等非最终名或缺少 `.001` 的分卷 `.002…N`，重试前需清理。
- **资源上限**：解压有 500,000 条目上限、起始可用空间磁盘预算、目录句柄 LRU 1024 与 Worker Job 内存上限（75% RAM，2–16 GiB），但未设压缩比/单文件大小硬上限；Worker 出站队列与宿主未完成请求表无界；启动握手 30 秒整体期限。
- **外部编辑**：外部编辑器/查看器仅操作临时副本，不回写归档。
- **桌面矩阵**：右键菜单在更多 Windows 版本/高 DPI/多显示器下的可见性与安装版 GUI 仍需人工按系统环境确认；App/Engine 测试覆盖服务、流程集成与静态契约，未覆盖真实鼠标键盘自动化。
- **第三方引擎**：`7z.dll`/`7z-official.dll` 仅做 SHA-256 固定与路由，未做源码/内存级审计；ZS 停留在 26.05 R1。
- **历史文档**：仓库 `docs/archive/` 保留多轮审计/整改过程记录，其中数字与哈希对应当时快照；当前状态以本文件与 [CHANGELOG.md](CHANGELOG.md) 为准。

---

## 许可与致谢

- HelloZip 自有源码与资源基于 **[MIT License](LICENSE)** 开源（Copyright © 2026 太极 & CMOS4000）。
- 第三方组件与上游许可见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)；工程来源与实现披露见 [PROVENANCE.md](PROVENANCE.md)；UI 设计约定见 [docs/UI_DESIGN_SYSTEM.md](docs/UI_DESIGN_SYSTEM.md)。
- 参与开发请查阅 [CONTRIBUTING.md](CONTRIBUTING.md)（[English](CONTRIBUTING.en.md)）。
- 感谢 7-Zip（官方与 ZS 分支）及其生态开源组件的作者与维护者。

> **LGPL 与用户替换权（待法务确认，非法律结论）**：官方与 ZS 的 7-Zip 主体按 LGPL 2.1-or-later 分发。加载器对 `7z.dll`/`7z-official.dll` 做 SHA-256 固定，用户替换库需同步修改哈希并重新编译 Engine，该设计与 LGPL 2.1 §6“可替换库/重链接”要求是否一致尚无定论；随包 `licenses/` 提供上游合并通知文本而非 GNU LGPL 全文，也未逐一列出 zstd/Brotli/LZ4 等分组件许可。在取得法务书面结论并补齐材料前，不声称许可已完全核实。详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 [PROVENANCE.md](PROVENANCE.md)。

---

<p align="center"><sub>HelloZip · 让压缩与解压既简单又安心</sub></p>
