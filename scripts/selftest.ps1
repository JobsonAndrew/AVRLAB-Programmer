[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root 'artifacts\selftest'
}

$exe = Join-Path $root "src\AvrProgrammer.App\bin\$Configuration\net10.0-windows\AVRLAB.Programmer.exe"
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Error "Сначала соберите проект: $exe не найден."
    exit 1
}

if (Test-Path -LiteralPath $OutputDirectory) {
    Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
}

$process = Start-Process -FilePath $exe -ArgumentList @('--selftest', $OutputDirectory) -PassThru -Wait
Write-Host "Код возврата self-test: $($process.ExitCode)"
$report = Join-Path $OutputDirectory 'selftest-report.txt'
if (Test-Path -LiteralPath $report) {
    Get-Content -LiteralPath $report -Encoding UTF8
}

exit $process.ExitCode
