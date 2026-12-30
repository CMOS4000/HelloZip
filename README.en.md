# HelloZip

**A fast, clean, no-nonsense archive manager for Windows.**

[English](README.en.md) | [简体中文](README.md) | [Download](https://github.com/CMOS4000/HelloZip/releases/latest) | [Changelog](CHANGELOG.md) | [Third-Party Notices](THIRD_PARTY_NOTICES.md)

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)
![Formats](https://img.shields.io/badge/formats-65%20%2F%2030%20codecs-2E8B57)
![Theme](https://img.shields.io/badge/theme-Light%20%2F%20Dark%20%2F%20High%20Contrast-444)
![License](https://img.shields.io/badge/license-MIT-green)

HelloZip opens and extracts **65 archive formats / 30 codecs** — ZIP, 7Z, RAR, TAR, GZ, ZST and more — in a clean Windows 11-style interface with Light, Dark, and High Contrast themes, Chinese/English UI, and a standalone CLI (`hz.exe`). No ads, no bloat.

<p align="center">
  <img src="docs/screenshots/main-window.png" width="49%" alt="HelloZip light main window">
  <img src="docs/screenshots/main-window-dark.png" width="49%" alt="HelloZip dark main window with extended columns">
</p>

> The current version is `0.3.0` (tag `v0.3.0`). Builds are **unsigned**; verify downloads with `SHA256SUMS.txt` on the release page.

---

## Download & Install

Grab `v0.3.0` from [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest):

| Best for | File | Notes |
|---|---|---|
| **Most users (zero setup)** | `HelloZip-0.3.0-x64-selfcontained-setup.exe` | Bundles .NET 10 runtime — install and go (custom install folder supported) |
| Smallest download | `HelloZip-0.3.0-x64-setup.exe` | Requires .NET 10 Desktop Runtime (x64) |
| Portable / USB drive | `HelloZip-0.3.0-x64-portable.zip` | Unzip and run; settings stay in `data\profile.json`, never touches the registry |
| Silent / MSI install | `HelloZip-0.3.0-x64.msi`, `HelloZip-0.3.0-x64-selfcontained.msi` | Per-user (`%LOCALAPPDATA%\Programs\HelloZip`), no admin rights needed |

Also attached: `HelloZip-0.3.0-x64-manifest.txt`, `HelloZip-0.3.0-x64-selfcontained-manifest.txt`, `SHA256SUMS.txt`, `SIGNING.txt`, and per-file `.sha256` checksums.

**Quick start:** run the installer → open **Settings → General** to associate formats (or pick essential formats) → right-click any file to compress or extract.

---

## Highlights

- **Everyday essentials**: create, extract, test, delete/rename entries, split and combine volumes, build SFX executables, auto-test after compress, open destination after extract, exclude junk files (`Thumbs.db`, etc.), one-step `.tar.gz`/`.tar.zst` extraction, and 8 hash algorithms (CRC32/64, MD5, SHA-1/256/512, BLAKE3, xxHash64).
- **Clean & customizable**: live Light / Dark / System / High Contrast themes; optional extended columns (packed size, ratio, CRC32, encrypted, attributes); 6–32pt font scaling (incl. reflowing `SettingsWindow` at 32pt), 29 format icons, `Esc` to exit, title-bar full-path toggle (file-system and archive modes), auto-enter single-root folders, opt-in recent history, and 4 opt-in Explorer quick verbs (`Extract here`, `Extract to folder`, `Compress to .zip`, `Compress to .7z`).
- **Encryption & privacy**: 7z AES-256 with header encryption, DPAPI-protected password book, registry-free portable mode, and Recycle Bin deletion by default when removing sources after compression.
- **Isolated single-kernel core**: the pinned official **7-Zip 26.06** container kernel plus the self-built `HelloZip.Codecs.dll` codec plugin (Zstd, Brotli, LZ4, LZ5, Lizard) run inside a sandboxed `HelloZip.Worker.exe` process (StrictHandleCheck, ImageLoadPolicy, and bounded IPC queues). Automatic content probing covers 29 safe formats (36 non-archive/risky handlers are opt-in), and default extraction safety limits guard against archive bombs.
- **Reliable installers & distribution**: deterministic MSI `ProductCode` and Burn `ProviderKey`, custom install folder forwarding (upgrades stay pinned), plus `tools\New-PackageManifests.ps1` (Winget/Scoop manifests) and `tools\New-HelloZipSelfSignedCert.ps1` (personal self-signed cert helper).

---

## Screenshots

<p align="center">
  <img src="docs/screenshots/create-archive.png" width="58%" alt="Create archive dialog">
  &nbsp;
  <img src="docs/screenshots/extract-archive.png" width="38%" alt="Extract archive dialog">
</p>
<p align="center"><sub>Left: Create archive (7z solid block size & per-method defaults) · Right: Extract dialog</sub></p>

<p align="center">
  <img src="docs/screenshots/settings.png" width="49%" alt="Settings (light, General)">
  <img src="docs/screenshots/settings-dark.png" width="49%" alt="Settings (dark, Appearance)">
</p>
<p align="center"><sub>Settings: General (language, browsing, import/export) and Appearance (theme, size unit, fonts)</sub></p>

<p align="center">
  <img src="docs/screenshots/advanced-options.png" width="55%" alt="Advanced options">
  &nbsp;
  <img src="docs/screenshots/smart-extract.png" width="40%" alt="Smart Extract strategy">
</p>
<p align="center"><sub>Left: Advanced options (SFX, encryption, custom parameters, timestamps) · Right: Smart Extract</sub></p>

---

## Quick Reference for Power Users & Developers

### CLI `hz.exe` (zero WPF dependency)

```powershell
hz l archive.7z --json                  # List entries (JSON)
hz l suspicious.msi -f Compound         # Explicit opt-in handler (A2)
hz t archive.7z                         # Test integrity
hz x archive.7z -o out_dir --overwrite  # Extract (safety limits enabled; pass --allow-large to override)
hz a out.7z file.txt dir\ -m ZSTD -l 3  # Create (.tar.zst/.tar.gz wraps real TAR)
hz a out.7z extra.txt --append          # Append
hz d out.7z 3 5  |  hz rn out.7z 1 a.md # Delete / rename by index
hz combine part.001 -o restored.bin     # Combine split volumes
hz h file.bin --algo sha512             # Hash (CRC32/64, MD5, SHA-1/256/512, BLAKE3, xxHash64)
hz formats --json                       # Formats & single-kernel/plugin capabilities
```

Exit codes: `0` OK / `1` operation failure / `2` usage error / `3` wrong password or cancelled. Supports `--lang zh|en`, `--quiet`, `--progress`, `--password-stdin`, and `HZ_PASSWORD`. Full docs: [docs/CLI_REFERENCE.md](docs/CLI_REFERENCE.md).

### Security & Verification

| Area | Details |
|---|---|
| Single kernel + plugin | Official 7-Zip 26.06 is the only container kernel; self-built `HelloZip.Codecs.dll` adds Zstd/Brotli/LZ4/LZ5/Lizard; the loader pins the official kernel hash and verifies the plugin bridge |
| Isolation | GUI and CLI talk to `HelloZip.Worker.exe` over named pipes with a Job Object memory limit, StrictHandleCheck, ImageLoadPolicy, and bounded IPC queues; crashes recover cleanly |
| Probe & I/O safety | 29-handler auto-probe allowlist (36 opt-in), default extraction safety policy (4 GiB / 10 GiB / 100:1 / 20,000 zero-byte entries), `/CETCOMPAT` `/guard:ehcont` `/Qspectre`, handle-relative I/O, fail-closed reparse checks, atomic publishes |
| Test gate | `tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke` (headless): **0 warnings / 0 errors**, **439 passed / 0 failed** (Engine 183 / Core 70 / App 138 / CLI 38 / ShellExtension 10), 0 new `%TEMP%` entries; the `v0.3.0` tag CI runs full packaging including visible WPF self-test |

More: [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md), [docs/PERFORMANCE.md](docs/PERFORMANCE.md), [docs/ROADMAP.md](docs/ROADMAP.md), [docs/RELEASE_RECORD_0.3.0.md](docs/RELEASE_RECORD_0.3.0.md).

### Verify Downloads (SHA-256)

```powershell
Get-FileHash .\HelloZip-0.3.0-x64-setup.exe -Algorithm SHA256
# Verify all entries (place SHA256SUMS.txt beside the downloaded files)
Get-Content .\SHA256SUMS.txt | ForEach-Object {
    $expected, $name = $_ -split '\s+', 2
    $actual = (Get-FileHash -LiteralPath $name.Trim() -Algorithm SHA256).Hash
    if ($actual -ne $expected) { "MISMATCH $name" } else { "OK       $name" }
}
```

### Build from Source

Requires Windows 10/11 x64, .NET SDK `11.0.101` (`net10.0-windows`), and VS 18 / Build Tools (`v145`, C++20 x64). Packaging MSI/EXE requires network access once to cache pinned WiX 5.0.2:

```powershell
dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2

powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean
```

---

## Limitations & License

- **Unsigned builds**: `SIGNING.txt` marks releases `UNSIGNED`, so SmartScreen may show an unknown-publisher prompt; `SHA256SUMS.txt` checks file integrity only.
- **Known limits**: `SettingsWindow` fixed-height clipping at 32pt (R9-F1) is fixed and covered by headless 6/10/13/32pt regression checks (live screen-reader and mixed-DPI multi-monitor checks remain untested); ASan fuzz requires x64 ASan runtime libs (optional CI job); `hz t` cannot predict destination-side 8.3 alias collisions; update locks are untested on remote SMB/DFS/ReFS shares.
- **License**: HelloZip's own code is **[MIT](LICENSE)**; third-party notices live in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and [PROVENANCE.md](PROVENANCE.md). The bundled 7-Zip libraries are LGPL 2.1-or-later; compatibility of SHA-256 pinning with LGPL 2.1 replacement/relinking remains pending legal review (unverified).

---

<p align="center"><sub>HelloZip · simple, safe archiving on Windows · see <a href="CONTRIBUTING.en.md">CONTRIBUTING.en.md</a></sub></p>
