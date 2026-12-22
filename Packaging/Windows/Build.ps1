param(
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.0.0'
)
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $profile = if ($Architecture -eq 'arm64') { 'WindowsArm64' } else { 'WindowsX64' }
    $output = "artifacts/WorshipInc-$Version-$Architecture.exe"
    $payload = "artifacts/publish/$Architecture-$([guid]::NewGuid())"
    dotnet tool restore
    if ($LASTEXITCODE) { throw 'WiX restore failed' }
    dotnet tool run wix extension add WixToolset.BootstrapperApplications.wixext/5.0.2
    if ($LASTEXITCODE) { throw 'WiX bootstrapper extension restore failed' }
    dotnet publish Desktop/Desktop.csproj -c Release "-p:PublishProfile=$profile" "-p:Version=$Version" -o $payload
    if ($LASTEXITCODE) { throw 'Windows publish failed' }
    Copy-Item -LiteralPath LICENSE.md -Destination $payload
    foreach ($name in 'WorshipInc.exe','Client.dll','Core.dll','coreclr.dll','Legacy/LegacyReader.exe','Phosphor-LICENSE.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $payload $name))) { throw "Missing $name" }
    }
    $source = (Resolve-Path $payload).Path
    $installer = "$source.msi"
    dotnet tool run wix build Packaging/Windows/WorshipInc.wxs -arch $Architecture -d "Version=$Version" -d "Payload=$source" -pdbtype none -out $installer
    if ($LASTEXITCODE) { throw 'Windows Installer packaging failed' }
    dotnet tool run wix build Packaging/Windows/Bundle.wxs -arch $Architecture -ext WixToolset.BootstrapperApplications.wixext/5.0.2 -d "Version=$Version" -d "Installer=$installer" -pdbtype none -out $output
    if ($LASTEXITCODE) { throw 'EXE packaging failed' }
    Get-FileHash -LiteralPath $output -Algorithm SHA256
} finally {
    Pop-Location
}
