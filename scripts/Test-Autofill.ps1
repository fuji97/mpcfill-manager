[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string]$InputPath,

    [switch]$Live,
    [switch]$Authenticated,
    [switch]$Interactive
)

$resolvedInput = (Resolve-Path -LiteralPath $InputPath).Path
$extension = [IO.Path]::GetExtension($resolvedInput)
$inputOption = switch ($extension.ToLowerInvariant()) {
    '.xml' { '--order' }
    '.mpcproj' { '--project' }
    default { throw "Autofill input must be an .xml order or .mpcproj project." }
}

$arguments = @(
    'run'
    '--project'
    'src/MpcOrderManager.Autofill.Cli'
    '--no-restore'
    '--'
    $inputOption
    $resolvedInput
)

if (-not $Live) { $arguments += '--dry-run' }
if (-not $Authenticated) { $arguments += '--anonymous' }
if (-not $Interactive) { $arguments += '--non-interactive' }

& dotnet @arguments
exit $LASTEXITCODE
