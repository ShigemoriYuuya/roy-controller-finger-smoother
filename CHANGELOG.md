# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project uses [Semantic Versioning](https://semver.org/).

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

[1.0.0]: https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/releases/tag/v1.0.0
