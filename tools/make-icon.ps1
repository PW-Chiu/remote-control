# 產生 assets\app.ico（多尺寸 PNG 圖示）：藍色圓角方塊 + 白色螢幕 + 滑鼠箭頭
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'assets\app.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $s = $size / 256.0

    # 背景：藍色漸層圓角方塊
    $bg = New-RoundRect (8*$s) (8*$s) (240*$s) (240*$s) (52*$s)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 56, 152, 255)), ([System.Drawing.Color]::FromArgb(255, 20, 70, 200)), 90
    $g.FillPath($grad, $bg)

    # 螢幕：白框 + 深色畫面
    $white = [System.Drawing.Brushes]::White
    $scr = New-RoundRect (40*$s) (52*$s) (176*$s) (120*$s) (14*$s)
    $g.FillPath($white, $scr)
    $inner = New-RoundRect (52*$s) (64*$s) (152*$s) (96*$s) (6*$s)
    $dark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 18, 44, 110))
    $g.FillPath($dark, $inner)
    # 腳架
    $g.FillRectangle($white, [single](114*$s), [single](172*$s), [single](28*$s), [single](22*$s))
    $base = New-RoundRect (80*$s) (190*$s) (96*$s) (16*$s) (8*$s)
    $g.FillPath($white, $base)

    # 滑鼠箭頭（遠端操控）
    $pts = @(
        (New-Object System.Drawing.PointF (116*$s), (76*$s)),
        (New-Object System.Drawing.PointF (116*$s), (148*$s)),
        (New-Object System.Drawing.PointF (133*$s), (132*$s)),
        (New-Object System.Drawing.PointF (145*$s), (156*$s)),
        (New-Object System.Drawing.PointF (157*$s), (150*$s)),
        (New-Object System.Drawing.PointF (145*$s), (126*$s)),
        (New-Object System.Drawing.PointF (168*$s), (124*$s))
    )
    $arrow = New-Object System.Drawing.Drawing2D.GraphicsPath
    $arrow.AddPolygon([System.Drawing.PointF[]]$pts)
    $orange = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 176, 32))
    $g.FillPath($orange, $arrow)
    if ($size -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single][Math]::Max(1, 5*$s))
        $pen.LineJoin = 'Round'
        $g.DrawPath($pen, $arrow)
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)   # 256 用 PNG（Vista 以後的標準）
    } else {
        # 小尺寸用傳統 DIB：BITMAPINFOHEADER + 由下往上的 BGRA + AND 遮罩
        $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([int]40); $bw.Write([int]$size); $bw.Write([int]($size * 2))
        $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([int]0)
        $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
        for ($y = $size - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $size; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
            }
        }
        $stride = [int]([Math]::Ceiling($size / 32.0) * 4)
        for ($y = $size - 1; $y -ge 0; $y--) {
            $row = New-Object byte[] $stride
            for ($x = 0; $x -lt $size; $x++) {
                if ($bmp.GetPixel($x, $y).A -eq 0) { $row[$x -shr 3] = $row[$x -shr 3] -bor (0x80 -shr ($x -band 7)) }
            }
            $bw.Write($row)
        }
        $bw.Flush()
    }
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = @(); foreach ($sz in $sizes) { $frames += ,(New-Frame $sz) }

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $len = $frames[$i].Length
    $b = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($f in $frames) { $w.Write($f) }
$w.Close()
Write-Host "已產生 $out"
