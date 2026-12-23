param([switch]$Test)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $sdk = (& dotnet --list-sdks | Select-Object -Last 1)
    if ($sdk -notmatch '^(\S+) \[([^\]]+)\]') {throw 'Zum Bauen wird ein .NET SDK benötigt.'}
    $compiler = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
    $fx = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
    $c = @('/nologo','/noconfig','/nostdlib+','/langversion:7.3','/platform:x64','/optimize+','/deterministic+','/utf8output','/codepage:65001')
    foreach ($r in 'mscorlib','System','System.Core','System.Windows.Forms','System.Drawing') { $c += "/r:$fx\$r.dll" }
    $sources = (Get-ChildItem -LiteralPath 'src' -Filter '*.cs' | Sort-Object Name).FullName
    New-Item -ItemType Directory -Force -Path 'dist' | Out-Null
    if ($Test) {
        & dotnet $compiler @c '/target:exe' '/main:Fabrik.MonitorTests' '/out:dist\MonitorTests.exe' @sources 'tests\MonitorTests.cs'
        if ($LASTEXITCODE) {throw 'Testbuild fehlgeschlagen'}
        & '.\dist\MonitorTests.exe'
        if ($LASTEXITCODE) {throw 'Prüfung fehlgeschlagen'}
    }
    & dotnet $compiler @c '/target:winexe' '/main:Fabrik.Program' '/win32manifest:src\app.manifest' '/out:dist\FactorioMonitor.exe' @sources
    if ($LASTEXITCODE) {throw 'Build fehlgeschlagen'}
}
finally { Pop-Location }
