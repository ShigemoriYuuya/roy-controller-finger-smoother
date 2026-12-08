# Portable package: unregister the bundled SteamVR driver and remove the GUI's auto start entries.
# Close SteamVR before running. Usage:
#   powershell -ExecutionPolicy Bypass -File .\unregister_driver.ps1
# NOTE: Keep this file ASCII-only (Windows PowerShell 5.1 reads it with the ANSI code page).
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "find_vrpathreg.ps1")

$Gui = Join-Path $PSScriptRoot "gui\RoyFingerSmoother.exe"
$DriverDir = Join-Path $PSScriptRoot "driver"

# 1. Make a running GUI exit
if (Test-Path $Gui) {
    Start-Process -FilePath $Gui -ArgumentList "--quit" -Wait
}

# 2. Unregister the driver first, so a vrserver started by step 3 does not load it
$VrPathReg = Find-VrPathReg
Write-Host "Using vrpathreg: $VrPathReg"
& $VrPathReg removedriver $DriverDir
if ($LASTEXITCODE -ne 0) { throw "vrpathreg.exe removedriver failed with exit code $LASTEXITCODE" }
Write-Host "Unregistered: $DriverDir"

# 3. Remove the SteamVR / Windows auto start entries of the GUI
if (Test-Path $Gui) {
    Start-Process -FilePath $Gui -ArgumentList "--unregister-startup" -Wait
}

& $VrPathReg show
