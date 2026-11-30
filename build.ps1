$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot

# 1. Generate crisp multi-size app.ico (16, 32, 48, 256 PNG-in-ICO)
Add-Type -AssemblyName System.Drawing

function New-LogoPngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [single]($size * 0.06)
    $rectSize = [single]($size - $pad * 2.0)
    $d = [single]($size * 0.48)

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, $d, $d, 180, 90)
    $path.AddArc($pad + $rectSize - $d, $pad, $d, $d, 270, 90)
    $path.AddArc($pad + $rectSize - $d, $pad + $rectSize - $d, $d, $d, 0, 90)
    $path.AddArc($pad, $pad + $rectSize - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $rect = New-Object System.Drawing.RectangleF(0, 0, $size, $size)
    $c1 = [System.Drawing.Color]::FromArgb(255, 30, 34, 70)
    $c2 = [System.Drawing.Color]::FromArgb(255, 17, 19, 40)
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $c1, $c2, [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
    $g.FillPath($bgBrush, $path)

    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(235, 0, 220, 170), [Math]::Max(1.2, $size * 0.045))
    $g.DrawPath($borderPen, $path)

    $bolt = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($size * 0.56), ($size * 0.17))),
        (New-Object System.Drawing.PointF(($size * 0.28), ($size * 0.53))),
        (New-Object System.Drawing.PointF(($size * 0.47), ($size * 0.53))),
        (New-Object System.Drawing.PointF(($size * 0.41), ($size * 0.83))),
        (New-Object System.Drawing.PointF(($size * 0.72), ($size * 0.45))),
        (New-Object System.Drawing.PointF(($size * 0.53), ($size * 0.45)))
    )
    $boltBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 40, 245, 196),
        [System.Drawing.Color]::FromArgb(255, 0, 195, 150),
        [System.Drawing.Drawing2D.LinearGradientMode]::Vertical
    )
    $g.FillPolygon($boltBrush, $bolt)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $ms.Dispose()
    $boltBrush.Dispose()
    $borderPen.Dispose()
    $bgBrush.Dispose()
    $path.Dispose()
    $g.Dispose()
    $bmp.Dispose()
    return ,$bytes
}

$sizes = @(16, 32, 48, 256)
$pngList = @()
foreach ($s in $sizes) {
    $pngList += ,(New-LogoPngBytes $s)
}

$icoPath = Join-Path $PSScriptRoot "app.ico"
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)

# ICONDIR header
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $pngList[$i]
    $dimByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $bw.Write($dimByte)          # width
    $bw.Write($dimByte)          # height
    $bw.Write([byte]0)           # palette
    $bw.Write([byte]0)           # reserved
    $bw.Write([uint16]1)         # color planes
    $bw.Write([uint16]32)        # bits per pixel
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)
    $offset += $data.Length
}
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bw.Write($pngList[$i])
}
$bw.Flush()
$bw.Close()
$fs.Close()
Write-Host "Generated icon: $icoPath"

# 2. Compile C# sources into UUAutoBoost.exe
$fwDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpfDir = Join-Path $fwDir "WPF"
$csc = Join-Path $fwDir "csc.exe"

$outExe = Join-Path $PSScriptRoot "UUAutoBoost.exe"
$oldExe = Join-Path $PSScriptRoot "UUAutoBoost.old.exe"
if (Test-Path $oldExe) {
    Remove-Item $oldExe -Force -ErrorAction SilentlyContinue
}
if (Test-Path $outExe) {
    try {
        [System.IO.File]::OpenWrite($outExe).Close()
    } catch {
        Move-Item -Path $outExe -Destination $oldExe -Force
        Write-Host "Moved running executable to $oldExe so the new build can be written."
    }
}
$manifest = Join-Path $PSScriptRoot "app.manifest"
$sources = Get-ChildItem -Path (Join-Path $PSScriptRoot "src") -Filter "*.cs" | ForEach-Object { $_.FullName }

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/utf8output",
    "/out:$outExe",
    "/win32icon:$icoPath",
    "/win32manifest:$manifest",
    "/reference:$fwDir\System.dll",
    "/reference:$fwDir\System.Core.dll",
    "/reference:$fwDir\System.Drawing.dll",
    "/reference:$fwDir\System.Windows.Forms.dll",
    "/reference:$fwDir\System.Web.Extensions.dll",
    "/reference:$fwDir\System.Xaml.dll",
    "/reference:$wpfDir\WindowsBase.dll",
    "/reference:$wpfDir\PresentationCore.dll",
    "/reference:$wpfDir\PresentationFramework.dll"
) + $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$item = Get-Item $outExe
Write-Host ("Build succeeded: {0} ({1:N1} KB)" -f $item.FullName, ($item.Length / 1KB))
