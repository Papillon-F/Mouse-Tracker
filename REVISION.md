# Revision Notes

This document describes what this fork changes relative to the upstream project
[`chao-dotcom/Mouse-Tracker`](https://github.com/chao-dotcom/Mouse-Tracker).

The changes are additive and behaviour-compatible: existing screenshots, CLI
switches, file layout, and the "no data leaves the machine" privacy model are
unchanged.

## Changes vs. upstream

| File | Change | Effect |
| --- | --- | --- |
| `native/Win32Hook.cs` | Added the `WM_MOUSEWHEEL` message id. Extended `IsModifierOrNavIgnoreKey` to also ignore Tab, arrow keys, Home/End, PageUp/PageDown, Insert and Delete. | Wheel input can be captured. Navigation and modifier keys no longer promote a click to "Click + Typing". |
| `native/Models.cs` | Added the `WheelEvent` model plus `QueryResult.Wheels` / `WheelCount`. `ProcessBatch` decodes the signed wheel delta; `ResetAll`, `Query` and `ExportJson` cover the new collection. | Wheel events are recorded with signed delta and never create clicks or drags. JSON export gains `wheels`. |
| `native/HeatmapRenderer.cs` | Added the `ShowWheels` render option and wheel markers (up/down chevrons, warm/cool colour by direction). Wheel events contribute to the heatmap. Drag heat is now gated by `ShowDrags`. | Wheel events are visible in both the glow and the marker layer. Fixed a pre-existing bug where turning off "Drag Trails & Arrows" left drag heat on the heatmap. |
| `native/MainForm.cs` | Added the `_chkWheels` layer checkbox, a `Wheels` counter in the stats bar, wheel events in timeline slicing, and `_heatDirty` invalidation for the drag layer toggle. | The new layer and counter are reachable from the UI; timeline replay includes wheel events. |
| `python/hook.py` | Added `WM_MOUSEWHEEL`, an `is_ignored_vk()` predicate, and the navigation-key set. `_flush_once` decodes wheel events and batches them for storage. | Python classification matches the C# implementation. |
| `python/storage.py` | New `wheels` table and `idx_wheels_ts` index; optional `wheels` argument on `insert_batch`; `query_events`, `get_counts` and `clear_all` cover the new table. | Existing callers keep working. Old databases pick up the table automatically through `CREATE TABLE IF NOT EXISTS`. |
| `python/server.py` | Added `_resolve_static_file()`, which URL-decodes once, rejects NUL bytes, and enforces the web root with `Path.relative_to()` instead of a string prefix check. | Blocks directory traversal, encoded `..` paths, sibling directories that share the `web` prefix, and symlink escapes. |
| `python/web/index.html` | Added a `Wheels` stat pill and a `Wheel Events` layer checkbox. | New layer toggle and counter in the web UI. |
| `python/web/app.js` | Wired wheel events through state, timeline slicing, heatmap stamping, marker drawing, statistics, and the layer toggle. The drag layer toggle now invalidates the heatmap. | The web UI and the native app behave the same way. |
| `tests/test_app.py` | Added wheel assertions plus a predicate test for ignored navigation keys. | Covers the new classification paths. |
| `tests/NativeSmokeTest.cs` | Adds a wheel event to the batch and asserts `Wheels.Count`, the decoded delta, and that `ResetAll` clears wheels. | Covers the native classification path. |
| `README.md` | Mentioned wheel events in the feature list, export and privacy sections, and clarified that navigation keys are ignored for Click + Typing. | User-facing documentation matches the behaviour. |
| `MouseHeatmap.exe` | Rebuilt with `build_exe.bat`. | 58368 → 59904 bytes. |

## Behaviour details

- Wheel deltas keep the raw Windows unit (`WHEEL_DELTA` = 120 per notch) and its
  sign. Positive means scroll up, negative means scroll down. Values are not
  collapsed into "detents".
- Wheel events are stored independently: they do not open a press, do not end a
  drag, and do not reset the pending click used for Click + Typing detection.
- Wheel markers only appear in the `Drags & Clicks` and `All Movement` focus
  modes, and are hidden when a specific mouse button filter is active, because a
  wheel event has no button.
- Ignored keys are modifiers, lock keys, Escape, Tab, arrows, Home/End,
  PageUp/PageDown, Insert and Delete. Enter, Space, Backspace and ordinary
  character keys still count as typing input.

## Validation performed

- `python -m unittest discover -s tests -p "test_app.py"` → 4 tests, OK.
- `python -m py_compile` over the `python/` modules → clean.
- `node --check python/web/app.js` → clean.
- Static path smoke test: valid asset resolves, sibling-prefix and encoded `..`
  paths return `None`.
- Native data smoke test: `+120` / `-120` deltas decode correctly, JSON export
  contains `wheels`, `ResetAll` clears them.
- `build_exe.bat` rebuild → success.

The WinForms smoke test compiles but cannot run its UI assertions in a
non-interactive desktop session; the data-layer checks above cover the new
classification logic.

## Intentionally unchanged

- Drag/click classification thresholds (6 px displacement, 8 px path length).
- The 5 second Click + Typing window.
- Heatmap palettes, LUT generation, kernel shape, and stamp weights.
- Tray behaviour, screen capture, and the single-instance mutex/pipe.
- The Python build still clears its SQLite dataset on normal shutdown; this fork
  does not change the data-retention policy.
