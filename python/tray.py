"""Pure Win32 system tray icon (Shell_NotifyIconW) with custom generated heatmap icon."""

from __future__ import annotations

import ctypes
from ctypes import wintypes
import math
import os
from pathlib import Path
import struct
import threading
from typing import Callable

from config import DATA_DIR, ensure_data_dir

WM_NULL = 0x0000
WM_DESTROY = 0x0002
WM_CLOSE = 0x0010
WM_COMMAND = 0x0111
WM_LBUTTONUP = 0x0202
WM_LBUTTONDBLCLK = 0x0203
WM_RBUTTONUP = 0x0205
WM_APP = 0x8000
WM_TRAY = WM_APP + 1

NIM_ADD = 0x00000000
NIM_MODIFY = 0x00000001
NIM_DELETE = 0x00000002
NIF_MESSAGE = 0x00000001
NIF_ICON = 0x00000002
NIF_TIP = 0x00000004

IMAGE_ICON = 1
LR_LOADFROMFILE = 0x00000010
LR_DEFAULTSIZE = 0x00000040

MF_STRING = 0x00000000
MF_SEPARATOR = 0x00000800
TPM_RIGHTALIGN = 0x0008
TPM_BOTTOMALIGN = 0x0020

ID_MENU_OPEN = 1001
ID_MENU_TOGGLE_PAUSE = 1002
ID_MENU_QUIT = 1003


def _build_heatmap_ico(size: int = 32) -> bytes:
    """Generate a crisp 32x32 RGBA Windows .ico icon depicting a glowing heatmap spot."""
    pixels = bytearray(size * size * 4)  # BGRA bottom-up
    cx = (size - 1) / 2.0
    cy = (size - 1) / 2.0
    radius = size * 0.47

    for row in range(size):
        y = size - 1 - row  # BMP inside ICO is bottom-up
        for col in range(size):
            dx = col - cx
            dy = y - cy
            dist = math.hypot(dx, dy)
            idx = (row * size + col) * 4

            if dist > radius:
                pixels[idx : idx + 4] = b"\x00\x00\x00\x00"
                continue

            # Dark rounded badge edge + glowing thermal core
            t = max(0.0, 1.0 - (dist / radius))
            if t < 0.22:
                r, g, b = 18, 22, 34
            elif t < 0.5:
                k = (t - 0.22) / 0.28
                r = int(28 + k * 195)
                g = int(20 + k * 45)
                b = int(95 - k * 50)
            elif t < 0.78:
                k = (t - 0.5) / 0.28
                r = int(223 + k * 32)
                g = int(65 + k * 150)
                b = int(45 - k * 25)
            else:
                k = (t - 0.78) / 0.22
                r = 255
                g = int(215 + k * 40)
                b = int(20 + k * 190)

            alpha = 255 if dist <= radius - 1.0 else int(max(0.0, (radius - dist)) * 255)
            pixels[idx] = b
            pixels[idx + 1] = g
            pixels[idx + 2] = r
            pixels[idx + 3] = alpha

    and_mask_stride = ((size + 31) // 32) * 4
    and_mask = bytes(and_mask_stride * size)
    dib_header = struct.pack("<IIIHHIIIIII", 40, size, size * 2, 1, 32, 0, len(pixels) + len(and_mask), 0, 0, 0, 0)
    image_data = dib_header + bytes(pixels) + and_mask
    icon_dir = struct.pack("<HHH", 0, 1, 1)
    dir_entry = struct.pack("<BBBBHHII", size, size, 0, 0, 1, 32, len(image_data), 6 + 16)
    return icon_dir + dir_entry + image_data


def ensure_tray_icon_file() -> Path:
    repo_ico = Path(__file__).resolve().parent.parent / "assets" / "tray_icon.ico"
    if repo_ico.exists():
        return repo_ico
    ensure_data_dir()
    ico_path = DATA_DIR / "tray_icon.ico"
    if not ico_path.exists():
        ico_path.write_bytes(_build_heatmap_ico(32))
    return ico_path


class _GUID(ctypes.Structure):
    _fields_ = [
        ("Data1", wintypes.DWORD),
        ("Data2", wintypes.WORD),
        ("Data3", wintypes.WORD),
        ("Data4", wintypes.BYTE * 8),
    ]


class _NOTIFYICONDATAW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("hWnd", wintypes.HWND),
        ("uID", wintypes.UINT),
        ("uFlags", wintypes.UINT),
        ("uCallbackMessage", wintypes.UINT),
        ("hIcon", wintypes.HICON),
        ("szTip", wintypes.WCHAR * 128),
        ("dwState", wintypes.DWORD),
        ("dwStateMask", wintypes.DWORD),
        ("szInfo", wintypes.WCHAR * 256),
        ("uVersion", wintypes.UINT),
        ("szInfoTitle", wintypes.WCHAR * 64),
        ("dwInfoFlags", wintypes.DWORD),
        ("guidItem", _GUID),
        ("hBalloonIcon", wintypes.HICON),
    ]


WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_ssize_t, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)


class _WNDCLASSEXW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.UINT),
        ("style", wintypes.UINT),
        ("lpfnWndProc", WNDPROC),
        ("cbClsExtra", ctypes.c_int),
        ("cbWndExtra", ctypes.c_int),
        ("hInstance", wintypes.HINSTANCE),
        ("hIcon", wintypes.HICON),
        ("hCursor", wintypes.HANDLE),
        ("hbrBackground", wintypes.HBRUSH),
        ("lpszMenuName", wintypes.LPCWSTR),
        ("lpszClassName", wintypes.LPCWSTR),
        ("hIconSm", wintypes.HICON),
    ]


class SystemTray:
    """Manages a lightweight Windows notification-area icon on a dedicated thread."""

    def __init__(
        self,
        on_open: Callable[[], None],
        on_toggle_pause: Callable[[], bool],
        on_quit: Callable[[], None],
        is_paused: Callable[[], bool],
    ) -> None:
        self.on_open = on_open
        self.on_toggle_pause = on_toggle_pause
        self.on_quit = on_quit
        self.is_paused = is_paused
        self._thread: threading.Thread | None = None
        self._hwnd: int | None = None
        self._hicon: int | None = None
        self._wndproc_ref: WNDPROC | None = None

    def start(self) -> None:
        if os.name != "nt":
            return
        if self._thread and self._thread.is_alive():
            return
        self._thread = threading.Thread(target=self._run, name="MouseTrayThread", daemon=True)
        self._thread.start()

    def stop(self) -> None:
        if os.name != "nt" or not self._hwnd:
            return
        try:
            ctypes.windll.user32.PostMessageW(self._hwnd, WM_CLOSE, 0, 0)
        except Exception:
            pass

    def refresh_tooltip(self) -> None:
        if os.name != "nt" or not self._hwnd:
            return
        nid = _NOTIFYICONDATAW()
        nid.cbSize = ctypes.sizeof(_NOTIFYICONDATAW)
        nid.hWnd = self._hwnd
        nid.uID = 1
        nid.uFlags = NIF_TIP
        state = "Paused" if self.is_paused() else "Tracing Active"
        nid.szTip = f"Mouse Heatmap ({state}) — Double-click to open"[:127]
        ctypes.windll.shell32.Shell_NotifyIconW(NIM_MODIFY, ctypes.byref(nid))

    def _run(self) -> None:
        user32 = ctypes.windll.user32
        kernel32 = ctypes.windll.kernel32
        shell32 = ctypes.windll.shell32

        user32.DefWindowProcW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        user32.DefWindowProcW.restype = ctypes.c_ssize_t

        hinst = kernel32.GetModuleHandleW(None)
        class_name = "MouseHeatmapTrayWndClass"
        ico_path = str(ensure_tray_icon_file())
        self._hicon = user32.LoadImageW(None, ico_path, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE)

        def _wnd_proc(hwnd: int, msg: int, wparam: int, lparam: int) -> int:
            if msg == WM_TRAY:
                if lparam in (WM_LBUTTONDBLCLK, WM_LBUTTONUP):
                    self.on_open()
                elif lparam == WM_RBUTTONUP:
                    self._show_menu(hwnd)
                return 0
            if msg == WM_COMMAND:
                cmd = wparam & 0xFFFF
                if cmd == ID_MENU_OPEN:
                    self.on_open()
                elif cmd == ID_MENU_TOGGLE_PAUSE:
                    self.on_toggle_pause()
                    self.refresh_tooltip()
                elif cmd == ID_MENU_QUIT:
                    user32.PostMessageW(hwnd, WM_CLOSE, 0, 0)
                    self.on_quit()
                return 0
            if msg == WM_CLOSE:
                self._remove_icon(hwnd)
                user32.DestroyWindow(hwnd)
                return 0
            if msg == WM_DESTROY:
                user32.PostQuitMessage(0)
                return 0
            return int(user32.DefWindowProcW(hwnd, msg, wparam, lparam))

        self._wndproc_ref = WNDPROC(_wnd_proc)
        wc = _WNDCLASSEXW()
        wc.cbSize = ctypes.sizeof(_WNDCLASSEXW)
        wc.lpfnWndProc = self._wndproc_ref
        wc.hInstance = hinst
        wc.lpszClassName = class_name
        user32.RegisterClassExW(ctypes.byref(wc))

        self._hwnd = user32.CreateWindowExW(0, class_name, "MouseHeatmapTray", 0, 0, 0, 0, 0, None, None, hinst, None)
        if not self._hwnd:
            return

        nid = _NOTIFYICONDATAW()
        nid.cbSize = ctypes.sizeof(_NOTIFYICONDATAW)
        nid.hWnd = self._hwnd
        nid.uID = 1
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP
        nid.uCallbackMessage = WM_TRAY
        nid.hIcon = self._hicon
        nid.szTip = "Mouse Heatmap (Tracing Active) — Double-click to open"
        shell32.Shell_NotifyIconW(NIM_ADD, ctypes.byref(nid))

        msg = wintypes.MSG()
        while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            user32.TranslateMessage(ctypes.byref(msg))
            user32.DispatchMessageW(ctypes.byref(msg))

        if self._hicon:
            user32.DestroyIcon(self._hicon)
            self._hicon = None

    def _remove_icon(self, hwnd: int) -> None:
        nid = _NOTIFYICONDATAW()
        nid.cbSize = ctypes.sizeof(_NOTIFYICONDATAW)
        nid.hWnd = hwnd
        nid.uID = 1
        ctypes.windll.shell32.Shell_NotifyIconW(NIM_DELETE, ctypes.byref(nid))

    def _show_menu(self, hwnd: int) -> None:
        user32 = ctypes.windll.user32
        hmenu = user32.CreatePopupMenu()
        pause_label = "Resume Background Tracing" if self.is_paused() else "Pause Background Tracing"
        user32.AppendMenuW(hmenu, MF_STRING, ID_MENU_OPEN, "Open Heatmap Visualizer")
        user32.AppendMenuW(hmenu, MF_STRING, ID_MENU_TOGGLE_PAUSE, pause_label)
        user32.AppendMenuW(hmenu, MF_SEPARATOR, 0, None)
        user32.AppendMenuW(hmenu, MF_STRING, ID_MENU_QUIT, "Quit & Reset Dataset")

        pt = wintypes.POINT()
        user32.GetCursorPos(ctypes.byref(pt))
        user32.SetForegroundWindow(hwnd)
        user32.TrackPopupMenu(hmenu, TPM_RIGHTALIGN | TPM_BOTTOMALIGN, pt.x, pt.y, 0, hwnd, None)
        user32.PostMessageW(hwnd, WM_NULL, 0, 0)
        user32.DestroyMenu(hmenu)
