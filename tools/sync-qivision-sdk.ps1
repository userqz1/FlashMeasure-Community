<#
.SYNOPSIS
    Sync and verify local QiVision SDK Form-B runtime binaries (.sdk/qivision/{QiVision.dll, qivision_c.dll, QiVision.Native.dll})
    against the locked manifest (.sdk/qivision/sdk.lock.json).
.PARAMETER QiVisionRepo
    Path to the local QiVision algorithm repository (defaults to sibling ..\QiVision).
.PARAMETER SdkArchiveDir
    Optional flat directory containing pre-packaged QiVision Form-B SDK DLLs (alternative to -QiVisionRepo).
.PARAMETER IncludeGenTLPlugin
    Optional: copy qivision_acq_gentl.dll into .sdk/qivision/plugins/acquisition/ for GenTL camera acquisition.
.PARAMETER IncludeAiPlugin
    Optional: copy onnxruntime.dll into .sdk/qivision/plugins/ai/ for AI / OCR workloads.
.PARAMETER VerifyOnly
    Skip copying and only verify existing .sdk/qivision/ files against sdk.lock.json.
#>
param(
    [string]$QiVisionRepo = '',
    [string]$SdkArchiveDir = '',
    [switch]$IncludeGenTLPlugin,
    [switch]$IncludeAiPlugin,
    [switch]$VerifyOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$sdkDir = Join-Path $repoRoot '.sdk\qivision'
$lockPath = Join-Path $sdkDir 'sdk.lock.json'

if (-not (Test-Path $lockPath)) {
    throw "Locked SDK manifest not found: $lockPath"
}

$lock = Get-Content -Raw $lockPath | ConvertFrom-Json
New-Item -ItemType Directory -Force -Path $sdkDir | Out-Null

# Forbidden legacy artifacts from pre-Form-B deployments
$forbiddenLegacy = @(
    'qivision_runtime_private.dll',
    'VCOMP140.dll',
    'GCBase_MD_VC142_v3_5.dll',
    'GenApi_MD_VC142_v3_5.dll',
    'Log_MD_VC142_v3_5.dll',
    'log4cpp_MD_VC142_v3_5.dll',
    'MathParser_MD_VC142_v3_5.dll',
    'NodeMapData_MD_VC142_v3_5.dll',
    'XmlParser_MD_VC142_v3_5.dll',
    'onnxruntime.dll',
    'ZXing.dll',
    'ZXing-LICENSE.txt'
)

if (-not $VerifyOnly) {
    foreach ($legacy in $forbiddenLegacy) {
        $p = Join-Path $sdkDir $legacy
        if (Test-Path $p) {
            Remove-Item $p -Force
            Write-Host "Removed legacy artifact from .sdk\qivision: $legacy" -ForegroundColor Yellow
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($SdkArchiveDir)) {
        if (-not (Test-Path $SdkArchiveDir)) {
            throw "SdkArchiveDir not found: $SdkArchiveDir"
        }
        Write-Host "Syncing QiVision Form-B SDK DLLs from archive directory: $SdkArchiveDir" -ForegroundColor Cyan
        foreach ($entry in $lock.files) {
            $src = Join-Path $SdkArchiveDir $entry.file
            if (-not (Test-Path $src)) { throw "Missing SDK file in archive directory: $src" }
            Copy-Item $src (Join-Path $sdkDir $entry.file) -Force
        }
        $xmlSrc = Join-Path $SdkArchiveDir 'QiVision.Native.xml'
        if (Test-Path $xmlSrc) {
            Copy-Item $xmlSrc (Join-Path $sdkDir 'QiVision.Native.xml') -Force
        }
    } else {
        if ([string]::IsNullOrWhiteSpace($QiVisionRepo)) {
            $QiVisionRepo = Join-Path (Split-Path -Parent $repoRoot) 'QiVision'
        }
        if (-not (Test-Path $QiVisionRepo)) {
            throw "QiVision repository not found: $QiVisionRepo. Pass -QiVisionRepo <path> or -SdkArchiveDir <dir>."
        }
        Write-Host "Syncing QiVision Form-B binaries from repo: $QiVisionRepo" -ForegroundColor Cyan

        # Form-B paired shared core (QiVision.dll) + thin C ABI wrapper (qivision_c.dll) + C# binding (QiVision.Native.dll)
        $explicitMap = @(
            @('QiVision.dll',        'build-shared\bin\Release\QiVision.dll'),
            @('qivision_c.dll',      'build-shared\bin\Release\qivision_c.dll'),
            @('QiVision.Native.dll', 'examples\csharp\QiVision.Native\bin\Release\net8.0\QiVision.Native.dll')
        )
        foreach ($pair in $explicitMap) {
            $src = Join-Path $QiVisionRepo $pair[1]
            if (-not (Test-Path $src)) { throw "Authoritative Form-B SDK artifact not found: $src" }
            Copy-Item $src (Join-Path $sdkDir $pair[0]) -Force
        }

        $xmlSrc = Join-Path $QiVisionRepo 'examples\csharp\QiVision.Native\bin\Release\net8.0\QiVision.Native.xml'
        if (Test-Path $xmlSrc) {
            Copy-Item $xmlSrc (Join-Path $sdkDir 'QiVision.Native.xml') -Force
        }

        if ($IncludeGenTLPlugin) {
            $gentlSrc = Join-Path $QiVisionRepo 'build-shared\bin\Release\qivision_acq_gentl.dll'
            if (-not (Test-Path $gentlSrc)) { throw "GenTL plugin not found: $gentlSrc" }
            $acqDir = Join-Path $sdkDir 'plugins\acquisition'
            New-Item -ItemType Directory -Force -Path $acqDir | Out-Null
            Copy-Item $gentlSrc (Join-Path $acqDir 'qivision_acq_gentl.dll') -Force
            Write-Host "Installed optional GenTL acquisition plugin -> plugins\acquisition\qivision_acq_gentl.dll" -ForegroundColor Cyan
        }

        if ($IncludeAiPlugin) {
            $ortSrc = Join-Path $QiVisionRepo '.deps\onnxruntime\1.28.0\runtimes\win-x64\native\onnxruntime.dll'
            if (-not (Test-Path $ortSrc)) { throw "ONNX Runtime plugin not found: $ortSrc" }
            $aiDir = Join-Path $sdkDir 'plugins\ai'
            New-Item -ItemType Directory -Force -Path $aiDir | Out-Null
            Copy-Item $ortSrc (Join-Path $aiDir 'onnxruntime.dll') -Force
            Write-Host "Installed optional AI plugin -> plugins\ai\onnxruntime.dll" -ForegroundColor Cyan
        }
    }
}

Write-Host "Verifying .sdk\qivision against sdk.lock.json (Form-B, commit=$($lock.identity.sourceCommit.Substring(0,8)), digest=$($lock.combinationDigest.Substring(0,12))) ..." -ForegroundColor Cyan
$failures = @()
foreach ($forbidden in @('qivision_runtime_private.dll', 'VCOMP140.dll', 'onnxruntime.dll', 'ZXing.dll', 'ZXing-LICENSE.txt')) {
    if (Test-Path (Join-Path $sdkDir $forbidden)) {
        $failures += "FORBIDDEN LEGACY ARTIFACT PRESENT: $forbidden"
    }
}
foreach ($entry in $lock.files) {
    $dst = Join-Path $sdkDir $entry.file
    if (-not (Test-Path $dst)) {
        $failures += "MISSING DLL: $($entry.file)"
        continue
    }
    $len = (Get-Item $dst).Length
    $hash = (Get-FileHash $dst -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($len -ne $entry.byteLength -or $hash -ne $entry.sha256) {
        $failures += "MISMATCH DLL: $($entry.file) (len=$len/$($entry.byteLength), sha256=$hash/$($entry.sha256))"
    }
}
foreach ($entry in $lock.licenses) {
    $dst = Join-Path $sdkDir $entry.file
    if (-not (Test-Path $dst)) {
        $failures += "MISSING LICENSE: $($entry.file)"
        continue
    }
    $len = (Get-Item $dst).Length
    $hash = (Get-FileHash $dst -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($len -ne $entry.byteLength -or $hash -ne $entry.sha256) {
        $failures += "MISMATCH LICENSE: $($entry.file)"
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Error $_ }
    throw "QiVision SDK verification failed with $($failures.Count) error(s)."
}

$hasXml = Test-Path (Join-Path $sdkDir 'QiVision.Native.xml')
Write-Host ("[PASS] QiVision Form-B SDK verified: {0} DLLs (QiVision.dll + qivision_c.dll + QiVision.Native.dll), {1} licenses, QiVision.Native.xml={2}." -f $lock.files.Count, $lock.licenses.Count, $hasXml) -ForegroundColor Green
