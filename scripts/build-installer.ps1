<#
.SYNOPSIS
    One-click commercial V1.0 build & package script for FlashMeasure (闪测工作台).
.PARAMETER SelfContained
    Build only the offline self-contained package (bundles .NET 8 Desktop Runtime; zero pre-req on offline factory IPCs).
.PARAMETER IncludeOffline
    Build BOTH the compact framework-dependent packages AND the offline self-contained installer (-Offline.exe).
.PARAMETER SkipTests
    Pass -SkipTests to skip the acceptance smoke check.
.PARAMETER ExcludeOnnxRuntime
    Strip optional plugins/ai/onnxruntime.dll if present (Form-B QiVision.dll + qivision_c.dll have zero static dependency on onnxruntime.dll).
#>
param(
    [switch]$SelfContained,
    [switch]$IncludeOffline,
    [switch]$SkipTests,
    [switch]$ExcludeOnnxRuntime,
    [string]$OutputDir = 'artifacts\Release'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    [xml]$appProjXml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'src\FlashMeasure.App\FlashMeasure.App.csproj')
    $appVersion = ($appProjXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if (-not $appVersion) { throw 'Cannot resolve <Version> from FlashMeasure.App.csproj.' }
    $gitCommit = ''
    try { $gitCommit = (git rev-parse --short HEAD 2>$null).Trim() } catch { }

    Write-Host "=== 1/4 Checking i18n locale parity (FlashMeasure v$appVersion) ===" -ForegroundColor Cyan
    powershell -ExecutionPolicy Bypass -File scripts\check-i18n.ps1 -ScanSource
    if ($LASTEXITCODE -ne 0) { throw 'i18n check failed.' }

    Write-Host "=== 2/4 Publishing clean commercial build v$appVersion -> $OutputDir ===" -ForegroundColor Cyan
    dotnet publish src\FlashMeasure.App\FlashMeasure.App.csproj -c Release -r win-x64 --no-self-contained --no-restore -o $OutputDir
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

    if (-not $SkipTests) {
        Write-Host '=== 3/4 Running isolated verification smoke (tests/FlashMeasure.Verification) ===' -ForegroundColor Cyan
        powershell -ExecutionPolicy Bypass -File scripts\run-verification.ps1 -Suites '--acceptance','--verify-polish','--verify-i18n'
        if ($LASTEXITCODE -ne 0) { throw "Isolated verification smoke failed with exit code $LASTEXITCODE." }
    }

    Write-Host "=== 4/4 Packaging clean commercial installer(s) & portable archive (v$appVersion) ===" -ForegroundColor Cyan
    $instOut = Join-Path $root 'artifacts\Installer'
    New-Item -ItemType Directory -Force -Path $instOut | Out-Null

    # Remove stale older-version installer/portable artifacts so old builds cannot be shipped accidentally
    Get-ChildItem $instOut -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like 'FlashMeasure-Portable-v*.zip' -or $_.Name -like 'FlashMeasure-Setup-v*.exe' } |
        Remove-Item -Force -ErrorAction SilentlyContinue

    $isccCandidates = @(@(
        (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    ) | Where-Object { $_ -and (Test-Path $_) })

    $lockPath = Join-Path $root '.sdk\qivision\sdk.lock.json'
    $sdkApiVer = ''
    $sdkCommit = ''
    $sdkDigest = ''
    $sdkFiles = @()
    if (Test-Path $lockPath) {
        $lock = Get-Content -Raw $lockPath | ConvertFrom-Json
        $sdkDigest = if ($lock.PSObject.Properties.Name -contains 'combinationDigest') { [string]$lock.combinationDigest } else { '' }
        if ($lock.PSObject.Properties.Name -contains 'identity' -and $lock.identity -and ($lock.identity.PSObject.Properties.Name -contains 'files')) {
            $sdkApiVer = [string]$lock.identity.operatorApiVersion
            $sdkCommit = [string]$lock.identity.sourceCommit
            $sdkFiles = @($lock.identity.files)
        } elseif ($lock.PSObject.Properties.Name -contains 'files') {
            $sdkFiles = @($lock.files)
        }
        if ($sdkFiles.Count -eq 0) { throw 'sdk.lock.json contains zero files to verify.' }
    }

    $producedPackages = @()

    function Verify-SdkPayload([string]$targetDir, [string]$label) {
        foreach ($forbidden in @('qivision_runtime_private.dll', 'VCOMP140.dll', 'ZXing.dll')) {
            if (Test-Path (Join-Path $targetDir $forbidden)) {
                throw "Forbidden legacy DLL detected in $($label): $forbidden"
            }
        }
        foreach ($entry in $sdkFiles) {
            $stagedFile = Join-Path $targetDir $entry.file
            if (-not (Test-Path $stagedFile)) { throw "Form-B SDK file missing ($label): $($entry.file)" }
            $len = (Get-Item $stagedFile).Length
            $hash = (Get-FileHash $stagedFile -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($len -ne $entry.byteLength -or $hash -ne $entry.sha256) {
                throw "SDK file mismatch ($label): $($entry.file) (len=$len/$($entry.byteLength), sha256=$hash/$($entry.sha256))"
            }
        }
    }

    Verify-SdkPayload $OutputDir 'artifacts\Release'

    function Write-PayloadManifest([string]$targetDir) {
        $m = [ordered]@{
            Product = 'FlashMeasure'
            Version = $appVersion
            Platform = 'win-x64'
            BuiltAt = (Get-Date).ToString('O')
            GitCommit = $gitCommit
            SdkApiVersion = $sdkApiVer
            SdkSourceCommit = $sdkCommit
            SdkCombinationDigest = $sdkDigest
            SdkVerifiedFiles = $sdkFiles.Count
            ReleaseExeSha256 = (Get-FileHash (Join-Path $targetDir 'FlashMeasure.exe') -Algorithm SHA256).Hash
            ApplicationSha256 = (Get-FileHash (Join-Path $targetDir 'FlashMeasure.dll') -Algorithm SHA256).Hash
            CoreSha256 = (Get-FileHash (Join-Path $targetDir 'FlashMeasure.Core.dll') -Algorithm SHA256).Hash
        }
        $m | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $targetDir 'release-manifest.json') -Encoding UTF8
        return $m
    }

    $releaseManifest = Write-PayloadManifest $OutputDir

    function Build-Variant([bool]$isOffline, [bool]$makeZip) {
        $suffix = if ($isOffline) { '-Offline' } else { '' }
        $stageName = if ($isOffline) { '_pkg_stage_offline' } else { '_pkg_stage' }
        $stage = Join-Path $instOut $stageName
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

        $scArg = if ($isOffline) { '--self-contained' } else { '--no-self-contained' }
        Write-Host ("  -> Staging clean commercial payload ({0}) ..." -f $(if ($isOffline) { 'Offline Self-Contained' } else { 'Framework-Dependent' })) -ForegroundColor Cyan

        if ($isOffline) {
            dotnet publish src\FlashMeasure.App\FlashMeasure.App.csproj -c Release -r win-x64 $scArg -o $stage
        } else {
            dotnet publish src\FlashMeasure.App\FlashMeasure.App.csproj -c Release -r win-x64 $scArg --no-restore -o $stage
        }
        if ($LASTEXITCODE -ne 0) { throw "clean staging publish failed ($stageName)." }

        Get-ChildItem $stage -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
        Remove-Item (Join-Path $stage 'QiVision.Native.xml') -Force -ErrorAction SilentlyContinue
        if ($ExcludeOnnxRuntime) {
            Remove-Item (Join-Path $stage 'onnxruntime.dll') -Force -ErrorAction SilentlyContinue
            Remove-Item (Join-Path $stage 'plugins\ai\onnxruntime.dll') -Force -ErrorAction SilentlyContinue
            Write-Host '  -> Pure-2D mode: excluded optional onnxruntime.dll from commercial payload.' -ForegroundColor Yellow
        }
        Verify-SdkPayload $stage $stageName
        $forbiddenSamples = Get-ChildItem (Join-Path $stage 'samples') -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'local-fixtures' -or $_.Name -like 'local-*' }
        if ($forbiddenSamples) {
            throw "Forbidden non-redistributable sample folder detected in commercial stage ($stageName): $($forbiddenSamples.Name -join ', ')"
        }
        $null = Write-PayloadManifest $stage

        if ($makeZip) {
            # Portable archive keeps data\ beside the executable via portable.mode marker
            Set-Content (Join-Path $stage 'portable.mode') -Value 'portable' -Encoding ASCII
            $zipPath = Join-Path $instOut "FlashMeasure-Portable-v$appVersion-win-x64$suffix.zip"
            if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
            [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
            Remove-Item (Join-Path $stage 'portable.mode') -Force -ErrorAction SilentlyContinue
            Write-Host "  -> Portable ZIP ready: $zipPath" -ForegroundColor Green
            $script:producedPackages += [ordered]@{
                File = (Split-Path $zipPath -Leaf)
                Kind = if ($isOffline) { 'portable-offline' } else { 'portable' }
                Bytes = (Get-Item $zipPath).Length
                Sha256 = (Get-FileHash $zipPath -Algorithm SHA256).Hash
            }
        }

        if ($isccCandidates.Count -gt 0) {
            $iscc = $isccCandidates[0]
            Write-Host "  -> Compiling Inno Setup installer$suffix (v$appVersion) via $iscc ..." -ForegroundColor Cyan
            $isccArgs = @("/DSourceDir=$stage", "/DOutputSuffix=$suffix", "/DMyAppVersion=$appVersion")
            if ($isOffline) { $isccArgs += '/DSelfContained=1' }
            $vcRedistPath = Join-Path $root 'installer\redist\vc_redist.x64.exe'
            if (Test-Path $vcRedistPath) {
                $isccArgs += '/DBundleVcRedist=1'
            } elseif ($isOffline) {
                Write-Host '[WARN] installer\redist\vc_redist.x64.exe not found; offline installer will warn if VC++ 2015-2022 x64 is missing.' -ForegroundColor Yellow
            }
            $isccArgs += 'installer\FlashMeasure.iss'
            & $iscc @isccArgs
            if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed ($suffix)." }
            $exePath = Join-Path $instOut "FlashMeasure-Setup-v$appVersion-win-x64$suffix.exe"
            Write-Host "  -> Installer EXE ready: $exePath" -ForegroundColor Green
            $script:producedPackages += [ordered]@{
                File = (Split-Path $exePath -Leaf)
                Kind = if ($isOffline) { 'installer-offline' } else { 'installer' }
                Bytes = (Get-Item $exePath).Length
                Sha256 = (Get-FileHash $exePath -Algorithm SHA256).Hash
            }
        } else {
            Write-Host '[NOTE] Inno Setup 6 (ISCC.exe) not installed on this machine.' -ForegroundColor Yellow
            Write-Host '       Install via: winget install JRSoftware.InnoSetup' -ForegroundColor Yellow
        }

        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    }

    if ($SelfContained -and -not $IncludeOffline) {
        Build-Variant $true $true
    } elseif ($IncludeOffline) {
        Build-Variant $false $true
        Build-Variant $true $true
    } else {
        Build-Variant $false $true
    }

    # Synchronize artifacts/Installer/release-manifest.json and artifacts/delivery.json so every delivery receipt matches this exact build
    $latestAcceptance = Get-ChildItem (Join-Path $root 'artifacts\Verification\acceptance') -Directory -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $latestReceipt = if ($latestAcceptance -and (Test-Path (Join-Path $latestAcceptance.FullName 'manual-flow.json'))) {
        "artifacts/Verification/acceptance/$($latestAcceptance.Name)/manual-flow.json"
    } else { '' }

    $installerManifest = [ordered]@{
        Product = 'FlashMeasure'
        Version = $appVersion
        Platform = 'Windows x64'
        BuiltAt = (Get-Date).ToString('O')
        GitCommit = $gitCommit
        SdkApiVersion = $sdkApiVer
        SdkSourceCommit = $sdkCommit
        SdkCombination = $sdkDigest
        SdkVerifiedFiles = $sdkFiles.Count
        ReleaseExeSha256 = $releaseManifest.ReleaseExeSha256
        ApplicationSha256 = $releaseManifest.ApplicationSha256
        CoreSha256 = $releaseManifest.CoreSha256
        Packages = $producedPackages
        LatestVerificationReceipt = $latestReceipt
        NativeSdkModified = $false
    }
    $installerManifest | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $instOut 'release-manifest.json') -Encoding UTF8
    $installerManifest | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $root 'artifacts\delivery.json') -Encoding UTF8
    Write-Host "=== Synced delivery manifest -> artifacts\delivery.json & artifacts\Installer\release-manifest.json (v$appVersion) ===" -ForegroundColor Green
} finally {
    Pop-Location
}
