# Build the release artifacts of Roy Controller Finger Smoother:
#   dist\RoyFingerSmoother-Setup-v<ver>-win-x64.exe     (Inno Setup installer)
#   dist\RoyFingerSmoother-Portable-v<ver>-win-x64.zip  (portable package)
#   dist\SHA256SUMS.txt
#
# Usage (from the repository root):
#   powershell -ExecutionPolicy Bypass -File .\scripts\build_release.ps1
#   powershell -ExecutionPolicy Bypass -File .\scripts\build_release.ps1 -SkipInstaller
#
# Requirements: Visual Studio 2022 (C++ build tools, CMake), .NET 8 SDK, Inno Setup 6.
# NOTE: Keep this file ASCII-only (Windows PowerShell 5.1 reads it with the ANSI code page).
param(
    [string]$Version = "",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

# ---------------------------------------------------------------- version
$CsProj = Join-Path $RepoRoot "gui\RoyFingerSmoother.csproj"
$ProjVersion = ([xml](Get-Content $CsProj -Raw -Encoding UTF8)).Project.PropertyGroup |
    ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
if (-not $Version) { $Version = $ProjVersion }
if ($Version -ne $ProjVersion) {
    throw "Version mismatch: -Version $Version but RoyFingerSmoother.csproj has $ProjVersion"
}
Write-Host "== Roy Controller Finger Smoother v$Version ==" -ForegroundColor Cyan

# ---------------------------------------------------------------- tools
function Find-Tool([string]$Name, [string[]]$Candidates) {
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($c in $Candidates) { if ($c -and (Test-Path $c)) { return $c } }
    throw "$Name not found. Checked PATH and:`n  $($Candidates -join "`n  ")"
}

$VsWhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$VsCMake = $null
if (Test-Path $VsWhere) {
    $vsPath = & $VsWhere -latest -products * -property installationPath
    if ($vsPath) {
        $VsCMake = Join-Path $vsPath "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
    }
}
$CMake = Find-Tool "cmake" @($VsCMake)
$Dotnet = Find-Tool "dotnet" @("$env:ProgramFiles\dotnet\dotnet.exe")
$Iscc = $null
if (-not $SkipInstaller) {
    $Iscc = Find-Tool "ISCC" @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe")
}

# ---------------------------------------------------------------- paths
$Dist = Join-Path $RepoRoot "dist"
$Stage = Join-Path $Dist "stage"
$PackageName = "RoyFingerSmoother"
$PkgDir = Join-Path $Stage $PackageName
if (Test-Path $Dist) { Remove-Item $Dist -Recurse -Force }
New-Item -ItemType Directory -Force $PkgDir | Out-Null

# ---------------------------------------------------------------- driver
Write-Host "-- Building driver (Release)" -ForegroundColor Cyan
$DriverBuild = Join-Path $RepoRoot "driver\build"
& $CMake -S (Join-Path $RepoRoot "driver") -B $DriverBuild -A x64
if ($LASTEXITCODE -ne 0) { throw "cmake configure failed ($LASTEXITCODE)" }
& $CMake --build $DriverBuild --config Release
if ($LASTEXITCODE -ne 0) { throw "cmake build failed ($LASTEXITCODE)" }

$DriverOut = Join-Path $DriverBuild "roy_finger_smoother"
$DriverStage = Join-Path $PkgDir "driver"
New-Item -ItemType Directory -Force (Join-Path $DriverStage "bin\win64") | Out-Null
Copy-Item (Join-Path $DriverOut "driver.vrdrivermanifest") $DriverStage
Copy-Item (Join-Path $DriverOut "bin\win64\driver_roy_finger_smoother.dll") (Join-Path $DriverStage "bin\win64")

# ---------------------------------------------------------------- GUI
Write-Host "-- Publishing GUI (Release, framework-dependent, win-x64)" -ForegroundColor Cyan
$GuiStage = Join-Path $PkgDir "gui"
& $Dotnet publish $CsProj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o $GuiStage -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
Get-ChildItem $GuiStage -Filter *.pdb -Recurse | Remove-Item -Force

# ---------------------------------------------------------------- documents
Copy-Item (Join-Path $RepoRoot "LICENSE") (Join-Path $PkgDir "LICENSE.txt")
Copy-Item (Join-Path $RepoRoot "THIRD_PARTY_NOTICES.md") $PkgDir
foreach ($doc in @("README.md", "README.ja.md", "CHANGELOG.md")) {
    $p = Join-Path $RepoRoot $doc
    if (Test-Path $p) { Copy-Item $p $PkgDir }
}

# ---------------------------------------------------------------- local path scan
Write-Host "-- Scanning binaries for local paths" -ForegroundColor Cyan
$Forbidden = @(
    $RepoRoot,
    (Split-Path -Leaf $RepoRoot),
    $env:USERNAME,
    $env:USERPROFILE
) | Where-Object { $_ -and $_.Length -ge 4 } | Select-Object -Unique
# The .NET apphost template contains Microsoft's own build path ending in apphost.pdb; it is allowed.
$PdbPattern = '[A-Za-z]:\\[^\x00"<>|]{0,200}\.pdb'
$Problems = @()
foreach ($bin in Get-ChildItem $PkgDir -Recurse -Include *.dll, *.exe) {
    $bytes = [IO.File]::ReadAllBytes($bin.FullName)
    # UTF-8 and UTF-16LE at both byte alignments
    $texts = @(
        [Text.Encoding]::UTF8.GetString($bytes),
        [Text.Encoding]::Unicode.GetString($bytes),
        [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1))
    foreach ($t in $texts) {
        foreach ($f in $Forbidden) {
            if ($t.IndexOf($f, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $Problems += "$($bin.Name): contains '$f'"
            }
        }
        foreach ($m in [regex]::Matches($t, $PdbPattern)) {
            if ($m.Value -notmatch '\\apphost\.pdb$') { $Problems += "$($bin.Name): PDB path '$($m.Value)'" }
        }
    }
}
if ($Problems.Count -gt 0) {
    $Problems | Select-Object -Unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    throw "Local path scan failed"
}
Write-Host "   OK (no local paths)"

# ---------------------------------------------------------------- portable zip
Write-Host "-- Creating portable zip" -ForegroundColor Cyan
$PortableDir = Join-Path $Stage "portable\$PackageName"
New-Item -ItemType Directory -Force $PortableDir | Out-Null
Copy-Item (Join-Path $PkgDir "*") $PortableDir -Recurse
Copy-Item (Join-Path $RepoRoot "installer\portable\register_driver.ps1") $PortableDir
Copy-Item (Join-Path $RepoRoot "installer\portable\unregister_driver.ps1") $PortableDir
Copy-Item (Join-Path $RepoRoot "scripts\find_vrpathreg.ps1") $PortableDir
$Zip = Join-Path $Dist "RoyFingerSmoother-Portable-v$Version-win-x64.zip"
# Write entries with "/" separators (ZIP spec); Compress-Archive in Windows PowerShell 5.1 uses "\"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$PortableRoot = Split-Path -Parent $PortableDir
$ZipStream = [IO.File]::Open($Zip, [IO.FileMode]::CreateNew)
try {
    $Archive = New-Object IO.Compression.ZipArchive($ZipStream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem $PortableDir -Recurse -File | Sort-Object FullName) {
            $entryName = $file.FullName.Substring($PortableRoot.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $Archive, $file.FullName, $entryName, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally {
        $Archive.Dispose()
    }
} finally {
    $ZipStream.Dispose()
}

# ---------------------------------------------------------------- installer
if (-not $SkipInstaller) {
    Write-Host "-- Building installer" -ForegroundColor Cyan
    & $Iscc "/DAppVersion=$Version" "/DStageDir=$PkgDir" "/O$Dist" (Join-Path $RepoRoot "installer\roy_finger_smoother.iss")
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }
}

# ---------------------------------------------------------------- checksums
$Sums = Get-ChildItem $Dist -File | Where-Object { $_.Extension -in ".exe", ".zip" } | Sort-Object Name | ForEach-Object {
    "{0} *{1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
[IO.File]::WriteAllLines((Join-Path $Dist "SHA256SUMS.txt"), [string[]]$Sums)

Write-Host ""
Write-Host "== Done ==" -ForegroundColor Green
Get-ChildItem $Dist -File | ForEach-Object { "  {0,-52} {1,10:N0} bytes" -f $_.Name, $_.Length }
