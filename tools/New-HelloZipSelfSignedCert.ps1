#requires -Version 5.1
<#
.SYNOPSIS
Creates a personal self-signed Authenticode code-signing certificate for HelloZip.

.DESCRIPTION
Generates an RSA-3072 SHA-256 Code Signing certificate with Subject "CN=HelloZip"
in Cert:\CurrentUser\My so signed binaries show "HelloZip" as the signer name in
Explorer Properties -> Digital Signatures and prove publisher continuity / tamper
evidence across releases when users check the published thumbprint or public .cer.

Important honest limitations:
  - This is a self-signed certificate, NOT issued by a commercial CA.
  - On other users' PCs, Windows reports the chain as untrusted and SmartScreen
    still warns unless the user explicitly chooses to trust your public .cer.
  - This script NEVER modifies the Windows Trusted Root store automatically.
  - Keep any exported .pfx backup and its password OUTSIDE the git repository!

Keep this script Windows PowerShell 5.1 compatible.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Subject = 'CN=HelloZip',
    [string]$FriendlyName = 'HelloZip Personal Code Signing',
    [ValidateRange(1, 10)]
    [int]$ValidYears = 5,
    [string]$ExportPublicCerPath = ''
)

$ErrorActionPreference = 'Stop'

if (-not $PSCmdlet.ShouldProcess('Cert:\CurrentUser\My', "Create self-signed code-signing certificate '$Subject' valid for $ValidYears year(s)")) {
    return
}

$notAfter = (Get-Date).AddYears($ValidYears)
$cert = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject $Subject `
    -FriendlyName $FriendlyName `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -HashAlgorithm SHA256 `
    -KeyExportPolicy Exportable `
    -KeyUsage DigitalSignature `
    -NotAfter $notAfter `
    -CertStoreLocation 'Cert:\CurrentUser\My'

Write-Host 'Created personal self-signed code-signing certificate:' -ForegroundColor Green
Write-Host "  Subject:    $($cert.Subject)"
Write-Host "  Thumbprint: $($cert.Thumbprint)"
Write-Host "  Expires:    $($cert.NotAfter.ToString('yyyy-MM-dd HH:mm:ss zzz'))"
Write-Host '  Store:      Cert:\CurrentUser\My'

if (-not [string]::IsNullOrWhiteSpace($ExportPublicCerPath)) {
    $resolvedDir = Split-Path -Parent ([System.IO.Path]::GetFullPath($ExportPublicCerPath))
    if (-not [string]::IsNullOrWhiteSpace($resolvedDir) -and -not (Test-Path -LiteralPath $resolvedDir -PathType Container)) {
        New-Item -ItemType Directory -Path $resolvedDir -Force | Out-Null
    }
    Export-Certificate -Cert $cert -FilePath $ExportPublicCerPath -Type CERT | Out-Null
    Write-Host "  Public CER: $ExportPublicCerPath (safe to publish; contains NO private key)"
}

Write-Host ''
Write-Host 'Next steps (keep your private key .pfx and password OUTSIDE this repo):' -ForegroundColor Cyan
Write-Host "  1. Back up private key: `$pw = Read-Host -AsSecureString 'PFX password'; Export-PfxCertificate -Cert Cert:\CurrentUser\My\$($cert.Thumbprint) -FilePath '<SAFE_OUTSIDE_REPO>\HelloZip-Personal.pfx' -Password `$pw"
Write-Host "  2. Sign a local package build (remember self-signed requires -AllowUntrustedTestCertificate unless you explicitly trust the cert):"
Write-Host "     powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint $($cert.Thumbprint) -AllowUntrustedTestCertificate"
Write-Host '  3. Do NOT commit any .pfx file or password into Git, and do NOT trust untrusted roots automatically.'
