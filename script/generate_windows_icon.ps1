param(
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\apps\windows\src\YunBox.Desktop\Assets\YunBox.ico')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

function New-RoundedRectPath {
    param(
        [float]$X, [float]$Y, [float]$W, [float]$H, [float]$R
    )
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $R * 2.0
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc($X + $W - $d, $Y, $d, $d, 270, 90)
    $path.AddArc($X + $W - $d, $Y + $H - $d, $d, $d, 0, 90)
    $path.AddArc($X, $Y + $H - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-YunBoxPng {
    param([int]$Size)
    $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.Clear([System.Drawing.Color]::Transparent)

        $scale = $Size / 64.0
        $g.ScaleTransform($scale, $scale)

        # Rounded squircle background matching assets/brand/yunbox-app-icon.svg (#55aaff -> #2563eb)
        $bgPath = New-RoundedRectPath -X 0 -Y 0 -W 64 -H 64 -R 14
        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.PointF(32, 0)),
            (New-Object System.Drawing.PointF(32, 64)),
            [System.Drawing.Color]::FromArgb(255, 0x55, 0xAA, 0xFF),
            [System.Drawing.Color]::FromArgb(255, 0x25, 0x63, 0xEB)
        )
        $g.FillPath($brush, $bgPath)
        $brush.Dispose()
        $bgPath.Dispose()

        $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
        try {
            # Lid: M8 13H56V21H8Z
            $g.FillRectangle($white, [float]8, [float]13, [float]48, [float]8)

            # Body with triangle and circle cutouts (even-odd fill rule)
            $bodyPath = New-Object System.Drawing.Drawing2D.GraphicsPath
            $bodyPath.FillMode = [System.Drawing.Drawing2D.FillMode]::Alternate
            $bodyPath.AddRectangle((New-Object System.Drawing.RectangleF(11, 25, 42, 28)))
            [System.Drawing.PointF[]]$tri = @(
                (New-Object System.Drawing.PointF(22.6, 33.6)),
                (New-Object System.Drawing.PointF(28.6, 44.0)),
                (New-Object System.Drawing.PointF(16.6, 44.0))
            )
            $bodyPath.AddPolygon($tri)
            $bodyPath.AddEllipse([float](41.6 - 5.6), [float](39.0 - 5.6), [float]11.2, [float]11.2)
            $g.FillPath($white, $bodyPath)
            $bodyPath.Dispose()
        }
        finally {
            $white.Dispose()
        }
    }
    finally {
        $g.Dispose()
    }

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    [byte[]]$bytes = $ms.ToArray()
    $ms.Dispose()
    return ,$bytes
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = New-Object System.Collections.Generic.List[object]
foreach ($s in $sizes) {
    [byte[]]$pngBytes = Render-YunBoxPng -Size $s
    $images.Add([PSCustomObject]@{ Size = $s; Bytes = $pngBytes })
}

$dir = Split-Path -Parent $OutputPath
if (-not (Test-Path $dir)) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

$fs = [System.IO.File]::Create($OutputPath)
$bw = New-Object System.IO.BinaryWriter($fs)
try {
    # ICONDIR header
    $bw.Write([uint16]0)             # Reserved
    $bw.Write([uint16]1)             # Type = ICO
    $bw.Write([uint16]$images.Count) # Image count

    $offset = 6 + (16 * $images.Count)
    foreach ($img in $images) {
        $dim = if ($img.Size -ge 256) { [byte]0 } else { [byte]$img.Size }
        $bw.Write($dim)                       # Width
        $bw.Write($dim)                       # Height
        $bw.Write([byte]0)                    # Color count
        $bw.Write([byte]0)                    # Reserved
        $bw.Write([uint16]1)                  # Planes
        $bw.Write([uint16]32)                 # Bit count
        $bw.Write([uint32]$img.Bytes.Length)  # Bytes in resource
        $bw.Write([uint32]$offset)            # Image offset
        $offset += $img.Bytes.Length
    }

    foreach ($img in $images) {
        $bw.Write($img.Bytes)
    }
}
finally {
    $bw.Dispose()
    $fs.Dispose()
}

Write-Output "Generated $OutputPath ($([int](Get-Item $OutputPath).Length) bytes, $($sizes -join '/') px)"
