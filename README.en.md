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

> **Version note:** The current version is `0.2.2`. Release artifacts have been built and verified locally (not yet pushed; see [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest) for the latest published release). Builds are **unsigned with `SHA256SUMS.txt` hash disclosure** (see [Verifying release artifacts (SHA-256)](#verifying-release-artifacts-sha-256)). Full changes are in [CHANGELOG.md](CHANGELOG.md); release steps and the roadmap are in [docs/RELEASING.md](docs/RELEASING.md) and [docs/ROADMAP.md](docs/ROADMAP.md).

---

## Highlights

- **Two engines, broad format coverage**: official **7-Zip 26.06** handles standard formats and exclusively owns every LZX-capable format (CAB, CHM, HXS/LIT, WIM/SWM/ESD/PPKG, etc.); **7-Zip ZS 26.05 · v1.5.7 R1** adds Zstd, Brotli, LZ4, LZ5, Lizard and other codecs and never decodes LZX. In total: **65 formats / 36 codecs**.
- **Process isolation**: the GUI and CLI invoke native engines through a separate `HelloZip.Worker.exe` (named pipe + Job Object limits). A malicious archive or native failure does not take down the main UI process directly.
- **Clean WPF experience**: card-based settings with immediate effect, Chinese/English UI, 29 archive-type icons, custom fonts and a CJK fallback chain.
- **Everyday tools**: Smart Extract policies, DPAPI-protected password book, SFX creation (official `7z.sfx` / `7zCon.sfx` stubs bundled), split volumes and merging, safe TAR symbolic/hard link extraction, multi-algorithm hashing (CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64; single-pass parallel computation with progress on large files), Zone.Identifier propagation, and virtual drag-out extraction.
- **Portable and installed forms**: MSI / Setup EXE installs per-user (default `%LOCALAPPDATA%\Programs\HelloZip`, no administrator rights), plus a self-contained variant bundling the .NET 10 Desktop Runtime; the portable ZIP contains `portable.mode` and keeps settings/password book in `data\profile.json` without touching the registry.
- **`hz.exe` command line**: zero WPF dependencies; list, test, extract, create/append, delete/rename archive entries by index, combine split volumes, hash, and query formats with consistent exit codes; supports `--quiet`, `--progress`, and `--lang zh|en`.
- **Verifiable builds**: one `tools\Verify-HelloZip.ps1 -Clean` run performs the full build, script checks, 405 automated tests passing (Engine 174 / Core 66 / App 120 / CLI 36 / ShellExtension 9; two Flaky Engine timing cases are intentionally skipped by the daily gate with an `--include-flaky` independent regression), and an isolated WPF self-test; 504 mutated archives per fuzz mode (`t`/`l`/`x`) report 0 anomalies.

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

- **Archive path allow-list**: extraction, rename, and test/verify share one rule set that rejects `..`, absolute paths/drive letters/UNC, trailing dots or spaces, Windows reserved device names, ADS, wildcards, and control characters; file/subtree conflicts are checked too. NTFS 8.3 short-name alias collisions are rejected through real handle paths while extracting.
- **Smart Extract containment**: the subfolder derived from an archive name is validated and checked against the extraction root; unsafe destinations fail instead of writing outside.
- **Handle-relative native I/O**: extraction, archive creation/overwrite/append, delete/rename rewrites, and split-volume publishing use handle-relative I/O (validated directory handles per path component, junction/symlink rejection, temp files and final renames through guarded parent handles) with full ancestor-chain pinning and reparse-point checks.
- **No clobbering of later arrivals**: a destination is replaced only when it existed at the pre-check and overwrite was explicitly authorized; a same-named file that appears after the check fails safely under default, skip, and rename policies. Explicit overwrite of a read-only regular file never follows symbolic links.
- **Atomic publish and serialized updates**: archives are written to a unique temporary file first; SFX and split volumes are published only after complete generation (volumes `.002...N` first, `.001` last); concurrent updates are serialized by a cross-process lock returning `0x80070020` on conflict; manual split volumes carry a `.hz-parts.json` manifest.
- **Durability**: archive creation/update, split volumes, SFX, and merging flush to disk before publishing; extracted small files are no longer flushed one by one (a file extracted just before power loss may not be fully written; re-extracting restores it).
- **Source deletion recycles by default**: sources go to the Windows Recycle Bin; permanent deletion requires turning the option off and confirming again; appending never deletes sources.
- **Passwords and privacy**: password book protected with Windows DPAPI (CurrentUser); password fields stay masked; portable mode writes no registry values; single-instance forwarding verifies the pipe server belongs to the current user SID.
- **Integrity and build verification**: the native loader pins SHA-256 hashes of both 7z backend DLLs; `Verify-HelloZip.ps1` checks PE x64 headers, payload allow-lists, the WPF self-test, and MSI/Burn packaging consistency; managed projects enable `Deterministic=true`, `ContinuousIntegrationBuild=true`, `PathMap` and analyzers (Release embeds no PDB path), and native code uses `/Brepro` plus `/PDBALTPATH:%_PDB%` for reproducible builds across checkout paths.

See [Security notes](#security-notes), [CHANGELOG.md](CHANGELOG.md), and [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md) for boundary details.

---

## Building from source

Prebuilt packages are available on [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest) (current source version `v0.2.2`, unsigned, with SHA-256 verification steps in the release notes); you can also build locally:

- Windows 10/11 x64 (Windows PowerShell 5.1 or PowerShell 7)
- .NET SDK `11.0.101` (pinned by `global.json`; the project targets `net10.0-windows` and needs the .NET 10 Desktop Runtime to run)
- Visual Studio 18 / Build Tools with MSVC `PlatformToolset v145` (C++20 x64) and Windows SDK `10.0.26100.0`; on machines with only the VS 2022 toolset set `HZ_PLATFORM_TOOLSET=v143`
- WiX Toolset `5.0.2` plus the `WixToolset.UI` / `WixToolset.Netfx` / `WixToolset.BootstrapperApplications` extensions `5.0.2` (only for MSI / Burn Setup; scripts verify the version, NuGet hash, and extension DLL hashes)
- Python 3 (only for `tools\fuzz_archives.py`)

```powershell
# 1) Scripts, WiX XML, path safety, and extension/CLSID consistency checks
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# 2) Full build, static checks, automated tests, and isolated WPF self-test
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# 3) Verify and package Portable ZIP + framework-dependent/self-contained MSI and Burn Setup into artifacts\package\
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

A clean checkout needs network access to cache the pinned WiX tool locally before the first packaging run (`tools\.tools\wix` and `.wix\extensions` are ignored; copy both directories for offline use):

```powershell
dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2
```

`installer\Payload.wxi` is generated from the actual payload into `artifacts\obj\installer\` and never dirties tracked files; only one packaging flow is supported per workspace at a time. See [docs/RELEASING.md](docs/RELEASING.md) and [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md).

After packaging, `artifacts\package\` contains:

| Artifact | Purpose |
|---|---|
| `HelloZip-0.2.2-x64-portable.zip` | Extract and run; settings/password book live in `data\profile.json` beside the app |
| `HelloZip-0.2.2-x64.msi`, `HelloZip-0.2.2-x64-setup.exe` | Per-user installer (requires .NET 10 Desktop Runtime x64) and its Burn bootstrapper |
| `HelloZip-0.2.2-x64-selfcontained.msi`, `HelloZip-0.2.2-x64-selfcontained-setup.exe` | Self-contained installer bundling .NET 10 and its Bootstrapper |
| `HelloZip-0.2.2-x64-manifest.txt`, `HelloZip-0.2.2-x64-selfcontained-manifest.txt` | Payload manifests for both installer variants (SHA-256 per file) |
| `SHA256SUMS.txt` / `SIGNING.txt` / `*.sha256` | Checksum summary, signing disclosure, and per-artifact checksums |

The installer defaults to `%LOCALAPPDATA%\Programs\HelloZip` and needs no administrator rights; silent install example:

```powershell
msiexec /i HelloZip-0.2.2-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
# On machines without the .NET 10 Desktop Runtime, use the self-contained installer instead:
msiexec /i HelloZip-0.2.2-x64-selfcontained.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

### Verifying release artifacts (SHA-256)

Current releases are **unsigned builds** (`SIGNING.txt` states `UNSIGNED`), so Windows SmartScreen may warn about an unknown publisher. Download only from the official GitHub Release and verify the files against `SHA256SUMS.txt` (or the per-artifact `*.sha256` files):

```powershell
# Print the SHA-256 of one downloaded file
Get-FileHash .\HelloZip-0.2.2-x64-setup.exe -Algorithm SHA256

# Or with certutil
certutil -hashfile .\HelloZip-0.2.2-x64-setup.exe SHA256

# Check all 7 entries of SHA256SUMS.txt at once (place it next to the downloads)
Get-Content .\SHA256SUMS.txt | ForEach-Object {
    $expected, $name = $_ -split '\s+', 2
    $actual = (Get-FileHash -LiteralPath $name.Trim() -Algorithm SHA256).Hash
    if ($actual -ne $expected) { "MISMATCH  $name" } else { "OK        $name" }
}
```

Hashes confirm that a file matches what was published (catching download corruption or in-transit substitution). Because `SHA256SUMS.txt` is published in the same Release as the artifacts, it verifies integrity only; it is not a publisher identity proof and cannot protect against a compromised GitHub account or repository. Maintainers can sign with a trusted certificate via `tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <SHA-1> -TimestampServer <url>` (trusted `Valid` signatures are required by default; `-AllowUntrustedTestCertificate` is for self-signed tests only and its artifacts must never be released).

---

## Command line: `hz.exe`

`hz.exe` has no WPF dependency and works well from scripts, Task Scheduler, batch files, and CI:

```powershell
hz l archive.7z --json                 # list contents (JSON)
hz t archive.7z                        # test integrity
hz x archive.7z -o output_dir --overwrite
hz a out.7z file1.txt dir1 -m ZSTD -l 3
hz a backup.tar.zst data\ --format zstd -l 5   # single-stream; .tar.<ext> adds a real TAR layer
hz a archive.7z newfile.txt --append   # concurrent conflict returns 0x80070020 and can retry
hz d archive.7z 3 5                    # delete by index
hz rn archive.7z 1 docs/readme.md      # rename by index
hz combine backup.bin.001 -o backup-restored.bin
hz h file.bin --algo sha256            # file hashing
hz formats --json                      # format/codec discovery
```

Exit codes: `0` success, `1` operation/check failure, `2` invalid arguments, `3` wrong password or cancelled.

- **Output and argument safety**: human-readable output escapes control characters, Unicode bidi/format characters, and U+2028/U+2029 (`--json` preserves raw string values); each option may be given at most once; tokens after `--` are always paths; `-f` must match the format promised by the output extension.
- **Password input**: `-p <pwd>`, `--password-stdin` (one line from stdin), and `HZ_PASSWORD` (priority `-p` > stdin > env); passwords are never echoed and `HZ_PASSWORD` is removed from the Worker child environment.
- **Language and diagnostics**: `--lang zh|en` switches messages and errors; `hz diag` (or `--version --verbose`) prints version, ABI, backend paths and pinned-hash match; the GUI offers "Copy diagnostics" (redacted).
- **Note**: for some 7z archives whose data is encrypted but names are not, wrong passwords and corrupted ciphertext both surface as a data error; exit code `3` cannot always distinguish them.

---

## Quality verification

- **Automated tests**: `tools\Verify-HelloZip.ps1 -Clean` (including the visible WPF self-test) is green — Engine **174** (in-process + worker; two Flaky timing cases classified by R8-D3 are intentionally skipped by the daily gate with an `--include-flaky` independent regression) / Core **66** / App **120** / CLI **36** / ShellExtension **9** = **405 passed / 0 failed**, 0 warnings / 0 errors, WPF self-test `status=OK` (65 formats / 36 codecs).
- **Install flow**: `tools\Test-InstallFlow.ps1` completed both variants' MSI/Burn install → same-version reinstall → uninstall with **460 checks PASS** during the 0.2.0 acceptance; the 0.2.1 real install/uninstall has not run yet and must be executed on a real user profile before release (see [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) and [docs/RELEASE_RECORD_0.2.1.md](docs/RELEASE_RECORD_0.2.1.md)).
- **Fuzz testing**: `python tools\fuzz_archives.py --mode t|l|x` runs 504 mutated archives per mode with `anomalies=0`; knobs include `HZ_FUZZ_PER_SEED`, `HZ_FUZZ_SEED`, `HZ_FUZZ_PASSWORD`, `HZ_FUZZ_TIMEOUT`; the temp root is cleaned automatically (`HZ_FUZZ_KEEP=1` keeps it for debugging).
- **Static analysis and reproducibility**: shipped projects enable .NET analyzers (`latest-recommended` + CA2000/CA2213/CA1001/CA5392) with 0 warnings; native Engine/ShellExtension MSVC `/analyze` reports 0 warnings — see [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md); performance baselines are in [docs/PERFORMANCE.md](docs/PERFORMANCE.md).
- **CI**: `.github/workflows/verify.yml` runs `verify` (`Verify -Clean -SkipWpfSmoke`), `package` (real packaging plus `Payload.wxi` re-check), and daily `nightly` (WPF self-test plus extended fuzz) on `windows-latest`; Actions are pinned to commit SHAs and `.github/dependabot.yml` checks weekly. `verify` and `package` have passed on a hosted runner (2026-12-27, run `52082836048`).

Historical audit, remediation, and itemized verification records live in [CHANGELOG.md](CHANGELOG.md) and the reports under `docs/archive/`.

---

## Repository layout

```text
HelloZip/
├─ Directory.Build.props             # Shared version and compiler settings
├─ HelloZip.slnx                     # Solution file
├─ build/                            # Shared MSBuild assets and targets
├─ docs/                             # Release process, acceptance, performance and UI design; archive/ holds historical audits and the old roadmap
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
├─ tools/                            # Verification, install-flow and packaging scripts
├─ CHANGELOG.md / CONTRIBUTING*.md   # Changelog and contributing guides
└─ PROVENANCE.md / THIRD_PARTY_NOTICES.md
```

---

## Security notes

- **Engine integrity**: the native loader [`engine_loader.cpp`](src/HelloZip.Engine/src/engine_loader.cpp) pins SHA-256 hashes for `native/x64/7z-official.dll` (7-Zip 26.06) and `native/x64/7z.dll` (7-Zip ZS 26.05 · v1.5.7 R1); replacing either DLL requires updating the pins and rebuilding Engine.
- **No clobbering of later arrivals**: extraction replaces a destination only when it existed at the pre-check and overwrite was explicitly authorized; a same-named file that appears afterwards fails safely under default/skip/rename policies. Creation/update/split publishing likewise replaces only after explicit confirmation; cleanup and update locks use guarded parent handles. Explicit overwrite clears the read-only bit of a regular file without following symbolic links.
- **TAR link entries**: symbolic and hard links are materialized as real NTFS reparse points/hard links with targets normalized and confined to the extraction root (absolute paths, drive/ADS colons, escaping `..`, self-targets and invalid segments are rejected); missing symlink privileges report a clear error; archive creation still skips local reparse-point inputs.
- **8.3 aliases and split volumes**: extraction rejects distinct logical paths that resolve to the same object through real handle paths (`ERROR_DUP_NAME`); repeated logical paths still follow the overwrite policy; `hz t` is destination-independent and cannot predict aliases. Manual split volumes must keep their `.hz-parts.json` manifest; a manifest-less multi-volume set whose last volume has standard length fails closed. `hz a` rejects an output equal to any input (including aliases).

### Known limitations

- **Unsigned builds**: release artifacts are not Authenticode-signed by default; `SIGNING.txt` and the release notes disclose this and publish `SHA256SUMS.txt`; no publisher identity is provided without a certificate.
- **0.2.1 real-machine acceptance status**: R7-G1 **FAILED** on real-machine acceptance (D-1 `%TEMP%` cursor crash, D-2 password reveal focus, D-3 32pt main-window crash, D-4 32pt `HashWindow` collapse, D-5 32pt `CreateArchiveWindow` clipping/overlap); R8-D1/D2/D4/D5 fixed them, but **R8-G1 full re-verification has not run** and **6–32pt no-clipping/no-overlap across all windows (including `SettingsWindow`/`PasswordBookWindow`) is still NOT achieved**. Real screen-reader (Narrator/NVDA) announcements, mixed-DPI/real monitor unplugging, real install/uninstall, trusted-certificate signing, and several manual items in [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) remain unexecuted; see [docs/RELEASE_RECORD_0.2.1.md](docs/RELEASE_RECORD_0.2.1.md) — complete them before release.
- **Hash consistency**: compares size and creation/modification times before/after (best effort, no forced exclusive open); it cannot detect a concurrent rewrite that preserves size and restores timestamps.
- **TAR symbolic links**: creating symlinks depends on Windows Developer Mode or `SeCreateSymbolicLinkPrivilege`; archive creation does not record local links.
- **`hz t` and 8.3 aliases**: `TestOnly` / `hz t` does not simulate destination-dependent 8.3 short-name aliases.
- **Single-instance pipe**: a same-user process could squat the named pipe (the client only verifies the server belongs to the current user SID; same-user trust boundary).
- **Update lock**: an absolute-path sidecar; subst/8.3 aliases may not share the lock; remote SMB/DFS/ReFS lock semantics are untested.
- **Temp leftovers**: a killed process or power loss may leave `.hz-tmp-*` / `.hz-vol-*` / `hz-ext-*` non-final names or `.002...N` volumes without `.001`; clean them before retrying.
- **Resource limits**: extraction enforces a 500,000-entry cap, initial free-space disk budget, directory-handle LRU 1024, and Worker Job memory limit (75% RAM, 2–16 GiB), but has no hard compression-ratio/per-file size cap; Worker outbound queue and host pending-request table are unbounded; startup handshake has a 30-second overall deadline.
- **External editing**: external editors/viewers work on a temporary copy and do not write back into the archive.
- **Desktop matrix**: context-menu visibility across more Windows versions/high DPI/multi-monitor setups and the installed GUI still need manual per-environment checks; App/Engine tests cover services, flow integration, and static contracts, not automated mouse/keyboard interaction.
- **Third-party engines**: `7z.dll`/`7z-official.dll` are SHA-256 pinned and routed, not source/memory audited; ZS stays at 26.05 R1.
- **Historical docs**: `docs/archive/` keeps multiple audit/remediation snapshots whose figures and hashes correspond to those points in time; the current state is defined by this README and [CHANGELOG.md](CHANGELOG.md).

---

## License and acknowledgements

- HelloZip's own source and assets are open source under the **[MIT License](LICENSE)** (Copyright © 2026 太极 & CMOS4000).
- Third-party components and upstream licenses are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md); engineering provenance is in [PROVENANCE.md](PROVENANCE.md); UI design conventions are in [docs/UI_DESIGN_SYSTEM.md](docs/UI_DESIGN_SYSTEM.md).
- See [CONTRIBUTING.en.md](CONTRIBUTING.en.md) (or [CONTRIBUTING.md](CONTRIBUTING.md) in Chinese) before contributing.
- Thanks to 7-Zip (official and ZS), its ecosystem components, and their authors and maintainers.

> **LGPL and user replacement (pending legal confirmation; not a legal conclusion):** the 7-Zip bodies in the official and ZS builds are distributed under LGPL 2.1-or-later. The loader pins SHA-256 hashes for `7z.dll`/`7z-official.dll`, so replacing a library requires updating the hash and rebuilding Engine; whether this is compatible with LGPL 2.1 §6 relinking/replacement requirements is unresolved. The bundled `licenses/` texts are upstream combined notices, not the full GNU LGPL text, and do not enumerate every bundled component licence (zstd/Brotli/LZ4 etc.). We do not claim licensing has been fully verified until legal counsel concludes and the materials are completed. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and [PROVENANCE.md](PROVENANCE.md).

---

<p align="center"><sub>HelloZip · compression and extraction, simple and safe</sub></p>
