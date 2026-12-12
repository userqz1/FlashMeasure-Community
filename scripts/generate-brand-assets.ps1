# Generates crisp multi-resolution Windows .ico, 256px logo PNG, and Inno Setup wizard bitmaps
# Classic Industrial Instrument palette: Charcoal Metal (#262B33) + Crisp Silver + Precision Orange (#EA8322)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$appAssets = Join-Path $root 'src\FlashMeasure.App\Assets'
$instAssets = Join-Path $root 'installer\assets'
New-Item -ItemType Directory -Force -Path $appAssets, $instAssets | Out-Null

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-BrandIcon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $pad = $s * 0.05
    $box = $s - $pad * 2
    $rad = $box * 0.14

    # 1. Brushed charcoal instrument body
    $bgPath = New-RoundedRectPath $pad $pad $box $box $rad
    $bgGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new($pad, $pad),
        [System.Drawing.PointF]::new($pad, $pad + $box),
        [System.Drawing.Color]::FromArgb(255, 62, 68, 78),
        [System.Drawing.Color]::FromArgb(255, 26, 30, 36))
    $g.FillPath($bgGrad, $bgPath)

    # Metallic bevel rim
    $rimPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(180, 148, 158, 172), [Math]::Max(1.0, $s * 0.022))
    $g.DrawPath($rimPen, $bgPath)

    $cx = $s * 0.5
    $cy = $s * 0.5

    # 2. Corner precision framing marks
    if ($size -ge 24) {
        $brPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(140, 180, 190, 202), [Math]::Max(1.0, $s * 0.028))
        $m = $s * 0.175
        $arm = $s * 0.105
        $g.DrawLine($brPen, $m, $m + $arm, $m, $m); $g.DrawLine($brPen, $m, $m, $m + $arm, $m)
        $g.DrawLine($brPen, $s - $m - $arm, $m, $s - $m, $m); $g.DrawLine($brPen, $s - $m, $m, $s - $m, $m + $arm)
        $g.DrawLine($brPen, $m, $s - $m - $arm, $m, $s - $m); $g.DrawLine($brPen, $m, $s - $m, $m + $arm, $s - $m)
        $g.DrawLine($brPen, $s - $m - $arm, $s - $m, $s - $m, $s - $m); $g.DrawLine($brPen, $s - $m, $s - $m - $arm, $s - $m, $s - $m)
        $brPen.Dispose()
    }

    # 3. Crisp white optical lens ring
    $ringR = $s * 0.275
    $ringStroke = [Math]::Max(1.6, $s * 0.056)
    $whitePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(245, 238, 242, 247), $ringStroke)
    $g.DrawEllipse($whitePen, $cx - $ringR, $cy - $ringR, $ringR * 2, $ringR * 2)

    # 4. 4 surgical crosshair ticks
    $tickIn = $ringR - $s * 0.065
    $tickOut = $ringR + $s * 0.09
    $tickPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(240, 214, 220, 228), [Math]::Max(1.2, $s * 0.04))
    $g.DrawLine($tickPen, $cx, $cy - $tickOut, $cx, $cy - $tickIn)
    $g.DrawLine($tickPen, $cx, $cy + $tickIn, $cx, $cy + $tickOut)
    $g.DrawLine($tickPen, $cx - $tickOut, $cy, $cx - $tickIn, $cy)
    $g.DrawLine($tickPen, $cx + $tickIn, $cy, $cx + $tickOut, $cy)

    # 5. Industrial amber-orange measurement chord & center target
    $accent = [System.Drawing.Color]::FromArgb(255, 234, 131, 34)
    $diagR = $ringR * 0.62
    $d = [float]($diagR / [Math]::Sqrt(2.0))
    $accentPen = New-Object System.Drawing.Pen($accent, [Math]::Max(1.3, $s * 0.042))
    $g.DrawLine($accentPen, $cx - $d, $cy + $d, $cx + $d, $cy - $d)

    $dotR = [Math]::Max(1.6, $s * 0.06)
    $dotBrush = New-Object System.Drawing.SolidBrush($accent)
    $g.FillEllipse($dotBrush, $cx - $dotR, $cy - $dotR, $dotR * 2, $dotR * 2)
    if ($size -ge 32) {
        $coreR = $dotR * 0.42
        $g.FillEllipse([System.Drawing.Brushes]::White, $cx - $coreR, $cy - $coreR, $coreR * 2, $coreR * 2)
    }

    $dotBrush.Dispose(); $accentPen.Dispose(); $tickPen.Dispose()
    $whitePen.Dispose(); $rimPen.Dispose(); $bgGrad.Dispose(); $bgPath.Dispose()
    $g.Dispose()
    return $bmp
}

$logo256 = Render-BrandIcon 256
$logo256.Save((Join-Path $appAssets 'logo_256.png'), [System.Drawing.Imaging.ImageFormat]::Png)

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngBlobs = @()
foreach ($sz in $sizes) {
    $b = if ($sz -eq 256) { $logo256 } else { Render-BrandIcon $sz }
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngBlobs += ,($sz, $ms.ToArray())
    $ms.Dispose()
    if ($sz -ne 256) { $b.Dispose() }
}

$icoPath = Join-Path $appAssets 'app.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$pngBlobs.Count)
$offset = 6 + 16 * $pngBlobs.Count
foreach ($entry in $pngBlobs) {
    $sz = [int]$entry[0]
    $bytes = [byte[]]$entry[1]
    $dimByte = [byte]0
    if ($sz -lt 256) { $dimByte = [byte]$sz }
    $bw.Write($dimByte); $bw.Write($dimByte); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length); $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($entry in $pngBlobs) { $bw.Write([byte[]]$entry[1]) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

# Inno Setup sidebar (164 x 314, classic dark charcoal instrument panel + orange accent)
$sideBmp = New-Object System.Drawing.Bitmap(164, 314, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$sg = [System.Drawing.Graphics]::FromImage($sideBmp)
$sg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
$sg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit
$sideGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    [System.Drawing.Point]::new(0, 0), [System.Drawing.Point]::new(0, 314),
    [System.Drawing.Color]::FromArgb(255, 44, 49, 57),
    [System.Drawing.Color]::FromArgb(255, 22, 25, 30))
$sg.FillRectangle($sideGrad, 0, 0, 164, 314)
$accentBarTop = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 234, 131, 34))
$sg.FillRectangle($accentBarTop, 0, 0, 164, 4)
$sg.DrawImage($logo256, 44, 42, 76, 76)
$titleFont = New-Object System.Drawing.Font('Segoe UI', 11.5, [System.Drawing.FontStyle]::Bold)
$subFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 9.5, [System.Drawing.FontStyle]::Regular)
$verFont = New-Object System.Drawing.Font('Consolas', 8.5, [System.Drawing.FontStyle]::Regular)
$sf = New-Object System.Drawing.StringFormat; $sf.Alignment = [System.Drawing.StringAlignment]::Center
$sg.DrawString('FLASH MEASURE', $titleFont, [System.Drawing.Brushes]::White, [System.Drawing.RectangleF]::new(6, 132, 152, 22), $sf)
$subBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(220, 210, 216, 224))
$sg.DrawString('闪测工作台', $subFont, $subBrush, [System.Drawing.RectangleF]::new(6, 156, 152, 22), $sf)
$sg.FillRectangle($accentBarTop, 62, 186, 40, 2.5)
$mutedBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(180, 164, 174, 188))
$sg.DrawString('2D Optical Metrology', $verFont, $mutedBrush, [System.Drawing.RectangleF]::new(6, 198, 152, 18), $sf)
$sg.DrawString('Version 1.0.0 · x64', $verFont, $mutedBrush, [System.Drawing.RectangleF]::new(6, 282, 152, 18), $sf)
$sideBmp.Save((Join-Path $instAssets 'wizard_side.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp)
$mutedBrush.Dispose(); $subBrush.Dispose(); $accentBarTop.Dispose()
$titleFont.Dispose(); $subFont.Dispose(); $verFont.Dispose(); $sf.Dispose()
$sideGrad.Dispose(); $sg.Dispose(); $sideBmp.Dispose()

# Inno Setup small header bitmap (55 x 58)
$smallBmp = New-Object System.Drawing.Bitmap(55, 58, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$smg = [System.Drawing.Graphics]::FromImage($smallBmp)
$smg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
$smg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$smg.Clear([System.Drawing.Color]::White)
$smg.DrawImage($logo256, 4, 5, 47, 47)
$smallBmp.Save((Join-Path $instAssets 'wizard_small.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp)
$smg.Dispose(); $smallBmp.Dispose()
$logo256.Dispose()

Write-Output "Regenerated classic industrial brand assets."
