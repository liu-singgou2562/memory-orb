# Generates app.ico (PNG-compressed multi-size ICO) for MemoryOrb.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$outFile = Join-Path $root 'app.ico'
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = [System.Collections.Generic.List[byte[]]]::new()

foreach ($size in $sizes) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = [float]$size
    $pad = $s * 0.05
    $d = $s - 2 * $pad
    $rect = [System.Drawing.RectangleF]::new($pad, $pad, $d, $d)

    $bg = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.PointF]::new($pad, $pad),
        [System.Drawing.PointF]::new($pad, ($pad + $d)),
        [System.Drawing.Color]::FromArgb(255, 34, 62, 112),
        [System.Drawing.Color]::FromArgb(255, 10, 18, 32))
    $g.FillEllipse($bg, $rect)
    $bg.Dispose()

    # Lower liquid area (mint).
    $clipPath = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $clipPath.AddEllipse($rect)
    $g.SetClip($clipPath)
    $liquid = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(170, 53, 224, 193))
    $waveY = $pad + $d * 0.58
    $g.FillRectangle($liquid, $pad, $waveY, $d, $d)
    $liquid.Dispose()
    $g.ResetClip()
    $clipPath.Dispose()

    # Outer ring.
    $ringPad = $s * 0.085
    $ringRect = [System.Drawing.RectangleF]::new($ringPad, $ringPad, ($s - 2 * $ringPad), ($s - 2 * $ringPad))
    $penWidth = [float][Math]::Max(1.0, $s * 0.055)
    $ring = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 80, 236, 210), $penWidth)
    $g.DrawEllipse($ring, $ringRect)
    $ring.Dispose()

    # Letter M.
    $font = [System.Drawing.Font]::new('Segoe UI', [float]($s * 0.42), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $sf = [System.Drawing.StringFormat]::new()
    $sf.Alignment = [System.Drawing.StringAlignment]::Center
    $sf.LineAlignment = [System.Drawing.StringAlignment]::Center
    $white = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    $g.DrawString('M', $font, $white, [System.Drawing.PointF]::new(($s / 2), ($s * 0.48)), $sf)
    $white.Dispose()
    $font.Dispose()
    $sf.Dispose()

    $ms = [System.IO.MemoryStream]::new()
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs.Add($ms.ToArray())
    $ms.Dispose()
    $g.Dispose()
    $bmp.Dispose()
}

$fs = [System.IO.File]::Create($outFile)
$bw = [System.IO.BinaryWriter]::new($fs)
$bw.Write([uint16]0)            # reserved
$bw.Write([uint16]1)            # type = icon
$bw.Write([uint16]$sizes.Count) # count
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $bytes = $pngs[$i]
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]0)   # palette
    $bw.Write([byte]0)   # reserved
    $bw.Write([uint16]1) # planes
    $bw.Write([uint16]32)# bpp
    $bw.Write([uint32]$bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
for ($i = 0; $i -lt $sizes.Count; $i++) { $bw.Write($pngs[$i]) }
$bw.Flush()
$bw.Dispose()
$fs.Dispose()
Write-Host "Icon written: $outFile ($((Get-Item $outFile).Length) bytes)"
