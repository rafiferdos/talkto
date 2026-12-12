# Draws the talkto app icon (blue rounded square, white microphone) and writes a multi-size PNG-in-ICO file.
# Windows PowerShell 5.1 or pwsh with System.Drawing. Usage: powershell -File scripts\make-icon.ps1 -Out src\Talkto.App\Assets\AppIcon.ico
param([string]$Out = 'src\Talkto.App\Assets\AppIcon.ico')
Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)

    # rounded-square background, accent blue gradient
    $r = [single]($s * 0.22); $d = $r * 2; $w = [single]($s - 1)
    $bg = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bg.AddArc(0, 0, $d, $d, 180, 90); $bg.AddArc($w - $d, 0, $d, $d, 270, 90)
    $bg.AddArc($w - $d, $w - $d, $d, $d, 0, 90); $bg.AddArc(0, $w - $d, $d, $d, 90, 90); $bg.CloseFigure()
    $br = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.Point]::new(0, 0), [System.Drawing.Point]::new($s, $s),
        [System.Drawing.Color]::FromArgb(255, 0, 120, 212), [System.Drawing.Color]::FromArgb(255, 91, 33, 182))
    $g.FillPath($br, $bg)

    # microphone: capsule body, holder arc, stem, base
    $white = [System.Drawing.Brushes]::White
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single]([math]::Max(1.2, $s * 0.055)))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $cx = $s / 2.0; $bw = $s * 0.22; $bt = $s * 0.18; $bh = $s * 0.36
    $cap = New-Object System.Drawing.Drawing2D.GraphicsPath
    $cap.AddArc([single]($cx - $bw / 2), [single]$bt, [single]$bw, [single]$bw, 180, 180)
    $cap.AddArc([single]($cx - $bw / 2), [single]($bt + $bh - $bw), [single]$bw, [single]$bw, 0, 180); $cap.CloseFigure()
    $g.FillPath($white, $cap)
    $ar = $s * 0.17
    $g.DrawArc($pen, [single]($cx - $ar), [single]($bt + $bh * 0.35), [single]($ar * 2), [single]($ar * 2), 0, 180)
    $g.DrawLine($pen, [single]$cx, [single]($bt + $bh * 0.35 + $ar * 2), [single]$cx, [single]($s * 0.8))
    $g.DrawLine($pen, [single]($cx - $s * 0.1), [single]($s * 0.8), [single]($cx + $s * 0.1), [single]($s * 0.8))
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = $sizes | ForEach-Object { , (New-IconPng $_) }
$full = [IO.Path]::GetFullPath($Out); [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($full)) | Out-Null
$fs = [IO.File]::Create($full); $bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$len); $bw.Write([uint32]$offset); $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Dispose(); $fs.Dispose()
"wrote $full ($((Get-Item $full).Length) bytes, sizes: $($sizes -join ','))"
