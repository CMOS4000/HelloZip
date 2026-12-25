# Contributing Guide

[简体中文](CONTRIBUTING.md) | **English**

Thank you for your interest in contributing to HelloZip! Below is an overview of the architecture and contribution guidelines.

## Architecture Layers

| Module | Responsibility | Constraints |
| --- | --- | --- |
| `src/HelloZip.Engine` | Pure C ABI (ABI 3) dual `7z.dll` router | C++20, `/MT`, `/guard:cf`; no UI/WPF dependencies |
| `src/HelloZip.ShellExtension` | x64 classic Explorer context menu COM DLL | C++20, `/MT`, `/guard:cf`; read-only access to `Options` |
| `src/HelloZip.Core` | Settings, DPAPI password book, path and file-name safety, hashing, Worker protocol | `net10.0-windows`, no WPF reference |
| `src/HelloZip.Worker` | Isolated engine worker process | References `HelloZip.Core` only, no WPF |
| `src/HelloZip.Cli` | Standalone `hz.exe` CLI | References `HelloZip.Core` only, no WPF |
| `src/HelloZip` | WPF desktop client | Uses `WorkerEngine`; UI specs in [Documents/UI_DESIGN_SYSTEM.md](Documents/UI_DESIGN_SYSTEM.md) |

## Development & Safety Rules

1. **x64 only** (no ARM64 or MSIX).
2. **Isolated testing**: Tests and local self-checks must never read or write the real `HKCU\Software\HelloZip`; use `--data-dir`, `FileRegistryBackend`, or `InMemoryRegistryBackend`.
3. **Do not register the Shell extension on dev machines**: Verify installers with `wix msi validate`, `msiexec /a`, and in-process COM smoke tests.
4. **Zero warnings**: All C# and C++ projects must build Release x64 with **0 warnings / 0 errors**.
5. **PowerShell compatibility**: Keep scripts under `tools\` compatible with Windows PowerShell 5.1. `tools\Verify-HelloZip.ps1` also runs on **PowerShell 7 (`pwsh`)**; its architecture checks read the PE Machine header (x64 is `0x8664`), so do not switch back to `AssemblyName.ProcessorArchitecture`.
6. **Removed feature**: Compression presets (`CompressPresetStore`, `PresetMapping`, the preset manager/save windows, and reading legacy preset stores) have been removed from the current version. Do not reintroduce them in docs, UI copy, or test assertions as a current feature.

## Cross-File Alignment

`tools\Test-InstallerScripts.ps1` enforces alignment for:

- **Version**: Update `Directory.Build.props` only.
- **Archive extensions (71 entries)**: Keep `ArchiveTypes.cs`, `ShellExtension.cpp`, `HelloZip.Installer.Common.ps1`, and `installer\Registry.wxi` in sync.
- **Shell extension CLSIDs (7 entries)**: Keep `ShellExtension.cpp`, `HelloZip.Installer.Common.ps1`, and `installer\Registry.wxi` in sync.
- **Localization resources**: Keep `zh-Hans/HelloZip.resw` and `en/HelloZip.resw` in 1:1 key and placeholder parity (checked by `HelloZip.Tests`).

## Verification Before PR

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
# Or run Verify from PowerShell 7 (also supported)
pwsh -NoProfile -File tools\Verify-HelloZip.ps1 -Clean
```
