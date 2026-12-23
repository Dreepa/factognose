# Run in PowerShell 7 on the signing PC. Only public data goes to release/.
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    & "$PSScriptRoot/Build.ps1" -Test
    $exe=(Resolve-Path 'dist/FactorioMonitor.exe').Path
    $version=[Reflection.AssemblyName]::GetAssemblyName($exe).Version.ToString()
    $key=[Security.Cryptography.CngKey]::Open('Factognose-Release-v1')
    $rsa=[Security.Cryptography.RSACng]::new($key)
    try {
        if (!(Get-Content 'src/Updates.cs' -Raw).Contains($rsa.ToXmlString($false))) { throw 'Falscher Signaturschlüssel' }
        $digest=[Convert]::ToBase64String([Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($exe)))
        $data=[Text.Encoding]::ASCII.GetBytes("Factognose $version $digest")
        $sig=[Convert]::ToBase64String($rsa.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1))
    } finally { $rsa.Dispose(); $key.Dispose() }
    New-Item -ItemType Directory -Force -Path 'release' | Out-Null
    Copy-Item -LiteralPath $exe -Destination 'release/FactorioMonitor.exe'
    Set-Content -LiteralPath 'release/update.txt' -Value "$version $digest $sig" -Encoding ascii
    & 'dist/MonitorTests.exe' --signed
    if ($LASTEXITCODE) {throw 'Signaturprüfung fehlgeschlagen'}
    "Bereit für Git-Tag v$version"
} finally { Pop-Location }
