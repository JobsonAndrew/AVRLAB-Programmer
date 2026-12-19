[CmdletBinding()]
param(
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$InnoSetupPath = '',

    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AvrProgrammer.App\AvrProgrammer.App.csproj'
$iss = Join-Path $root 'installer\AVRLAB.Programmer.iss'
$stage = Join-Path $root "artifacts\installer-stage\$Runtime"
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw 'Could not read the application version from the csproj file.'
}

if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }

    Write-Host 'Publishing self-contained build...'
    dotnet publish $project --nologo -c $Configuration -r $Runtime --self-contained true `
        -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -o $stage
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

if (-not (Test-Path -LiteralPath $stage)) {
    throw "Publish directory not found: $stage. Run the script without -SkipPublish."
}

$candidates = @()
if (-not [string]::IsNullOrWhiteSpace($InnoSetupPath)) {
    $candidates += $InnoSetupPath
    if (Test-Path -LiteralPath $InnoSetupPath -PathType Container) {
        $candidates += Join-Path $InnoSetupPath 'ISCC.exe'
    }
}
if (-not [string]::IsNullOrWhiteSpace($env:INNO_SETUP_COMPILER)) {
    $candidates += $env:INNO_SETUP_COMPILER
}
$candidates += @(
    (Join-Path $root 'artifacts\inno-tools\install\ISCC.exe'),
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path $env:USERPROFILE 'Desktop\Inno Setup 6\ISCC.exe')
)

$iscc = $candidates |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path -LiteralPath $_ -PathType Leaf) } |
    Select-Object -First 1

if (-not $iscc) {
    throw 'ISCC.exe (Inno Setup 6) was not found. Install Inno Setup 6 or pass -InnoSetupPath "C:\Program Files (x86)\Inno Setup 6".'
}

Write-Host "Inno Setup: $iscc"
$isccArgs = @(
    "/DAppVersion=$version",
    "/DPublishDir=$stage",
    $iss
)
& $iscc @isccArgs
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$output = Join-Path $root "publish\installer\AVRLAB.Programmer-$version-$Runtime-setup.exe"
if (-not (Test-Path -LiteralPath $output)) {
    throw "Installer was not created: $output"
}

Write-Host "Done: $output"
