# Portable package: register the bundled SteamVR driver (folder "driver" next to this script).
# Close SteamVR before running. Usage:
#   powershell -ExecutionPolicy Bypass -File .\register_driver.ps1
# NOTE: Keep this file ASCII-only (Windows PowerShell 5.1 reads it with the ANSI code page).
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "find_vrpathreg.ps1")

$DriverDir = Join-Path $PSScriptRoot "driver"
if (-not (Test-Path (Join-Path $DriverDir "driver.vrdrivermanifest"))) {
    throw "driver.vrdrivermanifest not found in $DriverDir"
}
$VrPathReg = Find-VrPathReg
Write-Host "Using vrpathreg: $VrPathReg"
& $VrPathReg adddriver $DriverDir
if ($LASTEXITCODE -ne 0) { throw "vrpathreg.exe adddriver failed with exit code $LASTEXITCODE" }
Write-Host "Registered: $DriverDir"
& $VrPathReg show
