"""Configuration, paths, DPI awareness, and Windows monitor discovery."""

from __future__ import annotations

import ctypes
from ctypes import wintypes
import os
from pathlib import Path
from typing import Any

APP_NAME = "MouseHeatmap"
DEFAULT_PORT = 47832
BASE_DIR = Path(__file__).resolve().parent
DATA_DIR = BASE_DIR / "data"
WEB_DIR = BASE_DIR / "web"
DB_PATH = DATA_DIR / "mouse_trace.db"
RUNTIME_PATH = DATA_DIR / "runtime.json"


def ensure_data_dir() -> Path:
    """Create the local data directory if it does not exist."""
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    return DATA_DIR


def enable_dpi_awareness() -> None:
    """Enable Per-Monitor V2 DPI awareness so hook and monitor coords match physical pixels."""
    if os.name != "nt":
        return
    try:
        # DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
        user32 = ctypes.windll.user32
        user32.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
        user32.SetProcessDpiAwarenessContext.restype = wintypes.BOOL
        if user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4)):
            return
    except Exception:
        pass
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(2)
    except Exception:
        try:
            ctypes.windll.user32.SetProcessDPIAware()
        except Exception:
            pass


class _RECT(ctypes.Structure):
    _fields_ = [
        ("left", ctypes.c_long),
        ("top", ctypes.c_long),
        ("right", ctypes.c_long),
        ("bottom", ctypes.c_long),
    ]


class _MONITORINFOEXW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("rcMonitor", _RECT),
        ("rcWork", _RECT),
        ("dwFlags", wintypes.DWORD),
        ("szDevice", wintypes.WCHAR * 32),
    ]


def get_monitors() -> list[dict[str, Any]]:
    """Return all active Windows display monitors in virtual desktop coordinates."""
    if os.name != "nt":
        return [{"id": 0, "name": "Display 1", "x": 0, "y": 0, "width": 1920, "height": 1080, "primary": True}]

    monitors: list[dict[str, Any]] = []
    user32 = ctypes.windll.user32
    MonitorEnumProc = ctypes.WINFUNCTYPE(
        wintypes.BOOL,
        wintypes.HMONITOR,
        wintypes.HDC,
        ctypes.POINTER(_RECT),
        wintypes.LPARAM,
    )

    def _callback(hmon: int, _hdc: int, _lprect: Any, _lparam: int) -> bool:
        info = _MONITORINFOEXW()
        info.cbSize = ctypes.sizeof(_MONITORINFOEXW)
        if user32.GetMonitorInfoW(hmon, ctypes.byref(info)):
            r = info.rcMonitor
            idx = len(monitors)
            monitors.append(
                {
                    "id": idx,
                    "device": info.szDevice,
                    "name": f"Display {idx + 1}" + (" (Primary)" if info.dwFlags & 1 else ""),
                    "x": int(r.left),
                    "y": int(r.top),
                    "width": int(r.right - r.left),
                    "height": int(r.bottom - r.top),
                    "primary": bool(info.dwFlags & 1),
                }
            )
        return True

    cb = MonitorEnumProc(_callback)
    user32.EnumDisplayMonitors(None, None, cb, 0)

    if not monitors:
        w = int(user32.GetSystemMetrics(0)) or 1920
        h = int(user32.GetSystemMetrics(1)) or 1080
        monitors.append({"id": 0, "name": "Display 1 (Primary)", "x": 0, "y": 0, "width": w, "height": h, "primary": True})
    return monitors


def get_virtual_bounds(monitors: list[dict[str, Any]] | None = None) -> dict[str, int]:
    """Compute the bounding rectangle covering all monitors."""
    mons = monitors if monitors is not None else get_monitors()
    min_x = min(m["x"] for m in mons)
    min_y = min(m["y"] for m in mons)
    max_x = max(m["x"] + m["width"] for m in mons)
    max_y = max(m["y"] + m["height"] for m in mons)
    return {
        "x": min_x,
        "y": min_y,
        "width": max(1, max_x - min_x),
        "height": max(1, max_y - min_y),
    }
