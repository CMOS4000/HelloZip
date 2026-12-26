[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$HzPath = '',
    [int]$LargeFileMB = 1024,
    [int]$SmallFiles = 50000,
    [int]$SmallFileKB = 4,
    [int]$DeepLevels = 1000,
    [switch]$KeepData
)

# Q3: non-gating performance/resource baseline measurement.
# Generates synthetic test data, measures `hz a/t/x/l` elapsed time and the peak working set
# and handle count of the spawned HelloZip.Worker.exe process, then prints a Markdown table
# (also written to artifacts\verify\performance-baseline.md). Not part of Verify-HelloZip.ps1.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($HzPath)) {
    $HzPath = Join-Path $root "src\HelloZip.Cli\bin\$Configuration\net10.0-windows\hz.exe"
}
if (-not (Test-Path -LiteralPath $HzPath -PathType Leaf)) {
    throw "hz.exe was not found at '$HzPath'. Build the project first (tools\Verify-HelloZip.ps1 -Clean)."
}
if ($LargeFileMB -lt 1 -or $SmallFiles -lt 1 -or $SmallFileKB -lt 1 -or $DeepLevels -lt 1) {
    throw 'LargeFileMB, SmallFiles, SmallFileKB and DeepLevels must all be positive.'
}

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Text;

public static class HelloZipPerfData
{
    public static void CreateLargeFile(string path, long bytes)
    {
        var line = "HelloZip performance baseline compressible payload 0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ\n";
        var text = new StringBuilder(line.Length * 512);
        for (int i = 0; i < 512; i++) text.Append(line);
        var block = Encoding.ASCII.GetBytes(text.ToString());
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            long remaining = bytes;
            while (remaining > 0)
            {
                int count = (int)Math.Min(block.Length, remaining);
                stream.Write(block, 0, count);
                remaining -= count;
            }
        }
    }

    public static void CreateSmallFiles(string directory, int count, int size)
    {
        Directory.CreateDirectory(directory);
        var pattern = Encoding.ASCII.GetBytes("HelloZip small file payload 0123456789 ");
        var buffer = new byte[size];
        for (int i = 0; i < size; i++) buffer[i] = pattern[i % pattern.Length];
        for (int i = 0; i < count; i++)
        {
            buffer[0] = (byte)(i & 0xFF);
            buffer[1] = (byte)((i >> 8) & 0xFF);
            File.WriteAllBytes(Path.Combine(directory, "f" + i.ToString("D5") + ".bin"), buffer);
        }
    }

    public static string CreateDeepTree(string root, int levels)
    {
        string current = root;
        for (int i = 0; i < levels; i++)
        {
            current = Path.Combine(current, "d");
            Directory.CreateDirectory(@"\\?\" + current);
        }
        File.WriteAllBytes(@"\\?\" + Path.Combine(current, "leaf.txt"), Encoding.ASCII.GetBytes("deep leaf payload"));
        return current;
    }

    public static void DeleteTree(string path)
    {
        try
        {
            if (Directory.Exists(@"\\?\" + path)) Directory.Delete(@"\\?\" + path, true);
            else if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch { }
    }
}
'@

function Quote-ProcessArgument {
    param([string]$Value)
    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') { return $Value }
    return '"' + ($Value -replace '"', '\"') + '"'
}

$script:ExistingWorkerPids = @(Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
$script:Results = New-Object System.Collections.ArrayList
$script:Failures = 0

function Invoke-MeasuredHz {
    param(
        [string]$Label,
        [string]$DataDescription,
        [string[]]$Arguments
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $HzPath
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.Arguments = (($Arguments | ForEach-Object { Quote-ProcessArgument $_ }) -join ' ')
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $process = [System.Diagnostics.Process]::Start($psi)
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $peakWorkerWs = [long]0
    $peakWorkerHandles = 0
    while (-not $process.HasExited) {
        Start-Sleep -Milliseconds 25
        foreach ($worker in @(Get-Process -Name 'HelloZip.Worker' -ErrorAction SilentlyContinue)) {
            if ($script:ExistingWorkerPids -contains $worker.Id) { continue }
            try {
                if ($worker.PeakWorkingSet64 -gt $peakWorkerWs) { $peakWorkerWs = $worker.PeakWorkingSet64 }
                if ($worker.HandleCount -gt $peakWorkerHandles) { $peakWorkerHandles = $worker.HandleCount }
            } catch { }
        }
    }
    $process.WaitForExit()
    $stopwatch.Stop()
    $stdout = $stdoutTask.GetAwaiter().GetResult()
    $stderr = $stderrTask.GetAwaiter().GetResult()
    $exitCode = $process.ExitCode
    $process.Dispose()
    $row = [pscustomobject]@{
        Label = $Label
        Command = 'hz ' + (($Arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' ')
        Data = $DataDescription
        Seconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 2)
        WorkerPeakWSMB = [Math]::Round($peakWorkerWs / 1MB, 1)
        WorkerPeakHandles = $peakWorkerHandles
        ExitCode = $exitCode
    }
    [void]$script:Results.Add($row)
    Write-Host ("{0,-16} {1,8:F2}s  workerWS={2,8:F1} MB  handles={3,5}  rc={4}" -f $Label, $row.Seconds, $row.WorkerPeakWSMB, $row.WorkerPeakHandles, $exitCode)
    if ($exitCode -ne 0) {
        $script:Failures++
        Write-Host ("  FAILED: {0} {1}" -f $stdout.Trim(), $stderr.Trim()) -ForegroundColor Red
    }
    return $row
}

$stamp = [guid]::NewGuid().ToString('N').Substring(0, 8)
$work = Join-Path ([System.IO.Path]::GetTempPath()) "hz-perf-$stamp"
$driveRoot = [System.IO.Path]::GetPathRoot($work)
$freeBytes = (New-Object System.IO.DriveInfo($driveRoot)).AvailableFreeSpace
$estimatedBytes = [long]$LargeFileMB * 1MB * 2 + [long]$SmallFiles * $SmallFileKB * 1KB * 3 + [long]$DeepLevels * 4KB + 512MB
if ($freeBytes -lt $estimatedBytes) {
    throw ("Not enough free space on {0}: {1:N0} MB free, estimated need {2:N0} MB. Reduce -LargeFileMB/-SmallFiles or use a different TEMP." -f $driveRoot, ($freeBytes / 1MB), ($estimatedBytes / 1MB))
}

$rows = New-Object System.Collections.ArrayList
$environment = [ordered]@{}
try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    Write-Host "Preparing test data under $work ..."
    $largeFile = Join-Path $work 'large.bin'
    [HelloZipPerfData]::CreateLargeFile($largeFile, [long]$LargeFileMB * 1MB)
    $smallDir = Join-Path $work 'small-files'
    [HelloZipPerfData]::CreateSmallFiles($smallDir, $SmallFiles, $SmallFileKB * 1KB)
    $deepRoot = Join-Path $work 'deep'
    $deepLeaf = [HelloZipPerfData]::CreateDeepTree($deepRoot, $DeepLevels)
    $deepInput = '\\?\' + $deepRoot
    Write-Host ("Data ready: large={0} MB, small={1} x {2} KB, deep={3} levels ({4} chars)" -f $LargeFileMB, $SmallFiles, $SmallFileKB, $DeepLevels, $deepLeaf.Length)

    $version = (& $HzPath --version 2>&1 | Out-String).Trim()
    $dotnetVersion = (& dotnet --version 2>&1 | Out-String).Trim()
    $environment['date'] = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz')
    $environment['hz'] = $version
    $environment['dotnet_sdk'] = $dotnetVersion
    $environment['os'] = [System.Environment]::OSVersion.VersionString
    $environment['processor'] = $env:PROCESSOR_IDENTIFIER
    try {
        $memory = (Get-CimInstance Win32_ComputerSystem -ErrorAction Stop).TotalPhysicalMemory
        $environment['ram_gb'] = [Math]::Round($memory / 1GB, 1)
    } catch { }
    $environment['temp_drive_free_gb'] = [Math]::Round($freeBytes / 1GB, 1)

    $large7z = Join-Path $work 'large.7z'
    $largeZip = Join-Path $work 'large.zip'
    $small7z = Join-Path $work 'small.7z'
    $deep7z = Join-Path $work 'deep.7z'

    [void](Invoke-MeasuredHz -Label 'large-7z-create' -DataDescription "$LargeFileMB MB compressible file" -Arguments @('a', $large7z, $largeFile, '-f', '7z', '-m', 'LZMA2', '-l', '1'))
    [void](Invoke-MeasuredHz -Label 'large-7z-test' -DataDescription "$LargeFileMB MB archive" -Arguments @('t', $large7z))
    [void](Invoke-MeasuredHz -Label 'large-7z-extract' -DataDescription "$LargeFileMB MB archive" -Arguments @('x', $large7z, '-o', (Join-Path $work 'large-7z-out'), '--overwrite'))
    [void](Invoke-MeasuredHz -Label 'large-zip-create' -DataDescription "$LargeFileMB MB compressible file" -Arguments @('a', $largeZip, $largeFile, '-f', 'zip', '-l', '1'))
    [void](Invoke-MeasuredHz -Label 'large-zip-test' -DataDescription "$LargeFileMB MB archive" -Arguments @('t', $largeZip))
    [void](Invoke-MeasuredHz -Label 'large-zip-extract' -DataDescription "$LargeFileMB MB archive" -Arguments @('x', $largeZip, '-o', (Join-Path $work 'large-zip-out'), '--overwrite'))
    [void](Invoke-MeasuredHz -Label 'list-large' -DataDescription "$LargeFileMB MB archive" -Arguments @('l', $large7z, '--json'))
    [void](Invoke-MeasuredHz -Label 'small-7z-create' -DataDescription "$SmallFiles x $SmallFileKB KB files" -Arguments @('a', $small7z, $smallDir, '-f', '7z', '-m', 'LZMA2', '-l', '1'))
    [void](Invoke-MeasuredHz -Label 'small-7z-test' -DataDescription "$SmallFiles files archive" -Arguments @('t', $small7z))
    [void](Invoke-MeasuredHz -Label 'small-7z-extract' -DataDescription "$SmallFiles files archive" -Arguments @('x', $small7z, '-o', (Join-Path $work 'small-out'), '--overwrite'))
    [void](Invoke-MeasuredHz -Label 'list-small' -DataDescription "$SmallFiles entries archive" -Arguments @('l', $small7z, '--json'))

    # Deep directory tree (1000 levels): a failure here is reported, not hidden, and counted.
    $deepCreate = Invoke-MeasuredHz -Label 'deep-7z-create' -DataDescription "$DeepLevels-level directory" -Arguments @('a', $deep7z, $deepInput, '-f', '7z', '-m', 'LZMA2', '-l', '1')
    if ($deepCreate.ExitCode -eq 0) {
        [void](Invoke-MeasuredHz -Label 'deep-7z-test' -DataDescription "$DeepLevels-level archive" -Arguments @('t', $deep7z))
        [void](Invoke-MeasuredHz -Label 'deep-7z-extract' -DataDescription "$DeepLevels-level archive" -Arguments @('x', $deep7z, '-o', (Join-Path $work 'deep-out'), '--overwrite'))
    }

    $lines = New-Object System.Collections.ArrayList
    [void]$lines.Add('# HelloZip performance baseline (raw run)')
    [void]$lines.Add('')
    [void]$lines.Add('## Environment')
    [void]$lines.Add('')
    foreach ($key in $environment.Keys) {
        [void]$lines.Add(('- {0}: {1}' -f $key, $environment[$key]))
    }
    [void]$lines.Add('')
    [void]$lines.Add('## Measurements')
    [void]$lines.Add('')
    [void]$lines.Add('| Case | Command | Data | Elapsed (s) | Worker peak WS (MB) | Worker peak handles | Exit |')
    [void]$lines.Add('|---|---|---|---:|---:|---:|---:|')
    foreach ($row in $script:Results) {
        [void]$lines.Add(('| {0} | `{1}` | {2} | {3:F2} | {4:F1} | {5} | {6} |' -f $row.Label, $row.Command, $row.Data, $row.Seconds, $row.WorkerPeakWSMB, $row.WorkerPeakHandles, $row.ExitCode))
    }
    [void]$lines.Add('')
    [void]$lines.Add(('Failures: {0}' -f $script:Failures))

    $reportDirectory = Join-Path $root 'artifacts\verify'
    if (-not (Test-Path -LiteralPath $reportDirectory)) { New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null }
    $reportPath = Join-Path $reportDirectory 'performance-baseline.md'
    [System.IO.File]::WriteAllLines($reportPath, @($lines), (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ''
    Write-Host "Report: $reportPath"
} finally {
    if (-not $KeepData) {
        [HelloZipPerfData]::DeleteTree($work)
    } else {
        Write-Host "Kept test data: $work"
    }
}

if ($script:Failures -gt 0) { exit 1 }
exit 0
