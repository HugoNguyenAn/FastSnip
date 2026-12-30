# FastSnip (Classic)

[![Release](https://img.shields.io/github/v/release/HugoNguyenAn/FastSnip?style=flat-square&color=0078d4)](https://github.com/HugoNguyenAn/FastSnip/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-green?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078d4?style=flat-square)](#requirements)
[![Size](https://img.shields.io/badge/exe%20size-~184%20KB-5c2d91?style=flat-square)](#download--run)
[![Offline](https://img.shields.io/badge/telemetry-none%20%2F%20100%25%20offline-2ea043?style=flat-square)](#privacy)

A lightweight, single-file screenshot, scrolling capture, and annotation utility for Windows 10/11 — compiled directly with the built-in .NET Framework 4.x compiler (`csc.exe`) into a **~184 KB** native executable with zero external dependencies.

Free forever. Open source under the MIT License. 100% offline with no telemetry, accounts, or background network calls.

---

## Features

- **Ultra-light portable executable (~184 KB)** — No installer, no .NET SDK download, no Electron or WebView2 runtime. Runs straight from any folder.
- **Fast capture triggers**
  - **Mouse chord**: `Left-Click + Right-Click` anywhere on screen.
  - **Keyboard**: `Win + Shift + S` (region/window), `Win + Shift + E` (open clipboard in editor), `Win + Shift + R` / `Win + Shift + T` (forward to Windows Snipping Tool record / OCR).
  - **3-finger touchpad tap**: Raw Input listener (works even over elevated *Run as Administrator* windows, bypassing UIPI).
  - **Desktop quick capture**: Single left-click on an empty desktop area captures the full screen (configurable via `LeftClickEmptyAction`).
- **Universal scrolling screenshot**
  - Hold `Ctrl` / `Shift` or press `S` while selecting a region to enter Scroll Mode.
  - Non-activating floating HUD (`WS_EX_NOACTIVATE`) + `SendInput` mouse-wheel scrolling works across browsers, Electron apps, nested panes, and menus.
  - `unsafe` `LockBits` 64-bit row-hash overlap detector (ignores right scrollbar margin) with automatic end-of-page stop.
- **Built-in annotation editor**
  - Tools: **Pen**, **Highlighter**, **Arrow**, **Shapes** (Rectangle, Circle, Rounded Rect, Triangle, Line, Star, Brace), **Blur**, **Eraser**, **Text**, **Step counter**, **Crop**, **Ruler**.
  - Smooth pan & zoom via Windows **DirectManipulation COM**.
  - **Pin to screen** (`P`), **Grid toggle** (`G`), **Draft folder tagging** (`D`), **Open folder** (`F`), **Quick Google Drive search** (`G`), **Undo/Redo** (`Ctrl+Z` / right-click shortcuts), and smart auto-categorization (`Code`, `Browsers`, `Chat`, `Media`, `Docs`, `Games`, `System`, `Other`).
  - SHA-256 duplicate detection and optional Recycle Bin cleanup.
- **Live post-capture toast & tray preview**
  - Browse recent captures from the toast or tray hover popup with configurable opacity, size, and timeout.
  - Optional dual-editor mode (`DualEditorMode=true`).
- **Plain-text `config.ini` customization**
  - Tune hotkeys, colors, overlay dim alpha, scroll speed, toast geometry, file naming pattern, and save directory without rebuilding.
- **High-DPI ready**
  - `PerMonitorV2` DPI awareness declared in `app.manifest`.

---

## Download & Run

1. Download **`FastSnip-v1.1.1-Portable.zip`** from the [latest release](https://github.com/HugoNguyenAn/FastSnip/releases/latest).
2. Extract `FastSnip.exe` and `config.ini` to any folder (e.g. `C:\Tools\FastSnip\`).
3. Run `FastSnip.exe` — a tray icon appears immediately in the notification area.
4. *(Optional)* Verify integrity using `SHA256SUMS.txt` attached to the release:
   ```powershell
   Get-FileHash .\FastSnip-v1.1.1-Portable.zip -Algorithm SHA256
   ```

Screenshots are saved to `%USERPROFILE%\Pictures\Screenshots` by default (configurable in `config.ini` via `ScreenshotsDir`).

---

## Controls & Shortcuts

### Capture Overlay
| Action | Effect |
| --- | --- |
| `Left-Click + Right-Click` or `Win + Shift + S` | Open capture overlay |
| `3-finger touchpad tap` | Open capture overlay (configurable) |
| `Left-Drag` | Capture selected region |
| `Left-Click` on empty desktop | Capture full screen (`LeftClickEmptyAction=FullScreen`) |
| `S` or hold `Ctrl` / `Shift` while releasing | Start **Scrolling Capture** |
| `Right-Drag Up` / `Right-Drag Down` | Trigger `Win+Shift+R` (Record) / `Win+Shift+T` (OCR) |
| `R` / `T` | Trigger `Win+Shift+R` / `Win+Shift+T` directly |
| `Esc` | Cancel capture |

### Scrolling Capture
| Action | Effect |
| --- | --- |
| `Left-Click` (inside region) | Pause / resume auto-scroll |
| `Right-Click` (inside region) | Stop & save stitched image |
| `Double Right-Click` / `Esc` | Cancel scrolling capture |

### Annotation Editor
| Key | Effect |
| --- | --- |
| `C` | Copy annotated image to clipboard |
| `P` | Pin image on top of screen |
| `D` | Toggle Draft tag / move to `nhap` folder |
| `F` | Open screenshot folder |
| `R` / `M` / `O` / `B` / `H` | Shape / Oval / Blur / Highlighter tools |
| `G` | Toggle grid overlay |
| `PageUp` / `PageDown` | Previous / next recent screenshot |
| `Right-Click` / `Double Right-Click` | Undo / Clear (configurable) |
| `Esc` | Close editor or pinned window |

---

## Configuration (`config.ini`)

Place `config.ini` next to `FastSnip.exe`. Changes take effect the next time you open the editor or show a toast — no rebuild required.

| Key | Default | Description |
| --- | --- | --- |
| `ScreenshotsDir` | *(blank)* | Custom save folder. Blank uses `%USERPROFILE%\Pictures\Screenshots`. |
| `FileNamePattern` | `{date}_{time}_{app}_{title}` | Output filename template. |
| `DefaultTool` | `Pen` | Initial tool when opening the editor. |
| `LeftClickEmptyAction` | `FullScreen` | `FullScreen`, `AllScreens`, or `Cancel`. |
| `ScrollStepDelta` | `240` | Wheel delta per scroll step (`120` = 1 notch). |
| `ScrollDelayMs` | `160` | Delay in ms between scroll steps. |
| `ScrollStallLimit` | `2` | Unchanged frames before auto-stopping at end of page. |
| `Touchpad3FingerTapEnabled` | `1` | Enable (`1`) or disable (`0`) Raw Input 3-finger tap watcher. |
| `ToastDurationMs` | `4500` | Toast popup visibility duration in ms. |
| `DualEditorMode` | `true` | Allow opening captures cleanly alongside recent shots. |

---

## Build From Source

No Visual Studio or .NET SDK install is required — `build.ps1` uses the Windows built-in .NET Framework 4.x compiler (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`).

```powershell
git clone https://github.com/HugoNguyenAn/FastSnip.git
cd FastSnip
.\build.ps1
```

Optional flags:
- `.\build.ps1 -Start` — launch `FastSnip.exe` after compiling.
- `.\build.ps1 -SkipDpiCheck` — skip the DPI static/runtime scripts.

---

## Requirements

- Windows 10 (1903+) or Windows 11 (x64)
- .NET Framework 4.7.2 / 4.8 (pre-installed on Windows 10/11)

---

## Project Structure

```text
FastSnip/
├── src/
│   ├── HookHost.cs                # Entry point, tray icon, global keyboard/mouse hooks
│   ├── SnipOverlay.cs             # Region/window snap overlay & gesture triggers
│   ├── ScrollCaptureController.cs # Floating WS_EX_NOACTIVATE HUD & wheel loop
│   ├── ScrollStitcher.cs          # unsafe LockBits 64-bit row-hash stitcher
│   ├── EditorForm*.cs             # Annotation editor, toolbar & actions
│   ├── ViewportCanvas.cs          # Pan/zoom viewport
│   ├── DirectManipulation.cs      # Windows DirectManipulation COM wrapper
│   ├── TouchpadTapWatcher.cs      # Raw Input 3-finger touchpad tap detector
│   ├── ToastForm.cs               # Post-capture toast & tray hover preview
│   ├── ScreenshotHelper.cs        # Categorization, SHA-256 dedupe, draft helpers
│   ├── ModelsAndConfig.cs         # SnipConfig & INI parser
│   ├── Native.cs                  # Win32 / DWM / GDI / SendInput P/Invokes
│   └── AssemblyInfo.cs            # Assembly metadata & version (1.1.1.0)
├── scripts/
│   ├── check_dpi_ui.ps1           # Static DPI audit helper
│   └── verify_dpi_runtime.ps1     # Runtime manifest verification
├── app.manifest                   # PerMonitorV2 DPI manifest
├── config.ini                     # Default user configuration
├── FastSnip.ico                   # Application icon
└── build.ps1                      # One-command build using built-in csc.exe
```

---

## Privacy

- **100% offline**: FastSnip never sends screenshots, text, or usage metrics anywhere.
- **No telemetry or accounts**: Zero analytics SDKs, zero update beacons.
- **Local storage only**: Screenshots are saved strictly to your local folder (`ScreenshotsDir` or `Pictures\Screenshots`).
- **Open source**: You can inspect every line of C# in `src/` and compile your own binary with `build.ps1`.

> **Note:** `GoogleDriveSearchUrl` in `config.ini` simply opens your default browser to the URL when you explicitly press the Drive search button/hotkey — FastSnip itself performs no background requests.

---

## License

MIT License — see [LICENSE](LICENSE) for details. Free forever for personal and commercial use.
