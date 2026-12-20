"""Instant native Win32 window enumeration, focus, launch, and management."""

from __future__ import annotations

import ctypes
from ctypes import wintypes
import os
import subprocess
import time
from typing import Any, Callable

import win32con
import win32gui
import win32process

from engine import ensure_dpi_awareness
from engine.win32_input import StoppedError

ensure_dpi_awareness()

kernel32 = ctypes.windll.kernel32
user32 = ctypes.windll.user32
dwmapi = ctypes.windll.dwmapi

PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
ASFW_ANY = 0xFFFFFFFF
DWMWA_CLOAKED = 14

kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
kernel32.OpenProcess.restype = wintypes.HANDLE
kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
kernel32.CloseHandle.restype = wintypes.BOOL
kernel32.QueryFullProcessImageNameW.argtypes = [
    wintypes.HANDLE,
    wintypes.DWORD,
    wintypes.LPWSTR,
    ctypes.POINTER(wintypes.DWORD),
]
kernel32.QueryFullProcessImageNameW.restype = wintypes.BOOL
dwmapi.DwmGetWindowAttribute.argtypes = [
    wintypes.HWND,
    wintypes.DWORD,
    ctypes.c_void_p,
    wintypes.DWORD,
]
dwmapi.DwmGetWindowAttribute.restype = ctypes.c_long


def is_window_cloaked(hwnd: int) -> bool:
    """Return True if a window is DWM-cloaked (phantom UWP/suspended/other virtual desktop)."""
    cloaked = wintypes.DWORD(0)
    try:
        hr = dwmapi.DwmGetWindowAttribute(
            wintypes.HWND(int(hwnd)),
            DWMWA_CLOAKED,
            ctypes.byref(cloaked),
            ctypes.sizeof(cloaked),
        )
        return hr == 0 and cloaked.value != 0
    except Exception:
        return False

# Lightweight PID -> process basename cache (fast lookup, refreshed on miss)
_PID_CACHE: dict[int, str] = {}


def _get_process_name(pid: int) -> str:
    if pid <= 0:
        return ""
    cached = _PID_CACHE.get(pid)
    if cached is not None:
        return cached
    name = ""
    hproc = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if hproc:
        try:
            buf = ctypes.create_unicode_buffer(512)
            size = wintypes.DWORD(len(buf))
            if kernel32.QueryFullProcessImageNameW(hproc, 0, buf, ctypes.byref(size)):
                name = os.path.basename(buf.value)
        finally:
            kernel32.CloseHandle(hproc)
    if len(_PID_CACHE) > 512:
        _PID_CACHE.clear()
    _PID_CACHE[pid] = name
    return name


def _window_info(hwnd: int, fg_hwnd: int) -> dict[str, Any]:
    title = win32gui.GetWindowText(hwnd)
    try:
        _, pid = win32process.GetWindowThreadProcessId(hwnd)
    except Exception:
        pid = 0
    proc = _get_process_name(pid)
    try:
        left, top, right, bottom = win32gui.GetWindowRect(hwnd)
        rect = [left, top, max(0, right - left), max(0, bottom - top)]
    except Exception:
        rect = [0, 0, 0, 0]
    minimized = bool(win32gui.IsIconic(hwnd))
    maximized = False
    try:
        placement = win32gui.GetWindowPlacement(hwnd)
        maximized = placement[1] == win32con.SW_SHOWMAXIMIZED
    except Exception:
        pass
    return {
        "hwnd": int(hwnd),
        "title": title,
        "process": proc,
        "pid": int(pid),
        "rect": rect,
        "minimized": minimized,
        "maximized": maximized,
        "active": int(hwnd) == int(fg_hwnd),
    }


def list_windows(
    include_minimized: bool = True,
    visible_only: bool = True,
    exclude_empty_titles: bool = True,
    exclude_cloaked: bool = True,
) -> list[dict[str, Any]]:
    """Enumerate top-level windows with title, process, PID, rect, and state."""
    fg_hwnd = win32gui.GetForegroundWindow()
    results: list[dict[str, Any]] = []

    def _cb(hwnd: int, _extra: Any) -> bool:
        if visible_only and not win32gui.IsWindowVisible(hwnd):
            return True
        if not include_minimized and win32gui.IsIconic(hwnd):
            return True
        if exclude_cloaked and is_window_cloaked(hwnd):
            return True
        title = win32gui.GetWindowText(hwnd)
        if exclude_empty_titles and not title.strip():
            return True
        # Skip tool windows (like overlays/HUDs)
        ex_style = win32gui.GetWindowLong(hwnd, win32con.GWL_EXSTYLE)
        if ex_style & win32con.WS_EX_TOOLWINDOW:
            return True
        info = _window_info(hwnd, fg_hwnd)
        # Skip zero-size helper windows unless minimized
        if not info["minimized"] and (info["rect"][2] == 0 or info["rect"][3] == 0):
            return True
        results.append(info)
        return True

    win32gui.EnumWindows(_cb, None)
    return results


def active_window() -> dict[str, Any] | None:
    """Return metadata for the currently active foreground window."""
    hwnd = win32gui.GetForegroundWindow()
    if not hwnd:
        return None
    return _window_info(hwnd, hwnd)


def find_window(
    title_or_process: str | None = None,
    hwnd: int | None = None,
    title: str | None = None,
    process: str | None = None,
) -> dict[str, Any] | None:
    """Find best-matching top-level window by HWND, title, or process name."""
    if hwnd is not None:
        if win32gui.IsWindow(int(hwnd)):
            fg = win32gui.GetForegroundWindow()
            return _window_info(int(hwnd), fg)
        return None

    windows = list_windows(include_minimized=True, visible_only=True, exclude_empty_titles=False)

    q_title = (title or "").strip().lower()
    q_proc = (process or "").strip().lower()
    q_any = (title_or_process or "").strip().lower()

    if not q_title and not q_proc and not q_any:
        return None

    # Score matches: exact title (100) > exact process (90) > title substring (70) > proc substring (60)
    best: tuple[int, dict[str, Any]] | None = None
    for w in windows:
        wt = w["title"].lower()
        wp = w["process"].lower()
        wp_stem = wp[:-4] if wp.endswith(".exe") else wp
        score = 0

        if q_title:
            if wt == q_title:
                score += 100
            elif q_title in wt:
                score += 70
            else:
                continue

        if q_proc:
            q_proc_stem = q_proc[:-4] if q_proc.endswith(".exe") else q_proc
            if wp == q_proc or wp_stem == q_proc_stem:
                score += 90
            elif q_proc in wp:
                score += 60
            else:
                continue

        if q_any:
            q_any_stem = q_any[:-4] if q_any.endswith(".exe") else q_any
            if wt == q_any:
                score += 100
            elif wp == q_any or wp_stem == q_any_stem:
                score += 90
            elif q_any in wt:
                score += 70
            elif q_any in wp:
                score += 60
            else:
                continue

        if score > 0:
            # Prefer real titled, painted, non-minimized, active windows (crucial for Electron/UWP)
            if w["title"].strip():
                score += 15
            if w["rect"][2] >= 200 and w["rect"][3] >= 150:
                score += 15
            if not w["minimized"]:
                score += 5
            if w["active"]:
                score += 2
            if best is None or score > best[0]:
                best = (score, w)

    return best[1] if best is not None else None


def focus_window(
    title_or_process: str | None = None,
    hwnd: int | None = None,
    title: str | None = None,
    process: str | None = None,
) -> dict[str, Any]:
    """Focus and bring a window to foreground reliably using AttachThreadInput."""
    win = find_window(title_or_process=title_or_process, hwnd=hwnd, title=title, process=process)
    if win is None:
        query = hwnd or title or process or title_or_process
        raise LookupError(f"Window not found: {query!r}")

    target_hwnd = int(win["hwnd"])

    if win32gui.IsIconic(target_hwnd):
        win32gui.ShowWindow(target_hwnd, win32con.SW_RESTORE)

    fg_hwnd = win32gui.GetForegroundWindow()
    if fg_hwnd == target_hwnd:
        return _window_info(target_hwnd, target_hwnd)

    cur_tid = kernel32.GetCurrentThreadId()
    fg_tid = win32process.GetWindowThreadProcessId(fg_hwnd)[0] if fg_hwnd else 0
    target_tid = win32process.GetWindowThreadProcessId(target_hwnd)[0]

    attached_fg = False
    attached_target = False
    try:
        user32.AllowSetForegroundWindow(ASFW_ANY)
        if fg_tid and fg_tid != cur_tid:
            attached_fg = bool(user32.AttachThreadInput(cur_tid, fg_tid, True))
        if target_tid and target_tid != cur_tid:
            attached_target = bool(user32.AttachThreadInput(cur_tid, target_tid, True))

        win32gui.BringWindowToTop(target_hwnd)
        win32gui.ShowWindow(target_hwnd, win32con.SW_SHOW)
        try:
            win32gui.SetForegroundWindow(target_hwnd)
        except Exception:
            pass

        if win32gui.GetForegroundWindow() != target_hwnd:
            # Windows foreground lock fallback: brief Alt tap unlocks SetForegroundWindow
            user32.keybd_event(0x12, 0, 0, 0)
            user32.keybd_event(0x12, 0, 0x0002, 0)
            try:
                win32gui.SetForegroundWindow(target_hwnd)
            except Exception:
                pass
    finally:
        if attached_target:
            user32.AttachThreadInput(cur_tid, target_tid, False)
        if attached_fg:
            user32.AttachThreadInput(cur_tid, fg_tid, False)

    return _window_info(target_hwnd, win32gui.GetForegroundWindow())


def launch(
    command: str | list[str],
    args: list[str] | None = None,
    cwd: str | None = None,
    wait_title: str | None = None,
    wait_process: str | None = None,
    timeout_ms: int = 8000,
    settle_ms: int = 250,
    stop_check: Callable[[], bool] | None = None,
) -> dict[str, Any]:
    """Launch an application or command non-blockingly, optionally waiting for its painted window."""
    if isinstance(command, str) and not args:
        proc = subprocess.Popen(
            command,
            shell=True,
            cwd=cwd,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
    else:
        cmd_list = [command] if isinstance(command, str) else list(command)
        if args:
            cmd_list.extend(args)
        proc = subprocess.Popen(
            cmd_list,
            shell=False,
            cwd=cwd,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )

    result: dict[str, Any] = {"pid": int(proc.pid), "command": command}
    if wait_title or wait_process:
        win = wait_window(
            title_substr=wait_title,
            process=wait_process,
            timeout_ms=timeout_ms,
            focus=True,
            min_width=200,
            min_height=150,
            settle_ms=settle_ms,
            stop_check=stop_check,
        )
        result["window"] = win
    return result


def wait_window(
    title_substr: str | None = None,
    process: str | None = None,
    timeout_ms: int = 8000,
    poll_ms: int = 40,
    focus: bool = False,
    min_width: int = 200,
    min_height: int = 150,
    settle_ms: int = 250,
    stop_check: Callable[[], bool] | None = None,
) -> dict[str, Any]:
    """Wait until a visible, non-cloaked window with painted geometry appears, then settle."""
    deadline = time.perf_counter() + (max(0, timeout_ms) / 1000.0)
    poll_s = max(0.01, poll_ms / 1000.0)

    while True:
        if stop_check is not None and stop_check():
            raise StoppedError("Stopped by user")
        win = find_window(title=title_substr, process=process)
        if win is not None:
            hwnd = int(win["hwnd"])
            w, h = win["rect"][2], win["rect"][3]
            ready = (
                win32gui.IsWindowVisible(hwnd)
                and not is_window_cloaked(hwnd)
                and not win["minimized"]
                and w >= min_width
                and h >= min_height
            )
            if ready:
                if settle_ms > 0:
                    settle_end = time.perf_counter() + (settle_ms / 1000.0)
                    while time.perf_counter() < settle_end:
                        if stop_check is not None and stop_check():
                            raise StoppedError("Stopped by user")
                        time.sleep(min(0.025, max(0.005, settle_end - time.perf_counter())))
                if focus:
                    return focus_window(hwnd=hwnd)
                return _window_info(hwnd, win32gui.GetForegroundWindow())
        if time.perf_counter() >= deadline:
            raise TimeoutError(
                f"Timed out after {timeout_ms}ms waiting for painted window "
                f"(title={title_substr!r}, process={process!r}, min={min_width}x{min_height})"
            )
        time.sleep(min(poll_s, max(0.005, deadline - time.perf_counter())))


def window_action(
    title_or_process: str | None = None,
    action: str = "restore",
    hwnd: int | None = None,
    title: str | None = None,
    process: str | None = None,
) -> dict[str, Any]:
    """Perform minimize, maximize, restore, or close on a window."""
    win = find_window(title_or_process=title_or_process, hwnd=hwnd, title=title, process=process)
    if win is None:
        query = hwnd or title or process or title_or_process
        raise LookupError(f"Window not found: {query!r}")

    target_hwnd = int(win["hwnd"])
    act = action.strip().lower()

    if act == "minimize":
        win32gui.ShowWindow(target_hwnd, win32con.SW_MINIMIZE)
    elif act == "maximize":
        win32gui.ShowWindow(target_hwnd, win32con.SW_MAXIMIZE)
    elif act == "restore":
        win32gui.ShowWindow(target_hwnd, win32con.SW_RESTORE)
    elif act == "close":
        win32gui.PostMessage(target_hwnd, win32con.WM_CLOSE, 0, 0)
    else:
        raise ValueError(f"Unsupported window_action: {action!r}")

    return {"hwnd": target_hwnd, "title": win["title"], "action": act}
