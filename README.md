# EdgeGrip

**Free, open-source native C# / .NET 10 utility that makes Windows 10/11 window borders effortless to grab and resize.**

[![License: MIT](https://img.shields.io/badge/License-MIT-0078D4.svg)](LICENSE)
[![Platform: Windows 10/11 x64](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0ea5e9.svg)](#download)
[![Interactive Demo](https://img.shields.io/badge/Interactive%20Demo-ccx123.com%2Fedgegrip-10b981.svg)](https://ccx123.com/edgegrip/)

<p align="center">
  <a href="https://ccx123.com/edgegrip/">
    <img src="https://ccx123.com/edgegrip/assets/demo-15s.gif" alt="EdgeGrip 15-second demo" width="760" />
  </a>
</p>

## Why EdgeGrip?

Modern borderless Windows 11 apps (Chrome, VS Code, Discord, Electron, WinUI) leave only a **4–6 px** invisible resize strip right next to the scrollbar and Close (`×`) button.

**EdgeGrip** fixes this cleanly in **~18 MB idle RAM** with **zero DLL injection**, **zero registry hacks**, and **100% offline execution**:

- **12dp Outward Resize Pill**: Hover near any window edge and a compact `44dp × 6dp` Fluent pill (automatically matching your Windows accent color) slides along the outside of the border (`2dp` gap). Inward reach on the right edge and top-right corner is clamped to just `2dp` so it **never hijacks scrollbars or the Close (`×`) button**.
- **Anti-Jitter Hysteresis & First-Frame Passthrough**: Micro hand tremors won't drop your grab, fast mouse flicks pass straight through, and scrolling or right-clicking over a grip hides the overlay synchronously in **~0.02 ms** so your first click always lands natively.
- **Drag Anywhere Inside a Window**: Hold **`Alt` + Right-Drag** anywhere inside any window to resize from the nearest edge/corner, or **`Alt` + Left-Drag** to move the window (configurable to `Win`, `Ctrl+Alt`, or one-handed **Mouse Side Buttons X1/X2**). No cluttered grid overlays.
- **Edge Braking (0%–70%)**: Gently slows pointer velocity near borders so you land accurately without overshooting; fast flicks bypass braking automatically.
- **Per-Monitor V2 DPI & Smart Exclusions**: Handles mixed-DPI monitors (`100%` / `150%` / `175%`), automatically pauses in fullscreen games and RDP/Parsec sessions, supports per-app blocklist/allowlist rules, and includes English + Simplified Chinese UI.

## Download

- **Official Interactive Demo & Checksums**: [https://ccx123.com/edgegrip/](https://ccx123.com/edgegrip/)
- **Portable Windows x64 ZIP (All Features Unlocked, Free)**: [GitHub Releases](https://github.com/asphyxiaccx/EdgeGrip/releases/latest)
- Extract the ZIP and run `EdgeGrip.exe`. Press `Ctrl+Alt+Shift+E` anytime to pause/resume, or double-click the tray icon to open Settings.

> **SmartScreen Note**: Releases are currently unsigned solo student builds. Every release is built transparently via GitHub Actions and ships with `CHECKSUMS-SHA256.txt` — or you can inspect and build from source in 10 seconds below.

## Build & Test From Source

Requires Windows 10/11 (x64) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Run all deterministic Core & App tests (78+ tests)
dotnet test EdgeGrip.sln -c Release

# Build portable full-featured ZIPs + SHA-256 checksums
powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1
```

## Architecture

- `src/EdgeGrip.Core/` — Pure, deterministic hit-zone geometry, anti-jitter hysteresis, edge-braking filter, modifier-drag state machine, and opposite-edge min-size anchoring math.
- `src/EdgeGrip.App/` — Native WinForms tray UI, `UpdateLayeredWindow` per-pixel alpha Fluent overlays (`HandleOverlayManager`), `SetWinEventHook` + `DwmGetWindowAttribute` window tracker, `WH_MOUSE_LL` low-level hook, and atomic JSON settings store.
- `tests/EdgeGrip.Core.Tests/` & `tests/EdgeGrip.App.Tests/` — 78+ automated unit and integration tests.

## License & Support

Released under the [MIT License](LICENSE). Everything is 100% free and open source — if EdgeGrip saves your wrists every day, starring the repo or sharing it with other Windows users means a lot!
