[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path -Parent $here

function Assert-True {
    param($Condition, [string]$Message)
    if (-not $Condition) { throw "Assertion failed: $Message" }
}

function Assert-Throws {
    param([scriptblock]$Action, [string]$Message)
    $threw = $false
    try { & $Action | Out-Null } catch { $threw = $true }
    if (-not $threw) { throw "Expected an exception but none was thrown: $Message" }
}

# ---- 1. Parse every PowerShell script under tools and verify retired scripts are gone ----
$scriptFiles = @(Get-ChildItem -LiteralPath $here -Filter '*.ps1' -File | Sort-Object Name)
foreach ($requiredName in @(
    'Verify-HelloZip.ps1', 'Package-HelloZip.ps1', 'Build-HelloZipInstallers.ps1',
    'HelloZip.Installer.Common.ps1', 'Test-InstallerScripts.ps1', 'Test-InstallFlow.ps1',
    'Measure-Baseline.ps1', 'Test-ReproducibleBuild.ps1'
)) {
    Assert-True ($scriptFiles.Name -contains $requiredName) "Missing script: $(Join-Path $here $requiredName)"
}
foreach ($retiredName in @('Install-HelloZip.ps1', 'Uninstall-HelloZip.ps1')) {
    Assert-True (-not ($scriptFiles.Name -contains $retiredName)) "Retired script installer must not remain under tools\: $retiredName"
}
foreach ($file in $scriptFiles) {
    $tokens = $null
    $parseErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count -ne 0) {
        throw "$($file.Name) has $($parseErrors.Count) PowerShell parse error(s): $($parseErrors[0].Message)"
    }
}

$commonPath = Join-Path $here 'HelloZip.Installer.Common.ps1'
$common = Get-Content -LiteralPath $commonPath -Raw -Encoding UTF8
$package = Get-Content -LiteralPath (Join-Path $here 'Package-HelloZip.ps1') -Raw -Encoding UTF8
$buildInstallers = Get-Content -LiteralPath (Join-Path $here 'Build-HelloZipInstallers.ps1') -Raw -Encoding UTF8
$verify = Get-Content -LiteralPath (Join-Path $here 'Verify-HelloZip.ps1') -Raw -Encoding UTF8
$installFlow = Get-Content -LiteralPath (Join-Path $here 'Test-InstallFlow.ps1') -Raw -Encoding UTF8

# ---- 2. Validate WiX source XML files ----
$installerDir = Join-Path $root 'installer'
foreach ($wxsName in @('HelloZip.wxs', 'Bundle.wxs', 'Registry.wxi')) {
    $wxsPath = Join-Path $installerDir $wxsName
    Assert-True (Test-Path -LiteralPath $wxsPath -PathType Leaf) "Missing WiX source: $wxsPath"
    [void][xml](Get-Content -LiteralPath $wxsPath -Raw -Encoding UTF8)
}
$helloZipWxs = Get-Content -LiteralPath (Join-Path $installerDir 'HelloZip.wxs') -Raw -Encoding UTF8
$bundleWxs = Get-Content -LiteralPath (Join-Path $installerDir 'Bundle.wxs') -Raw -Encoding UTF8
$registryWxi = Get-Content -LiteralPath (Join-Path $installerDir 'Registry.wxi') -Raw -Encoding UTF8

# ---- 2b. REL-04: Payload.wxi is generated into artifacts\obj\installer, never tracked ----
Assert-True (-not (Test-Path -LiteralPath (Join-Path $installerDir 'Payload.wxi'))) 'installer\Payload.wxi must not exist as a static/tracked source file; it is generated into artifacts\obj\installer.'
Assert-True ($helloZipWxs -match '<\?include\s+Payload\.wxi\s*\?>') 'HelloZip.wxs must include the generated Payload.wxi.'
Assert-True ($buildInstallers -match 'Join-Path \$root ''artifacts\\obj\\installer''') 'Build-HelloZipInstallers.ps1 must generate Payload.wxi under artifacts\obj\installer.'
Assert-True ($buildInstallers -match '\$payloadWxi = Join-Path \$payloadIncludeDir ''Payload\.wxi''') 'Payload.wxi must be written into the generated include directory.'
Assert-True ($buildInstallers.Contains("'-i', `$payloadIncludeDir")) 'WiX MSI build must search the generated include directory with -i <payloadIncludeDir>.'
Assert-True ($buildInstallers -match 'Test-Path -LiteralPath \(Join-Path \$installerDir ''Payload\.wxi''\)') 'Build-HelloZipInstallers.ps1 must refuse to build when a stale static installer\Payload.wxi exists.'
Assert-True ($buildInstallers -notmatch 'WriteAllText\([^\)]*installerDir[^\r\n]*Payload\.wxi') 'Build-HelloZipInstallers.ps1 must never write Payload.wxi into installer\.'

# When current-version payload manifests exist, packaging has already run: the generated
# include must exist and match one of the manifests file-for-file (CI runs this again after
# Package-HelloZip.ps1). Only a tree with no current manifests (for example a fresh Verify
# before the first packaging run) may skip this post-package check.
[xml]$versionProps = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8
$currentVersion = [string]$versionProps.Project.PropertyGroup.Version
$generatedPayloadWxi = Join-Path $root 'artifacts\obj\installer\Payload.wxi'
$candidateManifests = @(
    (Join-Path $root "artifacts\package\HelloZip-$currentVersion-x64-manifest.txt"),
    (Join-Path $root "artifacts\package\HelloZip-$currentVersion-x64-selfcontained-manifest.txt")
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
if (@($candidateManifests).Count -gt 0) {
    Assert-True (Test-Path -LiteralPath $generatedPayloadWxi -PathType Leaf) 'Current-version installer payload manifest(s) exist but generated artifacts\obj\installer\Payload.wxi is missing. Run tools\Package-HelloZip.ps1 -Clean (it discards stale current-version manifests before Verify and regenerates the include; concurrent packaging into the same output directory is not supported), or remove the stale manifest(s) before a standalone Verify.'
    $generatedText = Get-Content -LiteralPath $generatedPayloadWxi -Raw -Encoding UTF8
    $generatedSources = @([regex]::Matches($generatedText, '<File Id="HZFile_[0-9A-F]+" Source="\$\(var\.PayloadDir\)\\([^"]+)"') | ForEach-Object { $_.Groups[1].Value.Replace('\', '/').ToLowerInvariant() } | Sort-Object)
    Assert-True ($generatedSources.Count -gt 0) 'Generated Payload.wxi contains no payload <File> entries.'
    $matchedManifest = $false
    foreach ($candidateManifest in @($candidateManifests)) {
        $manifestPaths = @(Get-Content -LiteralPath $candidateManifest -Encoding UTF8 |
            Where-Object { $_.Trim().Length -gt 0 -and -not $_.StartsWith('#') } |
            ForEach-Object { $_.Substring(66).ToLowerInvariant() } |
            Sort-Object)
        if (($manifestPaths -join "`n") -eq ($generatedSources -join "`n")) {
            $matchedManifest = $true
            Write-Host "Generated Payload.wxi matches payload manifest: $(Split-Path -Leaf $candidateManifest) ($($manifestPaths.Count) files)"
            break
        }
    }
    Assert-True $matchedManifest 'Generated artifacts\obj\installer\Payload.wxi does not match either current installer payload manifest (stale or tampered include).'
}
else {
    Write-Host '  (no current-version installer payload manifest yet; generated Payload.wxi post-package check skipped until packaging runs)'
}
Assert-True ($helloZipWxs -match 'DotNetCompatibilityCheck') 'MSI must verify the .NET 10 Desktop Runtime before installing.'
Assert-True ($bundleWxs -match 'DotNetCoreSearch') 'Burn bundle must search for the .NET 10 Desktop Runtime.'
Assert-True ($helloZipWxs -match 'var\.SelfContained' -and $bundleWxs -match 'var\.SelfContained') 'MSI and Burn sources must condition the runtime prerequisite on the SelfContained variant.'
Assert-True ($buildInstallers -match 'SelfContained') 'Build-HelloZipInstallers.ps1 must support the self-contained installer variant.'
Assert-True ($buildInstallers -match 'selfcontained') 'Build-HelloZipInstallers.ps1 must name the self-contained artifacts distinctly.'
Assert-True ($buildInstallers -match 'WixToolset\.Netfx\.wixext') 'Build-HelloZipInstallers.ps1 must use the WiX Netfx extension.'
Assert-True ($installFlow -match 'OldMsiPath') 'Test-InstallFlow.ps1 must support cross-version upgrade testing via -OldMsiPath.'
Assert-True ($helloZipWxs -match 'Scope="perUser"') 'MSI must use perUser scope.'
Assert-True ($helloZipWxs -match 'ProductCode="\$\(var\.ProductCode\)"') 'MSI must declare deterministic ProductCode=$(var.ProductCode) (C1).'
Assert-True ($bundleWxs -match 'ProviderKey="\$\(var\.ProviderKey\)"') 'Burn bundle must declare deterministic ProviderKey=$(var.ProviderKey) (C1).'
Assert-True ($bundleWxs -match 'Name="InstallFolder"' -and $bundleWxs -match 'bal:Overridable="yes"') 'Burn bundle must expose overridable InstallFolder variable (C2).'
Assert-True ($bundleWxs -match '<MsiProperty\s+Name="INSTALLFOLDER"\s+Value="\[InstallFolder\]"\s*/>') 'Burn bundle must forward InstallFolder to MSI INSTALLFOLDER (C2).'
Assert-True ($bundleWxs -match 'SuppressOptionsUI="no"') 'Burn bundle must enable Setup Options UI for InstallFolder (C2).'
Assert-True ($buildInstallers -match 'Get-HelloZipInstallerProductCode' -and $buildInstallers -match 'Get-HelloZipBundleProviderKey') 'Build-HelloZipInstallers.ps1 must derive deterministic C1 identities via the shared helper.'
Assert-True ($buildInstallers -match 'ProductCode=\$productCode' -and $buildInstallers -match 'ProviderKey=\$providerKey') 'Build-HelloZipInstallers.ps1 must pass ProductCode and ProviderKey to WiX.'
Assert-True (Test-Path -LiteralPath (Join-Path $here 'New-PackageManifests.ps1') -PathType Leaf) 'Missing tools\New-PackageManifests.ps1 (C4).'
Assert-True (Test-Path -LiteralPath (Join-Path $here 'New-HelloZipSelfSignedCert.ps1') -PathType Leaf) 'Missing tools\New-HelloZipSelfSignedCert.ps1.'
$selfSignedText = Get-Content -LiteralPath (Join-Path $here 'New-HelloZipSelfSignedCert.ps1') -Raw -Encoding UTF8
Assert-True ($selfSignedText -notmatch 'Cert:\\CurrentUser\\Root|Cert:\\LocalMachine\\Root|Import-Certificate') 'New-HelloZipSelfSignedCert.ps1 must never auto-import into Trusted Root.'
Assert-True ($helloZipWxs -match 'MajorUpgrade') 'MSI must declare MajorUpgrade.'
Assert-True ($helloZipWxs -match 'AllowSameVersionUpgrades="yes"') 'MSI MajorUpgrade should allow same-version upgrades.'
Assert-True ($helloZipWxs -match 'Schedule="afterInstallExecute"') 'MSI MajorUpgrade should install new files before removing old ones.'
Assert-True ($helloZipWxs -match 'MSIRESTARTMANAGERCONTROL"\s+Value="Disable"') 'MSI must disable Restart Manager prompts for Explorer.'
Assert-True ($helloZipWxs -match 'WixUI_InstallDir') 'MSI must use WixUI_InstallDir so users can pick an install folder.'
Assert-True ($registryWxi -match 'shell\\\$\(var\.Version\)\\HelloZip\.ShellExtension\.dll') 'Registry.wxi must reference versioned shell\<version>\HelloZip.ShellExtension.dll.'
Assert-True ($registryWxi -match 'ContextMenuHandlers\\HelloZip') 'Registry.wxi must register the classic ContextMenuHandlers handler.'
Assert-True ($registryWxi -notmatch 'ExplorerCommandHandler') 'Registry.wxi must not register static ExplorerCommandHandler verbs (they flash on Windows 11).'
Assert-True ($registryWxi -notmatch 'HelloZip\.0[1-6]\.') 'Registry.wxi must not register top-level flat HelloZip verbs.'
Assert-True ($registryWxi -match 'open\\command".*--\s*&quot;%1&quot;') 'Registry.wxi open command must include -- separator before %1.'
foreach ($scope in @('\*', 'Directory')) {
    Assert-True ($registryWxi -match "Software\\Classes\\$scope\\shellex\\ContextMenuHandlers\\HelloZip") "Registry.wxi must register ContextMenuHandlers under $scope."
}
Assert-True ($registryWxi -notmatch 'Name="Icon"') 'Registry.wxi shell verbs must not set static Icon values so HideExplorerMenuIcons works.'

# ---- 3. Static contracts for packaging, MSI build and verification scripts ----
foreach ($scriptInfo in @(
    @{ Name = 'Package-HelloZip.ps1'; Text = $package },
    @{ Name = 'Verify-HelloZip.ps1'; Text = $verify }
)) {
    Assert-True ($scriptInfo.Text -match 'HelloZip\.Installer\.Common\.ps1') "$($scriptInfo.Name) must reference the shared helper module."
    Assert-True ($scriptInfo.Text -match '\.\s+\$commonModule') "$($scriptInfo.Name) must dot-source the shared helper module."
}

Assert-True ($package -match 'Directory\.Build\.props') 'Package version must be sourced from Directory.Build.props.'
Assert-True ($package -match 'Build-HelloZipInstallers\.ps1') 'Package script must invoke Build-HelloZipInstallers.ps1.'
Assert-True ($package -match 'Test-HelloZipRuntimePayloadPath') 'Package script must use the runtime payload whitelist.'
Assert-True ($package -match 'Assert-HelloZipPortableZip') 'Package script must self-check the produced portable ZIP.'
Assert-True ($package -match 'Add-Type -AssemblyName System\.IO\.Compression\s') 'Package script must explicitly load System.IO.Compression for PS5.1.'
Assert-True ($package -match 'Add-Type -AssemblyName System\.IO\.Compression\.FileSystem') 'Package script must load System.IO.Compression.FileSystem for PS5.1.'
Assert-True ($package -match 'Move-Item') 'Package script must atomically move the temporary ZIP into place.'
Assert-True ($package -match '\.sha256') 'Package script must write SHA-256 files.'
Assert-True ($package -match 'portable\.mode') 'Portable package must create portable.mode.'
Assert-True ($package -match 'SHA256SUMS\.txt') 'Package script must write the SHA256SUMS.txt summary.'
Assert-True ($package -match 'SIGNING\.txt') 'Package script must write the SIGNING.txt signing disclosure.'
Assert-True ($package -match 'CertificateThumbprint') 'Package script must support optional Authenticode signing via -CertificateThumbprint.'
Assert-True ($package -match 'SignTool') 'Package script must support -SignTool.'
Assert-True ($package -match 'TimestampServer') 'Package script must support -TimestampServer.'
Assert-True ($package -match 'manifest\.txt') 'Package script must generate the installer payload manifest.'
Assert-True ($package -match '--self-contained') 'Package script must publish a self-contained payload for the bundled-runtime installer variant.'
Assert-True ($package -match 'includedFrameworks') 'Package script must verify the self-contained variant really embeds the runtime.'
Assert-True ($package -match 'selfcontained') 'Package script must produce distinctly named self-contained installer artifacts.'
Assert-True ($installFlow -match 'SelfContained' -and $installFlow -match 'selfcontained') 'Test-InstallFlow.ps1 must cover the self-contained installer variant.'
Assert-True ($common -match 'burn detach') 'Shared signing helper must detach the Burn engine before signing.'
Assert-True ($common -match 'burn reattach') 'Shared signing helper must reattach the signed Burn engine before signing the bundle.'
$packageCode = [regex]::Replace($package, '(?s)<#.*?#>', '')
$packageCode = (($packageCode -split "`r?`n") | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
Assert-True ($packageCode -notmatch 'HelloZip-.*setup\.zip') 'Package script must not build retired setup.zip.'
foreach ($doc in @('PROVENANCE.md', 'NanaZip', 'BLAKE3', 'xxHash')) {
    Assert-True ($package -match [regex]::Escape($doc)) "Package script must require $doc."
}

Assert-True ($buildInstallers -match 'wix') 'Build-HelloZipInstallers.ps1 must invoke WiX.'
Assert-True ($buildInstallers -match "expectedWixVersion\s*=\s*'5\.0\.2'") 'Build-HelloZipInstallers.ps1 must pin WiX 5.0.2.'
Assert-True ($buildInstallers -match 'nupkg\.sha512') 'Build-HelloZipInstallers.ps1 must verify the WiX package hash.'
Assert-True ($buildInstallers -match '--version') 'Build-HelloZipInstallers.ps1 must verify the WiX version.'
$globalJsonPath = Join-Path $root 'global.json'
Assert-True (Test-Path -LiteralPath $globalJsonPath -PathType Leaf) 'global.json must pin the .NET SDK.'
$globalJson = Get-Content -LiteralPath $globalJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
Assert-True ($globalJson.sdk.version -match '^\d+\.\d+\.\d+$') 'global.json sdk.version must be a full SDK version.'
Assert-True (-not [string]::IsNullOrWhiteSpace($globalJson.sdk.rollForward)) 'global.json must declare an SDK rollForward policy.'
Assert-True ($verify -match 'HZ_PLATFORM_TOOLSET') 'Verify must allow overriding the MSVC PlatformToolset via HZ_PLATFORM_TOOLSET.'
Assert-True ($buildInstallers -match 'msi.*validate') 'Build-HelloZipInstallers.ps1 must run ICE validation.'
Assert-True ($buildInstallers -match 'burn.*extract') 'Build-HelloZipInstallers.ps1 must verify embedded MSI payload in Burn EXE.'
Assert-True ($buildInstallers -match 'HZPayloadCleanup') 'Build-HelloZipInstallers.ps1 must place cleanup elements in a dedicated component.'
Assert-True ($buildInstallers -match 'Install-HelloZip\\\.ps1') 'Build-HelloZipInstallers.ps1 must reject retired script installers in payload.'
Assert-True ($installFlow -match 'msiexec\.exe') 'Test-InstallFlow.ps1 must exercise msiexec install/uninstall.'
Assert-True ($installFlow -match '/qn') 'Test-InstallFlow.ps1 must run MSI silently.'
Assert-True ($installFlow -match 'ContextMenuHandlers') 'Test-InstallFlow.ps1 must verify Shell extension registration.'
Assert-True ($installFlow -match 'InprocServer32') 'Test-InstallFlow.ps1 must verify CLSID InprocServer32 registration.'
Assert-True ($installFlow -match 'SHA256SUMS\.txt') 'Test-InstallFlow.ps1 must verify SHA256SUMS.txt.'
Assert-True ($installFlow -match 'SkipBurn') 'Test-InstallFlow.ps1 must allow skipping the Burn install/uninstall portion.'
Assert-True ($installFlow -match 'InstallDir') 'Test-InstallFlow.ps1 must verify InstallerState\InstallDir.'
Assert-True ($installFlow -match 'function Invoke-BurnUninstall') 'Test-InstallFlow.ps1 must centralize Burn uninstall verification in Invoke-BurnUninstall.'
Assert-True ($installFlow.Contains('Invoke-BurnUninstall -SetupPath $setupPath -MsiPath $msiPath')) 'Main Burn uninstall flow must use the strict uninstall verification helper.'
Assert-True ($installFlow.Contains('Invoke-BurnUninstall -SetupPath $selfSetupPath -MsiPath $selfMsiPath')) 'Self-contained Burn uninstall flow must use the strict uninstall verification helper.'
Assert-True ($installFlow.Contains('$code -eq 0 -and -not $installedAfterBurn')) 'Burn uninstall may pass only when its own exit code is 0 AND the product is actually uninstalled.'
Assert-True ($installFlow.Contains('Assert-True $false "$Label FAILED: $problem; $finalState$extra"')) 'A Burn uninstall error (non-zero exit or still installed) must be recorded as a test failure.'
Assert-True ($installFlow.Contains('cleanup cannot turn this failure into a pass')) 'msiexec /x fallback must be documented as cleanup only, never as a substitute for Burn success.'
Assert-True ($installFlow -notmatch 'falling back to msiexec /x') 'Burn uninstall must not silently degrade to msiexec /x and still report PASS.'
Assert-True ($installFlow -match 'refuses to modify an existing installation') 'Existing-install preflight refusal must be preserved.'
Assert-True ($installFlow.Contains('if (-not $script:Installed) { return }')) 'Exit cleanup must never uninstall installation state not confirmed by this run.'
Assert-True ($installFlow.Contains("if (`$MyInvocation.InvocationName -eq '.') { return }")) 'Test-InstallFlow.ps1 must be dot-sourceable for offline tests without running a real install flow.'
Assert-True (Test-Path -LiteralPath (Join-Path $here 'Test-InstallFlowOffline.ps1') -PathType Leaf) 'Missing offline safety test for Test-InstallFlow.ps1.'
Assert-True ($verify -notmatch 'Test-InstallFlow\.ps1') 'Verify must not run Test-InstallFlow.ps1 in the default gate.'

Assert-True ($verify -match '--data-dir') 'Verify must pass an explicit isolated --data-dir to the WPF self-test.'
Assert-True ($verify -match 'Invoke-LoggedBuild') 'Verify must inspect build logs for warnings.'
Assert-True ($verify -match 'Get-PeMachine') 'Verify must assert x64 PE architecture.'
Assert-True ($verify -match 'HelloZip\.Tests') 'Verify must run HelloZip.Tests.'
Assert-True ($verify -match 'Invoke-TestSuite') 'Verify must use Invoke-TestSuite.'
Assert-True ($verify -match '\$Clean' -and $verify -match '\$NoIncremental') 'Verify must expose -Clean and -NoIncremental.'
Assert-True ($verify -match 'BuildMode') 'Verify logs must record incremental versus full rebuild mode.'
Assert-True ($verify -match 'Test-InstallerScripts\.ps1') 'Verify must invoke Test-InstallerScripts.ps1.'
Assert-True ($verify -notmatch 'Release x64 build') 'Verify build labels must not hard-code Release.'
Assert-True ($verify -match '\$Configuration x64 build') 'Verify build labels must interpolate $Configuration.'
Assert-True ($verify -match '7z-official\.dll') 'Verify must require engine\7z-official.dll.'
Assert-True ($verify -match '500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e') 'Verify must pin the official 26.06 7z.dll SHA-256.'
Assert-True ($verify -match '73af2700392aa92bc9342ae63844dfeed157d8d68bd356326a9bddb5e9e312d7') 'Verify must pin the official 26.06 7z.sfx SHA-256.'
Assert-True ($verify -match '0aee2fc9478ca520068fc758d6b21854fd9993034a045364a8991e068080706c') 'Verify must pin the official 26.06 7zCon.sfx SHA-256.'
Assert-True ($package -match '73af2700392aa92bc9342ae63844dfeed157d8d68bd356326a9bddb5e9e312d7') 'Package script must pin the official 26.06 7z.sfx SHA-256.'
Assert-True ($package -match 'engine\\7z\.sfx' -and $package -match 'engine\\7zCon\.sfx') 'Package script must stage bundled 7z.sfx/7zCon.sfx.'
Assert-True ($buildInstallers -match 'engine\\7z\.sfx' -and $buildInstallers -match 'engine\\7zCon\.sfx') 'Installer builder must require bundled SFX stubs.'
Assert-True ($package -match '7z-official\.dll') 'Package script must require the official backend.'
Assert-True ($buildInstallers -match '7z-official\.dll') 'Installer builder must require the official backend.'
Assert-True ($verify -match 'HelloZip\.Cli\\HelloZip\.Cli\.csproj') 'Verify must build the standalone CLI project.'
Assert-True ($verify -match 'presentationframework|PresentationFramework') 'Verify must check hz.deps.json for WPF references.'
Assert-True ($verify -match 'HelloZip\.Cli\.Tests') 'Verify must build and run HelloZip.Cli.Tests.'
Assert-True ($verify -match 'hz\.deps\.json') 'Verify must require hz.deps.json.'
Assert-True ($package -match 'hz\.exe') 'Package script must require and stage hz.exe.'
Assert-True ($buildInstallers -match 'hz\.exe') 'Installer builder must require hz.exe.'
Assert-True ($verify -match 'HelloZip\.Worker\\HelloZip\.Worker\.csproj') 'Verify must build HelloZip.Worker.'
Assert-True ($verify -match 'HelloZip\.Worker\.deps\.json') 'Verify must require and check HelloZip.Worker.deps.json.'
    Assert-True ($verify -match 'MinimumPassed 148') 'Verify must require both in-process and worker engine suites plus all path-safety/compatibility regressions (148 passes).'
Assert-True ($verify -match 'MinimumPassed 61') 'Verify must require all core unit tests (61 passes).'
Assert-True ($verify -match 'MinimumPassed 78') 'Verify must require all app-level tests plus the architecture/pin drift guards and audit regressions (78 passes).'
Assert-True ($verify -match 'MinimumPassed 22') 'Verify must require all CLI black-box tests (22 passes).'
Assert-True ($verify -match '\$copyHash -ne \$pin\.Hash') 'Verify must compare staged backend copies against the pinned SHA-256 values.'
Assert-True ($verify -match '\$engineCopyHash -ne \$engineHash') 'Verify must compare staged native engine copies against the fresh build.'
Assert-True ($package -match 'Assert-HelloZipPinnedEngineFiles') 'Package script must verify staged backend SHA-256 values before packaging.'
Assert-True ($package -match 'HelloZip\.Worker\.exe') 'Package script must require and stage HelloZip.Worker.exe.'
Assert-True ($buildInstallers -match 'HelloZip\.Worker\.exe') 'Installer builder must require HelloZip.Worker.exe.'

# Fuzz tooling contracts: t/x/l modes, encrypted-seed password, enforced extraction limits,
# JSON validation for list mode, and nightly CI coverage of t, l and x modes.
$fuzzScriptPath = Join-Path $here 'fuzz_archives.py'
Assert-True (Test-Path -LiteralPath $fuzzScriptPath -PathType Leaf) 'Missing tools\fuzz_archives.py.'
$fuzzScript = Get-Content -LiteralPath $fuzzScriptPath -Raw -Encoding UTF8
Assert-True ($fuzzScript -match '"--mode"') 'fuzz_archives.py must expose --mode.'
Assert-True ($fuzzScript -match 'choices=\("t", "x", "l"\)') 'fuzz_archives.py --mode must accept t, x and l.'
Assert-True ($fuzzScript -match 'HZ_FUZZ_PASSWORD') 'fuzz_archives.py must support HZ_FUZZ_PASSWORD for encrypted seeds.'
Assert-True ($fuzzScript -match 'HZ_FUZZ_MAX_EXTRACT_BYTES' -and $fuzzScript -match 'HZ_FUZZ_MAX_EXTRACT_FILES') 'fuzz_archives.py must enforce extraction size/file limits.'
Assert-True ($fuzzScript -match 'HZ_FUZZ_TIMEOUT') 'fuzz_archives.py must enforce a per-case timeout.'
Assert-True ($fuzzScript -match 'TerminateJobObject') 'fuzz_archives.py must terminate the whole process tree via a Job Object when a limit fires.'
Assert-True ($fuzzScript -match 'json\.loads') 'fuzz_archives.py list mode must validate JSON output.'
$workflowPath = Join-Path $root '.github\workflows\verify.yml'
Assert-True (Test-Path -LiteralPath $workflowPath -PathType Leaf) 'Missing .github\workflows\verify.yml.'
$workflowText = Get-Content -LiteralPath $workflowPath -Raw -Encoding UTF8
Assert-True ($workflowText -match 'fuzz_archives\.py --mode t') 'Nightly CI must run fuzz mode t.'
Assert-True ($workflowText -match 'fuzz_archives\.py --mode l') 'Nightly CI must run fuzz mode l.'
Assert-True ($workflowText -match 'fuzz_archives\.py --mode x') 'Nightly CI must run fuzz mode x.'

# Q4 static analysis / Q3 baseline / Q6 reproducible build contracts.
$editorConfigPath = Join-Path $root '.editorconfig'
Assert-True (Test-Path -LiteralPath $editorConfigPath -PathType Leaf) 'Missing .editorconfig for analyzer policy.'
$editorConfigText = Get-Content -LiteralPath $editorConfigPath -Raw -Encoding UTF8
foreach ($rule in @('CA2000', 'CA2213', 'CA1001', 'CA5392')) {
    Assert-True ($editorConfigText -match ("dotnet_diagnostic\." + $rule + "\.severity\s*=\s*warning")) "EditorConfig must explicitly enable $rule."
}
$buildPropsText = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8
Assert-True ($buildPropsText -match 'EnableNETAnalyzers[^>]*>true<') 'Directory.Build.props must enable .NET analyzers.'
Assert-True ($buildPropsText -match 'AnalysisLevel[^>]*>latest-recommended<') 'Directory.Build.props must pin AnalysisLevel=latest-recommended.'
Assert-True ($buildPropsText -match 'Deterministic>true<') 'Directory.Build.props must keep Deterministic=true.'
Assert-True (Test-Path -LiteralPath (Join-Path $root 'docs\STATIC_ANALYSIS.md') -PathType Leaf) 'Missing docs\STATIC_ANALYSIS.md.'
Assert-True (Test-Path -LiteralPath (Join-Path $root 'docs\PERFORMANCE.md') -PathType Leaf) 'Missing docs\PERFORMANCE.md.'
$measureScript = Get-Content -LiteralPath (Join-Path $here 'Measure-Baseline.ps1') -Raw -Encoding UTF8
Assert-True ($measureScript -match 'HelloZip\.Worker') 'Measure-Baseline.ps1 must sample the Worker process.'
Assert-True ($measureScript -match 'PeakWorkingSet64') 'Measure-Baseline.ps1 must record Worker peak working set.'
Assert-True ($measureScript -match 'large-7z-create' -and $measureScript -match 'small-7z-extract' -and $measureScript -match 'deep-7z-create') 'Measure-Baseline.ps1 must cover large/small/deep cases.'
Assert-True ($verify -notmatch 'Measure-Baseline\.ps1') 'Verify must not run Measure-Baseline.ps1 in the default gate.'
$reproScript = Get-Content -LiteralPath (Join-Path $here 'Test-ReproducibleBuild.ps1') -Raw -Encoding UTF8
Assert-True ($reproScript -match 'Get-FileHash') 'Test-ReproducibleBuild.ps1 must compare SHA-256 hashes.'
Assert-True ($reproScript -match 'Invoke-CleanBuild') 'Test-ReproducibleBuild.ps1 must perform two clean builds.'
Assert-True ($verify -notmatch 'Test-ReproducibleBuild\.ps1') 'Verify must not run Test-ReproducibleBuild.ps1 in the default gate.'
$engineProjText = Get-Content -LiteralPath (Join-Path $root 'src\HelloZip.Engine\HelloZip.Engine.vcxproj') -Raw -Encoding UTF8
$shellProjText = Get-Content -LiteralPath (Join-Path $root 'src\HelloZip.ShellExtension\HelloZip.ShellExtension.vcxproj') -Raw -Encoding UTF8
Assert-True ($engineProjText -match '/Brepro') 'HelloZip.Engine.vcxproj must enable /Brepro.'
Assert-True ($shellProjText -match '/Brepro') 'HelloZip.ShellExtension.vcxproj must enable /Brepro.'
Assert-True ($package -match 'LastWriteTime') 'Package script must pin portable ZIP entry timestamps.'
Assert-True ($package -match 'EntryName') 'Package script must sort portable ZIP entries deterministically.'

# ---- 3a. REL-03: one signable payload list and explicit signing stages ----
foreach ($fn in @('Resolve-HelloZipSignTool', 'Invoke-HelloZipSignFiles', 'Assert-HelloZipSignedFile',
    'Invoke-HelloZipSignBurnBundle', 'Get-HelloZipSignablePayloadFiles', 'Invoke-HelloZipSignPayload')) {
    Assert-True ($common -match ('function ' + [regex]::Escape($fn))) "HelloZip.Installer.Common.ps1 must define $fn."
}
foreach ($relative in @('HelloZip.exe', 'HelloZip.dll', 'HelloZip.Core.dll', 'hz.exe', 'hz.dll',
    'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'engine\HelloZip.Engine.dll')) {
    Assert-True ($common.Contains("'$relative'")) "Signable payload list must include $relative."
}
Assert-True ($common.Contains('HelloZip.ShellExtension.dll')) 'Signable payload list must include the shell extension DLL.'
Assert-True ($common -match 'shell\\\$Version\\HelloZip\.ShellExtension\.dll|"shell\\\$Version\\HelloZip\.ShellExtension\.dll"') 'Signable payload list must include the versioned shell\<version>\HelloZip.ShellExtension.dll when present.'
Assert-True ($package -notmatch 'Invoke-HelloZipSignFiles') 'Package must not sign ad-hoc file lists; it must use the shared payload helper.'
Assert-True ($package -notmatch 'Invoke-HelloZipSignBurnBundle') 'Burn signing must live in Build-HelloZipInstallers so the already-signed MSI is embedded in the signed Setup.'
$payloadSignCalls = [regex]::Matches($package, 'Invoke-HelloZipSignPayload\s+-PayloadDirectory\s+\$(portableStaging|installerStaging|selfContainedStaging)')
Assert-True ($payloadSignCalls.Count -eq 3) 'Package must sign portable, framework installer and self-contained staging through Invoke-HelloZipSignPayload.'
$portableSignIdx = $package.IndexOf('Invoke-HelloZipSignPayload -PayloadDirectory $portableStaging')
$portableZipIdx = $package.IndexOf('Write-HelloZipPortablePackage -StagingDirectory $portableStaging')
Assert-True ($portableSignIdx -ge 0 -and $portableSignIdx -lt $portableZipIdx) 'Portable staging must be signed before the ZIP is written.'
$frameworkSignIdx = $package.IndexOf('Invoke-HelloZipSignPayload -PayloadDirectory $installerStaging')
$frameworkManifestIdx = $package.IndexOf('Write-HelloZipPayloadManifest -PayloadDirectory $installerStaging')
Assert-True ($frameworkSignIdx -ge 0 -and $frameworkSignIdx -lt $frameworkManifestIdx) 'Framework installer staging must be signed before its manifest is written.'
$selfSignIdx = $package.IndexOf('Invoke-HelloZipSignPayload -PayloadDirectory $selfContainedStaging')
$selfManifestIdx = $package.IndexOf('Write-HelloZipPayloadManifest -PayloadDirectory $selfContainedStaging')
Assert-True ($selfSignIdx -ge 0 -and $selfSignIdx -lt $selfManifestIdx) 'Self-contained staging must be signed before its manifest is written.'
Assert-True ($package -match '\$frameworkBuildArgs\.CertificateThumbprint' -and $package -match '\$selfContainedBuildArgs\.CertificateThumbprint') 'Package must pass signing parameters to Build-HelloZipInstallers for both variants.'
Assert-True ($package -match 'Assert-HelloZipSignedFile -Path \$signedArtifact -Thumbprint \$CertificateThumbprint') 'Package must verify (never re-sign) the MSI/Setup signatures produced by Build-HelloZipInstallers.'
foreach ($phrase in @('Signed installer containers:', 'Signed project binaries in the portable ZIP',
    'Signed project binaries in the framework-dependent MSI payload', 'Signed project binaries in the self-contained MSI payload',
    'NOT signed by this certificate', 'engine\HelloZip.Codecs.dll', 'engine\7z-official.dll', 'engine\7z.sfx', 'engine\7zCon.sfx',
    'bundled .NET runtime files', 'Authenticode signing status: UNSIGNED', 'Authenticode signing status: SIGNED',
    'IncludeSourceRevisionInInformationalVersion=false', 'working tree $buildSourceState')) {
    Assert-True ($package.Contains($phrase)) "SIGNING.txt disclosure must include: $phrase"
}
Assert-True ($buildInstallers -match '\[string\]\$CertificateThumbprint' -and $buildInstallers -match '\[string\]\$SignTool' -and $buildInstallers -match '\[string\]\$TimestampServer') 'Build-HelloZipInstallers.ps1 must accept optional signing parameters.'
Assert-True ($buildInstallers -match 'Resolve-HelloZipSignTool -Requested \$SignTool') 'Build-HelloZipInstallers.ps1 must resolve the sign tool through the shared helper.'
foreach ($extensionHash in @(
    '5ce7f958b6a2b57bcb98c19615c5a3da46976a6e78a6af055fdef99e9e9e8f06',
    'e1cb1545c9d31ca9cd9a43ebcea0e88266b40ebb48230869990914038dff4c1e',
    'e542eec71f8e97a3d355b7ac050cafff0822fc8d20ddeabf55c5c40c1e961827')) {
    Assert-True ($buildInstallers.Contains($extensionHash)) "Build-HelloZipInstallers.ps1 must pin WiX extension assembly SHA-256 $extensionHash."
}
$msiSignIdx = $buildInstallers.IndexOf('Invoke-HelloZipSignFiles -Files @($tempMsi)')
$bundleBuildIdx = $buildInstallers.IndexOf('EXE bundle build')
Assert-True ($msiSignIdx -gt 0 -and $msiSignIdx -lt $bundleBuildIdx) 'Build-HelloZipInstallers.ps1 must sign the temporary MSI before building the Burn bundle from it.'
$burnExtractIdx = $buildInstallers.IndexOf('EXE bundle extract self-check')
$burnSignIdx = $buildInstallers.IndexOf('Invoke-HelloZipSignBurnBundle -BundlePath $tempExe')
$exeHashIdx = $buildInstallers.IndexOf('$exeHash = (Get-FileHash -LiteralPath $tempExe')
Assert-True ($burnExtractIdx -gt 0 -and $burnExtractIdx -lt $burnSignIdx -and $burnSignIdx -lt $exeHashIdx) 'Build-HelloZipInstallers.ps1 must verify the embedded MSI, then sign the Setup EXE, then hash the final bytes.'
Assert-True ($buildInstallers.Contains('MsiPath=$tempMsi')) 'The Burn bundle must embed the (signed) temporary MSI.'
Assert-True ($buildInstallers -match 'Assert-HelloZipSignedFile -Path \$tempExe -Thumbprint \$CertificateThumbprint') 'Build-HelloZipInstallers.ps1 must verify the Setup EXE signature.'
Assert-True ($buildInstallers.Contains('Signed EXE bundle does not contain the exact signed MSI payload.')) 'Build-HelloZipInstallers.ps1 must re-extract the signed Setup EXE and prove it still embeds the exact signed MSI.'

# Strict Authenticode verification: Valid is required by default; only an explicit test-certificate
# switch may accept NotTrusted/UnknownError, and it must be propagated through every signing helper.
Assert-True ($common -match '\[switch\]\$AllowUntrustedTestCertificate') 'Signing helpers must expose an explicit test-certificate switch.'
Assert-True ($common.Contains("if (`$signature.Status -eq 'Valid') {")) 'A Valid Authenticode status must be accepted as the normal success path.'
Assert-True ($common.Contains('if (-not $AllowUntrustedTestCertificate)')) 'Non-Valid signatures must fail by default.'
Assert-True ($common.Contains("`$signature.Status -notin @('NotTrusted', 'UnknownError')")) 'The test-certificate switch may accept only NotTrusted/UnknownError (never HashMismatch/Expired/etc.).'
Assert-True ($common.Contains('Self-signed test certificates require the explicit -AllowUntrustedTestCertificate switch')) 'Default non-Valid failure must explain the explicit test-certificate opt-in.'
Assert-True ($common -notmatch 'expected for a self-signed test certificate') 'The old warning-only acceptance of non-Valid signatures must be removed.'
Assert-True ($common.Contains('Invoke-HelloZipSignFiles -Files @($enginePath) -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate')) 'Burn engine signing must propagate the test-certificate switch.'
Assert-True ($common.Contains('Invoke-HelloZipSignFiles -Files @($BundlePath) -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate')) 'Bundle signing must propagate the test-certificate switch.'
Assert-True ($common.Contains('Invoke-HelloZipSignFiles -Files $files -SignToolPath $SignToolPath -Thumbprint $Thumbprint -Timestamp $Timestamp -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate')) 'Payload signing must propagate the test-certificate switch.'
Assert-True ($package -match '\[switch\]\$AllowUntrustedTestCertificate') 'Package-HelloZip.ps1 must expose -AllowUntrustedTestCertificate explicitly.'
Assert-True ($buildInstallers -match '\[switch\]\$AllowUntrustedTestCertificate') 'Build-HelloZipInstallers.ps1 must expose -AllowUntrustedTestCertificate explicitly.'
Assert-True ($package.Contains('-AllowUntrustedTestCertificate requires -CertificateThumbprint') -and $buildInstallers.Contains('-AllowUntrustedTestCertificate requires -CertificateThumbprint')) 'The test-certificate switch must be rejected when signing is not enabled.'
$allowTestCertPasses = [regex]::Matches($package, 'AllowUntrustedTestCertificate:\$AllowUntrustedTestCertificate').Count
Assert-True ($allowTestCertPasses -ge 4) 'Package must pass the test-certificate switch to all three payload signing calls and final artifact verification.'
Assert-True ($package.Contains('$frameworkBuildArgs.AllowUntrustedTestCertificate = $true') -and $package.Contains('$selfContainedBuildArgs.AllowUntrustedTestCertificate = $true')) 'Package must pass the test-certificate switch to Build-HelloZipInstallers for both variants.'
Assert-True ($buildInstallers.Contains('Invoke-HelloZipSignFiles -Files @($tempMsi) -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate')) 'Build-HelloZipInstallers.ps1 must pass the test-certificate switch when signing the temp MSI.'
Assert-True ($buildInstallers.Contains('Invoke-HelloZipSignBurnBundle -BundlePath $tempExe -WixPath $WixPath -SignToolPath $signToolPath -Thumbprint $CertificateThumbprint -Timestamp $TimestampServer -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate')) 'Build-HelloZipInstallers.ps1 must pass the test-certificate switch when signing the Burn bundle.'
Assert-True ($buildInstallers.Contains('Assert-HelloZipSignedFile -Path $tempExe -Thumbprint $CertificateThumbprint -AllowUntrustedTestCertificate:$AllowUntrustedTestCertificate')) 'Build-HelloZipInstallers.ps1 must pass the test-certificate switch to the final Setup verification.'
Assert-True ($package.Contains('SIGNED WITH UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE')) 'SIGNING.txt must label test-certificate artifacts as UNTRUSTED / NOT FOR RELEASE.'
Assert-True ($package.Contains('CERTIFICATE TRUST: UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE')) 'SIGNING.txt must contain the explicit untrusted test-certificate trust disclosure.'
Assert-True ($package.Contains('Certificate trust: every verified signature had Authenticode Status=Valid')) 'Normal SIGNING.txt must record that every signature had Status=Valid.'
Assert-True ($package.Contains('Re-run with a trusted release certificate and WITHOUT -AllowUntrustedTestCertificate')) 'Test-certificate SIGNING.txt must forbid normal release use.'

# Package failure atomicity: a failure inside the outer try rolls back only the known
# current-version outputs (never sources or other versions), then rethrows.
$producedIdx = $package.IndexOf('$producedArtifacts = @(')
$outerTryIdx = $package.IndexOf("`ntry {")
Assert-True ($producedIdx -gt 0 -and $outerTryIdx -gt 0 -and $producedIdx -lt $outerTryIdx) 'Current-version rollback output list must be defined before the outer packaging try block.'
foreach ($rollbackEntry in @(
    '$zipPath, $hashPath',
    '$producedMsiPath, "$producedMsiPath.sha256"',
    '$producedSetupPath, "$producedSetupPath.sha256"',
    '$producedSelfMsiPath, "$producedSelfMsiPath.sha256"',
    '$producedSelfSetupPath, "$producedSelfSetupPath.sha256"',
    '$producedManifestPath, $producedSelfManifestPath',
    '$producedSumsPath, $producedSigningNotePath')) {
    Assert-True ($package.Contains($rollbackEntry)) "Package rollback list must include $rollbackEntry."
}
Assert-True ($package.Contains('foreach ($artifactPath in @($producedArtifacts))')) 'Package must iterate only the explicit current-version rollback list on failure.'
Assert-True ($package.Contains('Remove-Item -LiteralPath $artifactPath -Force -ErrorAction Stop')) 'Package failure cleanup must delete only the known current-version output files.'
Assert-True ($package.Contains('Packaging failed; removed current-version package outputs')) 'Package must disclose rollback of current-version outputs after failure.'
$rollbackCatchIdx = $package.IndexOf('# Failure atomicity')
$rollbackFinallyIdx = $package.LastIndexOf('} finally {')
Assert-True ($rollbackCatchIdx -gt $outerTryIdx -and $rollbackCatchIdx -lt $rollbackFinallyIdx) 'Package must catch failures after the outer try and before the staging-only finally.'
$rollbackForeachIdx = $package.IndexOf('foreach ($artifactPath in @($producedArtifacts))', $rollbackCatchIdx)
Assert-True ($rollbackForeachIdx -gt $rollbackCatchIdx -and $rollbackForeachIdx -lt $rollbackFinallyIdx) 'Current-version rollback must run inside the outer catch, before staging cleanup.'

# ShellExtension lpVerb==NULL regression must always run in an isolated directory, never
# be skipped (or launch a real app) just because the normal output folder has HelloZip.exe.
$shellExtTestsPath = Join-Path $root 'tests\HelloZip.ShellExtension.Tests\Program.cs'
$shellExtTests = Get-Content -LiteralPath $shellExtTestsPath -Raw -Encoding UTF8
Assert-True ($shellExtTests -notmatch 'if \(!File\.Exists\(Path\.Combine\(_dllDirectory, "HelloZip\.exe"\)\)\)') 'ShellExtension lpVerb==NULL regression must not be conditionally skipped based on the normal DLL directory.'
Assert-True ($shellExtTests.Contains('"HelloZip.ShellExt.Invoke."')) 'ShellExtension lpVerb==NULL regression must load an isolated copy from a fresh temp root.'
Assert-True ($shellExtTests.Contains('isolatedSession.InvokeVerb(IntPtr.Zero)')) 'ShellExtension lpVerb==NULL regression must invoke command offset 0 on the isolated DLL.'
Assert-True ($shellExtTests.Contains('unchecked((int)0x80070002)')) 'ShellExtension lpVerb==NULL regression must assert ERROR_FILE_NOT_FOUND (0x80070002) from the accepted launch attempt.'
Assert-True ($shellExtTests.Contains('the isolated invoke fixture must not provide a sibling or versioned-parent HelloZip.exe')) 'Isolated invoke fixture must prove no HelloZip.exe is visible at either lookup location.'

# ---- 3b. Version facts: Directory.Build.props is the single source ----
Assert-True ($currentVersion -match '^\d+\.\d+\.\d+$') "Directory.Build.props Version must be a three-part numeric version (found '$currentVersion')."
foreach ($propName in @('VersionPrefix', 'AssemblyVersion', 'FileVersion', 'InformationalVersion')) {
    $expectedValue = if ($propName -in @('AssemblyVersion', 'FileVersion')) { "$currentVersion.0" } else { $currentVersion }
    $actualValue = [string]$versionProps.Project.PropertyGroup.$propName
    Assert-True ($actualValue -eq $expectedValue) "Directory.Build.props $propName '$actualValue' must equal '$expectedValue' (single version source)."
}
Assert-True ($buildPropsText -match '<IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>') 'Directory.Build.props must disable the automatic +<source revision> ProductVersion suffix.'
Assert-True ($package -match '\$productVersion -ne \$Version' -and $package -match '\$cliProductVersion -ne \$Version') 'Package must require ProductVersion to equal the package version exactly (no stale/old source revision suffix).'
Assert-True ($package -match 'Working tree has uncommitted changes' -and $package -match 'NOT a release build') 'Package must warn that a dirty working tree is not a release build.'
$readmeZh = Get-Content -LiteralPath (Join-Path $root 'README.md') -Raw -Encoding UTF8
$readmeEn = Get-Content -LiteralPath (Join-Path $root 'README.en.md') -Raw -Encoding UTF8
$changelogText = Get-Content -LiteralPath (Join-Path $root 'CHANGELOG.md') -Raw -Encoding UTF8
$releaseRecordPath = Join-Path $root "docs\RELEASE_RECORD_$currentVersion.md"
$zhCurrentVersionLabel = -join ([char[]]@(0x5F53, 0x524D, 0x7248, 0x672C, 0x53F7, 0x4E3A))
$zhNetworkWord = -join ([char[]]@(0x8054, 0x7F51))
Assert-True ($readmeZh.Contains("$zhCurrentVersionLabel ``$currentVersion``")) "README.md must state the current version '$currentVersion'."
Assert-True ($readmeEn.Contains("The current version is ``$currentVersion``")) "README.en.md must state the current version '$currentVersion'."
foreach ($artifactName in @(
    "HelloZip-$currentVersion-x64-portable.zip", "HelloZip-$currentVersion-x64.msi", "HelloZip-$currentVersion-x64-setup.exe",
    "HelloZip-$currentVersion-x64-selfcontained.msi", "HelloZip-$currentVersion-x64-selfcontained-setup.exe",
    "HelloZip-$currentVersion-x64-manifest.txt", "HelloZip-$currentVersion-x64-selfcontained-manifest.txt")) {
    Assert-True ($readmeZh.Contains($artifactName)) "README.md must list the current artifact $artifactName."
    Assert-True ($readmeEn.Contains($artifactName)) "README.en.md must list the current artifact $artifactName."
}
Assert-True ($readmeZh.Contains("v$currentVersion") -and $readmeEn.Contains("v$currentVersion")) "README files must reference the current release tag v$currentVersion."
Assert-True (-not $readmeZh.Contains('v0.1.0') -and -not $readmeEn.Contains('v0.1.0')) 'README files must not tell maintainers to publish/tag the retired v0.1.0 release.'
Assert-True ($changelogText -match ('(?m)^## ' + [regex]::Escape($currentVersion) + ' \(')) "CHANGELOG.md must have a top-level section for $currentVersion."
Assert-True ($changelogText.Contains("docs/RELEASE_RECORD_$currentVersion.md")) "CHANGELOG.md must reference docs/RELEASE_RECORD_$currentVersion.md."
Assert-True (Test-Path -LiteralPath $releaseRecordPath -PathType Leaf) "Missing docs/RELEASE_RECORD_$currentVersion.md."
Assert-True ($helloZipWxs -match 'Version="\$\(var\.Version\)"') 'HelloZip.wxs must take its ProductVersion from $(var.Version), not a literal.'
Assert-True ($bundleWxs -match 'Version="\$\(var\.Version\)"') 'Bundle.wxs must take its BundleVersion from $(var.Version), not a literal.'

# ---- 3c. DOC-03 and REL-06: fuzz cleanup, WiX bootstrap docs, and CI packaging job ----
Assert-True ($fuzzScript -match 'HZ_FUZZ_KEEP') 'fuzz_archives.py must document/support HZ_FUZZ_KEEP=1 for debugging.'
Assert-True ($fuzzScript -match 'keep_base = os\.environ\.get\("HZ_FUZZ_KEEP"\) == "1"') 'fuzz_archives.py must default to deleting its temporary root.'
Assert-True ($fuzzScript -match 'remove_tree\(BASE\)') 'fuzz_archives.py must remove its temporary root on the default path.'
Assert-True ($fuzzScript -match 'KEEP_BASE=') 'fuzz_archives.py must report the kept root only when HZ_FUZZ_KEEP=1.'
Assert-True ($fuzzScript -match 'exit_code = 0' -and $fuzzScript -match 'return exit_code') 'fuzz_archives.py must compute its exit code in a variable so cleanup can override it.'
Assert-True ($fuzzScript -match '(?s)ERROR: could not fully remove fuzz temp root.*?exit_code = 1') 'fuzz_archives.py must turn a failed default temp-root cleanup into exit code 1.'
foreach ($docName in @('README.md', 'README.en.md', 'docs\RELEASING.md')) {
    $docText = Get-Content -LiteralPath (Join-Path $root $docName) -Raw -Encoding UTF8
    Assert-True ($docText.Contains('dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2')) "$docName must give the copyable WiX 5.0.2 install command."
    Assert-True ($docText.Contains('extension add WixToolset.UI.wixext/5.0.2')) "$docName must give the UI extension add command (version 5.0.2)."
    Assert-True ($docText.Contains('extension add WixToolset.Netfx.wixext/5.0.2')) "$docName must give the Netfx extension add command (version 5.0.2)."
    Assert-True ($docText.Contains('extension add WixToolset.BootstrapperApplications.wixext/5.0.2')) "$docName must give the BootstrapperApplications extension add command (version 5.0.2)."
    Assert-True ($docText.Contains('network access') -or $docText.Contains($zhNetworkWord)) "$docName must state that installing the tool/extensions needs network access."
}
Assert-True ($workflowText -match '(?m)^\s*package:\s*$') 'CI workflow must define a package job that actually builds/validates installers.'
$packageJobStart = $workflowText.IndexOf("`n  package:")
Assert-True ($packageJobStart -ge 0) 'CI workflow package job must be a top-level job under jobs:.'
$packageJobText = $workflowText.Substring($packageJobStart)
Assert-True ($packageJobText -match 'Package-HelloZip\.ps1 -Clean') 'CI package job must run Package-HelloZip.ps1 -Clean (actual MSI/Burn build and checks).'
Assert-True ($packageJobText -match 'dotnet tool install --tool-path tools\\\.tools\\wix wix --version 5\.0\.2') 'CI package job must install the pinned WiX toolset.'
Assert-True ($packageJobText -match 'extension add WixToolset\.UI\.wixext/5\.0\.2' -and $packageJobText -match 'extension add WixToolset\.Netfx\.wixext/5\.0\.2' -and $packageJobText -match 'extension add WixToolset\.BootstrapperApplications\.wixext/5\.0\.2') 'CI package job must add the pinned WiX extensions.'
Assert-True ($packageJobText -match 'artifacts/package') 'CI package job must upload the produced package artifacts.'

# GitHub Actions supply-chain pinning (all jobs, every action) and weekly Dependabot updates.
# Do not hardcode specific commit SHAs or version numbers here so Dependabot pin-bump PRs
# continue to pass while every uses: stays strictly pinned to a 40-char SHA + version comment.
$usesLines = @([regex]::Matches($workflowText, '(?m)^\s*uses:\s*([^\r\n]+)') | ForEach-Object { $_.Groups[1].Value.Trim() })
Assert-True ($usesLines.Count -ge 10) "Workflow should reference the pinned actions in all jobs (found $($usesLines.Count))."
foreach ($usesLine in $usesLines) {
    Assert-True ($usesLine -match '^([A-Za-z0-9._-]+/[A-Za-z0-9._-]+@[0-9a-f]{40})\s+#\s*v\d+\.\d+\.\d+\b') "Every workflow uses: must be pinned to a full 40-character commit SHA with a '# vX.Y.Z' comment (found '$usesLine')."
}
Assert-True ($workflowText -match "python-version:\s*'3\.13'") "Workflow setup-python must pin a concrete Python version ('3.13')."
Assert-True ($workflowText -notmatch "python-version:\s*'3\.x'") 'Workflow must not use the moving 3.x Python version.'
$dependabotPath = Join-Path $root '.github\dependabot.yml'
Assert-True (Test-Path -LiteralPath $dependabotPath -PathType Leaf) 'Missing .github\dependabot.yml for weekly GitHub Actions pin updates.'
$dependabotText = Get-Content -LiteralPath $dependabotPath -Raw -Encoding UTF8
Assert-True ($dependabotText -match 'package-ecosystem:\s*"github-actions"') 'dependabot.yml must monitor the github-actions ecosystem.'
Assert-True ($dependabotText -match 'interval:\s*"weekly"') 'dependabot.yml must run weekly.'

# ---- 4. Behaviour tests for the shared module ----
. $commonPath

# 4a. 71-extension alignment across Common.ps1, Core ArchiveTypes.cs, ShellExtension.cpp and installer\Registry.wxi.
$moduleExtensions = @($script:HelloZipArchiveExtensions)
Assert-True ($moduleExtensions.Count -eq 71) "module archiveExtensions must contain 71 entries (found $($moduleExtensions.Count))."
Assert-True (@($moduleExtensions | Select-Object -Unique).Count -eq 71) 'module archiveExtensions must be unique.'
foreach ($unsupportedExtension in @('asar', 'r00', 'swm', 'z01')) {
    Assert-True (-not ($moduleExtensions -contains $unsupportedExtension)) "module archiveExtensions must not contain $unsupportedExtension."
}

function Assert-SetAligned {
    param([string]$Name, [string[]]$Expected, [string[]]$Actual)
    $exp = @($Expected | ForEach-Object { ([string]$_).ToLowerInvariant() } | Sort-Object)
    $act = @($Actual | ForEach-Object { ([string]$_).ToLowerInvariant() } | Sort-Object)
    if ($act.Count -ne $exp.Count -or (($act -join ',') -ne ($exp -join ','))) {
        $extra = @($act | Where-Object { $exp -notcontains $_ })
        $missing = @($exp | Where-Object { $act -notcontains $_ })
        throw "$Name mismatch (extra: [$($extra -join ', ')]; missing: [$($missing -join ', ')]; counts: $($act.Count) vs $($exp.Count))."
    }
}

$coreTypesPath = Join-Path $root 'src\HelloZip.Core\Utilities\ArchiveTypes.cs'
$coreTypesText = Get-Content -LiteralPath $coreTypesPath -Raw -Encoding UTF8
$coreMatch = [regex]::Match($coreTypesText, 'Extensions\s*=\s*new\s*\((?<body>.*?)StringComparer\.OrdinalIgnoreCase', [System.Text.RegularExpressions.RegexOptions]::Singleline)
Assert-True $coreMatch.Success 'could not parse ArchiveTypes.Extensions from source.'
$coreExtensions = @([regex]::Matches($coreMatch.Groups['body'].Value, '"([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
Assert-SetAligned -Name 'Core ArchiveTypes' -Expected $moduleExtensions -Actual $coreExtensions

$shellExtSourceDir = Join-Path $root 'src\HelloZip.ShellExtension'
$shellExtText = $null
foreach ($candidate in @(Get-ChildItem -LiteralPath $shellExtSourceDir -Recurse -File -Force)) {
    if (@('.cpp', '.cc', '.h', '.hpp') -notcontains $candidate.Extension) { continue }
    $candidateText = Get-Content -LiteralPath $candidate.FullName -Raw -Encoding UTF8
    if ($candidateText -match 'kExts\[\]\s*=\s*\{') { $shellExtText = $candidateText; break }
}
Assert-True ($null -ne $shellExtText) 'could not find ShellExtension kExts table.'
$shellExtMatch = [regex]::Match($shellExtText, 'kExts\[\]\s*=\s*\{(?<body>.*?)\};', [System.Text.RegularExpressions.RegexOptions]::Singleline)
Assert-True $shellExtMatch.Success 'could not parse ShellExtension kExts table.'
$shellExtExtensions = @([regex]::Matches($shellExtMatch.Groups['body'].Value, 'L"\.([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
Assert-SetAligned -Name 'ShellExtension kExts' -Expected $moduleExtensions -Actual $shellExtExtensions

$regExtensions = @([regex]::Matches($registryWxi, 'FileAssociations"\s+Name="\.([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
Assert-SetAligned -Name 'installer/Registry.wxi FileAssociations' -Expected $moduleExtensions -Actual $regExtensions

# 4a-bis. Per-format Explorer icons referenced in Registry.wxi exist and match ProgIDs.
$formatIconDir = Join-Path $root 'src\HelloZip\Assets\FormatIcons'
$referencedIconNames = @([regex]::Matches($registryWxi, '\[INSTALLFOLDER\]icons\\([^,]+)\.ico,0') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
Assert-True ($referencedIconNames.Count -ge 29) "Registry.wxi should register all 29 per-format ProgID icons (found $($referencedIconNames.Count))."
foreach ($iconName in $referencedIconNames) {
    Assert-True (Test-Path -LiteralPath (Join-Path $formatIconDir ($iconName + '.ico')) -PathType Leaf) "Missing format icon referenced by Registry.wxi: $iconName.ico"
}
Assert-True ($registryWxi -match 'FileAssociations"\s+Name="\.zip"\s+Value="HelloZip\.Archive\.zip"') '.zip must map to HelloZip.Archive.zip for Explorer icon.'
Assert-True ($registryWxi -match 'FileAssociations"\s+Name="\.7z"\s+Value="HelloZip\.Archive\.7z"') '.7z must map to HelloZip.Archive.7z for Explorer icon.'

# 4b. Shell extension CLSID alignment across Common.ps1, ShellExtension.cpp and installer\Registry.wxi.
$expectedClsids = @($script:HelloZipShellExtClsidMap.Keys)
Assert-True ($expectedClsids.Count -eq 1) 'module must define the single shell extension CLSID.'
$regClsids = @([regex]::Matches($registryWxi, 'CLSID\\(\{[^"]+\})"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
Assert-SetAligned -Name 'installer/Registry.wxi CLSIDs' -Expected $expectedClsids -Actual $regClsids
$srcClsids = @([regex]::Matches($shellExtText, 'CLSID_HelloZip\w+\s*=\s*\{\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*\{\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*0x([0-9a-f]+),\s*0x([0-9a-f]+)') | ForEach-Object {
    "{$($_.Groups[1].Value)-$($_.Groups[2].Value)-$($_.Groups[3].Value)-$($_.Groups[4].Value)$($_.Groups[5].Value)-$($_.Groups[6].Value)$($_.Groups[7].Value)$($_.Groups[8].Value)$($_.Groups[9].Value)$($_.Groups[10].Value)$($_.Groups[11].Value)}"
})
Assert-SetAligned -Name 'ShellExtension.cpp CLSIDs' -Expected $expectedClsids -Actual $srcClsids

# 4c. Host check matches bitness.
$hostCheckThrew = $false
try { Assert-HelloZipX64Host } catch { $hostCheckThrew = $true }
Assert-True ($hostCheckThrew -ne [Environment]::Is64BitProcess) 'Assert-HelloZipX64Host does not match current host bitness.'

# 4d. Path safety / reparse / junction checks and runtime payload whitelist.
$script:TestJunctions = New-Object System.Collections.ArrayList
function New-TestJunction {
    param([string]$LinkPath, [string]$TargetPath)
    try {
        New-Item -ItemType Junction -Path $LinkPath -Target $TargetPath -ErrorAction Stop | Out-Null
    } catch {
        & cmd.exe /c ('mklink /J "' + $LinkPath + '" "' + $TargetPath + '"') | Out-Null
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $LinkPath -PathType Container)) {
            throw "Unable to create a test junction '$LinkPath' -> '$TargetPath'."
        }
    }
    [void]$script:TestJunctions.Add($LinkPath)
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('HelloZip-InstallerTests-' + [guid]::NewGuid().ToString('N'))
$baseDir = Join-Path $tempRoot 'base'
$outsideDir = Join-Path $tempRoot 'outside'
try {
    New-Item -ItemType Directory -Path $baseDir -Force | Out-Null
    New-Item -ItemType Directory -Path $outsideDir -Force | Out-Null
    $victim = Join-Path $outsideDir 'victim.txt'
    [System.IO.File]::WriteAllText($victim, 'do-not-touch')

    $linkedDir = Join-Path $baseDir 'linked'
    New-TestJunction -LinkPath $linkedDir -TargetPath $outsideDir
    $rootLink = Join-Path $tempRoot 'root-link'
    New-TestJunction -LinkPath $rootLink -TargetPath $outsideDir

    Assert-True ((Get-HelloZipNormalizedDirectory -Path ($baseDir + '\')) -eq $baseDir) 'normalizes trailing slash.'
    Assert-Throws { Get-HelloZipNormalizedDirectory -Path '\\server\share\HelloZip' } 'UNC path'
    Assert-Throws { Get-HelloZipNormalizedDirectory -Path '\\?\C:\HelloZip' } 'extended-length prefix'
    Assert-Throws { Get-HelloZipNormalizedDirectory -Path 'relative\HelloZip' } 'relative path'

    Assert-True ((Resolve-HelloZipOwnedPath -BaseDirectory $baseDir -RelativePath 'engine\7z.dll') -eq (Join-Path $baseDir 'engine\7z.dll')) 'resolves owned relative file.'
    Assert-Throws { Resolve-HelloZipOwnedPath -BaseDirectory $baseDir -RelativePath 'linked\victim.txt' } 'junction component under base'
    Assert-Throws { Resolve-HelloZipOwnedPath -BaseDirectory $rootLink -RelativePath 'victim.txt' } 'junction as base'
    foreach ($badRelative in @('..\outside\victim.txt', 'engine\..\..\outside\victim.txt', 'C:\Windows\System32\evil.txt', '\Windows\evil.txt', 'engine\file.txt:stream', '', '.', 'engine\..', 'engine\ ')) {
        Assert-Throws { Resolve-HelloZipOwnedPath -BaseDirectory $baseDir -RelativePath $badRelative } "unsafe relative path '$badRelative'"
    }
    Assert-True ([System.IO.File]::ReadAllText($victim) -eq 'do-not-touch') 'outside victim must remain untouched.'

    foreach ($allowedRuntime in @(
        'HelloZip.exe', 'HelloZip.dll', 'HelloZip.deps.json', 'HelloZip.runtimeconfig.json',
        'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\HelloZip.Codecs.dll', 'engine\7z-official.dll',
        'engine\7z.sfx', 'engine\7zCon.sfx',
        'hz.exe', 'hz.dll', 'hz.deps.json', 'hz.runtimeconfig.json',
        'HelloZip.Worker.exe', 'HelloZip.Worker.dll', 'HelloZip.Worker.deps.json', 'HelloZip.Worker.runtimeconfig.json',
        'licenses\7z-LICENSE.txt', 'licenses\7z-LICENSE-official.txt', 'licenses\7z-README-official.txt',
        'licenses\7z-README.txt', 'Resources\Strings\en\HelloZip.resw', 'Resources\Strings\zh-Hans\HelloZip.resw',
        'third_party\MoreModern7Zip\LICENSE.md', 'third_party\NanaZip\LICENSE.md', 'third_party\BLAKE3\LICENSE.txt',
        'third_party\xxHash\LICENSE.txt', 'third_party\7zip-official\License.txt', 'THIRD_PARTY_NOTICES.md', 'PROVENANCE.md'
    )) {
        Assert-True (Test-HelloZipRuntimePayloadPath -RelativePath $allowedRuntime) "runtime whitelist must accept '$allowedRuntime'."
    }
    foreach ($rejectedRuntime in @(
        'portable.mode', 'README-PORTABLE.txt', 'README-INSTALL.txt', 'Install-HelloZip.ps1',
        'Uninstall-HelloZip.ps1', 'HelloZip.Installer.Common.ps1', 'HelloZip.ShellExtension.dll',
        'HelloZip.pdb', 'HelloZip.Core.xml', 'data\profile.json', 'logs\app.log',
        'engine\evil.dll', 'licenses\evil.xml', 'Resources\Strings\en\other.txt', '..\evil.txt', ''
    )) {
        Assert-True (-not (Test-HelloZipRuntimePayloadPath -RelativePath $rejectedRuntime)) "runtime whitelist must reject '$rejectedRuntime'."
    }
} finally {
    foreach ($junction in @($script:TestJunctions)) {
        if (Test-Path -LiteralPath $junction) {
            try { [System.IO.Directory]::Delete($junction, $false) } catch { try { & cmd.exe /c ('rmdir "' + $junction + '"') | Out-Null } catch { } }
        }
    }
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host 'PASS  Build/packaging/WiX checks: PS5.1 parse, WiX XML, retired script removal, path/junction safety, payload whitelist, 71-extension & shell-extension CLSID alignment'

# 4e. C1 deterministic installer identities and C4 manifest generator output (offline temp folder).
$pcA = Get-HelloZipInstallerProductCode -Version '0.2.4'
$pcA2 = Get-HelloZipInstallerProductCode -Version '0.2.4'
$pcASelf = Get-HelloZipInstallerProductCode -Version '0.2.4' -SelfContained
$pcB = Get-HelloZipInstallerProductCode -Version '0.2.5'
$pkFw = Get-HelloZipBundleProviderKey
$pkSc = Get-HelloZipBundleProviderKey -SelfContained
Assert-True ($pcA -eq $pcA2) 'ProductCode derivation must be deterministic.'
Assert-True ($pcA -ne $pcASelf) 'Framework and self-contained MSIs must have distinct ProductCodes.'
Assert-True ($pcA -ne $pcB) 'Different versions must have distinct ProductCodes.'
Assert-True ($pkFw -ne $pkSc) 'Framework and self-contained Burn bundles must have distinct ProviderKeys.'
Assert-True ($pkFw -match '^\{[0-9A-F-]{36}\}$' -and $pcA -match '^\{[0-9A-F-]{36}\}$') 'Derived C1 GUIDs must be braced uppercase GUIDs.'

$manifestTemp = Join-Path ([System.IO.Path]::GetTempPath()) ('HelloZip-ManifestTest-' + [guid]::NewGuid().ToString('N'))
try {
    $fakePkg = Join-Path $manifestTemp 'pkg'
    $fakeOut = Join-Path $manifestTemp 'out'
    New-Item -ItemType Directory -Path $fakePkg -Force | Out-Null
    $zeroHash = '0' * 64
    $oneHash = '1' * 64
    $twoHash = '2' * 64
    $sums = @(
        "$zeroHash  HelloZip-0.3.0-x64-portable.zip",
        "$oneHash  HelloZip-0.3.0-x64-selfcontained.msi",
        "$twoHash  HelloZip-0.3.0-x64.msi"
    ) -join "`r`n"
    [System.IO.File]::WriteAllText((Join-Path $fakePkg 'SHA256SUMS.txt'), $sums + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
    [System.IO.File]::WriteAllText((Join-Path $fakePkg 'SIGNING.txt'), "HelloZip 0.3.0 Authenticode signing status: UNSIGNED`r`n", (New-Object System.Text.UTF8Encoding($false)))
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here 'New-PackageManifests.ps1') -Version '0.3.0' -PackageDirectory $fakePkg -OutputDirectory $fakeOut -IncludeFrameworkVariant -AllowDerivedProductCode | Out-Null
    Assert-True ($LASTEXITCODE -eq 0) 'New-PackageManifests.ps1 failed in offline self-test.'
    $scoopObj = Get-Content -LiteralPath (Join-Path $fakeOut 'scoop\hellozip.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-True ($scoopObj.version -eq '0.3.0' -and $scoopObj.architecture.'64bit'.hash -eq $zeroHash) 'Scoop manifest version/hash mismatch.'
    Assert-True ($scoopObj.shortcuts.Count -eq 1 -and $scoopObj.shortcuts[0] -is [System.Array] -and $scoopObj.shortcuts[0].Count -eq 2) 'Scoop shortcuts must be a 2D array.'
    Assert-True ($scoopObj.autoupdate.architecture.'64bit'.hash.find -notmatch '\\\$version') 'Scoop autoupdate regex must leave $version unescaped.'
    $scInstallerYaml = Get-Content -LiteralPath (Join-Path $fakeOut 'winget\selfcontained\HelloZip.HelloZip.installer.yaml') -Raw -Encoding UTF8
    $expectedScPc = Get-HelloZipInstallerProductCode -Version '0.3.0' -SelfContained
    Assert-True ($scInstallerYaml.Contains($expectedScPc) -and $scInstallerYaml.Contains($oneHash.ToUpperInvariant())) 'Winget self-contained manifest ProductCode/hash mismatch.'
} finally {
    if (Test-Path -LiteralPath $manifestTemp) {
        Remove-Item -LiteralPath $manifestTemp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Write-Host 'PASS  C1/C2/C4 checks: deterministic ProductCode/ProviderKey, Setup InstallFolder forwarding, Scoop/Winget manifests'
