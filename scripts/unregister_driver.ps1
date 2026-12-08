$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot "find_vrpathreg.ps1")

$DriverDir = Join-Path $RepoRoot "driver\build\roy_finger_smoother"

$VrPathReg = Find-VrPathReg
Write-Host "Using vrpathreg: $VrPathReg"
Write-Host "Unregistering driver: $DriverDir"
& $VrPathReg removedriver $DriverDir
if ($LASTEXITCODE -ne 0) {
    throw "vrpathreg.exe removedriver failed with exit code $LASTEXITCODE"
}
Write-Host "Done. Current external drivers:"
& $VrPathReg show
