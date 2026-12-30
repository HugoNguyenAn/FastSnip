# Contributing to FastSnip

Contributions, bug reports, and small focused pull requests are welcome.

## Development Setup

FastSnip Classic intentionally targets **C# 5** and compiles with the built-in Windows **.NET Framework 4.x `csc.exe`** compiler so users and contributors need zero external SDKs.

```powershell
.\build.ps1
```

## Guidelines

- Keep code compatible with **C# 5** (avoid string interpolation `$""`, `?.`, expression-bodied members, etc.).
- Keep the binary small, offline, and dependency-free.
- Prefer making tunable values configurable via `config.ini` and `SnipConfig` (`src/ModelsAndConfig.cs`).
- Keep `PerMonitorV2` DPI scaling intact; avoid hardcoded unscaled coordinates.
- Run `.\build.ps1` before opening a pull request.
