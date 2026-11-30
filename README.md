# Mouse Heatmap & Drag Tracer

A standalone Windows `.exe` (`MouseHeatmap.exe`) and Python-based local mouse tracer & heatmap visualizer focused on **clicks** and **drag paths**.

## Standalone `.exe` (Recommended)

Double-click **[MouseHeatmap.exe](MouseHeatmap.exe)** — everything is bundled into a single ~53 KB Windows executable with zero dependencies:

- **Toolbar & System Tray Icon:** Shows the thermal heatmap icon in your Windows taskbar while open and in your bottom-right Windows system tray while running.
- **Start / Pause / Stop & Reset:**
  - Tracing starts automatically when opened; use **Start Tracing**, **Pause**, or **Stop & Reset** in the top bar (or right-click the tray icon).
  - Clicking **Stop & Reset** (or exiting the app) stops the mouse hook and resets the dataset.
  - Clicking **Minimize to Tray** (or choosing **No** when closing the window) keeps it tracing quietly in the system tray with the icon visible in the bottom bar; click the tray icon to reopen the visualizer anytime.
- **Rebuilding from source:** Run `build_exe.bat` (uses Windows built-in `csc.exe`).

## Python Version (Optional)

- **Open the app anytime:** Double-click `Open Visualizer.bat`
  - If the background tracer is not running yet, it starts silently in your Windows system tray and opens the interactive visualizer window.
  - If the background tracer is already running, it opens the visualizer immediately with all accumulated data.
- **Start silently in the background only:** Double-click `Start Background Tracer.bat`
  - Adds a thermal heatmap icon to your Windows system tray (bottom-right notification area).
  - Double-click the tray icon anytime to open the visualizer, or right-click to **Pause/Resume** or **Quit & Reset Dataset**.
- **Close the background tracer & reset dataset:**
  - Click **Quit & Reset** in the top-right of the visualizer window, OR
  - Double-click `Stop Background Tracer.bat`, OR
  - Right-click the system tray icon → **Quit & Reset Dataset**.
  - Closing the background tracer automatically clears/resets the recorded dataset (`data/mouse_trace.db`).

## What It Captures & Visualizes

- **Drags:** Button press → movement trajectory → release (when movement exceeds 6 px). Visualized both as heatmap intensity lanes and directional vector trails (start dot → path → arrowhead, color-coded by Left/Right/Middle button).
- **Clicks:** Press and release without dragging. Visualized as heatmap hotspots and crisp click rings.
- **Background Movement:** Throttled background cursor path (`All Movement` mode or `Background Move Path` layer).
- **Interactive Controls:**
  - Focus Modes: `Drags & Clicks`, `Drags Only`, `Clicks Only`, `All Movement`
  - Time range (`15m`, `1h`, `6h`, `Today`, `24h`, `7d`, `All`) & mouse button filters
  - Color palettes (`Inferno`, `Thermal`, `Viridis`, `Neon Cyber`), radius, intensity, and opacity sliders
  - **Timeline Replay:** Animate clicks and drags chronologically
  - **Snap Screen:** Capture an optional desktop snapshot behind the heatmap so you can see which UI regions were clicked/dragged
  - **Export / Clear:** Export recorded traces as JSON or clear history

## Data & Privacy

All recorded events stay strictly on your machine inside `data/mouse_trace.db` (SQLite). No network requests leave `127.0.0.1`.
