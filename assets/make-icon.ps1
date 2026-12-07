# 生成 CS2Opt 图标 —— 简约高级：近黑 squircle + 白色细环 + 琥珀中心点
# 用法：pwsh -File assets\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot 'cs2opt.ico'

$TOP   = [System.Drawing.Color]::FromArgb(255, 26, 31, 41)    # 顶部 #1A1F29
$BOT   = [System.Drawing.Color]::FromArgb(255, 10, 13, 19)    # 底部 #0A0D13
$WHITE = [System.Drawing.Color]::FromArgb(255, 244, 247, 251)
$AMBER = [System.Drawing.Color]::FromArgb(255, 255, 178, 36)
$RIM   = [System.Drawing.Color]::FromArgb(22, 255, 255, 255)

function Add-Squircle($path, [float]$x, [float]$y, [float]$s, [float]$r) {
    $d = [float](2 * $r)
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $s - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $s - $d, $y + $s - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $s - $d, $d, $d, 90, 90)
    $path.CloseFigure()
}

function New-Logo([int]$s) {
    $bmp = [System.Drawing.Bitmap]::new($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g   = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode   = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $tiny = $s -le 20

    # ── 近黑 squircle 底（极轻垂直渐变，几乎读作单色） ──
    $rr   = [float]($(if ($tiny) { 0.24 * $s } else { 0.285 * $s }))
    $rect = [System.Drawing.RectangleF]::new(0, 0, $s, $s)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    Add-Squircle $path 0 0 $s $rr
    $bg = [System.Drawing.Drawing2D.LinearGradientBrush]::new($rect, $TOP, $BOT, 90.0)
    $g.FillPath($bg, $path); $bg.Dispose()

    # 4% 白细内描边，勾出边缘质感（小尺寸省略，避免糊）
    if ($s -ge 32) {
        $i = [float][math]::Max(0.5, 0.004 * $s)
        $rimPath = [System.Drawing.Drawing2D.GraphicsPath]::new()
        Add-Squircle $rimPath $i $i ($s - 2 * $i) ($rr - $i)
        $rp = [System.Drawing.Pen]::new($RIM, [float][math]::Max(1.0, 0.006 * $s))
        $g.DrawPath($rp, $rimPath); $rp.Dispose(); $rimPath.Dispose()
    }

    $cx = [float]($s / 2); $cy = [float]($s / 2)

    # ── 白色细环 ──
    $ringD = [float]($(if ($tiny) { 0.620 * $s } else { 0.660 * $s }))
    $ringW = [float][math]::Max(2.0, $(if ($tiny) { 2.0 } else { 0.048 * $s }))
    $ring  = [System.Drawing.Pen]::new($WHITE, $ringW)
    $g.DrawEllipse($ring, $cx - $ringD / 2, $cy - $ringD / 2, $ringD, $ringD)
    $ring.Dispose()

    # ── 琥珀中心点 ──
    $dr = [float]($(if ($tiny) { 0.150 * $s } else { 0.072 * $s }))
    $db = [System.Drawing.SolidBrush]::new($AMBER)
    $g.FillEllipse($db, $cx - $dr, $cy - $dr, $dr * 2, $dr * 2)
    $db.Dispose()

    $g.Dispose(); $path.Dispose()
    return $bmp
}

# ── 多尺寸 ico ──
$sizes = 16, 20, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Logo $s
    $ms = [System.IO.MemoryStream]::new()
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , @{ Size = $s; Bytes = $ms.ToArray() }
    $ms.Dispose()
    if ($s -eq 256) { $bmp.Save((Join-Path $PSScriptRoot 'cs2opt-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

$fs = [System.IO.File]::Create($out)
$bw = [System.IO.BinaryWriter]::new($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $dim = if ($p.Size -ge 256) { 0 } else { $p.Size }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$p.Bytes.Length); $bw.Write([uint32]$offset)
    $offset += $p.Bytes.Length
}
foreach ($p in $pngs) { $bw.Write($p.Bytes) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

# ── 预览条：各尺寸最近邻放大到 128 ──
$strip = [System.Drawing.Bitmap]::new(128 * $sizes.Count, 128, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$sg = [System.Drawing.Graphics]::FromImage($strip)
$sg.Clear([System.Drawing.Color]::FromArgb(255, 246, 248, 251))
$sg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
$sg.PixelOffsetMode   = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
$i = 0
foreach ($s in $sizes) {
    $b = New-Logo $s
    $sg.DrawImage($b, $i * 128, 0, 128, 128)
    $b.Dispose(); $i++
}
$sg.Dispose()
$strip.Save((Join-Path $PSScriptRoot 'cs2opt-preview-light.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$strip.Dispose()

$f = Get-Item $out
"OK  $($f.FullName)  $([math]::Round($f.Length/1KB,1)) KB  sizes=$($sizes -join ',')"
