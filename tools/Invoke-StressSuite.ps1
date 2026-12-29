[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [ValidateSet('Stress')]
    [string]$Category = 'Stress',
    [switch]$NoBuild,
    [switch]$KeepTemp
)

# One-click runner for the opt-in stress suite.
# Stress cases live in tests/HelloZip.Cli.Tests/StressTests.cs and are marked
# [Trait("Category", "Stress")]. A plain `HelloZip.Cli.Tests.exe` run keeps executing only the
# fast default tests; this script builds the CLI + test runner, runs the Stress category with an
# isolated TEMP/TMP directory, then verifies zero temp residue and zero zombie Worker processes.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path $root 'tests\HelloZip.Cli.Tests\HelloZip.Cli.Tests.csproj'
$testExe = Join-Path $root "tests\HelloZip.Cli.Tests\bin\$Configuration\net10.0-windows\HelloZip.Cli.Tests.exe"
$hzExe = Join-Path $root "src\HelloZip.Cli\bin\$Configuration\net10.0-windows\hz.exe"

if (-not $NoBuild) {
    & dotnet build $testProject -c $Configuration -p:PlatformTarget=x64 --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) {
        throw "Building HelloZip.Cli.Tests failed with exit code $LASTEXITCODE."
    }
}
foreach ($required in @($testExe, $hzExe)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "Required executable was not found: $required"
    }
}

function Get-TempResidueSnapshot {
    param([string]$TempRoot)
    $normalizedRoot = [IO.Path]::GetFullPath($TempRoot).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $paths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $topLevelDirs = 0
    $files = 0
    [long]$bytes = 0
    $topEntries = @()
    try {
        $topEntries = @([IO.Directory]::GetFileSystemEntries($normalizedRoot, '*', [IO.SearchOption]::TopDirectoryOnly))
    }
    catch { }
    foreach ($entry in $topEntries) {
        $name = [IO.Path]::GetFileName($entry)
        if ($name -notlike 'HelloZip*' -and $name -notlike 'hz-*') { continue }
        [void]$paths.Add($entry.Substring($normalizedRoot.Length + 1))
        if ([IO.Directory]::Exists($entry)) {
            $topLevelDirs++
            try {
                foreach ($item in [IO.Directory]::EnumerateFileSystemEntries($entry, '*', [IO.SearchOption]::AllDirectories)) {
                    [void]$paths.Add($item.Substring($normalizedRoot.Length + 1))
                    if (-not [IO.Directory]::Exists($item)) {
                        $files++
                        $bytes += (New-Object IO.FileInfo $item).Length
                    }
                }
            }
            catch { }
        }
        else {
            $files++
            try { $bytes += (New-Object IO.FileInfo $entry).Length } catch { }
        }
    }
    return [pscustomobject]@{
        TempRoot = $normalizedRoot
        Paths = $paths
        TopLevelDirs = $topLevelDirs
        Files = $files
        Bytes = $bytes
    }
}

$baselineWorkers = @(Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
$outerTempRoot = [IO.Path]::GetTempPath()
$outerTempBefore = Get-TempResidueSnapshot $outerTempRoot
$isolatedTemp = Join-Path ([IO.Path]::GetTempPath()) ('HelloZip.StressRun.' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($isolatedTemp) | Out-Null

$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$exitCode = 1
$elapsedSeconds = 0.0
try {
    $env:TEMP = $isolatedTemp
    $env:TMP = $isolatedTemp
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        & $testExe '--category' $Category
        $exitCode = $LASTEXITCODE
    }
    finally {
        $timer.Stop()
        $elapsedSeconds = $timer.Elapsed.TotalSeconds
    }
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}

# Give exited workers a brief moment to disappear, then report any survivors spawned by this run.
$newWorkers = @(
    Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue |
        Where-Object { $baselineWorkers -notcontains $_.Id }
)
$workerDeadline = (Get-Date).AddSeconds(3)
while ($newWorkers.Count -gt 0 -and (Get-Date) -lt $workerDeadline) {
    Start-Sleep -Milliseconds 50
    $newWorkers = @(
        Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue |
            Where-Object { $baselineWorkers -notcontains $_.Id }
    )
}

$tempEntries = @([IO.Directory]::GetFileSystemEntries($isolatedTemp, '*', [IO.SearchOption]::AllDirectories))
$relativeLeftovers = @($tempEntries | ForEach-Object { $_.Substring($isolatedTemp.Length + 1) })

Write-Host ("Stress suite [{0}] finished: exit={1}, elapsed={2:N2}s, newWorkers={3}, tempResidue={4}" -f `
    $Category, $exitCode, $elapsedSeconds, $newWorkers.Count, $relativeLeftovers.Count)
if ($relativeLeftovers.Count -gt 0) {
    Write-Host 'Temp residue detected under the isolated TEMP directory:'
    $relativeLeftovers | ForEach-Object { Write-Host ("  " + $_) }
}
if ($newWorkers.Count -gt 0) {
    Write-Host ("Zombie HelloZip.Worker.exe process(es): " + (($newWorkers | ForEach-Object { $_.Id }) -join ','))
}

if ($KeepTemp) {
    Write-Host ("Kept isolated TEMP directory: " + $isolatedTemp)
}
else {
    $target = $isolatedTemp
    if (-not [string]::IsNullOrWhiteSpace($target)) {
        $resolvedTarget = [IO.Path]::GetFullPath($target)
        $resolvedTempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
        if ($resolvedTarget -eq [IO.Path]::GetPathRoot($resolvedTarget)) {
            throw "Refusing to delete a filesystem root: $resolvedTarget"
        }
        if (-not $resolvedTarget.StartsWith($resolvedTempRoot, [StringComparison]::OrdinalIgnoreCase) -or
            [IO.Path]::GetFileName($resolvedTarget) -notlike 'HelloZip.StressRun.*') {
            throw "Refusing to delete an unexpected path: $resolvedTarget"
        }
        if ([IO.Directory]::Exists($resolvedTarget)) {
            Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
        }
    }
}

$outerTempAfter = Get-TempResidueSnapshot $outerTempRoot
$outerNewResidue = @($outerTempAfter.Paths | Where-Object { -not $outerTempBefore.Paths.Contains($_) } | Sort-Object)
$outerRemovedResidue = @($outerTempBefore.Paths | Where-Object { -not $outerTempAfter.Paths.Contains($_) } | Sort-Object)
$outerResidueText = "HelloZip*/hz-* under %TEMP%: top-level dirs=$($outerTempAfter.TopLevelDirs), files=$($outerTempAfter.Files), bytes=$($outerTempAfter.Bytes); new entries=$($outerNewResidue.Count), removed pre-existing entries=$($outerRemovedResidue.Count)"
Write-Host ("Outer TEMP residue audit: " + $outerResidueText)
if ($outerNewResidue.Count -gt 0) {
    Write-Host 'New outer TEMP entries created by this stress run:'
    $outerNewResidue | ForEach-Object { Write-Host ("  " + (Join-Path $outerTempAfter.TempRoot $_)) }
}
if ($outerRemovedResidue.Count -gt 0) {
    Write-Host 'Pre-existing outer TEMP entries removed by this stress run:'
    $outerRemovedResidue | ForEach-Object { Write-Host ("  " + (Join-Path $outerTempBefore.TempRoot $_)) }
}

if ($newWorkers.Count -gt 0 -or $relativeLeftovers.Count -gt 0 -or
    $outerRemovedResidue.Count -gt 0 -or ($outerNewResidue.Count -gt 0 -and -not $KeepTemp)) {
    $exitCode = 1
}
exit $exitCode
