#requires -Version 5.1
<#
.SYNOPSIS
Offline safety checks for tools\Test-InstallFlow.ps1 preflight and exit cleanup.

.DESCRIPTION
Dot-sources Test-InstallFlow.ps1 with an isolated temporary package directory and install
directory, then replaces every external install/uninstall boundary with an in-memory stub.
It never invokes msiexec, a real MSI/Burn package, or any real install/uninstall flow.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$script:OfflineChecks = 0

function Assert-OfflineTrue {
    param([bool]$Condition, [string]$Message)
    $script:OfflineChecks++
    if (-not $Condition) {
        throw "Assertion failed: $Message"
    }
}

$script:TempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('HelloZip-InstallFlowOffline-' + [guid]::NewGuid().ToString('N'))
$packageDir = Join-Path $script:TempRoot 'package'
$installDir = Join-Path $script:TempRoot 'install\HelloZip'

try {
    New-Item -ItemType Directory -Path $packageDir -Force | Out-Null
    New-Item -ItemType Directory -Path $installDir -Force | Out-Null
    foreach ($name in @(
        'HelloZip-0.2.0-x64.msi',
        'HelloZip-0.2.0-x64-setup.exe',
        'HelloZip-0.2.0-x64-manifest.txt',
        'SHA256SUMS.txt'
    )) {
        [System.IO.File]::WriteAllText((Join-Path $packageDir $name), 'offline-fixture')
    }

    . (Join-Path $PSScriptRoot 'Test-InstallFlow.ps1') -PackageDir $packageDir -Version '0.2.0' -InstallDir $installDir -SkipBurn -SkipSelfContained

    $installedExePath = Join-Path $installDir 'HelloZip.exe'
    $script:UninstallCalls = New-Object System.Collections.ArrayList
    $script:WaitCalls = New-Object System.Collections.ArrayList
    $script:WaitExitCode = 0
    $script:WaitMarksInstalled = $false

    function Set-FakeInstalled {
        param([bool]$Installed)
        if ($Installed) {
            [System.IO.File]::WriteAllText($installedExePath, 'offline-existing-install')
        } elseif (Test-Path -LiteralPath $installedExePath -PathType Leaf) {
            Remove-Item -LiteralPath $installedExePath -Force
        }
    }

    function Reset-Scenario {
        $script:UninstallCalls.Clear()
        $script:WaitCalls.Clear()
        $script:WaitExitCode = 0
        $script:WaitMarksInstalled = $false
        $script:Checks = 0
        $script:Failures = New-Object System.Collections.ArrayList
        $script:Installed = $false
        $script:KeepInstalled = $false
        Set-FakeInstalled $false
    }

    # Keep the real Test-IsInstalled file probe, but isolate it from the live HKCU state.
    function Get-RegistryValue {
        param([string]$Key, [string]$Name)
        return $null
    }

    # Offline stand-ins for every real uninstall boundary.
    function Invoke-MsiUninstall {
        param([string]$MsiPath)
        [void]$script:UninstallCalls.Add('msiexec /x ' + [System.IO.Path]::GetFileName($MsiPath))
        Set-FakeInstalled $false
    }

    function Invoke-WaitProcess {
        param([string]$FilePath, [string[]]$Arguments, [string]$Label)
        [void]$script:WaitCalls.Add([System.IO.Path]::GetFileName($FilePath) + ' ' + ($Arguments -join ' '))
        if (($Arguments -contains '/uninstall') -or ($Arguments -contains '/x')) {
            [void]$script:UninstallCalls.Add('wait ' + [System.IO.Path]::GetFileName($FilePath) + ' ' + ($Arguments -join ' '))
            Set-FakeInstalled $false
            return 0
        }
        if ($script:WaitMarksInstalled) {
            Set-FakeInstalled $true
        }
        return $script:WaitExitCode
    }

    function Assert-ChecksumSummary {
        param([string]$Label)
        return
    }

    # 1. Preflight refusal: a pre-existing installation must survive untouched and never be uninstalled.
    Reset-Scenario
    Set-FakeInstalled $true
    $refusalCode = Invoke-InstallFlow 6>$null
    Assert-OfflineTrue ($refusalCode -eq 1) 'preflight refusal must return exit code 1.'
    Assert-OfflineTrue ($script:Failures.Count -ge 1 -and ($script:Failures[0] -match 'refuses to modify an existing installation')) 'preflight must refuse an existing installation.'
    Assert-OfflineTrue ($script:UninstallCalls.Count -eq 0) 'preflight refusal must not invoke any uninstall.'
    Assert-OfflineTrue ((Test-Path -LiteralPath $installedExePath -PathType Leaf) -and ([System.IO.File]::ReadAllText($installedExePath) -eq 'offline-existing-install')) 'preflight refusal must preserve the existing installation files.'
    Assert-OfflineTrue ($script:WaitCalls.Count -eq 0) 'preflight refusal must not run any installer or uninstaller process.'

    # 2. Unclear ownership: installed state exists but this run never confirmed installing it.
    Reset-Scenario
    Set-FakeInstalled $true
    $script:Installed = $false
    Invoke-CleanupIfNeeded 6>$null
    Assert-OfflineTrue ($script:UninstallCalls.Count -eq 0) 'unowned installed state must never be uninstalled.'
    Assert-OfflineTrue (Test-Path -LiteralPath $installedExePath -PathType Leaf) 'unowned installed state must be left in place.'

    # 3. Failed install attempt that still leaves installation state: ownership is unclear, so never uninstall.
    Reset-Scenario
    $script:WaitExitCode = 1603
    $script:WaitMarksInstalled = $true
    $failedInstallCode = Invoke-InstallFlow 6>$null
    Assert-OfflineTrue ($failedInstallCode -eq 1) 'failed install flow must return exit code 1.'
    Assert-OfflineTrue ($script:WaitCalls.Count -ge 1) 'failed install scenario must attempt the offline MSI install stub.'
    Assert-OfflineTrue ($script:UninstallCalls.Count -eq 0) 'failed install with leftover state must not trigger an uninstall.'
    Assert-OfflineTrue (Test-Path -LiteralPath $installedExePath -PathType Leaf) 'failed install leftover state must be left in place.'

    # 4. -KeepInstalled: an owned installation must not be removed by exit cleanup.
    Reset-Scenario
    Set-FakeInstalled $true
    $script:Installed = $true
    $script:KeepInstalled = $true
    Invoke-CleanupIfNeeded 6>$null
    Assert-OfflineTrue ($script:UninstallCalls.Count -eq 0) '-KeepInstalled must never invoke an uninstall from exit cleanup.'
    Assert-OfflineTrue (Test-Path -LiteralPath $installedExePath -PathType Leaf) '-KeepInstalled must leave the installed files in place.'

    # 5. Owned installation still present: cleanup is allowed to uninstall it.
    Reset-Scenario
    Set-FakeInstalled $true
    $script:Installed = $true
    Invoke-CleanupIfNeeded 6>$null
    Assert-OfflineTrue ($script:UninstallCalls.Count -ge 1) 'cleanup must uninstall an installation confirmed by this run.'
    Assert-OfflineTrue (-not (Test-Path -LiteralPath $installedExePath -PathType Leaf)) 'owned cleanup must remove the installed state through the stub.'

    # 6. Owned flag but installation already gone: cleanup must do nothing.
    Reset-Scenario
    $script:Installed = $true
    Invoke-CleanupIfNeeded 6>$null
    Assert-OfflineTrue ($script:UninstallCalls.Count -eq 0) 'cleanup must not invoke an uninstall when nothing is installed.'

    Write-Host "PASS  Test-InstallFlow offline safety checks ($($script:OfflineChecks) assertions)"
} finally {
    if (Test-Path -LiteralPath $script:TempRoot) {
        Remove-Item -LiteralPath $script:TempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
