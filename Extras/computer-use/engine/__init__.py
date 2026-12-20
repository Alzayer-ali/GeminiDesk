"""Native Windows ARM64 high-speed desktop automation engine."""

from __future__ import annotations

import ctypes

__version__ = "3.0.0"

_DPI_INITIALIZED = False


def ensure_dpi_awareness() -> None:
    """Enable Per-Monitor V2 DPI awareness so Win32 coordinates match physical pixels."""
    global _DPI_INITIALIZED
    if _DPI_INITIALIZED:
        return
    try:
        # DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (DPI_AWARENESS_CONTEXT)-4
        user32 = ctypes.windll.user32
        user32.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
        user32.SetProcessDpiAwarenessContext.restype = ctypes.c_bool
        if not user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4)):
            # Fallback to Per-Monitor DPI aware (Win 8.1+)
            try:
                ctypes.windll.shcore.SetProcessDpiAwareness(2)
            except Exception:
                user32.SetProcessDPIAware()
    except Exception:
        try:
            ctypes.windll.user32.SetProcessDPIAware()
        except Exception:
            pass
    _DPI_INITIALIZED = True
