# Windows PowerShell 5.1 / PowerShell 7，使用系统自带 .NET Framework 编译器。
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { throw '找不到 .NET Framework 64 位编译器。' }

function New-FanIcon([string]$Destination) {
    Add-Type -AssemblyName System.Drawing
    $sizes = @(16,20,24,32,40,48,64,256)
    $body = [System.IO.MemoryStream]::new()
    $image = [System.IO.BinaryWriter]::new($body)
    $directory = [System.IO.MemoryStream]::new()
    $ico = [System.IO.BinaryWriter]::new($directory)
    $blade = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $base = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#092D30'))
    $mint = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#55F5CA'))
    $blue = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#39E6E4'))
    try {
        $blade.AddBezier(-7,-9,-19,-20,-2,-32,14,-24)
        $blade.AddBezier(14,-24,21,-20,9,-19,5,-10)
        $blade.AddBezier(5,-10,3,-6,-3,-6,-7,-9)
        $blade.CloseFigure()
        $ico.Write([uint16]0)
        $ico.Write([uint16]1)
        $ico.Write([uint16]$sizes.Count)
        $header = 6 + $sizes.Count * 16
        foreach ($side in $sizes) {
            $bmp = [System.Drawing.Bitmap]::new($side,$side,[System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            try {
                $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
                $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
                $g.ScaleTransform($side / 64.0, $side / 64.0)
                $g.TranslateTransform(32,32)
                $g.FillEllipse($base,-32,-32,64,64)
                for ($i=0; $i -lt 5; $i++) {
                    $brush = if ($i -eq 1 -or $i -eq 2) { $blue } else { $mint }
                    $g.FillPath($brush, $blade)
                    $g.RotateTransform(72)
                }
                $g.FillEllipse($mint,-4.5,-4.5,9,9)
                $g.Flush()
                $start = $body.Position
                if ($side -eq 256) {
                    $png = [System.IO.MemoryStream]::new()
                    try {
                        $bmp.Save($png,[System.Drawing.Imaging.ImageFormat]::Png)
                        $image.Write($png.ToArray())
                    } finally { $png.Dispose() }
                } else {
                    # WinForms 的旧版图标读取器需要标准 BGRA 位图与按 DWORD 补齐的透明蒙版。
                    $image.Write([int]40)
                    $image.Write([int]$side)
                    $image.Write([int]($side * 2))
                    $image.Write([uint16]1)
                    $image.Write([uint16]32)
                    $image.Write([byte[]]::new(24))
                    $stride = 4 * [int][Math]::Ceiling($side / 32.0)
                    $mask = [byte[]]::new($stride * $side)
                    for ($row=0; $row -lt $side; $row++) {
                        for ($x=0; $x -lt $side; $x++) {
                            $color = $bmp.GetPixel($x,($side - 1 - $row))
                            $image.Write([int]$color.ToArgb())
                            if ($color.A -eq 0) {
                                $p = $row * $stride + ($x -shr 3)
                                $mask[$p] = $mask[$p] -bor (128 -shr ($x % 8))
                            }
                        }
                    }
                    $image.Write($mask)
                }
                $ico.Write([byte]($side % 256))
                $ico.Write([byte]($side % 256))
                $ico.Write([uint16]0)
                $ico.Write([uint16]1)
                $ico.Write([uint16]32)
                $ico.Write([int]($body.Position - $start))
                $ico.Write([int]($header + $start))
            } finally { $g.Dispose(); $bmp.Dispose() }
        }
        $ico.Write($body.ToArray())
        [System.IO.File]::WriteAllBytes($Destination, $directory.ToArray())
    } finally {
        $base.Dispose(); $mint.Dispose(); $blue.Dispose(); $blade.Dispose()
        $image.Dispose(); $body.Dispose(); $ico.Dispose(); $directory.Dispose()
    }
}

$icon = Join-Path $PSScriptRoot 'qingyu.ico'
New-FanIcon $icon
$files = @('Tray.cs', 'Controller.cs', 'Device.cs', 'Thermals.cs', 'FanCurve.cs')
$options = @('/nologo','/optimize+','/codepage:65001','/warnaserror+','/platform:x64',
    '/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
    '/r:System.Management.dll','/r:System.Core.dll',"/win32icon:$icon","/resource:$icon,qingyu.ico")
$out = Join-Path $PSScriptRoot 'dist\轻屿.exe'
$files += @('Island.cs','Scene.cs','Peripherals.cs','Mouse.cs','Razer.cs')
$options += '/target:winexe'
[void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($out))
$source = foreach ($file in $files) {
    $full = Join-Path $PSScriptRoot ("src\" + $file)
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "缺少源文件：$file" }
    $full
}
& $compiler @options "/out:$out" @source
if ($LASTEXITCODE -ne 0) { throw "编译失败：$LASTEXITCODE" }
Get-Item -LiteralPath $out | Select-Object FullName,Length
Get-FileHash -LiteralPath $out -Algorithm SHA256 | Select-Object -ExpandProperty Hash
