param(
    [int]$Minutes = 5,
    [int]$Seed = 20261228,
    [switch]$NoBuild,
    [switch]$FailFast,
    [switch]$KeepArtifacts
)

# Lightweight, headless night fuzz orchestrator (FZ-01/02/04/05/06).
# Runs the three opt-in --fuzz runners sequentially on a single thread (low CPU / low
# interference), with a wall-clock budget, isolated TEMP, seed replay output and zero-residue
# verification. No third-party dependencies and no GUI windows are started.

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$configuration = 'Release'
$totalSeconds = [Math]::Max(1, $Minutes * 60)
$engineSeconds = [Math]::Max(1, [int]($totalSeconds * 0.40))
$cliSeconds = [Math]::Max(1, [int]($totalSeconds * 0.35))
$coreSeconds = [Math]::Max(1, $totalSeconds - $engineSeconds - $cliSeconds)

$engineProject = Join-Path $repoRoot 'tests\HelloZip.Engine.Tests\HelloZip.Engine.Tests.csproj'
$cliProject = Join-Path $repoRoot 'tests\HelloZip.Cli.Tests\HelloZip.Cli.Tests.csproj'
$coreProject = Join-Path $repoRoot 'tests\HelloZip.Core.Tests\HelloZip.Core.Tests.csproj'
$engineExe = Join-Path $repoRoot "tests\HelloZip.Engine.Tests\bin\$configuration\net10.0-windows\HelloZip.Engine.Tests.exe"
$cliExe = Join-Path $repoRoot "tests\HelloZip.Cli.Tests\bin\$configuration\net10.0-windows\HelloZip.Cli.Tests.exe"
$coreExe = Join-Path $repoRoot "tests\HelloZip.Core.Tests\bin\$configuration\net10.0-windows\HelloZip.Core.Tests.exe"

if (-not $NoBuild) {
    foreach ($project in @($engineProject, $cliProject, $coreProject)) {
        Write-Host "NightFuzz: building $project"
        $output = & dotnet build $project -c $configuration -p:PlatformTarget=x64 --nologo -v:minimal 2>&1
        $code = $LASTEXITCODE
        $warnings = @($output | Select-String -Pattern ': warning ').Count
        if ($code -ne 0 -or $warnings -gt 0) {
            $output | Select-Object -Last 30 | ForEach-Object { Write-Host $_ }
            throw "Build failed or produced warnings for $project (exit=$code warnings=$warnings)"
        }
    }
}

foreach ($exe in @($engineExe, $cliExe, $coreExe)) {
    if (-not (Test-Path -LiteralPath $exe)) {
        throw "Fuzz runner not found (use -NoBuild only after a Release build): $exe"
    }
}

$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd('\')
$runName = '{0}-{1}' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), $Seed
$runDir = Join-Path (Join-Path $tempRoot 'HelloZip.NightFuzz') $runName
$childTemp = Join-Path $runDir 'tmp'
New-Item -ItemType Directory -Path $childTemp -Force | Out-Null

$baselineWorkers = @(Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$results = [System.Collections.Generic.List[object]]::new()
$anomalies = 0
$failures = [System.Collections.Generic.List[string]]::new()

try {
    $env:TEMP = $childTemp
    $env:TMP = $childTemp
    $stages = @(
        @{ Name = 'engine'; Exe = $engineExe; Seconds = $engineSeconds; Dir = (Join-Path $runDir 'engine') },
        @{ Name = 'cli'; Exe = $cliExe; Seconds = $cliSeconds; Dir = (Join-Path $runDir 'cli') },
        @{ Name = 'core'; Exe = $coreExe; Seconds = $coreSeconds; Dir = (Join-Path $runDir 'core') }
    )
    foreach ($stage in $stages) {
        New-Item -ItemType Directory -Path $stage.Dir -Force | Out-Null
        $stageArgs = @('--fuzz', '--seconds', [string]$stage.Seconds, '--seed', [string]$Seed, '--work-dir', $stage.Dir)
        $replay = '"{0}" {1}' -f $stage.Exe, ($stageArgs -join ' ')
        Write-Host "NightFuzz: stage=$($stage.Name) seconds=$($stage.Seconds) seed=$Seed"
        Write-Host "  cmd: $replay"
        $output = & $stage.Exe @stageArgs 2>&1
        $code = $LASTEXITCODE
        $text = @($output | ForEach-Object { $_.ToString() })
        $text | ForEach-Object { Write-Host "  $_" }
        $resultLines = @($text | Where-Object { $_ -match '^FUZZ_RESULT ' })
        $stageAnomalies = 0
        foreach ($line in $resultLines) {
            if ($line -match 'anomalies=(\d+)') { $stageAnomalies += [int]$Matches[1] }
        }
        if (@($text | Where-Object { $_ -match '^FUZZ_ANOMALY ' }).Count -gt 0) { $stageAnomalies = [Math]::Max($stageAnomalies, 1) }
        $anomalies += $stageAnomalies
        $results.Add([pscustomobject]@{
            Stage = $stage.Name
            ExitCode = $code
            Seconds = $stage.Seconds
            Cases = if ($resultLines.Count -gt 0 -and $resultLines[0] -match 'cases=(\d+)') { [long]$Matches[1] } else { 0 }
            Anomalies = $stageAnomalies
            Replay = $replay
        })
        if ($code -ne 0 -or $stageAnomalies -gt 0) {
            $failures.Add("stage $($stage.Name) failed (exit=$code anomalies=$stageAnomalies)")
            if ($FailFast) { break }
        }
    }
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}

# Wait briefly for any new Worker process to exit, then count leftovers.
$deadline = [DateTime]::UtcNow.AddSeconds(3)
do {
    $newWorkers = @(Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue | Where-Object { $baselineWorkers -notcontains $_.Id })
    if ($newWorkers.Count -eq 0) { break }
    Start-Sleep -Milliseconds 50
} while ([DateTime]::UtcNow -lt $deadline)
$newWorkers = @(Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue | Where-Object { $baselineWorkers -notcontains $_.Id })
if ($newWorkers.Count -gt 0) {
    $failures.Add("residual worker processes: $($newWorkers.Id -join ',')")
    foreach ($worker in $newWorkers) {
        try { Stop-Process -Id $worker.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
}

# Staging residue check inside the isolated run directory (before cleanup).
$stagingPatterns = @('.hz-tmp-*', '.hz-lock-*', '.hz-vol-*', 'hz-ext-*.tmp')
$stagingResidue = @()
if (Test-Path -LiteralPath $runDir) {
    foreach ($pattern in $stagingPatterns) {
        $stagingResidue += @(Get-ChildItem -LiteralPath $runDir -Recurse -File -Force -Filter $pattern -ErrorAction SilentlyContinue)
    }
}
if ($stagingResidue.Count -gt 0) {
    $failures.Add("staging residue files: $($stagingResidue.Count)")
}

$totalCases = ($results | Measure-Object -Property Cases -Sum).Sum
if ($null -eq $totalCases) { $totalCases = 0 }
Write-Host ''
Write-Host "NightFuzz summary: seed=$Seed minutes=$Minutes stages=$($results.Count) cases=$totalCases anomalies=$anomalies"
foreach ($result in $results) {
    Write-Host ("  stage={0} exit={1} cases={2} anomalies={3} seconds={4}" -f $result.Stage, $result.ExitCode, $result.Cases, $result.Anomalies, $result.Seconds)
}
Write-Host "NightFuzz replay: pwsh -NoProfile -File tools\Invoke-NightFuzz.ps1 -Minutes $Minutes -Seed $Seed"
foreach ($result in $results) { Write-Host "  $($result.Replay)" }
Write-Host ("RESIDUE workers={0} staging={1}" -f $newWorkers.Count, $stagingResidue.Count)

# Cleanup the isolated run directory unless the caller asked to keep artifacts.
$cleanupOk = $true
$nightRoot = [System.IO.Path]::GetFullPath((Join-Path $tempRoot 'HelloZip.NightFuzz'))
if ($KeepArtifacts) {
    Write-Host "kept fuzz artifacts: $runDir"
}
elseif (Test-Path -LiteralPath $runDir) {
    $resolvedRun = [System.IO.Path]::GetFullPath($runDir)
    if ($resolvedRun.StartsWith($nightRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        try {
            Get-ChildItem -LiteralPath $resolvedRun -Recurse -Force -ErrorAction SilentlyContinue |
                ForEach-Object { try { $_.Attributes = 'Normal' } catch { } }
            Remove-Item -LiteralPath $resolvedRun -Recurse -Force
        }
        catch {
            $cleanupOk = $false
            $failures.Add("failed to remove isolated fuzz directory: $($_.Exception.Message)")
        }
    }
    else {
        $cleanupOk = $false
        $failures.Add("refused to remove unexpected fuzz directory: $resolvedRun")
    }
}
if (-not $KeepArtifacts) {
    # Remove the empty nightly parent folder too so a run leaves zero TEMP entries.
    if (Test-Path -LiteralPath $nightRoot) {
        try {
            if (-not (Get-ChildItem -LiteralPath $nightRoot -Force -ErrorAction SilentlyContinue)) {
                Remove-Item -LiteralPath $nightRoot -Force
            }
        }
        catch { }
    }
    if (Test-Path -LiteralPath $runDir) {
        $cleanupOk = $false
        $failures.Add("isolated fuzz directory still exists after cleanup: $runDir")
    }
    $tempResidue = if (Test-Path -LiteralPath $runDir) { 1 } else { 0 }
    Write-Host ("RESIDUE temp={0}" -f $tempResidue)
}

if ($failures.Count -gt 0) {
    foreach ($failure in $failures) { Write-Host "NightFuzz FAIL: $failure" }
    exit 1
}
if (-not $cleanupOk) { exit 1 }
exit 0
