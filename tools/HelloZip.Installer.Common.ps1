#requires -Version 5.1
# HelloZip.Installer.Common.ps1
#
# Shared constants and safety helpers for Verify-HelloZip.ps1,
# Package-HelloZip.ps1 and Test-InstallerScripts.ps1. Keep this file
# PowerShell 5.1 compatible.

$script:HelloZipRootClsid = '{6f2d8c10-3a41-4b9e-9c11-417209551008}'
$script:HelloZipShellExtClsidMap = [ordered]@{
    '{6f2d8c10-3a41-4b9e-9c11-417209551008}' = 'HelloZip Context Menu'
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
        'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\HelloZip.Codecs.dll', 'engine\7z-official.dll',
        'engine\7z.sfx', 'engine\7zCon.sfx',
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

# ---------------------------------------------------------------------------
# Authenticode signing helpers shared by Package-HelloZip.ps1 and
# Build-HelloZipInstallers.ps1. Keep this file PowerShell 5.1 compatible.
# ---------------------------------------------------------------------------

# The project-owned PE payload files that must be Authenticode-signed whenever
# signing is enabled. The shell extension additionally exists only in the
# installer payloads (shell\<version>\HelloZip.ShellExtension.dll), never in the
# portable ZIP. Third-party binaries (7z.dll / 7z-official.dll / *.sfx) and the
# bundled .NET runtime files are deliberately NOT in this list; SIGNING.txt
# discloses them as outside this certificate's scope.
$script:HelloZipSignablePayloadRelativePaths = @(
    'HelloZip.exe', 'HelloZip.dll', 'HelloZip.Core.dll',
    'hz.exe', 'hz.dll',
    'HelloZip.Worker.exe', 'HelloZip.Worker.dll',
    'engine\HelloZip.Engine.dll', 'engine\HelloZip.Codecs.dll'
)

function Resolve-HelloZipSignTool {
    param([string]$Requested)
    if (-not [string]::IsNullOrWhiteSpace($Requested)) {
        if (-not (Test-Path -LiteralPath $Requested -PathType Leaf)) {
            throw "SignTool was not found at '$Requested'."
        }
        return (Resolve-Path -LiteralPath $Requested).Path
    }
    $command = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
    if ($null -ne $command) { return $command.Source }
    $kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $kitsRoot -PathType Container) {
        $candidates = @(Get-ChildItem -LiteralPath $kitsRoot -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
        if ($candidates.Count -gt 0) { return $candidates[0] }
    }
    throw 'signtool.exe was not found. Install the Windows SDK or pass -SignTool <path>.'
}

function Assert-HelloZipSignedFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Thumbprint,
        [switch]$AllowUntrustedTestCertificate
    )
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Signed artifact not found: $Path"
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -eq 'NotSigned' -or $null -eq $signature.SignerCertificate) {
        throw "Signing did not produce an Authenticode signature for '$Path'."
    }
    if ($signature.SignerCertificate.Thumbprint -ne $Thumbprint) {
        throw "Signed certificate thumbprint mismatch for '$Path': expected $Thumbprint, got $($signature.SignerCertificate.Thumbprint)."
    }
    if ($signature.Status -eq 'Valid') {
        return
    }
    if (-not $AllowUntrustedTestCertificate) {
        throw "Authenticode signature on '$Path' is not valid (status $($signature.Status)); a trusted chain plus a valid signature and certificate validity are required. Self-signed test certificates require the explicit -AllowUntrustedTestCertificate switch and must never be used for release artifacts."
    }
    # Only the two statuses an explicitly accepted, untrusted self-signed test certificate
    # can produce are tolerated. Tampering (HashMismatch), expiry, revoked or any other
    # error still fails even in test-certificate mode.
    if ($signature.Status -notin @('NotTrusted', 'UnknownError')) {
        throw "Authenticode signature on '$Path' has status '$($signature.Status)', which is rejected even with -AllowUntrustedTestCertificate (only NotTrusted/UnknownError are accepted for an explicitly allowed test certificate)."
    }
    Write-Warning "TEST CERTIFICATE ONLY: signature on '$Path' is present but untrusted (status $($signature.Status)); accepted only because -AllowUntrustedTestCertificate was explicitly supplied. Never ship these artifacts."
}

function Invoke-HelloZipSignFiles {
    param(
        [Parameter(Mandatory = $true)][string[]]$Files,
        [Parameter(Mandatory = $true)][string]$SignToolPath,
        [Parameter(Mandatory = $true)][string]$Thumbprint,
        [Parameter(Mandatory = $true)][string]$Timestamp,
        [switch]$AllowUntrustedTestCertificate
    )
    foreach ($file in $Files) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Signing target not found: $file"
        }
        & $SignToolPath sign /sha1 $Thumbprint /fd SHA256 /tr $Timestamp /td SHA256 $file
        if ($LASTEXITCODE -ne 0) {
            throw "signtool sign failed for '$file' (exit code $LASTEXITCODE)."
        }
        Assert-HelloZipSignedFile -Path $file -Thumbprint $Thumbprint -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
    }
}

function Invoke-HelloZipSignBurnBundle {
    param(
        [Parameter(Mandatory = $true)][string]$BundlePath,
        [Parameter(Mandatory = $true)][string]$WixPath,
        [Parameter(Mandatory = $true)][string]$SignToolPath,
        [Parameter(Mandatory = $true)][string]$Thumbprint,
        [Parameter(Mandatory = $true)][string]$Timestamp,
        [switch]$AllowUntrustedTestCertificate
    )
    # WiX v5 Burn bundles carry an attached container after the engine; signing the final EXE
    # directly moves the container and makes the engine fail to acquire its payload
    # (0x80070002). Detach the engine, sign it, reattach it, then sign the whole bundle.
    $workDir = Join-Path ([System.IO.Path]::GetTempPath()) ("hz-burn-sign-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
    $enginePath = Join-Path $workDir 'engine.exe'
    $reattachedPath = Join-Path $workDir 'bundle-reattached.exe'
    try {
        & $WixPath burn detach $BundlePath -engine $enginePath
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $enginePath -PathType Leaf)) {
            throw "wix burn detach failed for '$BundlePath' (exit code $LASTEXITCODE)."
        }
        Invoke-HelloZipSignFiles -Files @($enginePath) -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
        & $WixPath burn reattach $BundlePath -engine $enginePath -o $reattachedPath
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $reattachedPath -PathType Leaf)) {
            throw "wix burn reattach failed for '$BundlePath' (exit code $LASTEXITCODE)."
        }
        Copy-Item -LiteralPath $reattachedPath -Destination $BundlePath -Force
        Invoke-HelloZipSignFiles -Files @($BundlePath) -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
    } finally {
        if (Test-Path -LiteralPath $workDir) {
            Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Get-HelloZipSignablePayloadFiles {
    # Returns the absolute paths of the project-owned PE files present in one
    # staged payload. The eight shared application binaries are mandatory for
    # both the portable staging and the installer payloads; the versioned shell
    # extension is added only when that staging contains it.
    param(
        [Parameter(Mandatory = $true)][string]$PayloadDirectory,
        [Parameter(Mandatory = $true)][string]$Version
    )
    if (-not (Test-Path -LiteralPath $PayloadDirectory -PathType Container)) {
        throw "Payload directory for signing was not found: $PayloadDirectory"
    }
    $payloadRoot = (Resolve-Path -LiteralPath $PayloadDirectory).Path
    $files = New-Object System.Collections.ArrayList
    foreach ($relative in $script:HelloZipSignablePayloadRelativePaths) {
        $full = Join-Path $payloadRoot $relative
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
            throw "Signable payload file is missing: $relative"
        }
        [void]$files.Add($full)
    }
    $shell = Join-Path $payloadRoot ("shell\$Version\HelloZip.ShellExtension.dll")
    if (Test-Path -LiteralPath $shell -PathType Leaf) {
        [void]$files.Add($shell)
    }
    return @($files.ToArray())
}

function Invoke-HelloZipSignPayload {
    param(
        [Parameter(Mandatory = $true)][string]$PayloadDirectory,
        [Parameter(Mandatory = $true)][string]$Version,
        [Parameter(Mandatory = $true)][string]$SignToolPath,
        [Parameter(Mandatory = $true)][string]$Thumbprint,
        [Parameter(Mandatory = $true)][string]$Timestamp,
        [switch]$AllowUntrustedTestCertificate
    )
    $files = @(Get-HelloZipSignablePayloadFiles -PayloadDirectory $PayloadDirectory -Version $Version)
    Invoke-HelloZipSignFiles -Files $files -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate
}

# ---------------------------------------------------------------------------
# Deterministic installer identity helpers (C1). Shared by
# Build-HelloZipInstallers.ps1, New-PackageManifests.ps1 and tests so MSI
# ProductCode and Burn ProviderKey never drift across scripts.
# ---------------------------------------------------------------------------

function Get-HelloZipStableGuid {
    param([Parameter(Mandatory = $true)][string]$Seed)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Seed))
    } finally {
        $sha.Dispose()
    }
    $bytes = New-Object byte[] 16
    [Array]::Copy($hash, $bytes, 16)
    $bytes[7] = ($bytes[7] -band 0x0F) -bor 0x40
    $bytes[8] = ($bytes[8] -band 0x3F) -bor 0x80
    return '{' + ([guid]::new($bytes)).ToString().ToUpperInvariant() + '}'
}

function Get-HelloZipInstallerProductCode {
    param(
        [Parameter(Mandatory = $true)][string]$Version,
        [switch]$SelfContained
    )
    if ($Version -notmatch '^\d+\.\d+\.\d+$') {
        throw "Version must be a three-part numeric version: '$Version'"
    }
    $variant = if ($SelfContained) { 'selfcontained' } else { 'framework' }
    return Get-HelloZipStableGuid -Seed "HelloZip.Msi.ProductCode.v1.$Version.x64.$variant"
}

function Get-HelloZipBundleProviderKey {
    param([switch]$SelfContained)
    $variant = if ($SelfContained) { 'selfcontained' } else { 'framework' }
    return Get-HelloZipStableGuid -Seed "HelloZip.Bundle.ProviderKey.v1.x64.$variant"
}
