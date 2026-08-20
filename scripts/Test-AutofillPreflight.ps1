[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string]$OrderPath
)

$env:MPCFILL_AUTOFILL_TEST_ORDER = (Resolve-Path -LiteralPath $OrderPath).Path
dotnet test MpcOrderManager.slnx --filter "FullyQualifiedName~AutofillPreflightTests"
exit $LASTEXITCODE
