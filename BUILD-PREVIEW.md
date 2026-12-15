# Build and verify the Windows preview

Use this branch and Build-Preview.ps1. The normal installer and stable release automation do not install this preview. Internal identifiers retain Owner3 and 1.0.3-owner.3 to preserve compatibility with the hardware-tested build.

## Build

Windows x64, PowerShell 7, VS 2022 C++ Build Tools with Windows SDK, CMake, .NET SDK 10.0.405. Supply local inputs. The build checks SHA-256 for the archive and both headers before compiling. No installed SteamVR driver is needed to compile.

- MinHook 1.3.4 source ZIP from [MinHook](https://github.com/TsudaKageyu/minhook/archive/refs/tags/v1.3.4.zip).
- Place [openvr_driver.h](https://raw.githubusercontent.com/ValveSoftware/openvr/v2.12.14/headers/openvr_driver.h) and [nlohmann/json.hpp](https://github.com/nlohmann/json/releases/download/v3.11.3/json.hpp) under the headers directory, preserving the nlohmann subdirectory.
- Provide a local NuGet feed with Microsoft.NETCore.App.Runtime.win-x64, Microsoft.WindowsDesktop.App.Runtime.win-x64 and Microsoft.AspNetCore.App.Runtime.win-x64 10.0.16. The SDK folder must include LICENSE.txt and ThirdPartyNotices.txt.

~~~powershell
.\Build-Preview.ps1 -Dotnet (Get-Command dotnet).Source -CMake (Get-Command cmake).Source -PackageSource C:\deps\feed -MinHookArchive C:\deps\minhook.zip -PinnedHeaderRoot C:\deps\headers
~~~

Use the generated out/owner-*/owner-delivery.json locally to locate your ZIP and hash. Do not upload that file or the other build directories. The published ZIP retains the tested program binaries with updated packaging and documentation. Local rebuilds can have different binary and archive hashes.

## Isolated checks

Use only a trusted, inspected build. Python 3.12 x64, interactive Windows desktop, no VR session required. Use absolute paths. The test runner extracts the archive and executes its code. The native fixture uses synthetic poses and a unique test channel. The UI tests open windows for the fixture process. Use a fresh directory for each test run.

~~~powershell
$proof = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
python -B owner-qa/verify_owner3_off.py --zip $zip --sha256 $sha --out $proof
python -B owner-qa/verify_boost.py "$proof\extracted"
python -B owner-qa/verify_owner3_on.py $proof $sha
python -B owner-qa/verify_owner3_faults.py $proof $sha
dotnet run --project migration-qa "-p:AppDir=$proof\extracted\app"
~~~

The isolated fixture checks command delivery, angle bounds, release, and recording interference. It cannot establish effectiveness for a specific hand or SteamVR version. For hardware setup and recovery see [START.md](release/START.md).
