$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot "find_vrpathreg.ps1")

$DriverDir = Join-Path $RepoRoot "driver\build\roy_finger_smoother"
$DriverDll = Join-Path $DriverDir "bin\win64\driver_roy_finger_smoother.dll"

if (-not (Test-Path $DriverDll)) {
    throw "Built driver not found: $DriverDll`nRun: cmake --build driver/build --config Release"
}

$VrPathReg = Find-VrPathReg
Write-Host "Using vrpathreg: $VrPathReg"
Write-Host "Registering driver: $DriverDir"
& $VrPathReg adddriver $DriverDir
if ($LASTEXITCODE -ne 0) {
    throw "vrpathreg.exe adddriver failed with exit code $LASTEXITCODE"
}
Write-Host "Done. Current external drivers:"
& $VrPathReg show
