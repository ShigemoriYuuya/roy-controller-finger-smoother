# Windows x64 offline native checks / ネイティブ隔離試験

**Do not register or load the DLL. 登録・実機接続は行いません。** The CTest
program compiles the handler into a standalone executable. It replaces only
clock reads, uses local memory for settings/commands, supplies synthetic
identity data, and replaces the downstream call with a local capture.
It does not initialize hooks, an OpenVR context, a real settings file or a
named production channel. It tests logic, not the hardware or actual VR timing.

Run these from the repository root with Visual Studio 2022 x64 C++ tools and
CMake 3.20+. Use a **new** build directory, never a registered driver's path.

```powershell
$b = "driver/build/test-preview"
cmake -S driver -B $b -G "Visual Studio 17 2022" -A x64 -DROY_SMOOTHER_PREVIEW=ON -DROY_SMOOTHER_TESTS=ON
cmake --build $b --config Release
ctest --test-dir $b -C Release --output-on-failure -V
```

The regular build fetches pinned dependencies if unavailable. For a fully
offline build, prepare the matching `openvr_driver.h` and `nlohmann/json.hpp`
under `$b/third_party/include` first and add
`-DFETCHCONTENT_FULLY_DISCONNECTED=ON -DFETCHCONTENT_SOURCE_DIR_MINHOOK=<local-verified-source>`
to the configure command. Verify the two hashes and the MinHook commit against
[the pinned values](../CMakeLists.txt). Avoid sharing a build directory with
a regular build. The preview and test switches default to OFF.

The self-contained replay test loads the published B2 synthetic cases and the
same standard constants as the GUI. With an **independent extracted** source
tree at `6a57896` (containing `driver/` and `shared/`), also pass
`-DROY_SMOOTHER_TEST_BASELINE=<path-to-extracted-root>` at configure time.
This adds a baseline executable and a byte comparison. No baseline source
is changed. Output files in `$b/tests`:

- `bend.csv`: 136 synthetic vectors, absolute tolerance 1e-12.
- `replay.csv`: mode 0=Assist OFF, 1=standard, 2=synthetic personal;
  extra_reader 0/1 means no extra copy or an extra non-consuming snapshot.
  This does **not** simulate the WPF recording workload. Hand 0/1 is left/right;
  range 0/1 is with/without controller. The changed mask uses bit n for bone n.
- `preview_off.bin` and optional `baseline.bin`: 180 ticks × two hands × two
  ranges × 31 output bones × 32 bytes, in tick/hand/range order.

### Optional C++ ↔ .NET 10 test

After building as above, run the following with the .NET 10 SDK on Windows x64.
It writes test settings to a new GUID-named subdirectory in the test output.
Only pass the **locally built** peer executable. It creates one disposable
GUID map, never the stable or preview channel. The test first receives both
hands through the managed observation callback with no selected fingers. It
then checks a 1,104-byte command, both replies, expiration and shutdown OFF.

```powershell
dotnet build driver/tests/interop/RoyAssist.Ipc.Tests.csproj -c Release --artifacts-path "$b/art" -p:NuGetAudit=false
dotnet "$b/art/bin/RoyAssist.Ipc.Tests/release/RoyAssist.Ipc.Tests.dll" --native (Resolve-Path "$b/tests/Release/preview_peer.exe").Path
```

### Scope

With smoothing enabled, Assist OFF and no selected fingers still allow R1
observations. Disabling the smoother master is different: it passes through
unfiltered, does not emit Assist frames and invalidates prior streams before
smoothing resumes. R0, Aux and all non-selected bones never receive B2.
Ambiguous or unverified identity disables Assist. The shared-memory contract
is versioned separately from the stable driver. A map conflict is not a
reason to try another map or deploy a second driver.

The synthetic [bend vectors](bend_v1.json) are from
[Roy Finger Tracking Research](https://github.com/ShigemoriYuuya/roy-finger-tracking-research)
under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/).
The adapted Alpha and IPC code, and the standard constants, use the
[MIT license](../../LICENSE). No session traces are included.
