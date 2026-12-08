# Locate SteamVR's vrpathreg.exe (also works when SteamVR is installed in a
# SteamLibrary on a drive other than C:).
# NOTE: Keep this file ASCII-only. Windows PowerShell 5.1 reads BOM-less files
# using the system ANSI code page (CP932 on Japanese Windows), which breaks
# parsing when non-ASCII characters are present.
function Find-VrPathReg {
    $candidates = @()

    # 1. Runtime location recorded by OpenVR (highest priority)
    $vrPathJson = Join-Path $env:LOCALAPPDATA "openvr\openvrpaths.vrpath"
    if (Test-Path $vrPathJson) {
        try {
            $runtimes = (Get-Content $vrPathJson -Raw -Encoding UTF8 | ConvertFrom-Json).runtime
            foreach ($rt in @($runtimes)) {
                if ($rt) { $candidates += (Join-Path $rt "bin\win64\vrpathreg.exe") }
            }
        } catch {
            Write-Warning "Failed to parse ${vrPathJson}: $_"
        }
    }

    # 2. Steam install directory from the registry
    try {
        $steamPath = (Get-ItemProperty -Path "HKCU:\Software\Valve\Steam" -Name SteamPath -ErrorAction Stop).SteamPath
        if ($steamPath) {
            $candidates += (Join-Path $steamPath "steamapps\common\SteamVR\bin\win64\vrpathreg.exe")
        }
    } catch {
        # Steam registry key not found; fall through to the default path
    }

    # 3. Default install location
    $candidates += "C:\Program Files (x86)\Steam\steamapps\common\SteamVR\bin\win64\vrpathreg.exe"

    foreach ($c in $candidates) {
        if (Test-Path $c) { return $c }
    }
    throw "vrpathreg.exe not found. Checked:`n  $($candidates -join "`n  ")"
}
