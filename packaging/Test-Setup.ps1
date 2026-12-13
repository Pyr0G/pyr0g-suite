#requires -Version 7.0
# Run only on a disposable Windows VM or a fresh CI runner.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Setup)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$brand = ([xml](Get-Content -Raw -LiteralPath "$root/config/Brand.props")).Project.PropertyGroup
$homeFolder = Join-Path $env:LOCALAPPDATA "Programs/$($brand.Product)"
$userData = Join-Path $env:LOCALAPPDATA 'Pyr0G/UtilityHub'
if ((Test-Path -LiteralPath $homeFolder) -or (Test-Path -LiteralPath $userData)) {
    throw 'Smoke testing requires a fresh Windows profile.'
}
function Invoke-HubSetupProcess([string]$File) {
    $proc = Start-Process -FilePath $File -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-') -PassThru -Wait -WindowStyle Hidden
    if ($proc.ExitCode -ne 0) { throw "Setup process failed with exit code $($proc.ExitCode)." }
}
$setupPath = (Resolve-Path -LiteralPath $Setup).Path
$expected = (Get-Content -Raw -LiteralPath "$setupPath.sha256").Split(' ')[0]
if ((Get-FileHash -LiteralPath $setupPath).Hash -ne $expected) { throw 'Checksum mismatch.' }
Invoke-HubSetupProcess $setupPath
$uninstaller = Join-Path $homeFolder 'unins000.exe'
try {
    $files = @(Get-ChildItem -LiteralPath "$homeFolder/catalog" -File -Filter '*.json')
    if ($files.Count -ne @(Get-ChildItem -LiteralPath "$root/catalog" -File -Filter '*.json').Count) {
        throw 'Setup did not deploy the expected catalog.'
    }
    $program = Join-Path $homeFolder 'Hub.Desktop.exe'
    $app = Start-Process -FilePath $program -WindowStyle Hidden -PassThru
    try {
        $limit = (Get-Date).AddSeconds(50)
        do {
            Start-Sleep -Milliseconds 500
            $app.Refresh()
            if ($app.HasExited) { throw 'The packaged app exited before rendering.' }
        } while ($app.MainWindowTitle -ne $brand.Product -and (Get-Date) -lt $limit)
        if ($app.MainWindowTitle -ne $brand.Product) { throw 'The launcher window did not appear.' }
        if (Test-Path -LiteralPath "$userData/Apps") { throw 'First run should not install utilities.' }
        if (!$app.CloseMainWindow() -or !$app.WaitForExit(15000)) { throw 'Could not close the launcher.' }
    } finally {
        if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
        $app.Dispose()
    }
} finally {
    if (Test-Path -LiteralPath $uninstaller) { Invoke-HubSetupProcess $uninstaller }
}
if (Test-Path -LiteralPath "$homeFolder/Hub.Desktop.exe") { throw 'Launcher was left behind after uninstall.' }
Write-Host 'Passed setup, startup and uninstall checks.'
