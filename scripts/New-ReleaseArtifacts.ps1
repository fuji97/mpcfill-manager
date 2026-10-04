[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$')]
    [string] $Version,

    [ValidatePattern('^v\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$')]
    [string] $ReleaseTag = "v$Version",

    [ValidateSet('win-x64', 'win-arm64')]
    [string[]] $RuntimeIdentifiers = @('win-x64', 'win-arm64'),

    [string] $OutputDirectory = 'artifacts',

    [string] $InnoCompilerPath
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$solutionPath = Join-Path $repositoryRoot 'MpcOrderManager.slnx'
$projectPath = Join-Path $repositoryRoot 'src\MpcOrderManager\MpcOrderManager.csproj'
$installerScript = Join-Path $repositoryRoot 'packaging\MpcOrderManager.iss'
$outputDirectoryPath = [IO.Path]::GetFullPath((Join-Path $repositoryRoot $OutputDirectory))
Add-Type -AssemblyName System.IO.Compression.FileSystem

if ($ReleaseTag -ne "v$Version") {
    throw "ReleaseTag must be exactly 'v$Version'."
}

if ([string]::IsNullOrWhiteSpace($InnoCompilerPath)) {
    $innoCommand = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($innoCommand) {
        $InnoCompilerPath = $innoCommand.Source
    }
    else {
        $InnoCompilerPath = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
            "${env:ProgramFiles}\Inno Setup 6\ISCC.exe"
            "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
            "${env:ProgramFiles}\Inno Setup 7\ISCC.exe"
            "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe"
            "${env:LOCALAPPDATA}\Programs\Inno Setup 7\ISCC.exe"
        ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
}

if ([string]::IsNullOrWhiteSpace($InnoCompilerPath) -or -not (Test-Path -LiteralPath $InnoCompilerPath)) {
    throw 'ISCC.exe was not found. Install Inno Setup 6 or 7, or pass -InnoCompilerPath.'
}

$InnoCompilerPath = (Resolve-Path -LiteralPath $InnoCompilerPath).Path
$versionParts = $Version.Split('-', 2)[0].Split('+', 2)[0].Split('.')
$numericVersion = "$($versionParts[0]).$($versionParts[1]).$($versionParts[2]).0"

New-Item -ItemType Directory -Path $outputDirectoryPath -Force | Out-Null

& dotnet restore $solutionPath --locked-mode
if ($LASTEXITCODE -ne 0) {
    throw 'Restoring release dependencies failed.'
}

$nuGetPackagesRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
$hostArchitecture = if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'arm64' } else { 'x64' }
$makePriPath = Get-ChildItem -Path (Join-Path $nuGetPackagesRoot 'microsoft.windows.sdk.buildtools') -Recurse -Filter 'makepri.exe' -ErrorAction SilentlyContinue |
    Where-Object { $_.Directory.Name -eq $hostArchitecture } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $makePriPath) {
    throw 'makepri.exe was not found in the restored Microsoft.Windows.SDK.BuildTools package.'
}

foreach ($runtimeIdentifier in $RuntimeIdentifiers) {
    $publishDirectory = Join-Path $outputDirectoryPath "publish-$runtimeIdentifier"
    $portableArchive = Join-Path $outputDirectoryPath "MpcOrderManager-$ReleaseTag-$runtimeIdentifier-portable.zip"
    $setupPath = Join-Path $outputDirectoryPath "MpcOrderManager-$ReleaseTag-$runtimeIdentifier-setup.exe"

    Remove-Item -LiteralPath $publishDirectory -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $portableArchive -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $setupPath -Force -ErrorAction SilentlyContinue

    # A prior non-self-contained build leaves an MpcOrderManager.pri without the Windows App SDK
    # framework resources, and publish reuses it as up to date. Clean with the publish properties first.
    & dotnet clean $projectPath `
        --configuration Release `
        --runtime $runtimeIdentifier `
        -p:WindowsPackageType=None `
        -p:WindowsAppSDKSelfContained=true
    if ($LASTEXITCODE -ne 0) {
        throw "Cleaning $runtimeIdentifier failed."
    }

    & dotnet publish $projectPath `
        --configuration Release `
        --runtime $runtimeIdentifier `
        --self-contained true `
        --no-restore `
        --output $publishDirectory `
        -p:WindowsPackageType=None `
        -p:WindowsAppSDKSelfContained=true `
        -p:Version=$Version `
        -p:InformationalVersion=$ReleaseTag `
        -p:IncludeSourceRevisionInInformationalVersion=false `
        -p:DebugSymbols=false `
        -p:DebugType=None
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing $runtimeIdentifier failed."
    }

    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'LICENSE') -Destination (Join-Path $publishDirectory 'LICENSE.txt') -Force

    $executablePath = Join-Path $publishDirectory 'MpcOrderManager.exe'
    foreach ($requiredPath in @(
        $executablePath
        (Join-Path $publishDirectory 'MpcOrderManager.dll')
        (Join-Path $publishDirectory 'MpcOrderManager.pri')
        (Join-Path $publishDirectory 'Microsoft.WindowsAppRuntime.Bootstrap.dll')
        (Join-Path $publishDirectory 'Microsoft.ui.xaml.dll')
        (Join-Path $publishDirectory 'hostfxr.dll')
        (Join-Path $publishDirectory 'Assets\AppIcon.ico')
        (Join-Path $publishDirectory 'LICENSE.txt')
    )) {
        if (-not (Test-Path -LiteralPath $requiredPath)) {
            throw "The self-contained $runtimeIdentifier publish is missing '$requiredPath'."
        }
    }

    $priDumpPath = Join-Path $outputDirectoryPath "pri-$runtimeIdentifier.xml"
    & $makePriPath dump /if (Join-Path $publishDirectory 'MpcOrderManager.pri') /of $priDumpPath /dt detailed /o | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Dumping the $runtimeIdentifier MpcOrderManager.pri failed."
    }
    $priResources = ([xml](Get-Content -LiteralPath $priDumpPath -Raw)).SelectNodes('//NamedResource') | ForEach-Object { $_.uri }
    Remove-Item -LiteralPath $priDumpPath -Force
    if (-not ($priResources -like '*/Files/Microsoft.UI.Xaml/Themes/generic.xbf')) {
        throw "The $runtimeIdentifier MpcOrderManager.pri lacks the self-contained Windows App SDK XAML resources."
    }

    $expectedMachine = if ($runtimeIdentifier -eq 'win-x64') { 0x8664 } else { 0xAA64 }
    $stream = [IO.File]::OpenRead($executablePath)
    $reader = [IO.BinaryReader]::new($stream)
    try {
        $stream.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        $stream.Position = $peOffset + 4
        $machine = $reader.ReadUInt16()
    }
    finally {
        $reader.Dispose()
        $stream.Dispose()
    }

    if ($machine -ne $expectedMachine) {
        throw ('The {0} executable has PE machine 0x{1:X4}; expected 0x{2:X4}.' -f $runtimeIdentifier, $machine, $expectedMachine)
    }

    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($executablePath).FileVersion
    if (-not $fileVersion.StartsWith("$($versionParts[0]).$($versionParts[1]).$($versionParts[2]).", [StringComparison]::Ordinal)) {
        throw "The executable file version '$fileVersion' does not match release version '$Version'."
    }

    [IO.Compression.ZipFile]::CreateFromDirectory($publishDirectory, $portableArchive, [IO.Compression.CompressionLevel]::Optimal, $false)

    $allowedArchitecture = if ($runtimeIdentifier -eq 'win-x64') { 'x64compatible and not arm64' } else { 'arm64' }
    & $InnoCompilerPath `
        '/Qp' `
        "/DSourceDir=$publishDirectory" `
        "/DOutputDir=$outputDirectoryPath" `
        "/DAppVersion=$Version" `
        "/DNumericVersion=$numericVersion" `
        "/DReleaseTag=$ReleaseTag" `
        "/DRuntimeIdentifier=$runtimeIdentifier" `
        "/DAllowedArchitecture=$allowedArchitecture" `
        $installerScript
    if ($LASTEXITCODE -ne 0) {
        throw "Building the $runtimeIdentifier installer failed."
    }

    if (-not (Test-Path -LiteralPath $setupPath)) {
        throw "Inno Setup did not create '$setupPath'."
    }
}

$checksumPath = Join-Path $outputDirectoryPath 'SHA256SUMS.txt'
$releaseArtifacts = foreach ($runtimeIdentifier in $RuntimeIdentifiers) {
    Get-Item -LiteralPath (Join-Path $outputDirectoryPath "MpcOrderManager-$ReleaseTag-$runtimeIdentifier-setup.exe")
    Get-Item -LiteralPath (Join-Path $outputDirectoryPath "MpcOrderManager-$ReleaseTag-$runtimeIdentifier-portable.zip")
}
$checksumLines = $releaseArtifacts |
    Sort-Object Name |
    ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($_.Name)"
    }

[IO.File]::WriteAllLines($checksumPath, $checksumLines, [Text.UTF8Encoding]::new($false))

foreach ($line in Get-Content -LiteralPath $checksumPath) {
    if ($line -notmatch '^([0-9a-f]{64})  (.+)$') {
        throw "Invalid checksum line: $line"
    }

    $actualHash = (Get-FileHash -LiteralPath (Join-Path $outputDirectoryPath $Matches[2]) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $Matches[1]) {
        throw "Checksum verification failed for '$($Matches[2])'."
    }
}

Write-Host "Created release artifacts in '$outputDirectoryPath'."
