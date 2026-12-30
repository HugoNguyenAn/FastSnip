# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| `1.1.x` | Yes |
| `< 1.1.0` | No |

## Reporting a Vulnerability

If you discover a security or privacy issue in FastSnip, please open a GitHub Security Advisory via the **Security** tab of this repository rather than posting exploit details publicly.

## Privacy & Trust Model

- FastSnip is a fully offline desktop utility with no network listeners, telemetry, or auto-updater.
- All release binaries are accompanied by `SHA256SUMS.txt` so you can verify file integrity locally.
- The global low-level mouse/keyboard hooks (`WH_MOUSE_LL` / `WH_KEYBOARD_LL`) and Raw Input touchpad listener are used solely to detect configured capture shortcuts and gestures locally.
