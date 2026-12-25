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

> **版本说明**：当前版本号为 `0.0.1`。`main` 分支已包含两轮独立安全审计与修复（见 [CHANGELOG.md](CHANGELOG.md)）。目前 GitHub 上**尚未发布 Release 二进制**，请按[从源码构建](#从源码构建)生成并运行最新修复版；后续发布 Release 后会在此更新下载说明。

---

## 核心特性

- **双引擎、全格式覆盖**：官方 **7-Zip 26.06** 负责标准格式及 CAB/LZX 等场景；**7-Zip ZS 26.05 · v1.5.7 R1** 提供 Zstd / Brotli / LZ4 / LZ5 / Lizard 等扩展编解码器。合计支持 **65 种格式 / 36 种编解码器**。
- **进程隔离**：GUI 与 CLI 都通过独立的 `HelloZip.Worker.exe`（命名管道 + Job Object 限制）调用原生引擎，恶意归档或原生异常不会直接拖垮主界面进程。
- **简洁的 WPF 界面**：卡片化设置、即时生效、中英文双语、29 种分格式归档图标、自定义字体与 CJK 回退链。保留常用操作，去掉不必要的配置负担。
- **完整的日常工具**：智能解压策略、DPAPI 加密密码本、SFX 自解压包生成、分卷创建与合并、文件哈希校验（CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64）、Zone.Identifier 标记传播、虚拟拖出解压。
- **便携与安装两种形态**：安装版（MSI / Setup EXE）为每用户安装，默认 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限；便携版（ZIP）内含 `portable.mode`，设置与密码本保存在程序旁的 `data\profile.json`，不读写系统注册表。
- **命令行 `hz.exe`**：零 WPF 依赖，适合脚本、批处理与自动化流水线；支持列出、测试、解压、创建/追加、哈希与格式查询，统一退出码。
- **可验证的构建与测试**：`tools\Verify-HelloZip.ps1` 一条命令完成全量构建、脚本检查、自动化测试、WPF 自检；当前包含 **212 项自动化测试**（Engine 114 / Core 39 / App 34 / CLI 16 / ShellExtension 9）与 504 个变异归档模糊测试。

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

- **归档路径白名单**：提取、重命名与校验共用同一套规则，拒绝 `..`、绝对路径/盘符/UNC、尾点或尾空格、Windows 保留设备名（`CON`、`NUL`、`COM1` 等）、替代数据流（ADS）、通配符与控制字符；并检查文件/子项树冲突。
- **Smart Extract 防目录穿越**：由归档名派生的子目录先做文件名校验和根目录包含性检查（例如 `...zip` 派生的 `..` 回退为 `Extracted`），非法目标直接报错而不是继续写入。
- **句柄相对的原生 I/O**：提取时的目录创建、临时文件写入、最终改名、属性/时间戳写回都基于已校验的目录句柄（`NtCreateFile` / `NtSetInformationFile` + `RootDirectory`），目录被并发替换为 junction/symbolic link 时在写入前失败。
- **不覆盖“后来出现”的文件**：解压只在目标事先存在且明确选择覆盖时才替换；默认、跳过、重命名策略以及并发提取不会覆盖存在性检查之后出现的同名文件。显式覆盖只读普通文件会通过句柄相对方式清除只读位，不跟随符号链接。
- **原子发布与更新串行化**：归档先写入唯一临时文件再发布；SFX、分卷同样只在完整生成后发布，分卷先发布 `.002…N`、最后发布 `.001`。对同一归档的 append / overwrite / rename / delete 通过跨进程更新锁串行化，冲突明确返回 `0x80070020`，强杀后由操作系统自动释放锁。
- **源文件默认送回收站**：压缩后删除源文件默认进入 Windows 回收站；只有关闭该选项后才永久删除，并在创建前再次确认。删除失败或跳过会逐项提示，不会伪报成功；追加到已有归档时不会删除源文件。
- **密码与隐私**：密码本使用 Windows DPAPI（CurrentUser）保护；密码输入框保持掩码；便携模式不写注册表。单实例转发前校验管道服务端进程属于当前用户 SID，避免向抢注管道泄露参数。
- **完整性与可复现构建**：原生加载器固定校验两份 7z 后端 DLL 的 SHA-256；`Verify-HelloZip.ps1` 同时检查 PE x64 头、payload 白名单、WPF 自检、MSI/Burn 打包一致性。

更完整的边界说明与已知限制见[安全校验说明](#安全校验说明)与 [CHANGELOG.md](CHANGELOG.md)。

---

## 从源码构建

当前 GitHub 上尚无 Release 二进制，请按以下步骤构建。需要：

- Windows 10/11 x64（Windows PowerShell 5.1 或 PowerShell 7）
- .NET 10 SDK
- Visual Studio / Build Tools（MSVC v14.x，C++20 x64 桌面开发工具链）
- WiX Toolset v5（仅生成 MSI / Burn Setup 时需要）

```powershell
# 1) 脚本、WiX XML、路径安全与扩展名/CLSID 一致性检查
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# 2) 全量构建、静态检查、自动化测试与隔离 WPF 自检（推荐先跑）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# 3) 一键验证并打包 Portable ZIP + MSI + Burn Setup 到 artifacts\package\
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

打包完成后，在 `artifacts\package\` 中获取：

| 产物 | 用途 |
|---|---|
| `HelloZip-0.0.1-x64-portable.zip` | 解压即用；配置和密码本在程序旁 `data\profile.json`，适合便携/测试 |
| `HelloZip-0.0.1-x64.msi` | 每用户安装包；开始菜单快捷方式、经典右键菜单与文件关联能力 |
| `HelloZip-0.0.1-x64-setup.exe` | WiX Burn 引导安装器，内嵌同一 MSI |
| `*.sha256` | 对应产物的 SHA-256 校验值 |

安装版默认安装到 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限。静默安装或自定义目录示例：

```powershell
msiexec /i HelloZip-0.0.1-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

便携版直接解压 ZIP 并运行 `HelloZip.exe`；命令行工具 `hz.exe` 同时包含在便携包中。

> 运行环境需要 **.NET 10 Desktop Runtime**（构建机已装 .NET 10 SDK 时可直接运行）。`tools\Verify-HelloZip.ps1` 同时支持 Windows PowerShell 5.1 与 PowerShell 7（`pwsh`）；x64 检查直接读取 EXE/DLL 的 PE Machine 头（`0x8664`）。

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

# 文件哈希与格式查询
hz h file.bin --algo sha256
hz formats --json
```

统一退出码：`0` 成功 / `1` 操作或校验失败 / `2` 参数错误 / `3` 密码错误或取消。

> 说明：部分只加密数据、不加密文件名的 7z 在密码错误或密文损坏时，底层都会报告同类 data error；这类格式下退出码 `3` 表示“密码缺失/错误、取消或无法解密数据”，与数据损坏无法总是区分。

---

## 质量验证

两轮审计修复后的当前工作树已通过：

| 检查 | 结果 |
|---|---|
| Clean 全量构建（Release） | 0 warnings / 0 errors |
| 自动化测试 | **212 passed / 0 failed**：Engine 114（52 in-process + 62 worker）/ Core 39 / App 34 / CLI 16 / ShellExtension 9 |
| Windows PowerShell 5.1 Verify | ALL PASS（含 WPF `--self-test` `status=OK`） |
| PowerShell 7 Verify | ALL PASS |
| 并发更新回归 | 32/32 并发 append 恰一方成功、一方明确 `0x80070020`，归档完整无残留 |
| 独立红队复测 | Core/Worker 247 PASS、原生探针全过、发布包/引擎/MSI File 表/Setup 内嵌 MSI 逐字节一致 |
| 模糊测试 | 504 个变异归档，0 异常 |

测试覆盖包括：原生句柄相对 I/O 与 junction 攻击、路径保留名/ADS/Unicode 大小写、Smart Extract 目录穿越、归档临时发布与分卷强杀、并发 append 更新锁、SFX 覆盖竞态、Worker 长名响应与超限帧隔离、单实例管道 SID 校验、删除确认/部分失败刷新、流格式 tar 命名、UNC/映射盘/subst 复制等。

---

## 仓库结构

```text
HelloZip/
├─ Directory.Build.props             # 统一版本号与编译选项
├─ HelloZip.slnx                     # 解决方案
├─ build/                            # 共享 MSBuild 资产与目标
├─ docs/screenshots/                 # README 界面截图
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
├─ CHANGELOG.md                      # 更新日志（含两轮审计修复摘要）
├─ CONTRIBUTING.md                   # 贡献指南（English: CONTRIBUTING.en.md）
├─ PROVENANCE.md                     # 工程来源与实现披露
└─ THIRD_PARTY_NOTICES.md            # 第三方组件许可说明
```

---

## 安全校验说明

- **引擎完整性**：原生加载器 [`engine_loader.cpp`](src/HelloZip.Engine/src/engine_loader.cpp) 强制校验 `native/x64/7z-official.dll`（7-Zip 26.06）与 `native/x64/7z.dll`（7-Zip ZS 26.05 · v1.5.7 R1）的固定 SHA-256，以防引擎被替换或降级。如果你自行替换 `7z.dll` 进行测试，需要同步更新哈希常量并重新编译 `HelloZip.Engine`。
- **不覆盖后来出现的目标**：解压仅在目标事先存在且用户/调用方明确选择覆盖时替换；检查之后才出现的同名文件在默认、跳过或重命名策略下都不会被覆盖（该条目安全失败）。显式覆盖可替换只读普通文件，但不会跟随符号链接。SFX、普通新建归档和分卷同样只在明确确认覆盖后才替换已存在的目标；分卷先写入临时卷，全部完成后才发布最终卷名。
- **删除源文件**：压缩后删除源文件默认送入 Windows 回收站（设置“删除源文件时将其放入回收站”默认开启）；只有关闭该选项后才会永久删除，此时界面会明确标注并二次确认。追加到已有归档时不会删除源文件；删除失败或跳过时会如实提示，不会显示成功。
- **TAR 链接条目**：TAR 中的硬链接/符号链接当前不创建真实文件系统链接；符号链接目标文本只作为普通文件数据处理，不会越界，硬链接条目可能得到空文件。需要完整链接语义时请先用 7-Zip 等工具解包。
- **已知低风险限制**：强杀/掉电可能留下随机命名的 `.hz-tmp-*` / `.hz-vol-*` / `.hz-sfx-*` / `.hz-tar-*` 临时文件（非最终名）；分卷在最终发布窗口被强杀时可能留下完整编号的 `.002…N`（无 `.001`），重试前需清理；单实例抢注仍可能造成转发不可用的 DoS（已不会泄露参数）；`FileTreeCopier` 对超大文件树会占用较多句柄与时间；归档更新锁按归档绝对路径 sidecar 实现，同一文件经 subst/8.3 别名访问可能不共享锁，且真实远端 SMB/DFS/ReFS 下的锁语义未验证。

---

## 许可与致谢

- HelloZip 自有源码与资源基于 **[MIT License](LICENSE)** 开源（Copyright © 2026 太极 & CMOS4000）。
- 第三方组件与上游许可详情见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)；工程来源与实现披露见 [PROVENANCE.md](PROVENANCE.md)。
- 参与开发请查阅 [CONTRIBUTING.md](CONTRIBUTING.md)（[English](CONTRIBUTING.en.md)）。
- 本项目使用了 7-Zip（官方版与 ZS 分支）及其生态的开源组件，感谢上游作者与维护者。

---

<p align="center"><sub>HelloZip · 让压缩与解压既简单又安心</sub></p>
