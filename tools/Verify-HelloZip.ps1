[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipWpfSmoke,
    [switch]$Clean,
    [switch]$NoIncremental
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$expectedOfficialSevenZipSha256 = '500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e'
$expectedSfxSha256 = '73af2700392aa92bc9342ae63844dfeed157d8d68bd356326a9bddb5e9e312d7'
$expectedSfxConsoleSha256 = '0aee2fc9478ca520068fc758d6b21854fd9993034a045364a8991e068080706c'
$commonModule = Join-Path $PSScriptRoot 'HelloZip.Installer.Common.ps1'
if (-not (Test-Path -LiteralPath $commonModule -PathType Leaf)) {
    throw "Shared installer module was not found next to this script: $commonModule"
}
. $commonModule
$script:FullRebuild = [bool]$Clean -or [bool]$NoIncremental
$script:PlatformToolsetOverride = [string]$env:HZ_PLATFORM_TOOLSET
if (-not [string]::IsNullOrWhiteSpace($script:PlatformToolsetOverride) -and $script:PlatformToolsetOverride -notmatch '^v\d+$') {
    throw "Invalid HZ_PLATFORM_TOOLSET '$script:PlatformToolsetOverride' (expected e.g. v143 or v145)."
}
$script:PlatformToolsetArg = if ([string]::IsNullOrWhiteSpace($script:PlatformToolsetOverride)) { '' } else { ' /p:PlatformToolset=' + $script:PlatformToolsetOverride }
if ([bool]$Clean) {
    $script:BuildModeText = 'clean full rebuild requested (-Clean: generated directories removed first)'
    $script:BuildModeShort = 'clean full rebuild'
} elseif ([bool]$NoIncremental) {
    $script:BuildModeText = 'full rebuild requested (-NoIncremental; generated directories were not deleted)'
    $script:BuildModeShort = 'full rebuild without cleanup'
} else {
    $script:BuildModeText = 'incremental allowed (up-to-date projects are not recompiled by default)'
    $script:BuildModeShort = 'incremental allowed'
}

function Write-Step {
    param([string]$Message)
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Write-Pass {
    param([string]$Message)
    Write-Host "PASS  $Message" -ForegroundColor Green
}

function Get-HelloZipTempSnapshot {
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $paths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $topLevelDirs = 0
    $topLevelFiles = 0
    $nestedDirs = 0
    $files = 0
    [long]$bytes = 0
    $topEntries = @()
    try {
        $topEntries = @([IO.Directory]::GetFileSystemEntries($tempRoot, '*', [IO.SearchOption]::TopDirectoryOnly))
    }
    catch { }
    foreach ($entry in $topEntries) {
        $name = [IO.Path]::GetFileName($entry)
        if ($name -notlike 'HelloZip*' -and $name -notlike 'hz-*') { continue }
        [void]$paths.Add($entry.Substring($tempRoot.Length + 1))
        if ([IO.Directory]::Exists($entry)) {
            $topLevelDirs++
            try {
                foreach ($item in [IO.Directory]::EnumerateFileSystemEntries($entry, '*', [IO.SearchOption]::AllDirectories)) {
                    [void]$paths.Add($item.Substring($tempRoot.Length + 1))
                    if ([IO.Directory]::Exists($item)) { $nestedDirs++ }
                    else {
                        $files++
                        $bytes += (New-Object IO.FileInfo $item).Length
                    }
                }
            }
            catch { }
        }
        else {
            $topLevelFiles++
            $files++
            try { $bytes += (New-Object IO.FileInfo $entry).Length } catch { }
        }
    }
    return [pscustomobject]@{
        TempRoot = $tempRoot
        Paths = $paths
        TopLevelDirs = $topLevelDirs
        TopLevelFiles = $topLevelFiles
        NestedDirs = $nestedDirs
        Files = $files
        Bytes = $bytes
    }
}

$script:VerifyLogDir = Join-Path $root 'artifacts\verify\logs'
if (-not (Test-Path -LiteralPath $script:VerifyLogDir)) {
    New-Item -ItemType Directory -Path $script:VerifyLogDir -Force | Out-Null
}
$tempResidueBefore = Get-HelloZipTempSnapshot

function Invoke-LoggedBuild {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$LogName,
        [string]$Label,
        [string]$BuildMode = ''
    )
    $logPath = Join-Path $script:VerifyLogDir $LogName
    # Remove a previous log first so a failure can never leave last run's PASS
    # or warning-free output behind.
    if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force }
    & $FilePath @Arguments 2>&1 | Tee-Object -FilePath $logPath
    $exitCode = $LASTEXITCODE
    if (-not [string]::IsNullOrWhiteSpace($BuildMode)) {
        Add-Content -LiteralPath $logPath -Value ("# BuildMode: $BuildMode") -Encoding UTF8
    }
    if ($exitCode -ne 0) {
        throw "$Label failed with exit code $exitCode. See $logPath"
    }
    # TreatWarningsAsErrors makes compiler warnings fail already; this also catches
    # linker/MSBuild/NuGet warnings that do not honor that compiler switch.
    $warningLines = @(Select-String -LiteralPath $logPath -Pattern '(?i)(\bwarning\s+(CS|MSB|NETSDK|LNK|C|CA|NU)\d+|\bwarning\s+[A-Z]{1,8}\d{3,5}\b)' -AllMatches)
    if ($warningLines.Count -gt 0) {
        throw "$Label emitted $($warningLines.Count) warning line(s). First: $($warningLines[0].Line). See $logPath"
    }
    if ([string]::IsNullOrWhiteSpace($BuildMode)) {
        Write-Pass "$Label (0 warnings, 0 errors)"
    } else {
        Write-Pass "$Label (0 warnings, 0 errors; build mode: $BuildMode)"
    }
}

function Invoke-TestSuite {
    param(
        [string]$ExePath,
        [string]$LogName,
        [string]$Label,
        [int]$MinimumPassed,
        [int]$TimeoutSeconds = 600
    )
    $logPath = Join-Path $script:VerifyLogDir $LogName
    # A failed test must never leave the previous run-*.log looking current:
    # remove it, capture this run's output, write it to the log, and only then
    # judge exit code / the Result line. The log is written even on failure.
    if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force }
    # Run through System.Diagnostics.Process so a hung suite cannot block the gate
    # forever: WaitForExit(timeout) is enforced, the process is killed, and the
    # partial output is still written to the log before failing.
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $ExePath
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $startInfo.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    [void]$process.Start()
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $timedOut = -not $process.WaitForExit($TimeoutSeconds * 1000)
    if ($timedOut) {
        try { $process.Kill() } catch { }
        try { [void]$process.WaitForExit(5000) } catch { }
    }
    # Bound the output drain: a leaked child process that inherited the redirected pipe could
    # otherwise keep ReadToEndAsync pending forever even after the test process was killed.
    $null = $stdoutTask.Wait(10000)
    $null = $stderrTask.Wait(10000)
    $stdout = if ($stdoutTask.Status -eq [System.Threading.Tasks.TaskStatus]::RanToCompletion) { $stdoutTask.Result } else { '' }
    $stderr = if ($stderrTask.Status -eq [System.Threading.Tasks.TaskStatus]::RanToCompletion) { $stderrTask.Result } else { '' }
    $exitCode = if ($timedOut) { -1 } else { $process.ExitCode }
    $process.Dispose()
    $text = $stdout
    if (-not [string]::IsNullOrEmpty($stderr)) {
        $text = $text.TrimEnd("`r", "`n") + "`r`n" + $stderr
    }
    [System.IO.File]::WriteAllText($logPath, $text, (New-Object System.Text.UTF8Encoding($false)))
    if ($timedOut) {
        throw "$Label timed out after $TimeoutSeconds seconds and was killed. See $logPath"
    }
    if ($exitCode -ne 0) {
        throw "$Label reported failures (exit code $exitCode). See $logPath"
    }
    $resultMatches = [regex]::Matches($text, '(?m)^Result:\s+(\d+)\s+passed,\s+(\d+)\s+failed')
    $result = if ($resultMatches.Count -gt 0) { $resultMatches[$resultMatches.Count - 1] } else { $null }
    if ($null -eq $result -or [int]$result.Groups[2].Value -ne 0 -or [int]$result.Groups[1].Value -lt $MinimumPassed) {
        throw "$Label did not report the expected passing suite. See $logPath"
    }
    Write-Pass "$Label`: $($result.Groups[1].Value) passed, 0 failed"
}

function Get-PeMachine {
    param([string]$Path)
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    $reader = New-Object System.IO.BinaryReader($stream)
    try {
        if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5A4D) { return 0 }
        $stream.Position = 0x3C
        $offset = $reader.ReadInt32()
        if ($offset -lt 0 -or $offset + 6 -gt $stream.Length) { return 0 }
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x00004550) { return 0 }
        return [int]$reader.ReadUInt16()
    }
    finally {
        $reader.Dispose()
        $stream.Dispose()
    }
}

function Find-MSBuild {
    $candidates = @(
        'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe'
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $installPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($installPath) {
            $candidate = Join-Path $installPath.Trim() 'MSBuild\Current\Bin\MSBuild.exe'
            if (Test-Path -LiteralPath $candidate) {
                return $candidate
            }
        }
    }
    throw 'MSBuild with the MSVC x64 C++ toolchain was not found.'
}

function Clear-HelloZipGeneratedOutputs {
    # -Clean removes only known generated output directories. Source trees,
    # artifacts\package and artifacts\verify (including logs) are not touched.
    $targets = New-Object System.Collections.ArrayList
    foreach ($groupName in @('src', 'tests')) {
        $groupDir = Join-Path $root $groupName
        if (-not (Test-Path -LiteralPath $groupDir -PathType Container)) { continue }
        foreach ($child in @(Get-ChildItem -LiteralPath $groupDir -Directory -Force)) {
            foreach ($leaf in @('bin', 'obj')) {
                [void]$targets.Add($groupName + '\' + $child.Name + '\' + $leaf)
            }
        }
    }
    [void]$targets.Add('artifacts\native\x64\' + $Configuration)
    # artifacts\obj is cleaned element-by-element so the generated installer include
    # (artifacts\obj\installer\Payload.wxi) survives -Clean. Test-InstallerScripts requires
    # that include whenever a current-version payload manifest exists in artifacts\package;
    # Package-HelloZip regenerates both together. Removing the include here would make a
    # following Verify/Package fail against otherwise unchanged packaged manifests.
    [void]$targets.Add('artifacts\obj')
    foreach ($relative in $targets) {
        $full = Resolve-HelloZipOwnedPath -BaseDirectory $root -RelativePath $relative
        if (-not (Test-Path -LiteralPath $full)) { continue }
        # Resolve-HelloZipOwnedPath has verified base/existing components are not
        # junctions or symlinks, so recursive deletion cannot escape the repo.
        if ($relative -eq 'artifacts\obj') {
            foreach ($child in @(Get-ChildItem -LiteralPath $full -Force)) {
                if ($child.Name -eq 'installer') { continue }
                $childRelative = 'artifacts\obj\' + $child.Name
                $childFull = Resolve-HelloZipOwnedPath -BaseDirectory $root -RelativePath $childRelative
                if (Test-Path -LiteralPath $childFull) {
                    Remove-Item -LiteralPath $childFull -Recurse -Force
                    Write-Host "  clean: $childRelative"
                }
            }
            continue
        }
        Remove-Item -LiteralPath $full -Recurse -Force
        Write-Host "  clean: $relative"
    }
}

$officialSevenZipDll = Join-Path $root 'native\x64\7z-official.dll'
$officialLicense = Join-Path $root 'third_party\7zip-official\License.txt'
$nativeProj = Join-Path $root 'src\HelloZip.Engine\HelloZip.Engine.vcxproj'
$codecsProj = Join-Path $root 'src\HelloZip.Codecs\HelloZip.Codecs.vcxproj'
$shellExtProj = Join-Path $root 'src\HelloZip.ShellExtension\HelloZip.ShellExtension.vcxproj'
$appProj = Join-Path $root 'src\HelloZip\HelloZip.csproj'
$cliProj = Join-Path $root 'src\HelloZip.Cli\HelloZip.Cli.csproj'
$workerProj = Join-Path $root 'src\HelloZip.Worker\HelloZip.Worker.csproj'
$testsProj = Join-Path $root 'tests\HelloZip.Engine.Tests\HelloZip.Engine.Tests.csproj'
$coreTestsProj = Join-Path $root 'tests\HelloZip.Core.Tests\HelloZip.Core.Tests.csproj'
$appTestsProj = Join-Path $root 'tests\HelloZip.Tests\HelloZip.Tests.csproj'
$cliTestsProj = Join-Path $root 'tests\HelloZip.Cli.Tests\HelloZip.Cli.Tests.csproj'
$shellExtTestsProj = Join-Path $root 'tests\HelloZip.ShellExtension.Tests\HelloZip.ShellExtension.Tests.csproj'

Write-Step 'Checking pinned official 7z.dll backend and license notices'
if (-not (Test-Path -LiteralPath $officialSevenZipDll)) {
    throw "Missing pinned official runtime: $officialSevenZipDll"
}
$actualOfficialHash = (Get-FileHash -LiteralPath $officialSevenZipDll -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualOfficialHash -ne $expectedOfficialSevenZipSha256) {
    throw "7z-official.dll SHA-256 mismatch. Expected $expectedOfficialSevenZipSha256, got $actualOfficialHash"
}
if (-not (Test-Path -LiteralPath $officialLicense)) {
    throw "Missing official upstream license notice: $officialLicense"
}
$officialLicenseText = Get-Content -LiteralPath $officialLicense -Raw -Encoding UTF8
if ($officialLicenseText -notmatch 'GNU LGPL' -or $officialLicenseText -notmatch 'unRAR') {
    throw 'Official 7-Zip license file does not contain the expected LGPL/unRAR notices.'
}
if ((Get-PeMachine $officialSevenZipDll) -ne 0x8664) {
    throw 'Official 7z.dll backend must be an x64 PE image.'
}
$officialVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($officialSevenZipDll).FileVersion
if ([string]::IsNullOrWhiteSpace($officialVersion) -or $officialVersion -notmatch '26\.06') {
    throw "Official 7z.dll must report version 26.06 (found '$officialVersion')."
}
Write-Pass "7z-official.dll SHA-256 $actualOfficialHash (official 7-Zip 26.06, x64) and upstream notices"

Write-Step 'Checking bundled official 7-Zip 26.06 SFX stubs'
foreach ($sfxPin in @(
    @{ Name = '7z.sfx'; Hash = $expectedSfxSha256; Label = '7z.sfx (GUI bare stub)' },
    @{ Name = '7zCon.sfx'; Hash = $expectedSfxConsoleSha256; Label = '7zCon.sfx (console bare stub)' }
)) {
    $sfxPath = Join-Path $root ('native\x64\' + $sfxPin.Name)
    if (-not (Test-Path -LiteralPath $sfxPath -PathType Leaf)) {
        throw "Missing pinned SFX stub: $sfxPath"
    }
    $sfxHash = (Get-FileHash -LiteralPath $sfxPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sfxHash -ne $sfxPin.Hash) {
        throw "$($sfxPin.Label) SHA-256 mismatch. Expected $($sfxPin.Hash), got $sfxHash"
    }
    $sfxMachine = Get-PeMachine $sfxPath
    if ($sfxMachine -ne 0x014C -and $sfxMachine -ne 0x8664) {
        throw "$($sfxPin.Label) is not a valid x86/x64 PE image (machine=0x$('{0:X4}' -f $sfxMachine))."
    }
}
Write-Pass "7z.sfx / 7zCon.sfx pinned to official 7-Zip 26.06 (SHA-256 verified)"

Write-Step 'Validating installer/packaging scripts (PowerShell 5.1 parse and static safety checks)'
$scriptTestOutput = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Test-InstallerScripts.ps1') 2>&1
$scriptTestOutput | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) {
    throw "Installer script validation failed with exit code $LASTEXITCODE"
}

if ($Clean) {
    Write-Step 'Cleaning generated build output directories (-Clean)'
    Clear-HelloZipGeneratedOutputs
}

Write-Step "Building native engine (x64, $Configuration, $script:BuildModeShort)"
$msbuild = Find-MSBuild
$msbuildTarget = if ($script:FullRebuild) { 'Rebuild' } else { 'Build' }
if (-not [string]::IsNullOrWhiteSpace($script:PlatformToolsetOverride)) {
    Write-Host "  MSVC PlatformToolset override: $script:PlatformToolsetOverride (HZ_PLATFORM_TOOLSET)"
}
$nativeCommand = 'set "HTTP_PROXY=" & set "HTTPS_PROXY=" & set "ALL_PROXY=" & set "NO_PROXY=" & ' +
    'set "http_proxy=" & set "https_proxy=" & set "all_proxy=" & set "no_proxy=" & ' +
    'set "VSLANG=1033" & ' +
    '"' + $msbuild + '" "' + $nativeProj + '" /m /t:' + $msbuildTarget + ' /p:Configuration=' + $Configuration +
    ' /p:Platform=x64' + $script:PlatformToolsetArg + ' /nologo /v:minimal'
# Clearing proxy aliases only for this child cmd.exe avoids a case-insensitive
# duplicate-key failure inside MSBuild's CL task when both HTTP_PROXY/http_proxy exist.
Invoke-LoggedBuild -FilePath 'cmd.exe' -Arguments @('/d', '/s', '/c', $nativeCommand) -LogName 'build-engine.log' -Label "HelloZip.Engine.dll ($Configuration x64 build)" -BuildMode $script:BuildModeText
$nativeDll = Join-Path $root "artifacts\native\x64\$Configuration\HelloZip.Engine.dll"
if (-not (Test-Path -LiteralPath $nativeDll)) {
    throw "Native output was not produced: $nativeDll"
}
Write-Pass "HelloZip.Engine.dll ($Configuration x64)"
if ((Get-PeMachine $nativeDll) -ne 0x8664) {
    throw "HelloZip.Engine.dll is not an x64 PE image."
}

Write-Step "Building HelloZip.Codecs plugin (x64, $Configuration, $script:BuildModeShort)"
$codecsCommand = 'set "HTTP_PROXY=" & set "HTTPS_PROXY=" & set "ALL_PROXY=" & set "NO_PROXY=" & ' +
    'set "http_proxy=" & set "https_proxy=" & set "all_proxy=" & set "no_proxy=" & ' +
    'set "VSLANG=1033" & ' +
    '"' + $msbuild + '" "' + $codecsProj + '" /m /t:' + $msbuildTarget + ' /p:Configuration=' + $Configuration +
    ' /p:Platform=x64' + $script:PlatformToolsetArg + ' /nologo /v:minimal'
Invoke-LoggedBuild -FilePath 'cmd.exe' -Arguments @('/d', '/s', '/c', $codecsCommand) -LogName 'build-codecs.log' -Label "HelloZip.Codecs.dll ($Configuration x64 build)" -BuildMode $script:BuildModeText
$codecsDll = Join-Path $root "artifacts\native\x64\$Configuration\HelloZip.Codecs.dll"
if (-not (Test-Path -LiteralPath $codecsDll)) {
    throw "Codecs plugin output was not produced: $codecsDll"
}
Write-Pass "HelloZip.Codecs.dll ($Configuration x64)"
if ((Get-PeMachine $codecsDll) -ne 0x8664) {
    throw "HelloZip.Codecs.dll is not an x64 PE image."
}

Write-Step "Building optional unregistered shell extension (x64, $Configuration, $script:BuildModeShort)"
$shellExtCommand = 'set "HTTP_PROXY=" & set "HTTPS_PROXY=" & set "ALL_PROXY=" & set "NO_PROXY=" & ' +
    'set "http_proxy=" & set "https_proxy=" & set "all_proxy=" & set "no_proxy=" & ' +
    'set "VSLANG=1033" & ' +
    '"' + $msbuild + '" "' + $shellExtProj + '" /m /t:' + $msbuildTarget + ' /p:Configuration=' + $Configuration +
    ' /p:Platform=x64' + $script:PlatformToolsetArg + ' /nologo /v:minimal'
Invoke-LoggedBuild -FilePath 'cmd.exe' -Arguments @('/d', '/s', '/c', $shellExtCommand) -LogName 'build-shellext.log' -Label "HelloZip.ShellExtension.dll ($Configuration x64 build)" -BuildMode $script:BuildModeText
$shellExtDll = Join-Path $root "artifacts\native\x64\$Configuration\HelloZip.ShellExtension.dll"
if (-not (Test-Path -LiteralPath $shellExtDll)) {
    throw "Shell extension output was not produced: $shellExtDll"
}
Write-Pass "HelloZip.ShellExtension.dll ($Configuration x64, built unregistered)"
if ((Get-PeMachine $shellExtDll) -ne 0x8664) {
    throw "HelloZip.ShellExtension.dll is not an x64 PE image."
}

Write-Step "Building HelloZip.Core / HelloZip ($Configuration, $script:BuildModeShort)"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$appBuildArgs = @('build', $appProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $appBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $appBuildArgs -LogName 'build-app.log' -Label "HelloZip.Core / HelloZip ($Configuration x64 build)" -BuildMode $script:BuildModeText
$appDir = Join-Path $root "src\HelloZip\bin\$Configuration\net10.0-windows"
$appExe = Join-Path $appDir 'HelloZip.exe'
foreach ($required in @(
    'HelloZip.exe', 'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\HelloZip.Codecs.dll',
    'engine\7z-official.dll', 'engine\7z.sfx', 'engine\7zCon.sfx',
    'licenses\7z-LICENSE.txt', 'licenses\7z-LICENSE-official.txt',
    'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json',
    'THIRD_PARTY_NOTICES.md', 'third_party\MoreModern7Zip\LICENSE.md',
    'PROVENANCE.md', 'third_party\NanaZip\LICENSE.md', 'third_party\BLAKE3\LICENSE.txt',
    'third_party\xxHash\LICENSE.txt'
)) {
    if (-not (Test-Path -LiteralPath (Join-Path $appDir $required))) {
        throw "App output is missing $required"
    }
}
$unexpectedAppFiles = @()
foreach ($appFile in @(Get-ChildItem -LiteralPath $appDir -Recurse -File -Force)) {
    if ($appFile.Extension -eq '.pdb' -or $appFile.Extension -eq '.xml') { continue }
    $appRelative = $appFile.FullName.Substring($appDir.Length + 1)
    if (-not (Test-HelloZipRuntimePayloadPath -RelativePath $appRelative)) {
        $unexpectedAppFiles += $appRelative
    }
}
if ($unexpectedAppFiles.Count -gt 0) {
    throw "App output contains files outside the runtime payload whitelist: $($unexpectedAppFiles -join ', ')"
}
Write-Pass 'App output matches the runtime payload whitelist; PROVENANCE and third-party licenses present'
Write-Pass "WPF app staged with engine/ and licenses/"
if ((Get-PeMachine $appExe) -ne 0x8664) {
    throw "HelloZip.exe apphost is not an x64 PE image."
}
# Check the PE Machine field directly. AssemblyName.ProcessorArchitecture reports
# None for x64 assemblies on pwsh 7 / .NET 11, while the PE header is the same on
# Windows PowerShell 5.1 and PowerShell 7. Managed .NET DLLs are PE images too.
$coreMachine = Get-PeMachine (Join-Path $appDir 'HelloZip.Core.dll')
$appMachine = Get-PeMachine (Join-Path $appDir 'HelloZip.dll')
if ($coreMachine -ne 0x8664 -or $appMachine -ne 0x8664) {
    $coreMachineHex = '0x{0:X4}' -f $coreMachine
    $appMachineHex = '0x{0:X4}' -f $appMachine
    throw "Managed HelloZip assemblies must be compiled for x64 (Core PE machine=$coreMachineHex, App PE machine=$appMachineHex; expected 0x8664)."
}
if ((Get-PeMachine (Join-Path $root 'native\x64\7z-official.dll')) -ne 0x8664) {
    throw "Pinned official 7z.dll backend is not an x64 PE image."
}

Write-Step "Building standalone HelloZip.Cli / hz.exe ($Configuration, $script:BuildModeShort)"
$cliBuildArgs = @('build', $cliProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $cliBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $cliBuildArgs -LogName 'build-cli.log' -Label "HelloZip.Cli / hz.exe ($Configuration x64 build)" -BuildMode $script:BuildModeText
$cliDir = Join-Path $root "src\HelloZip.Cli\bin\$Configuration\net10.0-windows"
$cliExe = Join-Path $cliDir 'hz.exe'
foreach ($required in @(
    'hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json', 'HelloZip.Core.dll',
    'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json',
    'engine\HelloZip.Engine.dll', 'engine\HelloZip.Codecs.dll', 'engine\7z-official.dll', 'engine\7z.sfx', 'engine\7zCon.sfx',
    'licenses\7z-LICENSE.txt', 'licenses\7z-LICENSE-official.txt',
    'THIRD_PARTY_NOTICES.md', 'PROVENANCE.md', 'third_party\7zip-official\License.txt'
)) {
    if (-not (Test-Path -LiteralPath (Join-Path $cliDir $required))) {
        throw "CLI output is missing $required"
    }
}
$unexpectedCliFiles = @()
foreach ($cliFile in @(Get-ChildItem -LiteralPath $cliDir -Recurse -File -Force)) {
    if ($cliFile.Extension -eq '.pdb' -or $cliFile.Extension -eq '.xml') { continue }
    $cliRelative = $cliFile.FullName.Substring($cliDir.Length + 1)
    if (-not (Test-HelloZipRuntimePayloadPath -RelativePath $cliRelative)) {
        $unexpectedCliFiles += $cliRelative
    }
}
if ($unexpectedCliFiles.Count -gt 0) {
    throw "CLI output contains files outside the runtime payload whitelist: $($unexpectedCliFiles -join ', ')"
}
$cliDepsText = Get-Content -LiteralPath (Join-Path $cliDir 'hz.deps.json') -Raw -Encoding UTF8
if ($cliDepsText -match '(?i)PresentationFramework|PresentationCore|WindowsBase|HelloZip\.dll') {
    throw 'hz.deps.json references WPF or the GUI assembly; the CLI must depend only on HelloZip.Core.'
}
if ((Get-PeMachine $cliExe) -ne 0x8664) {
    throw "hz.exe apphost is not an x64 PE image."
}
$cliCoreMachine = Get-PeMachine (Join-Path $cliDir 'HelloZip.Core.dll')
$cliHzMachine = Get-PeMachine (Join-Path $cliDir 'hz.dll')
if ($cliCoreMachine -ne 0x8664 -or $cliHzMachine -ne 0x8664) {
    $cliCoreMachineHex = '0x{0:X4}' -f $cliCoreMachine
    $cliHzMachineHex = '0x{0:X4}' -f $cliHzMachine
    throw "Managed CLI assemblies must be compiled for x64 (Core PE machine=$cliCoreMachineHex, CLI PE machine=$cliHzMachineHex; expected 0x8664)."
}
[xml]$buildProps = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8
$expectedVersion = [string]$buildProps.Project.PropertyGroup.Version
$cliVersionOutput = & $cliExe --version 2>&1
if ($LASTEXITCODE -ne 0 -or (@($cliVersionOutput | ForEach-Object { $_.ToString() }) -join ' ') -notmatch ('hz ' + [regex]::Escape($expectedVersion))) {
    throw "hz.exe --version failed or did not report version $expectedVersion."
}
Write-Pass "CLI staged without WPF/GUI references, hz --version = $expectedVersion, runtime payload whitelist OK"

Write-Step "Building isolated HelloZip.Worker.exe ($Configuration, $script:BuildModeShort)"
$workerBuildArgs = @('build', $workerProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $workerBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $workerBuildArgs -LogName 'build-worker.log' -Label "HelloZip.Worker.exe ($Configuration x64 build)" -BuildMode $script:BuildModeText
$workerDir = Join-Path $root "src\HelloZip.Worker\bin\$Configuration\net10.0-windows"
$workerExe = Join-Path $workerDir 'HelloZip.Worker.exe'
foreach ($required in @(
    'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json',
    'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\HelloZip.Codecs.dll', 'engine\7z-official.dll',
    'engine\7z.sfx', 'engine\7zCon.sfx'
)) {
    if (-not (Test-Path -LiteralPath (Join-Path $workerDir $required))) {
        throw "Worker output is missing $required"
    }
}
$unexpectedWorkerFiles = @()
foreach ($workerFile in @(Get-ChildItem -LiteralPath $workerDir -Recurse -File -Force)) {
    if ($workerFile.Extension -eq '.pdb' -or $workerFile.Extension -eq '.xml') { continue }
    $workerRelative = $workerFile.FullName.Substring($workerDir.Length + 1)
    if (-not (Test-HelloZipRuntimePayloadPath -RelativePath $workerRelative)) {
        $unexpectedWorkerFiles += $workerRelative
    }
}
if ($unexpectedWorkerFiles.Count -gt 0) {
    throw "Worker output contains files outside the runtime payload whitelist: $($unexpectedWorkerFiles -join ', ')"
}
$workerDepsText = Get-Content -LiteralPath (Join-Path $workerDir 'HelloZip.Worker.deps.json') -Raw -Encoding UTF8
if ($workerDepsText -match '(?i)PresentationFramework|PresentationCore|WindowsBase|HelloZip\.dll') {
    throw 'HelloZip.Worker.deps.json references WPF or the GUI assembly; the worker must depend only on HelloZip.Core.'
}
$workerExeMachine = Get-PeMachine $workerExe
$workerAssemblyMachine = Get-PeMachine (Join-Path $workerDir 'HelloZip.Worker.dll')
if ($workerExeMachine -ne 0x8664 -or $workerAssemblyMachine -ne 0x8664) {
    $workerExeMachineHex = '0x{0:X4}' -f $workerExeMachine
    $workerAssemblyMachineHex = '0x{0:X4}' -f $workerAssemblyMachine
    throw "HelloZip.Worker.exe and HelloZip.Worker.dll must be x64 PE images (exe PE machine=$workerExeMachineHex, assembly PE machine=$workerAssemblyMachineHex; expected 0x8664)."
}
if ($workerDepsText -notmatch 'HelloZip\.Core') {
    throw 'HelloZip.Worker.deps.json does not reference HelloZip.Core as expected.'
}
Write-Pass "Worker staged without WPF/GUI references; engine assets and payload whitelist OK"

$pinnedBackends = @(
    @{ Relative = 'engine\7z-official.dll'; Hash = $expectedOfficialSevenZipSha256; Label = 'official 26.06' },
    @{ Relative = 'engine\7z.sfx'; Hash = $expectedSfxSha256; Label = 'official 26.06 7z.sfx' },
    @{ Relative = 'engine\7zCon.sfx'; Hash = $expectedSfxConsoleSha256; Label = 'official 26.06 7zCon.sfx' }
)
$engineHash = (Get-FileHash -LiteralPath $nativeDll -Algorithm SHA256).Hash.ToLowerInvariant()
$codecsHash = (Get-FileHash -LiteralPath $codecsDll -Algorithm SHA256).Hash.ToLowerInvariant()
foreach ($runtimeDir in @($appDir, $cliDir, $workerDir)) {
    foreach ($pin in $pinnedBackends) {
        $copy = Join-Path $runtimeDir $pin.Relative
        if (-not (Test-Path -LiteralPath $copy -PathType Leaf)) {
            throw "Runtime output is missing pinned backend copy: $copy"
        }
        $copyHash = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($copyHash -ne $pin.Hash) {
            throw "Runtime output copy '$copy' does not match the pinned $($pin.Label) SHA-256 ($copyHash != $($pin.Hash))."
        }
    }
    $engineCopy = Join-Path $runtimeDir 'engine\HelloZip.Engine.dll'
    $engineCopyHash = (Get-FileHash -LiteralPath $engineCopy -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($engineCopyHash -ne $engineHash) {
        throw "Runtime output copy '$engineCopy' does not match the freshly built HelloZip.Engine.dll ($engineCopyHash != $engineHash)."
    }
    $codecsCopy = Join-Path $runtimeDir 'engine\HelloZip.Codecs.dll'
    $codecsCopyHash = (Get-FileHash -LiteralPath $codecsCopy -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($codecsCopyHash -ne $codecsHash) {
        throw "Runtime output copy '$codecsCopy' does not match the freshly built HelloZip.Codecs.dll ($codecsCopyHash != $codecsHash)."
    }
}
Write-Pass 'App, CLI and Worker outputs contain the freshly built native engine, both pinned backend DLLs and pinned SFX stubs (SHA-256 verified)'

Write-Step "Building HelloZip.Engine.Tests ($Configuration, $script:BuildModeShort)"
$engineTestsBuildArgs = @('build', $testsProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $engineTestsBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $engineTestsBuildArgs -LogName 'build-engine-tests.log' -Label "HelloZip.Engine.Tests build ($Configuration)" -BuildMode $script:BuildModeText

Write-Step 'Running HelloZip.Engine.Tests (end-to-end native engine tests)'
$testsExe = Join-Path $root "tests\HelloZip.Engine.Tests\bin\$Configuration\net10.0-windows\HelloZip.Engine.Tests.exe"
    Invoke-TestSuite -ExePath $testsExe -LogName 'run-engine-tests.log' -Label 'HelloZip.Engine.Tests' -MinimumPassed 148

Write-Step "Building and running HelloZip.Core.Tests ($Configuration, $script:BuildModeShort)"
$coreTestsBuildArgs = @('build', $coreTestsProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $coreTestsBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $coreTestsBuildArgs -LogName 'build-core-tests.log' -Label "HelloZip.Core.Tests build ($Configuration)" -BuildMode $script:BuildModeText
$coreTestsExe = Join-Path $root "tests\HelloZip.Core.Tests\bin\$Configuration\net10.0-windows\HelloZip.Core.Tests.exe"
 Invoke-TestSuite -ExePath $coreTestsExe -LogName 'run-core-tests.log' -Label 'HelloZip.Core.Tests' -MinimumPassed 61

Write-Step "Building and running HelloZip.Tests (options, fonts, cursor, instance isolation; $Configuration, $script:BuildModeShort)"
$appTestsBuildArgs = @('build', $appTestsProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $appTestsBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $appTestsBuildArgs -LogName 'build-app-tests.log' -Label "HelloZip.Tests build ($Configuration)" -BuildMode $script:BuildModeText
$appTestsExe = Join-Path $root "tests\HelloZip.Tests\bin\$Configuration\net10.0-windows\HelloZip.Tests.exe"
 Invoke-TestSuite -ExePath $appTestsExe -LogName 'run-app-tests.log' -Label 'HelloZip.Tests' -MinimumPassed 78

Write-Step "Building and running HelloZip.Cli.Tests (hz.exe black-box integration; $Configuration, $script:BuildModeShort)"
$cliTestsBuildArgs = @('build', $cliTestsProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $cliTestsBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $cliTestsBuildArgs -LogName 'build-cli-tests.log' -Label "HelloZip.Cli.Tests build ($Configuration)" -BuildMode $script:BuildModeText
$cliTestsExe = Join-Path $root "tests\HelloZip.Cli.Tests\bin\$Configuration\net10.0-windows\HelloZip.Cli.Tests.exe"
Invoke-TestSuite -ExePath $cliTestsExe -LogName 'run-cli-tests.log' -Label 'HelloZip.Cli.Tests' -MinimumPassed 22

Write-Step "Running in-process COM smoke test for the built shell extension (not registered; $Configuration, $script:BuildModeShort)"
$shellExtTestsBuildArgs = @('build', $shellExtTestsProj, '-c', $Configuration, '-p:PlatformTarget=x64', '--nologo', '-v:minimal')
if ($script:FullRebuild) { $shellExtTestsBuildArgs += '--no-incremental' }
Invoke-LoggedBuild -FilePath 'dotnet' -Arguments $shellExtTestsBuildArgs -LogName 'build-shellext-tests.log' -Label "HelloZip.ShellExtension.Tests build ($Configuration)" -BuildMode $script:BuildModeText
$shellExtTestsExe = Join-Path $root "tests\HelloZip.ShellExtension.Tests\bin\$Configuration\net10.0-windows\HelloZip.ShellExtension.Tests.exe"
Invoke-TestSuite -ExePath $shellExtTestsExe -LogName 'run-shellext-tests.log' -Label 'HelloZip.ShellExtension.Tests' -MinimumPassed 8

if (-not $SkipWpfSmoke) {
    Write-Step 'Launching WPF prototype with --self-test'
    if (-not (Test-Path -LiteralPath $appExe)) {
        throw "WPF executable was not produced: $appExe"
    }
    $reportDir = Join-Path $root 'artifacts\verify'
    if (-not (Test-Path -LiteralPath $reportDir)) {
        New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
    }
    $report = Join-Path $reportDir "wpf-self-test-$Configuration.txt"
    if (Test-Path -LiteralPath $report) {
        Remove-Item -LiteralPath $report -Force
    }
    $profileDir = Join-Path $reportDir "wpf-profile-$Configuration"
    if (Test-Path -LiteralPath $profileDir) {
        $resolvedProfile = (Resolve-Path -LiteralPath $profileDir).Path
        if (-not $resolvedProfile.StartsWith($reportDir, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean unexpected WPF profile path: $resolvedProfile"
        }
        Remove-Item -LiteralPath $resolvedProfile -Recurse -Force
    }
    New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
    $screenshot = Join-Path $reportDir "wpf-main-$Configuration.png"
    if (Test-Path -LiteralPath $screenshot) { Remove-Item -LiteralPath $screenshot -Force }
    # Track only the WPF self-test's own temp residue. A pre-existing HelloZip.SelfTest
    # directory (or anything inside it) is never deleted; only entries created by this
    # self-test run are removed after a fully successful self-test.
    $selfTestTempRoot = Join-Path ([IO.Path]::GetTempPath()) 'HelloZip.SelfTest'
    $selfTestTempRootExisted = Test-Path -LiteralPath $selfTestTempRoot
    $selfTestTempBaseline = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    if ($selfTestTempRootExisted) {
        try {
            foreach ($item in [IO.Directory]::EnumerateFileSystemEntries($selfTestTempRoot, '*', [IO.SearchOption]::AllDirectories)) {
                [void]$selfTestTempBaseline.Add($item)
            }
        }
        catch { }
    }
    try {
    $process = Start-Process -FilePath $appExe -ArgumentList @('--self-test', ('"' + $report + '"'), '--data-dir', ('"' + $profileDir + '"'), '--screenshot', ('"' + $screenshot + '"')) -PassThru
    if (-not $process.WaitForExit(45000)) {
        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(5000)) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            [void]$process.WaitForExit(3000)
        }
        throw 'WPF self-test timed out waiting for a graceful exit.'
    }
    if ($process.ExitCode -ne 0) {
        throw "WPF self-test process exited with code $($process.ExitCode)"
    }
    if (-not (Test-Path -LiteralPath $report)) {
        throw "WPF self-test report was not written: $report"
    }
    $text = Get-Content -LiteralPath $report -Raw -Encoding UTF8
    if ($text -notmatch '(?m)^status=OK\r?$') {
        throw 'WPF self-test report did not contain status=OK.'
    }
    if ($text -notmatch '(?m)^window_visible=True\r?$') {
        throw 'WPF window was not visible during the self-test.'
    }
    if ($text -notmatch '(?m)^dialogs_ok=True\r?$') {
        throw 'One or more WPF dialogs failed to construct during the self-test.'
    }
    if ($text -notmatch '(?m)^workflow_ok=True\r?$') {
        throw 'The WPF progress-window creation/extraction workflow self-test failed.'
    }
    if ($text -notmatch '(?m)^abi=3\r?$') {
        throw 'WPF self-test did not report the dual-engine ABI version 3.'
    }
    if ($text -notmatch '(?m)^official_backend_path=.+7z-official\.dll\r?$') {
        throw 'WPF self-test did not report the official backend path.'
    }
    if ($text -notmatch '(?m)^backend_kind=FileRegistryBackend\r?$') {
        throw 'WPF self-test was not running against an isolated FileRegistryBackend.'
    }
    if ($text -notmatch '(?m)^screenshot_ok=True\r?$') {
        throw 'WPF self-test could not render its main-window screenshot.'
    }
    if (-not (Test-Path -LiteralPath $screenshot)) {
        throw "WPF self-test screenshot was not written: $screenshot"
    }
    $formatMatch = [regex]::Match($text, '(?m)^format_names=(.*)$')
    $methodMatch = [regex]::Match($text, '(?m)^method_names=(.*)$')
    if (-not $formatMatch.Success -or -not $methodMatch.Success) {
        throw 'WPF self-test report is missing format or method lists.'
    }
    $formatNames = $formatMatch.Groups[1].Value.Trim() -split ','
    $methodNames = $methodMatch.Groups[1].Value.Trim() -split ','
    foreach ($name in @('7z', 'zip', 'tar', 'Rar', 'zstd')) {
        if ($formatNames -notcontains $name) {
            throw "WPF report is missing required format '$name'."
        }
    }
    foreach ($name in @('ZSTD', 'LZMA2', 'Deflate', 'BROTLI', 'LZ4')) {
        if ($methodNames -notcontains $name) {
            throw "WPF report is missing required codec '$name'."
        }
    }
    if (Test-Path -LiteralPath $selfTestTempRoot) {
        $createdSelfTestEntries = New-Object 'System.Collections.Generic.List[string]'
        foreach ($item in [IO.Directory]::EnumerateFileSystemEntries($selfTestTempRoot, '*', [IO.SearchOption]::AllDirectories)) {
            if (-not $selfTestTempBaseline.Contains($item)) { $createdSelfTestEntries.Add($item) }
        }
        foreach ($item in ($createdSelfTestEntries | Sort-Object { $_.Length } -Descending)) {
            if (Test-Path -LiteralPath $item) {
                Remove-Item -LiteralPath $item -Recurse -Force -ErrorAction Stop
            }
        }
        if (-not $selfTestTempRootExisted) {
            $selfTestTempLeft = @(Get-ChildItem -LiteralPath $selfTestTempRoot -Force -ErrorAction Stop)
            if ($selfTestTempLeft.Count -eq 0) {
                Remove-Item -LiteralPath $selfTestTempRoot -Force -ErrorAction Stop
            }
            else {
                throw "WPF self-test left temp residue: $selfTestTempRoot"
            }
        }
    }
    Write-Pass "WPF window visible, graceful exit 0, $($formatNames.Count) formats / $($methodNames.Count) codecs; report: $report"
    }
    catch {
        Write-Host ("WPF self-test temp evidence (preserved): " + $selfTestTempRoot)
        throw
    }
}

Write-Step 'Auditing %TEMP% for HelloZip*/hz-* residue created by this run'
$tempResidueAfter = Get-HelloZipTempSnapshot
$newResidue = @($tempResidueAfter.Paths | Where-Object { -not $tempResidueBefore.Paths.Contains($_) } | Sort-Object)
$removedResidue = @($tempResidueBefore.Paths | Where-Object { -not $tempResidueAfter.Paths.Contains($_) } | Sort-Object)
$tempResidueSummary = "HelloZip*/hz-* under %TEMP%: top-level dirs=$($tempResidueAfter.TopLevelDirs), files=$($tempResidueAfter.Files), bytes=$($tempResidueAfter.Bytes); new entries=$($newResidue.Count), removed pre-existing entries=$($removedResidue.Count)"
if ($newResidue.Count -gt 0 -or $removedResidue.Count -gt 0) {
    foreach ($item in $newResidue) {
        Write-Host ("  NEW residue: " + (Join-Path $tempResidueAfter.TempRoot $item))
    }
    foreach ($item in $removedResidue) {
        Write-Host ("  REMOVED pre-existing: " + (Join-Path $tempResidueBefore.TempRoot $item))
    }
    throw "Temp residue audit failed: $tempResidueSummary"
}
Write-Pass $tempResidueSummary

Write-Host ''
Write-Host "HelloZip verification: ALL PASS ($Configuration, $script:BuildModeShort)" -ForegroundColor Green
