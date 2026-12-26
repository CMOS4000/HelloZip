#requires -Version 5.1
<#
.SYNOPSIS
Builds, verifies and packages HelloZip's portable ZIP, MSI installer and Burn EXE bundle.

.DESCRIPTION
Every version build updates both:
  1. HelloZip-<version>-x64-portable.zip (+ .sha256) — clean portable build for quick testing
  2. HelloZip-<version>-x64.msi (+ .sha256)          — per-user Windows Installer package
  3. HelloZip-<version>-x64-setup.exe (+ .sha256)    — WiX Burn bundle wrapping the exact same MSI

The retired PowerShell script installers (Install-HelloZip.ps1 / Uninstall-HelloZip.ps1)
and HelloZip-<version>-x64-setup.zip are no longer produced or shipped.
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [switch]$Clean,
    [string]$SignTool = '',
    [string]$CertificateThumbprint = '',
    [string]$TimestampServer = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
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

function Assert-HelloZipPinnedEngineFiles {
    param([Parameter(Mandatory = $true)][string]$Directory)
    foreach ($pin in @(
        @{ Relative = 'engine\7z.dll'; Hash = $expectedSevenZipSha256; Label = 'ZS 26.05' },
        @{ Relative = 'engine\7z-official.dll'; Hash = $expectedOfficialSevenZipSha256; Label = 'official 26.06' }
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

function Resolve-HelloZipSignTool {
    param([string]$Requested)
    if (-not [string]::IsNullOrWhiteSpace($Requested)) {
        if (-not (Test-Path -LiteralPath $Requested -PathType Leaf)) {
            throw "SignTool was not found at '$Requested'."
        }
        return (Resolve-Path -LiteralPath $Requested).Path
    }
    $command = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
    if ($null -ne $command) { return $command.Source }
    $kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $kitsRoot -PathType Container) {
        $candidates = @(Get-ChildItem -LiteralPath $kitsRoot -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
        if ($candidates.Count -gt 0) { return $candidates[0] }
    }
    throw 'signtool.exe was not found. Install the Windows SDK or pass -SignTool <path>.'
}

function Invoke-HelloZipSignFiles {
    param(
        [Parameter(Mandatory = $true)][string[]]$Files,
        [Parameter(Mandatory = $true)][string]$SignToolPath,
        [Parameter(Mandatory = $true)][string]$Thumbprint,
        [Parameter(Mandatory = $true)][string]$Timestamp
    )
    foreach ($file in $Files) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Signing target not found: $file"
        }
        & $SignToolPath sign /sha1 $Thumbprint /fd SHA256 /tr $Timestamp /td SHA256 $file
        if ($LASTEXITCODE -ne 0) {
            throw "signtool sign failed for '$file' (exit code $LASTEXITCODE)."
        }
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($signature.Status -eq 'NotSigned' -or $null -eq $signature.SignerCertificate) {
            throw "Signing did not produce an Authenticode signature for '$file'."
        }
        if ($signature.SignerCertificate.Thumbprint -ne $Thumbprint) {
            throw "Signed certificate thumbprint mismatch for '$file': expected $Thumbprint, got $($signature.SignerCertificate.Thumbprint)."
        }
        if ($signature.Status -ne 'Valid') {
            Write-Warning "Signature on '$file' is present but chain status is '$($signature.Status)' (expected for a self-signed test certificate)."
        }
    }
}

function Invoke-HelloZipSignBurnBundle {
    param(
        [Parameter(Mandatory = $true)][string]$BundlePath,
        [Parameter(Mandatory = $true)][string]$WixPath,
        [Parameter(Mandatory = $true)][string]$SignToolPath,
        [Parameter(Mandatory = $true)][string]$Thumbprint,
        [Parameter(Mandatory = $true)][string]$Timestamp
    )
    # WiX v5 Burn bundles carry an attached container after the engine; signing the final EXE
    # directly would move the container and make the engine fail to acquire its payload
    # (0x80070002). Detach the engine, sign it, reattach it, then sign the whole bundle.
    $workDir = Join-Path ([System.IO.Path]::GetTempPath()) ("hz-burn-sign-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
    $enginePath = Join-Path $workDir 'engine.exe'
    $reattachedPath = Join-Path $workDir 'bundle-reattached.exe'
    try {
        & $WixPath burn detach $BundlePath -engine $enginePath
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $enginePath -PathType Leaf)) {
            throw "wix burn detach failed for '$BundlePath' (exit code $LASTEXITCODE)."
        }
        Invoke-HelloZipSignFiles -Files @($enginePath) -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp
        & $WixPath burn reattach $BundlePath -engine $enginePath -o $reattachedPath
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $reattachedPath -PathType Leaf)) {
            throw "wix burn reattach failed for '$BundlePath' (exit code $LASTEXITCODE)."
        }
        Copy-Item -LiteralPath $reattachedPath -Destination $BundlePath -Force
        Invoke-HelloZipSignFiles -Files @($BundlePath) -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp
    } finally {
        if (Test-Path -LiteralPath $workDir) {
            Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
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
if ([string]::IsNullOrWhiteSpace($productVersion) -or $productVersion.Split('+')[0] -ne $Version) {
    throw "Built app version '$productVersion' does not match package version '$Version'."
}
$cliProductVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($cliExe).ProductVersion
if ([string]::IsNullOrWhiteSpace($cliProductVersion) -or $cliProductVersion.Split('+')[0] -ne $Version) {
    throw "Built CLI version '$cliProductVersion' does not match package version '$Version'."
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
$signToolPath = ''
if ($signingEnabled) {
    if ([string]::IsNullOrWhiteSpace($TimestampServer)) {
        throw 'TimestampServer must not be empty when signing is enabled.'
    }
    $signToolPath = Resolve-HelloZipSignTool -Requested $SignTool
}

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
        'The bundled 7z.dll backends do not ship 7z.sfx. To build self-extracting .exe archives,',
        'provide a genuine PE 7z.sfx module in Advanced Options or place it at engine\7z.sfx.',
        '',
        'Command line',
        '------------',
        'hz.exe <command> ...     Standalone console CLI (no WPF dependency; run hz.exe --help).',
        '  Commands: hz l / t / x / a / h / formats; exit codes 0/1/2/3 are documented in help.',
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
        'CAB/LZX is always decoded by the official 26.06 backend, never by the older ZS CAB handler.',
        'See THIRD_PARTY_NOTICES.md, PROVENANCE.md, third_party\ and licenses/ for details.',
        'The ZS 26.05 binary remains pinned for its extra codecs; the official 26.06 backend supplies CAB/LZX.'
    )
    [System.IO.File]::WriteAllText((Join-Path $portableStaging 'README-PORTABLE.txt'), (($readmeLines -join "`r`n") + "`r`n"), $utf8NoBom)
    [System.IO.File]::WriteAllText((Join-Path $portableStaging 'portable.mode'), "HelloZip portable profile mode`r`n", $utf8NoBom)

    if ($signingEnabled) {
        Write-Host '==> Signing staged application binaries' -ForegroundColor Cyan
        Invoke-HelloZipSignFiles -Files @(
            (Join-Path $portableStaging 'HelloZip.exe'),
            (Join-Path $portableStaging 'HelloZip.dll'),
            (Join-Path $portableStaging 'HelloZip.Core.dll'),
            (Join-Path $portableStaging 'hz.exe'),
            (Join-Path $portableStaging 'HelloZip.Worker.exe'),
            (Join-Path $portableStaging 'engine\HelloZip.Engine.dll')
        ) -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer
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
    if ($signingEnabled) {
        Invoke-HelloZipSignFiles -Files @((Join-Path $shellVersionDir 'HelloZip.ShellExtension.dll')) -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer
    }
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

    $installReadmeLines = @(
        "HelloZip $Version (per-user x64 Windows Installer)",
        '==================================================',
        '',
        'Prerequisite: Windows 10/11 x64 and .NET 10 Desktop Runtime.',
        '',
        'Install',
        '-------',
        "Run HelloZip-$Version-x64.msi (or HelloZip-$Version-x64-setup.exe, which wraps the same MSI).",
        'The interactive Simplified Chinese wizard lets you choose a custom install folder',
        '(default: %LOCALAPPDATA%\Programs\HelloZip; per-user, no elevation, no HKLM writes).',
        'Upgrades remember your previous install folder and place the shell extension under',
        'shell\<version>\ so upgrading never asks you to restart Explorer.',
        '',
        'Silent install / custom directory example:',
        "  msiexec /i HelloZip-$Version-x64.msi /qn INSTALLFOLDER=""D:\Apps\HelloZip""",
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
        "  msiexec /x HelloZip-$Version-x64.msi",
        'User settings under HKCU\Software\HelloZip are preserved on uninstall and major upgrade.',
        'Uninstall removes only HelloZip''s own install folder and its subfolders; shared folders such as',
        '%LOCALAPPDATA%\Programs are never removed, including for custom INSTALLFOLDER locations.',
        '',
        'Notes',
        '-----',
        'Password-book entries are protected with Windows DPAPI (CurrentUser) before storage.',
        'The same Windows user on this machine is required to decrypt them.',
        'Official 7-Zip 26.06 and ZS 26.05 R1 are both required. CAB/LZX is always handled by the official backend.',
        'The standalone console tool hz.exe is installed next to HelloZip.exe. It is not added to PATH automatically;',
        'run it by full path, or add the application folder to PATH yourself. Use hz.exe --help for commands.',
        'Archive parsing and extraction run in the bundled isolated HelloZip.Worker.exe process, never in the GUI process.',
        'Keep HelloZip.Worker.exe together with its DLL/deps/runtimeconfig files and the engine folder.',
        'No MSIX, no ARM64, no machine-wide or elevated installation is provided.',
        'See THIRD_PARTY_NOTICES.md, PROVENANCE.md, third_party\ and licenses/ for third-party notices.'
    )
    [System.IO.File]::WriteAllText(
        (Join-Path $installerStaging 'README-INSTALL.txt'),
        (($installReadmeLines -join "`r`n") + "`r`n"),
        $utf8NoBom)

    $manifestPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-manifest.txt")) 'payload manifest'
    Write-HelloZipPayloadManifest -PayloadDirectory $installerStaging -ManifestPath $manifestPath -Version $Version

    Write-Host ''
    Write-Host '==> Building MSI and Burn EXE installers (WiX v5)' -ForegroundColor Cyan
    & $buildInstallersScript -Version $Version -PayloadDir $installerStaging -OutputDirectory $packageRoot
    Write-Host ''

    $msiPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64.msi")) 'msi package'
    $setupPath = Assert-UnderPackageRoot (Join-Path $packageRoot ("HelloZip-$Version-x64-setup.exe")) 'setup package'
    foreach ($artifact in @($zipPath, $msiPath, $setupPath, $manifestPath)) {
        if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
            throw "Expected package artifact was not produced: $artifact"
        }
    }
    if ($signingEnabled) {
        Write-Host '==> Signing MSI and Burn Setup EXE' -ForegroundColor Cyan
        Invoke-HelloZipSignFiles -Files @($msiPath) -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer
        $wixToolPath = Join-Path $PSScriptRoot '.tools\wix\wix.exe'
        if (-not (Test-Path -LiteralPath $wixToolPath -PathType Leaf)) {
            throw "WiX tool was not found at '$wixToolPath'; it is required to sign the Burn bundle."
        }
        Invoke-HelloZipSignBurnBundle -BundlePath $setupPath -WixPath $wixToolPath -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer
    }

    # Recompute every per-artifact .sha256 from final bytes (after optional signing) and write the
    # single summary SHA256SUMS.txt covering ZIP, MSI, Setup EXE and the installer payload manifest.
    foreach ($pair in @(
        @{ Path = $zipPath; Hash = "$zipPath.sha256" },
        @{ Path = $msiPath; Hash = "$msiPath.sha256" },
        @{ Path = $setupPath; Hash = "$setupPath.sha256" }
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
        [System.IO.Path]::GetFileName($manifestPath)
    ) -OutputPath $sumsPath

    $signingNotePath = Assert-UnderPackageRoot (Join-Path $packageRoot 'SIGNING.txt') 'signing note'
    if ($signingEnabled) {
        $signingNote = @(
            "HelloZip $Version Authenticode signing status: SIGNED",
            "Certificate thumbprint (SHA-1): $CertificateThumbprint",
            "Digest: SHA256; timestamp server: $TimestampServer",
            "Signed files: staged HelloZip.exe/HelloZip.dll/HelloZip.Core.dll/hz.exe/HelloZip.Worker.exe/engine\HelloZip.Engine.dll/shell\$Version\HelloZip.ShellExtension.dll, plus $([System.IO.Path]::GetFileName($msiPath)) and $([System.IO.Path]::GetFileName($setupPath)).",
            'Verify with: Get-AuthenticodeSignature <file> (Status must be Valid on a machine trusting the certificate).'
        )
    } else {
        $signingNote = @(
            "HelloZip $Version Authenticode signing status: UNSIGNED",
            'These artifacts were built from source without Authenticode code signing.',
            'Verify integrity with SHA256SUMS.txt (and the per-artifact .sha256 files) before running.',
            'Maintainers: re-run tools\Package-HelloZip.ps1 with -CertificateThumbprint <sha1> (and optional -SignTool/-TimestampServer) to produce signed artifacts.'
        )
    }
    [System.IO.File]::WriteAllText($signingNotePath, (($signingNote -join "`r`n") + "`r`n"), $utf8NoBom)
    if ($signingEnabled) {
        Write-Host "Signing: signed with certificate $CertificateThumbprint (SHA256 + timestamp)" -ForegroundColor Green
    } else {
        Write-Host 'Signing: UNSIGNED (disclosed in SIGNING.txt; SHA-256 published in SHA256SUMS.txt)' -ForegroundColor Yellow
    }
    Write-Host "Checksum summary: $sumsPath"
    Write-Host "Payload manifest: $manifestPath"
} finally {
    if (Test-Path -LiteralPath $stagingBase) {
        $resolvedStaging = (Resolve-Path -LiteralPath $stagingBase).Path
        Assert-UnderPackageRoot $resolvedStaging 'staging cleanup' | Out-Null
        if (-not (Test-HelloZipReparsePoint -Path $resolvedStaging)) {
            Remove-Item -LiteralPath $resolvedStaging -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
