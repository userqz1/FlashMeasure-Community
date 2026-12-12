<#
.SYNOPSIS
    Converts docs/使用说明书.md (with embedded real screenshots in docs/manual-assets/)
    into a publication-grade A4 illustrated PDF manual: docs/闪测工作台使用说明书.pdf
    using headless Chrome/Edge printing.
#>
[CmdletBinding()]
param(
    [string]$InputMarkdown = "",
    [string]$OutputPdf = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($InputMarkdown)) {
    $InputMarkdown = Join-Path $PSScriptRoot "..\docs\使用说明书.md"
}
if ([string]::IsNullOrWhiteSpace($OutputPdf)) {
    $OutputPdf = Join-Path $PSScriptRoot "..\docs\闪测工作台使用说明书.pdf"
}

$mdFull = [System.IO.Path]::GetFullPath($InputMarkdown)
$pdfFull = [System.IO.Path]::GetFullPath($OutputPdf)
$docsDir = Split-Path -Parent $mdFull
if (-not (Test-Path $mdFull)) { throw "Markdown manual not found: $mdFull" }

$browser = @(
    "C:\Program Files\Google\Chrome\Application\chrome.exe",
    "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    "C:\Program Files\Microsoft\Edge\Application\msedge.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $browser) { throw "Neither Chrome nor Edge was found for PDF rendering." }

function Escape-Html([string]$s) {
    if ($null -eq $s) { return "" }
    return $s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace('"', "&quot;")
}

function Format-Inline([string]$s) {
    $h = Escape-Html $s
    # Inline code first (protect content inside backticks)
    $codeTokens = New-Object System.Collections.Generic.List[string]
    $h = [regex]::Replace($h, '`([^`]+)`', {
        param($m)
        $idx = $codeTokens.Count
        $codeTokens.Add("<code>$($m.Groups[1].Value)</code>")
        return "@@CODE$idx@@"
    })
    # Bold + italic
    $h = [regex]::Replace($h, '\*\*([^*]+)\*\*', '<strong>$1</strong>')
    $h = [regex]::Replace($h, '\*([^*]+)\*', '<em>$1</em>')
    # Links [text](href)
    $h = [regex]::Replace($h, '\[([^\]]+)\]\(([^)]+)\)', '<a href="$2">$1</a>')
    # Restore <br> inside tables
    $h = $h.Replace("&lt;br&gt;", "<br/>")
    # Restore code spans
    for ($i = 0; $i -lt $codeTokens.Count; $i++) {
        $h = $h.Replace("@@CODE$i@@", $codeTokens[$i])
    }
    return $h
}

$lines = [System.IO.File]::ReadAllLines($mdFull, [System.Text.Encoding]::UTF8)
$body = New-Object System.Text.StringBuilder
$tocItems = New-Object System.Collections.Generic.List[object]

$inUl = $false
$inOl = $false
$inTable = $false
$inQuote = $false
$skipManualToc = $false
$chapterIdx = 0

function Close-Lists {
    if ($script:inUl) { [void]$script:body.AppendLine("</ul>"); $script:inUl = $false }
    if ($script:inOl) { [void]$script:body.AppendLine("</ol>"); $script:inOl = $false }
}
function Close-Table {
    if ($script:inTable) { [void]$script:body.AppendLine("</tbody></table>"); $script:inTable = $false }
}
function Close-Quote {
    if ($script:inQuote) { [void]$script:body.AppendLine("</blockquote>"); $script:inQuote = $false }
}

for ($i = 0; $i -lt $lines.Length; $i++) {
    $line = $lines[$i]
    $trim = $line.Trim()

    # Skip top H1 (rendered on dedicated Cover Page)
    if ($i -eq 0 -and $trim.StartsWith("# ")) { continue }
    # Skip top blockquote metadata on cover
    if ($i -lt 10 -and $trim.StartsWith("> ")) { continue }

    # Skip hand-written markdown TOC section (we generate a styled visual TOC page!)
    if ($trim -eq "## 目录") { $skipManualToc = $true; continue }
    if ($skipManualToc) {
        if ($trim -eq "---") { $skipManualToc = $false }
        continue
    }

    if ($trim.Length -eq 0) {
        Close-Lists
        Close-Table
        Close-Quote
        continue
    }

    if ($trim -eq "---") {
        Close-Lists; Close-Table; Close-Quote
        continue
    }

    # Blockquote
    if ($trim.StartsWith("> ")) {
        Close-Lists; Close-Table
        if (-not $inQuote) { [void]$body.AppendLine('<blockquote class="callout">'); $inQuote = $true }
        [void]$body.AppendLine("<p>$(Format-Inline $trim.Substring(2))</p>")
        continue
    } else {
        Close-Quote
    }

    # Image figure: ![caption](relpath)
    if ($trim -match '^!\[([^\]]*)\]\(([^)]+)\)$') {
        Close-Lists; Close-Table
        $cap = $Matches[1]
        $rel = $Matches[2]
        $imgPath = [System.IO.Path]::GetFullPath((Join-Path $docsDir $rel))
        if (-not (Test-Path $imgPath)) { throw "Embedded manual image missing: $imgPath" }
        $uri = ([System.Uri]$imgPath).AbsoluteUri
        [void]$body.AppendLine("<figure class='manual-fig'><img src='$uri' alt='$(Escape-Html $cap)'/><figcaption>$(Escape-Html $cap)</figcaption></figure>")
        continue
    }

    # Headings
    if ($trim -match '^(#{2,4})\s+(.+)$') {
        Close-Lists; Close-Table
        $lvl = $Matches[1].Length
        $txt = $Matches[2].Trim()
        if ($lvl -eq 2) {
            $chapterIdx++
            $id = "ch-$chapterIdx"
            $tocItems.Add([PSCustomObject]@{ Id = $id; Title = $txt })
            $pageClass = if ($chapterIdx -gt 1) { " chapter-break" } else { "" }
            [void]$body.AppendLine("<h2 id='$id' class='chapter-h2$pageClass'><span class='ch-accent'></span>$(Format-Inline $txt)</h2>")
        } else {
            [void]$body.AppendLine("<h$lvl>$(Format-Inline $txt)</h$lvl>")
        }
        continue
    }

    # Markdown table (preserve escaped \| inside cells)
    if ($trim.StartsWith("|") -and $trim.EndsWith("|")) {
        Close-Lists
        $protected = $trim.Replace('\|', '@@PIPE@@')
        $cells = $protected.Trim('|').Split('|') | ForEach-Object { $_.Trim().Replace('@@PIPE@@', '|') }
        if (-not $inTable) {
            # Check next line is separator
            if (($i + 1) -lt $lines.Length -and $lines[$i + 1].Trim() -match '^\|[\s:\-\|]+\|$') {
                [void]$body.AppendLine("<table><thead><tr>")
                foreach ($c in $cells) { [void]$body.AppendLine("<th>$(Format-Inline $c)</th>") }
                [void]$body.AppendLine("</tr></thead><tbody>")
                $inTable = $true
                $i++ # skip separator line
                continue
            }
        } else {
            [void]$body.AppendLine("<tr>")
            foreach ($c in $cells) { [void]$body.AppendLine("<td>$(Format-Inline $c)</td>") }
            [void]$body.AppendLine("</tr>")
            continue
        }
    } else {
        Close-Table
    }

    # Unordered list
    if ($line -match '^\s*-\s+(.+)$') {
        if ($inOl) { [void]$body.AppendLine("</ol>"); $inOl = $false }
        if (-not $inUl) { [void]$body.AppendLine("<ul>"); $inUl = $true }
        [void]$body.AppendLine("<li>$(Format-Inline $Matches[1])</li>")
        continue
    }

    # Ordered list (preserve explicit start number across interrupted figures/sub-bullets)
    if ($line -match '^\s*(\d+)\.\s+(.+)$') {
        if ($inUl) { [void]$body.AppendLine("</ul>"); $inUl = $false }
        if (-not $inOl) {
            $startNum = [int]$Matches[1]
            if ($startNum -gt 1) { [void]$body.AppendLine("<ol start='$startNum'>") }
            else { [void]$body.AppendLine("<ol>") }
            $inOl = $true
        }
        [void]$body.AppendLine("<li>$(Format-Inline $Matches[2])</li>")
        continue
    }

    # Plain paragraph
    Close-Lists; Close-Table
    [void]$body.AppendLine("<p>$(Format-Inline $trim)</p>")
}

Close-Lists; Close-Table; Close-Quote

# Build styled TOC HTML
$tocHtml = New-Object System.Text.StringBuilder
$idx = 0
foreach ($item in $tocItems) {
    $idx++
    [void]$tocHtml.AppendLine("<a class='toc-row' href='#$($item.Id)'><span class='toc-num'>0$idx</span><span class='toc-title'>$(Escape-Html $item.Title)</span></a>")
}

$heroImgPath = [System.IO.Path]::GetFullPath((Join-Path $docsDir "manual-assets\03-setup-workbench.png"))
$heroBlock = if (Test-Path $heroImgPath) { "<div class='cover-hero'><img src='$( ([System.Uri]$heroImgPath).AbsoluteUri )' alt='闪测工作台实机界面'/></div>" } else { "" }
$buildDate = (Get-Date).ToString("yyyy-MM-dd")

$html = @"
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8"/>
<title>闪测工作台（FlashMeasure）完整使用说明书</title>
<style>
  @page {
    size: A4 portrait;
    margin: 15mm 14mm 16mm 14mm;
    @top-left {
      content: "FLASH MEASURE · 闪测工作台标准使用说明书";
      font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif;
      font-size: 8pt;
      color: #64748B;
    }
    @top-right {
      content: "Windows x64 · QiVision 2.2.0";
      font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif;
      font-size: 8pt;
      color: #64748B;
    }
    @bottom-center {
      content: "第 " counter(page) " 页 / 共 " counter(pages) " 页";
      font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif;
      font-size: 8.5pt;
      color: #475569;
    }
  }
  @page :first {
    margin: 0;
    @top-left { content: none; }
    @top-right { content: none; }
    @bottom-center { content: none; }
  }

  * { box-sizing: border-box; }
  body {
    margin: 0;
    padding: 0;
    font-family: "Microsoft YaHei UI", "PingFang SC", "Segoe UI", sans-serif;
    font-size: 9.6pt;
    line-height: 1.58;
    color: #1E293B;
    background: #FFFFFF;
  }

  /* Cover Page */
  .cover {
    width: 210mm;
    height: 297mm;
    background: linear-gradient(160deg, #171D26 0%, #232C3A 52%, #1B2330 100%);
    color: #FFFFFF;
    padding: 22mm 18mm 18mm 18mm;
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    page-break-after: always;
    position: relative;
    overflow: hidden;
  }
  .cover-top-bar {
    display: flex;
    align-items: center;
    gap: 10px;
    border-bottom: 1px solid rgba(255,255,255,0.16);
    padding-bottom: 12px;
  }
  .cover-accent-pill {
    width: 6px;
    height: 26px;
    background: #EA8322;
    border-radius: 2px;
  }
  .cover-brand {
    font-size: 14pt;
    font-weight: 700;
    letter-spacing: 1.4px;
    color: #F8FAFC;
  }
  .cover-subbrand {
    font-size: 10pt;
    color: #94A3B8;
    margin-left: auto;
  }
  .cover-title-block {
    margin-top: 14mm;
  }
  .cover-kicker {
    display: inline-block;
    background: rgba(234, 131, 34, 0.22);
    border: 1px solid #EA8322;
    color: #FDBA74;
    font-size: 9.5pt;
    font-weight: 600;
    padding: 4px 12px;
    border-radius: 999px;
    letter-spacing: 0.6px;
    margin-bottom: 12px;
  }
  .cover h1 {
    font-size: 30pt;
    line-height: 1.22;
    margin: 0 0 10px 0;
    font-weight: 700;
    color: #FFFFFF;
  }
  .cover-subtitle {
    font-size: 12.5pt;
    color: #CBD5E1;
    margin: 0;
    max-width: 165mm;
    line-height: 1.65;
  }
  .cover-hero {
    margin: 12mm 0 8mm 0;
    border-radius: 8px;
    overflow: hidden;
    border: 1.5px solid rgba(148, 163, 184, 0.35);
    box-shadow: 0 14px 34px rgba(0,0,0,0.45);
    background: #0F172A;
  }
  .cover-hero img {
    display: block;
    width: 100%;
    height: auto;
  }
  .cover-meta {
    display: grid;
    grid-template-columns: repeat(3, 1fr);
    gap: 10px;
    border-top: 1px solid rgba(255,255,255,0.16);
    padding-top: 12px;
  }
  .cover-meta-card {
    background: rgba(255,255,255,0.06);
    border: 1px solid rgba(255,255,255,0.12);
    border-radius: 5px;
    padding: 8px 11px;
  }
  .cover-meta-label { font-size: 8pt; color: #94A3B8; margin-bottom: 2px; }
  .cover-meta-val { font-size: 9.5pt; font-weight: 600; color: #F1F5F9; }

  /* TOC Page */
  .toc-page {
    page-break-after: always;
    padding-top: 6mm;
  }
  .toc-heading {
    font-size: 18pt;
    font-weight: 700;
    color: #0F172A;
    border-left: 5px solid #2E9B4B;
    padding-left: 12px;
    margin: 0 0 6px 0;
  }
  .toc-note {
    font-size: 9.2pt;
    color: #475569;
    margin: 0 0 16px 0;
  }
  .toc-list {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .toc-row {
    display: flex;
    align-items: center;
    gap: 12px;
    padding: 10px 14px;
    background: #F8FAFC;
    border: 1px solid #DCE3EC;
    border-radius: 6px;
    text-decoration: none;
    color: #1E293B;
  }
  .toc-num {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 28px;
    height: 24px;
    border-radius: 4px;
    background: #1E3A5F;
    color: #FFFFFF;
    font-weight: 700;
    font-size: 9pt;
    font-family: Consolas, monospace;
  }
  .toc-title {
    font-size: 10.8pt;
    font-weight: 600;
  }
  .toc-highlights {
    margin-top: 18px;
    padding: 12px 14px;
    background: #EEF6FF;
    border: 1px solid #BFD7F2;
    border-radius: 6px;
    font-size: 9pt;
    color: #1E3A5F;
    line-height: 1.65;
  }

  /* Chapters & Headings */
  .chapter-h2 {
    font-size: 15.5pt;
    font-weight: 700;
    color: #0F172A;
    background: linear-gradient(90deg, #F1F5F9 0%, #FFFFFF 100%);
    border-left: 5px solid #2E9B4B;
    border-bottom: 1px solid #CBD5E1;
    padding: 7px 12px;
    margin: 0 0 11px 0;
    break-after: avoid;
  }
  .chapter-break { page-break-before: always; }
  h3 {
    font-size: 11.4pt;
    font-weight: 700;
    color: #1E3A5F;
    margin: 13px 0 6px 0;
    padding-bottom: 3px;
    border-bottom: 1px solid #E2E8F0;
    break-after: avoid;
  }
  h4 {
    font-size: 10.2pt;
    font-weight: 700;
    color: #334155;
    margin: 10px 0 4px 0;
    break-after: avoid;
  }
  p { margin: 5px 0 7px 0; text-align: justify; }
  ul, ol { margin: 4px 0 8px 0; padding-left: 20px; }
  li { margin: 3px 0; }
  strong { color: #0F172A; }
  code {
    font-family: Consolas, "Microsoft YaHei UI", monospace;
    font-size: 8.6pt;
    background: #F1F5F9;
    border: 1px solid #DCE3EC;
    border-radius: 3px;
    padding: 0.5px 4px;
    color: #0F4C81;
  }

  /* Callout box */
  .callout {
    margin: 8px 0 10px 0;
    padding: 8px 12px;
    background: #F0F7FF;
    border-left: 4px solid #2563EB;
    border-radius: 0 5px 5px 0;
    color: #1E3A5F;
    font-size: 9pt;
    break-inside: avoid;
  }
  .callout p { margin: 2px 0; }

  /* Tables */
  table {
    width: 100%;
    border-collapse: collapse;
    margin: 7px 0 11px 0;
    font-size: 8.7pt;
    line-height: 1.48;
    break-inside: auto;
  }
  thead { display: table-header-group; }
  tr { break-inside: avoid; }
  th {
    background: #1E293B;
    color: #FFFFFF;
    font-weight: 600;
    text-align: left;
    padding: 6px 8px;
    border: 1px solid #334155;
  }
  td {
    padding: 5.5px 8px;
    border: 1px solid #CBD5E1;
    vertical-align: top;
  }
  tbody tr:nth-child(even) { background: #F8FAFC; }

  /* Figures / Screenshots */
  figure.manual-fig {
    margin: 9px 0 12px 0;
    padding: 6px;
    background: #F8FAFC;
    border: 1px solid #CBD5E1;
    border-radius: 5px;
    text-align: center;
    break-inside: avoid;
    page-break-inside: avoid;
  }
  figure.manual-fig img {
    display: block;
    margin: 0 auto;
    max-width: 100%;
    max-height: 112mm;
    width: auto;
    height: auto;
    border: 1px solid #94A3B8;
    border-radius: 2px;
  }
  figure.manual-fig figcaption {
    margin-top: 5px;
    font-size: 8.5pt;
    font-weight: 600;
    color: #334155;
  }
</style>
</head>
<body>
  <!-- COVER PAGE -->
  <section class="cover">
    <div>
      <div class="cover-top-bar">
        <div class="cover-accent-pill"></div>
        <div class="cover-brand">FLASH MEASURE · 闪测工作台</div>
        <div class="cover-subbrand">二维光学影像尺寸测量系统</div>
      </div>
      <div class="cover-title-block">
        <div class="cover-kicker">OFFICIAL USER MANUAL · 完整图文操作手册</div>
        <h1>闪测工作台<br/>标准使用说明书</h1>
        <p class="cover-subtitle">涵盖六大工作场景、智能亚像素自动吸附、模板特征实时绿线预览、光学标定、几何公差（GD&amp;T）、SPC 过程能力分析与 PLC / MES 工业通信协议。全书 34 幅实机截图均与当前发行版逐项核对。</p>
      </div>
      $heroBlock
    </div>
    <div class="cover-meta">
      <div class="cover-meta-card">
        <div class="cover-meta-label">运行平台</div>
        <div class="cover-meta-val">Windows 10/11 x64 (.NET 8)</div>
      </div>
      <div class="cover-meta-card">
        <div class="cover-meta-label">视觉测量引擎</div>
        <div class="cover-meta-val">QiVision SDK 2.2.0</div>
      </div>
      <div class="cover-meta-card">
        <div class="cover-meta-label">手册核验日期</div>
        <div class="cover-meta-val">$buildDate · 实机对齐版</div>
      </div>
    </div>
  </section>

  <!-- TABLE OF CONTENTS -->
  <section class="toc-page">
    <h1 class="toc-heading">手册目录</h1>
    <p class="toc-note">本手册按“从认识界面 → 编写程序 → 产线批量测量 → SPC 统计报告 → PLC 联机集成”的自然作业顺序编排，共 9 章、34 幅实机截图。</p>
    <div class="toc-list">
      $($tocHtml.ToString())
    </div>
    <div class="toc-highlights">
      <strong>快速查阅提示：</strong><br/>
      • <strong>首次体验 / 新手上手</strong>：先看第 1～3 章，用内置示例图 5 分钟跑通「测量设定 → 连续测量 → 统计分析」。<br/>
      • <strong>工艺工程师编程调参</strong>：重点查阅第 4 章（标定、注册定位图样绿线预览、新版三页参数窗口、公式函数与公差表）。<br/>
      • <strong>产线操作员与品管</strong>：重点查阅第 6～7 章（连续测量、多工件/多型号自动识别、Cp/Cpk 统计与检验报告）。<br/>
      • <strong>自动化集成工程师</strong>：直接翻至第 8 章查看 TCP ASCII、Modbus-TCP 寄存器地址表与 HTTP REST API 规范。
    </div>
  </section>

  <!-- MAIN MANUAL CONTENT -->
  <main>
    $($body.ToString())
  </main>
</body>
</html>
"@

$tmpHtml = Join-Path $env:TEMP "flashmeasure-manual-print.html"
[System.IO.File]::WriteAllText($tmpHtml, $html, (New-Object System.Text.UTF8Encoding($false)))
$htmlUri = ([System.Uri]$tmpHtml).AbsoluteUri

Write-Host "Rendering PDF with $browser ..."
$args = @(
    "--headless=new",
    "--disable-gpu",
    "--no-sandbox",
    "--allow-file-access-from-files",
    "--print-to-pdf=$pdfFull",
    "--print-to-pdf-no-header",
    $htmlUri
)
$proc = Start-Process -FilePath $browser -ArgumentList $args -Wait -PassThru -NoNewWindow
if ($proc.ExitCode -ne 0 -or -not (Test-Path $pdfFull)) {
    throw "PDF generation failed (ExitCode=$($proc.ExitCode))."
}

$sizeMb = [Math]::Round((Get-Item $pdfFull).Length / 1MB, 2)
Write-Host "[PASS] Generated illustrated PDF manual: $pdfFull ($sizeMb MB)"
