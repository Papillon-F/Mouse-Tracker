"""Local HTTP server providing the heatmap visualization UI and mouse-trace API."""

from __future__ import annotations

from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import mimetypes
from pathlib import Path
import threading
import time
from typing import Any, Callable
from urllib.parse import parse_qs, unquote, urlparse

from config import WEB_DIR, get_monitors, get_virtual_bounds
from hook import MouseTracer
from screen_capture import capture_virtual_screen_png
from storage import TraceStorage


def _resolve_static_file(web_dir: Path, request_path: str) -> Path | None:
    try:
        root = web_dir.resolve()
        rel_url = unquote(urlparse(request_path).path, errors="strict")
        if "\x00" in rel_url:
            return None
        rel = rel_url.lstrip("/\\")
        candidate = (root / rel).resolve()
        candidate.relative_to(root)
        return candidate if candidate.is_file() else None
    except (OSError, RuntimeError, UnicodeError, ValueError):
        return None


def _parse_range_since_ms(range_name: str) -> int | None:
    now_ms = int(time.time() * 1000)
    mapping = {
        "15m": 15 * 60 * 1000,
        "1h": 60 * 60 * 1000,
        "6h": 6 * 60 * 60 * 1000,
        "24h": 24 * 60 * 60 * 1000,
        "7d": 7 * 24 * 60 * 60 * 1000,
    }
    if range_name in mapping:
        return now_ms - mapping[range_name]
    if range_name == "today":
        lt = time.localtime()
        midnight = time.mktime((lt.tm_year, lt.tm_mon, lt.tm_mday, 0, 0, 0, 0, 0, -1))
        return int(midnight * 1000)
    return None


class LocalHeatmapServer:
    """Serves static frontend assets and JSON API endpoints on 127.0.0.1."""

    def __init__(
        self,
        storage: TraceStorage,
        tracer: MouseTracer,
        port: int,
        on_tray_refresh: Callable[[], None] | None = None,
        on_quit: Callable[[], None] | None = None,
    ) -> None:
        self.storage = storage
        self.tracer = tracer
        self.port = port
        self.on_tray_refresh = on_tray_refresh
        self.on_quit = on_quit
        self._httpd: ThreadingHTTPServer | None = None
        self._thread: threading.Thread | None = None

    def start(self) -> int:
        app_ref = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, format: str, *args: Any) -> None:
                return

            def _send_json(self, payload: Any, status: int = HTTPStatus.OK) -> None:
                body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
                self.send_response(status)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Cache-Control", "no-store")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def _send_bytes(self, data: bytes, content_type: str, extra_headers: dict[str, str] | None = None) -> None:
                self.send_response(HTTPStatus.OK)
                self.send_header("Content-Type", content_type)
                self.send_header("Cache-Control", "no-store")
                if extra_headers:
                    for k, v in extra_headers.items():
                        self.send_header(k, v)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def do_GET(self) -> None:
                parsed = urlparse(self.path)
                path = parsed.path

                if path == "/api/status":
                    counts = app_ref.storage.get_counts()
                    self._send_json(
                        {
                            "ok": True,
                            "paused": app_ref.tracer.paused,
                            "uptimeSeconds": app_ref.tracer.uptime_seconds,
                            "port": app_ref.port,
                            "counts": counts,
                        }
                    )
                    return

                if path == "/api/monitors":
                    monitors = get_monitors()
                    bounds = get_virtual_bounds(monitors)
                    self._send_json({"monitors": monitors, "bounds": bounds})
                    return

                if path == "/api/data":
                    qs = parse_qs(parsed.query)
                    range_name = qs.get("range", ["24h"])[0]
                    button = qs.get("button", ["all"])[0]
                    include_moves = qs.get("include_moves", ["0"])[0] in ("1", "true", "yes")

                    since_ms = _parse_range_since_ms(range_name)
                    if "since_ms" in qs and qs["since_ms"][0].isdigit():
                        since_ms = int(qs["since_ms"][0])
                    until_ms = int(qs["until_ms"][0]) if ("until_ms" in qs and qs["until_ms"][0].isdigit()) else None

                    data = app_ref.storage.query_events(
                        since_ms=since_ms,
                        until_ms=until_ms,
                        button=button,
                        include_moves=include_moves,
                    )
                    monitors = get_monitors()
                    data["monitors"] = monitors
                    data["bounds"] = get_virtual_bounds(monitors)
                    self._send_json(data)
                    return

                if path == "/api/export":
                    exported = app_ref.storage.export_all()
                    monitors = get_monitors()
                    exported["monitors"] = monitors
                    exported["bounds"] = get_virtual_bounds(monitors)
                    raw = json.dumps(exported, indent=2).encode("utf-8")
                    self._send_bytes(
                        raw,
                        "application/json; charset=utf-8",
                        {"Content-Disposition": 'attachment; filename="mouse-trace-export.json"'},
                    )
                    return

                if path == "/api/backdrop.png":
                    png = capture_virtual_screen_png()
                    if not png:
                        self._send_json({"error": "Screen capture unavailable"}, status=HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    self._send_bytes(png, "image/png")
                    return

                # Static files from web/
                request_path = "/index.html" if path == "/" else path
                target = _resolve_static_file(WEB_DIR, request_path)
                if target is None:
                    self.send_error(HTTPStatus.NOT_FOUND, "Not Found")
                    return
                ctype, _ = mimetypes.guess_type(str(target))
                self._send_bytes(target.read_bytes(), ctype or "application/octet-stream")

            def do_POST(self) -> None:
                parsed = urlparse(self.path)
                path = parsed.path

                if path == "/api/toggle-pause":
                    paused = app_ref.tracer.toggle_paused()
                    if app_ref.on_tray_refresh:
                        app_ref.on_tray_refresh()
                    self._send_json({"ok": True, "paused": paused})
                    return

                if path == "/api/clear":
                    app_ref.storage.clear_all()
                    self._send_json({"ok": True})
                    return

                if path == "/api/shutdown":
                    self._send_json({"ok": True, "stopping": True, "willResetDataset": True})
                    if app_ref.on_quit:
                        threading.Timer(0.15, app_ref.on_quit).start()
                    return

                self.send_error(HTTPStatus.NOT_FOUND, "Not Found")

        try:
            self._httpd = ThreadingHTTPServer(("127.0.0.1", self.port), Handler)
        except OSError:
            self._httpd = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.port = int(self._httpd.server_address[1])
        self._thread = threading.Thread(target=self._httpd.serve_forever, name="MouseHeatmapHTTP", daemon=True)
        self._thread.start()
        return self.port

    def stop(self) -> None:
        if self._httpd:
            self._httpd.shutdown()
            self._httpd.server_close()
            self._httpd = None
