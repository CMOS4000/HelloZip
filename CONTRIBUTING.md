# 贡献指南

**简体中文** | [English](CONTRIBUTING.en.md)

感谢关注并参与 HelloZip 开发！以下是项目架构与提交流程约定。

## 架构分层

| 模块 | 职责 | 约束 |
| --- | --- | --- |
| `src/HelloZip.Engine` | 纯 C ABI（ABI 3）双 `7z.dll` 路由封装 | C++20、`/MT` 静态 CRT、`/guard:cf`；禁止依赖 UI/WPF |
| `src/HelloZip.ShellExtension` | x64 资源管理器经典右键扩展 COM DLL | C++20、`/MT`、`/guard:cf`；只读注册表 `Options`，不写注册表 |
| `src/HelloZip.Core` | 配置存储、DPAPI 密码本、路径安全与文件名校验、哈希、Worker 协议 | `net10.0-windows`，禁止引用 WPF |
| `src/HelloZip.Worker` | 隔离引擎工作进程 | 仅引用 `HelloZip.Core`，禁止引用 WPF |
| `src/HelloZip.Cli` | 独立命令行工具 `hz.exe` | 仅引用 `HelloZip.Core`，禁止引用 WPF |
| `src/HelloZip` | WPF 桌面端 | 通过 `WorkerEngine` 执行归档操作；界面规范见 [Documents/UI_DESIGN_SYSTEM.md](Documents/UI_DESIGN_SYSTEM.md) |

## 开发与测试红线

1. **仅 x64**，不引入 ARM64 或 MSIX。
2. **隔离测试**：开发调试与自动化测试不得读写真实 `HKCU\Software\HelloZip`，统一使用 `--data-dir` / `FileRegistryBackend` / `InMemoryRegistryBackend`。
3. **不直接在开发机注册 Shell 扩展**：安装验证使用 `wix msi validate`、`msiexec /a` 管理解包与进程内 COM 冒烟测试。
4. **零警告标准**：C#（`TreatWarningsAsErrors=true`）与 C++（`Level4` + 警告即错误）Release x64 必须 **0 警告 / 0 错误**。
5. **PowerShell 脚本**：`tools\*.ps1` 保持兼容 **Windows PowerShell 5.1**；`tools\Verify-HelloZip.ps1` 同时支持 **PowerShell 7（`pwsh`）**，架构检查读取 PE Machine 头（x64 为 `0x8664`），不要改回 `AssemblyName.ProcessorArchitecture`。
6. **已移除功能**：压缩预设（含 `CompressPresetStore`、`PresetMapping`、预设管理/保存窗口及旧预设存储读取）已从当前版本移除，不要再以现行功能的名义恢复文档、界面文案或测试断言。

## 跨处同步点

修改以下内容时，`tools\Test-InstallerScripts.ps1` 会校验一致性：

- **版本号**：仅修改 `Directory.Build.props`。
- **归档扩展名（71 项）**：同步 `ArchiveTypes.cs`、`ShellExtension.cpp`、`HelloZip.Installer.Common.ps1`、`installer\Registry.wxi`。
- **Shell 扩展 CLSID（7 项）**：同步 `ShellExtension.cpp`、`HelloZip.Installer.Common.ps1`、`installer\Registry.wxi`。
- **中英文资源**：同步 `src/HelloZip/Resources/Strings/zh-Hans/HelloZip.resw` 与 `en/HelloZip.resw`（`HelloZip.Tests` 自动校验 1:1 键与占位符对齐）。

## 提交前验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
# 或在 PowerShell 7 下运行 Verify（同样支持）
pwsh -NoProfile -File tools\Verify-HelloZip.ps1 -Clean
```
