#requires -Version 7.0
# Keep the unencrypted PKCS#8 key out of the shell command line, logs and checkout.
[CmdletBinding(DefaultParameterSetName='Sign')]
param(
    [Parameter(ParameterSetName='Sign',Mandatory)][string]$Candidate,
    [Parameter(ParameterSetName='Sign')][string]$Output = 'artifacts/catalog.json',
    [Parameter(ParameterSetName='GitHub',Mandatory)][switch]$ConfigureGitHub,
    [string]$KeyFolder = (Join-Path $env:LOCALAPPDATA 'Pyr0G-Toolkit-Publishing')
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$brand = ([xml](Get-Content -Raw -LiteralPath "$root/config/Brand.props")).Project.PropertyGroup
$key = [Security.Cryptography.ECDsa]::Create()
try {
    $cipher = [IO.File]::ReadAllBytes((Join-Path $KeyFolder 'catalog.dpapi'))
    $der = [Security.Cryptography.ProtectedData]::Unprotect(
        $cipher, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    $consumed = 0
    $key.ImportPkcs8PrivateKey($der, [ref]$consumed)
    if ($key.ExportSubjectPublicKeyInfoPem().Replace("`r",'').Trim() -cne
        (Get-Content -Raw -LiteralPath "$root/config/catalog.pub").Replace("`r",'').Trim()) {
        throw 'This signing key does not match the application public key.'
    }

    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    if ($ConfigureGitHub) {
        $start.FileName = (Get-Command gh.exe -CommandType Application).Source
        $start.RedirectStandardInput = $true
        foreach ($arg in @('secret','set','CATALOG_PRIVATE_KEY','--repo',$brand.RepositoryUrl,'--env','catalog-signing')) {
            $start.ArgumentList.Add($arg)
        }
    } else {
        $start.FileName = "$root/.tools/dotnet/dotnet.exe"
        if (!(Test-Path -LiteralPath $start.FileName)) { $start.FileName = (Get-Command dotnet.exe -CommandType Application).Source }
        $tool = "$root/tools/Hub.Catalog/bin/Release/net10.0/Hub.Catalog.dll"
        if (!(Test-Path -LiteralPath $tool)) { throw 'Build tools/Hub.Catalog in Release first.' }
        foreach ($arg in @($tool,'sign',$Candidate,$Output)) { $start.ArgumentList.Add($arg) }
        $start.Environment['CATALOG_PRIVATE_KEY'] = $key.ExportPkcs8PrivateKeyPem()
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        if ($ConfigureGitHub) {
            $process.StandardInput.Write($key.ExportPkcs8PrivateKeyPem())
            $process.StandardInput.Close()
        }
        $process.WaitForExit()
        if ($process.ExitCode) { throw "Catalog key operation failed ($($process.ExitCode))." }
    } finally { $process.Dispose() }
} finally {
    if ($der) { [Array]::Clear($der,0,$der.Length) }
    if ($start) { [void]$start.Environment.Remove('CATALOG_PRIVATE_KEY') }
    $key.Dispose()
}
