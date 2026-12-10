$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = Join-Path (Split-Path -Parent $dir) 'dist\windows'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$icoPath = Join-Path $outDir 'app.ico'
$csPath  = Join-Path $dir 'CopyPathForAI.cs'
$exePath = Join-Path $outDir 'CopyPathForAI.exe'

$sizes = @(16, 20, 24, 32, 48, 64)
$frames = New-Object System.Collections.Generic.List[byte[]]

foreach ($sz in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]([Math]::Max(0.8, $sz * 0.06))
    $rectSz = [float]($sz - $pad * 2)
    $radius = [float]($sz * 0.24)
    $d = $radius * 2

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, $d, $d, 180, 90)
    $path.AddArc($pad + $rectSz - $d, $pad, $d, $d, 270, 90)
    $path.AddArc($pad + $rectSz - $d, $pad + $rectSz - $d, $d, $d, 0, 90)
    $path.AddArc($pad, $pad + $rectSz - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.RectangleF(0, 0, $sz, $sz)),
        [System.Drawing.Color]::FromArgb(255, 37, 99, 235),
        [System.Drawing.Color]::FromArgb(255, 29, 78, 216),
        45.0
    )
    $g.FillPath($brush, $path)

    $penW = [float]([Math]::Max(1.4, $sz * 0.095))
    $whitePen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $penW)
    $whitePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $whitePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $whitePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $g.DrawLine($whitePen, [float]($sz * 0.26), [float]($sz * 0.34), [float]($sz * 0.44), [float]($sz * 0.50))
    $g.DrawLine($whitePen, [float]($sz * 0.44), [float]($sz * 0.50), [float]($sz * 0.26), [float]($sz * 0.66))
    $g.DrawLine($whitePen, [float]($sz * 0.52), [float]($sz * 0.68), [float]($sz * 0.73), [float]($sz * 0.32))

    $whitePen.Dispose()
    $brush.Dispose()
    $path.Dispose()
    $g.Dispose()

    $andStride = [int]([Math]::Floor(($sz + 31) / 32) * 4)
    $xorSize = $sz * $sz * 4
    $andSize = $andStride * $sz

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([uint32]40)
    $bw.Write([int32]$sz)
    $bw.Write([int32]($sz * 2))
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]0)
    $bw.Write([uint32]($xorSize + $andSize))
    $bw.Write([int32]0)
    $bw.Write([int32]0)
    $bw.Write([uint32]0)
    $bw.Write([uint32]0)

    for ($y = $sz - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $sz; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B)
            $bw.Write([byte]$c.G)
            $bw.Write([byte]$c.R)
            $bw.Write([byte]$c.A)
        }
    }

    $andRow = New-Object byte[] $andStride
    for ($y = $sz - 1; $y -ge 0; $y--) {
        [Array]::Clear($andRow, 0, $andStride)
        for ($x = 0; $x -lt $sz; $x++) {
            if ($bmp.GetPixel($x, $y).A -eq 0) {
                $byteIdx = [int]([Math]::Floor($x / 8))
                $bitIdx  = 7 - ($x % 8)
                $andRow[$byteIdx] = [byte]($andRow[$byteIdx] -bor (1 -shl $bitIdx))
            }
        }
        $bw.Write($andRow)
    }

    $bw.Flush()
    $frames.Add($ms.ToArray())
    $bw.Dispose()
    $ms.Dispose()
    $bmp.Dispose()
}

$icoStream = New-Object System.IO.FileStream($icoPath, [System.IO.FileMode]::Create)
$icoWriter = New-Object System.IO.BinaryWriter($icoStream)
$icoWriter.Write([uint16]0)
$icoWriter.Write([uint16]1)
$icoWriter.Write([uint16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $frames[$i]
    $icoWriter.Write([byte]$sz)
    $icoWriter.Write([byte]$sz)
    $icoWriter.Write([byte]0)
    $icoWriter.Write([byte]0)
    $icoWriter.Write([uint16]1)
    $icoWriter.Write([uint16]32)
    $icoWriter.Write([uint32]$data.Length)
    $icoWriter.Write([uint32]$offset)
    $offset += $data.Length
}
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $icoWriter.Write($frames[$i])
}
$icoWriter.Flush()
$icoWriter.Dispose()
$icoStream.Dispose()

$csc = Join-Path ([System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
& $csc /nologo /target:winexe /optimize+ /utf8output "/win32icon:$icoPath" "/out:$exePath" $csPath
if ($LASTEXITCODE -ne 0) { throw "csc compilation failed with code $LASTEXITCODE" }

Remove-Item -LiteralPath $icoPath -Force
Copy-Item -LiteralPath (Join-Path $dir '一键安装右键菜单.cmd') -Destination $outDir -Force
Copy-Item -LiteralPath (Join-Path $dir '一键卸载右键菜单.cmd') -Destination $outDir -Force
Write-Output "Windows build completed: $exePath"
