[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PackagePath,

    [string] $CertificatePath,

    [switch] $TrustSelfSignedCertificate
)

$ErrorActionPreference = 'Stop'

$PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
if ([string]::IsNullOrWhiteSpace($CertificatePath)) {
    $CertificatePath = [IO.Path]::ChangeExtension($PackagePath, '.cer')
}

if (-not (Test-Path -LiteralPath $CertificatePath)) {
    throw "The signing certificate '$CertificatePath' was not found. Supply it with -CertificatePath."
}

$CertificatePath = (Resolve-Path -LiteralPath $CertificatePath).Path
$certificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2($CertificatePath)

if (-not (Get-ChildItem Cert:\CurrentUser\TrustedPeople | Where-Object Thumbprint -eq $certificate.Thumbprint)) {
    Import-Certificate -FilePath $CertificatePath -CertStoreLocation Cert:\CurrentUser\TrustedPeople | Out-Null
}

if ($TrustSelfSignedCertificate -and -not (Get-ChildItem Cert:\CurrentUser\Root | Where-Object Thumbprint -eq $certificate.Thumbprint)) {
    Import-Certificate -FilePath $CertificatePath -CertStoreLocation Cert:\CurrentUser\Root | Out-Null
}

Add-AppxPackage -Path $PackagePath
