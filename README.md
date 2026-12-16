# Roy Controller Finger Smoother

## Roy Assist development has ended

December 16, 2026

[Valve’s SteamOS 0.5.12 Beta for Steam Frame notes](https://store.steampowered.com/news/app/4165890/view/687524885344290655) describe a controller firmware update to the adaptive filter for capacitive finger tracking. It makes better use of the available motion range and addresses some cases where a finger would stop just short of opening or closing fully.

Stock tracking already worked well for me. After this update, I was struck by how closely the virtual fingers followed my movements. Results may vary with hand size and grip. In my own setup, I no longer see a need for extra little-finger correction, so I’m ending Roy Assist development and testing.

**I’ll focus on [Roy Controller Finger Smoother](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother) and continue improving jitter reduction and usability.** [v1.0.3](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/releases/tag/v1.0.3) remains the current stable release.

Thank you to everyone who took an interest. The code and research notes will remain available for reference.

### Returning to stable

This preview is archived. Please avoid new installations. Disable preview auto-start and quit Roy Assist, VRChat and SteamVR. Follow the [rollback guide](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/blob/preview-1.1.0-1/release/START.md#english) and run .\Switch.ps1 Restore in the original extracted folder **before deleting it**. Restore the previous stable auto-start preference after verification. The local-recovery folder is specific to your installation. Downloading the ZIP again cannot recreate it.

---

## The instructions below cover stable 1.0.3 only. Use the preview guide above for this branch.

[日本語版 README はこちら](README.ja.md)

> [!WARNING]
> **Please read this first.**
>
> - Everything in this project was created by AI. I (the author) have not read any of the source code myself.
> - All of the source code is published here.
> - I cannot take any responsibility. Install and use it entirely at your own risk.
> - The installer is only an extra. Because its risks are unknown, I recommend reading the source code and
>   [building it yourself](#building-from-source).
> - I do not plan regular updates, but I use this tool every day myself, so I will update it when needed.

## Overview

An unofficial community tool for **Steam Frame controllers** (codenamed "Roy") on SteamVR, made to fix choppy index- and middle-finger tracking.

It filters the controller's finger tracking (skeletal input) so that fingers no longer jump, jitter or snap at the capacitive sensor boundaries (for example between the trigger and the bumper), while still following fast, deliberate movements.

> **What this tool does — and what it cannot do**
> - **It does not add new tracking range.** Instead, it smoothly interpolates across the sudden jumps at sensor boundaries so finger movement looks natural.
> - **It cannot recover fine finger positions on the trigger or grip.** Due to how SteamVR currently computes hand poses, fine intermediate inputs on the trigger and grip are not reflected in the finger skeleton and switch in coarse steps—almost like 0 or 100. This tool can soften those transitions, but recovering the skipped positions would require patching SteamVR's internal binaries, which this project will not do (see [issue #3](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/issues/3) for details).

### Comparison videos
- **Video 1 (smoothing off / on comparison):** [watch on X](https://x.com/Shigeta_morio/status/2130337025861767654)
- **Video 2 (actual usage in VRChat):** [watch on X](https://x.com/Shigeta_morio/status/2131395486850629687)

It consists of two parts:

- **SteamVR driver** (`driver_roy_finger_smoother.dll`): filters the 31 hand bones inside SteamVR,
  so every application (VRChat, Resonite, ...) receives the smoothed fingers. Nothing is injected
  into games.
- **Settings app** (`RoyFingerSmoother.exe`): a small Windows app in a retro style to tune the
  smoothing per finger, switch presets and start automatically with SteamVR. Changes apply
  instantly.

> [!IMPORTANT]
> This project is **not affiliated with, endorsed by, or supported by Valve Corporation**.
> "Steam", "SteamVR", "Steam Frame" and "Valve" are trademarks of Valve Corporation.
> Use it at your own risk. A SteamVR update can change the internal interfaces this driver relies
> on; if that happens, the driver simply stops smoothing (or SteamVR disables it) until it is updated.

## Features

- Adaptive 1€ (One Euro) filter on bone rotations: strong smoothing when fingers are still,
  low latency when they move fast.
- Input-side backlash deadzone with slow settling: removes boundary jitter without leaving the
  finger stuck a few degrees short of fully open or closed.
- Separate settings for thumb, index, middle, ring and pinky (plus the fingertip IK "aux" bones),
  for each hand or linked.
- Built-in presets **Strong** and **Weak**, plus up to 32 of your own presets. Switch them from the
  app or the tray icon.
- English and Japanese user interface (switchable without restart).
- Optional auto start with SteamVR.

## Requirements

- Windows 10 / 11 (64-bit), or Linux for the driver only (see [Linux](#linux-driver-only))
- SteamVR with Steam Frame support (the driver hooks `IVRDriverInput_003` / `_004` / `_005`)
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) for the settings
  app. The installer tells you if it is missing.

## Installation

### Installer (an extra; building from source is recommended)

1. Download `RoyFingerSmoother-Setup-vX.Y.Z-win-x64.exe` from the
   [Releases](../../releases) page.
2. **Close SteamVR completely.**
3. Run the installer. No administrator rights are needed; it installs to
   `%LOCALAPPDATA%\Programs\RoyFingerSmoother` and registers the driver with SteamVR.
4. Start SteamVR, then open **Roy Controller Finger Smoother** from the Start menu.

The executables are not code-signed, so Windows SmartScreen may show "Windows protected your PC".
Click **More info** → **Run anyway**. You can check that the file is the one published here by
comparing its hash with `SHA256SUMS.txt` from the same release:

```powershell
Get-FileHash .\RoyFingerSmoother-Setup-v1.0.3-win-x64.exe -Algorithm SHA256
```

Updating: just run a newer installer (close SteamVR first). Your settings and presets are kept.

### Portable zip

1. Download and extract `RoyFingerSmoother-Portable-vX.Y.Z-win-x64.zip` to a permanent folder.
2. Close SteamVR and run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\register_driver.ps1
   ```
3. Start SteamVR and run `gui\RoyFingerSmoother.exe`.

To remove it, close SteamVR, run `unregister_driver.ps1` and delete the folder.

## Usage

When SteamVR is running and the controllers are on, the status box at the top turns green:
**"SteamVR connected - smoothing active"**.

- **Smoothing enabled**: master switch.
- **Link left/right**: use the same settings for both hands (otherwise pick the hand to edit).
- **Preset**: switch between **[Built-in] Strong**, **[Built-in] Weak** and your own presets.
  When you change a value, the preset shows as *Custom*; use **Overwrite** or **Save as new...**
  to keep it. Manage your presets on the **Settings** tab.
- Each finger card has quick **Weak / Mid / Strong** buttons and sliders:

| Parameter | Meaning | Tip |
|---|---|---|
| `minCutoff` (Smoothness) | Filter cutoff at rest [Hz] | Lower = smoother but more lag |
| `beta` (Fast-motion tracking) | How much the cutoff rises with speed | Higher = less lag on fast moves |
| `deadzoneDeg` (Boundary jitter) | Input deadzone [deg] | Raise if fingers still twitch at rest |
| `dCutoff` (Speed filter) | Cutoff of the speed estimate [Hz] | Usually leave at about 1.0 |

- Closing the window with **[X]** keeps it running in the notification area (tray). Right-click
  the tray icon to switch presets or exit. The driver keeps smoothing with the last settings even
  when the app is closed.
- **Settings** tab: language, user presets, auto start with SteamVR, open settings folder,
  reset to defaults.

Settings are stored in `%APPDATA%\RoyFingerSmoother\config.json`. Before the first save of each run,
the previous file is kept as `config.bak.json` in the same folder.

## Checking that the driver is loaded

Open `Steam\logs\vrserver.txt` (for example `C:\Program Files (x86)\Steam\logs\vrserver.txt`)
and look for lines like:

```
roy_finger_smoother: [RoyFingerSmoother] Hooks installed (mask=0x7, updateSlots=...)
roy_finger_smoother: [RoyFingerSmoother] CreateSkeletonComponent: ... side=Left ...
```

## Troubleshooting

| Symptom | What to do |
|---|---|
| Status stays "SteamVR not connected" | Make sure SteamVR is running. Check `vrserver.txt` (above). In SteamVR, open **Settings → Startup / Shutdown → Manage Add-ons** and make sure `roy_finger_smoother` is enabled (SteamVR disables add-ons after a crash). |
| "Waiting for finger input" | The driver is loaded but no hand skeleton was seen yet. Turn the controllers on and move your fingers. |
| Left and right are swapped | Rare (happens if another driver created the skeleton before this one loaded). Enable **Link left/right**, or restart SteamVR. |
| The settings app does not start | Install the .NET 8 Desktop Runtime (x64). |
| "Could not access the shared memory" | Run SteamVR and the app with the same privileges (both normal, or both as administrator). |
| Fingers feel delayed | Use **[Built-in] Weak**, or raise `minCutoff` / `beta` for that finger. |
| Fingers still twitch at rest | Use **[Built-in] Strong**, or raise `deadzoneDeg`. |
| A yellow bar says the settings file cannot be read (protected mode) | Another program (for example antivirus software) is holding `config.json`. The app does not save anything, so your presets are safe. Press **Reload settings file**, or just wait: when started minimized, it recovers on its own. Details are in `gui.log` in the settings folder. |

**Known limitation (index finger jumps at the trigger):** the index finger still jumps at two moments,
when it touches the trigger and when the trigger is pulled past about 25%. These jumps come from
SteamVR's own hand-pose logic (`driver_vrlink`), not from sensor noise, so they reach this driver as
fast, deliberate movement. Stronger smoothing for the index finger (lower `minCutoff` / `beta`, for
example [examples/ultra_smooth_preset.json](examples/ultra_smooth_preset.json)) turns them into a
smoother glide, but cannot recover the finger positions SteamVR skips. A real fix has to come from
SteamVR. See [issue #3](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/issues/3)
for the analysis.

**Anti-cheat:** the driver runs inside SteamVR's own driver host (`vrserver.exe`), not inside any
game, and only changes the finger data SteamVR passes on. Still, if a game's rules forbid input
modifications, follow those rules.

## Uninstall

- Installer version: **Windows Settings → Apps → Installed apps → Roy Controller Finger Smoother →
  Uninstall** (close SteamVR first). The uninstaller removes the driver registration and the auto
  start entries, and asks whether to delete your settings and presets (default: keep).
- Portable version: see [Portable zip](#portable-zip).

## Building from source

Requirements: Visual Studio 2022 (Desktop development with C++, includes CMake), .NET 8 SDK,
and [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer. The OpenVR header,
nlohmann/json and MinHook are downloaded by CMake at configure time.

```powershell
# Full release build: driver + app + portable zip + installer + SHA256SUMS (output: dist\)
powershell -ExecutionPolicy Bypass -File .\scripts\build_release.ps1

# Developer workflow: build the driver and register driver\build\roy_finger_smoother with SteamVR
cmake -S driver -B driver/build -A x64
cmake --build driver/build --config Release
powershell -ExecutionPolicy Bypass -File .\scripts\register_driver.ps1   # unregister_driver.ps1 to undo
dotnet run --project gui -c Release
```

### Linux (driver only)

> **Experimental.** The Linux build is checked in CI, and its contributor reported it working. The
> project author has not tested it on a Linux PC. It does not use the Windows settings app or shared
> memory. A `bin/linuxarm64/` build is possible, but has not been tried on ARM64 hardware.

The driver also builds as a native Linux SteamVR driver (`bin/linux64/driver_roy_finger_smoother.so`,
or `bin/linuxarm64/` when built on 64-bit ARM). There is no settings app on Linux: the driver reads
`config.json` directly. Requirements: CMake 3.20 and a C++17 compiler (GCC or Clang).

```sh
cmake -S driver -B driver/build -DCMAKE_BUILD_TYPE=Release
cmake --build driver/build
~/.local/share/Steam/steamapps/common/SteamVR/bin/vrpathreg.sh adddriver "$PWD/driver/build/roy_finger_smoother"
# undo: vrpathreg.sh removedriver "$PWD/driver/build/roy_finger_smoother"
```

Restart SteamVR after registering. Settings are read from
`$XDG_CONFIG_HOME/RoyFingerSmoother/config.json` (by default `~/.config/RoyFingerSmoother/config.json`),
in the same format as the Windows file. If it doesn't exist when SteamVR starts, the driver writes the
built-in defaults there (the values of **[Built-in] Strong**, for both hands), so there is a file to
edit. It never replaces an existing file. The parameters are described under [Usage](#usage).

The driver checks the file about once a second while SteamVR runs and applies changes right away.
Keys that are missing use the built-in defaults, and if the file can't be parsed the current
settings are kept. The log is `~/.local/share/Steam/logs/vrserver.txt`.

How the driver and the app work internally is described in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## License

[MIT](LICENSE). Third-party components (OpenVR SDK, JSON for Modern C++, MinHook) are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
