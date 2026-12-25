#requires -Version 5.1
# HelloZip.Installer.Common.ps1
#
# Shared constants and safety helpers for Verify-HelloZip.ps1,
# Package-HelloZip.ps1 and Test-InstallerScripts.ps1. Keep this file
# PowerShell 5.1 compatible.

$script:HelloZipRootClsid = '{6f2d8c10-3a41-4b9e-9c11-417209551001}'
$script:HelloZipShellExtClsidMap = [ordered]@{
    '{6f2d8c10-3a41-4b9e-9c11-417209551001}' = 'HelloZip Root Menu'
    '{6f2d8c10-3a41-4b9e-9c11-417209551002}' = 'HelloZip Open'
    '{6f2d8c10-3a41-4b9e-9c11-417209551003}' = 'HelloZip Test'
    '{6f2d8c10-3a41-4b9e-9c11-417209551004}' = 'HelloZip Smart Extract'
    '{6f2d8c10-3a41-4b9e-9c11-417209551005}' = 'HelloZip Smart Extract To Folder'
    '{6f2d8c10-3a41-4b9e-9c11-417209551006}' = 'HelloZip Compress'
    '{6f2d8c10-3a41-4b9e-9c11-417209551007}' = 'HelloZip Hash'
}

# Mirrors HelloZip.Core ArchiveTypes.Extensions, the kExts table in
# HelloZip.ShellExtension and installer\Registry.wxi (currently 71 entries).
# .asar (unsupported), handler-managed split-volume suffixes (.r00/.swm/.z01)
# and non-archive binaries/documents (.exe/.dll/.msi/.doc/.docx/.chm etc.)
# are intentionally excluded.
$script:HelloZipArchiveExtensions = @(
    '001', '7z', 'apfs', 'arj', 'avhdx', 'b64', 'br', 'brotli', 'bz2', 'bzip2',
    'cab', 'cb7', 'cbr', 'cbz', 'cpio', 'deb', 'dmg', 'esd', 'fat', 'gz', 'gzip',
    'hfs', 'hfsx', 'iso', 'jar', 'lha', 'liz', 'lz', 'lz4', 'lz5', 'lzh', 'lzma',
    'lzma2', 'lzma86', 'ntfs', 'nupkg', 'ova', 'rar', 'rpm', 'sfs', 'squashfs',
    'tar', 'taz', 'tbr', 'tbz', 'tbz2', 'tgz', 'tliz', 'tlz', 'tlz4', 'tlz5',
    'tpz', 'txz', 'tz', 'tzst', 'tzstd', 'udf', 'vdi', 'vhd', 'vhdx', 'vmdk',
    'war', 'wim', 'xar', 'xpi', 'xz', 'z', 'zip', 'zipx', 'zst', 'zstd'
)

function Assert-HelloZipX64Host {
    [CmdletBinding()]
    param()
    if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess -or [IntPtr]::Size -ne 8) {
        throw 'HelloZip requires a 64-bit x64 Windows PowerShell host. Run this script from an x64 powershell.exe.'
    }
}

function Get-HelloZipPathAttributes {
    # Returns FileAttributes, or $null when the path does not exist. We probe
    # with GetAttributes (not Test-Path) so dangling links are still observed
    # as reparse points. Other failures (for example access denied) propagate.
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        return [System.IO.File]::GetAttributes($Path)
    } catch {
        $exception = $_.Exception
        while ($null -ne $exception) {
            if ($exception -is [System.IO.FileNotFoundException] -or $exception -is [System.IO.DirectoryNotFoundException]) {
                return $null
            }
            $exception = $exception.InnerException
        }
        throw
    }
}

function Test-HelloZipReparsePoint {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    $attributes = Get-HelloZipPathAttributes -Path $Path
    if ($null -eq $attributes) { return $false }
    return (([System.IO.FileAttributes]$attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Get-HelloZipNormalizedDirectory {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw 'Filesystem path must not be empty.'
    }
    $text = $Path.Trim()
    if ($text -match '^[\\/]{2}' -or $text -match '^[\\/]') {
        throw "UNC, device or root-relative paths are not supported: '$Path'"
    }
    if ($text -notmatch '^[A-Za-z]:[\\/]') {
        throw "Only absolute local drive paths are supported: '$Path'"
    }
    try {
        $full = [System.IO.Path]::GetFullPath($text)
    } catch {
        throw "Invalid filesystem path '$Path': $($_.Exception.Message)"
    }
    if ($full -notmatch '^[A-Za-z]:\\') {
        throw "Path did not resolve to a local drive path: '$Path'"
    }
    $root = [System.IO.Path]::GetPathRoot($full)
    if ([string]::IsNullOrEmpty($root)) {
        throw "Path has no filesystem root: '$Path'"
    }
    if ($full.Length -gt $root.Length) {
        $full = $full.TrimEnd('\')
    }
    return $full
}

function Resolve-HelloZipOwnedPath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$BaseDirectory,
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$RelativePath
    )
    $base = Get-HelloZipNormalizedDirectory -Path $BaseDirectory
    $baseAttributes = Get-HelloZipPathAttributes -Path $base
    if ($null -ne $baseAttributes) {
        if (([System.IO.FileAttributes]$baseAttributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing reparse point as the owned base directory: $base"
        }
        if (([System.IO.FileAttributes]$baseAttributes -band [System.IO.FileAttributes]::Directory) -eq 0) {
            throw "Owned base directory is not a directory: $base"
        }
    }

    if ([string]::IsNullOrWhiteSpace($RelativePath)) {
        throw 'Unsafe relative path: the path is empty.'
    }
    $relative = $RelativePath.Replace('\', '/').Replace('/', '\')
    if ($relative.StartsWith('\') -or [System.IO.Path]::IsPathRooted($relative) -or $relative -match '^[A-Za-z]:') {
        throw "Unsafe relative path: $RelativePath"
    }
    $components = $relative.Split('\')
    $invalidChars = [System.IO.Path]::GetInvalidFileNameChars()
    foreach ($component in $components) {
        if ($component.Length -eq 0 -or $component -eq '.' -or $component -eq '..') {
            throw "Unsafe relative path: $RelativePath"
        }
        if ($component.IndexOfAny($invalidChars) -ge 0) {
            throw "Unsafe relative path (invalid character): $RelativePath"
        }
        if ($component.EndsWith('.') -or $component.EndsWith(' ')) {
            throw "Unsafe relative path (trailing dot/space): $RelativePath"
        }
    }

    $basePrefix = $base.TrimEnd('\') + '\'
    $full = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($base, $relative))
    if (-not $full.StartsWith($basePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Path escapes its base directory: $RelativePath"
    }

    $current = $base
    for ($index = 0; $index -lt $components.Length; $index++) {
        $component = $components[$index]
        if ($current.EndsWith('\')) { $current = $current + $component } else { $current = $current + '\' + $component }
        $attributes = Get-HelloZipPathAttributes -Path $current
        if ($null -eq $attributes) { break }
        if (([System.IO.FileAttributes]$attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing path through a junction/symlink (reparse point): $current"
        }
        if ($index -lt ($components.Length - 1) -and
            ([System.IO.FileAttributes]$attributes -band [System.IO.FileAttributes]::Directory) -eq 0) {
            throw "Owned path component is not a directory: $current"
        }
    }
    return $full
}

function Test-HelloZipRuntimePayloadPath {
    # Allowlist for files copied from the built App output into the portable ZIP
    # or the MSI installer payload. Everything else (portable.mode, README files,
    # scripts, logs, profiles, PDB/XML, obj, unknown DLLs) is excluded by default.
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$RelativePath)
    if ([string]::IsNullOrWhiteSpace($RelativePath)) { return $false }
    $relative = $RelativePath.Replace('/', '\')
    if ($relative.StartsWith('\') -or $relative -match '^[A-Za-z]:') { return $false }
    foreach ($component in $relative.Split('\')) {
        if ($component.Length -eq 0 -or $component -eq '.' -or $component -eq '..') { return $false }
    }
    $lower = $relative.ToLowerInvariant()
    $extension = [System.IO.Path]::GetExtension($lower)
    if ($extension -eq '.pdb' -or $extension -eq '.xml' -or $extension -eq '.log') { return $false }

    $exact = @(
        'HelloZip.exe', 'HelloZip.dll', 'HelloZip.deps.json', 'HelloZip.runtimeconfig.json',
        'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\7z.dll', 'engine\7z-official.dll',
        'hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json',
        'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json'
    )
    foreach ($allowed in $exact) {
        if ($lower -eq $allowed) { return $true }
    }
    if ($lower -match '^(third_party_notices|provenance|notice|license|licenses|copying)([-._][a-z0-9._-]+)?\.(md|txt)$') { return $true }
    if ($relative -cmatch '^licenses\\7z-(LICENSE|README|History)(-official)?\.txt$') { return $true }
    if ($lower -match '^third_party\\[^\\]+(?:\\[^\\]+)*\\(license|licence|notice|copying|provenance)([-._][a-z0-9._-]*)?\.(md|txt)$') { return $true }
    if ($lower -match '^resources\\strings\\(?:[^\\]+\\)*[^\\]+\.resw$') { return $true }
    return $false
}
