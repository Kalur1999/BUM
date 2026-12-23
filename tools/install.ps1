# Copies the built module into Unturned's Modules folder. Close the game first (it locks the DLL).
param([string]$UnturnedDir = "D:\steamgame\steamapps\common\Unturned")
$src = Join-Path $PSScriptRoot "..\dist\BetterUnturnedMaps"
$dst = Join-Path $UnturnedDir "Modules\BetterUnturnedMaps"
if (-not (Test-Path $src)) { Write-Error "Build first: dotnet build src\BetterUnturnedMaps -c Release"; exit 1 }
New-Item -ItemType Directory -Force $dst | Out-Null
try {
    Copy-Item "$src\*" $dst -Force -ErrorAction Stop
} catch {
    Write-Error "Install failed (is Unturned still running?): $($_.Exception.Message)"
    exit 1
}
Write-Host "Installed BetterUnturnedMaps to $dst"
