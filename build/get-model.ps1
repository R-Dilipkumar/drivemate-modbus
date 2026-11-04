# Downloads the helper's AI model, about 2.4 GB, and checks that the file is exactly the expected one.
# Run it once. The app works without the model, but then it only shows parts of the manual.
#   powershell -ExecutionPolicy Bypass -File build/get-model.ps1

$ErrorActionPreference = 'Stop'

$name = 'Phi-4-mini-instruct-Q4_K_M.gguf'
$url = "https://huggingface.co/unsloth/Phi-4-mini-instruct-GGUF/resolve/main/$name"
$expectedHash = '88c00229914083cd112853aab84ed51b87bdf6b9ce42f532d8c85c7c63b1730a'

$folder = Join-Path $env:LOCALAPPDATA 'DriveMate\models'
$final = Join-Path $folder $name
if (Test-Path $final) {
    "$name is already installed in $folder."
    return
}

New-Item -ItemType Directory -Force $folder | Out-Null

# A temporary name until the hash passes, so the app can never load a half-finished file.
$part = "$final.part"
"Downloading $url"
& curl.exe -L --fail --retry 5 --retry-all-errors --retry-delay 10 -C - -o $part $url
if ($LASTEXITCODE -ne 0) { throw "The download failed. Run this script again to continue it." }

$hash = (Get-FileHash $part -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne $expectedHash) {
    Remove-Item $part
    throw "The downloaded file isn't the expected one, so it was deleted. Got $hash."
}

Move-Item $part $final
"Installed $name in $folder."
