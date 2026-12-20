"""Ultra-fast Win32 GDI BitBlt screen capture (~15-30ms on ARM64)."""

from __future__ import annotations

import ctypes
import os
import tempfile
import time
from typing import Any

from PIL import Image
import win32con
import win32gui
import win32ui

from engine import ensure_dpi_awareness

ensure_dpi_awareness()

user32 = ctypes.windll.user32

SM_XVIRTUALSCREEN = 76
SM_YVIRTUALSCREEN = 77
SM_CXVIRTUALSCREEN = 78
SM_CYVIRTUALSCREEN = 79
SM_CXSCREEN = 0
SM_CYSCREEN = 1


def _default_output_path(fmt: str) -> str:
    cap_dir = os.path.join(tempfile.gettempdir(), "cua_captures")
    os.makedirs(cap_dir, exist_ok=True)
    ext = "png" if fmt.lower() == "png" else "jpg"
    ts = int(time.time() * 1000)
    return os.path.join(cap_dir, f"cap_{ts}.{ext}")


def _resolve_capture_rect(
    region: list[int] | tuple[int, int, int, int] | None = None,
    hwnd: int | None = None,
    virtual: bool = False,
) -> tuple[int, int, int, int]:
    """Return (x, y, width, height) in physical screen pixels."""
    if region is not None:
        if len(region) != 4:
            raise ValueError(f"region must be [x, y, w, h], got {region!r}")
        x, y, w, h = (int(region[0]), int(region[1]), int(region[2]), int(region[3]))
        if w <= 0 or h <= 0:
            raise ValueError(f"region width/height must be > 0, got {w}x{h}")
        return x, y, w, h

    if hwnd is not None:
        if not win32gui.IsWindow(hwnd):
            raise ValueError(f"Invalid window handle: {hwnd}")
        left, top, right, bottom = win32gui.GetWindowRect(hwnd)
        w = max(1, right - left)
        h = max(1, bottom - top)
        return left, top, w, h

    if virtual:
        vx = int(user32.GetSystemMetrics(SM_XVIRTUALSCREEN))
        vy = int(user32.GetSystemMetrics(SM_YVIRTUALSCREEN))
        vw = int(user32.GetSystemMetrics(SM_CXVIRTUALSCREEN))
        vh = int(user32.GetSystemMetrics(SM_CYVIRTUALSCREEN))
        return vx, vy, max(1, vw), max(1, vh)

    pw = int(user32.GetSystemMetrics(SM_CXSCREEN))
    ph = int(user32.GetSystemMetrics(SM_CYSCREEN))
    return 0, 0, max(1, pw), max(1, ph)


def capture_screen(
    path: str | None = None,
    region: list[int] | tuple[int, int, int, int] | None = None,
    hwnd: int | None = None,
    virtual: bool = False,
    max_width: int | None = None,
    fmt: str = "jpeg",
    quality: int = 85,
) -> dict[str, Any]:
    """Capture screen/region/window via GDI BitBlt and save as JPEG or PNG.

    Note: Windows with WDA_EXCLUDEFROMCAPTURE (our HUD & overlay) are automatically
    excluded from the desktop DC capture by Windows DWM.
    """
    t0 = time.perf_counter()
    x, y, orig_w, orig_h = _resolve_capture_rect(region=region, hwnd=hwnd, virtual=virtual)

    desktop_hwnd = win32gui.GetDesktopWindow()
    desktop_dc = win32gui.GetWindowDC(desktop_hwnd)
    src_dc = None
    mem_dc = None
    bmp = None

    try:
        src_dc = win32ui.CreateDCFromHandle(desktop_dc)
        mem_dc = src_dc.CreateCompatibleDC()
        bmp = win32ui.CreateBitmap()
        bmp.CreateCompatibleBitmap(src_dc, orig_w, orig_h)
        mem_dc.SelectObject(bmp)

        # SRCCOPY captures DWM-composited desktop (excluding WDA_EXCLUDEFROMCAPTURE windows)
        mem_dc.BitBlt((0, 0), (orig_w, orig_h), src_dc, (x, y), win32con.SRCCOPY)

        bmp_bits = bmp.GetBitmapBits(True)
        img = Image.frombuffer(
            "RGB",
            (orig_w, orig_h),
            bmp_bits,
            "raw",
            "BGRX",
            0,
            1,
        )
    finally:
        if mem_dc is not None:
            try:
                mem_dc.DeleteDC()
            except Exception:
                pass
        if src_dc is not None:
            try:
                src_dc.DeleteDC()
            except Exception:
                pass
        if bmp is not None:
            try:
                win32gui.DeleteObject(bmp.GetHandle())
            except Exception:
                pass
        win32gui.ReleaseDC(desktop_hwnd, desktop_dc)

    out_w, out_h = orig_w, orig_h
    if max_width is not None and max_width > 0 and orig_w > max_width:
        ratio = max_width / float(orig_w)
        out_w = int(max_width)
        out_h = max(1, int(round(orig_h * ratio)))
        img = img.resize((out_w, out_h), Image.Resampling.BILINEAR)

    save_fmt = "PNG" if fmt.lower() == "png" else "JPEG"
    out_path = path or _default_output_path(save_fmt)
    out_dir = os.path.dirname(os.path.abspath(out_path))
    if out_dir:
        os.makedirs(out_dir, exist_ok=True)

    if save_fmt == "JPEG":
        img.save(out_path, format="JPEG", quality=int(quality), optimize=False)
    else:
        img.save(out_path, format="PNG", compress_level=1)

    capture_ms = round((time.perf_counter() - t0) * 1000.0, 2)
    return {
        "path": os.path.abspath(out_path),
        "width": out_w,
        "height": out_h,
        "orig_width": orig_w,
        "orig_height": orig_h,
        "offset_x": x,
        "offset_y": y,
        "scale_x": round(orig_w / float(out_w), 6),
        "scale_y": round(orig_h / float(out_h), 6),
        "capture_ms": capture_ms,
    }
