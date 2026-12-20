"""Ultra-fast native Win32 SendInput mouse & keyboard automation (ARM64)."""

from __future__ import annotations

import ctypes
from ctypes import wintypes
import math
import time
from typing import Callable, Iterable, Sequence

import win32clipboard
import win32con

from engine import ensure_dpi_awareness

# Initialize PerMonitorV2 DPI awareness immediately
ensure_dpi_awareness()

user32 = ctypes.windll.user32

# Input types
INPUT_MOUSE = 0
INPUT_KEYBOARD = 1

# Mouse event flags
MOUSEEVENTF_MOVE = 0x0001
MOUSEEVENTF_LEFTDOWN = 0x0002
MOUSEEVENTF_LEFTUP = 0x0004
MOUSEEVENTF_RIGHTDOWN = 0x0008
MOUSEEVENTF_RIGHTUP = 0x0010
MOUSEEVENTF_MIDDLEDOWN = 0x0020
MOUSEEVENTF_MIDDLEUP = 0x0040
MOUSEEVENTF_WHEEL = 0x0800
MOUSEEVENTF_HWHEEL = 0x1000
MOUSEEVENTF_VIRTUALDESK = 0x4000
MOUSEEVENTF_ABSOLUTE = 0x8000

# Keyboard event flags
KEYEVENTF_EXTENDEDKEY = 0x0001
KEYEVENTF_KEYUP = 0x0002
KEYEVENTF_UNICODE = 0x0004

# System metrics for virtual desktop
SM_XVIRTUALSCREEN = 76
SM_YVIRTUALSCREEN = 77
SM_CXVIRTUALSCREEN = 78
SM_CYVIRTUALSCREEN = 79

WHEEL_DELTA = 120

ULONG_PTR = ctypes.c_uint64 if ctypes.sizeof(ctypes.c_void_p) == 8 else ctypes.c_uint32


class MOUSEINPUT(ctypes.Structure):
    _fields_ = [
        ("dx", wintypes.LONG),
        ("dy", wintypes.LONG),
        ("mouseData", wintypes.DWORD),
        ("dwFlags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ULONG_PTR),
    ]


class KEYBDINPUT(ctypes.Structure):
    _fields_ = [
        ("wVk", wintypes.WORD),
        ("wScan", wintypes.WORD),
        ("dwFlags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ULONG_PTR),
    ]


class HARDWAREINPUT(ctypes.Structure):
    _fields_ = [
        ("uMsg", wintypes.DWORD),
        ("wParamL", wintypes.WORD),
        ("wParamH", wintypes.WORD),
    ]


class _INPUT_UNION(ctypes.Union):
    _fields_ = [
        ("mi", MOUSEINPUT),
        ("ki", KEYBDINPUT),
        ("hi", HARDWAREINPUT),
    ]


class INPUT(ctypes.Structure):
    _fields_ = [
        ("type", wintypes.DWORD),
        ("union", _INPUT_UNION),
    ]


user32.SendInput.argtypes = [wintypes.UINT, ctypes.POINTER(INPUT), ctypes.c_int]
user32.SendInput.restype = wintypes.UINT


class StoppedError(RuntimeError):
    """Raised when an action is aborted by user Stop signal."""


# Virtual-Key lookup table
VK_MAP: dict[str, int] = {
    "backspace": 0x08,
    "bs": 0x08,
    "tab": 0x09,
    "clear": 0x0C,
    "enter": 0x0D,
    "return": 0x0D,
    "shift": 0x10,
    "lshift": 0xA0,
    "rshift": 0xA1,
    "ctrl": 0x11,
    "control": 0x11,
    "lctrl": 0xA2,
    "rctrl": 0xA3,
    "alt": 0x12,
    "menu": 0x12,
    "lalt": 0xA4,
    "ralt": 0xA5,
    "pause": 0x13,
    "capslock": 0x14,
    "caps": 0x14,
    "esc": 0x1B,
    "escape": 0x1B,
    "space": 0x20,
    "spacebar": 0x20,
    "pageup": 0x21,
    "pgup": 0x21,
    "pagedown": 0x22,
    "pgdn": 0x22,
    "end": 0x23,
    "home": 0x24,
    "left": 0x25,
    "up": 0x26,
    "right": 0x27,
    "down": 0x28,
    "select": 0x29,
    "print": 0x2A,
    "printscreen": 0x2C,
    "prtsc": 0x2C,
    "insert": 0x2D,
    "ins": 0x2D,
    "delete": 0x2E,
    "del": 0x2E,
    "win": 0x5B,
    "lwin": 0x5B,
    "super": 0x5B,
    "cmd": 0x5B,
    "meta": 0x5B,
    "rwin": 0x5C,
    "apps": 0x5D,
    "numlock": 0x90,
    "scrolllock": 0x91,
    "volume_mute": 0xAD,
    "volume_down": 0xAE,
    "volume_up": 0xAF,
    "media_next": 0xB0,
    "media_prev": 0xB1,
    "media_stop": 0xB2,
    "media_play_pause": 0xB3,
    # Punctuation / OEM keys (US layout)
    ";": 0xBA,
    "semicolon": 0xBA,
    "=": 0xBB,
    "equal": 0xBB,
    "plus": 0xBB,
    ",": 0xBC,
    "comma": 0xBC,
    "-": 0xBD,
    "minus": 0xBD,
    ".": 0xBE,
    "period": 0xBE,
    "/": 0xBF,
    "slash": 0xBF,
    "`": 0xC0,
    "grave": 0xC0,
    "[": 0xDB,
    "lbracket": 0xDB,
    "\\": 0xDC,
    "backslash": 0xDC,
    "]": 0xDD,
    "rbracket": 0xDD,
    "'": 0xDE,
    "quote": 0xDE,
}

# Function keys F1-F24
for _i in range(1, 25):
    VK_MAP[f"f{_i}"] = 0x6F + _i

# Alphanumeric keys
for _c in "0123456789":
    VK_MAP[_c] = ord(_c)
for _c in "abcdefghijklmnopqrstuvwxyz":
    VK_MAP[_c] = ord(_c.upper())

# Keys requiring KEYEVENTF_EXTENDEDKEY
EXTENDED_VKS = {
    0x21, 0x22, 0x23, 0x24,  # PgUp, PgDn, End, Home
    0x25, 0x26, 0x27, 0x28,  # Arrows
    0x2C, 0x2D, 0x2E,        # PrtSc, Ins, Del
    0x5B, 0x5C, 0x5D,        # LWin, RWin, Apps
    0xA3, 0xA5,              # RCtrl, RAlt
}


def _send_inputs(inputs: Sequence[INPUT]) -> int:
    if not inputs:
        return 0
    arr = (INPUT * len(inputs))(*inputs)
    return int(user32.SendInput(len(inputs), arr, ctypes.sizeof(INPUT)))


def _virtual_screen_bounds() -> tuple[int, int, int, int]:
    vx = int(user32.GetSystemMetrics(SM_XVIRTUALSCREEN))
    vy = int(user32.GetSystemMetrics(SM_YVIRTUALSCREEN))
    vw = int(user32.GetSystemMetrics(SM_CXVIRTUALSCREEN))
    vh = int(user32.GetSystemMetrics(SM_CYVIRTUALSCREEN))
    return vx, vy, max(1, vw), max(1, vh)


def _to_abs_coords(x: int, y: int) -> tuple[int, int]:
    vx, vy, vw, vh = _virtual_screen_bounds()
    nx = round((x - vx) * 65535 / max(1, vw - 1))
    ny = round((y - vy) * 65535 / max(1, vh - 1))
    nx = max(0, min(65535, int(nx)))
    ny = max(0, min(65535, int(ny)))
    return nx, ny


def _mouse_input(dx: int = 0, dy: int = 0, flags: int = 0, data: int = 0) -> INPUT:
    inp = INPUT()
    inp.type = INPUT_MOUSE
    inp.union.mi = MOUSEINPUT(
        dx=dx,
        dy=dy,
        mouseData=data & 0xFFFFFFFF,
        dwFlags=flags,
        time=0,
        dwExtraInfo=0,
    )
    return inp


def _key_input(vk: int = 0, scan: int = 0, flags: int = 0) -> INPUT:
    inp = INPUT()
    inp.type = INPUT_KEYBOARD
    inp.union.ki = KEYBDINPUT(
        wVk=vk,
        wScan=scan,
        dwFlags=flags,
        time=0,
        dwExtraInfo=0,
    )
    return inp


def get_cursor_pos() -> tuple[int, int]:
    pt = wintypes.POINT()
    user32.GetCursorPos(ctypes.byref(pt))
    return int(pt.x), int(pt.y)


def _resolve_vk(name: str) -> int:
    key_lower = name.strip().lower()
    if key_lower in VK_MAP:
        return VK_MAP[key_lower]
    if len(name) == 1:
        vk_scan = user32.VkKeyScanW(ord(name))
        if vk_scan != -1:
            return vk_scan & 0xFF
    raise ValueError(f"Unknown key name: {name!r}")


def _check_stop(stop_check: Callable[[], bool] | None) -> None:
    if stop_check is not None and stop_check():
        raise StoppedError("Stopped by user")


def _precise_sleep(seconds: float, stop_check: Callable[[], bool] | None = None) -> None:
    if seconds <= 0:
        return
    end = time.perf_counter() + seconds
    while True:
        _check_stop(stop_check)
        rem = end - time.perf_counter()
        if rem <= 0:
            break
        if rem > 0.015:
            time.sleep(min(0.015, rem - 0.002))
        elif rem > 0.002:
            time.sleep(0.001)
        else:
            # Short spin for sub-2ms accuracy
            pass


def move(
    x: int,
    y: int,
    speed: str = "smooth",
    duration_ms: float | None = None,
    stop_check: Callable[[], bool] | None = None,
) -> tuple[int, int]:
    """Move cursor to (x, y). 'smooth' is ~160ms ease-out cubic; 'turbo' is 0ms instant."""
    tx, ty = int(round(x)), int(round(y))
    _check_stop(stop_check)

    if speed == "turbo" and not duration_ms:
        nx, ny = _to_abs_coords(tx, ty)
        _send_inputs([
            _mouse_input(
                dx=nx,
                dy=ny,
                flags=MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
            )
        ])
        return tx, ty

    dur_ms = float(duration_ms if duration_ms is not None else 160.0)
    if dur_ms <= 0:
        nx, ny = _to_abs_coords(tx, ty)
        _send_inputs([
            _mouse_input(
                dx=nx,
                dy=ny,
                flags=MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
            )
        ])
        return tx, ty

    sx, sy = get_cursor_pos()
    dist = math.hypot(tx - sx, ty - sy)
    if dist < 2.0:
        nx, ny = _to_abs_coords(tx, ty)
        _send_inputs([
            _mouse_input(
                dx=nx,
                dy=ny,
                flags=MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
            )
        ])
        return tx, ty

    # ~60fps steps (every ~15ms, minimum 4 steps)
    steps = max(4, min(30, int(round(dur_ms / 15.0))))
    dur_s = dur_ms / 1000.0
    t0 = time.perf_counter()

    for i in range(1, steps + 1):
        _check_stop(stop_check)
        target_t = t0 + (dur_s * i / steps)
        frac = i / steps
        # Ease-out cubic: 1 - (1 - t)^3
        eased = 1.0 - (1.0 - frac) ** 3
        cx = int(round(sx + (tx - sx) * eased))
        cy = int(round(sy + (ty - sy) * eased))
        nx, ny = _to_abs_coords(cx, cy)
        _send_inputs([
            _mouse_input(
                dx=nx,
                dy=ny,
                flags=MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
            )
        ])
        rem = target_t - time.perf_counter()
        if rem > 0 and i < steps:
            _precise_sleep(rem, stop_check)

    return tx, ty


def _button_flags(button: str) -> tuple[int, int]:
    b = button.lower()
    if b == "left":
        return MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP
    if b == "right":
        return MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP
    if b == "middle":
        return MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP
    raise ValueError(f"Unsupported mouse button: {button!r}")


def click(
    x: int | None = None,
    y: int | None = None,
    button: str = "left",
    clicks: int = 1,
    speed: str = "smooth",
    stop_check: Callable[[], bool] | None = None,
) -> tuple[int, int]:
    """Click at (x, y) or current cursor position."""
    _check_stop(stop_check)
    down_flag, up_flag = _button_flags(button)

    if x is not None and y is not None:
        tx, ty = int(round(x)), int(round(y))
        if speed == "turbo":
            nx, ny = _to_abs_coords(tx, ty)
            move_flags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK
            if clicks == 1:
                _send_inputs([
                    _mouse_input(dx=nx, dy=ny, flags=move_flags),
                    _mouse_input(flags=down_flag),
                    _mouse_input(flags=up_flag),
                ])
                return tx, ty
            else:
                _send_inputs([_mouse_input(dx=nx, dy=ny, flags=move_flags)])
        else:
            move(tx, ty, speed=speed, stop_check=stop_check)
    else:
        tx, ty = get_cursor_pos()

    for idx in range(clicks):
        _check_stop(stop_check)
        _send_inputs([
            _mouse_input(flags=down_flag),
            _mouse_input(flags=up_flag),
        ])
        if idx < clicks - 1:
            _precise_sleep(0.015, stop_check)

    return tx, ty


def drag(
    x1: int,
    y1: int,
    x2: int,
    y2: int,
    button: str = "left",
    duration_ms: float = 180.0,
    speed: str = "smooth",
    stop_check: Callable[[], bool] | None = None,
) -> None:
    """Drag from (x1, y1) to (x2, y2) with smooth ease-out cubic interpolation."""
    _check_stop(stop_check)
    down_flag, up_flag = _button_flags(button)

    move(x1, y1, speed=speed, stop_check=stop_check)
    _send_inputs([_mouse_input(flags=down_flag)])
    try:
        _precise_sleep(0.012, stop_check)
        move(x2, y2, speed="smooth", duration_ms=max(20.0, float(duration_ms)), stop_check=stop_check)
        _precise_sleep(0.010, stop_check)
    finally:
        # Always release mouse button even if stopped mid-drag
        _send_inputs([_mouse_input(flags=up_flag)])


def scroll(
    x: int | None = None,
    y: int | None = None,
    dy: int = 0,
    dx: int = 0,
    speed: str = "smooth",
    stop_check: Callable[[], bool] | None = None,
) -> None:
    """Scroll vertically (dy > 0 up, dy < 0 down) and/or horizontally (dx > 0 right)."""
    _check_stop(stop_check)
    if x is not None and y is not None:
        move(x, y, speed=speed, stop_check=stop_check)

    inputs: list[INPUT] = []
    if dy:
        inputs.append(_mouse_input(flags=MOUSEEVENTF_WHEEL, data=int(dy * WHEEL_DELTA)))
    if dx:
        inputs.append(_mouse_input(flags=MOUSEEVENTF_HWHEEL, data=int(dx * WHEEL_DELTA)))
    if inputs:
        _send_inputs(inputs)


def key(name: str) -> None:
    """Press and release a single key."""
    vk = _resolve_vk(name)
    ext = KEYEVENTF_EXTENDEDKEY if vk in EXTENDED_VKS else 0
    _send_inputs([
        _key_input(vk=vk, flags=ext),
        _key_input(vk=vk, flags=ext | KEYEVENTF_KEYUP),
    ])


def hotkey(keys: str | Iterable[str]) -> None:
    """Press a key chord such as 'ctrl+c', 'win+r', 'alt+tab', or ['ctrl', 'shift', 's']."""
    if isinstance(keys, str):
        parts = [p.strip() for p in keys.split("+") if p.strip()]
    else:
        parts = [str(p).strip() for p in keys if str(p).strip()]
    if not parts:
        return

    vks = [_resolve_vk(p) for p in parts]
    inputs: list[INPUT] = []
    for vk in vks:
        ext = KEYEVENTF_EXTENDEDKEY if vk in EXTENDED_VKS else 0
        inputs.append(_key_input(vk=vk, flags=ext))
    for vk in reversed(vks):
        ext = KEYEVENTF_EXTENDEDKEY if vk in EXTENDED_VKS else 0
        inputs.append(_key_input(vk=vk, flags=ext | KEYEVENTF_KEYUP))
    _send_inputs(inputs)


def _send_unicode_paced(
    text: str,
    char_delay_s: float = 0.0025,
    stop_check: Callable[[], bool] | None = None,
) -> None:
    """Send text via KEYEVENTF_UNICODE with per-character pacing (2.5ms default).

    Pacing prevents WinUI 3 / RichEdit input queue overflow that drops characters
    when all 2*N events are blasted in a single 0ms SendInput call.
    """
    if not text:
        return
    # Group into logical characters so surrogate pairs are sent together
    chars = list(text)
    total = len(chars)
    for idx, ch in enumerate(chars):
        _check_stop(stop_check)
        if ch == "\r":
            continue
        if ch == "\n":
            _send_inputs([
                _key_input(vk=0x0D, flags=0),
                _key_input(vk=0x0D, flags=KEYEVENTF_KEYUP),
            ])
        elif ch == "\t":
            _send_inputs([
                _key_input(vk=0x09, flags=0),
                _key_input(vk=0x09, flags=KEYEVENTF_KEYUP),
            ])
        else:
            raw = ch.encode("utf-16-le")
            inputs: list[INPUT] = []
            for i in range(0, len(raw), 2):
                cu = int.from_bytes(raw[i : i + 2], "little")
                inputs.append(_key_input(vk=0, scan=cu, flags=KEYEVENTF_UNICODE))
                inputs.append(_key_input(vk=0, scan=cu, flags=KEYEVENTF_UNICODE | KEYEVENTF_KEYUP))
            _send_inputs(inputs)

        if idx < total - 1 and char_delay_s > 0:
            _precise_sleep(char_delay_s, stop_check)


def _send_unicode_batch(text: str, stop_check: Callable[[], bool] | None = None) -> None:
    """Backwards-compatible wrapper using paced Unicode SendInput."""
    _send_unicode_paced(text, char_delay_s=0.0025, stop_check=stop_check)


def _clipboard_get_text() -> tuple[bool, str | None]:
    """Safely read Unicode text from clipboard. Returns (had_text, text)."""
    for _ in range(8):
        try:
            win32clipboard.OpenClipboard()
            try:
                if win32clipboard.IsClipboardFormatAvailable(win32con.CF_UNICODETEXT):
                    data = win32clipboard.GetClipboardData(win32con.CF_UNICODETEXT)
                    return True, str(data)
                return False, None
            finally:
                win32clipboard.CloseClipboard()
        except Exception:
            time.sleep(0.005)
    return False, None


def _clipboard_set_text(text: str) -> bool:
    """Safely set Unicode text on clipboard."""
    for _ in range(8):
        try:
            win32clipboard.OpenClipboard()
            try:
                win32clipboard.EmptyClipboard()
                win32clipboard.SetClipboardData(win32con.CF_UNICODETEXT, text)
                return True
            finally:
                win32clipboard.CloseClipboard()
        except Exception:
            time.sleep(0.005)
    return False


def paste_text(
    text: str,
    preserve_clipboard: bool = True,
    settle_ms: float = 100.0,
    stop_check: Callable[[], bool] | None = None,
) -> None:
    """Paste UTF-8/Unicode text via clipboard + Ctrl+V with WinUI 3/Electron settle delay."""
    _check_stop(stop_check)
    had_prev, prev_text = (False, None)
    if preserve_clipboard:
        had_prev, prev_text = _clipboard_get_text()

    if not _clipboard_set_text(text):
        # Fallback to paced unicode SendInput if clipboard is locked
        _send_unicode_paced(text, stop_check=stop_check)
        return

    try:
        hotkey("ctrl+v")
        # Give target app (WinUI 3 Notepad, Electron, Chromium) time to read clipboard
        delay_s = max(0.04, float(settle_ms) / 1000.0) if (preserve_clipboard and had_prev) else 0.05
        time.sleep(delay_s)
    finally:
        if preserve_clipboard and had_prev and prev_text is not None:
            _clipboard_set_text(prev_text)


def _is_pure_ascii_single_line(text: str) -> bool:
    for ch in text:
        o = ord(ch)
        if o > 127 or ch in ("\n", "\r"):
            return False
    return True


def type_text(
    text: str,
    method: str = "auto",
    preserve_clipboard: bool = True,
    stop_check: Callable[[], bool] | None = None,
) -> str:
    """Type text reliably across WinUI 3, UWP, Chromium, Electron, and Win32.

    'auto' uses UTF-8 clipboard paste (Ctrl+V + 100ms settle) for ALL non-ASCII
    (Arabic, Unicode, emoji), multiline, or >12 char text; and paced (2.5ms/char)
    KEYEVENTF_UNICODE for short (<=12 char) single-line ASCII.
    """
    if not text:
        return "noop"
    _check_stop(stop_check)
    m = method.lower()
    if m == "auto":
        use_paste = (len(text) > 12) or (not _is_pure_ascii_single_line(text))
        m = "paste" if use_paste else "unicode"

    if m == "paste":
        paste_text(text, preserve_clipboard=preserve_clipboard, settle_ms=100.0, stop_check=stop_check)
        return "paste"
    else:
        _send_unicode_paced(text, char_delay_s=0.0025, stop_check=stop_check)
        return "unicode"
