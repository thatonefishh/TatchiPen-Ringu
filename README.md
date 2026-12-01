# TatchiPen Ringu

> **Note:** **TatchiPen Ringu was made with AI.**

A lightweight, native Windows 11 **Stylus Action Ring** inspired by the **Logitech MX Master 4 Action Ring**—built specifically for smooth, distraction-free stylus note-taking in **Xournal++** (and optionally any Windows app).

## Highlights

- **Logitech MX Master 4-Inspired Radial UI with 60fps+ Physics:**
  - Elastic spring open/close animations, smooth hover scaling with subtle magnetic pull toward your stylus tip, and fluid staggered sub-menu fan-out.
  - Clean, distraction-free aesthetic (**no neon glow, no trails/beams**) with immutable anchor-based hit-testing so motion never shifts click targets or causes mis-taps.
  - Strictly clamped to Per-Monitor V2 DPI work-area bounds so bubbles and sub-rings never clip off-screen.
- **Natural HP Stylus Barrel-Button Trigger (Zero Broken Right-Clicks):**
  - **Single Right-click** (select, copy, context menus, right-drag, right-hold) continues working normally.
  - **Double-tap & hold Upper barrel button + touch screen** (detected in hover via HID Raw Input with 0ms delay on single right-click) OR **quick double right-tap** pops up the Action Ring centered right at the pen tip.
  - Optional `Ctrl+Alt+Space` fallback trigger.
- **Direct 1-Tap Main Tools + Optional Sub-Rings:**
  - Tapping a main icon (like **Pen** or **Eraser**) immediately switches to that tool and closes—never forcing you into a sub-menu.
  - Hovering/gliding smoothly fans out optional nested sub-rings for **exact Pen/Highlighter colors**, **stroke sizes**, **Eraser modes & sizes**, **Rulers & Shapes (`סרגלים` / Setsquare / Compass / Shapes)**, **Select modes**, **Page & Paper backgrounds (Blank, Lined, Grid, Dotted, Sidebar, Page Reordering)**, **Undo / Redo**, and **Zoom**.
- **Built-In Tablet Mode Quality-of-Life:**
  - **Floating Compact Touch Keyboard:** Pops open the native Windows 11 Touch Keyboard directly in its floating Compact ("Small") mode—automatically on **Text (`T`)** or on demand with 1 tap.
  - **Windows Clipboard History (`Win + V`):** 1-tap access right from the ring.
  - **Scroll & Zoom Palm Guard:** Toggle scroll & zoom lock from the ring to stop palm jumps and accidental pinch-zooms (works out of the box for wheel/trackpad/touch-mouse, with optional one-time Windows UAC task setup to mute only the finger touchscreen while keeping the stylus 100% active).
- **In-App Visual Ring Editor & General Settings:**
  - Visually customize every slice's label, icon, accent color, Xournal++ action, or custom keyboard shortcut—and create, edit, or reorder **sub-menus** without editing config files.
  - Tune ring scale, opacity, animation speed, magnetic pull, trigger sensitivity, **Per-App Activation** (Xournal++ only, custom app list, or everywhere), and Windows startup.
- **Rock-Solid Xournal++ Lua Bridge & Failsafes:**
  - Automatically backs up `%LOCALAPPDATA%\xournalpp\settings.xml` (timestamped) before atomically enabling `TatchiPenRinguBridge`.
  - 100% event/hook-driven (0% idle CPU, zero polling loops), click-through canvas protection, focus verification, `Esc` / Alt-Tab / sleep / UAC auto-dismiss, and emergency modifier release.
- **Packaged Windows Installer & Safe Auto-Updates:**
  - Ships with a native per-user Windows `.exe` installer (`TatchiPenRingu-Setup-vX.Y.Z.exe`) via Inno Setup and built-in GitHub Releases auto-updating with SHA-256 verification, `--healthcheck` validation, backup, and automatic rollback.

## Installation

1. Download **`TatchiPenRingu-Setup-v1.0.0.exe`** from [GitHub Releases](https://github.com/thatonefishh/TatchiPen-Ringu/releases/latest).
2. Run the installer (per-user install, no Administrator prompt required).
3. Launch **TatchiPen Ringu**—it lives cleanly in your Windows 11 system tray, configures the Xournal++ bridge automatically (with a safe backup), and starts automatically on login.

*(Requires Windows 11 x64 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).)*

## Building From Source

```powershell
# Run automated tests
dotnet run --project src/TatchiPenRingu.Tests/TatchiPenRingu.Tests.csproj -c Release

# Build packaged Windows installer + release ZIP + SHA-256 checksums
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-release.ps1 -Version 1.0.0
```

## Attribution

**TatchiPen Ringu was made with AI.**
