# 默认离线运行，不访问真实设备。
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sets = [ordered]@{
    Device = 'Device'
    Thermal = 'Thermals'
    Curve = 'FanCurve'
    Mouse = 'Mouse'
    Peripherals = 'Peripherals'
    Controller = 'Controller','Thermals','Device','FanCurve'
    Ui = 'Scene'
}
Push-Location $PSScriptRoot
try {
    $null = New-Item -ItemType Directory -Path 'dist\tests' -Force
    foreach ($name in $sets.Keys) {
        $sources = @($sets[$name] | ForEach-Object { "src\$_.cs" }) + "tests\${name}Checks.cs"
        $out = "dist\tests\${name}Checks.exe"
        & $compiler /nologo /optimize+ /warnaserror+ /codepage:65001 /platform:x64 /r:System.Drawing.dll /r:System.Web.Extensions.dll "/out:$out" @sources
        if ($LASTEXITCODE -ne 0) { throw "$name 编译失败：$LASTEXITCODE" }
        & ".\$out"
        if ($LASTEXITCODE -ne 0) { throw "$name 测试失败：$LASTEXITCODE" }
    }
} finally {
    Pop-Location
}
