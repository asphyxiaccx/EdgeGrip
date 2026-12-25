# EdgeGrip

Windows 10/11 x64 window edge and corner resize utility with a bilingual tray UI, WinForms, Win32 hooks, and Per-Monitor V2 DPI awareness.

## Project Structure

- `src/EdgeGrip.Core/` — Pure, deterministic geometry, hysteresis, edge-braking, modifier-drag state machine, and resize math shared by the application and tests.
- `src/EdgeGrip.App/` — Windows tray application, DWM/layered-window fluent overlays, WinEvent window tracker, low-level input hooks, and atomic JSON settings store (`net10.0-windows`).
- `tests/EdgeGrip.Core.Tests/` — Unit tests for `EdgeGrip.Core`.
- `tests/EdgeGrip.App.Tests/` — Unit & integration tests for `EdgeGrip.App` (`SettingsStore`, `WindowTracker`, `HandleOverlayManager`, `InputHookService`, `ResizeCoordinator`).
- `scripts/build-and-deploy.ps1` — Reproducible test, publish, backup, and deployment script.

## Prerequisites

- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) for building and running tests. The portable builds include the .NET Desktop runtime.

## Build & Test

Run the full solution test suite (builds and executes both `EdgeGrip.Core.Tests` and `EdgeGrip.App.Tests`):

```powershell
dotnet test EdgeGrip.sln
```

Build Release binaries without deploying:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-and-deploy.ps1 -BuildOnly
```

## Portable Release

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1
```

The script runs all Release tests, publishes and starts the self-contained Lite and Pro executables to verify the embedded runtime, and writes three `win-x64` ZIPs to `release/`. Both editions include expanded resize grips and anti-jitter. Pro adds edge slowdown, persistent corners, app rules, and modifier-based move and resize from inside a window. The Lite `fd` archive requires the x64 .NET 10 Desktop Runtime. The two portable builds include it. Open Upgrade to Pro in the Lite tray or Settings. [Project page](https://ccx123.com/edgegrip/) The ZIPs include a quick-start guide, changelog, and license terms. `release/CHECKSUMS-SHA256.txt` lists a SHA-256 for each ZIP and its internal `EdgeGrip.exe`.

## Safe Deployment

By default, deployment targets `%LOCALAPPDATA%\Programs\EdgeGrip`, creates a timestamped backup before replacing files, and refuses to kill an already-running `EdgeGrip.exe` unless `-StopRunning` is explicitly passed.

Preview deployment actions safely (`-WhatIf`):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-and-deploy.ps1 -WhatIf
```

Deploy to `%LOCALAPPDATA%\Programs\EdgeGrip` (stopping any running instance first):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-and-deploy.ps1 -StopRunning
```

Deploy to a custom staging directory:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-and-deploy.ps1 -TargetDir "C:\Temp\EdgeGrip-Stage"
```
