<#
.SYNOPSIS
    Generates DictaKey's icons (src\DictaKey\Assets\*.ico) with System.Drawing.
.DESCRIPTION
    A white microphone on a colored circle:
      ready     - blue
      dictating - red
      paused    - gray, with a slash
    Each .ico contains PNG-compressed images in several sizes. Run with Windows PowerShell 5.1.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot '..\src\DictaKey\Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function New-IconPng([int]$size, [System.Drawing.Color]$background, [bool]$slash) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [double]$size
    # Background circle
    $bg = New-Object System.Drawing.SolidBrush $background
    $g.FillEllipse($bg, [float]0, [float]0, [float]($s - 0.5), [float]($s - 0.5))

    $white = [System.Drawing.Color]::White
    $brush = New-Object System.Drawing.SolidBrush $white
    $stroke = [Math]::Max(1.0, $s * 0.085)
    $pen = New-Object System.Drawing.Pen $white, ([float]$stroke)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    # Microphone capsule
    $cw = $s * 0.26; $ch = $s * 0.40
    $cx = ($s - $cw) / 2; $cy = $s * 0.17
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = $cw
    $path.AddArc([float]$cx, [float]$cy, [float]$r, [float]$r, 180, 180)
    $path.AddArc([float]$cx, [float]($cy + $ch - $r), [float]$r, [float]$r, 0, 180)
    $path.CloseFigure()
    $g.FillPath($brush, $path)

    # Holder arc, stem, base
    $aw = $s * 0.44; $ax = ($s - $aw) / 2; $ay = $s * 0.30
    $g.DrawArc($pen, [float]$ax, [float]$ay, [float]$aw, [float]($s * 0.36), 0, 180)
    $stemTop = $ay + $s * 0.36
    $g.DrawLine($pen, [float]($s / 2), [float]$stemTop, [float]($s / 2), [float]($s * 0.82))
    $g.DrawLine($pen, [float]($s * 0.36), [float]($s * 0.82), [float]($s * 0.64), [float]($s * 0.82))

    if ($slash) {
        $slashPen = New-Object System.Drawing.Pen $white, ([float]($stroke * 1.1))
        $slashPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $slashPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $g.DrawLine($slashPen, [float]($s * 0.22), [float]($s * 0.22), [float]($s * 0.78), [float]($s * 0.78))
    }

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

function Write-Ico([string]$file, [int[]]$sizes, [System.Drawing.Color]$background, [bool]$slash) {
    $images = foreach ($size in $sizes) { , (New-IconPng $size $background $slash) }
    $out = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $out
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)   # ICONDIR
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
        $w.Write([byte]$dim); $w.Write([byte]$dim)          # width, height (0 = 256)
        $w.Write([byte]0); $w.Write([byte]0)                # colors, reserved
        $w.Write([uint16]1); $w.Write([uint16]32)           # planes, bit count
        $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($img in $images) { $w.Write($img) }
    $w.Flush()
    [System.IO.File]::WriteAllBytes($file, $out.ToArray())
    Write-Host "Wrote $file"
}

$blue = [System.Drawing.Color]::FromArgb(255, 47, 109, 181)
$red = [System.Drawing.Color]::FromArgb(255, 214, 48, 49)
$gray = [System.Drawing.Color]::FromArgb(255, 120, 120, 120)

$traySizes = 16, 20, 24, 32, 40, 48, 64
Write-Ico (Join-Path $assets 'ready.ico') $traySizes $blue $false
Write-Ico (Join-Path $assets 'dictating.ico') $traySizes $red $false
Write-Ico (Join-Path $assets 'paused.ico') $traySizes $gray $true
Write-Ico (Join-Path $assets 'app.ico') (16, 20, 24, 32, 48, 64, 128, 256) $blue $false
