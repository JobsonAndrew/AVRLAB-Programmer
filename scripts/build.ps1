[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

dotnet build (Join-Path $root 'AvrProgrammer.sln') --nologo -c $Configuration
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
