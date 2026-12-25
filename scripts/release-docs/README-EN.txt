EdgeGrip 1.0.1
===============

EdgeGrip makes windows easier to resize. It adds a wider grip just outside
the edge and steadies small pointer movements near it.

GET STARTED

1. Extract the entire ZIP to a folder you can keep.
2. Double-click EdgeGrip.exe. Portable ZIPs include .NET 10. The fd ZIP needs the x64 .NET 10 Desktop Runtime.
3. Look for the EdgeGrip tray icon next to the taskbar clock. Click the
   upward arrow to find it if Windows hides the icon.
4. Move your pointer just outside the edge or corner of a resizable window.
   When the grip appears, drag with the left mouse button.
5. Press Ctrl+Alt+Shift+E to pause or resume. Press Esc during a drag to cancel.

Double-click the tray icon for Settings. Change Language at the top to
choose English or Simplified Chinese. System default uses Chinese when the
Windows display language is Chinese and English for other languages.

EDITIONS

Lite includes expanded Smart Hover grips, anti-jitter, DPI scaling, pause and startup controls.
Pro adds edge slowdown, persistent corner grips, per-app rules and modifier shortcuts.
Upgrade to Pro from Settings or the tray menu, or visit https://ccx123.com/edgegrip/.

Pro adds dragging from inside a window. With the default Alt modifier,
hold Alt and right-drag to resize or left-drag to move. The Shortcuts tab
lets you change the modifier and explains mouse side-button controls.

QUICK FIXES

- If a window does not resize, try a restored, resizable window such as
  Notepad first. Check the tray status and the blocked-app list.
- To interact with an elevated app, right-click the EdgeGrip tray icon and
  choose Restart as administrator. Windows will ask for permission.
- If you do not see the first-run tip, check Windows notification settings.
  The Shortcuts tab has the same controls and examples.
- To confirm the build and edition from PowerShell, run
  .\EdgeGrip.exe --version | Out-String
- In Settings, choose Copy diagnostics for a local support report. App-rule
  entries appear as counts. Unknown process names are redacted.

SYSTEM AND REMOVAL

This package contains a 64-bit Windows executable. Use a serviced Windows
10 or Windows 11 x64 installation and keep Windows updates current.
Windows may use a per-user temporary cache for bundled native libraries.

EdgeGrip saves preferences in %LOCALAPPDATA%\EdgeGrip\settings.json.
Lite and Pro use the same preferences. Exit one edition before opening
the other. Turn off Start EdgeGrip with Windows if enabled, choose Exit
from the tray menu, then delete the extracted folder to remove the app.
You can also delete the preferences file if you want to reset all settings.
