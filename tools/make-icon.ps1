# LyricDrop's icon script. Run it after changing the icon; the files it writes are committed.
# Draws LyricDrop's icon: Spotify's mark (a circle with three arcs cut out) as one flat black shape, the way Apple's logo
# is a single monochrome silhouette. Writes logo.png (1024 px), LyricDrop.ico (black, the app icon) and
# LyricDrop-white.ico (for a dark taskbar, like Apple's template icons that follow light and dark).
# Run: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent

# The three arcs, exactly as in the Simple Icons Spotify outline (CC0), on its 24-unit grid.
$ArcsPath = 'm17.521 17.34c-.24.359-.66.48-1.021.24-2.82-1.74-6.36-2.101-10.561-1.141-.418.122-.779-.179-.899-.539-.12-.421.18-.78.54-.9 4.56-1.021 8.52-.6 11.64 1.32.42.18.479.659.301 1.02zm1.44-3.3c-.301.42-.841.6-1.262.3-3.239-1.98-8.159-2.58-11.939-1.38-.479.12-1.02-.12-1.14-.6-.12-.48.12-1.021.6-1.141C9.6 9.9 15 10.561 18.72 12.84c.361.181.54.78.241 1.2zm.12-3.36C15.24 8.4 8.82 8.16 5.16 9.301c-.6.179-1.2-.181-1.38-.721-.18-.601.18-1.2.72-1.381 4.26-1.26 11.28-1.02 15.721 1.621.539.3.719 1.02.419 1.56-.299.421-1.02.599-1.559.3z'

# Reads the SVG path commands this outline uses (m M c C s S z) into a GraphicsPath, scaled by k.
function Add-SvgPath([System.Drawing.Drawing2D.GraphicsPath]$path, [string]$d, [double]$k) {
    $tokens = [regex]::Matches($d, '[MmCcSsZz]|-?(?:\d+\.?\d*|\.\d+)') | ForEach-Object { $_.Value }
    $i = 0; $x = 0.0; $y = 0.0; $sx = 0.0; $sy = 0.0; $lcx = 0.0; $lcy = 0.0; $cmd = ''; $last = ''
    function P([double]$px, [double]$py) { New-Object System.Drawing.PointF ([float]($px * $k)), ([float]($py * $k)) }
    while ($i -lt $tokens.Count) {
        if ($tokens[$i] -match '^[A-Za-z]$') { $cmd = $tokens[$i]; $i++ }
        $rel = $cmd -cmatch '^[a-z]$'
        $ox = if ($rel) { $x } else { 0 }; $oy = if ($rel) { $y } else { 0 }
        switch -casesensitive ($cmd.ToLower()) {
            'm' { $x = $ox + [double]$tokens[$i]; $y = $oy + [double]$tokens[$i + 1]; $i += 2; $sx = $x; $sy = $y; $path.StartFigure(); $last = 'm' }
            'c' {
                $c1x = $ox + [double]$tokens[$i]; $c1y = $oy + [double]$tokens[$i + 1]; $c2x = $ox + [double]$tokens[$i + 2]; $c2y = $oy + [double]$tokens[$i + 3]
                $ex = $ox + [double]$tokens[$i + 4]; $ey = $oy + [double]$tokens[$i + 5]; $i += 6
                $path.AddBezier((P $x $y), (P $c1x $c1y), (P $c2x $c2y), (P $ex $ey)); $lcx = $c2x; $lcy = $c2y; $x = $ex; $y = $ey; $last = 'c'
            }
            's' {
                $c1x = if ($last -eq 'c') { 2 * $x - $lcx } else { $x }; $c1y = if ($last -eq 'c') { 2 * $y - $lcy } else { $y }
                $c2x = $ox + [double]$tokens[$i]; $c2y = $oy + [double]$tokens[$i + 1]; $ex = $ox + [double]$tokens[$i + 2]; $ey = $oy + [double]$tokens[$i + 3]; $i += 4
                $path.AddBezier((P $x $y), (P $c1x $c1y), (P $c2x $c2y), (P $ex $ey)); $lcx = $c2x; $lcy = $c2y; $x = $ex; $y = $ey; $last = 'c'
            }
            'z' { $path.CloseFigure(); $x = $sx; $y = $sy; $last = 'z' }
        }
    }
}

function Draw-Mark([int]$size, [System.Drawing.Color]$color) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $k = $size / 24.0
    # a true circle (the outline's own circle is slightly squarish), then the arcs; alternate filling cuts them out
    $shape = New-Object System.Drawing.Drawing2D.GraphicsPath ([System.Drawing.Drawing2D.FillMode]::Alternate)
    $shape.AddEllipse(0, 0, [float]$size, [float]$size)
    Add-SvgPath $shape $ArcsPath $k
    $m = New-Object System.Drawing.Drawing2D.Matrix 0.96, 0, 0, 0.96, ([float]($size * 0.02)), ([float]($size * 0.02))
    $shape.Transform($m) # a 2 % margin so the circle's soft edge isn't cut off
    $b = New-Object System.Drawing.SolidBrush $color
    $g.FillPath($b, $shape)
    $g.Dispose()
    return $bmp
}

function Write-Ico([System.Drawing.Color]$color, [string]$name) {
    $sizes = 16, 20, 24, 32, 48, 64, 128, 256
    # small sizes as classic 32-bit bitmaps (every icon reader takes those), 128 px and up as PNG
    $blobs = foreach ($s in $sizes) {
        $bm = Draw-Mark $s $color
        if ($s -ge 128) { $ms = New-Object System.IO.MemoryStream; $bm.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray(); continue }
        $data = $bm.LockBits((New-Object System.Drawing.Rectangle 0, 0, $s, $s), 'ReadOnly', ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb))
        $px = New-Object byte[] ($s * $s * 4)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $px, 0, $px.Length)
        $bm.UnlockBits($data)
        $mask = [int]([Math]::Ceiling($s / 32.0) * 4) * $s
        $ms = New-Object System.IO.MemoryStream; $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([uint32]40); $bw.Write([int32]$s); $bw.Write([int32]($s * 2)); $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]0); $bw.Write([uint32]($px.Length + $mask)); $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
        for ($y = $s - 1; $y -ge 0; $y--) { $bw.Write($px, $y * $s * 4, $s * 4) } # bottom-up rows
        $bw.Write((New-Object byte[] $mask))                                       # AND mask unused: alpha decides
        ,$ms.ToArray()
    }
    $out = New-Object System.IO.MemoryStream; $w = New-Object System.IO.BinaryWriter $out
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]; $d = if ($s -ge 256) { 0 } else { $s }
        $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$blobs[$i].Length); $w.Write([uint32]$offset)
        $offset += $blobs[$i].Length
    }
    foreach ($bl in $blobs) { $w.Write($bl) }
    [System.IO.File]::WriteAllBytes((Join-Path $root $name), $out.ToArray())
}

$black = [System.Drawing.Color]::FromArgb(255, 0, 0, 0)
(Draw-Mark 1024 $black).Save((Join-Path $root 'logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
(Draw-Mark 512 ([System.Drawing.Color]::White)).Save((Join-Path $root 'docs\logo-white.png'), [System.Drawing.Imaging.ImageFormat]::Png) # the readme, in GitHub's dark mode
Write-Ico $black 'LyricDrop.ico'
Write-Ico ([System.Drawing.Color]::White) 'LyricDrop-white.ico'
"wrote logo.png, docs\logo-white.png, LyricDrop.ico and LyricDrop-white.ico"
