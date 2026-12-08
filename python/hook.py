"""Global Windows low-level mouse hook (WH_MOUSE_LL) capturing clicks, drags, and moves."""

from __future__ import annotations

from collections import deque
import ctypes
from ctypes import wintypes
import json
import math
import os
import threading
import time
from typing import Any

from storage import TraceStorage

WH_KEYBOARD_LL = 13
WH_MOUSE_LL = 14
WM_QUIT = 0x0012
WM_KEYDOWN = 0x0100
WM_SYSKEYDOWN = 0x0104
WM_MOUSEMOVE = 0x0200
WM_MOUSEWHEEL = 0x020A
WM_LBUTTONDOWN = 0x0201
WM_LBUTTONUP = 0x0202
WM_RBUTTONDOWN = 0x0204
WM_RBUTTONUP = 0x0205
WM_MBUTTONDOWN = 0x0207
WM_MBUTTONUP = 0x0208
WM_XBUTTONDOWN = 0x020B
WM_XBUTTONUP = 0x020C

DRAG_DISTANCE_THRESHOLD_PX = 6.0
DRAG_PATH_THRESHOLD_PX = 8.0
DRAG_POINT_STEP_PX = 3.0
MOVE_SAMPLE_STEP_PX = 14.0
MOVE_SAMPLE_INTERVAL_MS = 45
TYPING_WINDOW_MS = 5000
VK_TAB = 0x09
VK_PRIOR = 0x21
VK_NEXT = 0x22
VK_END = 0x23
VK_HOME = 0x24
VK_LEFT = 0x25
VK_UP = 0x26
VK_RIGHT = 0x27
VK_DOWN = 0x28
VK_INSERT = 0x2D
VK_DELETE = 0x2E
_IGNORED_VK = frozenset({0x10, 0x11, 0x12, 0x14, 0x1B, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, VK_TAB, VK_PRIOR, VK_NEXT, VK_END, VK_HOME, VK_LEFT, VK_UP, VK_RIGHT, VK_DOWN, VK_INSERT, VK_DELETE})

def is_ignored_vk(vk_code: int) -> bool:
    return int(vk_code) in _IGNORED_VK


class _POINT(ctypes.Structure):
    _fields_ = [("x", ctypes.c_long), ("y", ctypes.c_long)]


class _MSLLHOOKSTRUCT(ctypes.Structure):
    _fields_ = [
        ("pt", _POINT),
        ("mouseData", wintypes.DWORD),
        ("flags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ctypes.c_size_t),
    ]


class _KBDLLHOOKSTRUCT(ctypes.Structure):
    _fields_ = [
        ("vkCode", wintypes.DWORD),
        ("scanCode", wintypes.DWORD),
        ("flags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ctypes.c_size_t),
    ]


class _ActivePress:
    __slots__ = ("button", "start_x", "start_y", "start_ms", "points", "path_length", "max_disp")

    def __init__(self, button: str, x: int, y: int, ts_ms: int) -> None:
        self.button = button
        self.start_x = x
        self.start_y = y
        self.start_ms = ts_ms
        self.points: list[list[int]] = [[x, y, 0]]
        self.path_length = 0.0
        self.max_disp = 0.0

    def add_move(self, x: int, y: int, ts_ms: int) -> None:
        lx, ly, _ = self.points[-1]
        seg = math.hypot(x - lx, y - ly)
        if seg >= DRAG_POINT_STEP_PX:
            self.points.append([x, y, max(0, ts_ms - self.start_ms)])
            self.path_length += seg
            disp = math.hypot(x - self.start_x, y - self.start_y)
            if disp > self.max_disp:
                self.max_disp = disp


class MouseTracer:
    """Runs a background WH_MOUSE_LL hook and batches events into SQLite."""

    def __init__(self, storage: TraceStorage) -> None:
        self.storage = storage
        self.paused = False
        self._stop_event = threading.Event()
        self._raw_queue: deque[tuple[int, int, int, int, int]] = deque()
        self._queue_lock = threading.Lock()
        self._hook_thread: threading.Thread | None = None
        self._writer_thread: threading.Thread | None = None
        self._hook_thread_id: int = 0
        self._hook_handle: int | None = None
        self._kb_hook_handle: int | None = None
        self._callback_ref: Any = None
        self._kb_callback_ref: Any = None
        self._started_at_ms = int(time.time() * 1000)

        # State managed exclusively on the writer thread
        self._active_presses: dict[str, _ActivePress] = {}
        self._pending_click: dict[str, Any] | None = None
        self._last_move_x: int | None = None
        self._last_move_y: int | None = None
        self._last_move_ms: int = 0

    @property
    def uptime_seconds(self) -> int:
        return max(0, int((time.time() * 1000 - self._started_at_ms) / 1000))

    def set_paused(self, paused: bool) -> bool:
        self.paused = bool(paused)
        if self.paused:
            self._active_presses.clear()
            self._pending_click = None
        return self.paused

    def toggle_paused(self) -> bool:
        return self.set_paused(not self.paused)

    def start(self) -> None:
        if self._hook_thread and self._hook_thread.is_alive():
            return
        self._stop_event.clear()
        self._writer_thread = threading.Thread(target=self._writer_loop, name="MouseTraceWriter", daemon=True)
        self._writer_thread.start()
        if os.name == "nt":
            self._hook_thread = threading.Thread(target=self._hook_loop, name="MouseTraceHook", daemon=True)
            self._hook_thread.start()

    def stop(self) -> None:
        self._stop_event.set()
        if os.name == "nt" and self._hook_thread_id:
            try:
                ctypes.windll.user32.PostThreadMessageW(self._hook_thread_id, WM_QUIT, 0, 0)
            except Exception:
                pass
        if self._hook_thread and self._hook_thread.is_alive():
            self._hook_thread.join(timeout=2.0)
        if self._writer_thread and self._writer_thread.is_alive():
            self._writer_thread.join(timeout=2.0)

    def _hook_loop(self) -> None:
        user32 = ctypes.windll.user32
        kernel32 = ctypes.windll.kernel32
        self._hook_thread_id = int(kernel32.GetCurrentThreadId())

        HOOKPROC = ctypes.WINFUNCTYPE(ctypes.c_ssize_t, ctypes.c_int, wintypes.WPARAM, wintypes.LPARAM)
        user32.CallNextHookEx.argtypes = [wintypes.HHOOK, ctypes.c_int, wintypes.WPARAM, wintypes.LPARAM]
        user32.CallNextHookEx.restype = ctypes.c_ssize_t
        user32.SetWindowsHookExW.argtypes = [ctypes.c_int, HOOKPROC, wintypes.HINSTANCE, wintypes.DWORD]
        user32.SetWindowsHookExW.restype = wintypes.HHOOK

        def _low_level_proc(nCode: int, wParam: int, lParam: int) -> int:
            if nCode >= 0 and not self.paused and lParam:
                info = ctypes.cast(lParam, ctypes.POINTER(_MSLLHOOKSTRUCT)).contents
                ts_ms = int(time.time() * 1000)
                with self._queue_lock:
                    self._raw_queue.append((int(wParam), int(info.pt.x), int(info.pt.y), int(info.mouseData), ts_ms))
            return int(user32.CallNextHookEx(self._hook_handle, nCode, wParam, lParam))

        def _low_level_kb_proc(nCode: int, wParam: int, lParam: int) -> int:
            if nCode >= 0 and not self.paused and lParam and wParam in (WM_KEYDOWN, WM_SYSKEYDOWN):
                kb = ctypes.cast(lParam, ctypes.POINTER(_KBDLLHOOKSTRUCT)).contents
                if not is_ignored_vk(int(kb.vkCode)):
                    ts_ms = int(time.time() * 1000)
                    with self._queue_lock:
                        self._raw_queue.append((int(wParam), 0, 0, 0, ts_ms))
            return int(user32.CallNextHookEx(self._kb_hook_handle, nCode, wParam, lParam))

        self._callback_ref = HOOKPROC(_low_level_proc)
        self._kb_callback_ref = HOOKPROC(_low_level_kb_proc)
        self._hook_handle = user32.SetWindowsHookExW(WH_MOUSE_LL, self._callback_ref, None, 0)
        self._kb_hook_handle = user32.SetWindowsHookExW(WH_KEYBOARD_LL, self._kb_callback_ref, None, 0)
        if not self._hook_handle:
            if self._kb_hook_handle:
                user32.UnhookWindowsHookEx(self._kb_hook_handle)
                self._kb_hook_handle = None
            return

        msg = wintypes.MSG()
        try:
            while not self._stop_event.is_set():
                res = user32.GetMessageW(ctypes.byref(msg), None, 0, 0)
                if res <= 0:
                    break
                user32.TranslateMessage(ctypes.byref(msg))
                user32.DispatchMessageW(ctypes.byref(msg))
        finally:
            if self._hook_handle:
                user32.UnhookWindowsHookEx(self._hook_handle)
                self._hook_handle = None
            if self._kb_hook_handle:
                user32.UnhookWindowsHookEx(self._kb_hook_handle)
                self._kb_hook_handle = None

    def _writer_loop(self) -> None:
        while not self._stop_event.is_set():
            self._flush_once()
            time.sleep(0.25)
        self._flush_once()

    def _flush_once(self) -> None:
        batch: list[tuple[int, int, int, int, int]] = []
        with self._queue_lock:
            while self._raw_queue:
                batch.append(self._raw_queue.popleft())
        if not batch:
            return

        clicks: list[list[Any]] = []
        drags: list[tuple[int, int, str, int, int, int, int, float, float, str]] = []
        moves: list[tuple[int, int, int]] = []
        wheels: list[tuple[int, int, int, int]] = []
        pending_db_updates: dict[int, tuple[int, int]] = {}
        new_click_batches: list[tuple[int, dict[str, Any]]] = []

        for msg_id, x, y, mouse_data, ts_ms in batch:
            if msg_id in (WM_KEYDOWN, WM_SYSKEYDOWN):
                pc = self._pending_click
                if pc is not None:
                    since_click = ts_ms - pc["ts_ms"]
                    within_initial = 0 <= since_click <= TYPING_WINDOW_MS
                    continuing = pc["is_typing"] and (ts_ms - pc["last_key_ms"]) <= TYPING_WINDOW_MS
                    if within_initial or continuing:
                        if not pc["is_typing"]:
                            pc["is_typing"] = True
                            pc["first_delay"] = max(0, int(since_click))
                        pc["key_count"] += 1
                        pc["last_key_ms"] = ts_ms
                        if pc["batch_idx"] is not None:
                            row = clicks[pc["batch_idx"]]
                            row[5] = 1
                            row[6] = pc["key_count"]
                            row[7] = pc["first_delay"]
                        elif pc["db_id"] is not None:
                            pending_db_updates[pc["db_id"]] = (pc["key_count"], pc["first_delay"])
                    else:
                        self._pending_click = None
                continue

            if msg_id == WM_MOUSEWHEEL:
                delta = ctypes.c_short((mouse_data >> 16) & 0xFFFF).value
                wheels.append((ts_ms, x, y, delta))
                continue

            if msg_id == WM_MOUSEMOVE:
                if self._active_presses:
                    for press in self._active_presses.values():
                        press.add_move(x, y, ts_ms)
                else:
                    if self._last_move_x is None or self._last_move_y is None:
                        moves.append((ts_ms, x, y))
                        self._last_move_x, self._last_move_y, self._last_move_ms = x, y, ts_ms
                    else:
                        dist = math.hypot(x - self._last_move_x, y - self._last_move_y)
                        dt = ts_ms - self._last_move_ms
                        if dist >= MOVE_SAMPLE_STEP_PX or (dt >= MOVE_SAMPLE_INTERVAL_MS and dist >= 3.0):
                            moves.append((ts_ms, x, y))
                            self._last_move_x, self._last_move_y, self._last_move_ms = x, y, ts_ms
                continue

            btn = self._button_for_message(msg_id, mouse_data)
            if not btn:
                continue

            if msg_id in (WM_LBUTTONDOWN, WM_RBUTTONDOWN, WM_MBUTTONDOWN, WM_XBUTTONDOWN):
                self._active_presses[btn] = _ActivePress(btn, x, y, ts_ms)
                self._pending_click = None
            elif msg_id in (WM_LBUTTONUP, WM_RBUTTONUP, WM_MBUTTONUP, WM_XBUTTONUP):
                press = self._active_presses.pop(btn, None)
                if press is None:
                    idx = len(clicks)
                    clicks.append([ts_ms, btn, x, y, 0, 0, 0, 0])
                    pc = {"batch_idx": idx, "db_id": None, "ts_ms": ts_ms, "is_typing": False, "key_count": 0, "first_delay": 0, "last_key_ms": 0}
                    self._pending_click = pc
                    new_click_batches.append((idx, pc))
                    continue

                lx, ly, _ = press.points[-1]
                final_seg = math.hypot(x - lx, y - ly)
                if final_seg > 0.5:
                    press.points.append([x, y, max(0, ts_ms - press.start_ms)])
                    press.path_length += final_seg

                direct_dist = math.hypot(x - press.start_x, y - press.start_y)
                max_disp = max(press.max_disp, direct_dist)

                if max_disp >= DRAG_DISTANCE_THRESHOLD_PX or press.path_length >= DRAG_PATH_THRESHOLD_PX:
                    drags.append(
                        (
                            press.start_ms,
                            ts_ms,
                            btn,
                            press.start_x,
                            press.start_y,
                            x,
                            y,
                            direct_dist,
                            press.path_length,
                            json.dumps(press.points, separators=(",", ":")),
                        )
                    )
                    self._pending_click = None
                else:
                    duration = max(0, ts_ms - press.start_ms)
                    idx = len(clicks)
                    clicks.append([press.start_ms, btn, press.start_x, press.start_y, duration, 0, 0, 0])
                    pc = {"batch_idx": idx, "db_id": None, "ts_ms": press.start_ms, "is_typing": False, "key_count": 0, "first_delay": 0, "last_key_ms": 0}
                    self._pending_click = pc
                    new_click_batches.append((idx, pc))

        for db_id, (k_cnt, d_ms) in pending_db_updates.items():
            self.storage.update_click_typing(db_id, k_cnt, d_ms)

        if clicks or drags or moves or wheels:
            inserted_ids = self.storage.insert_batch([tuple(c) for c in clicks], drags, moves, wheels)
            for idx, pc in new_click_batches:
                if idx < len(inserted_ids):
                    pc["db_id"] = inserted_ids[idx]
                    pc["batch_idx"] = None

    @staticmethod
    def _button_for_message(msg_id: int, mouse_data: int) -> str | None:
        if msg_id in (WM_LBUTTONDOWN, WM_LBUTTONUP):
            return "left"
        if msg_id in (WM_RBUTTONDOWN, WM_RBUTTONUP):
            return "right"
        if msg_id in (WM_MBUTTONDOWN, WM_MBUTTONUP):
            return "middle"
        if msg_id in (WM_XBUTTONDOWN, WM_XBUTTONUP):
            xbutton = (mouse_data >> 16) & 0xFFFF
            return "x1" if xbutton == 1 else "x2"
        return None
