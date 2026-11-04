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
foreach ($file in 'DriveMate.App.exe', 'simulator\DriveMate.Simulator.exe') {
    if (-not (Test-Path (Join-Path $output $file))) {
        throw "The published output is missing $file."
    }
}

# Every plugin in the source must arrive in the zip, in the form the app can load.
$pluginNames = Get-ChildItem (Join-Path $root 'src\Plugins') -Directory | Select-Object -ExpandProperty Name
foreach ($name in $pluginNames) {
    $folder = Join-Path $output "plugins\$name"
    if (-not (Test-Path (Join-Path $folder "$name.dll"))) {
        throw "The published output is missing the $name plugin."
    }

    if (Test-Path (Join-Path $folder 'DriveMate.Contracts.dll')) {
        throw "$name carries its own DriveMate.Contracts.dll, so the app could not recognise it."
    }

    if (-not (Test-Path (Join-Path $folder 'manual.pdf'))) {
        throw "The published output is missing the $name manual, so the helper couldn't use it."
    }
}

# The AI library brings its files for every platform. This zip is only for 64-bit Windows.
Get-ChildItem (Join-Path $output 'runtimes') -Directory |
    Where-Object { $_.Name -ne 'win-x64' } |
    Remove-Item -Recurse -Force

# The AI model isn't in the zip, but the library that runs it must be.
if (-not (Get-ChildItem (Join-Path $output 'runtimes\win-x64') -Recurse -Filter 'llama.dll' -ErrorAction SilentlyContinue)) {
    throw 'The published output is missing the library that runs the AI model.'
}

Copy-Item (Join-Path $root 'LICENSE') $output

# The AI model isn't in the zip, so the script that fetches it must be.
Copy-Item (Join-Path $PSScriptRoot 'get-model.ps1') $output
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip

$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "Built $zip ($sizeMb MB)"
