[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

dotnet test (Join-Path $root 'tests\AvrProgrammer.Core.Tests\AvrProgrammer.Core.Tests.csproj') --nologo -c $Configuration
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
