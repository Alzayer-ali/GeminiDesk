"""Native Windows ARM64 Win32 helpers for zero-focus HUD, click-through overlay,
screenshot exclusion (WDA_EXCLUDEFROMCAPTURE), singleton mutex, and global hotkeys.
"""

from __future__ import annotations

import ctypes
from ctypes import wintypes
import platform
from typing import Callable

from PyQt6.QtCore import QAbstractNativeEventFilter

user32 = ctypes.windll.user32
kernel32 = ctypes.windll.kernel32
gdi32 = ctypes.windll.gdi32
dwmapi = ctypes.windll.dwmapi

# Window composition (Windows 10/11 Acrylic frosted glass blur)
WCA_ACCENT_POLICY = 19
ACCENT_DISABLED = 0
ACCENT_ENABLE_BLURBEHIND = 3
ACCENT_ENABLE_ACRYLICBLURBEHIND = 4

# DWM rounded corners (Windows 11)
DWMWA_WINDOW_CORNER_PREFERENCE = 33
DWMWCP_ROUND = 2


class ACCENT_POLICY(ctypes.Structure):
    _fields_ = [
        ("AccentState", ctypes.c_int),
        ("AccentFlags", ctypes.c_int),
        ("GradientColor", ctypes.c_uint32),
        ("AnimationId", ctypes.c_int),
    ]


class WINDOWCOMPOSITIONATTRIBDATA(ctypes.Structure):
    _fields_ = [
        ("Attribute", ctypes.c_int),
        ("Data", ctypes.c_void_p),
        ("SizeOfData", ctypes.c_size_t),
    ]

# Window styles
GWL_EXSTYLE = -20
WS_EX_TOPMOST = 0x00000008
WS_EX_TRANSPARENT = 0x00000020
WS_EX_TOOLWINDOW = 0x00000080
WS_EX_LAYERED = 0x00080000
WS_EX_NOACTIVATE = 0x08000000

# SetWindowPos flags
HWND_TOPMOST = -1
SWP_NOSIZE = 0x0001
SWP_NOMOVE = 0x0002
SWP_NOACTIVATE = 0x0010
SWP_FRAMECHANGED = 0x0020

# Display affinity (Windows 10 2004+ / Windows 11)
WDA_NONE = 0x00000000
WDA_EXCLUDEFROMCAPTURE = 0x00000011

# Mouse activation messages
WM_MOUSEACTIVATE = 0x0021
MA_NOACTIVATE = 3

# Hotkey messages & modifiers
WM_HOTKEY = 0x0312
MOD_CONTROL = 0x0002
MOD_SHIFT = 0x0004
MOD_NOREPEAT = 0x4000
VK_ESCAPE = 0x1B
VK_X = 0x58

HOTKEY_ID_SHIFT_ESC = 9101
HOTKEY_ID_CTRL_SHIFT_X = 9102

# Mutex
ERROR_ALREADY_EXISTS = 183

# DPI Awareness
DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = ctypes.c_void_p(-4)

# Configure prototypes safely for 64-bit ARM64 handles
user32.GetWindowLongPtrW.argtypes = [wintypes.HWND, ctypes.c_int]
user32.GetWindowLongPtrW.restype = ctypes.c_ssize_t
user32.SetWindowLongPtrW.argtypes = [wintypes.HWND, ctypes.c_int, ctypes.c_ssize_t]
user32.SetWindowLongPtrW.restype = ctypes.c_ssize_t
user32.SetWindowDisplayAffinity.argtypes = [wintypes.HWND, wintypes.DWORD]
user32.SetWindowDisplayAffinity.restype = wintypes.BOOL
user32.SetWindowPos.argtypes = [
    wintypes.HWND,
    wintypes.HWND,
    ctypes.c_int,
    ctypes.c_int,
    ctypes.c_int,
    ctypes.c_int,
    wintypes.UINT,
]
user32.SetWindowPos.restype = wintypes.BOOL
user32.RegisterHotKey.argtypes = [wintypes.HWND, ctypes.c_int, wintypes.UINT, wintypes.UINT]
user32.RegisterHotKey.restype = wintypes.BOOL
user32.UnregisterHotKey.argtypes = [wintypes.HWND, ctypes.c_int]
user32.UnregisterHotKey.restype = wintypes.BOOL
gdi32.CreateRoundRectRgn.argtypes = [
    ctypes.c_int,
    ctypes.c_int,
    ctypes.c_int,
    ctypes.c_int,
    ctypes.c_int,
    ctypes.c_int,
]
gdi32.CreateRoundRectRgn.restype = wintypes.HRGN
user32.SetWindowRgn.argtypes = [wintypes.HWND, wintypes.HRGN, wintypes.BOOL]
user32.SetWindowRgn.restype = ctypes.c_int
try:
    user32.SetWindowCompositionAttribute.argtypes = [
        wintypes.HWND,
        ctypes.POINTER(WINDOWCOMPOSITIONATTRIBDATA),
    ]
    user32.SetWindowCompositionAttribute.restype = wintypes.BOOL
except AttributeError:
    pass


def is_native_arm64() -> bool:
    return platform.machine().upper() == "ARM64"


def enable_per_monitor_dpi_awareness() -> None:
    """Enable Per-Monitor V2 DPI awareness before QApplication creation."""
    try:
        user32.SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)
    except Exception:
        pass


def acquire_singleton_mutex(name: str) -> int | None:
    """Acquire a named Win32 mutex. Returns handle if acquired, None if already running."""
    kernel32.CreateMutexW.argtypes = [ctypes.c_void_p, wintypes.BOOL, wintypes.LPCWSTR]
    kernel32.CreateMutexW.restype = wintypes.HANDLE
    handle = kernel32.CreateMutexW(None, False, name)
    if not handle:
        return None
    if kernel32.GetLastError() == ERROR_ALREADY_EXISTS:
        kernel32.CloseHandle(handle)
        return None
    return int(handle)


def release_singleton_mutex(handle: int | None) -> None:
    if handle:
        try:
            kernel32.CloseHandle(wintypes.HANDLE(handle))
        except Exception:
            pass


def set_exclude_from_capture(hwnd: int, exclude: bool = True) -> bool:
    """Hide window from DXGI/GDI screen captures while keeping it visible on monitor."""
    affinity = WDA_EXCLUDEFROMCAPTURE if exclude else WDA_NONE
    try:
        return bool(user32.SetWindowDisplayAffinity(wintypes.HWND(hwnd), affinity))
    except Exception:
        return False


def enable_acrylic_blur(hwnd: int, tint_abgr: int = 0xB8111520) -> bool:
    """Enable native Windows 11 Acrylic frosted-glass backdrop blur on a frameless window.

    `tint_abgr` is 0xAABBGGRR (alpha, blue, green, red).
    """
    try:
        accent = ACCENT_POLICY(
            AccentState=ACCENT_ENABLE_ACRYLICBLURBEHIND,
            AccentFlags=2,
            GradientColor=tint_abgr,
            AnimationId=0,
        )
        data = WINDOWCOMPOSITIONATTRIBDATA(
            Attribute=WCA_ACCENT_POLICY,
            Data=ctypes.cast(ctypes.byref(accent), ctypes.c_void_p),
            SizeOfData=ctypes.sizeof(accent),
        )
        ok = bool(user32.SetWindowCompositionAttribute(wintypes.HWND(hwnd), ctypes.byref(data)))
        pref = ctypes.c_int(DWMWCP_ROUND)
        dwmapi.DwmSetWindowAttribute(
            wintypes.HWND(hwnd),
            DWMWA_WINDOW_CORNER_PREFERENCE,
            ctypes.byref(pref),
            ctypes.sizeof(pref),
        )
        return ok
    except Exception:
        return False


def apply_rounded_window_region(hwnd: int, width_px: int, height_px: int, radius_px: int) -> bool:
    """Clip the native Win32 window (and its Acrylic blur) to an exact rounded pill shape."""
    if width_px <= 0 or height_px <= 0:
        return False
    try:
        diam = max(2, int(radius_px * 2))
        rgn = gdi32.CreateRoundRectRgn(0, 0, int(width_px) + 1, int(height_px) + 1, diam, diam)
        if not rgn:
            return False
        # Ownership of rgn transfers to the OS on success
        return bool(user32.SetWindowRgn(wintypes.HWND(hwnd), rgn, True))
    except Exception:
        return False


def apply_hud_window_styles(hwnd: int, exclude_from_capture: bool = True) -> None:
    """Make the HUD pill always-on-top, tool-window, zero-focus-stealing, and capture-excluded."""
    ex_style = user32.GetWindowLongPtrW(hwnd, GWL_EXSTYLE)
    new_style = ex_style | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW
    user32.SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new_style)
    user32.SetWindowPos(
        hwnd,
        HWND_TOPMOST,
        0,
        0,
        0,
        0,
        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED,
    )
    if exclude_from_capture:
        set_exclude_from_capture(hwnd, True)


def set_window_click_through(hwnd: int, enabled: bool) -> None:
    """Toggle OS-level WS_EX_TRANSPARENT so agent clicks pass straight through the HUD."""
    if not hwnd:
        return
    ex_style = user32.GetWindowLongPtrW(hwnd, GWL_EXSTYLE)
    if enabled:
        new_style = ex_style | WS_EX_TRANSPARENT | WS_EX_LAYERED
    else:
        new_style = ex_style & ~WS_EX_TRANSPARENT
    if new_style != ex_style:
        user32.SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new_style)
        user32.SetWindowPos(
            hwnd,
            HWND_TOPMOST,
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED,
        )


def apply_overlay_window_styles(hwnd: int, exclude_from_capture: bool = True) -> None:
    """Make the full-screen overlay click-through, zero-focus, topmost, and capture-excluded."""
    ex_style = user32.GetWindowLongPtrW(hwnd, GWL_EXSTYLE)
    new_style = (
        ex_style
        | WS_EX_LAYERED
        | WS_EX_TRANSPARENT
        | WS_EX_NOACTIVATE
        | WS_EX_TOPMOST
        | WS_EX_TOOLWINDOW
    )
    user32.SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new_style)
    user32.SetWindowPos(
        hwnd,
        HWND_TOPMOST,
        0,
        0,
        0,
        0,
        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED,
    )
    if exclude_from_capture:
        set_exclude_from_capture(hwnd, True)


def set_window_click_through(hwnd: int, enabled: bool) -> None:
    """Toggle OS-level WS_EX_TRANSPARENT so agent clicks pass straight through the HUD."""
    if not hwnd:
        return
    ex_style = user32.GetWindowLongPtrW(hwnd, GWL_EXSTYLE)
    if enabled:
        new_style = ex_style | WS_EX_TRANSPARENT | WS_EX_LAYERED
    else:
        new_style = ex_style & ~WS_EX_TRANSPARENT
    if new_style != ex_style:
        user32.SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new_style)
        user32.SetWindowPos(
            hwnd,
            HWND_TOPMOST,
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED,
        )


def get_foreground_hwnd() -> int:
    try:
        return int(user32.GetForegroundWindow())
    except Exception:
        return 0


class MSG(ctypes.Structure):
    _fields_ = [
        ("hwnd", wintypes.HWND),
        ("message", wintypes.UINT),
        ("wParam", wintypes.WPARAM),
        ("lParam", wintypes.LPARAM),
        ("time", wintypes.DWORD),
        ("pt", wintypes.POINT),
    ]


class GlobalHotkeyFilter(QAbstractNativeEventFilter):
    """Registers global Shift+Esc / Ctrl+Shift+X hotkeys and blocks HUD mouse activation."""

    def __init__(self, on_emergency_stop: Callable[[str], None]) -> None:
        super().__init__()
        self._callback = on_emergency_stop
        self._registered: list[int] = []
        self._noactivate_hwnds: set[int] = set()

    def add_noactivate_hwnd(self, hwnd: int) -> None:
        if hwnd:
            self._noactivate_hwnds.add(int(hwnd))

    def register(self) -> list[str]:
        active: list[str] = []
        if user32.RegisterHotKey(None, HOTKEY_ID_SHIFT_ESC, MOD_SHIFT | MOD_NOREPEAT, VK_ESCAPE):
            self._registered.append(HOTKEY_ID_SHIFT_ESC)
            active.append("Shift+Esc")
        if user32.RegisterHotKey(
            None, HOTKEY_ID_CTRL_SHIFT_X, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_X
        ):
            self._registered.append(HOTKEY_ID_CTRL_SHIFT_X)
            active.append("Ctrl+Shift+X")
        return active

    def unregister(self) -> None:
        for hid in self._registered:
            try:
                user32.UnregisterHotKey(None, hid)
            except Exception:
                pass
        self._registered.clear()

    def nativeEventFilter(self, event_type: bytes, message: object) -> tuple[bool, int]:
        if event_type == b"windows_generic_MSG" and message is not None:
            try:
                msg = MSG.from_address(int(message))
                if msg.message == WM_HOTKEY:
                    if msg.wParam == HOTKEY_ID_SHIFT_ESC:
                        self._callback("Shift+Esc")
                        return True, 0
                    if msg.wParam == HOTKEY_ID_CTRL_SHIFT_X:
                        self._callback("Ctrl+Shift+X")
                        return True, 0
                elif msg.message == WM_MOUSEACTIVATE and msg.hwnd:
                    if int(msg.hwnd) in self._noactivate_hwnds:
                        return True, MA_NOACTIVATE
            except Exception:
                pass
        return False, 0
