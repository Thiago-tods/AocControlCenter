<#
.SYNOPSIS  Generates src/AocControlCenter.App/Assets/app.ico (and a 256 px PNG for documentation) from code, so the icon is reproducible.
.NOTES     Original artwork: a rounded violet tile (the app accent color) with a white monitor outline. No third-party artwork or logos.
#>
param([string]$OutDir = (Join-Path $PSScriptRoot '..\src\AocControlCenter.App\Assets'))
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
    $s = [double]$size
    $r = $s * 0.22
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $m = $s * 0.04; $w = $s - 2 * $m
    $path.AddArc($m, $m, 2 * $r, 2 * $r, 180, 90); $path.AddArc($m + $w - 2 * $r, $m, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($m + $w - 2 * $r, $m + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90); $path.AddArc($m, $m + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90); $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new(0, 0)), ([System.Drawing.PointF]::new($s, $s)), ([System.Drawing.ColorTranslator]::FromHtml('#A27CF8')), ([System.Drawing.ColorTranslator]::FromHtml('#7C3AED'))
    $g.FillPath($brush, $path)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single][Math]::Max(1.2, $s * 0.07))
    $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $sx = $s * 0.24; $sy = $s * 0.27; $sw = $s * 0.52; $sh = $s * 0.34
    $g.DrawRectangle($pen, $sx, $sy, $sw, $sh)
    $g.DrawLine($pen, $s * 0.5, $sy + $sh, $s * 0.5, $s * 0.72)
    $g.DrawLine($pen, $s * 0.36, $s * 0.74, $s * 0.64, $s * 0.74)
    $dot = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.FillEllipse($dot, $s * 0.5 - $s * 0.05, $sy + $sh / 2 - $s * 0.05, $s * 0.10, $s * 0.10)
    $g.Dispose(); return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($z in $sizes) { $b = New-Frame $z; $ms = New-Object System.IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); if ($z -eq 256) { $b.Save((Join-Path $OutDir 'app-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }; $b.Dispose(); ,$ms.ToArray() }

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $z = $sizes[$i]; $len = $pngs[$i].Length
    $bw.Write([byte]($(if ($z -ge 256) { 0 } else { $z }))); $bw.Write([byte]($(if ($z -ge 256) { 0 } else { $z })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$len); $bw.Write([uint32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'app.ico'), $out.ToArray())
Write-Host "Wrote $(Join-Path $OutDir 'app.ico')"

# Installer branding images (same artwork): large side panel and small header image.
$installerDir = Join-Path $PSScriptRoot '..\installer'
New-Item -ItemType Directory -Force $installerDir | Out-Null
function New-Panel([int]$w, [int]$h, [int]$iconSize, [string]$path) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.Point]::new(0, 0)), ([System.Drawing.Point]::new(0, $h)), ([System.Drawing.ColorTranslator]::FromHtml('#2D2447')), ([System.Drawing.ColorTranslator]::FromHtml('#141418'))
    $g.FillRectangle($brush, 0, 0, $w, $h)
    $icon = New-Frame 256
    $g.DrawImage($icon, [int](($w - $iconSize) / 2), [int]([Math]::Min(24, ($h - $iconSize) / 2)), $iconSize, $iconSize)
    $g.Dispose(); $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Bmp); $bmp.Dispose()
}
New-Panel 164 314 120 (Join-Path $installerDir 'wizard-large.bmp')
New-Panel 55 55 48 (Join-Path $installerDir 'wizard-small.bmp')
Write-Host "Wrote installer images to $installerDir"
