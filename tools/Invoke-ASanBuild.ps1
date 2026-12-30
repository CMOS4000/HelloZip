[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [ValidateRange(1, 3600)]
    [int]$Seconds = 15,
    [int]$Seed = 20261230,
    [switch]$CheckOnly,
    [switch]$KeepStage
)

# Optional AddressSanitizer build for HelloZip.Engine.dll plus the worker
# archive-bytes fuzz run. This script never writes the normal Release Engine:
# the ASan DLL goes to artifacts\native\x64\<Configuration>-ASan and a staged
# copy of HelloZip.Worker.exe is used through HELLOZIP_TEST_WORKER.
#
# Prerequisite: the MSVC x64 ASan runtime component ("C++ AddressSanitizer",
# Microsoft.VisualStudio.Component.VC.ASAN). Without it the script fails
# before building and leaves the normal Release outputs untouched.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Find-MSBuild {
    $candidates = @(
        'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe'
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $installPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (-not [string]::IsNullOrWhiteSpace($installPath)) {
            $candidate = Join-Path $installPath.Trim() 'MSBuild\Current\Bin\MSBuild.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        }
    }
    throw 'MSBuild with the MSVC x64 toolset was not found.'
}

$msbuild = Find-MSBuild
$vsInstall = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $msbuild)))
$msvcRoot = Join-Path $vsInstall 'VC\Tools\MSVC'
$msvc = Get-ChildItem -LiteralPath $msvcRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1
if ($null -eq $msvc) { throw "No MSVC toolset found under '$msvcRoot'." }

$asanLib = Join-Path $msvc.FullName "lib\x64\clang_rt.asan_dynamic-x86_64.lib"
$asanDll = Join-Path $msvc.FullName 'bin\Hostx64\x64\clang_rt.asan_dynamic-x86_64.dll'
if (-not (Test-Path -LiteralPath $asanDll -PathType Leaf)) {
    $foundDll = Get-ChildItem -LiteralPath (Join-Path $msvc.FullName 'bin') -Recurse -Filter 'clang_rt.asan_dynamic-x86_64.dll' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $foundDll) { $asanDll = $foundDll.FullName }
}
if (-not (Test-Path -LiteralPath $asanLib -PathType Leaf) -or
    -not (Test-Path -LiteralPath $asanDll -PathType Leaf)) {
    Write-Host "MSVC x64 AddressSanitizer runtime was not found under '$($msvc.FullName)'."
    Write-Host "Expected: $asanLib"
    Write-Host "Expected: $asanDll"
    Write-Host "Install the Visual Studio individual component 'C++ AddressSanitizer' (Microsoft.VisualStudio.Component.VC.ASAN), then rerun this script."
    Write-Host 'The normal Release Engine was not modified.'
    exit 2
}
Write-Host "ASan runtime: $asanDll"
if ($CheckOnly) {
    Write-Host 'ASan preflight passed.'
    exit 0
}

$engineProj = Join-Path $root 'src\HelloZip.Engine\HelloZip.Engine.vcxproj'
$engineOut = Join-Path $root "artifacts\native\x64\$Configuration-ASan\HelloZip.Engine.dll"
$workerProj = Join-Path $root 'src\HelloZip.Worker\HelloZip.Worker.csproj'
$engineTestsProj = Join-Path $root 'tests\HelloZip.Engine.Tests\HelloZip.Engine.Tests.csproj'
$workerBin = Join-Path $root "src\HelloZip.Worker\bin\$Configuration\net10.0-windows"
$testBin = Join-Path $root "tests\HelloZip.Engine.Tests\bin\$Configuration\net10.0-windows"
$testExe = Join-Path $testBin 'HelloZip.Engine.Tests.exe'
$normalCodecs = Join-Path $root "artifacts\native\x64\$Configuration\HelloZip.Codecs.dll"

if (-not (Test-Path -LiteralPath $normalCodecs -PathType Leaf)) {
    throw "Missing normal HelloZip.Codecs.dll at '$normalCodecs'. Run tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke first."
}

Write-Host "Building HelloZip.Engine.dll ($Configuration x64, AddressSanitizer)..."
$proxyClear = 'set "HTTP_PROXY=" & set "HTTPS_PROXY=" & set "ALL_PROXY=" & set "NO_PROXY=" & set "http_proxy=" & set "https_proxy=" & set "all_proxy=" & set "no_proxy=" & set "VSLANG=1033" & '
$buildCommand = $proxyClear + '"' + $msbuild + '" "' + $engineProj + '" /m /t:Rebuild /p:Configuration=' + $Configuration + ' /p:Platform=x64 /p:HelloZipEnableASan=true /nologo /v:minimal'
& cmd.exe /d /s /c $buildCommand
if ($LASTEXITCODE -ne 0) { throw "ASan Engine build failed with exit code $LASTEXITCODE." }
if (-not (Test-Path -LiteralPath $engineOut -PathType Leaf)) { throw "ASan Engine output was not produced: $engineOut" }

Write-Host 'Building normal Worker and Engine.Tests hosts...'
& dotnet build $workerProj -c $Configuration -p:PlatformTarget=x64 --nologo -v:minimal
if ($LASTEXITCODE -ne 0) { throw "Worker build failed with exit code $LASTEXITCODE." }
& dotnet build $engineTestsProj -c $Configuration -p:PlatformTarget=x64 --nologo -v:minimal
if ($LASTEXITCODE -ne 0) { throw "Engine.Tests build failed with exit code $LASTEXITCODE." }
if (-not (Test-Path -LiteralPath $testExe -PathType Leaf)) { throw "Missing test executable: $testExe" }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$asanRoot = Join-Path $root 'artifacts\verify\asan'
$stageRoot = Join-Path $asanRoot $stamp
$workerStage = Join-Path $stageRoot 'worker'
New-Item -ItemType Directory -Force -Path $workerStage | Out-Null
Copy-Item -Path (Join-Path $workerBin '*') -Destination $workerStage -Recurse -Force
$stagedEngineDir = Join-Path $workerStage 'engine'
New-Item -ItemType Directory -Force -Path $stagedEngineDir | Out-Null
Copy-Item -LiteralPath $engineOut -Destination (Join-Path $stagedEngineDir 'HelloZip.Engine.dll') -Force
Copy-Item -LiteralPath $asanDll -Destination (Join-Path $workerStage 'clang_rt.asan_dynamic-x86_64.dll') -Force
Copy-Item -LiteralPath $asanDll -Destination (Join-Path $stagedEngineDir 'clang_rt.asan_dynamic-x86_64.dll') -Force

$oldWorker = $env:HELLOZIP_TEST_WORKER
$oldAsanOptions = $env:ASAN_OPTIONS
$exitCode = 1
try {
    $env:HELLOZIP_TEST_WORKER = Join-Path $workerStage 'HelloZip.Worker.exe'
    $env:ASAN_OPTIONS = 'halt_on_error=1:detect_leaks=0'
    $workDir = Join-Path $stageRoot 'fuzz'
    Write-Host "Running worker archive-bytes fuzz for $Seconds second(s) with ASan Engine..."
    & $testExe '--mode' 'worker' '--fuzz' 'archive-bytes' '--seconds' ([string]$Seconds) '--seed' ([string]$Seed) '--work-dir' $workDir
    $exitCode = $LASTEXITCODE
}
finally {
    if ($null -eq $oldWorker) { Remove-Item Env:HELLOZIP_TEST_WORKER -ErrorAction SilentlyContinue }
    else { $env:HELLOZIP_TEST_WORKER = $oldWorker }
    if ($null -eq $oldAsanOptions) { Remove-Item Env:ASAN_OPTIONS -ErrorAction SilentlyContinue }
    else { $env:ASAN_OPTIONS = $oldAsanOptions }
}

Write-Host "ASan fuzz exit code: $exitCode"
Write-Host "ASan stage: $stageRoot"
if ($exitCode -eq 0 -and -not $KeepStage) {
    $resolvedAsanRoot = [IO.Path]::GetFullPath($asanRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $resolvedStage = [IO.Path]::GetFullPath($stageRoot)
    if ($resolvedStage.StartsWith($resolvedAsanRoot, [StringComparison]::OrdinalIgnoreCase) -and
        $resolvedStage.Length -gt $resolvedAsanRoot.Length) {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        Write-Host 'Removed successful ASan stage (use -KeepStage to retain it).'
    }
}
elseif ($exitCode -ne 0) {
    Write-Host 'ASan run failed; the stage was kept for evidence.'
}
exit $exitCode
