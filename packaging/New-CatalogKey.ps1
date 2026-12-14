# Requires PowerShell 7 on Windows. The private key never enters the checkout.
# A fork should replace config/catalog.pub only when it intends to establish a new trust root.
[CmdletBinding()]
param([string] $KeyFolder = (Join-Path $env:LOCALAPPDATA 'Pyr0G-Toolkit-Publishing'))
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Use PowerShell 7 on Windows.' }
$public = Join-Path $PSScriptRoot '../config/catalog.pub'
$private = Join-Path $KeyFolder 'catalog.dpapi'
if ((Test-Path -LiteralPath $public) -or (Test-Path -LiteralPath $private)) {
    throw 'A signing key already exists. Refusing to replace it.'
}
[void][IO.Directory]::CreateDirectory((Split-Path $public))
[void][IO.Directory]::CreateDirectory($KeyFolder)
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $cipher = [Security.Cryptography.ProtectedData]::Protect(
        $key.ExportPkcs8PrivateKey(), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    [IO.File]::WriteAllBytes($private, $cipher)
    [IO.File]::WriteAllText($public, $key.ExportSubjectPublicKeyInfoPem())
    Write-Output "Public verification key created. Windows-protected signing key stored at $private"
} finally { $key.Dispose() }
