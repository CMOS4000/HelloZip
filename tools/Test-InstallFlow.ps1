#requires -Version 5.1
<#
.SYNOPSIS
Exercises the per-user MSI / Burn install, reinstall, verification and uninstall flow for HelloZip.

.DESCRIPTION
Runs against artifacts\package by default. It silently installs the per-user MSI (no elevation),
verifies files, CLI version, Start Menu shortcut and HKCU registration (Shell extension CLSIDs,
classic context-menu verbs, file-association capabilities), reinstalls the same version
(AllowSameVersionUpgrades), then uninstalls and checks cleanup. Unless -SkipBurn is passed it also
installs and uninstalls the Burn Setup EXE. When -OldMsiPath points at an older
HelloZip-<oldVersion>-x64.msi, the script first installs that version and then upgrades to the
current package, checking that the old versioned shell directory is removed and InstallDir is
preserved. The script always tries to leave the machine uninstalled (unless -KeepInstalled is passed).

Explorer context-menu visibility and visual checks remain manual steps documented in
docs\RELEASE_CHECKLIST.md. This script is intentionally NOT part of the default Verify gate because
it really installs and uninstalls HelloZip on the current user profile.
#>
[CmdletBinding()]
param(
    [string]$PackageDir = '',
    [string]$Version = '',
    [string]$InstallDir = '',
    [string]$OldMsiPath = '',
    [switch]$SkipBurn,
    [switch]$SkipSelfContained,
    [switch]$KeepInstalled
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($PackageDir)) {
    $PackageDir = Join-Path $root 'artifacts\package'
}
if (-not (Test-Path -LiteralPath $PackageDir -PathType Container)) {
    throw "Package directory was not found: $PackageDir"
}
$PackageDir = (Resolve-Path -LiteralPath $PackageDir).Path
[xml]$buildProps = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = [string]$buildProps.Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must be a three-part numeric version: '$Version'"
}
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\HelloZip'
}
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$programsParent = Split-Path -Parent $InstallDir
$programsParentExistedBefore = Test-Path -LiteralPath $programsParent -PathType Container
$startMenuPrograms = [Environment]::GetFolderPath('Programs')
$startMenuDir = Join-Path $startMenuPrograms 'HelloZip'
$startMenuShortcut = Join-Path $startMenuDir 'HelloZip.lnk'
$msiPath = Join-Path $PackageDir ("HelloZip-$Version-x64.msi")
$setupPath = Join-Path $PackageDir ("HelloZip-$Version-x64-setup.exe")
$manifestPath = Join-Path $PackageDir ("HelloZip-$Version-x64-manifest.txt")
$selfMsiPath = Join-Path $PackageDir ("HelloZip-$Version-x64-selfcontained.msi")
$selfSetupPath = Join-Path $PackageDir ("HelloZip-$Version-x64-selfcontained-setup.exe")
$selfManifestPath = Join-Path $PackageDir ("HelloZip-$Version-x64-selfcontained-manifest.txt")
$sumsPath = Join-Path $PackageDir 'SHA256SUMS.txt'
$shellDll = Join-Path $InstallDir ("shell\$Version\HelloZip.ShellExtension.dll")

$script:Checks = 0
$script:Failures = New-Object System.Collections.ArrayList
$script:Installed = $false

function Write-Step {
    param([string]$Message)
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Assert-True {
    param([bool]$Condition, [string]$Message)
    $script:Checks++
    if (-not $Condition) {
        [void]$script:Failures.Add($Message)
        Write-Host "FAIL  $Message" -ForegroundColor Red
    } else {
        Write-Host "PASS  $Message" -ForegroundColor Green
    }
}

function Get-RegistryValue {
    param([string]$Key, [string]$Name)
    try {
        $item = Get-ItemProperty -LiteralPath $Key -Name $Name -ErrorAction Stop
        return $item.$Name
    } catch {
        return $null
    }
}

function Test-RegistryKey {
    param([string]$Key)
    return (Test-Path -LiteralPath $Key)
}

function Invoke-WaitProcess {
    param([string]$FilePath, [string[]]$Arguments, [string]$Label)
    $process = Start-Process -FilePath $FilePath -ArgumentList $Arguments -Wait -PassThru
    $code = $process.ExitCode
    Write-Host ("  {0}: exit code {1}" -f $Label, $code)
    return $code
}

function Invoke-MsiInstall {
    param([string]$MsiPath)
    $msiArgs = @('/i', ('"' + $MsiPath + '"'), '/qn', '/norestart')
    if ($InstallDir -ne [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs\HelloZip')).TrimEnd('\')) {
        $msiArgs += ('INSTALLFOLDER="' + $InstallDir + '"')
    }
    $code = Invoke-WaitProcess -FilePath 'msiexec.exe' -Arguments $msiArgs -Label 'msiexec /i'
    if ($code -ne 0 -and $code -ne 3010 -and $code -ne 1641) {
        throw "MSI install failed with exit code $code"
    }
    if ($code -ne 0) {
        Write-Warning "MSI install reported success-with-reboot exit code $code; continuing without reboot."
    }
}

function Invoke-MsiUninstall {
    param([string]$MsiPath)
    $code = Invoke-WaitProcess -FilePath 'msiexec.exe' -Arguments @('/x', ('"' + $MsiPath + '"'), '/qn', '/norestart') -Label 'msiexec /x'
    if ($code -ne 0 -and $code -ne 3010 -and $code -ne 1641) {
        throw "MSI uninstall failed with exit code $code"
    }
}

function Invoke-BurnUninstall {
    # A Burn uninstall is verified by its OWN exit code (must be 0) and by the product
    # actually being gone. If either check fails we may use msiexec /x as CLEANUP only:
    # the test records a failure unconditionally, so a successful fallback can never turn
    # a broken Burn uninstall into PASS.
    param([string]$SetupPath, [string]$MsiPath, [string]$Label)
    $code = Invoke-WaitProcess -FilePath $SetupPath -Arguments @('/uninstall', '/quiet', '/norestart') -Label $Label
    $installedAfterBurn = Test-IsInstalled
    if ($code -eq 0 -and -not $installedAfterBurn) {
        Write-Host "  $Label verified: exit code 0 and product removed." -ForegroundColor Green
        return
    }
    $problem = if ($code -ne 0) {
        "$Label returned non-zero exit code $code"
    } else {
        "$Label returned exit code 0 but the product is still installed"
    }
    Write-Warning "$problem; attempting msiexec /x cleanup (cleanup cannot turn this failure into a pass)."
    $cleanupError = ''
    try {
        Invoke-MsiUninstall -MsiPath $MsiPath
    } catch {
        $cleanupError = $_.Exception.Message
        Write-Warning "msiexec /x cleanup after failed Burn uninstall also failed: $cleanupError"
    }
    $finalState = if (Test-IsInstalled) { 'product is still installed after msiexec /x cleanup' } else { 'msiexec /x cleanup removed the product' }
    $extra = if ([string]::IsNullOrWhiteSpace($cleanupError)) { '' } else { "; cleanup error: $cleanupError" }
    # Record the Burn failure regardless of whether msiexec /x cleaned up afterwards.
    Assert-True $false "$Label FAILED: $problem; $finalState$extra"
}

function Test-IsInstalled {
    return ((Test-Path -LiteralPath (Join-Path $InstallDir 'HelloZip.exe') -PathType Leaf) -or
            ($null -ne (Get-RegistryValue 'HKCU:\Software\HelloZip\InstallerState' 'InstallDir')))
}

function Assert-InstalledState {
    param([string]$Label, [switch]$SelfContained)
    Write-Step "Verifying installed state: $Label"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'HelloZip.exe') -PathType Leaf) "$Label`: HelloZip.exe installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'hz.exe') -PathType Leaf) "$Label`: hz.exe installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'HelloZip.Worker.exe') -PathType Leaf) "$Label`: HelloZip.Worker.exe installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'HelloZip.Core.dll') -PathType Leaf) "$Label`: HelloZip.Core.dll installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'engine\HelloZip.Engine.dll') -PathType Leaf) "$Label`: native engine DLL installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'engine\7z.dll') -PathType Leaf) "$Label`: ZS 7z.dll installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'engine\7z-official.dll') -PathType Leaf) "$Label`: official 7z.dll installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'engine\7z.sfx') -PathType Leaf) "$Label`: bundled 7z.sfx installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'engine\7zCon.sfx') -PathType Leaf) "$Label`: bundled 7zCon.sfx installed"
    Assert-True (Test-Path -LiteralPath $shellDll -PathType Leaf) "$Label`: versioned Shell extension DLL installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'icons\7z.ico') -PathType Leaf) "$Label`: format icons installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'README-INSTALL.txt') -PathType Leaf) "$Label`: README-INSTALL.txt installed"
    Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'THIRD_PARTY_NOTICES.md') -PathType Leaf) "$Label`: THIRD_PARTY_NOTICES.md installed"
    if ($SelfContained) {
        foreach ($runtimeFile in @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll', 'PresentationFramework.dll', 'WindowsBase.dll')) {
            Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir $runtimeFile) -PathType Leaf) "$Label`: bundled runtime file $runtimeFile installed"
        }
        foreach ($configName in @('HelloZip.runtimeconfig.json', 'hz.runtimeconfig.json', 'HelloZip.Worker.runtimeconfig.json')) {
            $configPath = Join-Path $InstallDir $configName
            $configText = if (Test-Path -LiteralPath $configPath -PathType Leaf) { Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 } else { '' }
            Assert-True ($configText -match '"includedFrameworks"' -and $configText -notmatch '"framework"\s*:') "$Label`: $configName is self-contained (includedFrameworks, no shared framework)"
        }
    } else {
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'coreclr.dll') -PathType Leaf)) "$Label`: framework-dependent payload does not bundle coreclr.dll"
    }

    $hzExe = Join-Path $InstallDir 'hz.exe'
    $versionOutput = (& $hzExe --version 2>&1 | Out-String).Trim()
    Assert-True ($LASTEXITCODE -eq 0 -and $versionOutput -match ('hz ' + [regex]::Escape($Version))) "$Label`: hz.exe --version reports $Version (got '$versionOutput')"
    if ($SelfContained) {
        $selfTestDir = Join-Path ([System.IO.Path]::GetTempPath()) ('hz-installflow-selftest-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $selfTestDir -Force | Out-Null
        try {
            $reportPath = Join-Path $selfTestDir 'report.txt'
            $dataDir = Join-Path $selfTestDir 'profile'
            $selfTestProcess = Start-Process -FilePath (Join-Path $InstallDir 'HelloZip.exe') -ArgumentList @('--self-test', ('"' + $reportPath + '"'), '--data-dir', ('"' + $dataDir + '"')) -PassThru
            if (-not $selfTestProcess.WaitForExit(60000)) {
                try { $selfTestProcess.Kill() } catch { }
                Assert-True $false "$Label`: installed HelloZip.exe --self-test timed out"
            } else {
                Assert-True ($selfTestProcess.ExitCode -eq 0) "$Label`: installed HelloZip.exe --self-test exit code 0 (got $($selfTestProcess.ExitCode))"
                $reportText = if (Test-Path -LiteralPath $reportPath -PathType Leaf) { Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 } else { '' }
                Assert-True ($reportText -match '(?m)^status=OK\s*$') "$Label`: installed HelloZip.exe --self-test reports status=OK"
            }
        } finally {
            try { Remove-Item -LiteralPath $selfTestDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
        }
    }

    $savedDir = [string](Get-RegistryValue 'HKCU:\Software\HelloZip\InstallerState' 'InstallDir')
    Assert-True (-not [string]::IsNullOrWhiteSpace($savedDir) -and
        ([System.IO.Path]::GetFullPath($savedDir).TrimEnd('\') -ieq $InstallDir)) "$Label`: InstallerState\InstallDir = $InstallDir (got '$savedDir')"
    Assert-True ($null -ne (Get-RegistryValue 'HKCU:\Software\HelloZip\InstallerState' 'StartMenuShortcut')) "$Label`: InstallerState\StartMenuShortcut registered"
    Assert-True (Test-RegistryKey 'HKCU:\Software\HelloZip\InstallerState\Files') "$Label`: InstallerState\Files component key present"

    $shellClsid = '{6f2d8c10-3a41-4b9e-9c11-417209551008}'
    $inproc = Get-RegistryValue "HKCU:\Software\Classes\CLSID\$shellClsid\InprocServer32" '(default)'
    Assert-True (-not [string]::IsNullOrWhiteSpace([string]$inproc) -and
        ([System.IO.Path]::GetFullPath([string]$inproc).TrimEnd('\') -ieq $shellDll)) "$Label`: CLSID $shellClsid InprocServer32 points to versioned Shell extension DLL (got '$inproc')"
    foreach ($scope in @('*', 'Directory')) {
        $handler = Get-RegistryValue "HKCU:\Software\Classes\$scope\shellex\ContextMenuHandlers\HelloZip" '(default)'
        Assert-True ([string]$handler -ieq $shellClsid) "$Label`: $scope\shellex\ContextMenuHandlers\HelloZip points to the Shell extension CLSID (got '$handler')"
    }
    foreach ($legacyClsid in @(
        '{6f2d8c10-3a41-4b9e-9c11-417209551001}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551002}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551003}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551004}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551005}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551006}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551007}'
    )) {
        Assert-True (-not (Test-RegistryKey "HKCU:\Software\Classes\CLSID\$legacyClsid")) "$Label`: legacy CLSID $legacyClsid removed"
    }
    foreach ($scope in @('*', 'Directory')) {
        foreach ($legacyVerb in @('HelloZip', 'HelloZip.01.Open', 'HelloZip.02.Test', 'HelloZip.03.SmartExtract', 'HelloZip.04.SmartExtractToFolder', 'HelloZip.05.Compress', 'HelloZip.06.Hash')) {
            Assert-True (-not (Test-RegistryKey "HKCU:\Software\Classes\$scope\shell\$legacyVerb")) "$Label`: legacy $scope\shell\$legacyVerb removed"
        }
    }
    Assert-True (Test-RegistryKey 'HKCU:\Software\Classes\HelloZip.Archive') "$Label`: HelloZip.Archive ProgID registered"
    Assert-True ((Get-RegistryValue 'HKCU:\Software\Classes\HelloZip.Archive.zip' '(default)') -eq 'HelloZip ZIP Archive') "$Label`: HelloZip.Archive.zip ProgID registered"
    Assert-True ((Get-RegistryValue 'HKCU:\Software\HelloZip\Capabilities\FileAssociations' '.zip') -eq 'HelloZip.Archive.zip') "$Label`: file-association capability .zip -> HelloZip.Archive.zip"
    Assert-True ((Get-RegistryValue 'HKCU:\Software\RegisteredApplications' 'HelloZip') -eq 'Software\HelloZip\Capabilities') "$Label`: RegisteredApplications entry present"
    Assert-True (Test-Path -LiteralPath $startMenuShortcut -PathType Leaf) "$Label`: Start Menu shortcut exists ($startMenuShortcut)"
}

function Assert-UninstalledState {
    param([string]$Label)
    Write-Step "Verifying uninstalled state: $Label"
    Assert-True (-not (Test-Path -LiteralPath $InstallDir)) "$Label`: install directory removed ($InstallDir)"
    if ($programsParentExistedBefore) {
        Assert-True (Test-Path -LiteralPath $programsParent -PathType Container) "$Label`: shared parent directory preserved ($programsParent)"
    }
    Assert-True ($null -eq (Get-RegistryValue 'HKCU:\Software\HelloZip\InstallerState' 'InstallDir')) "$Label`: InstallerState\InstallDir value removed"
    Assert-True ($null -eq (Get-RegistryValue 'HKCU:\Software\HelloZip\InstallerState' 'StartMenuShortcut')) "$Label`: InstallerState\StartMenuShortcut value removed"
    Assert-True (-not (Test-RegistryKey 'HKCU:\Software\HelloZip\InstallerState\Files')) "$Label`: InstallerState\Files key removed"
    $shellClsid = '{6f2d8c10-3a41-4b9e-9c11-417209551008}'
    Assert-True (-not (Test-RegistryKey "HKCU:\Software\Classes\CLSID\$shellClsid")) "$Label`: context menu CLSID $shellClsid removed"
    foreach ($scope in @('*', 'Directory')) {
        Assert-True (-not (Test-RegistryKey "HKCU:\Software\Classes\$scope\shellex\ContextMenuHandlers\HelloZip")) "$Label`: $scope\shellex\ContextMenuHandlers\HelloZip removed"
    }
    foreach ($legacyClsid in @(
        '{6f2d8c10-3a41-4b9e-9c11-417209551001}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551002}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551003}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551004}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551005}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551006}',
        '{6f2d8c10-3a41-4b9e-9c11-417209551007}'
    )) {
        Assert-True (-not (Test-RegistryKey "HKCU:\Software\Classes\CLSID\$legacyClsid")) "$Label`: legacy CLSID $legacyClsid removed"
    }
    foreach ($scope in @('*', 'Directory')) {
        foreach ($legacyVerb in @('HelloZip', 'HelloZip.01.Open', 'HelloZip.02.Test', 'HelloZip.03.SmartExtract', 'HelloZip.04.SmartExtractToFolder', 'HelloZip.05.Compress', 'HelloZip.06.Hash')) {
            Assert-True (-not (Test-RegistryKey "HKCU:\Software\Classes\$scope\shell\$legacyVerb")) "$Label`: legacy $scope\shell\$legacyVerb removed"
        }
    }
    Assert-True (-not (Test-RegistryKey 'HKCU:\Software\Classes\HelloZip.Archive')) "$Label`: HelloZip.Archive ProgID removed"
    Assert-True (-not (Test-RegistryKey 'HKCU:\Software\HelloZip\Capabilities')) "$Label`: HelloZip\Capabilities removed"
    Assert-True ($null -eq (Get-RegistryValue 'HKCU:\Software\RegisteredApplications' 'HelloZip')) "$Label`: RegisteredApplications entry removed"
    Assert-True (-not (Test-Path -LiteralPath $startMenuShortcut)) "$Label`: Start Menu shortcut removed"
    Assert-True (-not (Test-Path -LiteralPath $startMenuDir)) "$Label`: Start Menu folder removed"
}

function Assert-ChecksumSummary {
    param([string]$Label)
    Write-Step "Verifying package checksum summary: $Label"
    if (-not (Test-Path -LiteralPath $sumsPath -PathType Leaf)) {
        Assert-True $false "$Label`: SHA256SUMS.txt exists ($sumsPath)"
        return
    }
    $lines = @(Get-Content -LiteralPath $sumsPath -Encoding UTF8 | Where-Object { $_ -match '\S' })
    $expected = @(
        [System.IO.Path]::GetFileName($msiPath),
        [System.IO.Path]::GetFileName($setupPath),
        [System.IO.Path]::GetFileName($manifestPath)
    )
    if (-not $SkipSelfContained) {
        $expected += @(
            [System.IO.Path]::GetFileName($selfMsiPath),
            [System.IO.Path]::GetFileName($selfSetupPath),
            [System.IO.Path]::GetFileName($selfManifestPath)
        )
    }
    foreach ($name in $expected) {
        $line = @($lines | Where-Object { $_ -match ('\s' + [regex]::Escape($name) + '$') })
        Assert-True ($line.Count -eq 1) "$Label`: SHA256SUMS.txt lists $name"
        if ($line.Count -eq 1) {
            $parts = $line[0] -split '\s+', 2
            $actual = (Get-FileHash -LiteralPath (Join-Path $PackageDir $name) -Algorithm SHA256).Hash.ToLowerInvariant()
            Assert-True ($parts[0].ToLowerInvariant() -eq $actual) "$Label`: $name SHA-256 matches SHA256SUMS.txt"
        }
    }
}

function Invoke-CleanupIfNeeded {
    if ($KeepInstalled) { return }
    # Only clean up an installation this run itself confirmed installing. A pre-existing
    # installation refused by preflight, or any state whose ownership is unclear (for
    # example after a failed install attempt), must never be uninstalled here.
    if (-not $script:Installed) { return }
    if (-not (Test-IsInstalled)) { return }
    Write-Host '  cleanup: attempting MSI/Burn uninstall to leave the machine clean' -ForegroundColor Yellow
    foreach ($candidateMsi in @($msiPath, $selfMsiPath)) {
        if (-not (Test-IsInstalled)) { break }
        if (Test-Path -LiteralPath $candidateMsi -PathType Leaf) {
            try { Invoke-MsiUninstall -MsiPath $candidateMsi } catch { Write-Warning $_.Exception.Message }
        }
    }
    foreach ($candidateSetup in @($setupPath, $selfSetupPath)) {
        if (-not (Test-IsInstalled)) { break }
        if (Test-Path -LiteralPath $candidateSetup -PathType Leaf) {
            try { [void](Invoke-WaitProcess -FilePath $candidateSetup -Arguments @('/uninstall', '/quiet', '/norestart') -Label 'Burn uninstall (cleanup)') } catch { Write-Warning $_.Exception.Message }
        }
    }
}

# Exit-code contract: Invoke-InstallFlow returns only the numeric $exitCode (0/1).
# Progress and assertion messages are written with Write-Host (host stream only), and
# native/helper output must stay captured or discarded. Keep it that way: any stray
# command output reaching the pipeline would make the caller receive an array/mixed
# objects instead of the intended numeric exit code, so `exit (Invoke-InstallFlow)`
# at the bottom of this script depends on this function producing no other output.
function Invoke-InstallFlow {
$exitCode = 0
try {
    $requiredArtifacts = @($msiPath, $setupPath, $manifestPath, $sumsPath)
    if (-not $SkipSelfContained) {
        $requiredArtifacts += @($selfMsiPath, $selfSetupPath, $selfManifestPath)
    }
    foreach ($required in $requiredArtifacts) {
        if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
            throw "Required package artifact was not found: $required"
        }
    }
    if (Test-IsInstalled) {
        throw "HelloZip appears to be already installed (install dir or InstallerState\InstallDir present). Uninstall it first; this script refuses to modify an existing installation."
    }
    Assert-ChecksumSummary -Label 'preflight'

    if (-not [string]::IsNullOrWhiteSpace($OldMsiPath)) {
        if (-not (Test-Path -LiteralPath $OldMsiPath -PathType Leaf)) {
            throw "Old MSI for upgrade testing was not found: $OldMsiPath"
        }
        $OldMsiPath = (Resolve-Path -LiteralPath $OldMsiPath).Path
        $oldLeaf = [System.IO.Path]::GetFileNameWithoutExtension($OldMsiPath)
        if ($oldLeaf -notmatch '^HelloZip-(\d+\.\d+\.\d+)-x64$') {
            throw "Old MSI name must look like HelloZip-<version>-x64.msi: $oldLeaf"
        }
        $oldVersion = $Matches[1]
        if ($oldVersion -eq $Version) {
            throw "Old MSI version ($oldVersion) must differ from the package version ($Version)."
        }
        $oldShellDll = Join-Path $InstallDir ("shell\$oldVersion\HelloZip.ShellExtension.dll")

        Write-Step "Cross-version upgrade: install old MSI $oldVersion first ($OldMsiPath)"
        Invoke-MsiInstall -MsiPath $OldMsiPath
        $script:Installed = $true
        Assert-True (Test-Path -LiteralPath (Join-Path $InstallDir 'hz.exe') -PathType Leaf) "old $oldVersion`: hz.exe installed"
        $oldVersionOutput = (& (Join-Path $InstallDir 'hz.exe') --version 2>&1 | Out-String).Trim()
        Assert-True ($LASTEXITCODE -eq 0 -and $oldVersionOutput -match ('hz ' + [regex]::Escape($oldVersion))) "old $oldVersion`: hz.exe --version reports $oldVersion (got '$oldVersionOutput')"
        Assert-True (Test-Path -LiteralPath $oldShellDll -PathType Leaf) "old $oldVersion`: versioned Shell extension DLL installed"
        $oldHandlerClsid = [string](Get-RegistryValue 'HKCU:\Software\Classes\*\shellex\ContextMenuHandlers\HelloZip' '(default)')
        $oldClsidKey = if (-not [string]::IsNullOrWhiteSpace($oldHandlerClsid)) {
            "HKCU:\Software\Classes\CLSID\$oldHandlerClsid\InprocServer32"
        } else { $null }
        $oldInproc = if ($null -ne $oldClsidKey) { [string](Get-RegistryValue $oldClsidKey '(default)') } else { '' }
        Assert-True (-not [string]::IsNullOrWhiteSpace($oldHandlerClsid) -and
            -not [string]::IsNullOrWhiteSpace($oldInproc) -and
            ([System.IO.Path]::GetFullPath($oldInproc).TrimEnd('\') -ieq $oldShellDll)) "old $oldVersion`: *\shellex\ContextMenuHandlers\HelloZip CLSID ($oldHandlerClsid) points to old versioned Shell extension DLL (got '$oldInproc')"
        $oldSavedDir = [string](Get-RegistryValue 'HKCU:\Software\HelloZip\InstallerState' 'InstallDir')
        Assert-True (-not [string]::IsNullOrWhiteSpace($oldSavedDir) -and
            ([System.IO.Path]::GetFullPath($oldSavedDir).TrimEnd('\') -ieq $InstallDir)) "old $oldVersion`: InstallerState\InstallDir = $InstallDir (got '$oldSavedDir')"

        Write-Step "Cross-version upgrade: install new MSI $Version over $oldVersion (MajorUpgrade)"
        Invoke-MsiInstall -MsiPath $msiPath
        Assert-InstalledState -Label "upgrade $oldVersion -> $Version"
        $oldShellDir = Join-Path $InstallDir ("shell\$oldVersion")
        Assert-True (-not (Test-Path -LiteralPath $oldShellDir)) "upgrade $oldVersion -> $Version`: old shell\$oldVersion directory removed"
        $upgradedSavedDir = [string](Get-RegistryValue 'HKCU:\Software\HelloZip\InstallerState' 'InstallDir')
        Assert-True (-not [string]::IsNullOrWhiteSpace($upgradedSavedDir) -and
            ([System.IO.Path]::GetFullPath($upgradedSavedDir).TrimEnd('\') -ieq $InstallDir)) "upgrade $oldVersion -> $Version`: InstallDir preserved ($InstallDir)"
    } else {
        Write-Step "MSI silent install (per-user, no elevation): $msiPath"
        Invoke-MsiInstall -MsiPath $msiPath
        $script:Installed = $true
        Assert-InstalledState -Label 'MSI install'
    }

    Write-Step 'Same-version reinstall (MajorUpgrade AllowSameVersionUpgrades)'
    Invoke-MsiInstall -MsiPath $msiPath
    Assert-InstalledState -Label 'same-version reinstall'

    Write-Step 'MSI silent uninstall'
    Invoke-MsiUninstall -MsiPath $msiPath
    $script:Installed = Test-IsInstalled
    Assert-UninstalledState -Label 'MSI uninstall'

    if (-not $SkipBurn) {
        Write-Step "Burn Setup EXE silent install: $setupPath"
        $burnInstallCode = Invoke-WaitProcess -FilePath $setupPath -Arguments @('/quiet', '/norestart') -Label 'Burn install'
        if ($burnInstallCode -ne 0 -and $burnInstallCode -ne 3010 -and $burnInstallCode -ne 1641) {
            throw "Burn install failed with exit code $burnInstallCode"
        }
        $script:Installed = $true
        Assert-InstalledState -Label 'Burn install'

        Write-Step 'Burn Setup EXE silent uninstall'
        Invoke-BurnUninstall -SetupPath $setupPath -MsiPath $msiPath -Label 'Burn uninstall'
        $script:Installed = Test-IsInstalled
        Assert-UninstalledState -Label 'Burn uninstall'
    } else {
        Write-Host '  Burn install/uninstall skipped (-SkipBurn).'
    }

    if (-not $SkipSelfContained) {
        Write-Step "Self-contained MSI silent install (per-user, bundled .NET 10 runtime): $selfMsiPath"
        Invoke-MsiInstall -MsiPath $selfMsiPath
        $script:Installed = $true
        Assert-InstalledState -Label 'self-contained MSI install' -SelfContained

        Write-Step 'Self-contained same-version reinstall (MajorUpgrade AllowSameVersionUpgrades)'
        Invoke-MsiInstall -MsiPath $selfMsiPath
        Assert-InstalledState -Label 'self-contained same-version reinstall' -SelfContained

        Write-Step 'Self-contained MSI silent uninstall'
        Invoke-MsiUninstall -MsiPath $selfMsiPath
        $script:Installed = Test-IsInstalled
        Assert-UninstalledState -Label 'self-contained MSI uninstall'

        if (-not $SkipBurn) {
            Write-Step "Self-contained Burn Setup EXE silent install: $selfSetupPath"
            $selfBurnCode = Invoke-WaitProcess -FilePath $selfSetupPath -Arguments @('/quiet', '/norestart') -Label 'self-contained Burn install'
            if ($selfBurnCode -ne 0 -and $selfBurnCode -ne 3010 -and $selfBurnCode -ne 1641) {
                throw "Self-contained Burn install failed with exit code $selfBurnCode"
            }
            $script:Installed = $true
            Assert-InstalledState -Label 'self-contained Burn install' -SelfContained

            Write-Step 'Self-contained Burn Setup EXE silent uninstall'
            Invoke-BurnUninstall -SetupPath $selfSetupPath -MsiPath $selfMsiPath -Label 'self-contained Burn uninstall'
            $script:Installed = Test-IsInstalled
            Assert-UninstalledState -Label 'self-contained Burn uninstall'
        } else {
            Write-Host '  Self-contained Burn install/uninstall skipped (-SkipBurn).'
        }
    } else {
        Write-Host '  Self-contained variant install/uninstall skipped (-SkipSelfContained).'
    }
} catch {
    [void]$script:Failures.Add($_.Exception.Message)
    Write-Host "FAIL  $($_.Exception.Message)" -ForegroundColor Red
} finally {
    try { Invoke-CleanupIfNeeded } catch { Write-Warning $_.Exception.Message }
    if ($KeepInstalled) {
        Write-Host '  -KeepInstalled set: leaving any installed HelloZip in place.' -ForegroundColor Yellow
    }
}

Write-Host ''
if ($script:Failures.Count -eq 0) {
    Write-Host "Install flow PASS ($($script:Checks) checks)" -ForegroundColor Green
    Write-Host 'Manual follow-up: verify Explorer context-menu visibility in a real desktop session (docs\RELEASE_CHECKLIST.md section 3.5).'
} else {
    Write-Host "Install flow FAIL ($($script:Failures.Count) failures / $($script:Checks) checks)" -ForegroundColor Red
    foreach ($failure in $script:Failures) {
        Write-Host "  - $failure" -ForegroundColor Red
    }
    $exitCode = 1
}
return $exitCode
}

if ($MyInvocation.InvocationName -eq '.') { return }
# exit receives only the numeric 0/1 code returned by Invoke-InstallFlow (see contract above).
exit (Invoke-InstallFlow)
