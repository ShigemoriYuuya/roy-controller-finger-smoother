# Architecture

This document describes how Roy Controller Finger Smoother works internally. It is meant for
people who want to review, build or modify the code. (As stated in the README, the code was
written by AI; this document is a guide to it, not a guarantee.)

## Overview

```mermaid
flowchart LR
    subgraph vrserver["vrserver.exe (SteamVR)"]
        vrlink["Controller driver<br/>(e.g. vrlink for Steam Frame)"]
        hook["roy_finger_smoother<br/>driver_roy_finger_smoother.dll"]
        input["IVRDriverInput<br/>(SteamVR input system)"]
        vrlink -- "UpdateSkeletonComponent<br/>(31 bones)" --> hook
        hook -- "smoothed bones" --> input
    end
    gui["RoyFingerSmoother.exe<br/>(settings app, WPF)"]
    json[("%APPDATA%\\RoyFingerSmoother\\config.json")]
    shm[["Shared memory<br/>Local\\RoyFingerSmootherConfigV1"]]
    gui -- "settings (seqlock)" --> shm
    shm -- "read every RunFrame" --> hook
    hook -- "heartbeat / status" --> shm
    gui <-- "load / save" --> json
    json -. "initial settings when the app is not running" .-> hook
    input --> apps["VR applications<br/>(VRChat, Resonite, ...)"]
```

| Component | Source | Role |
|---|---|---|
| SteamVR driver | `driver/src/driver_finger_smoother.cpp` | Hooks the driver input interface inside `vrserver.exe` and filters the hand skeleton |
| IPC contract | `shared/shared_config.hpp` / `gui/SharedConfig.cs` | Fixed 268-byte shared memory layout |
| Settings app | `gui/` (WPF, .NET 8) | Edits settings, writes them to shared memory and `config.json`, shows the driver status |
| Installer | `installer/roy_finger_smoother.iss` | Per-user install, `vrpathreg adddriver/removedriver` |
| Release build | `scripts/build_release.ps1` | Builds everything, checks binaries for local paths, creates installer/zip/checksums |

## The driver

### Why a hook

The driver does not add any device. It registers as a normal SteamVR driver
(`driver.vrdrivermanifest`, name `roy_finger_smoother`) so that `vrserver.exe` loads it, and in
`IServerTrackedDeviceProvider::Init` it hooks the functions that **other** drivers use to send
finger data to SteamVR. This way the controller driver (for Steam Frame: `vrlink`) does not need
to be changed, and every application sees the smoothed result.

### Which functions are hooked

`Init` asks the driver context for `IVRDriverInput_003`, `IVRDriverInput_004` and
`IVRDriverInput_005` and hooks these vtable entries with [MinHook](https://github.com/TsudaKageyu/minhook):

| vtable index | Function | Purpose |
|---|---|---|
| 2 | `CreateScalarComponent` | Diagnostics only: logs input paths to `vrserver.txt` |
| 5 | `CreateSkeletonComponent` | Remembers each skeleton handle and whether it is the left or right hand |
| 6 | `UpdateSkeletonComponent` | Replaces the 31 bone transforms with filtered ones, then calls the original |

- `005` was added in SteamVR 2.18 and is what the Steam Frame `vrlink` driver uses. Its vtable
  order is the same as `004` (checked against `openvr_driver.h` on OpenVR master).
- Different interface versions may share the same function. Each unique address is hooked once;
  up to 3 slots are prepared with templated detours (`HookedUpdateSkeletonComponent<0..2>`).
- The bit mask of hooked versions is published to the app (`hookedInterfaceMask`, shown as
  `v003+v004+v005` in the status box).
- **Linux** has no MinHook: the vtable slot itself is repointed to the detour (the page is made
  writable with `mprotect` just for that store, then restored). Every object sharing that vtable
  then calls the detour, so on Linux each unique *slot* is hooked once, not each unique function.
  Each store is a compare-and-swap, so a pointer another component put there meanwhile is never
  overwritten. `Cleanup()` puts the original pointers back the same way; a slot that cannot be
  restored keeps our detour, which then only passes calls through.

### Left / right detection

The hand side is taken from the skeleton path (`/skeleton/hand/left|right`) or the component
name, and otherwise from the device's `Prop_ControllerRoleHint_Int32`. If the role hint is not set
yet, it is retried about once a second (up to 30 times). If a skeleton handle was created before
the hooks were installed, the side is guessed and a warning is logged (users can enable
*Link left/right* in that case).

### The filter

Every bone of every skeleton stream (`handle × motion range`) has its own `BoneFilterState`.
Bones are grouped as thumb (2–5), index (6–10), middle (11–15), ring (16–20), pinky (21–25)
and aux (26–30). Root and wrist (0–1) are passed through. The aux bones are fingertip IK helpers,
so they use the parameters of their matching finger; `aux.enabled` only switches them on or off.

For each bone and update:

1. **Input-side backlash deadzone with slow settling.** An *anchor* rotation follows the raw input
   only by the amount that exceeds `deadzoneDeg`, so small oscillations are ignored without a jump
   when the deadzone is left. In addition the anchor is always pulled towards the raw input with a
   low cutoff (`kDeadzoneSettleCutoffHz = 0.4 Hz`), so no steady error of deadzone size remains
   (the finger still reaches fully open / closed).
2. **Speed estimate.** The angular speed is computed from the previous and current *anchor*
   (input side, not the filter output, to avoid feeding the output lag back as speed), capped at
   `kMaxPhysicalFingerSpeed = 14 rad/s` (about 800°/s) so a sensor step does not fully open the
   filter, and low-pass filtered with `dCutoff`.
3. **Adaptive cutoff (1€ filter).** `cutoff = minCutoff + beta × speed`, and the output rotation
   follows the anchor by SLERP with `alpha = r / (r + 1)`, `r = 2π · cutoff · dt`. Positions use the
   same `alpha` linearly.

Details:

- Angles between quaternions use `4·atan2(|a−b|, |a+b|)` instead of `acos(dot)`, which is
  inaccurate for tiny angles.
- If the update gap is longer than `kMaxFilterDt = 0.1 s` (event-driven drivers, pauses), `dt` is
  treated as one nominal frame (1/90 s) instead of warping to the raw value.
- `enabled = 0` passes the bone through and resets its state.

Numerical check of the filter (extracted unchanged into a test harness, 90 Hz, parameters
`minCutoff 2.2 / beta 1.2 / dCutoff 1.0 / deadzone 0.8°`):

| Case | Result |
|---|---|
| Step 0° → 25° (capacitive boundary jump) | after 1 / 5 / 15 / 30 frames: 4.5° / 15.3° / 22.9° / 24.5°, after 3 s: 24.999° |
| Release 40° → 0° and hold | 0.080° after 1 s, 0.001° after 3 s (no steady error) |
| ±0.4° jitter around 10° | output range 0.0048°, mean 10.000° |
| 0.5 s gap, then a step to 25° | first output 4.53° (no warp) |
| Fast real flex 0° → 60° in 80 ms | 43.1° at the end, 58.8° 100 ms later |

### Settings in the driver

- `RunFrame` (called by SteamVR every frame) increments a heartbeat and reads new settings from
  shared memory with a **seqlock**: the revision is read, the payload copied, the revision read
  again; the copy is used only if both revisions are equal and even (odd = the app is writing).
  The hook itself only copies the active settings under a mutex and never blocks on the app.
- At `Init` the driver loads `%APPDATA%\RoyFingerSmoother\config.json` itself (only
  `masterEnabled`, `linkLeftRight`, `left`, `right` are read) and keeps those values in its own
  memory, so they apply when SteamVR starts before the app. It never writes the settings part of
  the shared memory: the app is its only writer, and the driver switches to the app's values as
  soon as a stable revision is there. Values read from shared memory are clamped to the same
  ranges as the JSON values (a non-finite number falls back to the default). Without a config
  file, or if it can't be read, the built-in defaults equal the *Strong* preset.
- On Linux there is no settings app and no shared memory. `RunFrame` checks
  `$XDG_CONFIG_HOME/RoyFingerSmoother/config.json` (default `~/.config/...`) about once a second
  and reloads it when its modification time or size changed. Missing keys use the built-in
  defaults, a file that can't be read or parsed keeps the current settings and is tried again a
  second later. If the file doesn't exist at `Init`, the driver writes the built-in defaults there
  (both hands) so there is something to edit. It writes a new temporary file (`O_EXCL`) and
  hard-links it into place, so a file that appeared in the meantime is never replaced.

### Safe shutdown

`MH_DisableHook` does not wait for threads that are already inside a detour. Every detour
therefore increments an in-flight counter (`ScopedHookGuard`). `Cleanup()`:

1. switches new calls to pass-through and disables the hooks,
2. always waits a short grace period (threads may be preempted between the detour entry and the
   counter increment),
3. waits up to 500 ms for the counter to reach 0,
4. only then unmaps the shared memory and clears the driver context.

A thread can also be stopped after reading the original function pointer but before it increments
the counter; no counter can see it. Such a thread only calls the original function, so the
trampolines (MinHook) and the original pointers are **never released**: once the hooks were
enabled, MinHook is not uninitialized, and a second `Init()` in the same process is refused. If
threads are still in flight after the timeout, the shared memory and the driver context are kept
too (the OS reclaims them at exit). A failed `Init()` that had already enabled some hooks goes
through the same steps. The DLL pins itself (`GET_MODULE_HANDLE_EX_FLAG_PIN`) **before** any hook
is enabled, and the hooks are not installed if pinning fails, so the detours' code is never
unmapped while a thread may run it.
On Linux the `.so` is linked with `-z nodelete`, which keeps it mapped after `dlclose` for the
same reason. It also links libstdc++ statically and exports only `HmdDriverFactory`, because
vrserver runs inside the Steam Linux Runtime, whose C++ runtime can be older than the build host's.

## Shared memory (IPC contract)

Name `Local\RoyFingerSmootherConfigV1`, 268 bytes, `#pragma pack(4)`, defined in
`shared/shared_config.hpp` and mirrored in `gui/SharedConfig.cs`:

| Offset | Size | Field | Direction |
|---|---|---|---|
| 0 | 4 | `magic` = `0x46534D31` ("FSM1") | app → driver |
| 4 | 4 | `masterEnabled` | app → driver |
| 8 | 4 | `linkLeftRight` | app → driver |
| 12 | 4 | `configRevision` (seqlock: even = stable, odd = writing) | app → driver |
| 16 | 120 | `left`: 6 × `FingerParamBlock` | app → driver |
| 136 | 120 | `right`: 6 × `FingerParamBlock` | app → driver |
| 256 | 4 | `driverHeartbeat` (incremented every `RunFrame`) | driver → app |
| 260 | 4 | `skeletonHookHits` (filtered 31-bone updates) | driver → app |
| 264 | 4 | `hookedInterfaceMask` (bit0 = 003, bit1 = 004, bit2 = 005) | driver → app |

`FingerParamBlock` (20 bytes): `enabled` (u32), `minCutoff`, `beta`, `dCutoff`, `deadzoneDeg`
(float). Finger order: thumb, index, middle, ring, pinky, aux.

The app writes `odd revision → payload → next even revision`. Changing the layout requires changing
both sides and the memory name.

## The settings app

- WPF on .NET 8, `PresentationFramework.Classic` theme with Windows 95 system colors.
- Status: polls the heartbeat; *Active* when the heartbeat moves and skeleton hits increase,
  *Waiting* when only the heartbeat moves, *Not connected* otherwise.
- `config.json` (schema version 2) keeps the current values, `activePresetId`
  (`builtin:strong`, `builtin:weak` or `user:<name>`), up to 32 user presets and `language`
  (`auto` / `en` / `ja`). Version 1 files are migrated without loss; unreadable files are kept as
  `config.corrupt_*.json`.
- Localization: `gui/Resources/Strings.en.xaml` / `Strings.ja.xaml` (same keys), swapped at runtime
  through `MergedDictionaries`; XAML uses `DynamicResource`, code uses `Loc.Get` / `Loc.Format`.
- Auto start with SteamVR uses the official `IVRApplications` API through SteamVR's own
  `openvr_api.dll` (loaded at runtime, not redistributed) and a `.vrmanifest` in the settings folder.
- Command line switches for the installer: `--minimized`, `--quit` (asks a running instance to exit
  and waits until it is gone) and `--unregister-startup` (removes this copy's SteamVR auto start entry, an orphaned one, and the
  Windows auto start entry of an older version).
