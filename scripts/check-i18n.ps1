<#
.SYNOPSIS
    Commercial i18n CI check for FlashMeasure external locale packs (locales/*.json).
    Verifies:
      1. JSON syntax & required metadata (code, displayName, shortBadge)
      2. 100% semantic key parity against locales/zh-CN.json
      3. {0}/{1} format placeholder parity across all languages
      4. Zero stray CJK characters inside en-US.json translations
      5. Optional -ScanSource mode to list Chinese XAML UI attributes not yet in en-US.json uiMap
#>
param(
    [switch]$ScanSource
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$localesDir = Join-Path $repoRoot 'locales'
$issues = New-Object System.Collections.Generic.List[string]

if (-not (Test-Path $localesDir)) {
    Write-Error "locales directory not found: $localesDir"
    exit 1
}

$files = Get-ChildItem -Path $localesDir -Filter '*.json' | Sort-Object Name
$packs = @{}
foreach ($f in $files) {
    try {
        $obj = Get-Content -Path $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        if ([string]::IsNullOrWhiteSpace($obj.code)) { $issues.Add("[$($f.Name)] Missing 'code'") }
        if ([string]::IsNullOrWhiteSpace($obj.displayName)) { $issues.Add("[$($f.Name)] Missing 'displayName'") }
        if ([string]::IsNullOrWhiteSpace($obj.shortBadge)) { $issues.Add("[$($f.Name)] Missing 'shortBadge'") }
        $packs[$obj.code] = $obj
    }
    catch {
        $issues.Add("[$($f.Name)] JSON parse error: $($_.Exception.Message)")
    }
}

if (-not $packs.ContainsKey('zh-CN')) {
    Write-Error "Base locale zh-CN.json is missing!"
    exit 1
}

function Get-PropMap($psObj) {
    $map = [ordered]@{}
    if ($null -ne $psObj) {
        foreach ($p in $psObj.PSObject.Properties) { $map[$p.Name] = [string]$p.Value }
    }
    return $map
}

function Get-Placeholders([string]$s) {
    $set = New-Object System.Collections.Generic.HashSet[int]
    $rx = [regex]'(?<!\{)\{(\d+)(?:,[^}:]+)?(?::[^}]+)?\}(?!\})'
    foreach ($m in $rx.Matches($s)) { [void]$set.Add([int]$m.Groups[1].Value) }
    return ($set | Sort-Object) -join ','
}

function Has-Cjk([string]$s) {
    return [regex]::IsMatch($s, '[\u4E00-\u9FFF]')
}

$baseStrings = Get-PropMap $packs['zh-CN'].strings
Write-Host "Base locale zh-CN: $($baseStrings.Count) semantic keys. Loaded packs: $($packs.Keys -join ', ')"

foreach ($code in ($packs.Keys | Sort-Object)) {
    $strMap = Get-PropMap $packs[$code].strings
    foreach ($k in $strMap.Keys) {
        if ([string]::IsNullOrWhiteSpace($strMap[$k])) { $issues.Add("[$code] Empty value for key '$k'") }
    }
    if ($code -eq 'zh-CN') { continue }

    foreach ($k in $baseStrings.Keys) {
        if (-not $strMap.Contains($k)) { $issues.Add("[$code] Missing key: '$k'") }
    }
    foreach ($k in $strMap.Keys) {
        if (-not $baseStrings.Contains($k)) { $issues.Add("[$code] Orphan key not in zh-CN: '$k'") }
    }
    foreach ($k in $baseStrings.Keys) {
        if ($strMap.Contains($k)) {
            $pBase = Get-Placeholders $baseStrings[$k]
            $pCur  = Get-Placeholders $strMap[$k]
            if ($pBase -ne $pCur) {
                $issues.Add("[$code] Placeholder mismatch on '$k': zh-CN={$pBase} vs $code={$pCur}")
            }
        }
    }
    if ($code -eq 'en-US') {
        foreach ($k in $strMap.Keys) {
            if (Has-Cjk $strMap[$k]) { $issues.Add("[en-US] CJK leak in strings['$k']: $($strMap[$k])") }
        }
        $uiMap = Get-PropMap $packs[$code].uiMap
        foreach ($k in $uiMap.Keys) {
            if ([string]::IsNullOrWhiteSpace($uiMap[$k])) { $issues.Add("[en-US] Empty uiMap value for '$k'") }
            elseif ($k -ne '界面语言 (Language)' -and (Has-Cjk $uiMap[$k])) { $issues.Add("[en-US] CJK leak in uiMap['$k']: $($uiMap[$k])") }
        }
    }
}

if ($ScanSource) {
    $xamlFiles = Get-ChildItem -Path (Join-Path $repoRoot 'src\FlashMeasure.App') -Filter '*.xaml' -Recurse
    $csFiles = Get-ChildItem -Path (Join-Path $repoRoot 'src\FlashMeasure.App') -Filter '*.cs' -Recurse
    $attrRx = [regex]'(?:Content|Header|Text|ToolTip|Title)="([^"]*[\u4E00-\u9FFF][^"]*)"'
    $inlineLRx = [regex]'UiStrings\.L\(\s*"([^"]*[\u4E00-\u9FFF][^"]*)"\s*,\s*"([^"]+)"\s*\)'
    $tileRx = [regex]'Tile\([^,]+,\s*"[^"]+"\s*,\s*"([^"]*[\u4E00-\u9FFF][^"]*)"\s*,\s*"([^"]+)"\s*\)'

    $xamlLiterals = New-Object System.Collections.Generic.HashSet[string]
    foreach ($xf in $xamlFiles) {
        $content = Get-Content -Path $xf.FullName -Raw -Encoding UTF8
        foreach ($m in $attrRx.Matches($content)) {
            $val = $m.Groups[1].Value.Trim().Replace('&#10;', "`n").Replace('&#x0a;', "`n").Replace('&#x0A;', "`n").Replace('&amp;', '&')
            if ($val -like '*{*') { continue }
            if ($val -match "`n" -and ($val -split "`n" | Where-Object { $_.Length -eq 1 }).Count -ge 3) { continue }
            [void]$xamlLiterals.Add($val)
        }
    }

    $inlineLiterals = New-Object System.Collections.Generic.HashSet[string]
    foreach ($cf in $csFiles) {
        $content = Get-Content -Path $cf.FullName -Raw -Encoding UTF8
        foreach ($rx in @($inlineLRx, $tileRx)) {
            foreach ($m in $rx.Matches($content)) {
                $val = $m.Groups[1].Value.Trim().Replace('\n', "`n")
                if ($val -like '*{*') { continue }
                [void]$inlineLiterals.Add($val)
            }
        }
    }

    foreach ($code in ($packs.Keys | Sort-Object)) {
        if ($code -eq 'zh-CN') { continue }
        $uiMap = Get-PropMap $packs[$code].uiMap
        $missingXaml = New-Object System.Collections.Generic.List[string]
        foreach ($lit in $xamlLiterals) {
            if (-not $uiMap.Contains($lit)) { $missingXaml.Add($lit) }
        }
        $missingInline = New-Object System.Collections.Generic.List[string]
        foreach ($lit in $inlineLiterals) {
            if (-not $uiMap.Contains($lit)) { $missingInline.Add($lit) }
        }
        if ($missingXaml.Count -gt 0) {
            $issues.Add("[$code] Missing $($missingXaml.Count) XAML Chinese literals in uiMap (first: $($missingXaml[0]))")
            foreach ($s in ($missingXaml | Sort-Object | Select-Object -First 20)) { Write-Host "  [$code XAML missing] $s" -ForegroundColor Yellow }
        }
        if ($missingInline.Count -gt 0) {
            $issues.Add("[$code] Missing $($missingInline.Count) UiStrings.L/Tile Chinese literals in uiMap (first: $($missingInline[0]))")
            foreach ($s in ($missingInline | Sort-Object | Select-Object -First 20)) { Write-Host "  [$code Inline missing] $s" -ForegroundColor Yellow }
        }
        if ($missingXaml.Count -eq 0 -and $missingInline.Count -eq 0) {
            Write-Host "[ScanSource][$code] 100% of XAML ($($xamlLiterals.Count)) + UiStrings.L/Tile ($($inlineLiterals.Count)) literals are covered!" -ForegroundColor Green
        }
    }
}

if ($issues.Count -gt 0) {
    Write-Host "`n[FAIL] Found $($issues.Count) i18n issues:" -ForegroundColor Red
    foreach ($i in $issues) { Write-Host "  - $i" -ForegroundColor Red }
    exit 1
}

Write-Host "[PASS] All external locale packs passed schema, key parity, placeholder parity, and CJK checks." -ForegroundColor Green
exit 0
