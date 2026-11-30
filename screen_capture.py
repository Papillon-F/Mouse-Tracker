"""On-demand Windows virtual-screen PNG capture using pure Win32 GDI + stdlib zlib."""

from __future__ import annotations

import ctypes
from ctypes import wintypes
import os
import struct
import zlib

from config import get_virtual_bounds

SM_XVIRTUALSCREEN = 76
SM_YVIRTUALSCREEN = 77
SM_CXVIRTUALSCREEN = 78
SM_CYVIRTUALSCREEN = 79
SRCCOPY = 0x00CC0020
DIB_RGB_COLORS = 0


class _BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wintypes.DWORD),
        ("biWidth", ctypes.c_long),
        ("biHeight", ctypes.c_long),
        ("biPlanes", wintypes.WORD),
        ("biBitCount", wintypes.WORD),
        ("biCompression", wintypes.DWORD),
        ("biSizeImage", wintypes.DWORD),
        ("biXPelsPerMeter", ctypes.c_long),
        ("biYPelsPerMeter", ctypes.c_long),
        ("biClrUsed", wintypes.DWORD),
        ("biClrImportant", wintypes.DWORD),
    ]


class _BITMAPINFO(ctypes.Structure):
    _fields_ = [
        ("bmiHeader", _BITMAPINFOHEADER),
        ("bmiColors", wintypes.DWORD * 3),
    ]


def _png_chunk(tag: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(tag + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)


def _encode_png_rgb(width: int, height: int, rgb_bytes: bytes) -> bytes:
    stride = width * 3
    # Build scanlines with filter type 0 (None) per row
    raw = bytearray((stride + 1) * height)
    mv_src = memoryview(rgb_bytes)
    pos = 0
    for y in range(height):
        raw[pos] = 0
        row_start = y * stride
        raw[pos + 1 : pos + 1 + stride] = mv_src[row_start : row_start + stride]
        pos += stride + 1

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    idat = zlib.compress(bytes(raw), level=1)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", idat)
        + _png_chunk(b"IEND", b"")
    )


def capture_virtual_screen_png() -> bytes | None:
    """Capture the current virtual desktop as PNG bytes, or None on failure."""
    if os.name != "nt":
        return None

    user32 = ctypes.windll.user32
    gdi32 = ctypes.windll.gdi32

    bounds = get_virtual_bounds()
    vx = int(user32.GetSystemMetrics(SM_XVIRTUALSCREEN)) or bounds["x"]
    vy = int(user32.GetSystemMetrics(SM_YVIRTUALSCREEN)) or bounds["y"]
    vw = int(user32.GetSystemMetrics(SM_CXVIRTUALSCREEN)) or bounds["width"]
    vh = int(user32.GetSystemMetrics(SM_CYVIRTUALSCREEN)) or bounds["height"]

    if vw <= 0 or vh <= 0:
        return None

    hdc_screen = user32.GetDC(None)
    if not hdc_screen:
        return None
    hdc_mem = gdi32.CreateCompatibleDC(hdc_screen)
    hbmp = gdi32.CreateCompatibleBitmap(hdc_screen, vw, vh)
    old_obj = gdi32.SelectObject(hdc_mem, hbmp)

    try:
        ok = gdi32.BitBlt(hdc_mem, 0, 0, vw, vh, hdc_screen, vx, vy, SRCCOPY)
        if not ok:
            return None

        bmi = _BITMAPINFO()
        bmi.bmiHeader.biSize = ctypes.sizeof(_BITMAPINFOHEADER)
        bmi.bmiHeader.biWidth = vw
        bmi.bmiHeader.biHeight = -vh  # top-down DIB
        bmi.bmiHeader.biPlanes = 1
        bmi.bmiHeader.biBitCount = 32
        bmi.bmiHeader.biCompression = 0  # BI_RGB

        buf_size = vw * vh * 4
        bgra = (ctypes.c_ubyte * buf_size)()
        lines = gdi32.GetDIBits(hdc_mem, hbmp, 0, vh, ctypes.byref(bgra), ctypes.byref(bmi), DIB_RGB_COLORS)
        if lines != vh:
            return None

        bgra_bytes = bytes(bgra)
        rgb = bytearray(vw * vh * 3)
        rgb[0::3] = bgra_bytes[2::4]
        rgb[1::3] = bgra_bytes[1::4]
        rgb[2::3] = bgra_bytes[0::4]
        return _encode_png_rgb(vw, vh, bytes(rgb))
    finally:
        gdi32.SelectObject(hdc_mem, old_obj)
        gdi32.DeleteObject(hbmp)
        gdi32.DeleteDC(hdc_mem)
        user32.ReleaseDC(None, hdc_screen)
