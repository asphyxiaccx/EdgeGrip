<div align="center">

<a href="https://ccx123.com/edgegrip/">
  <img src="https://ccx123.com/edgegrip/assets/mark.svg" width="76" height="76" alt="EdgeGrip logo" />
</a>

# EdgeGrip

**Grab the edge. Resize.**
*Free, open-source native C# / .NET 10 utility that puts effortless resize grips just outside Windows 10/11 window borders — without ever hijacking scrollbars or the Close (`×`) button.*

<p>
  <a href="https://github.com/asphyxiaccx/EdgeGrip/releases/latest"><img src="https://img.shields.io/github/v/release/asphyxiaccx/EdgeGrip?style=flat-square&color=0078D4&label=Download" alt="Latest Release" /></a>
  <a href="https://github.com/asphyxiaccx/EdgeGrip/actions"><img src="https://img.shields.io/github/actions/workflow/status/asphyxiaccx/EdgeGrip/release-lite.yml?style=flat-square&label=CI%20Build" alt="CI Build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-10b981?style=flat-square" alt="MIT License" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0ea5e9?style=flat-square" alt="Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/Idle%20RAM-~18%20MB-6366f1?style=flat-square" alt="Idle RAM ~18 MB" />
</p>

<p>
  <strong>English</strong> · <a href="./README.zh-CN.md">简体中文</a> ·
  <a href="https://ccx123.com/edgegrip/"><strong>Try Interactive Browser Demo ↗</strong></a> ·
  <a href="https://github.com/asphyxiaccx/EdgeGrip/releases/latest"><strong>Download Free Portable ZIP ↗</strong></a>
</p>

<br />

<a href="https://ccx123.com/edgegrip/">
  <img src="https://ccx123.com/edgegrip/assets/demo-15s.gif" alt="EdgeGrip 15-second demo" width="780" />
</a>

</div>

---

## Why EdgeGrip?

Modern borderless Windows 11 apps (Chrome, VS Code, Discord, Electron, WinUI) leave only a **4–6 px** invisible resize strip right next to the scrollbar and Close (`×`) button. One slight hand tremor and you scroll the page—or close the window by accident.

**EdgeGrip** fixes it like a native Windows system feature:

| Pain Point on Default Windows 11 | How EdgeGrip Solves It |
| :--- | :--- |
| Invisible **4px** border next to scrollbar & `×` | **12dp outward Fluent pill** (`44dp × 6dp`, auto-matching your Windows accent color) slides along the outside (`2dp` gap), clamped to just **2dp inward** on right/top-right so scrollbars & `×` stay untouched |
| Overlays steal your first scroll or right-click | **~0.02 ms synchronous hide** inside `WH_MOUSE_LL` before Windows dispatches the event — zero `SendInput` hacks, first click always lands natively |
| Hand jitter drops the edge; fast mouse flicks feel sticky | **Anti-jitter hysteresis** keeps grip stable on micro-tremors while fast swipes (`>900 dp/s`) pass straight through |
| Hunting for borders on huge or multi-DPI monitors | **Hold `Alt` + Right-Drag** anywhere inside a window to resize, or **`Alt` + Left-Drag** to move (or one-handed **Mouse Side Buttons X1/X2**) — zero cluttering grid overlays |
| Heavy Electron trays or invasive DLL injection | **Pure C# / .NET 10** (~18 MB idle RAM), **zero DLL injection**, **zero registry edits**, **100% offline & portable** |

---

## Visual Walkthrough

<table>
  <tr>
    <td width="50%">
      <a href="https://ccx123.com/edgegrip/assets/screenshots/01_outward_grip.png">
        <img src="https://ccx123.com/edgegrip/assets/screenshots/01_outward_grip.png" alt="4px Windows border vs 12dp outward grip" />
      </a>
      <br /><sub><b>01 · Outward Grip</b> — 12dp outside, 2dp inward safety guard</sub>
    </td>
    <td width="50%">
      <a href="https://ccx123.com/edgegrip/assets/screenshots/02_alt_drag.png">
        <img src="https://ccx123.com/edgegrip/assets/screenshots/02_alt_drag.png" alt="Resize from anywhere with Alt+Right-Drag and Edge Braking" />
      </a>
      <br /><sub><b>02 · Drag Anywhere + Edge Braking</b> — Alt or mouse side buttons, 0–70% edge slowdown</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <a href="https://ccx123.com/edgegrip/assets/screenshots/03_settings_en.png">
        <img src="https://ccx123.com/edgegrip/assets/screenshots/03_settings_en.png" alt="Bilingual Settings and system tray menu" />
      </a>
      <br /><sub><b>03 · Live Settings &amp; Tray</b> — English / 简体中文, Per-App rules, Per-Monitor V2 DPI</sub>
    </td>
    <td width="50%">
      <a href="https://ccx123.com/edgegrip/assets/screenshots/04_smartscreen_guide.png">
        <img src="https://ccx123.com/edgegrip/assets/screenshots/04_smartscreen_guide.png" alt="SHA-256 verification and SmartScreen guide" />
      </a>
      <br /><sub><b>04 · Transparent Cloud Builds</b> — GitHub Actions CI + SHA-256 checksums</sub>
    </td>
  </tr>
</table>

---

## Quick Start

1. Download **`EdgeGrip-Pro-v1.0.1-win-x64-portable.zip`** (all features unlocked, includes .NET 10 runtime — 100% free!) from [**GitHub Releases**](https://github.com/asphyxiaccx/EdgeGrip/releases/latest).
2. Extract to any folder and run **`EdgeGrip.exe`**.
3. Move your cursor just outside any resizable window edge or corner — drag to resize!
4. Try **`Alt` + Right-Drag** anywhere inside a window to resize, **`Alt` + Left-Drag** to move, or press **`Ctrl+Alt+Shift+E`** anytime to pause/resume.
5. Double-click the system tray icon for **Settings** (switch trigger to `Win`, `Ctrl+Alt`, or **Mouse Side Buttons X1/X2**, tune Edge Braking, add per-app rules, or switch language).

> **Note on Windows SmartScreen**: Releases are built transparently by GitHub Actions on `windows-latest` with `CHECKSUMS-SHA256.txt`, but are not yet code-signed with a commercial EV certificate. Verify SHA-256 in PowerShell (`Get-FileHash -Algorithm SHA256 .\EdgeGrip.exe`), click **More info → Run anyway**, or build from source in 10 seconds below.

---

## Build & Test From Source

Requires Windows 10/11 (x64) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Run all deterministic Core & App tests (78+ tests)
dotnet test EdgeGrip.sln -c Release

# Build verified portable ZIPs + CHECKSUMS-SHA256.txt
powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1
```

## Architecture

- **`src/EdgeGrip.Core/`** — Pure, deterministic hit-zone geometry, anti-jitter hysteresis, edge-braking velocity filter, modifier-drag state machine, and opposite-edge min-size anchoring math.
- **`src/EdgeGrip.App/`** — Native WinForms tray UI, `UpdateLayeredWindow` per-pixel premultiplied ARGB Fluent overlays (`HandleOverlayManager`), `SetWinEventHook` + `DwmGetWindowAttribute` Z-order window tracker, `WH_MOUSE_LL` low-level hook, and atomic JSON settings store.
- **`tests/`** — 78+ deterministic automated tests covering mixed DPI, scrollbar/`×` guards, taskbar occlusion, click replay, and deployment verification.

## License

Released under the [MIT License](LICENSE). Everything is 100% free and open source. If EdgeGrip makes Windows 11 feel better for you, giving this repo a ⭐ Star helps more Windows users find it!
