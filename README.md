# TatchiPen Ringu

> **Note:** **TatchiPen Ringu was made with AI.**

A lightweight, native Windows 11 **Stylus Action Ring** inspired by the **Logitech MX Master 4 Actions Ring**—built specifically for smooth, distraction-free stylus note-taking in **Xournal++** (and optionally any Windows app) on pen-enabled laptops such as the **HP OmniBook X Flip 16** with an **HP Rechargeable MPP 2.0 Tilt Pen**.

## Highlights (v1.2.0)

- **First Barrel Button Trigger at Exact Hovering Pen Position:**
  - Uses your HP stylus's **first (front/lower) barrel button (`0x44`)** via Windows **HID Raw Input (`WM_INPUT` + `RIDEV_INPUTSINK`)**, decoding your stylus's exact absolute **X/Y hover axes** directly from the digitizer with automatic 4-orientation display-rotation mapping (`0°`, `90°`, `180°`, `270°`)—so the ring opens **centered right at your pen tip even while hovering**, leaving your back button free as the eraser.
  - Built-in **Live Stylus Button Tester & Trigger Rework** tab in Settings displays live HID digitizer pills (`0x32`, `0x42`, `0x44`, `0x5A`, `0x45`, `0x3C`), exact live pen-tip hover coordinates, Windows Ink (`WM_POINTER` / `GetPointerPenInfo` flags, pressure, tilt), **1-click Auto-Detect First Button**, and full button/gesture customization.
- **100% Working Xournal++ Actions, Lock, and Text + Compact Keyboard:**
  - Tap-on-release pointer capture guarantees zero stray strokes leak to Xournal++ underneath and ensures stylus lift completes before dispatching Xournal++ commands, Clipboard (`Win + V`), or Compact Keyboard.
  - Verified against Xournal++ 1.3.8's `ActionDatabase`: every Pen/Highlighter color & size, Eraser mode & size, Setsquare, Compass, Straight Line, Shapes, Select modes, Page/Paper styles (`plain`, `lined`, `ruled`, `graph`, `dotted`, `isodotted`, Sidebar, Page Reorder), Undo/Redo, and Zoom (`Zoom Fit`, `100%`, `In`, `Out`) works reliably with automatic bridge retry.
  - **Scroll & Zoom Palm Guard (Works Out-of-the-Box Without Admin):** Instantly blocks mouse/trackpad scroll and anchors Xournal++'s exact Zoom & Page via `TatchiPenRinguBridge` + HID touch detection to auto-revert accidental finger pinch-zooms/page jumps—plus optional 1-time standard UAC setup for full driver-level finger-touch mute (keeping your stylus 100% active).
  - **Text (`T`) + Floating Compact Touch Keyboard:** Reliably switches Xournal++ to the Text tool and opens the native Windows 11 Touch Keyboard directly in floating Compact mode—detecting whether it is already open so it never accidentally toggles closed.
  - **Dedicated Google Gemini Slice:** Focuses an open Gemini app/window, launches the installed Gemini desktop app, or falls back to `https://gemini.google.com`—fully editable in the Ring Editor.
- **Security, Privacy & Safety Hardening:**
  - **Zero Keystroke Logging:** Never logs or stores unrelated keystrokes or inputs; uses OS `RegisterHotKey` for `Ctrl+Alt+Space` (no always-on global keyboard hook!).
  - **Least Privilege:** Runs as a standard unprivileged user (`asInvoker`) with zero Admin prompts on Windows startup.
  - **Input Validation & Sanitization:** Strictly validates all Ring Editor URLs, desktop `.exe`/`.lnk` paths, shortcuts, and Xournal++ commands (blocking `javascript:`, `file://`, shell metacharacters, and script/command interpreters).
  - **Verified HTTPS Auto-Updater:** Enforces HTTPS + GitHub host pinning across all redirects, mandatory SHA-256 checksum verification, Zip-Slip path-traversal protection, PE header & `--healthcheck` validation, and automatic backup/rollback.
- **Dark Frosted-Glass UI Everywhere & 60fps+ Physics:**
  - Reworked dark frosted-glass radial ring, 3-tier smart edge/corner sub-menu engine (outer-flank wings near edges, concentric inner ring around `×` in tight corners), custom dark Fluent Settings/Editor/Tester window, and custom dark Fluent system tray menu.
  - Snappy 60fps+ elastic spring open/close, smooth hover scaling with subtle magnetic pull toward your stylus tip (**no neon glow, no trails/beams**), and fluid sub-menu fan-out & collapse animations.

## Installation

1. Download **`TatchiPenRingu-Setup-v1.2.0.exe`** from [GitHub Releases](https://github.com/thatonefishh/TatchiPen-Ringu/releases/latest).
2. Run the installer (per-user install, no Administrator prompt required).
3. Launch **TatchiPen Ringu**—it lives cleanly in your Windows 11 system tray, configures the Xournal++ bridge automatically (with a safe timestamped backup), and starts automatically on login.

*(Requires Windows 11 x64 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).)*

## Building From Source

```powershell
# Run automated tests
dotnet run --project src/TatchiPenRingu.Tests/TatchiPenRingu.Tests.csproj -c Release

# Build packaged Windows installer + release ZIP + SHA-256 checksums
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-release.ps1 -Version 1.2.0
```

## Attribution

**TatchiPen Ringu was made with AI.**
