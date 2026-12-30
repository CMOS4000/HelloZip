#requires -Version 5.1
<#
.SYNOPSIS
Builds HelloZip's MSI and Burn EXE installers from a clean payload directory.

.DESCRIPTION
The MSI is the single source of installation logic (per-user payload, classic
Explorer integration, file-association capabilities and Start Menu shortcut).
The EXE is a WiX Burn bundle that wraps the same MSI, so both formats install
and uninstall identically. No PowerShell install/uninstall scripts are shipped.

Requires WiX Toolset v5 (local tool under tools\.tools\wix) and the
WixToolset.BootstrapperApplications.wixext extension (cached under .wix).

The generated payload include is written to artifacts\obj\installer\Payload.wxi
(never to installer\ or any tracked path). With -CertificateThumbprint the
MSI is signed before it is embedded into the Burn bundle, then the Setup EXE
is signed; the signing helpers live in HelloZip.Installer.Common.ps1.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$PayloadDir,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [string]$WixPath = '',
    [string]$IconFile = '',
    [string]$SignTool = '',
    [string]$CertificateThumbprint = '',
    [string]$TimestampServer = 'http://timestamp.digicert.com',
    # Test-only: accept an untrusted self-signed certificate (NotTrusted/UnknownError only).
    [switch]$AllowUntrustedTestCertificate,
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commonModule = Join-Path $PSScriptRoot 'HelloZip.Installer.Common.ps1'
if (-not (Test-Path -LiteralPath $commonModule -PathType Leaf)) {
    throw "Shared helper module was not found next to this script: $commonModule"
}
. $commonModule
$expectedWixVersion = '5.0.2'
$expectedWixPackageSha512 = 'z+fu1deTcaV+TRCo4+6HrJ48Sdnj+yeQjjMStTI3GW7NxFEPaknYCdxrf0qEvgdXrjYdjLnkZKCsNSqTTOo2OA=='
$usingLocalWixTool = [string]::IsNullOrWhiteSpace($WixPath)
if ($usingLocalWixTool) {
    $WixPath = Join-Path $PSScriptRoot '.tools\wix\wix.exe'
}
if (-not (Test-Path -LiteralPath $WixPath -PathType Leaf)) {
    throw "WiX Toolset v5 was not found at '$WixPath'. Install it locally with: dotnet tool install --tool-path tools\.tools\wix wix --version $expectedWixVersion"
}
$wixVersionText = ''
$wixVersionExit = 1
$previousErrorActionPreference = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    $wixVersionText = (& $WixPath --version 2>&1 | Out-String).Trim()
    $wixVersionExit = $LASTEXITCODE
} catch {
    $wixVersionText = $_.Exception.Message
} finally {
    $ErrorActionPreference = $previousErrorActionPreference
}
if ($wixVersionExit -ne 0 -or $wixVersionText -notmatch ('^' + [regex]::Escape($expectedWixVersion) + '(\+[0-9a-fA-F]+)?$')) {
    throw "WiX Toolset $expectedWixVersion is required, but '$WixPath' reported '$wixVersionText'. Reinstall with: dotnet tool install --tool-path tools\.tools\wix wix --version $expectedWixVersion"
}
if ($usingLocalWixTool) {
    $wixStoreRoot = Join-Path $PSScriptRoot ".tools\wix\.store\wix\$expectedWixVersion"
    $wixHashFile = $null
    if (Test-Path -LiteralPath $wixStoreRoot -PathType Container) {
        $wixHashFile = Get-ChildItem -LiteralPath $wixStoreRoot -Recurse -File -Filter "wix.$expectedWixVersion.nupkg.sha512" | Select-Object -First 1
    }
    if ($null -eq $wixHashFile) {
        throw "WiX $expectedWixVersion package hash file (wix.$expectedWixVersion.nupkg.sha512) was not found under '$wixStoreRoot'. Reinstall with: dotnet tool install --tool-path tools\.tools\wix wix --version $expectedWixVersion"
    }
    $actualWixPackageSha512 = (Get-Content -LiteralPath $wixHashFile.FullName -Raw).Trim()
    if ($actualWixPackageSha512 -ne $expectedWixPackageSha512) {
        throw "WiX $expectedWixVersion package hash mismatch. Expected $expectedWixPackageSha512, got $actualWixPackageSha512. Reinstall with: dotnet tool install --tool-path tools\.tools\wix wix --version $expectedWixVersion"
    }
}
if ([string]::IsNullOrWhiteSpace($IconFile)) {
    $IconFile = Join-Path $root 'src\HelloZip\Assets\HelloZip.ico'
}
if (-not (Test-Path -LiteralPath $IconFile -PathType Leaf)) {
    throw "Installer icon not found: $IconFile"
}
if (-not (Test-Path -LiteralPath $PayloadDir -PathType Container)) {
    throw "Installer payload directory not found: $PayloadDir"
}
$PayloadDir = (Resolve-Path -LiteralPath $PayloadDir).Path
if (-not (Test-Path -LiteralPath $OutputDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
}
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must be a three-part numeric version for MSI: '$Version'"
}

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

# SHA-256 of the WiX 5.0.2 extension assemblies that are executed as build tools.
# The package version is already pinned by path (<id>\5.0.2) and wix.exe by its
# nupkg.sha512; these hashes additionally reject a tampered or partially
# extracted extension cache. Update them only together with expectedWixVersion.
$extensionPins = @(
    @{ Id = 'WixToolset.UI.wixext'; Dll = '5ce7f958b6a2b57bcb98c19615c5a3da46976a6e78a6af055fdef99e9e9e8f06' },
    @{ Id = 'WixToolset.Netfx.wixext'; Dll = 'e1cb1545c9d31ca9cd9a43ebcea0e88266b40ebb48230869990914038dff4c1e' },
    @{ Id = 'WixToolset.BootstrapperApplications.wixext'; Dll = 'e542eec71f8e97a3d355b7ac050cafff0822fc8d20ddeabf55c5c40c1e961827' }
)
function Assert-HelloZipWixExtension {
    param([string]$Id, [string]$DllSha256)
    $dll = Join-Path $root ".wix\extensions\$Id\$expectedWixVersion\wixext5\$Id.dll"
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) {
        throw "WiX extension $Id $expectedWixVersion is not cached at '$dll'. Install it with: & tools\.tools\wix\wix.exe extension add $Id/$expectedWixVersion"
    }
    $actual = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $DllSha256) {
        throw "WiX extension $Id $expectedWixVersion hash mismatch. Expected $DllSha256, got $actual. Remove '$dll' and reinstall the extension: & tools\.tools\wix\wix.exe extension add $Id/$expectedWixVersion"
    }
}

$installerDir = Join-Path $root 'installer'
$payloadIncludeDir = Join-Path $root 'artifacts\obj\installer'
if (Test-Path -LiteralPath (Join-Path $installerDir 'Payload.wxi')) {
    throw "A static installer\Payload.wxi exists but must not: Payload.wxi is generated into artifacts\obj\installer and located with -i (include path). Delete the stale tracked file so WiX cannot resolve the wrong include."
}
if (-not (Test-Path -LiteralPath $payloadIncludeDir -PathType Container)) {
    New-Item -ItemType Directory -Path $payloadIncludeDir -Force | Out-Null
}
$payloadWxi = Join-Path $payloadIncludeDir 'Payload.wxi'
$msiSource = Join-Path $installerDir 'HelloZip.wxs'
$bundleSource = Join-Path $installerDir 'Bundle.wxs'
$registryWxi = Join-Path $installerDir 'Registry.wxi'
foreach ($required in @($msiSource, $bundleSource, $registryWxi)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "Installer source not found: $required"
    }
}

# The shipped installer must never contain the retired script installers or
# portable markers. Fail before producing a package if the staging is wrong.
$payloadFiles = @(Get-ChildItem -LiteralPath $PayloadDir -Recurse -File -Force | Sort-Object FullName)
if ($payloadFiles.Count -eq 0) {
    throw 'Installer payload is empty.'
}
foreach ($file in $payloadFiles) {
    $relative = $file.FullName.Substring($PayloadDir.Length + 1)
    if ($relative -match '(^|\\)(Install-HelloZip\.ps1|Uninstall-HelloZip\.ps1|HelloZip\.Installer\.Common\.ps1|portable\.mode|README-PORTABLE\.txt)$') {
        throw "Installer payload contains a retired script/portable file: $relative"
    }
    if ($relative -match '\.(pdb|xml|log|ps1)$') {
        throw "Installer payload contains a forbidden file type: $relative"
    }
}
foreach ($required in @('HelloZip.exe', 'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json', 'hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json', "shell\$Version\HelloZip.ShellExtension.dll", 'icons\7z.ico', 'icons\zip.ico', 'engine\HelloZip.Engine.dll', 'engine\HelloZip.Codecs.dll', 'engine\7z-official.dll', 'engine\7z.sfx', 'engine\7zCon.sfx', 'README-INSTALL.txt', 'THIRD_PARTY_NOTICES.md', 'PROVENANCE.md')) {
    if (-not (Test-Path -LiteralPath (Join-Path $PayloadDir $required) -PathType Leaf)) {
        throw "Installer payload is missing required file: $required"
    }
}

function Get-Sha256Bytes([string]$text) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text))
    } finally {
        $sha.Dispose()
    }
}

function Get-StableGuid([string]$text) {
    $hash = Get-Sha256Bytes $text
    $b = New-Object byte[] 16
    [Array]::Copy($hash, $b, 16)
    $b[7] = ($b[7] -band 0x0F) -bor 0x40
    $b[8] = ($b[8] -band 0x3F) -bor 0x80
    return ([guid]::new($b)).ToString().ToUpperInvariant()
}

function Get-StableIdToken([string]$relativePath) {
    $normalized = $relativePath.Replace('/', '\').ToLowerInvariant()
    $hash = Get-Sha256Bytes ('HelloZip.Payload.Id.' + $normalized)
    return ([System.BitConverter]::ToString($hash, 0, 8)).Replace('-', '')
}

function Get-SafeId([string]$text) {
    return ($text -replace '[^A-Za-z0-9]', '_')
}

function New-DirNode([string]$id, [string]$name) {
    return @{ Id = $id; Name = $name; Dirs = [ordered]@{}; Files = New-Object System.Collections.ArrayList }
}

function ConvertTo-XmlText([string]$text) {
    return $text.Replace('&', '&amp;').Replace('<', '&lt;').Replace('>', '&gt;').Replace('"', '&quot;')
}

# Generate artifacts\obj\installer\Payload.wxi from the exact staged payload.
# This file is an untracked build output (artifacts/ is ignored); it is never
# written into installer/ and is found by HelloZip.wxs via the -i include path.
# Component GUIDs, component/file IDs and per-file HKCU KeyPath names are all
# deterministically derived from the normalized relative path, so adding/removing
# files in later versions never shifts IDs or KeyPath names across unrelated components.
$rootNode = New-DirNode 'INSTALLFOLDER' 'HelloZip'
$seenTokens = @{}
foreach ($file in $payloadFiles) {
    $relative = $file.FullName.Substring($PayloadDir.Length + 1)
    $token = Get-StableIdToken $relative
    if ($seenTokens.ContainsKey($token)) {
        throw "ID token collision between '$relative' and '$($seenTokens[$token])'."
    }
    $seenTokens[$token] = $relative
    $parts = $relative -split '\\'
    $node = $rootNode
    $prefix = ''
    for ($j = 0; $j -lt $parts.Count - 1; $j++) {
        $part = $parts[$j]
        if ($prefix.Length -gt 0) { $prefix = $prefix + '\' + $part } else { $prefix = $part }
        if (-not $node.Dirs.Contains($part)) {
            $node.Dirs[$part] = New-DirNode ('HZDir_' + (Get-SafeId $prefix)) $part
        }
        $node = $node.Dirs[$part]
    }
    $node.Files.Add(@{ Rel = $relative; Token = $token }) | Out-Null
}

$allDirIds = New-Object System.Collections.ArrayList
function Add-ChildDirIds($node) {
    foreach ($d in ($node.Dirs.Values | Sort-Object Name)) {
        [void]$script:allDirIds.Add($d.Id)
        Add-ChildDirIds $d
    }
}
[void]$allDirIds.Add('INSTALLFOLDER')
Add-ChildDirIds $rootNode

$components = New-Object System.Collections.ArrayList
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('<?xml version="1.0" encoding="UTF-8"?>')
[void]$sb.AppendLine('<Include xmlns="http://wixtoolset.org/schemas/v4/wxs">')
[void]$sb.AppendLine('  <Fragment>')
[void]$sb.AppendLine('    <DirectoryRef Id="INSTALLFOLDER">')

function Add-FileComponents($node, [string]$indent) {
    foreach ($f in ($node.Files | Sort-Object { $_.Rel })) {
        $rel = $f.Rel
        $token = $f.Token
        $compId = "HZComp_$token"
        $fileId = "HZFile_$token"
        $guid = Get-StableGuid ('HelloZip.Payload.Component.' + $rel.Replace('/', '\').ToLowerInvariant())
        [void]$script:components.Add($compId)
        [void]$script:sb.AppendLine("$indent<Component Id=`"$compId`" Guid=`"{$guid}`">")
        $src = '$(var.PayloadDir)\' + $rel
        [void]$script:sb.AppendLine("$indent  <File Id=`"$fileId`" Source=`"$(ConvertTo-XmlText $src)`" />")
        [void]$script:sb.AppendLine("$indent  <RegistryValue Root=`"HKCU`" Key=`"Software\HelloZip\InstallerState\Files`" Name=`"$fileId`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
        [void]$script:sb.AppendLine("$indent</Component>")
    }
}

function Add-DirNode($node, [string]$indent) {
    Add-FileComponents $node $indent
    foreach ($d in ($node.Dirs.Values | Sort-Object Name)) {
        [void]$script:sb.AppendLine("$indent<Directory Id=`"$($d.Id)`" Name=`"$(ConvertTo-XmlText $d.Name)`">")
        Add-DirNode $d ($indent + '  ')
        [void]$script:sb.AppendLine("$indent</Directory>")
    }
}

Add-DirNode $rootNode '      '

# Dedicated cleanup component so RemoveFolder/RemoveRegistryKey are never tied
# to an arbitrary payload file component. It removes only INSTALLFOLDER and the
# product-owned subdirectories below it: the shared %LOCALAPPDATA%\Programs
# directory (ProgramsFolder) is not owned by HelloZip and must never be removed
# by this component (HZ-30; also true for custom INSTALLFOLDER locations).
$cleanupGuid = Get-StableGuid 'HelloZip.Payload.Component.Cleanup'
[void]$components.Add('HZPayloadCleanup')
[void]$sb.AppendLine("      <Component Id=`"HZPayloadCleanup`" Guid=`"{$cleanupGuid}`">")
[void]$sb.AppendLine('        <RegistryValue Root="HKCU" Key="Software\HelloZip\InstallerState" Name="PayloadLayout" Type="integer" Value="1" KeyPath="yes" />')
[void]$sb.AppendLine('        <RemoveFolder Id="RemoveInstallFolder" Directory="INSTALLFOLDER" On="uninstall" />')
foreach ($dirId in $allDirIds) {
    if ($dirId -eq 'INSTALLFOLDER') { continue }
    [void]$sb.AppendLine("        <RemoveFolder Id=`"Remove_$dirId`" Directory=`"$dirId`" On=`"uninstall`" />")
}
[void]$sb.AppendLine('        <RemoveRegistryKey Root="HKCU" Key="Software\HelloZip\InstallerState\Files" Action="removeOnUninstall" />')
[void]$sb.AppendLine('      </Component>')

[void]$sb.AppendLine('    </DirectoryRef>')
[void]$sb.AppendLine('    <ComponentGroup Id="PayloadComponents">')
foreach ($c in $components) { [void]$sb.AppendLine("      <ComponentRef Id=`"$c`" />") }
[void]$sb.AppendLine('    </ComponentGroup>')
[void]$sb.AppendLine('  </Fragment>')
[void]$sb.AppendLine('</Include>')
$payloadWxiText = $sb.ToString()
if ($payloadWxiText -match 'RemoveFolder[^>]*Directory="ProgramsFolder"') {
    throw 'Payload cleanup must not remove the shared ProgramsFolder; only INSTALLFOLDER and product-owned subdirectories may be cleaned.'
}
[System.IO.File]::WriteAllText($payloadWxi, $payloadWxiText, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Generated $payloadWxi from $($payloadFiles.Count) files / $($allDirIds.Count) directories"

$variantSuffix = if ($SelfContained) { '-selfcontained' } else { '' }
$selfContainedValue = if ($SelfContained) { '1' } else { '0' }
# C1: deterministic MSI ProductCode (version + variant) and Burn ProviderKey (fixed per variant).
# Rebuilds with changed bytes must bump the patch version (x.y.z+1) before publishing x.y.0.
$productCode = Get-HelloZipInstallerProductCode -Version $Version -SelfContained:$SelfContained
$providerKey = Get-HelloZipBundleProviderKey -SelfContained:$SelfContained
Write-Host "Installer identity ($variantSuffix): ProductCode=$productCode, ProviderKey=$providerKey"
$msiPath = Join-Path $OutputDirectory ("HelloZip-$Version-x64$variantSuffix.msi")
$exePath = Join-Path $OutputDirectory ("HelloZip-$Version-x64$variantSuffix-setup.exe")
$msiHashPath = "$msiPath.sha256"
$exeHashPath = "$exePath.sha256"
$stamp = [guid]::NewGuid().ToString('N')
$tempMsi = Join-Path $OutputDirectory ("HelloZip-$Version-x64$variantSuffix.$stamp.tmp.msi")
$tempExe = Join-Path $OutputDirectory ("HelloZip-$Version-x64$variantSuffix-setup.$stamp.tmp.exe")
$extractDir = Join-Path $OutputDirectory ("HelloZip-$Version-x64$variantSuffix-bundle.$stamp.tmp")
$tempMsiHash = "$msiHashPath.$stamp.tmp"
$tempExeHash = "$exeHashPath.$stamp.tmp"

function Invoke-Wix([string[]]$Arguments, [string]$Label) {
    & $WixPath @Arguments 2>&1 | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        throw "$Label failed with exit code $LASTEXITCODE."
    }
}

$committedMsi = $false
$committedExe = $false
try {
    Push-Location $root
    try {
        $uiExtensionRoot = Join-Path $root '.wix\extensions\WixToolset.UI.wixext\5.0.2'
        if (-not (Test-Path -LiteralPath $uiExtensionRoot -PathType Container)) {
            Invoke-Wix @('extension', 'add', 'WixToolset.UI.wixext/5.0.2') 'WiX UI extension add'
        }
        $netfxExtensionRoot = Join-Path $root '.wix\extensions\WixToolset.Netfx.wixext\5.0.2'
        if (-not (Test-Path -LiteralPath $netfxExtensionRoot -PathType Container)) {
            Invoke-Wix @('extension', 'add', 'WixToolset.Netfx.wixext/5.0.2') 'WiX Netfx extension add'
        }
        foreach ($pin in $extensionPins) {
            if ($pin.Id -ne 'WixToolset.BootstrapperApplications.wixext') {
                Assert-HelloZipWixExtension -Id $pin.Id -DllSha256 $pin.Dll
            }
        }
        $msiArgs = @(
            'build', '-arch', 'x64', '-pdbtype', 'none',
            '-ext', 'WixToolset.UI.wixext',
            '-ext', 'WixToolset.Netfx.wixext',
            # Payload.wxi is a generated, untracked include under artifacts\obj\installer.
            '-i', $payloadIncludeDir,
            '-culture', 'zh-CN',
            '-d', "Version=$Version", '-d', "ProductCode=$productCode",
            '-d', "PayloadDir=$PayloadDir", '-d', "IconFile=$IconFile",
            '-d', "SelfContained=$selfContainedValue",
            '-o', $tempMsi, $msiSource
        )
        Invoke-Wix $msiArgs 'MSI build'
        # ICE91: expected for per-user installs into LocalAppDataFolder.
        # ICE61: expected because MajorUpgrade sets AllowSameVersionUpgrades="yes"
        # so re-packaged builds with the same version can overwrite directly.
        # ICE64: ProgramsFolder (%LOCALAPPDATA%\Programs) is a shared user-profile directory
        # deliberately not scheduled for removal (HZ-30); only INSTALLFOLDER and its
        # product-owned children are in the cleanup component.
        Invoke-Wix @('msi', 'validate', '-sice', 'ICE91', '-sice', 'ICE61', '-sice', 'ICE64', $tempMsi) 'MSI ICE validation'
        if (-not (Test-Path -LiteralPath $tempMsi -PathType Leaf)) {
            throw "MSI build did not produce '$tempMsi'."
        }
        if ($signingEnabled) {
            # Sign the MSI before it is embedded: the Burn bundle then carries the
            # exact same signed MSI bytes as the standalone .msi artifact.
            Write-Host '==> Signing the MSI before embedding it into the Burn bundle' -ForegroundColor Cyan
            Invoke-HelloZipSignFiles -Files @($tempMsi) -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
        }

        # The bootstrapper extension must be available in the local .wix cache.
        $extensionRoot = Join-Path $root '.wix\extensions\WixToolset.BootstrapperApplications.wixext\5.0.2'
        if (-not (Test-Path -LiteralPath $extensionRoot -PathType Container)) {
            Invoke-Wix @('extension', 'add', 'WixToolset.BootstrapperApplications.wixext/5.0.2') 'WiX extension add'
        }
        foreach ($pin in $extensionPins) {
            if ($pin.Id -eq 'WixToolset.BootstrapperApplications.wixext') {
                Assert-HelloZipWixExtension -Id $pin.Id -DllSha256 $pin.Dll
            }
        }
        $bundleArgs = @(
            'build', '-arch', 'x64', '-pdbtype', 'none',
            '-ext', 'WixToolset.BootstrapperApplications.wixext',
            '-ext', 'WixToolset.Netfx.wixext',
            '-d', "Version=$Version", '-d', "ProviderKey=$providerKey",
            '-d', "MsiPath=$tempMsi", '-d', "IconFile=$IconFile",
            '-d', "SelfContained=$selfContainedValue",
            '-o', $tempExe, $bundleSource
        )
        Invoke-Wix $bundleArgs 'EXE bundle build'
        if (-not (Test-Path -LiteralPath $tempExe -PathType Leaf)) {
            throw "EXE bundle build did not produce '$tempExe'."
        }

        # Verify the EXE actually embeds the exact MSI we just built.
        New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
        Invoke-Wix @('burn', 'extract', $tempExe, '-o', $extractDir) 'EXE bundle extract self-check'
        $expectedSize = (Get-Item -LiteralPath $tempMsi).Length
        $expectedMsiHash = (Get-FileHash -LiteralPath $tempMsi -Algorithm SHA256).Hash.ToLowerInvariant()
        $embedded = @(Get-ChildItem -LiteralPath $extractDir -Recurse -File -Force | Where-Object { $_.Length -eq $expectedSize })
        $embeddedOk = $false
        foreach ($candidate in $embedded) {
            if ((Get-FileHash -LiteralPath $candidate.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -eq $expectedMsiHash) {
                $embeddedOk = $true
                break
            }
        }
        if (-not $embeddedOk) {
            throw 'EXE bundle does not contain the exact built MSI payload.'
        }

        $msiHash = $expectedMsiHash
        if ($signingEnabled) {
            # Sign the Burn bundle itself (engine detach/reattach, then the whole EXE).
            # This changes only the Setup EXE, never the already-signed MSI.
            Write-Host '==> Signing the Burn Setup EXE (engine detach -> sign -> reattach -> sign bundle)' -ForegroundColor Cyan
            Invoke-HelloZipSignBurnBundle -BundlePath $tempExe -WixPath $WixPath -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
            Assert-HelloZipSignedFile -Path $tempExe -Thumbprint $CertificateThumbprint -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
            # Re-extract the now-signed Setup EXE: detach/reattach must have preserved the
            # embedded (already signed) MSI byte-for-byte, so the final Setup and the
            # standalone MSI still match after all signing steps.
            if (Test-Path -LiteralPath $extractDir) {
                Remove-Item -LiteralPath $extractDir -Recurse -Force
            }
            New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
            Invoke-Wix @('burn', 'extract', $tempExe, '-o', $extractDir) 'signed EXE bundle extract self-check'
            $signedEmbedded = @(Get-ChildItem -LiteralPath $extractDir -Recurse -File -Force | Where-Object { $_.Length -eq $expectedSize })
            $signedEmbeddedOk = $false
            foreach ($candidate in $signedEmbedded) {
                if ((Get-FileHash -LiteralPath $candidate.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -eq $expectedMsiHash) {
                    $signedEmbeddedOk = $true
                    break
                }
            }
            if (-not $signedEmbeddedOk) {
                throw 'Signed EXE bundle does not contain the exact signed MSI payload.'
            }
        }
        $exeHash = (Get-FileHash -LiteralPath $tempExe -Algorithm SHA256).Hash.ToLowerInvariant()
        $msiSize = $expectedSize
        $exeSize = (Get-Item -LiteralPath $tempExe).Length
        [System.IO.File]::WriteAllText($tempMsiHash, "$msiHash  $([System.IO.Path]::GetFileName($msiPath))`r`n", [System.Text.Encoding]::ASCII)
        [System.IO.File]::WriteAllText($tempExeHash, "$exeHash  $([System.IO.Path]::GetFileName($exePath))`r`n", [System.Text.Encoding]::ASCII)

        Move-Item -LiteralPath $tempMsi -Destination $msiPath -Force
        $committedMsi = $true
        Move-Item -LiteralPath $tempMsiHash -Destination $msiHashPath -Force
        Move-Item -LiteralPath $tempExe -Destination $exePath -Force
        $committedExe = $true
        Move-Item -LiteralPath $tempExeHash -Destination $exeHashPath -Force

        Write-Host "MSI installer: $msiPath" -ForegroundColor Green
        Write-Host ("Size: {0:N0} bytes" -f $msiSize)
        Write-Host "SHA-256: $msiHash"
        Write-Host "EXE installer: $exePath" -ForegroundColor Green
        Write-Host ("Size: {0:N0} bytes" -f $exeSize)
        Write-Host "SHA-256: $exeHash"
    } finally {
        Pop-Location
    }
} catch {
    if ($committedMsi -and (Test-Path -LiteralPath $msiHashPath -PathType Leaf)) {
        Remove-Item -LiteralPath $msiHashPath -Force -ErrorAction SilentlyContinue
    }
    if ($committedExe -and (Test-Path -LiteralPath $exeHashPath -PathType Leaf)) {
        Remove-Item -LiteralPath $exeHashPath -Force -ErrorAction SilentlyContinue
    }
    throw
} finally {
    foreach ($temp in @($tempMsi, $tempExe, $tempMsiHash, $tempExeHash)) {
        if (Test-Path -LiteralPath $temp -PathType Leaf) {
            Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
        }
    }
    if (Test-Path -LiteralPath $extractDir) {
        try { [System.IO.Directory]::Delete($extractDir, $true) } catch { }
    }
}
