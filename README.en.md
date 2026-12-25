# HelloZip

**A modern, lightweight, security-minded archive manager for Windows.**

[English](README.en.md) | [简体中文](README.md) | [Changelog](CHANGELOG.md) | [Contributing](CONTRIBUTING.en.md) | [Third-Party Notices](THIRD_PARTY_NOTICES.md)

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)
![.NET](https://img.shields.io/badge/.NET-10%20Desktop%20Runtime-512BD4)
![Formats](https://img.shields.io/badge/format-65%20%2F%2036%20codecs-2E8B57)
![License](https://img.shields.io/badge/license-MIT-green)

HelloZip is a desktop archive manager for Windows 10/11 (x64). It combines **7-Zip 26.06** and **7-Zip ZS 26.05** in a clean WPF interface and also ships a WPF-free command-line tool, `hz.exe`. The GUI and CLI both call the native engines through an isolated `HelloZip.Worker.exe` process, keeping the UI responsive and the automation surface scriptable.

<p align="center">
  <img src="docs/screenshots/main-window.png" width="760" alt="HelloZip main window: browse folders and archives">
</p>
<p align="center"><sub>Main window · local files, archives, and common actions in one place</sub></p>

> **Version note:** The current version number is `0.0.1`. The `main` branch includes two rounds of independent security audits and fixes (see [CHANGELOG.md](CHANGELOG.md)). **No binary Release is published on GitHub yet** — build the latest fixed version from source using the steps below. Download links will be added here when a Release is published.

---

## Highlights

- **Two engines, broad format coverage**: official **7-Zip 26.06** handles standard formats and CAB/LZX cases; **7-Zip ZS 26.05 · v1.5.7 R1** adds Zstd, Brotli, LZ4, LZ5, Lizard and other codecs. In total: **65 formats / 36 codecs**.
- **Process isolation**: the GUI and CLI invoke native engines through a separate `HelloZip.Worker.exe` (named pipe + Job Object limits). A malicious archive or native failure does not take down the main UI process directly.
- **Clean WPF experience**: card-based settings with immediate effect, Chinese/English UI, 29 archive-type icons, custom fonts and a CJK fallback chain. Only the useful controls stay in the main workflow.
- **Everyday tools**: Smart Extract policies, DPAPI-protected password book, SFX self-extracting archive creation, split volumes and merging, file hashing (CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64), Zone.Identifier propagation, and virtual drag-out extraction.
- **Installed and portable**: the MSI / Setup EXE installs per-user to `%LOCALAPPDATA%\Programs\HelloZip` without administrator rights; the portable ZIP contains `portable.mode` and stores settings and the password book in `data\profile.json` beside the executable without touching the registry.
- **`hz.exe` command line**: zero WPF dependencies, ideal for scripts, batch files, and automation. List, test, extract, create/append, hash, and query formats with consistent exit codes.
- **Verifiable builds**: one command (`tools\Verify-HelloZip.ps1`) performs the full build, script checks, automated tests, and an isolated WPF self-test. The current tree has **212 automated tests** (Engine 114 / Core 39 / App 34 / CLI 16 / ShellExtension 9) and passed 504 mutated-archive fuzz cases.

---

## Screenshots

### Create archive

<p align="center">
  <img src="docs/screenshots/create-archive.png" width="760" alt="Create archive dialog: format, algorithm, volumes, password and advanced options">
</p>
<p align="center"><sub>Choose inputs, output location and format; the side panel shows algorithm, dictionary, threads and memory use</sub></p>

### Extract archive

<p align="center">
  <img src="docs/screenshots/extract-archive.png" width="560" alt="Extract dialog: destination, overwrite policy, password and subfolder options">
</p>
<p align="center"><sub>Pick the destination, overwrite policy, password, optional subfolder, and whether to strip a redundant top-level folder</sub></p>

### Advanced options and settings

<p align="center">
  <img src="docs/screenshots/advanced-options.png" width="430" alt="Advanced options: update mode, encryption, SFX module, algorithm parameters and timestamps">
  &nbsp;&nbsp;
  <img src="docs/screenshots/settings.png" width="430" alt="Settings: installed features, context menu, and reset to defaults">
</p>
<p align="center"><sub>Left: Advanced options (SFX, encryption, custom parameters, timestamps); right: Settings (portable note, menu, reset)</sub></p>

### Smart Extract policies

<p align="center">
  <img src="docs/screenshots/smart-extract.png" width="420" alt="Smart Extract policies for single and multiple archives">
</p>
<p align="center"><sub>Smart Extract decides between extracting directly or creating a subfolder per archive, with an option to group results</sub></p>

---

## Security by design

HelloZip treats untrusted archives and local concurrent operations as hostile until proven otherwise:

- **Archive path allow-list**: extraction, rename, and test/verify share one rule set that rejects `..`, absolute paths/drive letters/UNC, trailing dots or spaces, Windows reserved device names (`CON`, `NUL`, `COM1`, ...), alternate data streams (ADS), wildcards, and control characters; file/subtree conflicts are checked as well.
- **Smart Extract containment**: the subfolder derived from an archive name is validated and checked against the extraction root (for example, `..` derived from `...zip` falls back to `Extracted`); an unsafe destination fails with an error instead of writing outside.
- **Handle-relative native I/O**: directory creation, temp-file writes, final rename, and attribute/timestamp updates during extraction use verified directory handles (`NtCreateFile` / `NtSetInformationFile` + `RootDirectory`). A directory swapped for a junction or symbolic link fails before any write.
- **No clobbering of later arrivals**: extraction replaces a destination only when it already existed at the pre-check and overwrite was explicitly chosen. The default, skip, and rename policies, as well as concurrent extractors, never overwrite a same-named file that appeared after that check. Explicit overwrite of a read-only regular file clears the read-only bit handle-relatively and never follows symbolic links.
- **Atomic publish and serialized updates**: archives are written to a unique temporary file first and then published; SFX and split volumes are published only after complete generation, with volumes `.002...N` published first and `.001` last. Concurrent append / overwrite / rename / delete on the same archive are serialized by a cross-process update lock; a conflict returns `0x80070020`, and the OS releases the lock automatically if the process is killed.
- **Source deletion recycles by default**: after compression, source files go to the Windows Recycle Bin by default. Permanent deletion requires turning that option off and confirming again; failed or skipped deletions are reported item by item instead of claiming success. Appending to an existing archive never deletes sources.
- **Passwords and privacy**: the password book is protected with Windows DPAPI (CurrentUser); password fields stay masked; portable mode writes no registry values. Before forwarding a secondary launch, the single-instance client verifies that the pipe server process belongs to the current user SID, preventing parameter leaks to a squatted pipe.
- **Integrity and reproducible builds**: the native loader pins SHA-256 hashes of both 7z backend DLLs; `Verify-HelloZip.ps1` also checks PE x64 headers, payload allow-lists, the WPF self-test, and MSI/Burn packaging consistency.

See [Security notes](#security-notes) and [CHANGELOG.md](CHANGELOG.md) for boundary details and known limitations.

---

## Building from source

No Release binary is published on GitHub yet; build it locally:

- Windows 10/11 x64 (Windows PowerShell 5.1 or PowerShell 7)
- .NET 10 SDK
- Visual Studio / Build Tools with MSVC v14.x and the C++20 x64 desktop toolchain
- WiX Toolset v5 (only for MSI / Burn Setup)

```powershell
# 1) Scripts, WiX XML, path safety, and extension/CLSID consistency checks
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# 2) Full build, static checks, automated tests, and isolated WPF self-test (recommended first)
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# 3) Verify and package Portable ZIP + MSI + Burn Setup into artifacts\package\
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

After packaging, `artifacts\package\` contains:

| Artifact | Purpose |
|---|---|
| `HelloZip-0.0.1-x64-portable.zip` | Extract and run; settings/password book live in `data\profile.json` beside the app |
| `HelloZip-0.0.1-x64.msi` | Per-user installer; Start Menu shortcut, classic context menu, and file-association capabilities |
| `HelloZip-0.0.1-x64-setup.exe` | WiX Burn bootstrapper embedding the same MSI |
| `*.sha256` | SHA-256 checksums for each artifact |

The installer defaults to `%LOCALAPPDATA%\Programs\HelloZip` and needs no administrator rights. Silent install or custom directory:

```powershell
msiexec /i HelloZip-0.0.1-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

For portable use, extract the ZIP and run `HelloZip.exe`; `hz.exe` is included in the portable package.

> Runtime requirement: **.NET 10 Desktop Runtime** (already present on a build machine with the .NET 10 SDK). `tools\Verify-HelloZip.ps1` supports both Windows PowerShell 5.1 and PowerShell 7 (`pwsh`); its x64 checks read the PE Machine header (`0x8664`) directly from EXE/DLL files.

---

## Command line: `hz.exe`

`hz.exe` has no WPF dependency and works well from scripts, Task Scheduler, batch files, and CI:

```powershell
# List archive contents (JSON for programmatic use)
hz l archive.7z --json

# Test integrity
hz t archive.7z

# Extract to a directory with an explicit overwrite policy
hz x archive.7z -o output_dir --overwrite

# Create an archive (7z / zip / tar / wim and single-stream formats)
hz a out.7z file1.txt dir1 -m ZSTD -l 3

# Single-stream output with a real TAR layer when the name ends in .tar.<ext>
hz a backup.tar.zst data\ --format zstd -l 5

# Append to an existing archive (a concurrent updater gets a clear 0x80070020 lock error and can retry)
hz a archive.7z newfile.txt --append

# Hashing and format discovery
hz h file.bin --algo sha256
hz formats --json
```

Exit codes: `0` success, `1` operation/check failure, `2` invalid arguments, `3` wrong password or cancelled.

> Note: for some 7z archives whose data is encrypted but names are not, the native engine reports the same kind of data error for a wrong password and for corrupted ciphertext. For those archives, exit code `3` means "password missing/wrong, cancelled, or data could not be decrypted", and cannot always be distinguished from corruption.

---

## Quality verification

The current tree after two audit rounds has passed:

| Check | Result |
|---|---|
| Clean Release build | 0 warnings / 0 errors |
| Automated tests | **212 passed / 0 failed**: Engine 114 (52 in-process + 62 worker) / Core 39 / App 34 / CLI 16 / ShellExtension 9 |
| Windows PowerShell 5.1 Verify | ALL PASS (including WPF `--self-test` `status=OK`) |
| PowerShell 7 Verify | ALL PASS |
| Concurrent-update regression | 32/32 concurrent append trials: exactly one success, one explicit `0x80070020`, complete archive, no leftovers |
| Independent red-team re-verification | Core/Worker 247 PASS, all native probes pass, packaged binaries/engine/MSI File table/embedded Setup MSI match byte-for-byte |
| Fuzz testing | 504 mutated archives, 0 anomalies |

Coverage includes native handle-relative I/O and junction attacks, reserved names/ADS/Unicode case handling, Smart Extract traversal, staged publishing and split-volume kills, concurrent append update locking, SFX overwrite races, Worker long-name responses and oversized-frame isolation, single-instance pipe SID verification, deletion confirmation/partial-failure refresh, stream-format TAR naming, and UNC/mapped/subst copying.

---

## Repository layout

```text
HelloZip/
├─ Directory.Build.props             # Shared version and compiler settings
├─ HelloZip.slnx                     # Solution file
├─ build/                            # Shared MSBuild assets and targets
├─ docs/screenshots/                 # README screenshots
├─ installer/                        # WiX v5 installer definitions
├─ native/x64/                       # Dual 7-Zip native backends and upstream notices
├─ third_party/                      # Third-party license texts
├─ src/
│  ├─ HelloZip.Engine/               # Pure C ABI dual-engine router (C++)
│  ├─ HelloZip.ShellExtension/       # Classic Explorer context-menu COM DLL
│  ├─ HelloZip.Core/                 # Core logic, settings, DPAPI, I/O boundaries, Worker protocol
│  ├─ HelloZip.Worker/               # Isolated worker process
│  ├─ HelloZip.Cli/                  # Standalone command line: hz.exe
│  └─ HelloZip/                      # WPF desktop client
├─ tests/                            # Engine / Core / App / CLI / ShellExtension suites
├─ tools/                            # Verification and packaging scripts
├─ CHANGELOG.md                      # Changelog (including two audit fix rounds)
├─ CONTRIBUTING.md                   # Contributing guide (English: CONTRIBUTING.en.md)
├─ PROVENANCE.md                     # Engineering provenance and disclosure
└─ THIRD_PARTY_NOTICES.md            # Third-party notices
```

---

## Security notes

- **Engine integrity**: the native loader [`engine_loader.cpp`](src/HelloZip.Engine/src/engine_loader.cpp) pins SHA-256 hashes for `native/x64/7z-official.dll` (7-Zip 26.06) and `native/x64/7z.dll` (7-Zip ZS 26.05 · v1.5.7 R1). If you replace either DLL for testing, update the pinned hashes and rebuild `HelloZip.Engine`.
- **No clobbering of later arrivals**: extraction replaces a destination only when it existed at the pre-check and overwrite was explicitly chosen. A same-named file that appears after that check is never replaced under the default, skip, or rename policies (that item fails safely). Explicit overwrite can replace a read-only regular file but never follows symbolic links. SFX output, ordinary new archives, and split volumes likewise replace existing targets only after explicit confirmation; split volumes are first written under temporary names and published only after every part is complete.
- **Deleting source files**: "Delete source files after compression" uses the Windows Recycle Bin by default. Permanent deletion happens only after the option is turned off and confirmed again; the UI labels the action accurately. Sources are not deleted when appending to an existing archive; deletion failures or skipped deletions are reported.
- **TAR link entries**: TAR hard links and symbolic links do not currently create real filesystem links. A symbolic-link target is treated as ordinary file data and never followed outside the destination; a hard-link entry may produce an empty file. Use 7-Zip or another tool first when full link semantics are required.
- **Known low-risk limitations**: a killed process or power loss may leave random `.hz-tmp-*` / `.hz-vol-*` / `.hz-sfx-*` / `.hz-tar-*` temporary files (never final names); a kill during the final split-volume publish window may leave complete-numbered `.002...N` without `.001`, which must be cleaned before retrying; pipe-name squatting can still cause a denial of service for single-instance forwarding (arguments no longer leak); `FileTreeCopier` uses many handles and time for very large trees; the archive update lock is a sidecar based on the absolute path, so aliases such as subst/8.3 names may not share it, and real remote SMB/DFS/ReFS lock semantics are untested.

---

## License and acknowledgements

- HelloZip's own source and assets are open source under the **[MIT License](LICENSE)** (Copyright © 2026 太极 & CMOS4000).
- Third-party components and upstream licenses are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md); engineering provenance and disclosure are in [PROVENANCE.md](PROVENANCE.md).
- See [CONTRIBUTING.en.md](CONTRIBUTING.en.md) (or [CONTRIBUTING.md](CONTRIBUTING.md) in Chinese) before contributing.
- HelloZip builds on 7-Zip (official and ZS) and related open-source components. Thanks to their authors and maintainers.

---

<p align="center"><sub>HelloZip · compression and extraction, simple and safe</sub></p>
