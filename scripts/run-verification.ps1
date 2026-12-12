<#
.SYNOPSIS
    One-click automated verification runner for FlashMeasure using the isolated
    tests/FlashMeasure.Verification project (zero verification code in commercial FlashMeasure.exe).
.PARAMETER NonNetworkOnly
    Run the 10 offline non-network verification suites only.
.PARAMETER Suites
    Custom list of --verify-* arguments (defaults to all 12 suites).
.PARAMETER NoBuild
    Skip publishing tests/FlashMeasure.Verification before running.
#>
param(
    [switch]$NonNetworkOnly,
    [switch]$NoBuild,
    [string[]]$Suites = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $outDir = Join-Path $root 'artifacts\Verification'
    if (-not $NoBuild) {
        if (Test-Path $outDir) {
            foreach ($legacy in @('qivision_runtime_private.dll','VCOMP140.dll','GCBase_MD_VC142_v3_5.dll','GenApi_MD_VC142_v3_5.dll','Log_MD_VC142_v3_5.dll','log4cpp_MD_VC142_v3_5.dll','MathParser_MD_VC142_v3_5.dll','NodeMapData_MD_VC142_v3_5.dll','XmlParser_MD_VC142_v3_5.dll','onnxruntime.dll')) {
                $lp = Join-Path $outDir $legacy
                if (Test-Path $lp) { Remove-Item $lp -Force }
            }
        }
        Write-Host '=== 1/2 Building isolated verification host -> artifacts\Verification ===' -ForegroundColor Cyan
        dotnet publish tests\FlashMeasure.Verification\FlashMeasure.Verification.csproj -c Release -r win-x64 --no-self-contained -o $outDir
        if ($LASTEXITCODE -ne 0) { throw 'FlashMeasure.Verification publish failed.' }
        foreach ($req in @('QiVision.dll', 'qivision_c.dll', 'QiVision.Native.dll')) {
            if (-not (Test-Path (Join-Path $outDir $req))) { throw "Missing Form-B runtime DLL in artifacts\Verification: $req" }
        }
        if (Test-Path (Join-Path $outDir 'qivision_runtime_private.dll')) {
            throw 'Forbidden legacy qivision_runtime_private.dll detected in artifacts\Verification.'
        }
    }

    $exe = Join-Path $outDir 'FlashMeasure.Verification.exe'
    if (-not (Test-Path $exe)) { throw "Verification executable not found: $exe" }

    if ($Suites.Count -gt 0) {
        $Suites = @($Suites | ForEach-Object { $_ -split '[,\s]+' } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    }
    if ($Suites.Count -eq 0) {
        if ($NonNetworkOnly) {
            $Suites = @(
                '--verify-manual-flow', '--verify-chapters', '--verify-tools',
                '--verify-alignment', '--verify-instrument', '--verify-sdk-features',
                '--verify-sdk-precision', '--verify-software', '--verify-polish',
                '--verify-i18n'
            )
        } else {
            $Suites = @(
                '--verify-manual-flow', '--verify-chapters', '--verify-tools',
                '--verify-alignment', '--verify-instrument', '--verify-sdk-features',
                '--verify-sdk-precision', '--verify-software', '--verify-polish',
                '--verify-i18n', '--verify-comm', '--verify-sim-all', '--verify-tools-gallery'
            )
        }
    }

    Write-Host ("=== 2/2 Running verification suites: {0} ===" -f ($Suites -join ' ')) -ForegroundColor Cyan
    $p = Start-Process -FilePath $exe -ArgumentList $Suites -Wait -PassThru
    $accRoot = Join-Path $outDir 'acceptance'
    $latest = if (Test-Path $accRoot) { Get-ChildItem $accRoot -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1 } else { $null }
    if ($latest) {
        Write-Host "Output folder: $($latest.FullName)" -ForegroundColor Gray
        $errFile = Join-Path $latest.FullName 'error.txt'
        if (Test-Path $errFile) { Get-Content $errFile -Raw | Write-Host -ForegroundColor Red }
    }
    if ($p.ExitCode -ne 0) {
        throw "Verification failed with exit code $($p.ExitCode)."
    }
    Write-Host '[PASS] All requested verification suites succeeded.' -ForegroundColor Green
} finally {
    Pop-Location
}
