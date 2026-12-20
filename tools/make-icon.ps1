# Generates TMan\Assets\tman.ico (multi-size, PNG-compressed entries) and a preview strip.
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
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    $m = if ($s -le 24) { 0.5 } else { 12 * $k }
    $r = [Math]::Max(3.0, 54 * $k)
    $rect = New-RoundedRect $m $m ($s - 2 * $m) ($s - 2 * $m) $r

    $c1 = [System.Drawing.Color]::FromArgb(255, 0x2F, 0x7C, 0xE8)
    $c2 = [System.Drawing.Color]::FromArgb(255, 0x12, 0xB5, 0x9C)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush((New-Object System.Drawing.PointF(0, 0)), (New-Object System.Drawing.PointF($s, $s)), $c1, $c2)
    $g.FillPath($grad, $rect)
    $g.SetClip($rect)

    # faint grid
    if ($s -ge 48) {
        $gridPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(40, 255, 255, 255), [Math]::Max(1.0, 3 * $k))
        foreach ($y in 70, 110, 190) { $g.DrawLine($gridPen, 0, $y * $k, $s, $y * $k) }
        foreach ($x in 86, 170) { $g.DrawLine($gridPen, $x * $k, 0, $x * $k, $s) }
    }

    $src = if ($s -le 24) { $pulseSmall } else { $pulse }
    $pts = [System.Drawing.PointF[]]($src | ForEach-Object { New-Object System.Drawing.PointF(($_[0] * $k), ($_[1] * $k)) })

    # area under the line
    $area = New-Object System.Drawing.Drawing2D.GraphicsPath
    $edgePts = @((New-Object System.Drawing.PointF(0, $pts[0].Y))) + $pts + @(
        (New-Object System.Drawing.PointF($s, $pts[-1].Y)),
        (New-Object System.Drawing.PointF($s, $s)),
        (New-Object System.Drawing.PointF(0, $s)))
    $area.AddLines([System.Drawing.PointF[]]$edgePts)
    $area.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(60, 255, 255, 255))), $area)

    $w = if ($s -le 16) { 1.7 } elseif ($s -le 24) { 2.2 } else { [Math]::Max(2.4, 17 * $k) }
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $w)
    $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawLines($pen, $pts)

    $g.ResetClip()
    if ($s -ge 32) {
        $edge = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(70, 0, 0, 0), [Math]::Max(1.0, 2 * $k))
        $g.DrawPath($edge, $rect)
    }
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
