# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project uses [Semantic Versioning](https://semver.org/).

## [1.0.3] - 2026-12-13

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
- Driver shutdown: the hooks' trampolines are no longer released when SteamVR shuts the driver down.
  A thread that had just read one, but had not yet been counted as running a hook, could jump into
  freed memory. A second `Init()` in the same `vrserver.exe` is now refused instead.
- Driver start: if enabling the hooks failed half way, the hooks already enabled stayed active
  while the settings were released. A failed start now undoes them the same way as a shutdown, and
  the DLL is pinned before any hook is enabled (the hooks are not installed if that fails).
- Linux: restoring a vtable slot no longer overwrites a pointer another component stored there,
  and slots that could not be restored are remembered instead of forgotten.
- Windows: the driver no longer writes its `config.json` values into the shared memory at startup.
  With two writers, settings the app sent at the same moment could be lost. The app is now the only
  writer; values read from shared memory are clamped like those from `config.json`.
- Reading `config.json` can no longer throw out of the driver (for example on an access error), a
  file that isn't a JSON object is rejected, and on Linux a file that couldn't be read is retried
  instead of being treated as missing.
- A rotation whose components are so large that they overflowed when squared became a zero
  quaternion. Normalization is now done in double, and a rotation with no usable direction is passed
  through like a non-finite one.
- Turning the master switch off and on again resumed every finger from the pose it had when it was
  turned off. Each finger now starts from its current pose.
- Uninstall, "also delete settings": deleted the whole settings folder, including the SteamVR
  auto start file of another copy (for example a portable copy). Only the settings app's own files
  (settings, backups, logs) are deleted now, and the folder only if it is then empty.
- Removing the SteamVR auto start (uninstall, or an orphaned entry at start) treated a registration
  it could not read, or an exe it could not check, as its own. Such registrations are now left
  alone. When SteamVR cannot be reached in time, the registration file is kept instead of deleted.
- Turning the SteamVR auto start on replaced the registration file before SteamVR was asked; if a
  later step failed, the previous file is now put back.
- Settings app: typing `NaN` or `Infinity` into a number box is rejected, and a value from
  `config.json` outside a slider's range is no longer changed when another setting of the same
  finger is edited, or when its number box is only clicked. A number box shows such a value exactly
  (for example `0.15`, not `0.2`).
- Build: a downloaded header that does not match its pinned SHA-256 always stops the build, even if
  the bad file cannot be deleted.

### Changed
- A non-finite input frame is also caught before the filter runs, so the filter is never initialized
  from a NaN and smoothing resumes from the first finite frame.
- README: a "Known limitation" note on the index-finger jumps at trigger touch and at 25% pull,
  which come from SteamVR's hand-pose logic (see issue #3).
- README: a new "Overview" section on what the tool can and cannot do, and a second comparison
  video (use in VRChat).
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

[1.0.3]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/releases/tag/v1.0.0
