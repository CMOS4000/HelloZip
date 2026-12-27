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

> **Version note:** The current version is `0.1.3` (see [CHANGELOG.md](CHANGELOG.md)). The `main` branch includes multiple rounds of independent security audits and follow-up reviews/fixes plus Phase 1–5 release engineering, architecture consolidation, test quality, and product-experience improvements (historical audit and old planning documents have been cleaned up; the current state and remediation record are defined by [CHANGELOG.md](CHANGELOG.md), [docs/PRE_RELEASE_REVIEW.md](docs/PRE_RELEASE_REVIEW.md), [docs/PRE_RELEASE_AUDIT_2026-12-27.md](docs/PRE_RELEASE_AUDIT_2026-12-27.md), [docs/POST_FIX_REVIEW_2026-12-27.md](docs/POST_FIX_REVIEW_2026-12-27.md), [docs/ROUND3_FINAL_REVIEW_2026-12-27.md](docs/ROUND3_FINAL_REVIEW_2026-12-27.md), and this README, with the round-three report being the latest; the step-by-step release guide is [docs/PUBLISH_GUIDE.md](docs/PUBLISH_GUIDE.md)). The `0.1.3` Portable ZIP / MSI / Setup EXE can be built locally with the steps below (`artifacts\package` is not committed); Prebuilt binaries are published on [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest) (`v0.1.3` with `SHA256SUMS.txt` and `SIGNING.txt`); release artifacts are rebuilt by the maintainer on the clean `v0.1.3` commit, and packages built from an older working tree must not be reused. The app `ProductVersion` is fixed at `0.1.3` and no longer automatically appends a potentially stale `+<sha>` (`Directory.Build.props` sets `IncludeSourceRevisionInInformationalVersion=false`); provenance comes from the clean commit/tag, the commit and working-tree state recorded in `SIGNING.txt`, and `SHA256SUMS.txt`. MSI / Setup binaries produced from source are **not Authenticode-signed**; this release takes the unsigned route, explicitly disclosed on the Release page and in `SIGNING.txt`, with `SHA256SUMS.txt` published for post-download verification (see "Verifying release artifacts (SHA-256)").

---

## Highlights

- **Two engines, broad format coverage**: official **7-Zip 26.06** handles standard formats and CAB/LZX cases; **7-Zip ZS 26.05 · v1.5.7 R1** adds Zstd, Brotli, LZ4, LZ5, Lizard and other codecs. In total: **65 formats / 36 codecs**.
- **Process isolation**: the GUI and CLI invoke native engines through a separate `HelloZip.Worker.exe` (named pipe + Job Object limits). A malicious archive or native failure does not take down the main UI process directly.
- **Clean WPF experience**: card-based settings with immediate effect, Chinese/English UI, 29 archive-type icons, custom fonts and a CJK fallback chain. Only the useful controls stay in the main workflow.
- **Everyday tools**: Smart Extract policies, DPAPI-protected password book, SFX self-extracting archive creation (official 7-Zip 26.06 bare `7z.sfx` / `7zCon.sfx` stubs are bundled), split volumes and merging, safe TAR symbolic/hard link extraction, file hashing (CRC32 / CRC64 / SHA-1 / SHA-256 / BLAKE3 / xxHash64), Zone.Identifier propagation, and virtual drag-out extraction.
- **Portable and installed forms**: the MSI / Setup EXE installs per-user to `%LOCALAPPDATA%\Programs\HelloZip` without administrator rights; an additional **self-contained installed variant** (`-x64-selfcontained.msi` / `-x64-selfcontained-setup.exe`) bundles the .NET 10 Desktop Runtime and has no runtime prerequisite; the portable ZIP contains `portable.mode` and stores settings and the password book in `data\profile.json` beside the executable without touching the registry.
- **`hz.exe` command line**: zero WPF dependencies, ideal for scripts, batch files, and automation. List, test, extract, create/append, delete/rename archive entries by index, combine split volumes, hash, and query formats with consistent exit codes; supports `--quiet`, `--progress`, and `--lang zh|en`.
- **Verifiable builds**: one command (`tools\Verify-HelloZip.ps1`) performs the full build, script checks, automated tests, and an isolated WPF self-test. The current tree has **317 automated test executions (251 test cases)** (Engine 148 / Core 61 / App 78 / CLI 22 / ShellExtension 8) and passed 504 mutated-archive fuzz cases in each of three modes (`t`/`l`/`x`; default seeds; the 1,960 historical cumulative figure refers to `hz t` only).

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

- **Archive path allow-list**: extraction, rename, and test/verify share one rule set that rejects `..`, absolute paths/drive letters/UNC, trailing dots or spaces, Windows reserved device names (`CON`, `NUL`, `COM1`, ...), alternate data streams (ADS), wildcards, and control characters; file/subtree conflicts are checked as well. NTFS 8.3 short-name aliases (for example `LONGFI~1.TXT` versus `LongFileNameForAlias.txt`) depend on the target directory; extraction resolves committed paths through real handles and rejects writing the same object twice instead of silently replacing it. `hz t` is destination-independent and cannot predict this alias class.
- **Smart Extract containment**: the subfolder derived from an archive name is validated and checked against the extraction root (for example, `..` derived from `...zip` falls back to `Extracted`); an unsafe destination fails with an error instead of writing outside.
- **Handle-relative native I/O**: extraction and archive creation/overwrite/append, delete/rename rewrites, and split-volume publishing share one handle-relative model: the output directory is opened component by component from the volume/share root as verified directory handles (junctions/symbolic links are rejected), and temp-file creation, final renames (`NtCreateFile` / `NtSetInformationFile` + `RootDirectory`), failure cleanup, and attribute/timestamp updates all use those handles. A directory swapped for a junction or symbolic link fails before any write; the full ancestor-chain pin and reparse-point checks remain as defense in depth.
- **No clobbering of later arrivals**: extraction replaces a destination only when it already existed at the pre-check and overwrite was explicitly chosen. Creation/update/split publishing likewise uses a replacing publish only when the caller explicitly authorized replacing an existing target (`overwrite=1`/`append=1` on an archive that existed when the update lock was taken); otherwise it publishes without replacing, so a same-named file that appeared after the check is never overwritten. Explicit overwrite of a read-only regular file clears the read-only bit handle-relatively and never follows symbolic links.
- **Atomic publish and serialized updates**: archives are written to a unique temporary file first and then published; SFX and split volumes are published only after complete generation, with volumes `.002...N` published first and `.001` last. Concurrent append / overwrite / rename / delete on the same archive are serialized by a cross-process update lock; a conflict returns `0x80070020`, and the OS releases the lock automatically if the process is killed. SplitWindow's manual split also writes a `.hz-parts.json` completion manifest; Combine writes a staging file, verifies the manifest's part count, per-part lengths, and whole-stream SHA-256, and only then publishes, so a failed or incomplete merge never leaves a partial file under the final name.
- **Durability of extraction vs publishing**: archive creation/update, split volumes, SFX, and volume merging still flush to disk before publishing (`FlushFileBuffers` / `Flush(flushToDisk: true)`); extracted files are no longer flushed one by one (that call accounted for about 78% of the small-file extraction benchmark), so a file extracted just before a power loss may not be fully written yet. The handle-relative write/rename and "never clobber later arrivals" boundaries are unchanged, and re-extracting restores the file.
- **Source deletion recycles by default**: after compression, source files go to the Windows Recycle Bin by default. Permanent deletion requires turning that option off and confirming again; failed or skipped deletions are reported item by item instead of claiming success. Appending to an existing archive never deletes sources.
- **Passwords and privacy**: the password book is protected with Windows DPAPI (CurrentUser); password fields stay masked; portable mode writes no registry values. Before forwarding a secondary launch, the single-instance client verifies that the pipe server process belongs to the current user SID, preventing parameter leaks to a squatted pipe.
- **Integrity and build verification**: the native loader pins SHA-256 hashes of both 7z backend DLLs; `Verify-HelloZip.ps1` also checks PE x64 headers, payload allow-lists, the WPF self-test, and MSI/Burn packaging consistency. Managed projects enable `Deterministic=true` and .NET analyzers, native Engine/ShellExtension use `/Brepro`, and the Portable ZIP uses fixed entry order and timestamps; `tools\Test-ReproducibleBuild.ps1` verifies that 12 key binaries have identical SHA-256 hashes across two consecutive clean builds (PASS locally). This does not claim bit-identical MSI/Burn installers, PDBs, or signed artifacts.

See [Security notes](#security-notes) and [CHANGELOG.md](CHANGELOG.md) for boundary details and known limitations.

---

## Building from source

Prebuilt packages are available on [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest) (currently `v0.1.3`, unsigned, with SHA-256 verification steps in the release notes); you can also build locally:

- Windows 10/11 x64 (Windows PowerShell 5.1 or PowerShell 7)
- .NET SDK `11.0.101` (pinned by `global.json`, `rollForward=latestFeature`; the project still targets `net10.0-windows` and needs the .NET 10 Desktop Runtime to run)
- Visual Studio 18 / Build Tools with MSVC `PlatformToolset v145` and the C++20 x64 desktop toolchain, plus Windows SDK `10.0.26100.0`; on machines with only the VS 2022 toolset set `HZ_PLATFORM_TOOLSET=v143` to override
- WiX Toolset `5.0.2` plus the `WixToolset.UI` / `WixToolset.Netfx` / `WixToolset.BootstrapperApplications` extensions `5.0.2` (only for MSI / Burn Setup; install/cache steps below; scripts verify `wix.exe --version`, the NuGet package hash, and the extension DLL hashes)
- Python 3 (only for `tools\fuzz_archives.py`)

```powershell
# 1) Scripts, WiX XML, path safety, and extension/CLSID consistency checks
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1

# 2) Full build, static checks, automated tests, and isolated WPF self-test (recommended first)
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean

# 3) Verify and package Portable ZIP + framework-dependent/self-contained MSI and Burn Setup into artifacts\package\
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1
```

On a clean checkout, install the pinned WiX tool and extensions before the first packaging run (**network access to NuGet is required**; only MSI/Burn builds need WiX):

```powershell
# Install WiX 5.0.2 into the repository-local tools\.tools\wix (ignored by .gitignore)
dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2

# Cache the three pinned extensions under the repository-local .wix\extensions (ignored); run from the repository root
& tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2

# Optional: confirm the cache contents
& tools\.tools\wix\wix.exe extension list
```

`tools\Build-HelloZipInstallers.ps1` verifies the `wix.exe` version, `wix.5.0.2.nupkg.sha512`, and the SHA-256 of each extension's `wixext5\*.dll`; if an extension is missing the script tries `wix extension add` (again requiring network) and aborts on any hash mismatch. **Offline/CI:** prepare `tools\.tools\wix` and `.wix\extensions` with the commands above on a networked machine and copy those two ignored directories to the offline machine (or reuse a NuGet cache with the same versions/hashes); Verify alone does not need WiX. `installer\Payload.wxi` is no longer a repository file: every packaging run generates `artifacts\obj\installer\Payload.wxi` from the actual payload and consumes it through the `-i` include path, so tracked files stay clean. **Only one packaging flow is supported per workspace at a time** (generated include and temporary outputs share fixed directories): do not run multiple `Package-HelloZip.ps1`/`Build-HelloZipInstallers.ps1` instances concurrently. When a current-version payload manifest exists but the generated include is missing, `Test-InstallerScripts.ps1` fails instead of skipping (only a first Verify with no current manifest skips this post-package check); `Verify -Clean` preserves that generated include, while `Package` regenerates both the manifests and the include.

See [docs/RELEASING.md](docs/RELEASING.md) for the release process and version policy, and [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) for the pre-release manual acceptance checklist.

After packaging, `artifacts\package\` contains:

| Artifact | Purpose |
|---|---|
| `HelloZip-0.1.3-x64-portable.zip` | Extract and run; settings/password book live in `data\profile.json` beside the app |
| `HelloZip-0.1.3-x64.msi` | Per-user installer (requires the .NET 10 Desktop Runtime x64 on the machine); Start Menu shortcut, classic context menu, and file-association capabilities |
| `HelloZip-0.1.3-x64-setup.exe` | WiX Burn bootstrapper embedding the same MSI |
| `HelloZip-0.1.3-x64-selfcontained.msi` | Per-user self-contained installer bundling the .NET 10 Desktop Runtime; no runtime prerequisite |
| `HelloZip-0.1.3-x64-selfcontained-setup.exe` | WiX Burn bootstrapper embedding the self-contained MSI |
| `HelloZip-0.1.3-x64-manifest.txt` / `HelloZip-0.1.3-x64-selfcontained-manifest.txt` | Payload manifests for both installer variants (SHA-256 per file) |
| `SHA256SUMS.txt` | Single SHA-256 summary covering the portable ZIP, both MSIs, both Setup EXEs, and both payload manifests |
| `SIGNING.txt` | Signing disclosure (signed certificate thumbprint or `UNSIGNED` note) |
| `*.sha256` | Per-artifact SHA-256 checksums (regenerated from the final bytes together with `SHA256SUMS.txt`) |

The installer defaults to `%LOCALAPPDATA%\Programs\HelloZip` and needs no administrator rights. Silent install or custom directory:

```powershell
msiexec /i HelloZip-0.1.3-x64.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
# On machines without the .NET 10 Desktop Runtime, use the self-contained installer instead:
msiexec /i HelloZip-0.1.3-x64-selfcontained.msi /qn INSTALLFOLDER="D:\Apps\HelloZip"
```

For portable use, extract the ZIP and run `HelloZip.exe`; `hz.exe` is included in every package form. The self-contained installer bundles the .NET 10 runtime (about 150 MB expanded, larger installer) and needs no prerequisite runtime.

### Verifying release artifacts (SHA-256)

Current releases are **unsigned builds** (`SIGNING.txt` states `UNSIGNED`), so Windows SmartScreen may warn about an unknown publisher. Download only from the official GitHub Release and verify the files against `SHA256SUMS.txt` (or the per-artifact `*.sha256` files):

```powershell
# Print the SHA-256 of one downloaded file
Get-FileHash .\HelloZip-0.1.3-x64-setup.exe -Algorithm SHA256

# Or with certutil
certutil -hashfile .\HelloZip-0.1.3-x64-setup.exe SHA256

# Check all 7 entries of SHA256SUMS.txt at once (place it next to the downloads)
Get-Content .\SHA256SUMS.txt | ForEach-Object {
    $expected, $name = $_ -split '\s+', 2
    $actual = (Get-FileHash -LiteralPath $name.Trim() -Algorithm SHA256).Hash
    if ($actual -ne $expected) { "MISMATCH  $name" } else { "OK        $name" }
}
```

Hashes confirm that a file matches what was published (catching download corruption or in-transit substitution). Because `SHA256SUMS.txt` is published in the same Release as the artifacts, it verifies integrity only; it is not a publisher identity proof and cannot protect against a compromised GitHub account or repository.

> Runtime requirement: the framework-dependent portable ZIP and standard installer require **.NET 10 Desktop Runtime** (already present on a build machine with the .NET 10 SDK); the self-contained installer does not. `tools\Verify-HelloZip.ps1` supports both Windows PowerShell 5.1 and PowerShell 7 (`pwsh`); its x64 checks read the PE Machine header (`0x8664`) directly from EXE/DLL files.
>
> The MSI / Setup files built from source are **not Authenticode-signed by default**: `SIGNING.txt` records `UNSIGNED` and states that project-owned binaries, third-party `7z` files, the bundled runtime, and the containers themselves were not signed by this build. Maintainers can sign with a trusted certificate: `tools\Package-HelloZip.ps1 -CertificateThumbprint <SHA-1> [-SignTool <signtool.exe>] [-TimestampServer <url>]`. With signing enabled, the portable staging and both installer stagings sign the same set of project-owned binaries (SHA-256 + timestamp) before their manifests are written: `HelloZip.exe`/`HelloZip.dll`/`HelloZip.Core.dll`/`hz.exe`/`hz.dll`/`HelloZip.Worker.exe`/`HelloZip.Worker.dll`/`engine\HelloZip.Engine.dll`, plus `shell\<version>\HelloZip.ShellExtension.dll` in the installer payloads. `Build-HelloZipInstallers.ps1` signs the temporary MSI **before** building the Burn bundle that embeds that same signed MSI, then signs the Setup EXE (engine detach/reattach); Package never modifies the signed MSI again, so each Setup's embedded MSI is byte-identical to the standalone MSI. `SIGNING.txt` discloses, per artifact, what is signed and what is not (third-party `7z.dll`/`7z-official.dll`, `7z.sfx`/`7zCon.sfx`, the self-contained runtime, the portable ZIP container, manifests and checksum texts are outside this certificate's scope), after which `.sha256` and `SHA256SUMS.txt` are regenerated from the final bytes. **The full signing pipeline has been exercised with a temporary self-signed test certificate (timestamping and Setup-embedded MSI comparison included); signing with a trusted certificate and verifying `Status=Valid` has not been exercised yet**. This release takes the unsigned route: the Release page and `SIGNING.txt` explicitly disclose that no Authenticode signature was applied, and `SHA256SUMS.txt` is published; once a real certificate is used, re-run and verify `Status=Valid` per `docs/RELEASING.md`. Users should download only from the official GitHub Release and verify the SHA-256 hashes first (see "Verifying release artifacts (SHA-256)" above; `SHA256SUMS.txt` is the single summary).

> **Strict signature trust:** by default every signature verified by the signing helpers must report `Status=Valid` (trusted certificate chain, matching file hash, and a valid certificate); `HashMismatch`, `NotTrusted`, `Expired` and every other non-Valid status fail. Only self-signed test certificates may use the explicit `-AllowUntrustedTestCertificate` switch (propagated through Package/Build/Common), and only `NotTrusted`/`UnknownError` are accepted in that mode. In that case `SIGNING.txt` starts with `SIGNED WITH UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE` and states the certificate is untrusted; **normal releases must never use this switch**.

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

# Delete / rename archive entries by index (atomic rewrite; encrypted archives verify the password)
hz d archive.7z 3 5
hz rn archive.7z 1 docs/readme.md

# Combine manually split volumes (validates counts, lengths, and SHA-256 when .hz-parts.json exists)
hz combine backup.bin.001 -o backup-restored.bin

# Quiet/progress: --quiet suppresses success status and progress; --progress writes progress to stderr (mutually exclusive)
hz a backup.7z data\ --quiet
hz x backup.7z -o restored --progress

# Hashing and format discovery
hz h file.bin --algo sha256
hz formats --json
```

Exit codes: `0` success, `1` operation/check failure, `2` invalid arguments, `3` wrong password or cancelled.

**Terminal-output safety**: every human-readable output (`l` listings, `h` hashes, `a`/`x`/`d`/`rn`/`combine` success status, error/usage/warning text, and `diag`/`--version --verbose` diagnostics) escapes C0/C1 control characters, Unicode format characters (including bidi overrides/embeddings/isolates/marks such as U+202E), and U+2028/U+2029 in untrusted file names, paths and error text as `\xNN`/`\uNNNN`, preventing terminal/log visual spoofing and newline injection. `--json` deliberately preserves raw string values (valid JSON escaping only, no visible escaping) for programs to treat as untrusted data.

**Single occurrence of each option**: each option may be given at most once; short and long aliases are the same option (for example `-o` and `--output`, `-p` and `--password`, `--lang zh` and `--lang=en`). Repeating one (including repeated flags) is a usage error with exit code `2` rather than silently keeping the last value. Tokens after `--` are always paths and are never parsed as options. Top-level `help` (`-h`/`--help`/`help`) accepts no extra arguments, and `--version`/`-v`/`version` accepts at most one `--verbose` (`hz --version --verbose` still works). Therefore `hz --help --help`, `hz --version --verbose --verbose`, or help/version followed by an unknown argument are usage errors with exit code `2`, never silently ignored.

**Password input safety**: besides `-p <pwd>`, `hz` accepts `--password-stdin` (reads one password line from standard input and strips the trailing newline) and the `HZ_PASSWORD` environment variable; priority is `-p` > `--password-stdin` > `HZ_PASSWORD`. Passwords are never echoed to stdout/stderr, and `HZ_PASSWORD` is removed from the child environment when `HelloZip.Worker.exe` starts. Example: `Get-Content secret.txt | hz t archive.7z --password-stdin`.

**Output language**: `--lang zh|en` (or `--lang=en`) selects the language of the CLI's own messages and help as well as Core/Worker error text (Chinese stays the default; `CoreText` provides bilingual messages and syncs them to a live Worker through the handshake/`setLanguage`); `--json` output shape plus exit-code semantics do not depend on the language.

**Diagnostics**: `hz diag` (or `hz --version --verbose`) prints version, ABI, both backend paths with pinned SHA-256 match, runtime/OS; GUI error dialogs and Options → About provide "Copy diagnostics" (passwords/tokens redacted, including last error, worker restart count, and stderr tail).

An explicit `-f` must agree with the format promised by the output name (for example `-f zstd` with `.zst` or `.tar.zst`). `mismatch.tar.gz -f zstd` is therefore rejected with exit code `2` before anything is written instead of producing a file whose contents contradict its extension. Unrecognised extensions (such as `.bin`) carry no promise, so an explicit `-f` still applies to them.

> Note: for some 7z archives whose data is encrypted but names are not, the native engine reports the same kind of data error for a wrong password and for corrupted ciphertext. For those archives, exit code `3` means "password missing/wrong, cancelled, or data could not be decrypted", and cannot always be distinguished from corruption.

---

## Quality verification

The current tree after multiple audit and review rounds has passed (test counts are executions: the same native test runs once in-process and once under the worker):

| Check | Result |
|---|---|
| Clean Release build | 0 warnings / 0 errors |
| Automated tests | **317 passed / 0 failed**: Engine 148 (66 in-process + 82 worker) / Core 61 / App 78 / CLI 22 / ShellExtension 8 (251 test cases, counted per execution) |
| Windows PowerShell 5.1 Verify | ALL PASS (including WPF `--self-test` `status=OK`) |
| PowerShell 7 Verify | ALL PASS |
| Concurrent-update regression | 32/32 concurrent append trials: exactly one success, one explicit `0x80070020`, complete archive, no leftovers (round 2) |
| Round-three targeted re-verification | New FAT rollback, dedicated Worker heartbeat/responded-request drain, selective settings save, diagnostics redaction, UI navigation/forwarding/selection-key, and release-script regressions all pass; link-escape / pre-existing-hardlink / disk-budget PoCs are blocked, and hash vectors match 156/156 (see the round-three report) |
| Fuzz testing | 504 mutated archives in each of `--mode t`, `--mode l`, and `--mode x` (default 36/seed × 14 seeds), all 0 anomalies; 1,960 historical cumulative refers to `hz t` |
| Static analysis | Shipped projects use .NET analyzers (`latest-recommended` + CA2000/CA2213/CA1001/CA5392) with 0 warnings; native MSVC `/analyze` reports 0 warnings (see `docs/STATIC_ANALYSIS.md`) |
| Reproducible build | Round two measured 12/12 `MATCH` with `tools\Test-ReproducibleBuild.ps1`; not re-run in round three (not part of the default gate, and it removes the generated packaging include, requiring Package to be re-run afterwards) |

Coverage includes native handle-relative I/O (extraction and create/update/split-volume publishing) and junction/parent-swap attacks, reserved names/ADS/Unicode case handling, NTFS 8.3 short-name alias collisions, TestOnly tree conflicts, Smart Extract traversal, staged publishing and split-volume kill/cancel, concurrent append update locking, SFX overwrite races, manual split manifests and truncation/corruption detection, Worker long-name responses and oversized-frame isolation, single-instance pipe SID verification, deletion confirmation/partial-failure refresh, stream-format TAR naming, UNC/mapped/subst copying, async directory enumeration/archive opening with stale-result discard, error-semantics classification with structured registry results, and real user-flow integration tests (open → extract conflicts/completion dialog/delete original archive, startup and forwarded `--open` including during a headless primary, overwriting the open archive with automatic reopen, case-only renames, deleting the open archive exiting archive mode), diagnostics redaction, and More-menu/accessibility contracts.

Optional fuzz reproduction: after Verify has built `hz.exe`, run `python tools\fuzz_archives.py` (default `--mode t` fuzzes `hz t`; `--mode l` fuzzes `hz l --json` and validates JSON output; `--mode x` fuzzes `hz x --overwrite` with enforced extraction directory size, file-count, and timeout limits). `HZ_FUZZ_PER_SEED` sets mutants per seed (default 36), `HZ_FUZZ_SEED` fixes the random seed, `HZ_FUZZ_PASSWORD` overrides the encrypted-seed password, and `HZ_FUZZ_TIMEOUT`/`HZ_FUZZ_MAX_EXTRACT_BYTES`/`HZ_FUZZ_MAX_EXTRACT_FILES` adjust per-case timeout and extraction limits. The script always removes its own `%TEMP%\hz-fuzz-*` root on normal completion, failure or exception; set `HZ_FUZZ_KEEP=1` only for debugging (it then prints only the kept `KEEP_BASE=` path and no "removed" claim). If the default clean-up leaves the root behind, the script prints `ERROR: could not fully remove fuzz temp root ...` and exits with code `1` even when every mutant case had zero anomalies.

### Static analysis and reproducible builds

- **Managed analyzers**: non-test projects enable `EnableNETAnalyzers=true` and `AnalysisLevel=latest-recommended` while keeping `TreatWarningsAsErrors=true`; `.editorconfig` additionally enables the high-value rules `CA2000`/`CA2213`/`CA1001`/`CA5392`. Suppression rationale and fixes are recorded in [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md).
- **Native analysis**: before a release, run MSVC `/analyze` (`NativeRecommendedRules.ruleset`) on Engine/ShellExtension using the commands in [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md); the current tree reports 0 warnings. It is not part of the default Verify gate. If proxy variables exist in both upper and lower case (for example `HTTP_PROXY` and `http_proxy`), MSBuild can fail with `MSB6001`; clear the duplicate proxy keys in the child process/current session first, following that document and `Verify-HelloZip.ps1`.
- **Reproducible build check**: run `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1`. It cleans generated outputs and rebuilds Engine/ShellExtension/Core/Worker/App/CLI twice, comparing SHA-256 of 12 key binaries (all `MATCH` locally), and writes `artifacts\verify\reproducible-build.log`. This script is not part of the default Verify gate.

### Continuous integration (CI)

`.github/workflows/verify.yml` runs on GitHub Actions (`windows-latest`):

- **push / pull_request**: `tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke` (build, static checks, and all 317 tests; the WPF self-test runs in the nightly job) and uploads `artifacts/verify` logs.
- **push / pull_request `package` job**: reuses the same `global.json` and MSVC toolset-selection steps, installs the pinned WiX `5.0.2` tool plus the three extensions over the network, and actually runs `tools\Package-HelloZip.ps1 -Clean` (full Clean Verify, self-contained publish, both MSI/Burn variants, ICE validation, and the Burn embedded-MSI byte-equality self-check). It then runs `tools\Test-InstallerScripts.ps1` again to verify the generated `artifacts\obj\installer\Payload.wxi` against the current payload manifest and uploads `artifacts/package` plus `artifacts/verify`. It has now passed on a hosted GitHub runner (both verify and package `success`, 2026-12-27, run `52078251348`; the runner detected VS 18 and used `HZ_PLATFORM_TOOLSET=v145`).
- **schedule (daily 03:17 UTC) / manual**: full `tools\Verify-HelloZip.ps1 -Clean` (including the WPF `--self-test` and screenshot) plus `python tools\fuzz_archives.py --mode t`, `--mode l`, and `--mode x` (`HZ_FUZZ_PER_SEED=72`).
- **Toolchain**: `global.json` pins the .NET SDK; the workflow selects `HZ_PLATFORM_TOOLSET=v145` when VS 18 is present on the runner, otherwise falls back to `v143`. **Actions supply-chain pins**: in every job, `actions/checkout`, `setup-dotnet`, `setup-python`, and `upload-artifact` are pinned to 40-character commit SHAs verified with `git ls-remote` (version comments `v4.4.0`/`v4.3.1`/`v5.6.0`/`v4.6.2`), and `setup-python` pins Python `3.13` instead of `3.x`; `.github/dependabot.yml` checks for `github-actions` updates weekly. The pins were checked against the upstream tags and exercised by verify/package on a hosted GitHub runner; the two test-timing issues exposed on the first hosted runs (Worker heartbeat/callback timeouts and the extraction commit-race watcher) are fixed — see [CHANGELOG.md](CHANGELOG.md).
- **Prerequisite**: all source and scripts in the working tree (including previously untracked files) must be committed first; otherwise CI cannot build HEAD.

---

## Repository layout

```text
HelloZip/
├─ Directory.Build.props             # Shared version and compiler settings
├─ HelloZip.slnx                     # Solution file
├─ build/                            # Shared MSBuild assets and targets
├─ docs/                             # Release docs, acceptance records, remediation plan, roadmap and README screenshots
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
├─ CHANGELOG.md                      # Changelog (including multiple audit and fix rounds)
├─ CONTRIBUTING.md                   # Contributing guide (English: CONTRIBUTING.en.md)
├─ PROVENANCE.md                     # Engineering provenance and disclosure
└─ THIRD_PARTY_NOTICES.md            # Third-party notices
```

---

## Security notes

- **Engine integrity**: the native loader [`engine_loader.cpp`](src/HelloZip.Engine/src/engine_loader.cpp) pins SHA-256 hashes for `native/x64/7z-official.dll` (7-Zip 26.06) and `native/x64/7z.dll` (7-Zip ZS 26.05 · v1.5.7 R1). If you replace either DLL for testing, update the pinned hashes and rebuild `HelloZip.Engine`.
- **No clobbering of later arrivals**: extraction replaces a destination only when it existed at the pre-check and overwrite was explicitly chosen. A same-named file that appears after that check is never replaced under the default, skip, or rename policies (that item fails safely). Explicit overwrite can replace a read-only regular file but never follows symbolic links. SFX output, ordinary new archives, and split volumes likewise replace existing targets only after explicit confirmation; split volumes are first written under temporary names and published only after every part is complete. Archive creation/overwrite/append, delete/rename rewrites, and split-volume publishing create temp files, publish final names, clean up failures, and open the update lock relative to the guarded parent/file handles (the full ancestor-chain pin and reparse-point checks remain as defense in depth).
- **Deleting source files**: "Delete source files after compression" uses the Windows Recycle Bin by default. Permanent deletion happens only after the option is turned off and confirmed again; the UI labels the action accurately. Sources are not deleted when appending to an existing archive; deletion failures or skipped deletions are reported.
- **TAR link entries**: extracting a TAR materializes symbolic links and hard links as real NTFS reparse points/hard links, still using handle-relative I/O (create a random temporary leaf, then promote it through the guarded parent handle while honoring the overwrite/rename policy). Symbolic-link targets are normalized and confined to the extraction root: absolute paths, drive/ADS colons, escaping `..`, self-targets, and invalid segments fail explicitly instead of writing plain text files or out-of-tree links. Hard-link targets must be existing regular files inside the extraction root (reparse points, directories, and self-references are rejected); missing or escaping targets fail explicitly instead of creating empty files. Creating symbolic links without Developer Mode or `SeCreateSymbolicLinkPrivilege` reports a clear error. Creating an archive still skips local reparse-point inputs.
- **NTFS 8.3 aliases and manual split volumes**: extraction records the resolved final-handle path of every file committed in the current run; a later entry with a **different logical path** resolving to the same object through an 8.3 short name (including an aliased parent directory) fails with `ERROR_DUP_NAME` instead of being silently replaced under an overwrite policy. Repeated logical paths in one archive (for example `a.txt` twice) still follow the normal overwrite policy (`--overwrite`/`--skip`/`--rename`). `hz t` is destination-independent and cannot predict this alias class. SplitWindow volumes must be kept together with their `.hz-parts.json` manifest; legacy raw split sets without a manifest remain combinable, but a **multi-volume** set whose last observed volume is exactly the standard length fails closed because missing trailing volumes cannot be ruled out. CLI `hz a` rejects an output equal to any input (including aliases), preventing the only source from being overwritten or the old archive from being embedded in itself.
### Known limitations

The table records each limitation, its impact, current mitigation, and decision (accept / mitigate / fixing, with the tracking task). Historical audit and old planning documents were removed before the 0.1.0 release; the current state is defined by this README, [CHANGELOG.md](CHANGELOG.md), [docs/PRE_RELEASE_REVIEW.md](docs/PRE_RELEASE_REVIEW.md), [docs/PRE_RELEASE_AUDIT_2026-12-27.md](docs/PRE_RELEASE_AUDIT_2026-12-27.md), and [docs/POST_FIX_REVIEW_2026-12-27.md](docs/POST_FIX_REVIEW_2026-12-27.md) (the newest lead review report takes precedence).

| ID | Limitation | Impact | Current mitigation | Decision |
|---|---|---|---|---|
| L1 | Create/update/split-volume publishing is now handle-relative (was path-resolved) | TOCTOU exposure if the output directory is concurrently swapped for a junction/symlink | Handle-relative temp/publish/cleanup + full ancestor-chain pin + reparse-point checks + update lock | Fixed (A3) |
| L2 | Directory enumeration, archive opening, and entry listing run synchronously on the UI thread | Brief UI freezes on very large directories or slow shares | Background enumeration/opening (`FileSystemListService`, async `ArchiveSessionController`) with request-version cancellation, loading status, stale-result discard, and on-demand icons | Fixed (A4, A5) |
| L3 | Hash consistency check compares size + creation/modification times before/after | Cannot detect a concurrent rewrite that preserves size and restores timestamps | Best-effort comparison; no forced exclusive open (avoids rejecting files in use) | Accept (S1) |
| L4 | Native export exception boundary; password copy zeroing | C++ exceptions could cross the C ABI boundary under low memory; password residency | All `HZ_*` exports use the try/catch boundary macros; password copies are zeroed by RAII/destructors (the managed immutable `string` limitation is documented in code comments) | Fixed (A9) |
| L5 | TAR symbolic-link creation depends on Windows privileges (Developer Mode or `SeCreateSymbolicLinkPrivilege`); archive creation still skips local reparse-point inputs | Environments without symlink privileges cannot restore symlinks; archive creation does not record local links | Extraction creates real symlinks/hard links with targets strictly confined to the extraction root; privilege or unsafe-target failures are explicit (no more silent target-text/empty files); missing/escaping hard-link targets fail explicitly | Fixed (0.1.0) |
| L6 | `EnsureDirectoryRecursive` is recursive (used only for user-supplied output directories) | Extremely deep paths are theoretically bounded by stack depth | Depth is bounded by path length | Accept (S1) |
| L7 | CLI passwords used to be supported only via plaintext `-p` on the command line | Passwords may appear in process arguments/command history | Added `--password-stdin` and `HZ_PASSWORD` (priority `-p` > stdin > env); passwords are never echoed and `HZ_PASSWORD` is removed from the Worker child environment; `-p` remains for compatibility | Mitigated (U3) |
| L8 | The single-instance named pipe can be squatted by a same-user process | Forwarding DoS/impersonation within the same-user trust domain; not a cross-user isolation boundary | The client verifies the pipe server process belongs to the current user SID before forwarding | Accept (S1) |
| L9 | `TestOnly` / `hz t` does not simulate destination-dependent 8.3 short-name aliases | `hz t` cannot predict alias collisions | Extraction rejects duplicate objects via real handle paths at run time | Accept (S1) |
| L10 | CLI exit code 3 still classifies `E_ACCESSDENIED` using English error phrases | Native wording changes could affect classification | Native credential failures return `HZ_E_CREDENTIAL_FAILURE` (`0x8007052E`); `ErrorSemantics`/`HelloZipException.Category` and `CredentialErrors` classify by HRESULT first, with English phrases only as a compatibility fallback | Fixed (A7) |
| L11 | Third-party `7z.dll` / `7z-official.dll` are only SHA-256 pinned and routed, not source/memory audited; ZS stays at 26.05 R1 | Upstream defects depend on upstream fixes | SHA-256 pins + routing tests + documentation | Accept and track supply chain (S1) |
| L12 | Build artifacts are unsigned by default; release packages must be rebuilt after the final commit | Users cannot verify publisher identity | Packaging writes `SHA256SUMS.txt`, the payload manifest, and `SIGNING.txt`; optional `-CertificateThumbprint` signing (Burn via detach/reattach); unsigned state is disclosed | Fix/disclose (R3 done; execute in P1 release) |
| L13 | Build environment drift (historically: no CI / no `global.json` / unverified WiX) | Packaging prerequisites diverge and break builds or reproducibility | `global.json` pins the SDK; scripts verify WiX 5.0.2 version, NuGet package hash, and the SHA-256 of the three extension DLLs; README/RELEASING give networked install / offline cache steps; CI includes Verify, fuzz, and a real `package` job (passed on a hosted GitHub runner, run `52078251348`) | Fixed / CI verified (R1, R2, REL-06) |
| L14 | Explorer context-menu visibility and the full upgrade matrix still need manual confirmation | Installation chain lacks full desktop/version-matrix evidence | `tools\Test-InstallFlow.ps1` covers both variants' MSI install → reinstall → uninstall and Burn loops (including installed `--self-test`); the 0.1.3 record includes desktop right-click menu icon/"New archive" checks (`artifacts\verify\manual-fix-2026-12-27\`) and a real 0.1.2→0.1.3 in-place upgrade; older version combinations and other machines remain manual release checks | Automation PASS; 0.1.3 desktop menu and adjacent-version upgrade exercised; remaining manual items open |
| L15 | Large files: native code split into `engine_extract.cpp` 1,415 lines, `engine_streams.cpp` 1,145 lines, `engine_compress.cpp` 1,007 lines, etc.; the four `MainWindow` partials total about 5,290 lines | High single-file complexity | A1/A2 split native units by responsibility; A6 extracted `ArchiveSessionController`/`FileOperationService`/`NavigationService` (MainWindow total about 5,554 → 5,290 lines) | Fixed (A1, A2, A6) |
| L16 | The App suite still relies on services/options/construction and flow integration tests without automated real mouse/keyboard desktop interaction | Limited coverage for extreme UI interaction regressions | 78 App tests (real user-flow integration, archive prefix-index performance, audit-remediation interaction regressions, and bilingual/accessibility source guards) plus WPF self-test workflows; manual desktop walkthrough remains part of release acceptance | Mitigated (Q2 done) |
| L17 | Fuzz used to cover only `hz t` | List/extract paths lacked fuzz coverage | `fuzz_archives.py --mode t|x|l` covers test/list/extract; `l` validates JSON output, `x` enforces directory size, file-count, and timeout limits; nightly CI runs t, l and x | Fixed (Q1) |
| L18 | Desktop keyboard/screen-reader details still need ongoing manual review | Room to improve keyboard/screen-reader experience | Added discoverability toolbar labels, keyboard focus styles, accessible names for password buttons, and `Alt+Left` back; the WPF self-test covers the accessibility contract | Fixed (U1, U2) |
| L19 | CLI output used to be Chinese only | English users/scripts cannot read it | Added `--lang zh|en` (default zh) with bilingual CLI messages/help; `--json` and exit-code semantics are unchanged | Fixed (U4) |
| L20 | Opening archive entries in an external editor/viewer works on a temporary copy and does not write back | Edits are not saved into the archive | Temporary read-only copy is disclosed | Accept (re-evaluate write-back in 0.2+) |
| L21 | Archive creation stream `OutFileStream::Open` uses `FILE_SHARE_READ` | Concurrent writers are refused while temp/final files are open | Existing design | Accept (S1) |
| L22 | A killed process or power loss may leave random `.hz-tmp-*` / `.hz-vol-*` / `.hz-sfx-*` / `.hz-tar-*` / `.hz-merge-*` / `.hz-manifest-*.tmp` files or `hz-ext-*` / `hz-lnk-*` temp leaves; a kill in the final split-volume publish window may leave `.002...N` without `.001` | Leftover temp/volume files must be cleaned before retrying | Never final names; volumes publish `.002...N` first and `.001` last | Accept (S1) |
| L23 | `FileTreeCopier` uses many handles and time for very large trees | High handle count/time for huge directory copies | Iterative traversal, reparse-point skipping, cancellation support | Accept (S1) |
| L24 | The archive update lock is an absolute-path sidecar | Aliases via subst/8.3 may not share the lock; real remote SMB/DFS/ReFS lock semantics are untested | Full ancestor-chain pin + update-lock serialization | Accept (S1) |
| L25 | Worker outbound queue and host pending-request table are still unbounded (inbound request queue is bounded at 256) | Memory growth under extreme concurrency | Single-operation gate in the main window; single-user local processes | Accept (S1) |
| L26 | The Worker startup handshake (connect + `hello` + `createEngine`) has a 30-second overall deadline | Very slow machines may time out on startup | `StartupTimeout` can be adjusted in tests | Accept (S1) |
| L27 | Historical audit reports and old planning documents (including root-level process files) caused repository clutter and drifting statements | Maintainers and external readers could be misled by outdated conclusions | Cleaned up before the 0.1.0 release; current acceptance and remediation evidence is in this README, CHANGELOG, and `docs/PRE_RELEASE_REVIEW.md` | Fixed |
| L28 | Extraction has no hard compression-ratio or per-file size cap (only the 500,000-item cap, free-space disk budget, directory-handle LRU 1024, and Worker Job memory limit) | Extreme archive bombs can still exhaust disk/memory/time | Item cap, disk budget, handle LRU, and Job memory limit (75% RAM, 2–16 GiB) | Accept (S1) |

---

## License and acknowledgements

- HelloZip's own source and assets are open source under the **[MIT License](LICENSE)** (Copyright © 2026 太极 & CMOS4000).
- Third-party components and upstream licenses are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md); engineering provenance and disclosure are in [PROVENANCE.md](PROVENANCE.md).
- See [CONTRIBUTING.en.md](CONTRIBUTING.en.md) (or [CONTRIBUTING.md](CONTRIBUTING.md) in Chinese) before contributing.
- HelloZip builds on 7-Zip (official and ZS) and related open-source components. Thanks to their authors and maintainers.

> **LGPL and user replacement (pending legal confirmation; not a legal conclusion):** the 7-Zip bodies in both the official and ZS builds are distributed under LGPL 2.1-or-later. The current loader pins SHA-256 hashes for `7z.dll`/`7z-official.dll`, so replacing a library requires updating the hash and rebuilding Engine; whether this design is compatible with the LGPL 2.1 §6 relinking/replacement requirements is unresolved, and **a developer/user replacement mechanism is still to be decided** (the loader's security pins were not changed in this round). The bundled `licenses/` texts are the upstream combined notice, not the full GNU LGPL text, and do not enumerate every bundled component licence (zstd/Brotli/LZ4 etc.); the complete licence texts and source correspondence are available from the 7-Zip / 7-Zip ZS official releases. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and [PROVENANCE.md](PROVENANCE.md). Until legal counsel concludes and the materials are completed, we do not claim that licensing has been fully verified.

---

<p align="center"><sub>HelloZip · compression and extraction, simple and safe</sub></p>
