[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-x86', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    [switch]$SelfContained,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AvrProgrammer.App\AvrProgrammer.App.csproj'
$output = Join-Path $root "publish\$Runtime"
$selfContainedValue = if ($SelfContained) { 'true' } else { 'false' }

dotnet publish $project --nologo -c $Configuration -r $Runtime --self-contained $selfContainedValue -p:PublishSingleFile=false -o $output
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Готово: $output"
