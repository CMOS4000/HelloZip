# HelloZip

**简体中文** | [English](README.en.md)

HelloZip 是一款面向 Windows 10/11（x64）的现代轻量化压缩文件管理器，采用简洁清晰的界面设计，支持 7z / 7z-zstd 双引擎安全路由、隔离工作进程以及独立命令行工具 `hz.exe`。

- **当前版本**：`0.0.1`（仅支持 x64）
- **仓库地址**：<https://github.com/CMOS4000/HelloZip>
- **开源协议**：[MIT License](LICENSE)（第三方组件许可详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)）
- **运行要求**：Windows 10/11 x64 + **.NET 10 Desktop Runtime**

---

## 主要特性

- **简洁现代的界面**：卡片化设置项（即时生效、自动保存）、29 种分格式归档图标、自定义字体与 CJK 回退链、中英文双语界面。
- **双引擎安全路由**：同时集成官方 **7-Zip 26.06**（负责 CAB/LZX 及标准格式，规避旧版 CAB/LZX 解码漏洞）与 **7-Zip ZS 26.05 · v1.5.7 R1**（提供 Zstd / Brotli / LZ4 / LZ5 / Lizard 等扩展编解码器），合计支持 **65 种格式 / 36 种编解码器**。
- **进程隔离**：GUI 与 CLI 均通过独立的 `HelloZip.Worker.exe` 工作进程（命名管道 + Job Object 限制）调用原生引擎解析与压缩，降低恶意归档崩溃影响主界面的风险。
- **实用功能**：智能解压策略、压缩预设、Windows DPAPI 加密密码本、SFX 自解压包生成、分卷与合并、文件哈希校验（CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64）、Zone.Identifier 标记传播、虚拟拖出解压。
- **Windows 集成与便携模式**：
  - **安装版（MSI / Setup EXE）**：每用户安装（默认 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限），注册经典右键菜单（Win11 位于“显示更多选项”）与 71 种扩展名文件关联能力（不静默篡改默认关联）。
  - **便携版（ZIP）**：内含 `portable.mode`，配置写入程序旁的 `data\profile.json`，不读写系统注册表。
- **独立命令行工具 `hz.exe`**：零 WPF 依赖，适合脚本与自动化使用。

---

## 安装与使用

从 [Releases](https://github.com/CMOS4000/HelloZip/releases) 下载对应版本：

- `HelloZip-<version>-x64.msi` — 每用户图形化安装包
- `HelloZip-<version>-x64-setup.exe` — 引导安装器（内嵌相同 MSI）
- `HelloZip-<version>-x64-portable.zip` — 解压即用的便携版（含 `hz.exe`）

静默安装与自定义目录：

```powershell
msiexec /i HelloZip-0.0.1-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

### 命令行 `hz.exe` 示例

```powershell
hz l archive.7z --json
hz t archive.7z
hz x archive.7z -o output_dir --overwrite
hz a out.7z file1.txt dir1 -m ZSTD -l 3
hz h file.bin --algo sha256
hz formats --json
```

统一退出码：`0` 成功 / `1` 操作或校验失败 / `2` 参数错误 / `3` 密码错误或取消。

---

## 从源码构建

### 环境要求

- Windows 10/11 x64（Windows PowerShell 5.1+）
- .NET 10 SDK
- Visual Studio Build Tools / Visual Studio（C++20 x64 桌面开发工具链）
- WiX Toolset v5（仅打包 MSI / Burn EXE 时需要）

### 校验与打包

```powershell
# 脚本、WiX XML 与扩展名/CLSID 一致性检查
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# 全量构建、静态检查、自动化测试与隔离 WPF 自检
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# 一键验证并生成便携 ZIP + MSI + Burn EXE（输出至 artifacts\package\）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

> **安全校验说明**：原生加载器 [engine_loader.cpp](src/HelloZip.Engine/src/engine_loader.cpp) 强制校验 `native/x64/7z-official.dll`（7-Zip 26.06）与 `native/x64/7z.dll`（7-Zip ZS 26.05 · v1.5.7 R1）的固定 SHA-256，以防引擎被替换或降级。如果你自行重新编译修改版 `7z.dll` 进行测试或替换，需要同步更新其中的哈希常量并重新编译 `HelloZip.Engine`。

---

## 目录结构

```text
HelloZip/
├─ Directory.Build.props             # 统一版本号与编译选项
├─ HelloZip.slnx                     # 解决方案文件
├─ build/                            # 共享 MSBuild 资产与目标
├─ installer/                        # WiX v5 安装包定义
├─ native/x64/                       # 双 7-Zip 原生内核与上游许可文本
├─ third_party/                      # 第三方组件许可文本
├─ src/
│  ├─ HelloZip.Engine/               # 纯 C ABI 双引擎路由包装层
│  ├─ HelloZip.ShellExtension/       # 资源管理器经典右键扩展 COM DLL
│  ├─ HelloZip.Core/                 # 核心业务逻辑、配置存储、DPAPI 与工具
│  ├─ HelloZip.Worker/               # 隔离工作进程
│  ├─ HelloZip.Cli/                  # 独立命令行工具 hz.exe
│  └─ HelloZip/                      # WPF 桌面客户端
├─ tests/                            # 自动化测试套件
└─ tools/                            # 验证与打包脚本
```

---

## 许可与致谢

- HelloZip 自有源码与资源基于 **[MIT License](LICENSE)** 开源（Copyright © 2026 太极 & CMOS4000）。
- 第三方组件与上游许可详情见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
- 工程来源与实现披露见 [PROVENANCE.md](PROVENANCE.md)。
- 参与开发请查阅 [CONTRIBUTING.md](CONTRIBUTING.md)（[English](CONTRIBUTING.en.md)）。
