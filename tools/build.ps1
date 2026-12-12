param([switch]$Publish)
$ErrorActionPreference='Stop'
$project=Join-Path $PSScriptRoot '../src/FlashMeasure.App/FlashMeasure.App.csproj'
$logs=Join-Path $PSScriptRoot '../artifacts/logs'
$buildRoot=(Join-Path $PSScriptRoot '../artifacts/build/')
$releaseDir=Join-Path $PSScriptRoot '../artifacts/Release'
$lockPath=Join-Path $PSScriptRoot '../.sdk/qivision/sdk.lock.json'
New-Item -ItemType Directory -Force -Path $logs | Out-Null

# Ensure clean commercial publish output: purge legacy DLLs, internal dev docs, verification runs, debug PDBs, and local-only regression fixtures
if ($Publish -and (Test-Path $releaseDir)) {
  foreach ($legacy in @('qivision_runtime_private.dll','VCOMP140.dll','GCBase_MD_VC142_v3_5.dll','GenApi_MD_VC142_v3_5.dll','Log_MD_VC142_v3_5.dll','log4cpp_MD_VC142_v3_5.dll','MathParser_MD_VC142_v3_5.dll','NodeMapData_MD_VC142_v3_5.dll','XmlParser_MD_VC142_v3_5.dll','onnxruntime.dll','ZXing.dll')) {
    $p = Join-Path $releaseDir $legacy
    if (Test-Path $p) { Remove-Item $p -Force }
  }
  foreach ($staleItem in @('acceptance','docs','ALGORITHM_GAPS.md','当前范围与缺口.md','delivery.json','portable.mode','QiVision.Native.xml')) {
    $p = Join-Path $releaseDir $staleItem
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
  }
  Get-ChildItem -Path $releaseDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
  Get-ChildItem -Path $releaseDir -Filter '*.log' -File -ErrorAction SilentlyContinue | Remove-Item -Force
  $samplesRoot = Join-Path $releaseDir 'samples'
  if (Test-Path $samplesRoot) {
    Get-ChildItem -Path $samplesRoot -Directory -ErrorAction SilentlyContinue |
      Where-Object { $_.Name -eq 'local-fixtures' -or $_.Name -like 'local-*' } |
      Remove-Item -Recurse -Force
  }
}

if ($Publish) {
  dotnet publish $project "-p:BaseOutputPath=$buildRoot" '-p:DefaultItemExcludesInProjectFolder=bin/**%3Bobj/**' -c Release -r win-x64 --self-contained false -o $releaseDir *> (Join-Path $logs 'publish.log')
} else {
  dotnet build $project "-p:BaseOutputPath=$buildRoot" '-p:DefaultItemExcludesInProjectFolder=bin/**%3Bobj/**' -c Release *> (Join-Path $logs 'build.log')
}
if($LASTEXITCODE -ne 0){ Get-Content (Join-Path $logs $(if($Publish){'publish.log'}else{'build.log'})) -Tail 45; exit $LASTEXITCODE }

if ($Publish) {
  # Strip debug PDBs & XML doc artifacts produced during publish so artifacts/Release is ship-clean
  Get-ChildItem -Path $releaseDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
  Get-ChildItem -Path $releaseDir -Filter '*.log' -File -ErrorAction SilentlyContinue | Remove-Item -Force
  $xmlDoc = Join-Path $releaseDir 'QiVision.Native.xml'
  if (Test-Path $xmlDoc) { Remove-Item $xmlDoc -Force }

  foreach ($forbidden in @('qivision_runtime_private.dll','VCOMP140.dll','ZXing.dll','ALGORITHM_GAPS.md','当前范围与缺口.md','delivery.json','acceptance')) {
    if (Test-Path (Join-Path $releaseDir $forbidden)) {
      throw "Forbidden dev/legacy artifact found in artifacts/Release: $forbidden"
    }
  }
  $localFixtureLeftovers = Get-ChildItem -Path (Join-Path $releaseDir 'samples') -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'local-fixtures' -or $_.Name -like 'local-*' }
  if ($localFixtureLeftovers) {
    throw "Forbidden local-only sample directories found in artifacts/Release/samples: $(($localFixtureLeftovers | ForEach-Object Name) -join ', ')"
  }
  $sdkApiVer = ''
  $sdkCommit = ''
  $sdkDigest = ''
  $sdkVerifiedCount = 0
  if (Test-Path $lockPath) {
    $lock = Get-Content -Raw $lockPath | ConvertFrom-Json
    $sdkDigest = if ($lock.PSObject.Properties.Name -contains 'combinationDigest') { [string]$lock.combinationDigest } else { '' }
    $sdkFiles = if ($lock.PSObject.Properties.Name -contains 'identity' -and $lock.identity -and ($lock.identity.PSObject.Properties.Name -contains 'files')) {
      $sdkApiVer = [string]$lock.identity.operatorApiVersion
      $sdkCommit = [string]$lock.identity.sourceCommit
      @($lock.identity.files)
    } else {
      @($lock.files)
    }
    if ($sdkFiles.Count -eq 0) { throw "sdk.lock.json contains zero files to verify." }
    foreach ($entry in $sdkFiles) {
      $dst = Join-Path $releaseDir $entry.file
      if (-not (Test-Path $dst)) { throw "Published Form-B SDK file missing from artifacts/Release: $($entry.file)" }
      $len = (Get-Item $dst).Length
      $hash = (Get-FileHash $dst -Algorithm SHA256).Hash.ToLowerInvariant()
      if ($len -ne $entry.byteLength -or $hash -ne $entry.sha256) {
        throw "Published SDK file mismatch against sdk.lock.json: $($entry.file) (len=$len/$($entry.byteLength), sha256=$hash/$($entry.sha256))"
      }
      $sdkVerifiedCount++
    }
  }
  [xml]$projXml = Get-Content -Raw -Encoding UTF8 $project
  $appVer = ($projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
  if (-not $appVer) { $appVer = '1.1.0' }
  $gitCommit = ''
  try { $gitCommit = (git rev-parse --short HEAD 2>$null).Trim() } catch { }
  $manifest = [ordered]@{
    Product = 'FlashMeasure'
    Version = $appVer
    Platform = 'win-x64'
    BuiltAt = (Get-Date).ToString('O')
    GitCommit = $gitCommit
    SdkApiVersion = $sdkApiVer
    SdkSourceCommit = $sdkCommit
    SdkCombinationDigest = $sdkDigest
    SdkVerifiedFiles = $sdkVerifiedCount
    ReleaseExeSha256 = (Get-FileHash (Join-Path $releaseDir 'FlashMeasure.exe') -Algorithm SHA256).Hash
    ApplicationSha256 = (Get-FileHash (Join-Path $releaseDir 'FlashMeasure.dll') -Algorithm SHA256).Hash
    CoreSha256 = (Get-FileHash (Join-Path $releaseDir 'FlashMeasure.Core.dll') -Algorithm SHA256).Hash
  }
  $manifest | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $releaseDir 'release-manifest.json') -Encoding UTF8
}
Write-Host 'Windows x64 Release 已生成。'
