# Draws the AirPlay glyph (screen with triangle) at several sizes and writes an .ico (PNG entries).
# Usage: powershell -File make-icon.ps1 <output.ico>
param([string]$Out = (Join-Path $PSScriptRoot '..\src\All2PlayAudio\app.ico'))
Add-Type -AssemblyName System.Drawing
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $s / 32.0
    # rounded blue background
    $bg = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 7 * $k; $w = $s - 1
    $bg.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90); $bg.AddArc($w - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
    $bg.AddArc($w - 2 * $r, $w - 2 * $r, 2 * $r, 2 * $r, 0, 90); $bg.AddArc(0, $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $bg.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0, 122, 255))), $bg)
    $white = [System.Drawing.Color]::White
    $pen = New-Object System.Drawing.Pen $white, ([Math]::Max(1.2, 2.4 * $k))
    $pen.LineJoin = 'Round'
    $pts = @(
        (New-Object System.Drawing.PointF (11 * $k), (21 * $k)), (New-Object System.Drawing.PointF (7 * $k), (21 * $k)),
        (New-Object System.Drawing.PointF (7 * $k), (8 * $k)), (New-Object System.Drawing.PointF (25 * $k), (8 * $k)),
        (New-Object System.Drawing.PointF (25 * $k), (21 * $k)), (New-Object System.Drawing.PointF (21 * $k), (21 * $k)))
    $g.DrawLines($pen, $pts)
    $tri = @((New-Object System.Drawing.PointF (16 * $k), (16 * $k)), (New-Object System.Drawing.PointF (23 * $k), (26 * $k)),
        (New-Object System.Drawing.PointF (9 * $k), (26 * $k)))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush $white), $tri)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    , $ms.ToArray()
}
$icoStream = New-Object System.IO.MemoryStream
$bw = [System.IO.BinaryWriter]::new($icoStream)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $pngs[$i]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $bw.Write($d) }
$bw.Flush()
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out), $icoStream.ToArray())
Write-Host "Icon: $Out"
