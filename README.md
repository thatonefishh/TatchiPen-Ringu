# TatchiPen Ringu

> **Note:** **TatchiPen Ringu was made with AI.**

A lightweight, native Windows 11 **Stylus Action Ring** inspired by the **Logitech MX Master 4 Actions Ring**—built specifically for effortless stylus note-taking in **Xournal++** (and optionally any Windows app) on pen-enabled laptops such as the **HP OmniBook X Flip 16** with an **HP Rechargeable MPP 2.0 Tilt Pen**.

## Highlights (v1.1.0)

- **First Barrel Button Trigger + Direct Xournal++ Compatibility:**
  - Uses your HP stylus's **first (front/lower) barrel button** directly via Windows **HID Raw Input (`WM_INPUT` + `RIDEV_INPUTSINK`)**, so **Xournal++'s native `WM_POINTER` handling never swallows or conflicts with it**—while keeping your **back button 100% free as the eraser**.
  - Default **Hover Short Press** gesture: hover above the screen and short-press your first barrel button to open the ring centered at the pen tip; touching the screen during a press cancels immediately so normal writing and single right-click stay untouched.
  - Built-in **Live Stylus Button Tester & Trigger Rework** tab in Settings: see real-time HID digitizer usages (`0x32`, `0x42`, `0x44`, `0x5A`, `0x45`, `0x3C`) + Windows Ink (`WM_POINTER` / `GetPointerPenInfo` flags, pressure, and tilt), run **1-click Auto-Detect First Button**, or switch between **First Button**, **Back Button**, **Both Buttons**, **Hover Short Press**, **Hover Hold**, **Hover Double-Tap**, and **Double Right-Click** without touching code.
- **Dedicated Google Gemini Slice:**
  - Launch or focus **Google Gemini** (installed Gemini desktop app / open Gemini window, or `https://gemini.google.com`) directly from the ring with a crisp Gemini icon—fully customizable in the Ring Editor (`Open URL / App`).
- **Smart Screen-Edge Positioning for Main Ring & All Sub-Menus:**
  - Both the main ring and all nested sub-menus stay strictly inside Per-Monitor V2 DPI work-area bounds—sub-menus automatically rotate their fan-out angle or flip cleanly inward near screen edges and corners so they never clip off-screen.
- **Refined Dark Frosted-Glass UI & 60fps+ Spring Physics:**
  - Logitech Actions Ring-inspired dark frosted-glass aesthetic with crisp vector icons and a matching full-dark Fluent Settings & Editor window.
  - Smooth 60fps+ elastic spring open/close, hovered icons smoothly scaling larger with subtle magnetic pull toward your stylus tip, and fluid staggered sub-menu fan-out **and collapse** animations (**no neon glow, no trails/beams**), with immutable anchor-based hit-testing so motion never offsets tap targets.
- **Direct 1-Tap Main Tools + Optional Sub-Rings:**
  - Tap a main icon (like **Pen** or **Eraser**) to immediately switch tools and close—never forcing you through a sub-menu.
  - Hover/glide over a slice to fan out optional quick-picks for **exact Pen/Highlighter colors**, **stroke sizes**, **Eraser modes & sizes**, **Rulers & Shapes (`סרגלים` / Setsquare / Compass / Shapes)**, **Select modes**, **Page & Paper backgrounds (Blank, Lined, Grid, Dotted, Sidebar, Page Reordering)**, **Undo / Redo**, and **Zoom**.
- **Built-In Tablet Mode Quality-of-Life:**
  - **Floating Compact Touch Keyboard:** Opens the native Windows 11 Touch Keyboard directly in its floating Compact ("Small") mode—automatically on **Text (`T`)** or on demand with 1 tap.
  - **Windows Clipboard History (`Win + V`):** 1-tap access right from the ring.
  - **Scroll & Zoom Palm Guard:** Toggle scroll & zoom lock from the ring to stop palm jumps and accidental pinch-zooms (works out of the box for wheel/trackpad/touch-mouse, with optional one-time Windows UAC setup to mute only the finger touchscreen while keeping your stylus 100% active).
- **In-App Visual Ring Editor & General Settings:**
  - Visually customize every slice's label, icon, accent color, Xournal++ action, custom keyboard shortcut, or URL/app launcher—and create, edit, or reorder **sub-menus** without editing config files.
  - Tune ring scale, opacity, animation speed, magnetic pull, trigger sensitivity, **Per-App Activation** (Xournal++ only, custom app list, or everywhere), and Windows startup.
- **Rock-Solid Xournal++ Lua Bridge & Failsafes:**
  - Automatically backs up `%LOCALAPPDATA%\xournalpp\settings.xml` (timestamped) before atomically enabling `TatchiPenRinguBridge`.
  - 100% event/hook-driven (0% idle CPU, zero polling loops), click-through canvas protection, focus verification, `Esc` / Alt-Tab / sleep / UAC auto-dismiss, and emergency modifier release.
- **Packaged Windows Installer & Safe Auto-Updates:**
  - Ships with a native per-user Windows `.exe` installer (`TatchiPenRingu-Setup-v1.1.0.exe`) via Inno Setup and built-in GitHub Releases auto-updating with SHA-256 verification, `--healthcheck` validation, backup, and automatic rollback.

## Installation

1. Download **`TatchiPenRingu-Setup-v1.1.0.exe`** from [GitHub Releases](https://github.com/thatonefishh/TatchiPen-Ringu/releases/latest).
2. Run the installer (per-user install, no Administrator prompt required).
3. Launch **TatchiPen Ringu**—it lives cleanly in your Windows 11 system tray, configures the Xournal++ bridge automatically (with a safe backup), and starts automatically on login.

*(Requires Windows 11 x64 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).)*

## Building From Source

```powershell
# Run automated tests
dotnet run --project src/TatchiPenRingu.Tests/TatchiPenRingu.Tests.csproj -c Release

# Build packaged Windows installer + release ZIP + SHA-256 checksums
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-release.ps1 -Version 1.1.0
```

## Attribution

**TatchiPen Ringu was made with AI.**
