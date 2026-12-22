param(
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.0.0',
    [switch]$Sign
)
$ErrorActionPreference = 'Stop'

function Invoke-WorshipSigning([string[]]$Paths) {
    $files = foreach ($path in $Paths) { (Get-Item -LiteralPath $path).FullName }
    Invoke-ArtifactSigning -Endpoint $env:AZURE_SIGNING_ENDPOINT `
        -CodeSigningAccountName $env:AZURE_SIGNING_ACCOUNT `
        -CertificateProfileName $env:AZURE_SIGNING_PROFILE `
        -Files ($files -join ',') -FileDigest SHA256 -TimestampDigest SHA256 `
        -TimestampRfc3161 'http://timestamp.acs.microsoft.com' `
        -ExcludeEnvironmentCredential -ExcludeWorkloadIdentityCredential -ExcludeManagedIdentityCredential `
        -ExcludeSharedTokenCacheCredential -ExcludeVisualStudioCredential -ExcludeVisualStudioCodeCredential `
        -ExcludeAzurePowerShellCredential -ExcludeAzureDeveloperCliCredential -ExcludeInteractiveBrowserCredential
    foreach ($file in $files) {
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($signature.Status -ne 'Valid' -or !$signature.TimeStamperCertificate) {
            throw "Missing timestamp or invalid signature on $file ($($signature.Status))"
        }
        Write-Host "Verified $file signed by $($signature.SignerCertificate.Subject)"
    }
}

if ($Sign) {
    foreach ($key in 'AZURE_SIGNING_ENDPOINT','AZURE_SIGNING_ACCOUNT','AZURE_SIGNING_PROFILE') {
        if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($key))) { throw "Missing $key" }
    }
    if ($env:AZURE_SIGNING_ENDPOINT -notmatch '^https://[a-z0-9-]+\.codesigning\.azure\.net/?$') {
        throw 'Expected the signing account regional HTTPS endpoint'
    }
    Import-Module ArtifactSigning -RequiredVersion 0.1.22
}
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $profile = if ($Architecture -eq 'arm64') { 'WindowsArm64' } else { 'WindowsX64' }
    $output = "artifacts/WorshipInc-$Version-$Architecture.exe"
    $payload = "artifacts/publish/$Architecture-$([guid]::NewGuid())"
    dotnet tool restore
    if ($LASTEXITCODE) { throw 'WiX restore failed' }
    if ($Architecture -eq 'x64') {
        dotnet tool run wix extension add WixToolset.BootstrapperApplications.wixext/5.0.2
        if ($LASTEXITCODE) { throw 'WiX bootstrapper extension restore failed' }
    }
    dotnet publish Desktop/Desktop.csproj -c Release "-p:PublishProfile=$profile" "-p:Version=$Version" -o $payload
    if ($LASTEXITCODE) { throw 'Windows publish failed' }
    Copy-Item -LiteralPath LICENSE.md -Destination $payload
    foreach ($name in 'WorshipInc.exe','Client.dll','Core.dll','coreclr.dll','Legacy/LegacyReader.exe','Phosphor-LICENSE.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $payload $name))) { throw "Missing $name" }
    }
    $source = (Resolve-Path $payload).Path
    $installer = "$source.msi"
    if ($Sign) {
        # Sign only our published binaries, leaving Microsoft and third-party files intact.
        $files = foreach ($name in 'WorshipInc.exe','WorshipInc.dll','Client.dll','Core.dll','Legacy/LegacyReader.exe') {
            Join-Path $source $name
        }
        $files += Get-ChildItem -LiteralPath $source -Recurse -File |
            Where-Object Name -In 'Client.resources.dll','Core.resources.dll' |
            Select-Object -ExpandProperty FullName
        Invoke-WorshipSigning $files
    }
    dotnet tool run wix build Packaging/Windows/WorshipInc.wxs -arch $Architecture -d "Version=$Version" -d "Payload=$source" -pdbtype none -out $installer
    if ($LASTEXITCODE) { throw 'Windows Installer packaging failed' }
    if ($Sign) { Invoke-WorshipSigning $installer }
    # The ARM64 MSI embeds the full payload. Avoid Burn's failing elevation handshake.
    if ($Architecture -eq 'arm64') {
        $msiOutput = "artifacts/WorshipInc-$Version-arm64.msi"
        Copy-Item -LiteralPath $installer -Destination $msiOutput -Force
        Get-FileHash -LiteralPath $msiOutput -Algorithm SHA256
        return
    }
    $bundle = if ($Sign) { "$source.bundle.exe" } else { $output }
    dotnet tool run wix build Packaging/Windows/Bundle.wxs -arch $Architecture -ext WixToolset.BootstrapperApplications.wixext/5.0.2 -d "Version=$Version" -d "Installer=$installer" -pdbtype none -out $bundle
    if ($LASTEXITCODE) { throw 'EXE packaging failed' }
    if ($Sign) {
        # Burn caches its engine separately for later repairs and uninstall.
        $engine = "$source.engine.exe"
        dotnet tool run wix burn detach $bundle -engine $engine
        if ($LASTEXITCODE) { throw 'Burn engine extraction failed' }
        Invoke-WorshipSigning $engine
        dotnet tool run wix burn reattach $bundle -engine $engine -o $output
        if ($LASTEXITCODE) { throw 'Burn engine reattachment failed' }
        Invoke-WorshipSigning $output
    }
    Get-FileHash -LiteralPath $output -Algorithm SHA256
} finally {
    Pop-Location
}
