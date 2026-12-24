# make-app-icon.ps1 -- draws the application icon and writes it as a multi-size .ico.
#
# ASCII only. CRLF.
#
# The picture is the yomiwakechan2 icon (the host application of the same author) with a blue
# corner tag that says "TTS", so the two can be told apart when they sit next to each other on the
# taskbar. The commander chose this design on 2026-12-24 ("candidate B").
#
# Input : the 512 px master of the host icon. It is NOT in this repository; pass its path.
# Output: launcher/IrodoriTtsYwk.Launcher/Assets/app.ico  (16 20 24 32 40 48 64 256)
#         launcher/IrodoriTtsYwk.Launcher/Assets/app-256.png
#         site/favicon.ico  (16 32 48)
#
# Sizes up to 24 px are drawn on their own, not scaled down: the tag becomes a band over the lower
# half so that the three letters stay readable. From 32 px up the tag sits in the lower right corner
# and the face stays visible.
#
# Usage:
#   pwsh -NoProfile -ExecutionPolicy Bypass -File build/make-app-icon.ps1 -Master <path to the 512 px png>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Master
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo = Split-Path $PSScriptRoot
$assets = Join-Path $repo 'launcher\IrodoriTtsYwk.Launcher\Assets'
$null = New-Item -ItemType Directory -Force $assets
$art = [System.Drawing.Bitmap]::FromFile((Resolve-Path -LiteralPath $Master))

function Add-FittedText {
    param($Graphics, [string]$Text, [System.Drawing.RectangleF]$Rect)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $family = New-Object System.Drawing.FontFamily 'Arial Black'
    $path.AddString($Text, $family, 0, 100, (New-Object System.Drawing.PointF 0, 0),
        [System.Drawing.StringFormat]::GenericTypographic)
    $b = $path.GetBounds()
    $m = New-Object System.Drawing.Drawing2D.Matrix
    $m.Translate($Rect.X, $Rect.Y)
    $m.Scale(($Rect.Width / $b.Width), ($Rect.Height / $b.Height))
    $m.Translate(-$b.X, -$b.Y)
    $path.Transform($m)
    $Graphics.FillPath([System.Drawing.Brushes]::White, $path)
    $path.Dispose()
}

function New-IconBitmap {
    param([int]$Size)
    $bmp = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($art, 0, 0, $Size, $Size)
    $small = $Size -le 24
    $mid = ($Size -gt 24) -and ($Size -le 48)
    if ($small) {
        $w = $Size
        $h = [int][Math]::Round($Size * 0.50)
    } elseif ($mid) {
        $w = [int]($Size * 0.84)
        $h = [int]($Size * 0.44)
    } else {
        $w = [int]($Size * 0.66)
        $h = [int]($Size * 0.34)
    }
    $x = $Size - $w
    $y = $Size - $h
    $blue = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 20, 104, 214))
    if ($small) {
        # A plain band, no rounded corner and no outline: every pixel goes to the letters.
        $g.FillRectangle($blue, 0, $y, $Size, $h)
        Add-FittedText -Graphics $g -Text 'TTS' -Rect (New-Object System.Drawing.RectangleF 0.6, ($y + 1), ($Size - 1.2), ($h - 2))
    } else {
        $r = [Math]::Max(1, [int]($Size * 0.08))
        $tag = New-Object System.Drawing.Drawing2D.GraphicsPath
        $tag.AddArc($x, $y, (2 * $r), (2 * $r), 180, 90)
        $tag.AddLine(($x + $r), $y, $Size, $y)
        $tag.AddLine($Size, $y, $Size, $Size)
        $tag.AddLine($Size, $Size, $x, $Size)
        $tag.CloseFigure()
        $g.FillPath($blue, $tag)
        $penWidth = [single][Math]::Max(1, ($Size / 64))
        $g.DrawPath((New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $penWidth), $tag)
        $pad = [Math]::Max(1, [int]($Size * 0.06))
        Add-FittedText -Graphics $g -Text 'TTS' -Rect (New-Object System.Drawing.RectangleF ($x + $pad), ($y + $pad), ($w - 2 * $pad), ($h - 2 * $pad))
    }
    $g.Dispose()
    return $bmp
}

function Get-IconEntryBytes {
    # 256 px goes in as PNG (the only form Windows accepts for it); the rest as 32 bit DIBs, which every
    # reader of .ico files understands (WPF, the shell, Inno Setup).
    param([System.Drawing.Bitmap]$Bitmap)
    $size = $Bitmap.Width
    $ms = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        $Bitmap.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        return , $ms.ToArray()
    }
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([int]40); $bw.Write([int]$size); $bw.Write([int]($size * 2))
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0)
    $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
    for ($yy = $size - 1; $yy -ge 0; $yy--) {
        for ($xx = 0; $xx -lt $size; $xx++) {
            $c = $Bitmap.GetPixel($xx, $yy)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $maskRow = [int]([Math]::Ceiling($size / 32.0) * 4)
    $bw.Write((New-Object byte[] ($maskRow * $size)))
    $bw.Flush()
    return , $ms.ToArray()
}

function Write-Ico {
    param([string]$Path, [int[]]$Sizes)
    $entries = @()
    foreach ($s in $Sizes) {
        $bmp = New-IconBitmap -Size $s
        $entries += , @($s, (Get-IconEntryBytes -Bitmap $bmp))
        $bmp.Dispose()
    }
    $fs = [System.IO.File]::Create($Path)
    $bw = New-Object System.IO.BinaryWriter $fs
    $bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$entries.Count)
    $offset = 6 + 16 * $entries.Count
    foreach ($e in $entries) {
        $dim = [byte]($(if ($e[0] -ge 256) { 0 } else { $e[0] }))
        $bw.Write($dim); $bw.Write($dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([int16]1); $bw.Write([int16]32)
        $bw.Write([int]$e[1].Length); $bw.Write([int]$offset)
        $offset += $e[1].Length
    }
    foreach ($e in $entries) { $bw.Write([byte[]]$e[1]) }
    $bw.Flush(); $fs.Dispose()
    Write-Host ('wrote ' + (Split-Path $Path -Leaf) + ': ' + ($Sizes -join ' ') + ' px, ' + (Get-Item -LiteralPath $Path).Length + ' B')
}

Write-Ico -Path (Join-Path $assets 'app.ico') -Sizes @(16, 20, 24, 32, 40, 48, 64, 256)
Write-Ico -Path (Join-Path $repo 'site\favicon.ico') -Sizes @(16, 32, 48)
$big = New-IconBitmap -Size 256
$big.Save((Join-Path $assets 'app-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$big.Dispose()
$art.Dispose()
Write-Host 'wrote app-256.png'
