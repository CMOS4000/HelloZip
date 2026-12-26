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
Assert-True ($helloZipWxs -match 'DotNetCompatibilityCheck') 'MSI must verify the .NET 10 Desktop Runtime before installing.'
Assert-True ($bundleWxs -match 'DotNetCoreSearch') 'Burn bundle must search for the .NET 10 Desktop Runtime.'
Assert-True ($buildInstallers -match 'WixToolset\.Netfx\.wixext') 'Build-HelloZipInstallers.ps1 must use the WiX Netfx extension.'
Assert-True ($installFlow -match 'OldMsiPath') 'Test-InstallFlow.ps1 must support cross-version upgrade testing via -OldMsiPath.'
Assert-True ($helloZipWxs -match 'Scope="perUser"') 'MSI must use perUser scope.'
Assert-True ($helloZipWxs -match 'MajorUpgrade') 'MSI must declare MajorUpgrade.'
Assert-True ($helloZipWxs -match 'AllowSameVersionUpgrades="yes"') 'MSI MajorUpgrade should allow same-version upgrades.'
Assert-True ($helloZipWxs -match 'Schedule="afterInstallExecute"') 'MSI MajorUpgrade should install new files before removing old ones.'
Assert-True ($helloZipWxs -match 'MSIRESTARTMANAGERCONTROL"\s+Value="Disable"') 'MSI must disable Restart Manager prompts for Explorer.'
Assert-True ($helloZipWxs -match 'WixUI_InstallDir') 'MSI must use WixUI_InstallDir so users can pick an install folder.'
Assert-True ($registryWxi -match 'shell\\\$\(var\.Version\)\\HelloZip\.ShellExtension\.dll') 'Registry.wxi must reference versioned shell\<version>\HelloZip.ShellExtension.dll.'
Assert-True ($registryWxi -match 'ExplorerCommandHandler') 'Registry.wxi must register ExplorerCommandHandler.'
Assert-True ($registryWxi -match 'open\\command".*--\s*&quot;%1&quot;') 'Registry.wxi open command must include -- separator before %1.'
foreach ($scope in @('\*', 'Directory')) {
    foreach ($flatVerb in @('HelloZip.01.Open', 'HelloZip.02.Test', 'HelloZip.03.SmartExtract', 'HelloZip.04.SmartExtractToFolder', 'HelloZip.05.Compress', 'HelloZip.06.Hash')) {
        Assert-True ($registryWxi -match "Software\\Classes\\$scope\\shell\\$([regex]::Escape($flatVerb))") "Registry.wxi must register flat verb $scope\shell\$flatVerb."
    }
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
Assert-True ($package -match 'burn detach') 'Package script must detach the Burn engine before signing.'
Assert-True ($package -match 'burn reattach') 'Package script must reattach the signed Burn engine before signing the bundle.'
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
Assert-True ($installFlow -match 'ExplorerCommandHandler') 'Test-InstallFlow.ps1 must verify Shell extension registration.'
Assert-True ($installFlow -match 'InprocServer32') 'Test-InstallFlow.ps1 must verify CLSID InprocServer32 registration.'
Assert-True ($installFlow -match 'SHA256SUMS\.txt') 'Test-InstallFlow.ps1 must verify SHA256SUMS.txt.'
Assert-True ($installFlow -match 'SkipBurn') 'Test-InstallFlow.ps1 must allow skipping the Burn install/uninstall portion.'
Assert-True ($installFlow -match 'InstallDir') 'Test-InstallFlow.ps1 must verify InstallerState\InstallDir.'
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
    Assert-True ($verify -match 'MinimumPassed 143') 'Verify must require both in-process and worker engine suites plus all path-safety/compatibility regressions (143 passes).'
    Assert-True ($verify -match 'MinimumPassed 47') 'Verify must require all core unit tests (47 passes).'
    Assert-True ($verify -match 'MinimumPassed 60') 'Verify must require all app-level tests (60 passes).'
Assert-True ($verify -match 'MinimumPassed 21') 'Verify must require all CLI black-box tests (21 passes).'
Assert-True ($verify -match '\$copyHash -ne \$pin\.Hash') 'Verify must compare staged backend copies against the pinned SHA-256 values.'
Assert-True ($verify -match '\$engineCopyHash -ne \$engineHash') 'Verify must compare staged native engine copies against the fresh build.'
Assert-True ($package -match 'Assert-HelloZipPinnedEngineFiles') 'Package script must verify staged backend SHA-256 values before packaging.'
Assert-True ($package -match 'HelloZip\.Worker\.exe') 'Package script must require and stage HelloZip.Worker.exe.'
Assert-True ($buildInstallers -match 'HelloZip\.Worker\.exe') 'Installer builder must require HelloZip.Worker.exe.'

# Fuzz tooling contracts: t/x/l modes, encrypted-seed password, enforced extraction limits,
# JSON validation for list mode, and nightly CI coverage of both t and l modes.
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

# 4b. 7-CLSID alignment across Common.ps1, ShellExtension.cpp and installer\Registry.wxi.
$expectedClsids = @($script:HelloZipShellExtClsidMap.Keys)
Assert-True ($expectedClsids.Count -eq 7) 'module must define 7 shell extension CLSIDs.'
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
        'HelloZip.Core.dll', 'engine\HelloZip.Engine.dll', 'engine\7z.dll', 'engine\7z-official.dll',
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

Write-Host 'PASS  Build/packaging/WiX checks: PS5.1 parse, WiX XML, retired script removal, path/junction safety, payload whitelist, 71-extension & 7-CLSID alignment'
