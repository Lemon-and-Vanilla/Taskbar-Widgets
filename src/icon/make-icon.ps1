# Draws the app icon (app.ico beside this script): a dark tile with a taskbar strip carrying three little widgets
# (sun, bar graph, dot) split by thin gray lines, in the app's own colours. Run it again after changing the drawing:
#   powershell -NoProfile -ExecutionPolicy Bypass -File src\icon\make-icon.ps1 [-Preview <folder for PNGs to look at>]
param([string]$Preview)
Add-Type -AssemblyName PresentationCore, WindowsBase
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
function Brush([string]$hex) { $b = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($hex)); $b.Freeze(); $b }
function Rect($x, $y, $w, $h) { New-Object Windows.Rect $x, $y, $w, $h }
function Pt($x, $y) { New-Object Windows.Point $x, $y }

function Draw([int]$size) {
    $v = New-Object Windows.Media.DrawingVisual
    $dc = $v.RenderOpen()
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))
    $small = $size -le 32   # taskbar and Start sizes: only the three widgets, drawn bigger
    # tile
    $dc.DrawRoundedRectangle((Brush '#13181b'), (New-Object Windows.Media.Pen (Brush '#2a3038'), 6), (Rect 8 8 240 240), 44, 44)
    if ($small) {
        # centre the widgets (x 50-211, y 152-200) in the tile, 1.4 times bigger
        $g = New-Object Windows.Media.TransformGroup
        $g.Children.Add((New-Object Windows.Media.TranslateTransform -130.5, -176))
        $g.Children.Add((New-Object Windows.Media.ScaleTransform 1.4, 1.4))
        $g.Children.Add((New-Object Windows.Media.TranslateTransform 128, 128))
        $dc.PushTransform($g)
    }
    else {
        # taskbar strip
        $dc.DrawRoundedRectangle((Brush '#232a30'), $null, (Rect 28 132 200 84), 18, 18)
    }
    # sun (weather)
    $dc.DrawEllipse((Brush '#f6c344'), $null, (Pt 72 174), 22, 22)
    # bar graph (system)
    $blue = Brush '#7cc4ff'
    $dc.DrawRoundedRectangle($blue, $null, (Rect 114 178 12 22), 3, 3)
    $dc.DrawRoundedRectangle($blue, $null, (Rect 132 162 12 38), 3, 3)
    $dc.DrawRoundedRectangle($blue, $null, (Rect 150 170 12 30), 3, 3)
    # dot (now playing)
    $dc.DrawEllipse((Brush '#1db954'), $null, (Pt 198 174), 13, 13)
    if (-not $small) {
        $line = New-Object Windows.Media.Pen (Brush '#55585f'), 4
        $dc.DrawLine($line, (Pt 104 152), (Pt 104 196))
        $dc.DrawLine($line, (Pt 176 152), (Pt 176 196))
        # a pop-up above the strip, as when a widget is clicked
        $dc.DrawRoundedRectangle((Brush '#1a1f24'), (New-Object Windows.Media.Pen (Brush '#2a3038'), 5), (Rect 40 40 128 72), 14, 14)
        $ink = New-Object Windows.Media.Pen (Brush '#9aa4b2'), 8
        $ink.StartLineCap = $ink.EndLineCap = 'Round'
        $dc.DrawLine($ink, (Pt 60 64), (Pt 140 64))
        $dc.DrawLine($ink, (Pt 60 88), (Pt 112 88))
    }
    else { $dc.Pop() }
    $dc.Pop(); $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($v)
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object IO.MemoryStream; $enc.Save($ms); , $ms.ToArray()
}

# an .ico is a small header, one entry per size, then each size as a PNG
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = $sizes | ForEach-Object { , (Draw $_) }
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $s % 256   # 256 is written as 0
    $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
[IO.File]::WriteAllBytes((Join-Path $here 'app.ico'), $out.ToArray())
if ($Preview) { for ($i = 0; $i -lt $sizes.Count; $i++) { [IO.File]::WriteAllBytes((Join-Path $Preview "icon-$($sizes[$i]).png"), $pngs[$i]) } }
Write-Output "Wrote app.ico ($($sizes -join ', ') px)"
