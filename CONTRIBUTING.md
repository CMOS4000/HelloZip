# 贡献指南

**简体中文** | [English](CONTRIBUTING.en.md)

感谢关注并参与 HelloZip 开发！以下是项目架构与提交流程约定。

## 架构分层

| 模块 | 职责 | 约束 |
| --- | --- | --- |
| `src/HelloZip.Engine` | 纯 C ABI（ABI 3）单官方 7-Zip `26.06` 内核封装 | C++20、`/MT` 静态 CRT、`/guard:cf`、`/CETCOMPAT`、`/guard:ehcont`、`/Qspectre`；禁止依赖 UI/WPF |
| `src/HelloZip.Codecs` | 自研编解码插件 `HelloZip.Codecs.dll`（Zstd/Brotli/LZ4/LZ5/Lizard + 6 个单流 handler） | C++20 / C、`/W4 /WX /SDL /guard:cf /CETCOMPAT /guard:ehcont /Brepro`；无容器解析器 |
| `src/HelloZip.ShellExtension` | x64 资源管理器经典右键扩展 COM DLL | C++20、`/MT`、`/guard:cf`、`/CETCOMPAT`、`/guard:ehcont`、`/Qspectre`；只读注册表 `Options`，不写注册表 |
| `src/HelloZip.Core` | 配置存储、DPAPI 密码本、路径安全与文件名校验、哈希、Worker 协议 | `net10.0-windows`，禁止引用 WPF |
| `src/HelloZip.Worker` | 隔离引擎工作进程 | 仅引用 `HelloZip.Core`，禁止引用 WPF |
| `src/HelloZip.Cli` | 独立命令行工具 `hz.exe` | 仅引用 `HelloZip.Core`，禁止引用 WPF |
| `src/HelloZip` | WPF 桌面端 | 通过 `WorkerEngine` 执行归档操作；界面规范见 [docs/UI_DESIGN_SYSTEM.md](docs/UI_DESIGN_SYSTEM.md) |

上述分层、协议封装（`WorkerProtocol` / `JsonFrameStream` 仅限宿主/Worker 协议层）与原生引擎 ABI 调用边界由 `HelloZip.Tests` 的 `Architecture: layer and worker-protocol boundaries stay enforced` 静态约束测试固化；新增项目引用或跨层调用前先确认该测试。

## 工具链版本

| 组件 | 版本 | 固定 / 校验方式 |
| --- | --- | --- |
| .NET SDK | 11.0.101 | `global.json`（`rollForward: latestFeature`）；项目目标框架仍为 `net10.0-windows` |
| MSVC 工具集 | `PlatformToolset v145`（VS 18） | `.vcxproj`；可用环境变量 `HZ_PLATFORM_TOOLSET=v143` 覆盖 |
| Windows SDK | 10.0.26100.0 | `.vcxproj` |
| WiX Toolset | 5.0.2 + UI/Netfx/BootstrapperApplications 扩展 5.0.2 | `tools\Build-HelloZipInstallers.ps1` 校验 `wix.exe --version`、`wix.5.0.2.nupkg.sha512` 与三个扩展 DLL 的 SHA-256；安装/缓存命令见 README 与 `docs/RELEASING.md`（需要联网） |
| Python | 3.x | 仅 `tools\fuzz_archives.py` 需要 |

## 持续集成

`.github/workflows/verify.yml`：

- push / PR：`tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`；另有一个 `package` 任务联网安装固定版本 WiX 后实跑 `tools\Package-HelloZip.ps1 -Clean`，并再次运行 `tools\Test-InstallerScripts.ps1` 校验生成 include 与 payload 清单一致、上传产物（托管 runner 尚未实跑，需提交推送后观察）；
- 每日定时 / 手动触发：完整 Verify（含 WPF 自检）与 `python tools\fuzz_archives.py --mode t` / `--mode l` / `--mode x`（`HZ_FUZZ_PER_SEED=72`）；
- 工作流按 runner 是否存在 VS 18 自动选择 `HZ_PLATFORM_TOOLSET=v145` 或回退 `v143`。

## 开发与测试红线

1. **仅 x64**，不引入 ARM64 或 MSIX。
2. **隔离测试**：开发调试与自动化测试不得写真实 `HKCU\Software\HelloZip\Options`，统一使用 `--data-dir` / `FileRegistryBackend` / `InMemoryRegistryBackend`。`HelloZip.ShellExtension.Tests` 先真实创建一次性临时根 `HKCU\Software\HelloZip\Tests\ShellExtension-<pid>-<guid>`（若 `Tests`/`HelloZip` 父键原本不存在，运行前会记录，清理时仅在为空时移除），再通过进程级 `RegOverridePredefKey(HKEY_CURRENT_USER, tempRoot)` 把整个测试进程的 HKCU 重定向到该临时根，并自检重定向生效、对比运行前后真实 `Options` 快照；退出时校验恢复映射、删除并确认临时根不存在。即使测试进程被强杀，也只会留下无害的临时测试键，不会把测试语言/菜单值写入真实 `Options`。不要移除这层隔离后再直接用 `Registry.CurrentUser` 写选项。
3. **Shell 扩展注册约定**：日常开发不直接在开发机注册 Shell 扩展，静态/解包验证使用 `wix msi validate`、`msiexec /a` 与进程内 COM 冒烟测试；发布验收时运行 `tools\Test-InstallFlow.ps1`（静默安装→校验→重装→卸载并清理，不纳入 Verify 默认门禁），Explorer 可见性按 `docs\RELEASE_CHECKLIST.md` 人工确认。
4. **零警告标准**：C#（`TreatWarningsAsErrors=true` + .NET 分析器 `latest-recommended`）与 C++（`Level4` + 警告即错误）Release x64 必须 **0 警告 / 0 错误**；分析器规则与抑制理由见 `.editorconfig` 与 [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md)，新增误报须按文档流程注明理由。
5. **PowerShell 脚本**：`tools\*.ps1` 保持兼容 **Windows PowerShell 5.1**；`tools\Verify-HelloZip.ps1` 同时支持 **PowerShell 7（`pwsh`）**，架构检查读取 PE Machine 头（x64 为 `0x8664`），不要改回 `AssemblyName.ProcessorArchitecture`。
6. **已移除功能**：压缩预设（含 `CompressPresetStore`、`PresetMapping`、预设管理/保存窗口及旧预设存储读取）已从当前版本移除，不要再以现行功能的名义恢复文档、界面文案或测试断言。

## 跨处同步点

修改以下内容时，`tools\Test-InstallerScripts.ps1` 会校验一致性：

- **版本号**：仅修改 `Directory.Build.props`。
- **归档扩展名（71 项）**：同步 `ArchiveTypes.cs`、`ShellExtension.cpp`、`HelloZip.Installer.Common.ps1`、`installer\Registry.wxi`。
- **Shell 扩展 CLSID（1 项）**：当前只有一个 `IContextMenu` CLSID `{6f2d8c10-3a41-4b9e-9c11-417209551008}`（旧版 7 个 CLSID/顶层动词已移除）；改动时同步 `ShellExtension.cpp`、`HelloZip.Installer.Common.ps1`、`installer\Registry.wxi`。
- **中英文资源**：同步 `src/HelloZip/Resources/Strings/zh-Hans/HelloZip.resw` 与 `en/HelloZip.resw`（`HelloZip.Tests` 自动校验 1:1 键与占位符对齐）。
- **后端 SHA-256 固定值**：升级 `native/x64/7z-official.dll` 及 SFX 存根时同步 `engine_loader.cpp`、`DiagnosticsReport.cs`、`Verify-HelloZip.ps1`、`Package-HelloZip.ps1`、`docs/UPSTREAM_SYNC.md` 与 `THIRD_PARTY_NOTICES.md`（`HelloZip.Tests` 的 `Architecture: ABI version and backend SHA-256 pins stay in sync` 校验实测哈希与各处常量一致）；`HZ_ABI_VERSION` 与 `Engine.SupportedAbiVersion` 亦由同一测试校验。
- **版本规则**：对外发布到 GitHub 的版本必须为 `x.x.0`（如 `0.3.0`）；发布前每次本地测试或重建只递增末位（如 `0.2.4` → `0.2.5`），避免同版本不同字节的 MSI 冲突。

## 提交前验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
# 或在 PowerShell 7 下运行 Verify（同样支持）
pwsh -NoProfile -File tools\Verify-HelloZip.ps1 -Clean
# 可选（不纳入默认门禁）：
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Measure-Baseline.ps1
```

发布步骤与版本策略见 [docs/RELEASING.md](docs/RELEASING.md)，发布前验收见 [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md)。
