#requires -Version 5.1
<#
.SYNOPSIS
Generates Scoop and Winget package manifests from a built HelloZip release directory.

.DESCRIPTION
Reads SHA256SUMS.txt and SIGNING.txt from -PackageDirectory (never hard-codes hashes),
obtains the MSI ProductCode from the actual built MSI database via Windows Installer COM
(falling back to the shared deterministic C1 helper only when -AllowDerivedProductCode is
supplied and the MSI file is absent), and writes:
  - <OutputDirectory>\scoop\hellozip.json
  - <OutputDirectory>\winget\<PackageId>.yaml
  - <OutputDirectory>\winget\<PackageId>.installer.yaml
  - <OutputDirectory>\winget\<PackageId>.locale.en-US.yaml
  - <OutputDirectory>\winget\<PackageId>.locale.zh-CN.yaml

By default Winget targets the self-contained per-user MSI so end users do not need to
preinstall the .NET 10 Desktop Runtime. Use -IncludeFrameworkVariant to emit a separate
framework-dependent manifest folder (distinct PackageIdentifier).

Keep this script Windows PowerShell 5.1 compatible.
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [string]$PackageDirectory = '',
    [string]$OutputDirectory = '',
    [string]$RepositoryOwner = 'CMOS4000',
    [string]$RepositoryName = 'HelloZip',
    [string]$PackageIdentifier = 'HelloZip.HelloZip',
    [string]$FrameworkPackageIdentifier = 'HelloZip.HelloZip.FrameworkDependent',
    [string]$UpgradeCode = '{EC77C8CD-8327-4017-983A-FDF21863DB13}',
    [switch]$IncludeFrameworkVariant,
    [switch]$AllowDerivedProductCode
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commonModule = Join-Path $PSScriptRoot 'HelloZip.Installer.Common.ps1'
if (-not (Test-Path -LiteralPath $commonModule -PathType Leaf)) {
    throw "Shared helper module was not found next to this script: $commonModule"
}
. $commonModule

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$buildProps = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8
    $Version = [string]$buildProps.Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must be a three-part numeric version: '$Version'"
}
if ([string]::IsNullOrWhiteSpace($PackageDirectory)) {
    $PackageDirectory = Join-Path $root 'artifacts\package'
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root 'artifacts\manifests'
}
if (-not (Test-Path -LiteralPath $PackageDirectory -PathType Container)) {
    throw "Package directory not found: $PackageDirectory"
}

$sumsPath = Join-Path $PackageDirectory 'SHA256SUMS.txt'
if (-not (Test-Path -LiteralPath $sumsPath -PathType Leaf)) {
    throw "Missing checksum summary: $sumsPath"
}
$checksums = @{}
foreach ($rawLine in (Get-Content -LiteralPath $sumsPath -Encoding UTF8)) {
    $line = $rawLine.Trim()
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    if ($line -notmatch '^([0-9a-fA-F]{64})\s+(.+)$') {
        throw "Malformed line in SHA256SUMS.txt: '$line'"
    }
    $checksums[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant()
}

function Get-RequiredChecksum([string]$FileName) {
    if (-not $checksums.ContainsKey($FileName)) {
        throw "SHA256SUMS.txt does not contain an entry for '$FileName'."
    }
    return $checksums[$FileName]
}

function Get-MsiPropertyValue([string]$MsiPath, [string]$PropertyName) {
    $fullMsiPath = [System.IO.Path]::GetFullPath($MsiPath)
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $null
    $view = $null
    $record = $null
    try {
        $database = $installer.OpenDatabase($fullMsiPath, 0) # msiOpenDatabaseModeReadOnly
        $sql = 'SELECT `Value` FROM `Property` WHERE `Property` = ''' + $PropertyName.Replace("'", "''") + ''''
        $view = $database.OpenView($sql)
        [void]$view.Execute()
        $record = $view.Fetch()
        if ($null -eq $record) {
            return $null
        }
        return [string]$record.StringData(1)
    } finally {
        if ($null -ne $record) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($record) }
        if ($null -ne $view) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($view) }
        if ($null -ne $database) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($database) }
        if ($null -ne $installer) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($installer) }
    }
}

function Resolve-MsiProductCode([string]$FileName, [switch]$SelfContained) {
    $msiPath = Join-Path $PackageDirectory $FileName
    if (Test-Path -LiteralPath $msiPath -PathType Leaf) {
        $value = Get-MsiPropertyValue -MsiPath $msiPath -PropertyName 'ProductCode'
        if ([string]::IsNullOrWhiteSpace($value)) {
            throw "Failed to read ProductCode from MSI '$msiPath'."
        }
        return $value.ToUpperInvariant()
    }
    if (-not $AllowDerivedProductCode) {
        throw "MSI file not found at '$msiPath'. Pass -AllowDerivedProductCode only for offline template previews."
    }
    return Get-HelloZipInstallerProductCode -Version $Version -SelfContained:$SelfContained
}

function ConvertTo-YamlDoubleQuoted([string]$Text) {
    if ($null -eq $Text) { return '""' }
    $escaped = $Text.Replace('\', '\\').Replace('"', '\"').Replace("`r", '').Replace("`n", '\n')
    return '"' + $escaped + '"'
}

$signingNotePath = Join-Path $PackageDirectory 'SIGNING.txt'
$signingStatus = 'UNSIGNED'
if (Test-Path -LiteralPath $signingNotePath -PathType Leaf) {
    $firstLine = (Get-Content -LiteralPath $signingNotePath -Encoding UTF8 | Select-Object -First 1)
    if ($firstLine -match 'SIGNED WITH UNTRUSTED TEST CERTIFICATE') {
        $signingStatus = 'SELF_SIGNED'
    } elseif ($firstLine -match 'signing status:\s*SIGNED\b') {
        $signingStatus = 'SIGNED'
    }
}
$signingDisclosureEn = switch ($signingStatus) {
    'SIGNED' { 'Release artifacts are Authenticode-signed. Verify SHA256SUMS.txt as published on the GitHub Release.' }
    'SELF_SIGNED' { 'Note: Release artifacts use a personal self-signed certificate (CN=HelloZip) for publisher continuity and tamper evidence; Windows SmartScreen may still warn because it is not CA-issued. Verify the certificate thumbprint and SHA256SUMS.txt on GitHub Releases.' }
    default { 'Note: Release artifacts are currently unsigned; Windows SmartScreen may display an unknown-publisher warning. Verify SHA256SUMS.txt on GitHub Releases before installing.' }
}
$signingDisclosureZh = switch ($signingStatus) {
    'SIGNED' { '发布产物已进行 Authenticode 代码签名；仍建议核对 GitHub Release 发布的 SHA256SUMS.txt。' }
    'SELF_SIGNED' { '注意：发布产物使用维护者个人自签证书（CN=HelloZip）证明发布连续性与防篡改，并非商业 CA 签发，Windows SmartScreen 仍可能提示未知发布者。安装前请核对证书指纹与 SHA256SUMS.txt。' }
    default { '注意：当前发布产物未做商业代码签名，Windows SmartScreen 可能提示“未知发布者”。安装前请核对 GitHub Release 发布的 SHA256SUMS.txt。' }
}

$repoUrl = "https://github.com/$RepositoryOwner/$RepositoryName"
$releaseBase = "$repoUrl/releases/download/v$Version"
$releasePage = "$repoUrl/releases/tag/v$Version"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

# ---- 1. Scoop manifest (portable ZIP) ----
$portableName = "HelloZip-$Version-x64-portable.zip"
$portableSha = Get-RequiredChecksum $portableName
$scoopDir = Join-Path $OutputDirectory 'scoop'
New-Item -ItemType Directory -Path $scoopDir -Force | Out-Null
$scoopManifest = [ordered]@{
    version      = $Version
    description  = 'Lightweight, clean, offline-first Windows archive manager built on official 7-Zip 26.06 plus HelloZip.Codecs.'
    homepage     = $repoUrl
    license      = 'MIT'
    notes        = $signingDisclosureEn
    architecture = [ordered]@{
        '64bit' = [ordered]@{
            url         = "$releaseBase/$portableName"
            hash        = $portableSha
            extract_dir = "HelloZip-$Version-x64"
        }
    }
    bin          = @('HelloZip.exe', 'hz.exe')
    shortcuts    = [object[]]@( ,([string[]]@('HelloZip.exe', 'HelloZip')) )
    persist      = 'data'
    checkver     = 'github'
    autoupdate   = [ordered]@{
        architecture = [ordered]@{
            '64bit' = [ordered]@{
                url         = "$repoUrl/releases/download/v`$version/HelloZip-`$version-x64-portable.zip"
                extract_dir = 'HelloZip-$version-x64'
                hash        = [ordered]@{
                    url  = "$repoUrl/releases/download/v`$version/SHA256SUMS.txt"
                    find = '([a-fA-F0-9]{64})\s+HelloZip-$version-x64-portable\.zip'
                }
            }
        }
    }
}
$scoopPath = Join-Path $scoopDir 'hellozip.json'
$scoopJson = ($scoopManifest | ConvertTo-Json -Depth 10) + "`r`n"
[System.IO.File]::WriteAllText($scoopPath, $scoopJson, $utf8NoBom)

# ---- 2. Winget manifest writer ----
function Write-WingetManifestSet {
    param(
        [Parameter(Mandatory = $true)][string]$Id,
        [Parameter(Mandatory = $true)][string]$MsiFileName,
        [Parameter(Mandatory = $true)][string]$VariantFolder,
        [Parameter(Mandatory = $true)][string]$ShortDescEn,
        [Parameter(Mandatory = $true)][string]$ShortDescZh,
        [switch]$SelfContained
    )
    $shaUpper = (Get-RequiredChecksum $MsiFileName).ToUpperInvariant()
    $productCode = Resolve-MsiProductCode -FileName $MsiFileName -SelfContained:$SelfContained
    $targetDir = Join-Path $OutputDirectory (Join-Path 'winget' $VariantFolder)
    New-Item -ItemType Directory -Path $targetDir -Force | Out-Null

    $versionLines = @(
        '# Created by tools/New-PackageManifests.ps1',
        '# yaml-language-server: $schema=https://aka.ms/winget-manifest.version.1.6.0.schema.json',
        '',
        "PackageIdentifier: $Id",
        "PackageVersion: $Version",
        'DefaultLocale: en-US',
        'ManifestType: version',
        'ManifestVersion: 1.6.0'
    )
    $installerLines = @(
        '# Created by tools/New-PackageManifests.ps1',
        '# yaml-language-server: $schema=https://aka.ms/winget-manifest.installer.1.6.0.schema.json',
        '',
        "PackageIdentifier: $Id",
        "PackageVersion: $Version",
        'InstallerType: wix',
        'Scope: user',
        'InstallModes:',
        '  - interactive',
        '  - silent',
        '  - silentWithProgress',
        'UpgradeBehavior: install',
        "ProductCode: $(ConvertTo-YamlDoubleQuoted $productCode)",
        'Installers:',
        '  - Architecture: x64',
        "    InstallerUrl: $releaseBase/$MsiFileName",
        "    InstallerSha256: $shaUpper",
        '    AppsAndFeaturesEntries:',
        '      - DisplayName: HelloZip',
        '        Publisher: HelloZip',
        "        ProductCode: $(ConvertTo-YamlDoubleQuoted $productCode)",
        "        UpgradeCode: $(ConvertTo-YamlDoubleQuoted $UpgradeCode)",
        '        InstallerType: msi',
        'ManifestType: installer',
        'ManifestVersion: 1.6.0'
    )
    $enLocaleLines = @(
        '# Created by tools/New-PackageManifests.ps1',
        '# yaml-language-server: $schema=https://aka.ms/winget-manifest.defaultLocale.1.6.0.schema.json',
        '',
        "PackageIdentifier: $Id",
        "PackageVersion: $Version",
        'PackageLocale: en-US',
        'Publisher: HelloZip',
        "PublisherUrl: $repoUrl",
        "PublisherSupportUrl: $repoUrl/issues",
        'PackageName: HelloZip',
        "PackageUrl: $repoUrl",
        'License: MIT',
        "LicenseUrl: $repoUrl/blob/main/LICENSE",
        "ShortDescription: $(ConvertTo-YamlDoubleQuoted $ShortDescEn)",
        "ReleaseNotesUrl: $releasePage",
        "InstallationNotes: $(ConvertTo-YamlDoubleQuoted $signingDisclosureEn)",
        'Tags:',
        '  - 7z',
        '  - archive',
        '  - compression',
        '  - zip',
        '  - zstd',
        'ManifestType: defaultLocale',
        'ManifestVersion: 1.6.0'
    )
    $zhLocaleLines = @(
        '# Created by tools/New-PackageManifests.ps1',
        '# yaml-language-server: $schema=https://aka.ms/winget-manifest.locale.1.6.0.schema.json',
        '',
        "PackageIdentifier: $Id",
        "PackageVersion: $Version",
        'PackageLocale: zh-CN',
        'Publisher: HelloZip',
        "PublisherUrl: $repoUrl",
        "PublisherSupportUrl: $repoUrl/issues",
        'PackageName: HelloZip',
        "PackageUrl: $repoUrl",
        'License: MIT',
        "LicenseUrl: $repoUrl/blob/main/LICENSE",
        "ShortDescription: $(ConvertTo-YamlDoubleQuoted $ShortDescZh)",
        "ReleaseNotesUrl: $releasePage",
        "InstallationNotes: $(ConvertTo-YamlDoubleQuoted $signingDisclosureZh)",
        'Tags:',
        '  - 7z',
        '  - archive',
        '  - compression',
        '  - zip',
        '  - zstd',
        'ManifestType: locale',
        'ManifestVersion: 1.6.0'
    )

    [System.IO.File]::WriteAllText((Join-Path $targetDir "$Id.yaml"), (($versionLines -join "`r`n") + "`r`n"), $utf8NoBom)
    [System.IO.File]::WriteAllText((Join-Path $targetDir "$Id.installer.yaml"), (($installerLines -join "`r`n") + "`r`n"), $utf8NoBom)
    [System.IO.File]::WriteAllText((Join-Path $targetDir "$Id.locale.en-US.yaml"), (($enLocaleLines -join "`r`n") + "`r`n"), $utf8NoBom)
    [System.IO.File]::WriteAllText((Join-Path $targetDir "$Id.locale.zh-CN.yaml"), (($zhLocaleLines -join "`r`n") + "`r`n"), $utf8NoBom)
    return $targetDir
}

$primaryWingetDir = Write-WingetManifestSet `
    -Id $PackageIdentifier `
    -MsiFileName "HelloZip-$Version-x64-selfcontained.msi" `
    -VariantFolder 'selfcontained' `
    -ShortDescEn 'Lightweight, offline-first Windows archive manager (self-contained x64 MSI).' `
    -ShortDescZh '轻量、离线优先的 Windows 压缩与解压工具（自包含 x64 MSI）。' `
    -SelfContained

$generatedPaths = @($scoopPath, $primaryWingetDir)
if ($IncludeFrameworkVariant) {
    $fwWingetDir = Write-WingetManifestSet `
        -Id $FrameworkPackageIdentifier `
        -MsiFileName "HelloZip-$Version-x64.msi" `
        -VariantFolder 'framework' `
        -ShortDescEn 'Lightweight, offline-first Windows archive manager (requires .NET 10 Desktop Runtime x64).' `
        -ShortDescZh '轻量、离线优先的 Windows 压缩与解压工具（需 .NET 10 Desktop Runtime x64）。'
    $generatedPaths += $fwWingetDir
}

Write-Host "Generated package manifests for HelloZip $Version (signing status: $signingStatus):" -ForegroundColor Green
foreach ($path in $generatedPaths) {
    Write-Host "  $path"
}
