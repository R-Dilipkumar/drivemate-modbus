# Builds the downloadable zip: artifacts\DriveMate-win-x64.zip
# GitHub Actions runs this same script, so a local build and a CI build match.
#
# "Self-contained" bundles .NET with the app, so the person using it doesn't need to install .NET.

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$artifacts = Join-Path $root 'artifacts'
$output = Join-Path $artifacts 'DriveMate-win-x64'
$zip = Join-Path $artifacts 'DriveMate-win-x64.zip'

function Invoke-Checked {
    param([string] $Description, [scriptblock] $Command)

    Write-Host "== $Description"
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Description failed with exit code $LASTEXITCODE."
    }
}

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

Invoke-Checked 'Publishing the app' {
    dotnet publish (Join-Path $root 'src\DriveMate.App') -c Release -r win-x64 --self-contained -o $output
}

Invoke-Checked 'Publishing the simulator' {
    dotnet publish (Join-Path $root 'src\DriveMate.Simulator') -c Release -r win-x64 --self-contained `
        -p:PublishSingleFile=true -o (Join-Path $output 'simulator')
}

# A zip that looks fine but can't work must fail here, not on someone's PC.
$required = @(
    'DriveMate.App.exe',
    'plugins\DriveMate.Plugins.ServoDrive\DriveMate.Plugins.ServoDrive.dll',
    'simulator\DriveMate.Simulator.exe'
)
foreach ($file in $required) {
    if (-not (Test-Path (Join-Path $output $file))) {
        throw "The published output is missing $file."
    }
}

$forbidden = Join-Path $output 'plugins\DriveMate.Plugins.ServoDrive\DriveMate.Contracts.dll'
if (Test-Path $forbidden) {
    throw 'The plugin carries its own DriveMate.Contracts.dll, so the app could not recognise it.'
}

Copy-Item (Join-Path $root 'LICENSE') $output
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip

$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "Built $zip ($sizeMb MB)"
