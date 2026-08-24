[CmdletBinding()]
param(
    [ValidatePattern('^win-(x64|x86|arm64)$')]
    [string] $RuntimeIdentifier = 'win-x64',

    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string] $Version = '1.0.0',

    [string] $CertificatePath,

    [SecureString] $CertificatePassword,

    [string] $Publisher = 'CN=MPC Order Manager',

    [string] $OutputDirectory = 'artifacts'
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$architecture = $RuntimeIdentifier.Substring(4)
$sdkBin = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory |
    Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName "x64\makeappx.exe" } |
    Where-Object { Test-Path -LiteralPath $_ } |
    Select-Object -First 1

if (-not $sdkBin) {
    throw 'MakeAppx.exe was not found. Install the Windows 10/11 SDK packaging tools.'
}

$signTool = Join-Path (Split-Path $sdkBin) 'signtool.exe'
if (-not (Test-Path -LiteralPath $signTool)) {
    throw 'SignTool.exe was not found beside MakeAppx.exe.'
}

if ($Version.Split('.').Count -eq 3) {
    $Version = "$Version.0"
}

$outputDirectory = [IO.Path]::GetFullPath((Join-Path $repositoryRoot $OutputDirectory))
$publishDirectory = Join-Path $outputDirectory "publish-$RuntimeIdentifier"
$packageDirectory = Join-Path $outputDirectory "package-$RuntimeIdentifier"
$packageName = "MpcOrderManager-$Version-$RuntimeIdentifier.msix"
$packagePath = Join-Path $outputDirectory $packageName
$certificateOutputPath = [IO.Path]::ChangeExtension($packagePath, '.cer')

Remove-Item -LiteralPath $publishDirectory -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $packageDirectory -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $outputDirectory, $packageDirectory -Force | Out-Null

Push-Location $repositoryRoot
try {
    dotnet publish src/MpcOrderManager/MpcOrderManager.csproj --configuration Release --runtime $RuntimeIdentifier --self-contained true --output $publishDirectory `
        -p:WindowsPackageType=None `
        -p:WindowsAppSDKSelfContained=true `
        -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
}
finally {
    Pop-Location
}

Copy-Item -Path (Join-Path $publishDirectory '*') -Destination $packageDirectory -Recurse -Force
$assetDirectory = Join-Path $packageDirectory 'Assets'
New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null

$icon = [Drawing.Icon]::ExtractAssociatedIcon((Join-Path $repositoryRoot 'src\MpcOrderManager\Assets\AppIcon.ico'))
foreach ($asset in @(
    @{ Name = 'Square44x44Logo.png'; Width = 44; Height = 44 },
    @{ Name = 'Square150x150Logo.png'; Width = 150; Height = 150 },
    @{ Name = 'Wide310x150Logo.png'; Width = 310; Height = 150 },
    @{ Name = 'StoreLogo.png'; Width = 50; Height = 50 }
)) {
    $bitmap = New-Object Drawing.Bitmap $asset.Width, $asset.Height
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([Drawing.Color]::Transparent)
    $scale = [Math]::Min($asset.Width / $icon.Width, $asset.Height / $icon.Height)
    $width = [int]($icon.Width * $scale)
    $height = [int]($icon.Height * $scale)
    $graphics.DrawIcon($icon, (New-Object Drawing.Rectangle ([int](($asset.Width - $width) / 2), [int](($asset.Height - $height) / 2), $width, $height)))
    $bitmap.Save((Join-Path $assetDirectory $asset.Name), [Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose()
    $bitmap.Dispose()
}
$icon.Dispose()

if ($CertificatePath) {
    $CertificatePath = (Resolve-Path -LiteralPath $CertificatePath).Path
    if (-not $CertificatePassword) { throw 'CertificatePassword is required when CertificatePath is supplied.' }
    $certificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2($CertificatePath, $CertificatePassword)
}
else {
    $certificate = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature -CertStoreLocation 'Cert:\CurrentUser\My' -KeyExportPolicy Exportable -HashAlgorithm sha256
    $CertificatePassword = ConvertTo-SecureString ([Guid]::NewGuid().ToString('N')) -AsPlainText -Force
    $pfxPath = Join-Path $outputDirectory 'MpcOrderManager-development-signing.pfx'
    Export-PfxCertificate -Cert $certificate -FilePath $pfxPath -Password $CertificatePassword | Out-Null
    $CertificatePath = $pfxPath
    Write-Warning "Created a development certificate at '$pfxPath'. Keep it private; distribute only the .cer file."
}

$manifest = Get-Content (Join-Path $repositoryRoot 'packaging\Package.appxmanifest.template') -Raw
$manifest = $manifest.Replace('__PUBLISHER__', $certificate.Subject).Replace('__VERSION__', $Version).Replace('__ARCHITECTURE__', $architecture)
Set-Content -LiteralPath (Join-Path $packageDirectory 'AppxManifest.xml') -Value $manifest -NoNewline -Encoding utf8

& $sdkBin pack /d $packageDirectory /p $packagePath /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx packaging failed.' }

$passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($CertificatePassword)
try {
    $plainPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($passwordPointer)
    & $signTool sign /fd SHA256 /a /f $CertificatePath /p $plainPassword $packagePath
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($passwordPointer)
}
if ($LASTEXITCODE -ne 0) { throw 'Signing the MSIX failed.' }

Export-Certificate -Cert $certificate -FilePath $certificateOutputPath -Force | Out-Null
Copy-Item (Join-Path $repositoryRoot 'packaging\Install-MpcOrderManager.ps1') (Join-Path $outputDirectory 'Install-MpcOrderManager.ps1') -Force

Write-Host "Created $packagePath"
Write-Host "Install with: .\Install-MpcOrderManager.ps1 -PackagePath .\$packageName"
