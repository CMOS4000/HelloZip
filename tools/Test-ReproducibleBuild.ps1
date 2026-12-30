[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

# Q6: verifies deterministic builds by compiling all shipped binaries twice from a clean
# generated-output state and comparing their SHA-256 hashes. Not part of the default Verify
# gate; run manually or before a release (see docs/RELEASING.md and README.md).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commonModule = Join-Path $PSScriptRoot 'HelloZip.Installer.Common.ps1'
if (-not (Test-Path -LiteralPath $commonModule -PathType Leaf)) {
    throw "Shared installer module was not found next to this script: $commonModule"
}
. $commonModule

$logDirectory = Join-Path $root 'artifacts\verify'
if (-not (Test-Path -LiteralPath $logDirectory)) {
    New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
}
$logPath = Join-Path $logDirectory 'reproducible-build.log'
$transcript = New-Object System.Collections.ArrayList
function Write-Log {
    param([string]$Message)
    Write-Host $Message
    [void]$transcript.Add($Message)
}

function Find-MSBuild {
    $candidates = @(
        'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe'
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $installPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($installPath) {
            $candidate = Join-Path $installPath.Trim() 'MSBuild\Current\Bin\MSBuild.exe'
            if (Test-Path -LiteralPath $candidate) { return $candidate }
        }
    }
    throw 'MSBuild with the MSVC x64 C++ toolchain was not found.'
}

function Clear-GeneratedOutputs {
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
    # Never delete artifacts\obj wholesale: artifacts\obj\installer\Payload.wxi is a tracked/protected input.
    foreach ($objLeaf in @('native', 'codecs', 'shellext')) {
        [void]$targets.Add('artifacts\obj\' + $objLeaf)
    }
    foreach ($relative in $targets) {
        $full = Resolve-HelloZipOwnedPath -BaseDirectory $root -RelativePath $relative
        if (Test-Path -LiteralPath $full) {
            Remove-Item -LiteralPath $full -Recurse -Force
        }
    }
}

function Invoke-BuildStep {
    param([string]$FilePath, [string[]]$Arguments, [string]$Label)
    & $FilePath @Arguments 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "$Label failed with exit code $LASTEXITCODE."
    }
}

function Invoke-CleanBuild {
    $msbuild = Find-MSBuild
    $toolsetArg = ''
    if (-not [string]::IsNullOrWhiteSpace($env:HZ_PLATFORM_TOOLSET)) {
        $toolsetArg = '/p:PlatformToolset=' + $env:HZ_PLATFORM_TOOLSET
    }
    Clear-GeneratedOutputs
    $engineArgs = @(
        (Join-Path $root 'src\HelloZip.Engine\HelloZip.Engine.vcxproj'),
        '/t:Build', ('/p:Configuration=' + $Configuration), '/p:Platform=x64', '/nologo', '/v:minimal'
    )
    if ($toolsetArg) { $engineArgs += $toolsetArg }
    Invoke-BuildStep -FilePath $msbuild -Arguments $engineArgs -Label 'HelloZip.Engine build'

    $codecsArgs = @(
        (Join-Path $root 'src\HelloZip.Codecs\HelloZip.Codecs.vcxproj'),
        '/t:Build', ('/p:Configuration=' + $Configuration), '/p:Platform=x64', '/nologo', '/v:minimal'
    )
    if ($toolsetArg) { $codecsArgs += $toolsetArg }
    Invoke-BuildStep -FilePath $msbuild -Arguments $codecsArgs -Label 'HelloZip.Codecs build'

    $shellArgs = @(
        (Join-Path $root 'src\HelloZip.ShellExtension\HelloZip.ShellExtension.vcxproj'),
        '/t:Build', ('/p:Configuration=' + $Configuration), '/p:Platform=x64', '/nologo', '/v:minimal'
    )
    if ($toolsetArg) { $shellArgs += $toolsetArg }
    Invoke-BuildStep -FilePath $msbuild -Arguments $shellArgs -Label 'HelloZip.ShellExtension build'

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_CLI_UI_LANGUAGE = 'en'
    foreach ($project in @(
        'src\HelloZip\HelloZip.csproj',
        'src\HelloZip.Worker\HelloZip.Worker.csproj',
        'src\HelloZip.Cli\HelloZip.Cli.csproj'
    )) {
        Invoke-BuildStep -FilePath 'dotnet' -Arguments @(
            'build', (Join-Path $root $project), '-c', $Configuration,
            '-p:PlatformTarget=x64', '--no-incremental', '--nologo', '-v:minimal'
        ) -Label "$project build"
    }
}

function Get-ArtifactHashes {
    $net = 'net10.0-windows'
    $appDir = "src\HelloZip\bin\$Configuration\$net"
    $workerDir = "src\HelloZip.Worker\bin\$Configuration\$net"
    $cliDir = "src\HelloZip.Cli\bin\$Configuration\$net"
    $artifacts = @(
        "artifacts\native\x64\$Configuration\HelloZip.Engine.dll",
        "artifacts\native\x64\$Configuration\HelloZip.Codecs.dll",
        "artifacts\native\x64\$Configuration\HelloZip.ShellExtension.dll",
        "$appDir\HelloZip.exe",
        "$appDir\HelloZip.dll",
        "$appDir\HelloZip.Core.dll",
        "$appDir\HelloZip.Worker.exe",
        "$appDir\HelloZip.Worker.dll",
        "$workerDir\HelloZip.Worker.exe",
        "$workerDir\HelloZip.Worker.dll",
        "$cliDir\hz.exe",
        "$cliDir\hz.dll",
        "$cliDir\HelloZip.Core.dll"
    )
    $hashes = [ordered]@{}
    foreach ($relative in $artifacts) {
        $full = Join-Path $root $relative
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
            throw "Expected build artifact was not produced: $relative"
        }
        $hashes[$relative] = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    return $hashes
}

$exitCode = 0
try {
    Write-Log "HelloZip reproducible build check ($Configuration)"
    Write-Log "Root: $root"
    Write-Log ''
    Write-Log 'Run 1: cleaning generated outputs and building...'
    Invoke-CleanBuild
    $first = Get-ArtifactHashes
    Write-Log ''
    Write-Log 'Run 2: cleaning generated outputs and building...'
    Invoke-CleanBuild
    $second = Get-ArtifactHashes
    Write-Log ''
    $mismatches = 0
    foreach ($key in $first.Keys) {
        $match = [string]::Equals($first[$key], $second[$key], [System.StringComparison]::OrdinalIgnoreCase)
        if (-not $match) { $mismatches++ }
        Write-Log ("{0}  {1}" -f $(if ($match) { 'MATCH' } else { 'DIFF ' }), $key)
        Write-Log ("       run1={0}" -f $first[$key])
        Write-Log ("       run2={0}" -f $second[$key])
    }
    Write-Log ''
    if ($mismatches -eq 0) {
        Write-Log "PASS  $($first.Count) key artifacts are bit-identical across two consecutive clean builds."
    } else {
        Write-Log "FAIL  $mismatches of $($first.Count) key artifacts differ between two consecutive clean builds."
        $exitCode = 1
    }
} catch {
    Write-Log ("ERROR " + $_.Exception.Message)
    $exitCode = 1
} finally {
    [System.IO.File]::WriteAllLines($logPath, @($transcript), (New-Object System.Text.UTF8Encoding($false)))
    Write-Log "Log: $logPath"
}
exit $exitCode
