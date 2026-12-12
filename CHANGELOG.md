# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- Linux support for the driver (`driver_roy_finger_smoother.so` in `bin/linux64/`, or
  `bin/linuxarm64/` on 64-bit ARM). It hooks the same `IVRDriverInput` functions by repointing their
  vtable slots instead of using MinHook, and reads `~/.config/RoyFingerSmoother/config.json` (or
  `$XDG_CONFIG_HOME/...`) about once a second, since there is no settings app on Linux. If that file
  doesn't exist when SteamVR starts, the driver writes the built-in defaults there. See
  "Linux (driver only)" in the README.

### Fixed
- A single non-finite value (NaN or infinity) in a bone, either from the source driver or from a
  filter result that overflowed, stayed in that bone's filter state, and every later frame of the
  bone came out as NaN until SteamVR was restarted. Such a frame is now passed through unchanged
  and the bone's filter starts over from the next frame.

### Changed
- The build checks the downloaded `openvr_driver.h` and `json.hpp` against pinned SHA-256 hashes
  (instead of looking for a marker string), and fetches MinHook by commit instead of by tag.

## [1.0.2] - 2026-12-12

### Removed
- The "start with Windows" option. Use "start with SteamVR" instead; the driver smooths the fingers
  even when the settings app is not running. A Windows auto start entry left by an older version is
  removed when the app starts (only when it points to this copy of the app or to a file that no
  longer exists).

### Changed
- Turning on "start with SteamVR" now shows a clear message when the app was started inside another
  app's sandbox (an MSIX package, for example the terminal of a Microsoft Store app). Windows then
  redirects the settings folder, so SteamVR could never see the registration (error 107).
- When SteamVR cannot read the registration file (error 107) for another reason, the message now
  suggests checking security software and that SteamVR and the app run as the same user.
- Registering with SteamVR retries at most three times and no longer freezes the check box for
  several seconds. The registration file is only rewritten when its content changes.
- Uninstalling (or `--unregister-startup`) only removes auto start registrations that belong to this
  copy of the app, so a second copy (for example a developer build) keeps its own.

## [1.0.1] - 2026-12-10

### Fixed
- The settings app could start with the default values when `config.json` was briefly locked by
  another program (for example antivirus software). A later change, or simply quitting the app,
  then overwrote the file and lost the saved user presets. Now:
  - `config.json` is opened so that it can still be read while another program holds it, and
    reading is retried for about one second.
  - If it still cannot be read, the app enters a *protected mode*: it shows a warning
    (Retry / Continue without saving / Exit), never writes `config.json`, and does not send the
    default values to the driver (the driver keeps the values it read from the file). When
    started minimized, no dialog is shown; the app re-checks the file in the background and
    recovers on its own.
  - If the file is broken, it is copied to `config.corrupt_<time>.json` and the user is told;
    if the copy fails, the app stays in protected mode instead of overwriting the file.
- Quitting the app no longer rewrites `config.json` when nothing was changed.

### Added
- Before the first save of each run, the previous `config.json` is kept as `config.bak.json`.
- Problems with reading or saving the settings are written to `gui.log` in the settings folder
  (user folders in paths are masked).

## [1.0.0] - 2026-12-09

First public release.

### Added
- SteamVR driver `roy_finger_smoother` that smooths the 31-bone hand skeleton of Steam Frame
  controllers by hooking `IVRDriverInput_003` / `_004` / `_005` (`CreateSkeletonComponent` /
  `UpdateSkeletonComponent`).
- Adaptive 1€ filter on bone rotations with an input-side backlash deadzone that settles slowly,
  a physiological speed cap and protection against long update gaps.
- Settings app (WPF, .NET 8) with a retro Windows 95 style user interface:
  per-finger settings, left/right link, live status of the driver, tray icon.
- Built-in presets *Strong* and *Weak*, up to 32 user presets (save, overwrite, rename,
  duplicate, reorder, delete), preset switching from the tray menu.
- English and Japanese user interface, switchable at runtime (`auto` follows Windows).
- Optional auto start with Windows and with SteamVR.
- Per-user installer (Inno Setup, no administrator rights) and portable zip.

[1.0.2]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/releases/tag/v1.0.0
