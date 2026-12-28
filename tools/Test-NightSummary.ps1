# Offline regression tests for the night fuzz summary aggregation (tools/Invoke-NightFuzz.ps1).
# Dot-sources the real parser functions and drives them with fixed text fixtures only; no fuzz
# workload, runner executable or TEMP directory is touched by this script.

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Invoke-NightFuzz.ps1')

$script:Passed = 0
$script:Failed = 0

function Assert-True {
    param(
        [Parameter(Mandatory)]
        [bool]$Condition,
        [Parameter(Mandatory)]
        [string]$Name,
        [string]$Detail = ''
    )
    if ($Condition) {
        $script:Passed++
        Write-Host "PASS  $Name"
    }
    else {
        $script:Failed++
        Write-Host "FAIL  $Name $Detail"
    }
}

function Assert-Equal {
    param(
        $Expected,
        $Actual,
        [Parameter(Mandatory)]
        [string]$Name
    )
    $same = if ($Expected -is [long] -or $Actual -is [long]) {
        ([long]$Expected) -eq ([long]$Actual)
    }
    else {
        $Expected -eq $Actual
    }
    Assert-True $same $Name "expected=$Expected actual=$Actual"
}

function Assert-FailureContains {
    param(
        [Parameter(Mandatory)]
        $Result,
        [Parameter(Mandatory)]
        [string]$Expected,
        [Parameter(Mandatory)]
        [string]$Name
    )
    $joined = @($Result.Failures) -join ' | '
    Assert-True ($joined -match [regex]::Escape($Expected)) $Name "failures=$joined"
}

$enginePhases = @('native-path', 'native-options')
$cliPhases = @('cli-args')
$corePhases = @('protocol', 'core-docs')

# 1. Historical Round 5 fixture: Engine 3861+919, CLI 5822949, Core 925082+17055.
$engine = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=native-path seed=20261228 cases=3861 anomalies=0 elapsedMs=1200',
    'FUZZ_RESULT phase=native-options seed=20261228 cases=919 anomalies=0 elapsedMs=800'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
$cli = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=20261228 cases=5822949 anomalies=0 elapsedMs=60000'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
$core = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=protocol seed=20261228 cases=925082 anomalies=0 elapsedMs=90000',
    'FUZZ_RESULT phase=core-docs seed=20261228 cases=17055 anomalies=0 elapsedMs=30000'
) -Stage 'core' -ExitCode 0 -ExpectedPhases $corePhases
$historical = Measure-FuzzRunSummary -StageResults @($engine, $cli, $core)

Assert-Equal 4780 $engine.Cases 'engine sums both phases (3861+919)'
Assert-Equal 5822949 $cli.Cases 'cli single phase total'
Assert-Equal 942137 $core.Cases 'core sums both phases (925082+17055)'
Assert-Equal 0 $engine.Failures.Count 'engine fixture has no failures'
Assert-Equal 0 $cli.Failures.Count 'cli fixture has no failures'
Assert-Equal 0 $core.Failures.Count 'core fixture has no failures'
Assert-Equal 6769866 $historical.Cases 'three-stage total is 6769866'
Assert-Equal 0 $historical.Anomalies 'historical fixture has zero anomalies'
Assert-Equal 0 $historical.Failures.Count 'historical summary is green'
Assert-Equal 3 $historical.StageCount 'historical summary counts three stages'

# 2. Anomaly on the second FUZZ_RESULT line must fail the stage and the run.
$coreAnomaly = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=protocol seed=20261228 cases=925082 anomalies=0 elapsedMs=90000',
    'FUZZ_RESULT phase=core-docs seed=20261228 cases=17055 anomalies=2 elapsedMs=30000'
) -Stage 'core' -ExitCode 0 -ExpectedPhases $corePhases
Assert-Equal 2 $coreAnomaly.Anomalies 'second-line anomaly count preserved'
Assert-Equal 942137 $coreAnomaly.Cases 'second-line anomaly still sums cases'
Assert-FailureContains $coreAnomaly 'anomalies=2' 'second-line anomaly fails stage'
$runWithAnomaly = Measure-FuzzRunSummary -StageResults @($engine, $cli, $coreAnomaly)
Assert-Equal 6769866 $runWithAnomaly.Cases 'anomaly run still reports parsed cases'
Assert-True ($runWithAnomaly.Failures.Count -gt 0) 'anomaly run fails despite matching case total'

# 3. Empty output and missing lines.
$engineEmpty = Measure-FuzzStageOutput -Lines @() -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-Equal 0 $engineEmpty.Cases 'empty output yields zero cases'
Assert-True ($engineEmpty.Failures.Count -ge 1) 'empty output fails'
Assert-FailureContains $engineEmpty 'missing FUZZ_RESULT phase=native-path' 'empty output reports missing phase'
$cliMissingExpected = Measure-FuzzStageOutput -Lines @('FUZZ_RESULT phase=protocol seed=1 cases=5 anomalies=0 elapsedMs=1') -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-True ($cliMissingExpected.Failures.Count -ge 2) 'unexpected line also fails missing expected phase'
$engineOneLine = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=native-path seed=20261228 cases=3861 anomalies=0 elapsedMs=1200'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-FailureContains $engineOneLine 'missing FUZZ_RESULT phase=native-options' 'one of two phases missing fails'
Assert-Equal 3861 $engineOneLine.Cases 'missing-line stage keeps parsed case count'

# 4. Duplicate phase lines must not double count or pass.
$cliDuplicate = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=20261228 cases=100 anomalies=0 elapsedMs=10',
    'FUZZ_RESULT phase=cli-args seed=20261228 cases=100 anomalies=0 elapsedMs=20'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 100 $cliDuplicate.Cases 'duplicate phase is not counted twice'
Assert-FailureContains $cliDuplicate 'duplicate phase=cli-args' 'duplicate phase fails stage'
$engineDupSecond = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=native-path seed=1 cases=10 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=native-path seed=1 cases=20 anomalies=0 elapsedMs=1'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-FailureContains $engineDupSecond 'duplicate phase=native-path' 'second-line duplicate fails stage'
Assert-FailureContains $engineDupSecond 'missing FUZZ_RESULT phase=native-options' 'duplicate does not satisfy other expected phase'

# 5. Malformed / illegal count fields (first or second line).
$malformedCases = @(
    @{ Name = 'missing elapsedMs field'; Line = 'FUZZ_RESULT phase=cli-args seed=1 cases=5 anomalies=0' },
    @{ Name = 'non-numeric cases'; Line = 'FUZZ_RESULT phase=cli-args seed=1 cases=abc anomalies=0 elapsedMs=1' },
    @{ Name = 'negative cases'; Line = 'FUZZ_RESULT phase=cli-args seed=1 cases=-5 anomalies=0 elapsedMs=1' },
    @{ Name = 'trailing junk'; Line = 'FUZZ_RESULT phase=cli-args seed=1 cases=5 anomalies=0 elapsedMs=1 extra' },
    @{ Name = 'non-numeric anomalies'; Line = 'FUZZ_RESULT phase=cli-args seed=1 cases=5 anomalies=x elapsedMs=1' },
    @{ Name = 'negative anomalies'; Line = 'FUZZ_RESULT phase=cli-args seed=1 cases=5 anomalies=-1 elapsedMs=1' },
    @{ Name = 'cases overflow Int64'; Line = 'FUZZ_RESULT phase=cli-args seed=1 cases=9223372036854775808 anomalies=0 elapsedMs=1' },
    @{ Name = 'negative seed malformed'; Line = 'FUZZ_RESULT phase=cli-args seed=abc cases=5 anomalies=0 elapsedMs=1' }
)
foreach ($case in $malformedCases) {
    $parsed = Measure-FuzzStageOutput -Lines @($case.Line) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
    Assert-True ($parsed.Failures.Count -ge 1) ("malformed rejected: " + $case.Name)
    Assert-Equal 0 $parsed.Cases ("malformed adds no cases: " + $case.Name)
}
$engineMalformedSecond = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=native-path seed=1 cases=10 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=native-options seed=1 cases=ten anomalies=0 elapsedMs=1'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-Equal 10 $engineMalformedSecond.Cases 'malformed second line only keeps first line cases'
Assert-True ($engineMalformedSecond.Failures.Count -ge 1) 'malformed second line fails stage'

# 6. Numeric boundaries (Int64).
$cliMax = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=1 cases=9223372036854775807 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal ([long]::MaxValue) $cliMax.Cases 'Int64.MaxValue cases accepted'
Assert-Equal 0 $cliMax.Failures.Count 'Int64.MaxValue single line is green'
$engineOverflow = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=native-path seed=1 cases=9223372036854775807 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=native-options seed=1 cases=1 anomalies=0 elapsedMs=1'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-FailureContains $engineOverflow 'overflowed Int64' 'cases sum overflow fails stage'
$cliAnomalyMax = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=1 cases=1 anomalies=9223372036854775807 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal ([long]::MaxValue) $cliAnomalyMax.Anomalies 'Int64.MaxValue anomalies parsed'
Assert-True ($cliAnomalyMax.Failures.Count -ge 1) 'Int64.MaxValue anomalies still fails'
$engineAnomalyOverflow = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=native-path seed=1 cases=1 anomalies=9223372036854775807 elapsedMs=1',
    'FUZZ_RESULT phase=native-options seed=1 cases=1 anomalies=2 elapsedMs=1'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-FailureContains $engineAnomalyOverflow 'anomalies total overflowed Int64' 'anomalies sum overflow fails stage'
$maxStage = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=1 cases=9223372036854775807 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
$overflowSummary = Measure-FuzzRunSummary -StageResults @($maxStage, $maxStage)
Assert-FailureContains $overflowSummary 'total cases overflowed Int64' 'run summary cases overflow fails'

# 7. Exit code, anomaly-line contract, unexpected phase and non-result output.
$cliExit = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=1 cases=10 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 2 -ExpectedPhases $cliPhases
Assert-FailureContains $cliExit 'failed (exit=2)' 'non-zero exit code fails stage'
Assert-Equal 10 $cliExit.Cases 'failing exit keeps parsed cases'
$cliAnomalyLine = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=1 cases=10 anomalies=0 elapsedMs=1',
    'FUZZ_ANOMALY phase=cli-args seed=1 case=4 type=X message=y'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 1 $cliAnomalyLine.Anomalies 'FUZZ_ANOMALY line forces anomaly count >= 1'
Assert-True ($cliAnomalyLine.Failures.Count -ge 1) 'FUZZ_ANOMALY line fails stage'
$cliNoise = Measure-FuzzStageOutput -Lines @(
    'starting fuzz',
    '  secondary info line',
    'FUZZ_RESULT phase=cli-args seed=1 cases=10 anomalies=0 elapsedMs=1',
    'done'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 0 $cliNoise.Failures.Count 'unrelated output lines are ignored'
Assert-Equal 10 $cliNoise.Cases 'noise fixture sums the result line'
$engineUnexpected = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=native-path seed=1 cases=10 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=cli-args seed=1 cases=5 anomalies=0 elapsedMs=1'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-FailureContains $engineUnexpected 'unexpected phase=cli-args' 'unexpected phase fails stage'
Assert-Equal 10 $engineUnexpected.Cases 'unexpected phase is not counted'

# 8. Failure precedence in mixed runs.
$mixed = Measure-FuzzRunSummary -StageResults @($engine, $cliExit, $core)
Assert-Equal 946927 $mixed.Cases 'mixed run keeps summing valid counts (4780+10+942137)'
Assert-True ($mixed.Failures.Count -ge 1) 'mixed run fails when any stage fails'
$allGoodButEmptyStage = Measure-FuzzRunSummary -StageResults @($engine, $cli, $engineEmpty)
Assert-True ($allGoodButEmptyStage.Failures.Count -ge 1) 'run with a missing-line stage fails'

# 9. Phase whitelist, duplicate and missing checks use the same case-sensitive phase names.
# Canonical line first, then same-name uppercase variant: the variant is illegal, must not
# satisfy a phase or add cases, and both orders must produce the same count and failure.
$cliVariantCanonicalFirst = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=cli-args seed=1 cases=5822949 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=CLI-ARGS seed=1 cases=1000 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 5822949 $cliVariantCanonicalFirst.Cases 'canonical-first case variant only counts canonical cases'
Assert-FailureContains $cliVariantCanonicalFirst 'unexpected phase=CLI-ARGS' 'canonical-first case variant is rejected as unexpected'
Assert-Equal 1 @($cliVariantCanonicalFirst.Phases).Count 'canonical-first case variant records only the canonical phase'
Assert-True (@($cliVariantCanonicalFirst.Phases)[0] -ceq 'cli-args') 'canonical-first recorded phase preserves canonical spelling'

$cliVariantVariantFirst = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=CLI-ARGS seed=1 cases=1000 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=cli-args seed=1 cases=5822949 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 5822949 $cliVariantVariantFirst.Cases 'variant-first case variant only counts canonical cases'
Assert-FailureContains $cliVariantVariantFirst 'unexpected phase=CLI-ARGS' 'variant-first case variant is rejected as unexpected'
Assert-Equal 1 @($cliVariantVariantFirst.Phases).Count 'variant-first case variant records only the canonical phase'
Assert-True (@($cliVariantVariantFirst.Phases)[0] -ceq 'cli-args') 'variant-first recorded phase preserves canonical spelling'

$variantSummaryCanonicalFirst = Measure-FuzzRunSummary -StageResults @($engine, $cliVariantCanonicalFirst, $core)
$variantSummaryVariantFirst = Measure-FuzzRunSummary -StageResults @($engine, $cliVariantVariantFirst, $core)
Assert-Equal 6769866 $variantSummaryCanonicalFirst.Cases 'canonical-first variant run preserves canonical total 6769866'
Assert-Equal 6769866 $variantSummaryVariantFirst.Cases 'variant-first variant run preserves canonical total 6769866'
Assert-True ($variantSummaryCanonicalFirst.Failures.Count -gt 0) 'canonical-first variant run is not reported green'
Assert-True ($variantSummaryVariantFirst.Failures.Count -gt 0) 'variant-first variant run is not reported green'

$cliUppercaseOnly = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=CLI-ARGS seed=1 cases=77 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 0 $cliUppercaseOnly.Cases 'uppercase-only phase is not counted'
Assert-FailureContains $cliUppercaseOnly 'unexpected phase=CLI-ARGS' 'uppercase-only phase fails the whitelist'
Assert-FailureContains $cliUppercaseOnly 'missing FUZZ_RESULT phase=cli-args' 'uppercase-only phase does not satisfy the canonical expected phase'

$engineCaseMix = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT phase=NATIVE-PATH seed=1 cases=50 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=native-path seed=1 cases=3861 anomalies=0 elapsedMs=1',
    'FUZZ_RESULT phase=native-options seed=1 cases=919 anomalies=0 elapsedMs=1'
) -Stage 'engine' -ExitCode 0 -ExpectedPhases $enginePhases
Assert-Equal 4780 $engineCaseMix.Cases 'mixed-case multi-phase stage counts canonical phases only'
Assert-FailureContains $engineCaseMix 'unexpected phase=NATIVE-PATH' 'mixed-case multi-phase variant fails the whitelist'
Assert-Equal 2 @($engineCaseMix.Phases).Count 'mixed-case multi-phase stage records only canonical phases'

# Strict contract keywords and field names are case-sensitive as well.
$fieldCaseMismatch = Measure-FuzzStageOutput -Lines @(
    'FUZZ_RESULT PHASE=cli-args seed=1 cases=9 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 0 $fieldCaseMismatch.Cases 'wrong-case field name is not counted'
Assert-FailureContains $fieldCaseMismatch 'malformed FUZZ_RESULT line' 'wrong-case field name is rejected as malformed'
$prefixCaseMismatch = Measure-FuzzStageOutput -Lines @(
    'fuzz_result phase=cli-args seed=1 cases=9 anomalies=0 elapsedMs=1'
) -Stage 'cli' -ExitCode 0 -ExpectedPhases $cliPhases
Assert-Equal 0 $prefixCaseMismatch.Cases 'wrong-case result prefix is not counted'
Assert-FailureContains $prefixCaseMismatch 'missing FUZZ_RESULT phase=cli-args' 'wrong-case result prefix does not satisfy the expected phase'

Write-Host ''
Write-Host ("Night summary tests: {0} passed, {1} failed" -f $script:Passed, $script:Failed)
if ($script:Failed -gt 0) { exit 1 }
exit 0
