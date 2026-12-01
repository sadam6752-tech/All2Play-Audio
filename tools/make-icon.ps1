# Draws the All2Play Audio icon (a speaker with two sound waves, white on a blue rounded square) at several sizes and
# writes an .ico with PNG entries. The tray icons draw the same glyph at runtime (Ui/TrayIcons.cs, LinuxTray.cs).
# Usage: powershell -File make-icon.ps1 [output.ico]
param([string]$Out = (Join-Path $PSScriptRoot '..\src\All2PlayAudio\app.ico'))
Add-Type -AssemblyName System.Drawing
$sizes = 16, 24, 32, 48, 64, 128, 256

# the glyph in a 32 × 32 grid (centre of the waves at 17,16), shrunk into the square with some margin
$scale = 0.78
function P([double]$x, [double]$y, [double]$k) {
    New-Object System.Drawing.PointF ((16 + ($x - 15.5) * $scale) * $k), ((16 + ($y - 16) * $scale) * $k)
}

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

    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    # speaker: magnet and cone
    $g.FillPolygon($white, @((P 3 12 $k), (P 9 12 $k), (P 9 20 $k), (P 3 20 $k)))
    $g.FillPolygon($white, @((P 9 12 $k), (P 17 5 $k), (P 17 27 $k), (P 9 20 $k)))
    # two waves around (17,16)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([Math]::Max(1.2, 2.6 * $scale * $k))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    foreach ($radius in 6, 11) {
        $c = P 17 16 $k
        $rr = $radius * $scale * $k
        $g.DrawArc($pen, $c.X - $rr, $c.Y - $rr, 2 * $rr, 2 * $rr, -50, 100)
    }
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
# a preview of the largest size, for the README and checking
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath((Join-Path (Split-Path $Out) '..\..\docs\icon.png')), $pngs[-1])
Write-Host "Icon: $Out"
