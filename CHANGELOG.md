# Changelog

All notable changes to FastSnip (Classic) are documented in this file.

## [1.1.1] - 2026-12-31

### Changed
- Default `ScreenshotsDir` left blank in public release so captures automatically go to `%USERPROFILE%\Pictures\Screenshots`.
- Portable `build.ps1` with optional `-Start` and `-SkipDpiCheck` flags (works on any Windows 10/11 machine without pre-configured scheduled tasks).

### Highlights from Classic `v1.1.1`
- Single-click capture on empty desktop (`LeftClickEmptyAction=FullScreen` / `AllScreens` / `Cancel`).
- Raw Input 3-finger touchpad tap watcher (`TouchpadTapWatcher`) that bypasses UIPI on elevated windows.
- Asynchronous modifier release on `Win+Shift+S` / `Win+Shift+E` to prevent stuck Shift/Win keys.
- Auto-recovery when Windows silently drops `WH_MOUSE_LL`.
- Universal scrolling screenshot with `unsafe` `LockBits` 64-bit row-hash stitching and fast end-of-page detection.
- Built-in annotation editor with DirectManipulation pan/zoom, pin-to-screen, draft tagging (`nhap`), and SHA-256 duplicate detection.

## [1.1.0]
- Added Raw Input 3-finger touchpad tap watcher to work over Run as Administrator windows.

## [1.0.1]
- Fixed stuck `Shift` / `Win` modifiers when triggering `Win+Shift+S` / `Win+Shift+E`.
