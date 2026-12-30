# Contributing Guide

[简体中文](CONTRIBUTING.md) | **English**

Thank you for your interest in contributing to HelloZip! Below is an overview of the architecture and contribution guidelines.

## Architecture Layers

| Module | Responsibility | Constraints |
| --- | --- | --- |
| `src/HelloZip.Engine` | Pure C ABI (ABI 3) wrapper over single official 7-Zip `26.06` kernel | C++20, `/MT`, `/guard:cf`, `/CETCOMPAT`, `/guard:ehcont`, `/Qspectre`; no UI/WPF dependencies |
| `src/HelloZip.Codecs` | Self-built codec plugin `HelloZip.Codecs.dll` (Zstd/Brotli/LZ4/LZ5/Lizard + 6 single-stream handlers) | C++20 / C, `/W4 /WX /SDL /guard:cf /CETCOMPAT /guard:ehcont /Brepro`; zero container parsers |
| `src/HelloZip.ShellExtension` | x64 classic Explorer context menu COM DLL | C++20, `/MT`, `/guard:cf`, `/CETCOMPAT`, `/guard:ehcont`, `/Qspectre`; read-only access to `Options` |
| `src/HelloZip.Core` | Settings, DPAPI password book, path and file-name safety, hashing, Worker protocol | `net10.0-windows`, no WPF reference |
| `src/HelloZip.Worker` | Isolated engine worker process | References `HelloZip.Core` only, no WPF |
| `src/HelloZip.Cli` | Standalone `hz.exe` CLI | References `HelloZip.Core` only, no WPF |
| `src/HelloZip` | WPF desktop client | Uses `WorkerEngine`; UI specs in [docs/UI_DESIGN_SYSTEM.md](docs/UI_DESIGN_SYSTEM.md) |

These layers, the protocol encapsulation (`WorkerProtocol` / `JsonFrameStream` stay inside the host/worker protocol layer), and the engine ABI boundary are enforced by the `HelloZip.Tests` source-contract test `Architecture: layer and worker-protocol boundaries stay enforced`; check it before adding project references or cross-layer calls.

## Toolchain Versions

| Component | Version | Pinning / verification |
| --- | --- | --- |
| .NET SDK | 11.0.101 | `global.json` (`rollForward: latestFeature`); projects still target `net10.0-windows` |
| MSVC toolset | `PlatformToolset v145` (VS 18) | `.vcxproj`; override with `HZ_PLATFORM_TOOLSET=v143` when needed |
| Windows SDK | 10.0.26100.0 | `.vcxproj` |
| WiX Toolset | 5.0.2 plus the UI/Netfx/BootstrapperApplications extensions 5.0.2 | `tools\Build-HelloZipInstallers.ps1` checks `wix.exe --version`, `wix.5.0.2.nupkg.sha512`, and the SHA-256 of the three extension DLLs; install/cache commands are in README and `docs/RELEASING.md` (network required) |
| Python | 3.x | Only for `tools\fuzz_archives.py` |

## Continuous Integration

`.github/workflows/verify.yml`:

- push / PR: `tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`; a separate `package` job installs the pinned WiX tool over the network, actually runs `tools\Package-HelloZip.ps1 -Clean`, re-runs `tools\Test-InstallerScripts.ps1` to verify the generated include against the payload manifest, and uploads the artifacts (not yet exercised on a hosted runner; needs a commit/push);
- daily schedule / manual dispatch: full Verify (including the WPF self-test) and `python tools\fuzz_archives.py --mode t` / `--mode l` / `--mode x` (`HZ_FUZZ_PER_SEED=72`);
- the workflow selects `HZ_PLATFORM_TOOLSET=v145` when VS 18 is present on the runner, otherwise falls back to `v143`.

## Development & Safety Rules

1. **x64 only** (no ARM64 or MSIX).
2. **Isolated testing**: Tests and local self-checks must never write the real `HKCU\Software\HelloZip\Options`; use `--data-dir`, `FileRegistryBackend`, or `InMemoryRegistryBackend`. `HelloZip.ShellExtension.Tests` first creates a disposable `HKCU\Software\HelloZip\Tests\ShellExtension-<pid>-<guid>` root (it records whether the `Tests`/`HelloZip` parents existed and only removes newly created parents when empty), then redirects the whole test process's HKCU with process-wide `RegOverridePredefKey(HKEY_CURRENT_USER, tempRoot)`, self-checks that the redirect took effect, and compares a snapshot of the real `Options` key before and after the run. Cleanup restores HKCU and removes and verifies removal of the temp root; a hard kill can only leave the harmless temp key behind, never test language/menu values in the real `Options` key. Do not remove this isolation or write options through `Registry.CurrentUser` directly.
3. **Shell extension registration policy**: Do not register the Shell extension on dev machines during day-to-day work; use `wix msi validate`, `msiexec /a`, and in-process COM smoke tests for static/administrative checks. For release acceptance run `tools\Test-InstallFlow.ps1` (silent install → verify → reinstall → uninstall and clean up; not part of the default Verify gate), and confirm Explorer visibility manually per `docs\RELEASE_CHECKLIST.md`.
4. **Zero warnings**: All C# (with `TreatWarningsAsErrors=true` and .NET analyzers at `latest-recommended`) and C++ projects must build Release x64 with **0 warnings / 0 errors**. Analyzer policy and suppression rationale live in `.editorconfig` and [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md); document any new suppression per that guide.
5. **PowerShell compatibility**: Keep scripts under `tools\` compatible with Windows PowerShell 5.1. `tools\Verify-HelloZip.ps1` also runs on **PowerShell 7 (`pwsh`)**; its architecture checks read the PE Machine header (x64 is `0x8664`), so do not switch back to `AssemblyName.ProcessorArchitecture`.
6. **Removed feature**: Compression presets (`CompressPresetStore`, `PresetMapping`, the preset manager/save windows, and reading legacy preset stores) have been removed from the current version. Do not reintroduce them in docs, UI copy, or test assertions as a current feature.

## Cross-File Alignment

`tools\Test-InstallerScripts.ps1` enforces alignment for:

- **Version**: Update `Directory.Build.props` only.
- **Archive extensions (71 entries)**: Keep `ArchiveTypes.cs`, `ShellExtension.cpp`, `HelloZip.Installer.Common.ps1`, and `installer\Registry.wxi` in sync.
- **Shell extension CLSID (1 entry)**: there is now a single `IContextMenu` CLSID `{6f2d8c10-3a41-4b9e-9c11-417209551008}` (the legacy seven CLSIDs/top-level verbs were removed). Keep `ShellExtension.cpp`, `HelloZip.Installer.Common.ps1`, and `installer\Registry.wxi` in sync.
- **Localization resources**: Keep `zh-Hans/HelloZip.resw` and `en/HelloZip.resw` in 1:1 key and placeholder parity (checked by `HelloZip.Tests`).
- **Backend SHA-256 pins**: When upgrading `native/x64/7z-official.dll` and SFX stubs, update `engine_loader.cpp`, `DiagnosticsReport.cs`, `Verify-HelloZip.ps1`, `Package-HelloZip.ps1`, `docs/UPSTREAM_SYNC.md`, and `THIRD_PARTY_NOTICES.md` together (the `HelloZip.Tests` case `Architecture: ABI version and backend SHA-256 pins stay in sync` compares the real file hashes with every pin); the same test also keeps `HZ_ABI_VERSION` equal to `Engine.SupportedAbiVersion`.
- **Versioning rule**: Public GitHub releases must use `x.x.0` (e.g. `0.3.0`). Before a release, each local test/rebuild increments only the patch digit (e.g. `0.2.4` → `0.2.5`) so deterministic MSI `ProductCode` identities never collide.

## Verification Before PR

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
# Or run Verify from PowerShell 7 (also supported)
pwsh -NoProfile -File tools\Verify-HelloZip.ps1 -Clean
# Optional (not part of the default gate):
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Measure-Baseline.ps1
```

See [docs/RELEASING.md](docs/RELEASING.md) for the release process and version policy, and [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) for the pre-release checklist.
