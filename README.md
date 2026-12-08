# Mouse Tracker — Click, Drag & Typing Heatmap

![Mouse Tracker Demo](demo.png)

A lightweight, privacy-first Windows desktop app (`MouseHeatmap.exe`) that traces your global mouse **clicks**, **drag paths**, **wheel events**, and **click-to-typing** interactions in the background and renders them as an interactive heatmap with timeline replay.

## Quick Start

1. Download or clone this repository.
2. Double-click **`MouseHeatmap.exe`** — zero installation or runtime dependencies required.
3. Minimize to the Windows system tray anytime; click the tray icon to reopen the visualizer, or click **Stop & Reset** / exit to clear the session dataset.

## Features

- **Drags (`Cyan` / `Pink` / `Purple`):** Records full press → move → release trajectories with directional arrowheads and path-length stats.
- **Normal Clicks:** Color-coded by mouse button (Left = Blue, Right = Pink, Middle = Purple).
- **Click + Typing (`Yellow`, Exclusive):** Detects when a non-modifier, non-navigation keystroke occurs within 5 seconds of a click (without logging key text) and highlights that click exclusively in yellow.
- **Wheel Events:** Records signed vertical wheel deltas at the cursor position and displays them as directional markers; wheel events never create clicks or drags.
- **Interactive Heatmap:** Supports `Inferno`, `Thermal`, `Viridis`, and `Neon Cyber` palettes, plus adjustable radius, intensity, opacity, zoom/pan, and hover inspection tooltips.
- **Timeline Replay:** Scrub or animate your mouse history at **`x500`**, **`x1000`**, or **`x2000`** speed.
- **Snap Screen Backdrop:** Optionally capture a one-time desktop snapshot behind the heatmap to inspect which UI regions were clicked or dragged.
- **Export JSON:** Export session events locally as JSON, including wheel events.

## Color Legend

| Color | Event Type |
| --- | --- |
| Blue | Left Click / Drag |
| Pink | Right Click / Drag |
| Purple | Middle Click / Drag |
| Yellow | Click + Typing (within 5s, exclusive to normal clicks) |

## Repository Structure

```text
Mouse-Tracker/
├── MouseHeatmap.exe   # Standalone Windows application
├── demo.png           # Application preview banner
├── build_exe.bat      # Builds MouseHeatmap.exe using Windows csc.exe
├── assets/            # Application icon
├── native/            # C# WinForms + Win32 WH_MOUSE_LL / WH_KEYBOARD_LL source
├── python/            # Optional Python + local HTML5 Canvas web UI implementation
└── tests/             # C# and Python unit/smoke tests
```

## Build From Source

Requires Windows (.NET Framework 4.x `csc.exe`, preinstalled on Windows 10/11):

```bat
build_exe.bat
```

## Optional Python + Web UI Version

Inside `python/`, you can also run the local SQLite + HTML5 Canvas version (`Open Visualizer.bat`, `Start Background Tracer.bat`, `Stop Background Tracer.bat`) with Python 3.12+.

## Privacy

All mouse, wheel, and keystroke-timing events stay strictly in local memory (`MouseHeatmap.exe`) or local SQLite (`python/data/mouse_trace.db`). No key characters are stored and no data leaves your machine. The Python database is still cleared when the tracer exits normally.
