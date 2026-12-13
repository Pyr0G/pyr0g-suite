#requires -Version 7.0
param(
    [string]$Version,
    [ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$SigningThumbprint
)

$ErrorActionPreference = 'Stop'
if ($SigningThumbprint) {
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$SigningThumbprint"
    if (!$cert.HasPrivateKey -or !$cert.Verify() -or
        $cert.EnhancedKeyUsageList.ObjectId -notcontains '1.3.6.1.5.5.7.3.3') {
        throw 'A trusted, current code-signing certificate with a private key is required.'
    }
    $signTool = (Get-Command signtool.exe -CommandType Application).Source
    $signArgs = @('sign','/sha1',$SigningThumbprint,'/fd','SHA256','/tr','http://timestamp.digicert.com','/td','SHA256')
}
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").ProviderPath
$brand = ([xml](Get-Content -Raw -LiteralPath "$root/config/Brand.props")).Project.PropertyGroup
if (!$Version) { $Version = $brand.SelectSingleNode('Version').InnerText }
if ($Version -notmatch '^\d{1,5}\.\d{1,5}\.\d{1,5}$' -or
    ($Version.Split('.') | Where-Object { [int]$_ -gt 65534 })) {
    throw 'Expected a three-part numeric version, for example 0.1.0.'
}
$fileBase = ($brand.Product -replace '\s+', '-') + '-Setup-x64'
if ($fileBase -notmatch '^[\w.-]+$') { throw 'The product name cannot be used in a setup filename.' }
$dotnet = "$root/.tools/dotnet/dotnet.exe"
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe -CommandType Application).Source }
$artifacts = [IO.Directory]::CreateDirectory("$root/artifacts").FullName
$work = [IO.Directory]::CreateDirectory("$artifacts/.build-$([guid]::NewGuid().ToString('N'))").FullName
$publish = Join-Path $work 'publish'

try {
    # Extract the pinned compiler into a new workspace even when using a cached package.
    $package = "$root/.tools/inno.nupkg"
    if (!(Test-Path -LiteralPath $package)) {
        $package = "$work/inno.nupkg"
        Invoke-WebRequest -Uri 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/7.1.1/tools.innosetup.7.1.1.nupkg' -OutFile $package
    }
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne
        '116CC1548C861F2F9BB9AEF9B3017ED834E49804B6435853A8B6BA2E8F76BA67') {
        throw 'Tools.InnoSetup 7.1.1 failed SHA-256 verification.'
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($package, "$work/inno")

    $publishArgs = @(
        'publish', "$root/src/Hub.Desktop/Hub.Desktop.csproj", '--configuration', 'Release',
        '--runtime', 'win-x64', '--self-contained', 'true', '--output', $publish,
        "-p:Version=$Version", '-p:PublishSingleFile=false', '-p:PublishTrimmed=false',
        '-p:DebugType=None', '-p:DebugSymbols=false', '-p:ContinuousIntegrationBuild=true'
    )
    & $dotnet @publishArgs
    if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)." }

    # Only the desktop application, runtime dependencies and exact public JSON definitions ship.
    $required = @('Hub.Desktop.exe', 'Hub.Desktop.dll', 'Hub.Desktop.deps.json', 'Hub.Desktop.runtimeconfig.json',
        'Hub.Core.dll', 'Hub.Install.dll', 'Hub.Windows.dll', 'Microsoft.Management.Deployment.dll',
        'Microsoft.Management.Deployment.winmd', 'PresentationFramework.dll', 'coreclr.dll', 'hostfxr.dll')
    foreach ($name in $required) {
        if (!(Test-Path -LiteralPath "$publish/$name" -PathType Leaf)) { throw "Missing application file $name." }
    }
    $catalog = @(Get-ChildItem -LiteralPath "$root/catalog" -File -Filter '*.json')
    if (!$catalog.Count) { throw 'The public catalog is empty.' }
    foreach ($definition in $catalog) {
        $copy = Get-FileHash -LiteralPath "$publish/catalog/$($definition.Name)"
        if ($copy.Hash -ne (Get-FileHash -LiteralPath $definition.FullName).Hash) {
            throw "Published catalog entry differs from $($definition.Name)."
        }
    }
    foreach ($file in Get-ChildItem -LiteralPath $publish -Force -Recurse) {
        $path = [IO.Path]::GetRelativePath($publish, $file.FullName).Replace('\', '/')
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link in publish output: $path" }
        if ($file.PSIsContainer) { continue }
        if ($path -match '^catalog/[^/]+\.json$' -and $file.Name -in $catalog.Name) { continue }
        if ($path -match '^[^/]+\.dll$|^[a-zA-Z-]+/[^/]+\.resources\.dll$') { continue }
        if ($path -in $required -or $path -eq 'createdump.exe') { continue }
        throw "Unexpected file in publish output: $path"
    }

    $signFlags = @()
    if ($SigningThumbprint) {
        foreach ($binary in @('Hub.Desktop.exe','Hub.Desktop.dll','Hub.Core.dll','Hub.Windows.dll','Hub.Install.dll')) {
            & $signTool @signArgs "$publish/$binary"
            if ($LASTEXITCODE) { throw "Could not sign $binary." }
            & $signTool verify /pa "$publish/$binary"
            if ($LASTEXITCODE) { throw "Signature verification failed for $binary." }
        }
        $command = '$q' + $signTool + '$q ' + ($signArgs -join ' ') + ' $f'
        $signFlags = @('--define=SignBinaries', "--signtool=HubPublisherSign=$command")
    }
    $compilerArgs = @(
        '--quiet', '--no-ide-signtools', "--output-dir=$work", "--output-filename=$fileBase",
        "--define=PublishDir=$publish", "--define=HubName=$($brand.Product)", "--define=HubVersion=$Version",
        "--define=HubPublisher=$($brand.Company)", "--define=HubRepository=$($brand.RepositoryUrl)"
    ) + $signFlags + @("$PSScriptRoot/Hub.iss")
    & "$work/inno/tools/ISCC.exe" @compilerArgs
    if ($LASTEXITCODE) { throw "Inno Setup failed ($LASTEXITCODE)." }
    $setup = "$fileBase.exe"
    if ($SigningThumbprint) {
        & $signTool verify /pa "$work/$setup"
        if ($LASTEXITCODE) { throw 'Signature verification failed for the installer.' }
    }
    $hash = (Get-FileHash -LiteralPath "$work/$setup" -Algorithm SHA256).Hash
    Set-Content -LiteralPath "$work/$setup.sha256" -Encoding ascii -Value "$hash  $setup"
    Copy-Item -LiteralPath "$work/$setup", "$work/$setup.sha256" -Destination $artifacts -Force
    Write-Output "Built $artifacts\$setup ($($catalog.Count) utilities listed, none bundled)."
    Write-Output "SHA-256 $hash"
}
finally {
    $cleanup = (Resolve-Path -LiteralPath $work).ProviderPath
    if ([IO.Path]::GetDirectoryName($cleanup) -eq $artifacts -and
        [IO.Path]::GetFileName($cleanup) -match '^\.build-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $cleanup -Recurse -Force
    }
}
