# Генератор иконки SysMon (app.ico). Детерминированный: рисует один и тот же значок.
# Запуск: powershell -NoProfile -ExecutionPolicy Bypass -File .\make_icon.ps1

Add-Type -AssemblyName System.Drawing

$ErrorActionPreference = 'Stop'
$outPath = Join-Path $PSScriptRoot 'app.ico'
$previewPath = Join-Path $PSScriptRoot 'icon-preview.png'

function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Draw-Icon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = $size / 256.0
    function P([float]$v) { return $v * $s }

    # корпус
    $body = New-RoundedRect (P 6) (P 6) (P 244) (P 244) (P 42)
    $bodyBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 20, 24, 31))
    $g.FillPath($bodyBrush, $body)
    $bodyPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 42, 49, 64)), (P 5)
    $g.DrawPath($bodyPen, $body)

    # экран
    $screen = New-RoundedRect (P 42) (P 58) (P 172) (P 118) (P 12)
    $screenBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 14, 18, 24))
    $g.FillPath($screenBrush, $screen)
    $screenPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 35, 42, 53)), (P 3)
    $g.DrawPath($screenPen, $screen)

    # «пульс» на экране
    $wavePen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 61, 220, 132)), (P 9)
    $wavePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $wavePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $wavePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $pts = @(
        (New-Object System.Drawing.PointF (P 52), (P 140)),
        (New-Object System.Drawing.PointF (P 82), (P 140)),
        (New-Object System.Drawing.PointF (P 100), (P 106)),
        (New-Object System.Drawing.PointF (P 118), (P 150)),
        (New-Object System.Drawing.PointF (P 136), (P 96)),
        (New-Object System.Drawing.PointF (P 154), (P 134)),
        (New-Object System.Drawing.PointF (P 172), (P 118)),
        (New-Object System.Drawing.PointF (P 204), (P 118))
    )
    $g.DrawLines($wavePen, $pts)

    # подставка
    $standBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 42, 49, 64))
    $g.FillRectangle($standBrush, (P 112), (P 176), (P 32), (P 14))
    $base = New-RoundedRect (P 84) (P 188) (P 88) (P 10) (P 5)
    $g.FillPath($standBrush, $base)

    $g.Dispose()
    return $bmp
}

# PNG для каждого размера + сборка ICO
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$pngs = @()

foreach ($size in $sizes) {
    $bmp = Draw-Icon $size
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += ,@($size, $ms.ToArray())
    if ($size -eq 256) { $bmp.Save($previewPath, [System.Drawing.Imaging.ImageFormat]::Png) }
    if ($size -eq 16) { $bmp.Save((Join-Path $PSScriptRoot 'icon-16.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    $ms.Dispose()
}

$fs = [System.IO.File]::Create($outPath)
$bw = New-Object System.IO.BinaryWriter $fs

$bw.Write([uint16]0)      # reserved
$bw.Write([uint16]1)      # type: icon
$bw.Write([uint16]$pngs.Count)

$offset = 6 + 16 * $pngs.Count
foreach ($entry in $pngs) {
    $size = $entry[0]
    $data = $entry[1]

    $bw.Write([byte]($(if ($size -ge 256) { 0 } else { $size })))
    $bw.Write([byte]($(if ($size -ge 256) { 0 } else { $size })))
    $bw.Write([byte]0)    # palette
    $bw.Write([byte]0)    # reserved
    $bw.Write([uint16]1)  # planes
    $bw.Write([uint16]32) # bpp
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)

    $offset += $data.Length
}

foreach ($entry in $pngs) {
    $bw.Write([byte[]]$entry[1])
}

$bw.Flush()
$bw.Close()
$fs.Close()

Write-Host "icon -> $outPath"
Write-Host "preview -> $previewPath"
