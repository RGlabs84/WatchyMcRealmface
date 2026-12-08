# make-icon.ps1: draws app.ico (a gold Algiz rune on a dark shield) at 16, 24, 32, 48 and 256 px. Run once; app.ico is kept.
Add-Type -AssemblyName System.Drawing
$sizes = 16, 24, 32, 48, 256
$pngs = foreach ($s in $sizes) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $ringW = [Math]::Max(1.0, $s / 14.0)
  $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0x14, 0x1B, 0x23))
  $g.FillEllipse($bg, $ringW / 2, $ringW / 2, $s - $ringW, $s - $ringW)
  $ring = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(0x8A, 0x72, 0x38)), $ringW
  $g.DrawEllipse($ring, $ringW / 2, $ringW / 2, $s - $ringW, $s - $ringW)
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(0xD2, 0xAB, 0x54)), ([Math]::Max(1.6, $s / 9.0))
  $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
  $g.DrawLine($pen, $s * .5, $s * .8, $s * .5, $s * .2)
  $g.DrawLine($pen, $s * .5, $s * .5, $s * .28, $s * .24)
  $g.DrawLine($pen, $s * .5, $s * .5, $s * .72, $s * .24)
  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $b = [byte]($sizes[$i] % 256)
  $w.Write($b); $w.Write($b); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'app.ico'), $out.ToArray())
"app.ico written: $($out.Length) bytes, $($sizes.Count) sizes"
