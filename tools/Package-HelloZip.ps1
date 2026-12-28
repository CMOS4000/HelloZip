#requires -Version 5.1
<#
.SYNOPSIS
Builds, verifies and packages HelloZip's portable ZIP, MSI installer and Burn EXE bundle.

.DESCRIPTION
Every version build updates:
  1. HelloZip-<version>-x64-portable.zip (+ .sha256) — clean framework-dependent portable build
  2. HelloZip-<version>-x64.msi (+ .sha256)          — per-user Windows Installer package (.NET 10 runtime required)
  3. HelloZip-<version>-x64-setup.exe (+ .sha256)    — WiX Burn bundle wrapping the exact same MSI
  4. HelloZip-<version>-x64-selfcontained.msi (+ .sha256)       — per-user MSI with the .NET 10 runtime bundled
  5. HelloZip-<version>-x64-selfcontained-setup.exe (+ .sha256) — WiX Burn bundle for the self-contained MSI

The retired PowerShell script installers (Install-HelloZip.ps1 / Uninstall-HelloZip.ps1)
and HelloZip-<version>-x64-setup.zip are no longer produced or shipped.
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [switch]$Clean,
    [string]$SignTool = '',
    [string]$CertificateThumbprint = '',
    [string]$TimestampServer = 'http://timestamp.digicert.com',
    # Test-only escape hatch for a self-signed certificate whose chain is not trusted on
    # this machine. Never use it for release artifacts; SIGNING.txt is marked UNTRUSTED.
    [switch]$AllowUntrustedTestCertificate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $root 'src\HelloZip\HelloZip.csproj'
$cliProj = Join-Path $root 'src\HelloZip.Cli\HelloZip.Cli.csproj'
$workerProj = Join-Path $root 'src\HelloZip.Worker\HelloZip.Worker.csproj'
$commonModule = Join-Path $PSScriptRoot 'HelloZip.Installer.Common.ps1'
if (-not (Test-Path -LiteralPath $commonModule -PathType Leaf)) {
    throw "Shared helper module was not found next to this script: $commonModule"
}
. $commonModule
Assert-HelloZipX64Host

$artifactRoot = Join-Path $root 'artifacts'
$packageRoot = Join-Path $artifactRoot 'package'
$stagingBase = Join-Path $packageRoot ('staging-' + [guid]::NewGuid().ToString('N'))
$disclosureDocs = @(
    'PROVENANCE.md',
    'third_party\NanaZip\LICENSE.md',
    'third_party\BLAKE3\LICENSE.txt',
    'third_party\xxHash\LICENSE.txt',
    'third_party\7zip-official\License.txt'
)
$expectedSevenZipSha256 = 'd480e5f7acf03183dc8cd9fe341a06d34e768b3c6606c0db4aec2a7d0eb5098e'
$expectedOfficialSevenZipSha256 = '500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e'
$expectedSfxSha256 = '73af2700392aa92bc9342ae63844dfeed157d8d68bd356326a9bddb5e9e312d7'
$expectedSfxConsoleSha256 = '0aee2fc9478ca520068fc758d6b21854fd9993034a045364a8991e068080706c'

function Assert-HelloZipPinnedEngineFiles {
    param([Parameter(Mandatory = $true)][string]$Directory)
    foreach ($pin in @(
        @{ Relative = 'engine\7z.dll'; Hash = $expectedSevenZipSha256; Label = 'ZS 26.05' },
        @{ Relative = 'engine\7z-official.dll'; Hash = $expectedOfficialSevenZipSha256; Label = 'official 26.06' },
        @{ Relative = 'engine\7z.sfx'; Hash = $expectedSfxSha256; Label = 'official 26.06 7z.sfx' },
        @{ Relative = 'engine\7zCon.sfx'; Hash = $expectedSfxConsoleSha256; Label = 'official 26.06 7zCon.sfx' }
    )) {
        $copy = Join-Path $Directory $pin.Relative
        if (-not (Test-Path -LiteralPath $copy -PathType Leaf)) {
            throw "Staged runtime is missing pinned backend: $copy"
        }
        $actual = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $pin.Hash) {
            throw "Staged runtime '$copy' does not match the pinned $($pin.Label) SHA-256 ($actual != $($pin.Hash))."
        }
    }
}

function Assert-UnderPackageRoot {
    param([string]$Path, [string]$Description)
    $full = [System.IO.Path]::GetFullPath($Path)
    $base = (Get-HelloZipNormalizedDirectory -Path $packageRoot).TrimEnd('\') + '\'
    if (-not $full.StartsWith($base, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing unexpected $Description path outside artifacts\package: $full"
    }
    return $full
}

function Copy-RuntimePayload {
    param([string]$SourceAppDir, [string]$DestinationDir)
    $sourceRoot = [System.IO.Path]::GetFullPath($SourceAppDir).TrimEnd('\')
    Get-ChildItem -LiteralPath $sourceRoot -Recurse -File -Force | ForEach-Object {
        $relative = $_.FullName.Substring($sourceRoot.Length + 1)
        if (-not (Test-HelloZipRuntimePayloadPath -RelativePath $relative)) { return }
        $target = Join-Path $DestinationDir $relative
        $parent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
}

function Publish-SelfContainedProject {
    param(
        [Parameter(Mandatory = $true)][string]$ProjectPath,
        [Parameter(Mandatory = $true)][string]$OutputDirectory,
        [Parameter(Mandatory = $true)][string]$LogName
    )
    if (Test-Path -LiteralPath $OutputDirectory) {
        Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
    }
    $logDir = Join-Path $artifactRoot 'verify\logs'
    if (-not (Test-Path -LiteralPath $logDir -PathType Container)) {
        New-Item -ItemType Directory -Path $logDir -Force | Out-Null
    }
    $logPath = Join-Path $logDir $LogName
    if (Test-Path -LiteralPath $logPath -PathType Leaf) {
        Remove-Item -LiteralPath $logPath -Force
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_CLI_UI_LANGUAGE = 'en'
    $publishArgs = @(
        'publish', $ProjectPath, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:DebugType=None', '-p:DebugSymbols=false', '--nologo', '-v:minimal', '-o', $OutputDirectory
    )
    $output = & dotnet @publishArgs 2>&1
    $exitCode = $LASTEXITCODE
    $text = ($output | ForEach-Object { $_.ToString() }) -join "`r`n"
    [System.IO.File]::WriteAllText($logPath, $text + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
    if ($exitCode -ne 0) {
        throw "Self-contained publish failed for '$ProjectPath' with exit code $exitCode. See $logPath"
    }
    if ($text -match '(?i)\bwarning\s+(CS|MSB|NETSDK|LNK|C|CA|NU)\d+') {
        throw "Self-contained publish emitted warning(s) for '$ProjectPath'. See $logPath"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $OutputDirectory 'coreclr.dll') -PathType Leaf)) {
        throw "Self-contained publish did not produce coreclr.dll in '$OutputDirectory'."
    }
}

function Copy-SelfContainedPublishFiles {
    param(
        [Parameter(Mandatory = $true)][string]$SourceDirectory,
        [Parameter(Mandatory = $true)][string]$DestinationDirectory
    )
    $sourceRoot = [System.IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\')
    foreach ($file in @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -File -Force)) {
        $relative = $file.FullName.Substring($sourceRoot.Length + 1)
        $extension = [System.IO.Path]::GetExtension($relative).ToLowerInvariant()
        if ($extension -eq '.pdb' -or $extension -eq '.xml' -or $extension -eq '.log' -or $extension -eq '.ps1') { continue }
        $target = Join-Path $DestinationDirectory $relative
        $parent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    }
}

function Assert-SelfContainedRuntimeConfig {
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string]$Label)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Self-contained payload is missing runtimeconfig: $Path"
    }
    $config = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    $options = $config.runtimeOptions
    if ($null -eq $options -or $null -eq $options.includedFrameworks) {
        throw "$Label is not self-contained (runtimeconfig has no includedFrameworks): $Path"
    }
    $properties = @($options.PSObject.Properties | ForEach-Object { $_.Name })
    if ($properties -contains 'framework') {
        throw "$Label still declares a shared framework dependency: $Path"
    }
}

function Write-InstallReadme {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Version,
        [Parameter(Mandatory = $true)][string]$MsiName,
        [Parameter(Mandatory = $true)][string]$SetupName,
        [Parameter(Mandatory = $true)][bool]$SelfContained
    )
    $title = if ($SelfContained) {
        "HelloZip $Version (per-user x64 Windows Installer, self-contained with .NET 10 runtime)"
    } else {
        "HelloZip $Version (per-user x64 Windows Installer)"
    }
    $prerequisite = if ($SelfContained) {
        'Prerequisite: Windows 10/11 x64 only. The .NET 10 Desktop Runtime (x64) is bundled in this payload; no separate runtime installation is needed.'
    } else {
        'Prerequisite: Windows 10/11 x64 and .NET 10 Desktop Runtime (x64).'
    }
    $runtimeNote = if ($SelfContained) {
        'This self-contained variant carries the .NET 10 runtime next to the application files and does not use the machine-wide .NET installation.'
    } else {
        'This framework-dependent variant requires the .NET 10 Desktop Runtime (x64) to be installed; use the self-contained installer variant on machines without it.'
    }
    $lines = @(
        $title,
        ('=' * $title.Length),
        '',
        $prerequisite,
        $runtimeNote,
        '',
        'Install',
        '-------',
        "Run $MsiName (or $SetupName, which wraps the same MSI).",
        'The interactive Simplified Chinese wizard lets you choose a custom install folder',
        '(default: %LOCALAPPDATA%\Programs\HelloZip; per-user, no elevation, no HKLM writes).',
        'Upgrades remember your previous install folder and place the shell extension under',
        'shell\<version>\ so upgrading never asks you to restart Explorer.',
        '',
        'Silent install / custom directory example:',
        "  msiexec /i $MsiName /qn INSTALLFOLDER=""D:\Apps\HelloZip""",
        '',
        'Integration',
        '-----------',
        '- Creates a Start Menu shortcut (HelloZip).',
        '- Registers the x64 classic Explorer context menu (Windows 11: "Show more options").',
        '  The modern Windows 11 top-level menu requires MSIX package identity, which this build does not use.',
        '- Registers per-user file-association capabilities (HelloZip.Archive ProgIDs and 71 extensions)',
        '  so Windows Settings can offer HelloZip; existing default associations are never changed silently.',
        '',
        'Uninstall',
        '---------',
        'Use Settings > Apps > HelloZip, or run:',
        "  msiexec /x $MsiName",
        'User settings under HKCU\Software\HelloZip are preserved on uninstall and major upgrade.',
        'Uninstall removes only HelloZip''s own install folder and its subfolders; shared folders such as',
        '%LOCALAPPDATA%\Programs are never removed, including for custom INSTALLFOLDER locations.',
        '',
        'Notes',
        '-----',
        'Password-book entries are protected with Windows DPAPI (CurrentUser) before storage.',
        'The same Windows user on this machine is required to decrypt them.',
        'Official 7-Zip 26.06 and ZS 26.05 R1 are both required. All LZX-capable formats (CAB, CHM, HXS/LIT, WIM/SWM/ESD/PPKG) are always handled by the official backend.',
        'Official 7-Zip 26.06 bare SFX stubs (7z.sfx / 7zCon.sfx) are bundled under engine\ for self-extracting .exe archives.',
        'The standalone console tool hz.exe is installed next to HelloZip.exe. It is not added to PATH automatically;',
        'run it by full path, or add the application folder to PATH yourself. Use hz.exe --help for commands.',
        'Archive parsing and extraction run in the bundled isolated HelloZip.Worker.exe process, never in the GUI process.',
        'Keep HelloZip.Worker.exe together with its DLL/deps/runtimeconfig files and the engine folder.',
        'No MSIX, no ARM64, no machine-wide or elevated installation is provided.',
        'See THIRD_PARTY_NOTICES.md, PROVENANCE.md, third_party\ and licenses/ for third-party notices.'
    )
    [System.IO.File]::WriteAllText($Path, (($lines -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
}

function Assert-HelloZipPortableZip {
    param(
        [Parameter(Mandatory = $true)][string]$ZipPath,
        [Parameter(Mandatory = $true)][string]$RootName
    )
    # Windows PowerShell 5.1 needs both assemblies loaded explicitly so
    # ZipArchiveMode/CompressionLevel and ZipFile resolve cleanly.
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $prefix = $RootName + '/'
    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $lowerEntries = @{}
        $seenRawEntries = @{}
        foreach ($entry in $archive.Entries) {
            $rawName = $entry.FullName
            if ($rawName.IndexOf('\') -ge 0) {
                throw "ZIP entry uses a backslash separator: $rawName"
            }
            if (-not $rawName.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "ZIP entry is not under the expected root '$prefix': $rawName"
            }
            $relativeWithSlash = $rawName.Substring($prefix.Length)
            if ([string]::IsNullOrEmpty($relativeWithSlash)) {
                throw "ZIP entry has an empty relative path: $rawName"
            }
            $isDirectory = $relativeWithSlash.EndsWith('/')
            $relativePath = if ($isDirectory) { $relativeWithSlash.Substring(0, $relativeWithSlash.Length - 1) } else { $relativeWithSlash }
            if ([string]::IsNullOrEmpty($relativePath)) {
                throw "ZIP directory entry has an empty relative path: $rawName"
            }
            foreach ($segment in $relativePath.Split('/')) {
                if ($segment.Length -eq 0 -or $segment -eq '.' -or $segment -eq '..') {
                    throw "ZIP entry contains an empty or dot path segment: $rawName"
                }
            }
            $relative = $relativePath.Replace('/', '\')
            $lower = $relative.ToLowerInvariant()
            if ($lower.EndsWith('.pdb') -or $lower.EndsWith('.xml') -or $lower.EndsWith('.ps1')) {
                throw "Portable ZIP contains a forbidden PDB/XML/PS1 entry: $relative"
            }
            $allowed = Test-HelloZipRuntimePayloadPath -RelativePath $relative
            if (-not $allowed -and -not $isDirectory) {
                if ($lower -eq 'portable.mode' -or $lower -eq 'readme-portable.txt') {
                    $allowed = $true
                }
            }
            if (-not $allowed) {
                throw "Portable ZIP contains an unexpected entry: $relative"
            }
            if ($seenRawEntries.ContainsKey($rawName)) {
                throw "ZIP contains a duplicate entry: $rawName"
            }
            $seenRawEntries[$rawName] = $true
            if ($isDirectory) { continue }
            if ($lowerEntries.ContainsKey($lower)) {
                throw "ZIP contains a duplicate file entry: $relative"
            }
            $lowerEntries[$lower] = $true
        }
    } finally {
        $archive.Dispose()
    }

    $required = @(
        'HelloZip.exe', 'HelloZip.dll', 'HelloZip.deps.json', 'HelloZip.runtimeconfig.json',
        'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\7z.dll', 'engine\7z-official.dll',
        'engine\7z.sfx', 'engine\7zCon.sfx',
        'hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json',
        'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json',
        'licenses\7z-LICENSE.txt', 'licenses\7z-LICENSE-official.txt', 'THIRD_PARTY_NOTICES.md', 'PROVENANCE.md',
        'third_party\MoreModern7Zip\LICENSE.md', 'third_party\NanaZip\LICENSE.md',
        'third_party\BLAKE3\LICENSE.txt', 'third_party\xxHash\LICENSE.txt',
        'portable.mode', 'README-PORTABLE.txt'
    )
    foreach ($requiredFile in $required) {
        if (-not $lowerEntries.ContainsKey($requiredFile.ToLowerInvariant())) {
            throw "Portable ZIP is missing required entry: $requiredFile"
        }
    }
    foreach ($forbidden in @('readme-install.txt', 'hellozip.shellextension.dll', 'install-hellozip.ps1', 'uninstall-hellozip.ps1', 'hellozip.installer.common.ps1')) {
        if ($lowerEntries.ContainsKey($forbidden)) {
            throw "Portable ZIP unexpectedly contains: $forbidden"
        }
    }
}

function New-HelloZipPackageArchive {
    param(
        [Parameter(Mandatory = $true)][string]$StagingDirectory,
        [Parameter(Mandatory = $true)][string]$RootName,
        [Parameter(Mandatory = $true)][string]$ZipPath
    )
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stagingRoot = [System.IO.Path]::GetFullPath($StagingDirectory).TrimEnd('\')
    # Q6: fixed entry order and timestamp so the same staged bytes always produce the same ZIP.
    # Use local midnight: ZIP stores DOS local time, so this writes 2000-01-01 00:00 in every timezone.
    $fixedTimestamp = [DateTimeOffset]::new([DateTime]::new(2000, 1, 1, 0, 0, 0, [DateTimeKind]::Local))
    $archive = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $items = New-Object System.Collections.ArrayList
        foreach ($file in @(Get-ChildItem -LiteralPath $stagingRoot -Recurse -File -Force)) {
            $relative = $file.FullName.Substring($stagingRoot.Length + 1)
            [void]$items.Add([pscustomobject]@{
                File = $file
                EntryName = $RootName + '/' + $relative.Replace('\', '/')
            })
        }
        $sorted = @($items | Sort-Object -Property EntryName -CaseSensitive)
        foreach ($item in $sorted) {
            $file = $item.File
            $entry = $archive.CreateEntry($item.EntryName, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $fixedTimestamp
            $entryStream = $entry.Open()
            try {
                $inputStream = [System.IO.File]::OpenRead($file.FullName)
                try { $inputStream.CopyTo($entryStream) } finally { $inputStream.Dispose() }
            } finally {
                $entryStream.Dispose()
            }
        }
    } finally {
        $archive.Dispose()
    }
}

function Write-HelloZipPortablePackage {
    param(
        [Parameter(Mandatory = $true)][string]$StagingDirectory,
        [Parameter(Mandatory = $true)][string]$RootName,
        [Parameter(Mandatory = $true)][string]$ZipPath,
        [Parameter(Mandatory = $true)][string]$HashPath
    )
    $stamp = [guid]::NewGuid().ToString('N')
    $tempZip = Join-Path (Split-Path -Parent $ZipPath) ([System.IO.Path]::GetFileNameWithoutExtension($ZipPath) + ".tmp-$stamp.zip")
    $tempHash = "$HashPath.tmp-$stamp"
    $zipCommitted = $false
    try {
        New-HelloZipPackageArchive -StagingDirectory $StagingDirectory -RootName $RootName -ZipPath $tempZip
        Assert-HelloZipPortableZip -ZipPath $tempZip -RootName $RootName
        $hash = (Get-FileHash -LiteralPath $tempZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $size = (Get-Item -LiteralPath $tempZip).Length
        $hashLine = "$hash  $([System.IO.Path]::GetFileName($ZipPath))`r`n"
        [System.IO.File]::WriteAllText($tempHash, $hashLine, [System.Text.Encoding]::ASCII)
        Move-Item -LiteralPath $tempZip -Destination $ZipPath -Force
        $zipCommitted = $true
        Move-Item -LiteralPath $tempHash -Destination $HashPath -Force
        Write-Host "Portable package: $ZipPath" -ForegroundColor Green
        Write-Host ("Size: {0:N0} bytes" -f $size)
        Write-Host "SHA-256: $hash"
        Write-Host "SHA file: $HashPath"
    } catch {
        if ($zipCommitted -and (Test-Path -LiteralPath $HashPath -PathType Leaf)) {
            Remove-Item -LiteralPath $HashPath -Force -ErrorAction SilentlyContinue
        }
        throw
    } finally {
        foreach ($temp in @($tempZip, $tempHash)) {
            if (Test-Path -LiteralPath $temp -PathType Leaf) {
                Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
            }
        }
    }
}

function Get-HelloZipSha256Lower {
    param([Parameter(Mandatory = $true)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Write-HelloZipPayloadManifest {
    param(
        [Parameter(Mandatory = $true)][string]$PayloadDirectory,
        [Parameter(Mandatory = $true)][string]$ManifestPath,
        [Parameter(Mandatory = $true)][string]$Version
    )
    $payloadRoot = [System.IO.Path]::GetFullPath($PayloadDirectory).TrimEnd('\')
    $lines = New-Object System.Collections.ArrayList
    [void]$lines.Add("# HelloZip $Version installer payload manifest")
    [void]$lines.Add('# sha256  relative-path (forward slashes)')
    $files = @(Get-ChildItem -LiteralPath $payloadRoot -Recurse -File -Force | Sort-Object FullName)
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payloadRoot.Length + 1).Replace('\', '/')
        $hash = Get-HelloZipSha256Lower -Path $file.FullName
        [void]$lines.Add("$hash  $relative")
    }
    $temp = "$ManifestPath.tmp-" + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($temp, (($lines -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $temp -Destination $ManifestPath -Force
}

function Write-HelloZipSha256Sums {
    param(
        [Parameter(Mandatory = $true)][string]$PackageRoot,
        [Parameter(Mandatory = $true)][string[]]$FileNames,
        [Parameter(Mandatory = $true)][string]$OutputPath
    )
    $lines = New-Object System.Collections.ArrayList
    foreach ($name in ($FileNames | Sort-Object -Unique)) {
        $path = Join-Path $PackageRoot $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Checksum target not found: $path"
        }
        $hash = Get-HelloZipSha256Lower -Path $path
        [void]$lines.Add("$hash  $name")
    }
    $temp = "$OutputPath.tmp-" + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($temp, (($lines -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $temp -Destination $OutputPath -Force
}

function Get-HelloZipGitBuildState {
    # Provenance for SIGNING.txt only. Packaging is intentionally NOT blocked on
    # a clean tree so audit/experiment builds remain possible; release artifacts
    # must still be rebuilt from a clean commit (docs\RELEASING.md).
    $state = @{ Commit = ''; Dirty = $null }
    try {
        $git = Get-Command 'git.exe' -ErrorAction SilentlyContinue
        if ($null -eq $git) { return $state }
        $commit = (& $git.Source -C $root rev-parse HEAD 2>$null | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-fA-F]{40}$') { return $state }
        $state.Commit = $commit.ToLowerInvariant()
        $status = @(& $git.Source -C $root status --porcelain --untracked-files=normal 2>$null)
        if ($LASTEXITCODE -eq 0) { $state.Dirty = ($status.Count -gt 0) }
    } catch {
        # Git metadata is informational; never fail packaging because of it.
    }
    return $state
}

# Version comes from Directory.Build.props so assembly, MSI, Burn EXE and portable ZIP stay aligned.
[xml]$buildProps = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8
$expectedVersion = [string]$buildProps.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($expectedVersion)) {
    throw 'Directory.Build.props does not define Version.'
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $expectedVersion
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must be a three-part numeric version: '$Version'"
}
if ($Version -ne $expectedVersion) {
    throw "Requested version '$Version' does not match Directory.Build.props version '$expectedVersion'."
}
$buildSource = Get-HelloZipGitBuildState

# A clean package build must not let stale current-version manifests make the
# pre-build Verify run fail because their generated WiX include is gone (or,
# worse, validate a new include against an old manifest). Drop only those two
# derived manifests; the subsequent build regenerates both from the real payload.
if ($Clean) {
    foreach ($staleManifestName in @(
        "HelloZip-$Version-x64-manifest.txt",
        "HelloZip-$Version-x64-selfcontained-manifest.txt"
    )) {
        $staleManifest = Join-Path $packageRoot $staleManifestName
        if (Test-Path -LiteralPath $staleManifest -PathType Leaf) {
            Remove-Item -LiteralPath $staleManifest -Force
        }
    }
}

$verifyArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'Verify-HelloZip.ps1'))
if ($Clean) { $verifyArgs += '-Clean' }
& powershell.exe @verifyArgs
if ($LASTEXITCODE -ne 0) {
    throw "Verification failed; packaging aborted (exit code $LASTEXITCODE)."
}

$appDir = Join-Path $root 'src\HelloZip\bin\Release\net10.0-windows'
$appExe = Join-Path $appDir 'HelloZip.exe'
$cliDir = Join-Path $root 'src\HelloZip.Cli\bin\Release\net10.0-windows'
$cliExe = Join-Path $cliDir 'hz.exe'
if (-not (Test-Path -LiteralPath $appExe -PathType Leaf)) {
    throw "Release app output not found: $appDir"
}
if (-not (Test-Path -LiteralPath $cliExe -PathType Leaf)) {
    throw "Release CLI output not found: $cliDir"
}
$productVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($appExe).ProductVersion
if ($productVersion -ne $Version) {
    throw "Built app ProductVersion '$productVersion' must equal package version '$Version' exactly (no source-revision suffix; Directory.Build.props sets IncludeSourceRevisionInInformationalVersion=false). Rebuild after changing Directory.Build.props."
}
$cliProductVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($cliExe).ProductVersion
if ($cliProductVersion -ne $Version) {
    throw "Built CLI ProductVersion '$cliProductVersion' must equal package version '$Version' exactly (no source-revision suffix). Rebuild after changing Directory.Build.props."
}
$buildSourceState = 'unknown'
if ($buildSource.Dirty -eq $true) {
    $buildSourceState = 'dirty'
    Write-Warning "Working tree has uncommitted changes (HEAD $($buildSource.Commit)). This run is NOT a release build: commit everything, tag v$Version on the clean commit, then rebuild with -Clean and re-verify the hashes. SIGNING.txt records the source state."
} elseif ($buildSource.Dirty -eq $false) {
    $buildSourceState = 'clean'
    Write-Host "Build source: clean tree at commit $($buildSource.Commit); app ProductVersion=$productVersion (no commit suffix)."
}

$shellExtDll = Join-Path $root 'artifacts\native\x64\Release\HelloZip.ShellExtension.dll'
if (-not (Test-Path -LiteralPath $shellExtDll -PathType Leaf)) {
    throw "Shell extension output not found: $shellExtDll"
}
$buildInstallersScript = Join-Path $PSScriptRoot 'Build-HelloZipInstallers.ps1'
if (-not (Test-Path -LiteralPath $buildInstallersScript -PathType Leaf)) {
    throw "Installer builder script not found: $buildInstallersScript"
}

if (-not (Test-Path -LiteralPath $packageRoot -PathType Container)) {
    New-Item -ItemType Directory -Path $packageRoot -Force | Out-Null
}
$folderName = "HelloZip-$Version-x64"
$portableStaging = Assert-UnderPackageRoot (Join-Path $stagingBase $folderName) 'portable staging'
$installerStaging = Assert-UnderPackageRoot (Join-Path $stagingBase ($folderName + '-msi-payload')) 'installer payload staging'
$zipPath = Assert-UnderPackageRoot (Join-Path $packageRoot ($folderName + '-portable.zip')) 'portable zip'
$hashPath = "$zipPath.sha256"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$signingEnabled = -not [string]::IsNullOrWhiteSpace($CertificateThumbprint)
if (-not $signingEnabled -and -not [string]::IsNullOrWhiteSpace($SignTool)) {
    throw '-SignTool requires -CertificateThumbprint.'
}
if ($AllowUntrustedTestCertificate -and -not $signingEnabled) {
    throw '-AllowUntrustedTestCertificate requires -CertificateThumbprint (it is a test-only signing option).'
}
$signToolPath = ''
if ($signingEnabled) {
    if ([string]::IsNullOrWhiteSpace($TimestampServer)) {
        throw 'TimestampServer must not be empty when signing is enabled.'
    }
    $signToolPath = Resolve-HelloZipSignTool -Requested $SignTool
}

# Known outputs for this version. They are also the exact allow-list used to roll back a
# failed packaging run so a half-finished build never mixes new binaries with old
# checksums/disclosures. Nothing outside this list (sources, other versions, logs) is touched.
$producedMsiPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64.msi")) 'msi package'
$producedSetupPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-setup.exe")) 'setup package'
$producedSelfMsiPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-selfcontained.msi")) 'self-contained msi package'
$producedSelfSetupPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-selfcontained-setup.exe")) 'self-contained setup package'
$producedManifestPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-manifest.txt")) 'payload manifest'
$producedSelfManifestPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-selfcontained-manifest.txt")) 'self-contained payload manifest'
$producedSumsPath = Assert-UnderPackageRoot (Join-Path $packageRoot 'SHA256SUMS.txt') 'checksum summary'
$producedSigningNotePath = Assert-UnderPackageRoot (Join-Path $packageRoot 'SIGNING.txt') 'signing note'
$producedArtifacts = @(
    $zipPath, $hashPath,
    $producedMsiPath, "$producedMsiPath.sha256",
    $producedSetupPath, "$producedSetupPath.sha256",
    $producedSelfMsiPath, "$producedSelfMsiPath.sha256",
    $producedSelfSetupPath, "$producedSelfSetupPath.sha256",
    $producedManifestPath, $producedSelfManifestPath,
    $producedSumsPath, $producedSigningNotePath
)

try {
    New-Item -ItemType Directory -Path $portableStaging -Force | Out-Null
    Copy-RuntimePayload -SourceAppDir $appDir -DestinationDir $portableStaging
    Copy-RuntimePayload -SourceAppDir $cliDir -DestinationDir $portableStaging

    foreach ($relative in $disclosureDocs) {
        $destination = Join-Path $portableStaging $relative
        if (-not (Test-Path -LiteralPath $destination -PathType Leaf)) {
            $source = Join-Path $root $relative
            if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                throw "Required provenance/license file not found in App output or repository: $relative"
            }
            $parent = Split-Path -Parent $destination
            if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
                New-Item -ItemType Directory -Path $parent -Force | Out-Null
            }
            Copy-Item -LiteralPath $source -Destination $destination -Force
        }
    }

    $requiredRuntime = @(
        'HelloZip.exe', 'HelloZip.dll', 'HelloZip.deps.json', 'HelloZip.runtimeconfig.json',
        'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\7z.dll', 'engine\7z-official.dll',
        'engine\7z.sfx', 'engine\7zCon.sfx',
        'hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json',
        'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json',
        'licenses\7z-LICENSE.txt', 'licenses\7z-LICENSE-official.txt',
        'THIRD_PARTY_NOTICES.md', 'PROVENANCE.md', 'third_party\MoreModern7Zip\LICENSE.md',
        'third_party\NanaZip\LICENSE.md', 'third_party\BLAKE3\LICENSE.txt', 'third_party\xxHash\LICENSE.txt'
    )
    foreach ($required in $requiredRuntime) {
        if (-not (Test-Path -LiteralPath (Join-Path $portableStaging $required) -PathType Leaf)) {
            throw "Staged runtime payload is missing required file: $required"
        }
    }
    Assert-HelloZipPinnedEngineFiles -Directory $portableStaging

    # --- 1. Portable ZIP (always updated for every version) ---
    $readmeLines = @(
        "HelloZip $Version (portable x64)",
        '=================================',
        '',
        'A lightweight Windows archive manager (x64, .NET 10 Desktop Runtime required).',
        'Repository: https://github.com/CMOS4000/HelloZip',
        '',
        'IMPORTANT: Extract the portable build to a writable folder before running (or use --data-dir <folder> to choose a writable data folder).',
        '',
        'Requirements',
        '------------',
        'Windows 10/11 x64 with .NET 10 Desktop Runtime (or .NET 10 SDK).',
        '',
        'Start (Portable)',
        '----------------',
        'Extract the whole ZIP, then run HelloZip.exe directly.',
        'This package contains portable.mode, so settings and the password book are stored in',
        'the data folder next to the executable (data\profile.json). Portable mode never reads or writes',
        'HKCU\Software\HelloZip and does not register the shell extension or file associations.',
        'Password-book entries are protected on save with Windows DPAPI (CurrentUser) and stored as',
        'base64 ciphertext in profile.json. Only the same Windows user on the same machine can decrypt',
        'them, so copying the folder to another PC or user does not carry the saved passwords.',
        'A legacy plaintext Entries value is automatically migrated and cleared when writable.',
        '',
        'System Integration (Installer)',
        '------------------------------',
        "If you want Start Menu shortcut, classic Explorer context menu (Windows 11: 'Show more options')",
        "and per-user file-association capabilities, install HelloZip-$Version-x64.msi",
        "(or HelloZip-$Version-x64-setup.exe) instead of the portable ZIP.",
        '',
        'SFX Note',
        '--------',
        'Official 7-Zip 26.06 bare SFX stubs are bundled under engine\ (7z.sfx and 7zCon.sfx, pinned by SHA-256),',
        'so self-extracting .exe archives work without any manual setup. You may still choose another bare PE',
        '7z.sfx / 7zCon.sfx module in Advanced Options.',
        '',
        'Command line',
        '------------',
        'hz.exe <command> ...     Standalone console CLI (no WPF dependency; run hz.exe --help).',
        '  Commands: hz l / t / x / a / d / rn / combine / h / formats / diag; exit codes 0/1/2/3 are documented in help.',
        '  Usage: hz l <archive> [--json] | t <archive> | x <archive> [-o <dir>] [--strip] [--overwrite|--skip|--rename]',
        '         hz a <output> <inputs...> [-f <fmt>] [-m <method>] [-l <level>] [-d <dict>] [-t <threads>] [-v <vol>] [--append|--overwrite]',
        '         hz d <archive> <index>... | rn <archive> <index> <newRelativePath> | combine <first.001> [-o <output>]',
        '         hz h <file> [--algo crc32|crc64|sha1|sha256|blake3|xxhash64] | formats [--json] | diag',
        '  hz a wraps directories/multiple inputs in TAR first for stream formats (.tar.zst etc.); unknown output extensions default to 7z.',
        '  Each option may be given at most once (short/long aliases are the same option; repeated options exit 2).',
        '  Human-readable stdout/stderr escapes control and bidi format characters in file names/paths as \xNN/\uNNNN; --json keeps raw strings.',
        'HelloZip.exe <file-or-folder>',
        'HelloZip.exe --open <file-or-folder>',
        'HelloZip.exe --compress <paths...>',
        'HelloZip.exe --extract <archive>',
        'HelloZip.exe --smart-extract <archives...>',
        'HelloZip.exe --smart-extract-to-folder <archives...>',
        'HelloZip.exe --test <archive>',
        'HelloZip.exe --hash <file>',
        '--data-dir <directory>   Use an isolated JSON profile instead of the default backend.',
        '--self-test <report>     Run the non-interactive startup self-test.',
        '',
        'Engine isolation',
        '----------------',
        'HelloZip.exe and hz.exe run archive parsing, extraction, creation and hashing in HelloZip.Worker.exe.',
        'The worker is a separate same-user process with a random private pipe, Job Object kill-on-close and',
        'child-process restriction. If it crashes, the host reports the exit code and can open a fresh worker.',
        '',
        'License',
        '-------',
        'Official 7-Zip 26.06 and 7-Zip ZS 26.05 / v1.5.7 R1 notices are in licenses/.',
        'Both engine/7z-official.dll and engine/7z.dll are mandatory and dynamically loaded.',
        'All LZX-capable formats (CAB, CHM, HXS/LIT, WIM/SWM/ESD/PPKG) are always decoded by the official 26.06 backend; the ZS 26.05 backend never invokes any LZX handler.',
        'See THIRD_PARTY_NOTICES.md, PROVENANCE.md, third_party\ and licenses/ for details.',
        'The ZS 26.05 binary remains pinned for its extra codecs; the official 26.06 backend handles all LZX-capable formats.'
    )
    [System.IO.File]::WriteAllText((Join-Path $portableStaging 'README-PORTABLE.txt'), (($readmeLines -join "`r`n") + "`r`n"), $utf8NoBom)
    [System.IO.File]::WriteAllText((Join-Path $portableStaging 'portable.mode'), "HelloZip portable profile mode`r`n", $utf8NoBom)

    if ($signingEnabled) {
        Write-Host '==> Signing portable staging application binaries (single shared signable list)' -ForegroundColor Cyan
        Invoke-HelloZipSignPayload -PayloadDirectory $portableStaging -Version $Version `
            -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer `
            -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
    }

    Write-HelloZipPortablePackage -StagingDirectory $portableStaging -RootName $folderName -ZipPath $zipPath -HashPath $hashPath

    # --- 2. Installer payload -> MSI + Burn EXE bundle (no scripts, no portable.mode) ---
    New-Item -ItemType Directory -Path $installerStaging -Force | Out-Null
    Get-ChildItem -LiteralPath $portableStaging -Force | Where-Object {
        $_.Name -ne 'portable.mode' -and $_.Name -ne 'README-PORTABLE.txt'
    } | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $installerStaging $_.Name) -Recurse -Force
    }
    $shellVersionDir = Join-Path $installerStaging ("shell\$Version")
    New-Item -ItemType Directory -Path $shellVersionDir -Force | Out-Null
    Copy-Item -LiteralPath $shellExtDll -Destination (Join-Path $shellVersionDir 'HelloZip.ShellExtension.dll') -Force
    Assert-HelloZipPinnedEngineFiles -Directory $installerStaging

    # Ship per-format .ico files under icons\ for Explorer DefaultIcon ProgIDs (MSI only; portable ZIP stays minimal).
    $formatIconSource = Join-Path $root 'src\HelloZip\Assets\FormatIcons'
    $formatIconDest = Join-Path $installerStaging 'icons'
    New-Item -ItemType Directory -Path $formatIconDest -Force | Out-Null
    $referencedIcons = @(
        '7z', 'apfs', 'arj', 'bz2', 'cab', 'cpio', 'deb', 'dmg', 'fat', 'gz', 'hfs', 'iso',
        'jar', 'lzh', 'lzma', 'ntfs', 'rar', 'rpm', 'split', 'squashfs', 'tar', 'vhd', 'war',
        'wim', 'xar', 'xz', 'z', 'zip', 'zst'
    )
    foreach ($iconKey in $referencedIcons) {
        $srcIcon = Join-Path $formatIconSource ($iconKey + '.ico')
        if (-not (Test-Path -LiteralPath $srcIcon -PathType Leaf)) {
            throw "Format icon not found: $srcIcon"
        }
        Copy-Item -LiteralPath $srcIcon -Destination (Join-Path $formatIconDest ($iconKey + '.ico')) -Force
    }

    Write-InstallReadme -Path (Join-Path $installerStaging 'README-INSTALL.txt') -Version $Version `
        -MsiName "HelloZip-$Version-x64.msi" -SetupName "HelloZip-$Version-x64-setup.exe" -SelfContained $false

    if ($signingEnabled) {
        Write-Host '==> Signing framework-dependent installer staging (application binaries + versioned shell extension) before writing the manifest and MSI' -ForegroundColor Cyan
        Invoke-HelloZipSignPayload -PayloadDirectory $installerStaging -Version $Version `
            -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer `
            -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
    }

    $manifestPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-manifest.txt")) 'payload manifest'
    Write-HelloZipPayloadManifest -PayloadDirectory $installerStaging -ManifestPath $manifestPath -Version $Version

    Write-Host ''
    Write-Host '==> Building framework-dependent MSI and Burn EXE installers (WiX v5)' -ForegroundColor Cyan
    $frameworkBuildArgs = @{ Version = $Version; PayloadDir = $installerStaging; OutputDirectory = $packageRoot }
    if ($signingEnabled) {
        # Build-HelloZipInstallers signs the MSI before embedding it into the Burn bundle and
        # signs the resulting Setup EXE. Package must not modify either MSI afterwards.
        $frameworkBuildArgs.SignTool = $signToolPath
        $frameworkBuildArgs.CertificateThumbprint = $CertificateThumbprint
        $frameworkBuildArgs.TimestampServer = $TimestampServer
        if ($AllowUntrustedTestCertificate) { $frameworkBuildArgs.AllowUntrustedTestCertificate = $true }
    }
    & $buildInstallersScript @frameworkBuildArgs
    Write-Host ''

    $msiPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64.msi")) 'msi package'
    $setupPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-setup.exe")) 'setup package'

    # --- 3. Self-contained installer variant (bundles the .NET 10 Desktop Runtime) ---
    Write-Host ''
    Write-Host '==> Publishing self-contained payload (bundled .NET 10 runtime)' -ForegroundColor Cyan
    $selfContainedStaging = Assert-UnderPackageRoot (Join-Path $stagingBase ($folderName + '-selfcontained-payload')) 'self-contained payload staging'
    $selfAppPublish = Join-Path $stagingBase 'sc-publish-app'
    $selfCliPublish = Join-Path $stagingBase 'sc-publish-cli'
    $selfWorkerPublish = Join-Path $stagingBase 'sc-publish-worker'
    New-Item -ItemType Directory -Path $selfContainedStaging -Force | Out-Null
    Publish-SelfContainedProject -ProjectPath $appProj -OutputDirectory $selfAppPublish -LogName 'publish-selfcontained-app.log'
    Publish-SelfContainedProject -ProjectPath $cliProj -OutputDirectory $selfCliPublish -LogName 'publish-selfcontained-cli.log'
    Publish-SelfContainedProject -ProjectPath $workerProj -OutputDirectory $selfWorkerPublish -LogName 'publish-selfcontained-worker.log'
    Copy-SelfContainedPublishFiles -SourceDirectory $selfAppPublish -DestinationDirectory $selfContainedStaging
    foreach ($name in @('hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json')) {
        Copy-Item -LiteralPath (Join-Path $selfCliPublish $name) -Destination (Join-Path $selfContainedStaging $name) -Force
    }
    foreach ($name in @('HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json')) {
        Copy-Item -LiteralPath (Join-Path $selfWorkerPublish $name) -Destination (Join-Path $selfContainedStaging $name) -Force
    }
    foreach ($relative in $disclosureDocs) {
        $destination = Join-Path $selfContainedStaging $relative
        if (-not (Test-Path -LiteralPath $destination -PathType Leaf)) {
            $source = Join-Path $root $relative
            if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                throw "Required provenance/license file not found in repository: $relative"
            }
            $parent = Split-Path -Parent $destination
            if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
                New-Item -ItemType Directory -Path $parent -Force | Out-Null
            }
            Copy-Item -LiteralPath $source -Destination $destination -Force
        }
    }
    $selfShellVersionDir = Join-Path $selfContainedStaging ("shell\$Version")
    New-Item -ItemType Directory -Path $selfShellVersionDir -Force | Out-Null
    Copy-Item -LiteralPath $shellExtDll -Destination (Join-Path $selfShellVersionDir 'HelloZip.ShellExtension.dll') -Force
    $selfFormatIconDest = Join-Path $selfContainedStaging 'icons'
    New-Item -ItemType Directory -Path $selfFormatIconDest -Force | Out-Null
    foreach ($iconKey in $referencedIcons) {
        Copy-Item -LiteralPath (Join-Path $formatIconSource ($iconKey + '.ico')) -Destination (Join-Path $selfFormatIconDest ($iconKey + '.ico')) -Force
    }
    Write-InstallReadme -Path (Join-Path $selfContainedStaging 'README-INSTALL.txt') -Version $Version `
        -MsiName "HelloZip-$Version-x64-selfcontained.msi" -SetupName "HelloZip-$Version-x64-selfcontained-setup.exe" -SelfContained $true

    if ($signingEnabled) {
        Write-Host '==> Signing self-contained installer staging (application binaries + versioned shell extension) before writing the manifest and MSI' -ForegroundColor Cyan
        Invoke-HelloZipSignPayload -PayloadDirectory $selfContainedStaging -Version $Version `
            -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer `
            -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
    }

    foreach ($required in @(
        'HelloZip.exe', 'HelloZip.dll', 'HelloZip.deps.json', 'HelloZip.runtimeconfig.json',
        'HelloZip.Core.dll', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll',
        'PresentationFramework.dll', 'WindowsBase.dll', 'engine\HelloZip.Engine.dll', 'engine\7z.dll',
        'engine\7z-official.dll', 'engine\7z.sfx', 'engine\7zCon.sfx',
        'hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json',
        'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json',
        "shell\$Version\HelloZip.ShellExtension.dll", 'icons\7z.ico', 'icons\zip.ico', 'README-INSTALL.txt',
        'THIRD_PARTY_NOTICES.md', 'PROVENANCE.md'
    )) {
        if (-not (Test-Path -LiteralPath (Join-Path $selfContainedStaging $required) -PathType Leaf)) {
            throw "Self-contained payload is missing required file: $required"
        }
    }
    Assert-HelloZipPinnedEngineFiles -Directory $selfContainedStaging
    Assert-SelfContainedRuntimeConfig -Path (Join-Path $selfContainedStaging 'HelloZip.runtimeconfig.json') -Label 'HelloZip.exe'
    Assert-SelfContainedRuntimeConfig -Path (Join-Path $selfContainedStaging 'hz.runtimeconfig.json') -Label 'hz.exe'
    Assert-SelfContainedRuntimeConfig -Path (Join-Path $selfContainedStaging 'HelloZip.Worker.runtimeconfig.json') -Label 'HelloZip.Worker.exe'
    $selfAppConfig = Get-Content -LiteralPath (Join-Path $selfContainedStaging 'HelloZip.runtimeconfig.json') -Raw -Encoding UTF8
    if ($selfAppConfig -notmatch 'Microsoft\.WindowsDesktop\.App') {
        throw 'Self-contained HelloZip.runtimeconfig.json does not declare the bundled Microsoft.WindowsDesktop.App runtime.'
    }
    $badSelfFiles = @()
    foreach ($selfFile in @(Get-ChildItem -LiteralPath $selfContainedStaging -Recurse -File -Force)) {
        $rel = $selfFile.FullName.Substring($selfContainedStaging.Length + 1)
        if ($rel -match '\.(pdb|xml|log|ps1)$' -or $rel -match '(^|\\)(portable\.mode|README-PORTABLE\.txt)$' -or $rel -ieq 'HelloZip.ShellExtension.dll') {
            $badSelfFiles += $rel
        }
    }
    if ($badSelfFiles.Count -gt 0) {
        throw "Self-contained payload contains forbidden files: $($badSelfFiles -join ', ')"
    }
    $selfManifestPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-selfcontained-manifest.txt")) 'self-contained payload manifest'
    Write-HelloZipPayloadManifest -PayloadDirectory $selfContainedStaging -ManifestPath $selfManifestPath -Version $Version

    Write-Host ''
    Write-Host '==> Building self-contained MSI and Burn EXE installers (WiX v5)' -ForegroundColor Cyan
    $selfContainedBuildArgs = @{ Version = $Version; PayloadDir = $selfContainedStaging; OutputDirectory = $packageRoot; SelfContained = $true }
    if ($signingEnabled) {
        $selfContainedBuildArgs.SignTool = $signToolPath
        $selfContainedBuildArgs.CertificateThumbprint = $CertificateThumbprint
        $selfContainedBuildArgs.TimestampServer = $TimestampServer
        if ($AllowUntrustedTestCertificate) { $selfContainedBuildArgs.AllowUntrustedTestCertificate = $true }
    }
    & $buildInstallersScript @selfContainedBuildArgs
    Write-Host ''

    $selfMsiPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-selfcontained.msi")) 'self-contained msi package'
    $selfSetupPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-selfcontained-setup.exe")) 'self-contained setup package'
    foreach ($artifact in @($zipPath, $msiPath, $setupPath, $manifestPath, $selfMsiPath, $selfSetupPath, $selfManifestPath)) {
        if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
            throw "Expected package artifact was not produced: $artifact"
        }
    }
    if ($signingEnabled) {
        # The MSI and Setup EXE were signed by Build-HelloZipInstallers: the MSI is signed
        # BEFORE it is embedded into the Burn bundle. Never re-sign artifacts here, otherwise
        # the Setup's embedded MSI would no longer match the standalone signed MSI.
        Write-Host '==> Verifying Authenticode signatures on both MSI/Setup pairs (signed by Build-HelloZipInstallers before Burn embedding)' -ForegroundColor Cyan
        foreach ($signedArtifact in @($msiPath, $setupPath, $selfMsiPath, $selfSetupPath)) {
            Assert-HelloZipSignedFile -Path $signedArtifact -Thumbprint $CertificateThumbprint -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
        }
    }

    # Recompute every per-artifact .sha256 from final bytes (after optional signing) and write the
    # single summary SHA256SUMS.txt covering ZIP, both MSI/Setup variants and both payload manifests.
    foreach ($pair in @(
        @{ Path = $zipPath; Hash = "$zipPath.sha256" },
        @{ Path = $msiPath; Hash = "$msiPath.sha256" },
        @{ Path = $setupPath; Hash = "$setupPath.sha256" },
        @{ Path = $selfMsiPath; Hash = "$selfMsiPath.sha256" },
        @{ Path = $selfSetupPath; Hash = "$selfSetupPath.sha256" }
    )) {
        $hash = Get-HelloZipSha256Lower -Path $pair.Path
        $hashLine = "$hash  $([System.IO.Path]::GetFileName($pair.Path))`r`n"
        [System.IO.File]::WriteAllText($pair.Hash, $hashLine, [System.Text.Encoding]::ASCII)
    }
    $sumsPath = Assert-UnderPackageRoot (Join-Path $packageRoot 'SHA256SUMS.txt') 'checksum summary'
    Write-HelloZipSha256Sums -PackageRoot $packageRoot -FileNames @(
        [System.IO.Path]::GetFileName($zipPath),
        [System.IO.Path]::GetFileName($msiPath),
        [System.IO.Path]::GetFileName($setupPath),
        [System.IO.Path]::GetFileName($manifestPath),
        [System.IO.Path]::GetFileName($selfMsiPath),
        [System.IO.Path]::GetFileName($selfSetupPath),
        [System.IO.Path]::GetFileName($selfManifestPath)
    ) -OutputPath $sumsPath

    $signingNotePath = Assert-UnderPackageRoot (Join-Path $packageRoot 'SIGNING.txt') 'signing note'
    $sourceDescription = "source commit unknown (git metadata unavailable); app ProductVersion $productVersion"
    if (-not [string]::IsNullOrWhiteSpace($buildSource.Commit)) {
        $sourceDescription = "source commit $($buildSource.Commit); working tree $buildSourceState; app ProductVersion $productVersion"
    }
    $portableSignedList = ($script:HelloZipSignablePayloadRelativePaths -join ', ')
    $installerSignedList = (($script:HelloZipSignablePayloadRelativePaths + @("shell\$Version\HelloZip.ShellExtension.dll")) -join ', ')
    $msiName = [System.IO.Path]::GetFileName($msiPath)
    $setupName = [System.IO.Path]::GetFileName($setupPath)
    $selfMsiName = [System.IO.Path]::GetFileName($selfMsiPath)
    $selfSetupName = [System.IO.Path]::GetFileName($selfSetupPath)
    $zipName = [System.IO.Path]::GetFileName($zipPath)
    $frameworkManifestName = [System.IO.Path]::GetFileName($manifestPath)
    $selfManifestName = [System.IO.Path]::GetFileName($selfManifestPath)
    if ($signingEnabled) {
        $signedStatus = if ($AllowUntrustedTestCertificate) {
            "HelloZip $Version Authenticode signing status: SIGNED WITH UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE"
        } else {
            "HelloZip $Version Authenticode signing status: SIGNED"
        }
        $signingNote = @(
            $signedStatus,
            "Certificate thumbprint (SHA-1): $CertificateThumbprint",
            "Digest: SHA256; RFC 3161 timestamp server: $TimestampServer",
            "Build provenance: $sourceDescription (no source-revision suffix is embedded; Directory.Build.props sets IncludeSourceRevisionInInformationalVersion=false).",
            "Signed installer containers: $msiName, $setupName, $selfMsiName, $selfSetupName.",
            "Each Setup EXE embeds the exact signed MSI of its own variant: the MSI is signed before the Burn bundle is built and is not modified afterwards ($msiName is embedded in $setupName; $selfMsiName is embedded in $selfSetupName).",
            "Signed project binaries in the portable ZIP ($zipName; the ZIP container itself is not Authenticode-signed): $portableSignedList.",
            "Signed project binaries in the framework-dependent MSI payload ($frameworkManifestName): $installerSignedList.",
            "Signed project binaries in the self-contained MSI payload ($selfManifestName): $installerSignedList.",
            "NOT signed by this certificate (outside its signing scope): engine\7z.dll (7-Zip ZS) and engine\7z-official.dll (official 7-Zip), engine\7z.sfx and engine\7zCon.sfx (official bare SFX stubs), and in the self-contained payload the bundled .NET runtime files. Their integrity is covered only by the payload manifest / SHA256SUMS.txt and any upstream signatures they already carry.",
            'NOT Authenticode-signed: non-PE payload files (JSON configuration, icons, licenses, notices, README files, payload manifests), SHA256SUMS.txt, the per-artifact .sha256 files and this SIGNING.txt.'
        )
        if ($AllowUntrustedTestCertificate) {
            $signingNote += 'CERTIFICATE TRUST: UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE. -AllowUntrustedTestCertificate was explicitly set; the certificate chain is not trusted on this machine and only NotTrusted/UnknownError from that test certificate was accepted. Do not publish or distribute these artifacts. Re-run with a trusted release certificate and WITHOUT -AllowUntrustedTestCertificate.'
            $signingNote += 'Verify with: Get-AuthenticodeSignature <file>; these test signatures are expected to report NotTrusted/UnknownError (not Valid), which is why this file is explicitly marked UNTRUSTED / NOT FOR RELEASE.'
        } else {
            $signingNote += 'Certificate trust: every verified signature had Authenticode Status=Valid (trusted chain, matching file hash and valid certificate) on the build machine.'
            $signingNote += 'Verify with: Get-AuthenticodeSignature <file> (Status must be Valid on a machine trusting the certificate).'
        }
    } else {
        $signingNote = @(
            "HelloZip $Version Authenticode signing status: UNSIGNED",
            "These artifacts ($zipName, $msiName, $setupName, $selfMsiName, $selfSetupName) were built from source without Authenticode code signing.",
            ('No project-owned payload binary was signed either: HelloZip.exe, HelloZip.dll, HelloZip.Core.dll, hz.exe, hz.dll, HelloZip.Worker.exe, HelloZip.Worker.dll, engine\HelloZip.Engine.dll and shell\' + $Version + '\HelloZip.ShellExtension.dll (installer payloads only).'),
            'Third-party engine files (engine\7z.dll, engine\7z-official.dll, engine\7z.sfx, engine\7zCon.sfx) and bundled .NET runtime files were not signed by this build. The portable ZIP container, manifests and checksum texts are not Authenticode-signed.',
            "Build provenance: $sourceDescription (no source-revision suffix is embedded; IncludeSourceRevisionInInformationalVersion=false).",
            'Verify integrity with SHA256SUMS.txt (and the per-artifact .sha256 files) before running.',
            'Maintainers: re-run tools\Package-HelloZip.ps1 with -CertificateThumbprint <sha1> (and optional -SignTool/-TimestampServer) to produce signed artifacts.'
        )
    }
    [System.IO.File]::WriteAllText($signingNotePath, (($signingNote -join "`r`n") + "`r`n"), $utf8NoBom)
    if ($signingEnabled) {
        if ($AllowUntrustedTestCertificate) {
            Write-Warning "Signing: UNTRUSTED TEST CERTIFICATE $CertificateThumbprint - NOT FOR RELEASE (recorded in SIGNING.txt). Use a trusted release certificate without -AllowUntrustedTestCertificate."
        } else {
            Write-Host "Signing: signed with certificate $CertificateThumbprint (SHA256 + timestamp; all signatures Valid)" -ForegroundColor Green
        }
    } else {
        Write-Host 'Signing: UNSIGNED (disclosed in SIGNING.txt; SHA-256 published in SHA256SUMS.txt)' -ForegroundColor Yellow
    }
    Write-Host "Checksum summary: $sumsPath"
    Write-Host "Payload manifest (framework-dependent): $manifestPath"
    Write-Host "Payload manifest (self-contained): $selfManifestPath"
} catch {
    # Failure atomicity: never leave a partial package (new ZIP/MSI/Setup beside old
    # checksums/manifests/SIGNING.txt) for this version. Remove only the explicit
    # current-version outputs listed in $producedArtifacts; never touch sources, logs,
    # other versions or unrelated files. The original exception is rethrown below.
    $cleanupFailures = New-Object System.Collections.ArrayList
    foreach ($artifactPath in @($producedArtifacts)) {
        if (Test-Path -LiteralPath $artifactPath -PathType Leaf) {
            try {
                Remove-Item -LiteralPath $artifactPath -Force -ErrorAction Stop
            } catch {
                [void]$cleanupFailures.Add("$([System.IO.Path]::GetFileName($artifactPath)): $($_.Exception.Message)")
            }
        }
    }
    if ($cleanupFailures.Count -gt 0) {
        Write-Warning ("Packaging failed, and some current-version outputs could not be removed: " + ($cleanupFailures -join '; '))
    } else {
        Write-Warning 'Packaging failed; removed current-version package outputs (.zip/.msi/.exe/.sha256/manifests/SHA256SUMS.txt/SIGNING.txt). Fix the error and re-run Package-HelloZip.ps1; no partial package remains for this version.'
    }
    throw
} finally {
    if (Test-Path -LiteralPath $stagingBase) {
        $resolvedStaging = (Resolve-Path -LiteralPath $stagingBase).Path
        Assert-UnderPackageRoot $resolvedStaging 'staging cleanup' | Out-Null
        if (-not (Test-HelloZipReparsePoint -Path $resolvedStaging)) {
            Remove-Item -LiteralPath $resolvedStaging -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
