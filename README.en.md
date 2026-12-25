# HelloZip

[简体中文](README.md) | **English**

HelloZip is a modern, lightweight archive manager for Windows 10/11 (x64). It combines a clean desktop interface with dual 7-Zip engine routing, an isolated worker process, and a standalone CLI tool (`hz.exe`).

- **Version**: `0.0.1` (x64 only)
- **Repository**: <https://github.com/CMOS4000/HelloZip>
- **License**: [MIT License](LICENSE) (third-party components are governed by their respective licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md))
- **Runtime requirement**: Windows 10/11 x64 + **.NET 10 Desktop Runtime**

---

## Key Features

- **Clean, modern UI**: Card-based settings that apply and save immediately, 29 format-specific archive icons, customizable fonts with CJK fallback, and bilingual UI (Simplified Chinese & English).
- **Dual-engine security routing**: Bundles both official **7-Zip 26.06** (handles CAB/LZX and standard formats, avoiding legacy CAB/LZX decoder vulnerabilities) and **7-Zip ZS 26.05 · v1.5.7 R1** (adds Zstd, Brotli, LZ4, LZ5, Lizard, etc.) for **65 formats / 36 codecs**.
- **Process isolation**: Both the GUI and CLI run archive parsing and compression inside an isolated `HelloZip.Worker.exe` process over a named pipe constrained by a Windows Job Object.
- **Practical built-in tools**: Smart extraction policies, compression presets, DPAPI-encrypted password book, SFX creation, file split/combine, file hashing (CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64), `Zone.Identifier` propagation, and virtual drag-out extraction.
- **Installer & portable builds**:
  - **Installer (MSI / Setup EXE)**: Per-user installation (defaults to `%LOCALAPPDATA%\Programs\HelloZip`, no admin rights required). Registers classic Explorer context menu verbs ("Show more options" on Windows 11) and file association capabilities for 71 extensions without silently overriding defaults.
  - **Portable (ZIP)**: Contains `portable.mode` and stores configuration in `data\profile.json` beside the executable without touching the registry.
- **Standalone CLI (`hz.exe`)**: Zero WPF dependency for scripts and automation.

---

## Installation & Usage

Download the latest release from [Releases](https://github.com/CMOS4000/HelloZip/releases):

- `HelloZip-<version>-x64.msi` — Per-user graphical installer
- `HelloZip-<version>-x64-setup.exe` — Burn bootstrapper wrapping the same MSI
- `HelloZip-<version>-x64-portable.zip` — Extract-and-run portable archive (includes `hz.exe`)

Silent install with a custom folder:

```powershell
msiexec /i HelloZip-0.0.1-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

### CLI (`hz.exe`) Examples

```powershell
hz l archive.7z --json
hz t archive.7z
hz x archive.7z -o output_dir --overwrite
hz a out.7z file1.txt dir1 -m ZSTD -l 3
hz h file.bin --algo sha256
hz formats --json
```

Exit codes: `0` success, `1` operation/check failure, `2` invalid arguments, `3` wrong password or cancelled.

---

## Building from Source

### Prerequisites

- Windows 10/11 x64 (Windows PowerShell 5.1+)
- .NET 10 SDK
- Visual Studio / Build Tools with C++20 x64 desktop toolchain
- WiX Toolset v5 (required only for MSI / Burn EXE packaging)

### Verify & Package

```powershell
# Validate scripts, WiX XML, and extension/CLSID alignment
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# Full build, checks, automated tests, and isolated WPF self-test
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# Verify and build portable ZIP + MSI + Burn EXE (output in artifacts\package\)
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

> **Engine hash pinning**: The native loader ([engine_loader.cpp](src/HelloZip.Engine/src/engine_loader.cpp)) verifies pinned SHA-256 hashes for `native/x64/7z-official.dll` (7-Zip 26.06) and `native/x64/7z.dll` (7-Zip ZS 26.05 · v1.5.7 R1) before loading them. If you replace either DLL with your own modified LGPL build, update the pinned hashes accordingly and rebuild `HelloZip.Engine`.

---

## Repository Layout

```text
HelloZip/
├─ Directory.Build.props             # Shared version and compiler settings
├─ HelloZip.slnx                     # Solution file
├─ build/                            # Shared MSBuild assets and targets
├─ installer/                        # WiX v5 installer definitions
├─ native/x64/                       # Dual 7-Zip runtime libraries and upstream licenses
├─ third_party/                      # Third-party license texts
├─ src/
│  ├─ HelloZip.Engine/               # Pure C ABI dual-engine router
│  ├─ HelloZip.ShellExtension/       # Classic Explorer context menu COM DLL
│  ├─ HelloZip.Core/                 # Core logic, storage, DPAPI, and utilities
│  ├─ HelloZip.Worker/               # Isolated engine worker process
│  ├─ HelloZip.Cli/                  # Standalone hz.exe CLI
│  └─ HelloZip/                      # WPF desktop client
├─ tests/                            # Automated test suites
└─ tools/                            # Verification and packaging scripts
```

---

## License & Credits

- HelloZip's own source code and assets are licensed under the **[MIT License](LICENSE)** (Copyright © 2026 太极 & CMOS4000).
- Third-party component licenses and notices: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- Engineering provenance disclosures: [PROVENANCE.md](PROVENANCE.md).
- Contributing guide: [CONTRIBUTING.md](CONTRIBUTING.md) ([简体中文](CONTRIBUTING.md) / [English](CONTRIBUTING.en.md)).
