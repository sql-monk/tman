# Generates TMan\Assets\tman.ico (multi-size, PNG-compressed entries) and a preview strip.
# Colours follow the classic Windows Task Manager: black screen, dark green grid, bright green graph.
# Usage: pwsh tools\make-icon.ps1 [-Preview <png>]
param([string]$Preview)

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'TMan\Assets\tman.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

# Pulse line on a 256-unit grid
$pulse = @(@(30, 150), @(78, 150), @(98, 118), @(120, 192), @(148, 62), @(172, 172), @(190, 150), @(226, 150))
# Simplified line for tiny sizes (fewer, bolder segments)
$pulseSmall = @(@(26, 150), @(84, 150), @(118, 200), @(150, 56), @(184, 150), @(230, 150))

function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Render([int]$s) {
    $k = $s / 256.0
    $small = $s -le 48   # taskbar, title bar, lists: bolder and brighter, no grid, so it is easy to spot
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    $m = if ($small) { [Math]::Max(0.5, 5 * $k) } else { 12 * $k }
    $r = [Math]::Max(3.0, 54 * $k)
    $rect = New-RoundedRect $m $m ($s - 2 * $m) ($s - 2 * $m) $r

    $c1 = [System.Drawing.Color]::FromArgb(255, 0x14, 0x1C, 0x16)
    $c2 = [System.Drawing.Color]::FromArgb(255, 0x00, 0x00, 0x00)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush((New-Object System.Drawing.PointF(0, 0)), (New-Object System.Drawing.PointF($s, $s)), $c1, $c2)
    $g.FillPath($grad, $rect)
    $g.SetClip($rect)

    # grid
    if (-not $small) {
        $gridPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 0x00, 0x5A, 0x1E), [Math]::Max(1.0, 4 * $k))
        foreach ($y in 64, 107, 150, 193) { $g.DrawLine($gridPen, 0, $y * $k, $s, $y * $k) }
        foreach ($x in 64, 107, 150, 193) { $g.DrawLine($gridPen, $x * $k, 0, $x * $k, $s) }
    }

    $src = if ($small) { $pulseSmall } else { $pulse }
    $pts = [System.Drawing.PointF[]]($src | ForEach-Object { New-Object System.Drawing.PointF(($_[0] * $k), ($_[1] * $k)) })

    # area under the line
    $area = New-Object System.Drawing.Drawing2D.GraphicsPath
    $edgePts = @((New-Object System.Drawing.PointF(0, $pts[0].Y))) + $pts + @(
        (New-Object System.Drawing.PointF($s, $pts[-1].Y)),
        (New-Object System.Drawing.PointF($s, $s)),
        (New-Object System.Drawing.PointF(0, $s)))
    $area.AddLines([System.Drawing.PointF[]]$edgePts)
    $area.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb($(if ($small) { 130 } else { 70 }), 0x00, 0xE0, 0x40))), $area)

    $w = if ($small) { [Math]::Max(2.0, 27 * $k) } else { 17 * $k }
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 0x2B, 0xFF, 0x4F), $w)
    $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawLines($pen, $pts)

    $g.ResetClip()
    # Green frame: keeps the black tile visible on a dark taskbar
    $edgeColor = if ($small) { [System.Drawing.Color]::FromArgb(255, 0x22, 0xD8, 0x48) } else { [System.Drawing.Color]::FromArgb(255, 0x1E, 0x8C, 0x3A) }
    $edge = New-Object System.Drawing.Pen($edgeColor, [Math]::Max(1.0, $(if ($small) { 13 } else { 7 }) * $k))
    $g.DrawPath($edge, $rect)
    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) {
    $bmp = Render $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $s; Bytes = $ms.ToArray(); Bitmap = $bmp }
}

# ICO container: ICONDIR + ICONDIRENTRY[] + PNG payloads
$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $dim = if ($img.Size -ge 256) { 0 } else { $img.Size }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$img.Bytes.Length); $bw.Write([UInt32]$offset)
    $offset += $img.Bytes.Length
}
foreach ($img in $images) { $bw.Write($img.Bytes) }
$bw.Close()
"Written $out ($((Get-Item $out).Length) bytes, sizes: $($sizes -join ', '))"

if ($Preview) {
    $pad = 16
    $wTotal = ($sizes | Measure-Object -Sum).Sum + $pad * ($sizes.Count + 1)
    $strip = New-Object System.Drawing.Bitmap([int]$wTotal, [int](256 + 2 * $pad))
    $g = [System.Drawing.Graphics]::FromImage($strip)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 32, 32, 32))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 243, 243, 243))), 0, (256 + 2 * $pad) / 2, $wTotal, (256 + 2 * $pad) / 2)
    $x = $pad
    foreach ($img in $images) { $g.DrawImage($img.Bitmap, $x, $pad + (256 - $img.Size) / 2, $img.Size, $img.Size); $x += $img.Size + $pad }
    $g.Dispose()
    $strip.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
    "Preview $Preview"
}
