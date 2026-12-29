param(
    [int]$Minutes = 5,
    [int]$Seed = 20261228,
    [switch]$NoBuild,
    [switch]$FailFast,
    [switch]$KeepArtifacts
)

# Lightweight, headless night fuzz orchestrator (FZ-01/02/03/04/05/06/07).
# Runs the opt-in --fuzz runners and the enhanced fuzz_archives.py CLI e2e stage sequentially
# on a single thread (low CPU / low interference), with a wall-clock budget, isolated TEMP,
# seed replay output and zero-residue verification. No third-party dependencies and no GUI
# windows are started. A failing run retains its isolated artifacts as evidence.
#
# The summary parser below is also dot-sourced by tools/Test-NightSummary.ps1 so the offline
# regression tests exercise the real aggregation logic instead of a copy.

# Strict FUZZ_RESULT contract: every field is required, counts are non-negative decimal digits
# (parsed as Int64 below), trailing content is rejected, and keywords/phase names are matched
# case-sensitively (ordinal) for the line prefix, field pattern, whitelist, duplicate and missing checks.
$script:FuzzResultLinePattern = '^FUZZ_RESULT phase=([A-Za-z0-9_.-]+) seed=(-?[0-9]+) cases=([0-9]+) anomalies=([0-9]+) elapsedMs=([0-9]+)$'

function Measure-FuzzStageOutput {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)]
        [AllowEmptyCollection()]
        [string[]]$Lines,
        [Parameter(Mandatory)]
        [string]$Stage,
        [Parameter(Mandatory)]
        [int]$ExitCode,
        [string[]]$ExpectedPhases = @()
    )

    $failures = [System.Collections.Generic.List[string]]::new()
    $seenPhases = [System.Collections.Generic.List[string]]::new()
    $totalCases = [long]0
    $totalAnomalies = [long]0
    $resultLineCount = 0
    $anomalyLineCount = 0

    foreach ($rawLine in $Lines) {
        $line = if ($null -eq $rawLine) { '' } else { $rawLine.ToString().TrimEnd() }
        if ($line -cmatch '^FUZZ_ANOMALY(\s|$)') {
            $anomalyLineCount++
            continue
        }
        if ($line -cnotmatch '^FUZZ_RESULT(\s|$)') {
            continue
        }
        $resultLineCount++
        if ($line -cnotmatch $script:FuzzResultLinePattern) {
            $failures.Add("stage $Stage has a malformed FUZZ_RESULT line")
            continue
        }
        $phase = $Matches[1]
        $casesText = $Matches[3]
        $anomaliesText = $Matches[4]
        if ($ExpectedPhases.Count -gt 0 -and $ExpectedPhases -cnotcontains $phase) {
            $failures.Add("stage $Stage reported unexpected phase=$phase")
            continue
        }
        if ($seenPhases.Contains($phase)) {
            $failures.Add("stage $Stage reported duplicate phase=$phase")
            continue
        }
        $seenPhases.Add($phase)

        $cases = [long]0
        if (-not [long]::TryParse($casesText, [System.Globalization.NumberStyles]::None, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$cases)) {
            $failures.Add("stage $Stage has an invalid cases value for phase=$phase")
            continue
        }
        $anomalies = [long]0
        if (-not [long]::TryParse($anomaliesText, [System.Globalization.NumberStyles]::None, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$anomalies)) {
            $failures.Add("stage $Stage has an invalid anomalies value for phase=$phase")
            continue
        }
        if ($cases -gt ([long]::MaxValue - $totalCases)) {
            $failures.Add("stage $Stage cases total overflowed Int64")
        }
        else {
            $totalCases += $cases
        }
        if ($anomalies -gt ([long]::MaxValue - $totalAnomalies)) {
            $failures.Add("stage $Stage anomalies total overflowed Int64")
        }
        else {
            $totalAnomalies += $anomalies
        }
    }

    foreach ($expected in $ExpectedPhases) {
        if (-not $seenPhases.Contains($expected)) {
            $failures.Add("stage $Stage is missing FUZZ_RESULT phase=$expected")
        }
    }
    if ($resultLineCount -eq 0 -and $ExpectedPhases.Count -eq 0) {
        $failures.Add("stage $Stage produced no FUZZ_RESULT lines")
    }
    # Preserve the per-line anomaly contract: any FUZZ_ANOMALY line fails the stage even when
    # the numeric anomalies field claims zero.
    if ($anomalyLineCount -gt 0 -and $totalAnomalies -eq 0) {
        $totalAnomalies = 1
    }
    if ($totalAnomalies -gt 0) {
        $failures.Add("stage $Stage reported anomalies=$totalAnomalies (FUZZ_ANOMALY lines=$anomalyLineCount)")
    }
    if ($ExitCode -ne 0) {
        $failures.Add("stage $Stage failed (exit=$ExitCode)")
    }

    [pscustomobject]@{
        Stage = $Stage
        ExitCode = $ExitCode
        Cases = $totalCases
        Anomalies = $totalAnomalies
        Phases = @($seenPhases)
        Failures = @($failures)
    }
}

function Measure-FuzzRunSummary {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)]
        [AllowEmptyCollection()]
        [object[]]$StageResults
    )

    $failures = [System.Collections.Generic.List[string]]::new()
    $totalCases = [long]0
    $totalAnomalies = [long]0
    foreach ($result in $StageResults) {
        foreach ($failure in @($result.Failures)) {
            if ($null -ne $failure) { $failures.Add([string]$failure) }
        }
        $stageCases = [long]$result.Cases
        if ($stageCases -gt ([long]::MaxValue - $totalCases)) {
            $failures.Add('total cases overflowed Int64')
        }
        else {
            $totalCases += $stageCases
        }
        $stageAnomalies = [long]$result.Anomalies
        if ($stageAnomalies -gt ([long]::MaxValue - $totalAnomalies)) {
            $failures.Add('total anomalies overflowed Int64')
        }
        else {
            $totalAnomalies += $stageAnomalies
        }
    }

    [pscustomobject]@{
        StageCount = @($StageResults).Count
        Cases = $totalCases
        Anomalies = $totalAnomalies
        Failures = @($failures)
    }
}

# Dot-sourced by Test-NightSummary.ps1: expose the functions without running the orchestrator.
if ($MyInvocation.InvocationName -eq '.') { return }

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$configuration = 'Release'
$totalSeconds = [Math]::Max(1, $Minutes * 60)
$engineSeconds = [Math]::Max(1, [int]($totalSeconds / 6.0))
$archiveSeconds = [Math]::Max(1, [int]($totalSeconds * 0.30))
$cliSeconds = [Math]::Max(1, [int]($totalSeconds * 0.10))
$coreSeconds = [Math]::Max(1, [int]($totalSeconds * 0.20))
$e2eSeconds = [Math]::Max(1, $totalSeconds - $engineSeconds - $archiveSeconds - $cliSeconds - $coreSeconds)
$pythonExe = (Get-Command python -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $pythonExe) {
    $pythonExe = (Get-Command python3 -ErrorAction SilentlyContinue | Select-Object -First 1).Source
}
if (-not $pythonExe) {
    throw 'Python 3 is required for the FZ-07 CLI e2e fuzz stage.'
}

$engineProject = Join-Path $repoRoot 'tests\HelloZip.Engine.Tests\HelloZip.Engine.Tests.csproj'
$cliProject = Join-Path $repoRoot 'tests\HelloZip.Cli.Tests\HelloZip.Cli.Tests.csproj'
$coreProject = Join-Path $repoRoot 'tests\HelloZip.Core.Tests\HelloZip.Core.Tests.csproj'
$engineExe = Join-Path $repoRoot "tests\HelloZip.Engine.Tests\bin\$configuration\net10.0-windows\HelloZip.Engine.Tests.exe"
$cliExe = Join-Path $repoRoot "tests\HelloZip.Cli.Tests\bin\$configuration\net10.0-windows\HelloZip.Cli.Tests.exe"
$coreExe = Join-Path $repoRoot "tests\HelloZip.Core.Tests\bin\$configuration\net10.0-windows\HelloZip.Core.Tests.exe"
$fuzzScript = Join-Path $PSScriptRoot 'fuzz_archives.py'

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
$failures = [System.Collections.Generic.List[string]]::new()

try {
    $env:TEMP = $childTemp
    $env:TMP = $childTemp
    $stages = @(
        @{
            Name = 'engine'; File = $engineExe; Seconds = $engineSeconds; Dir = (Join-Path $runDir 'engine')
            Phases = @('native-path', 'native-options')
            Arguments = @('--fuzz', '--seconds', [string]$engineSeconds, '--seed', [string]$Seed, '--work-dir', (Join-Path $runDir 'engine'))
        },
        @{
            Name = 'archive'; File = $engineExe; Seconds = $archiveSeconds; Dir = (Join-Path $runDir 'archive')
            Phases = @('archive-bytes')
            Arguments = @('--mode', 'worker', '--fuzz', 'archive-bytes', '--seconds', [string]$archiveSeconds, '--seed', [string]$Seed, '--work-dir', (Join-Path $runDir 'archive'))
        },
        @{
            Name = 'cli'; File = $cliExe; Seconds = $cliSeconds; Dir = (Join-Path $runDir 'cli')
            Phases = @('cli-args')
            Arguments = @('--fuzz', '--seconds', [string]$cliSeconds, '--seed', [string]$Seed, '--work-dir', (Join-Path $runDir 'cli'))
        },
        @{
            Name = 'core'; File = $coreExe; Seconds = $coreSeconds; Dir = (Join-Path $runDir 'core')
            Phases = @('protocol', 'core-docs')
            Arguments = @('--fuzz', '--seconds', [string]$coreSeconds, '--seed', [string]$Seed, '--work-dir', (Join-Path $runDir 'core'))
        },
        @{
            Name = 'e2e'; File = $pythonExe; Seconds = $e2eSeconds; Dir = (Join-Path $runDir 'e2e')
            Phases = @('cli-e2e')
            Arguments = @($fuzzScript, '--mode', 'x', '--seconds', [string]$e2eSeconds, '--structured-seeds', '--seed', [string]$Seed, '--findings-dir', (Join-Path $runDir 'e2e\findings'))
        }
    )
    foreach ($stage in $stages) {
        New-Item -ItemType Directory -Path $stage.Dir -Force | Out-Null
        $quotedArgs = @($stage.Arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } })
        $replay = '"{0}" {1}' -f $stage.File, ($quotedArgs -join ' ')
        Write-Host "NightFuzz: stage=$($stage.Name) seconds=$($stage.Seconds) seed=$Seed"
        Write-Host "  cmd: $replay"
        $output = & $stage.File @($stage.Arguments) 2>&1
        $code = $LASTEXITCODE
        $text = @($output | ForEach-Object { $_.ToString() })
        $text | ForEach-Object { Write-Host "  $_" }
        $parsed = Measure-FuzzStageOutput -Lines $text -Stage $stage.Name -ExitCode $code -ExpectedPhases $stage.Phases
        $parsed | Add-Member -NotePropertyName Seconds -NotePropertyValue $stage.Seconds
        $parsed | Add-Member -NotePropertyName Replay -NotePropertyValue $replay
        $results.Add($parsed)
        if ($parsed.Failures.Count -gt 0 -and $FailFast) { break }
    }
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}

$summary = Measure-FuzzRunSummary -StageResults $results
foreach ($summaryFailure in $summary.Failures) { $failures.Add($summaryFailure) }
$totalCases = $summary.Cases
$anomalies = $summary.Anomalies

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

if ($null -eq $totalCases) { $totalCases = [long]0 }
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
$failedRun = $failures.Count -gt 0
if ($KeepArtifacts -or $failedRun) {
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
if (-not $KeepArtifacts -and -not $failedRun) {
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
