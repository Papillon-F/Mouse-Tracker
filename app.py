"""Main entry point for Mouse Heatmap & Drag Tracer."""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import threading
import time
from urllib.error import URLError
from urllib.request import Request, urlopen
import webbrowser

from config import DEFAULT_PORT, RUNTIME_PATH, enable_dpi_awareness, ensure_data_dir
from hook import MouseTracer
from server import LocalHeatmapServer
from storage import TraceStorage
from tray import SystemTray


def _read_running_instance() -> dict | None:
    if not RUNTIME_PATH.exists():
        return None
    try:
        info = json.loads(RUNTIME_PATH.read_text(encoding="utf-8"))
        port = int(info.get("port", 0))
        if port <= 0:
            return None
        with urlopen(f"http://127.0.0.1:{port}/api/status", timeout=0.8) as resp:
            if resp.status == 200:
                return info
    except (OSError, URLError, ValueError, json.JSONDecodeError):
        return None
    return None


def _write_runtime(port: int) -> None:
    ensure_data_dir()
    RUNTIME_PATH.write_text(json.dumps({"pid": os.getpid(), "port": port}), encoding="utf-8")


def _cleanup_runtime() -> None:
    try:
        if RUNTIME_PATH.exists():
            RUNTIME_PATH.unlink()
    except OSError:
        pass


def open_visualizer_window(port: int) -> None:
    """Open the visualizer in a standalone Edge/Chrome app window, or default browser."""
    url = f"http://127.0.0.1:{port}/"
    candidates = [
        Path(r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
        Path(r"C:\Program Files\Microsoft\Edge\Application\msedge.exe"),
        Path(r"C:\Program Files\Google\Chrome\Application\chrome.exe"),
        Path(r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"),
    ]
    for name in ("msedge", "chrome"):
        found = shutil.which(name)
        if found:
            candidates.insert(0, Path(found))

    for exe in candidates:
        if exe.exists():
            try:
                subprocess.Popen(
                    [str(exe), f"--app={url}", "--window-size=1320,860"],
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL,
                )
                return
            except OSError:
                continue

    webbrowser.open(url)


def stop_running_instance() -> bool:
    """Ask a running background tracer instance to shut down and reset its dataset."""
    existing = _read_running_instance()
    if not existing:
        # Also clear stale database if no instance is running
        storage = TraceStorage()
        storage.clear_all()
        storage.close()
        _cleanup_runtime()
        return False

    port = int(existing["port"])
    try:
        req = Request(f"http://127.0.0.1:{port}/api/shutdown", method="POST", data=b"")
        with urlopen(req, timeout=2.0):
            pass
    except (OSError, URLError):
        pass

    deadline = time.time() + 5.0
    while time.time() < deadline:
        if not RUNTIME_PATH.exists():
            return True
        time.sleep(0.1)
    return True


def main() -> int:
    parser = argparse.ArgumentParser(description="Background mouse click & drag heatmap tracker")
    parser.add_argument("--open", action="store_true", help="Open the heatmap visualizer window on start")
    parser.add_argument("--background", action="store_true", help="Run silently in the system tray without opening UI")
    parser.add_argument("--stop", action="store_true", help="Stop the running background tracer and reset dataset")
    parser.add_argument("--no-tray", action="store_true", help="Disable Windows tray icon")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT, help="Preferred localhost HTTP port")
    args = parser.parse_args()

    if args.stop:
        stop_running_instance()
        return 0

    enable_dpi_awareness()

    # Single-instance check: if already running, just open the visualizer if requested and exit
    existing = _read_running_instance()
    if existing:
        if args.open or not args.background:
            open_visualizer_window(int(existing["port"]))
        return 0

    storage = TraceStorage()
    tracer = MouseTracer(storage)
    stop_event = threading.Event()
    tray_ref: SystemTray | None = None

    def request_quit() -> None:
        stop_event.set()

    server = LocalHeatmapServer(
        storage=storage,
        tracer=tracer,
        port=args.port,
        on_tray_refresh=lambda: tray_ref.refresh_tooltip() if tray_ref else None,
        on_quit=request_quit,
    )
    actual_port = server.start()
    _write_runtime(actual_port)
    tracer.start()

    if not args.no_tray and os.name == "nt":
        tray_ref = SystemTray(
            on_open=lambda: open_visualizer_window(actual_port),
            on_toggle_pause=tracer.toggle_paused,
            on_quit=request_quit,
            is_paused=lambda: tracer.paused,
        )
        tray_ref.start()

    if args.open or not args.background:
        threading.Timer(0.25, lambda: open_visualizer_window(actual_port)).start()

    def _sig_handler(_signum: int, _frame: object) -> None:
        stop_event.set()

    signal.signal(signal.SIGINT, _sig_handler)
    signal.signal(signal.SIGTERM, _sig_handler)

    try:
        while not stop_event.is_set():
            stop_event.wait(0.5)
    finally:
        if tray_ref:
            tray_ref.stop()
        tracer.stop()
        server.stop()
        storage.clear_all()
        storage.close()
        _cleanup_runtime()

    return 0


if __name__ == "__main__":
    sys.exit(main())
