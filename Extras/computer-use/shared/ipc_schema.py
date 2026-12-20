"""Shared IPC schema, constants, and message builders for computer-use v2.

Zero third-party dependencies so both the engine and UI can import cleanly.
"""

from __future__ import annotations

import os
import tempfile
import time
from typing import Any, Literal

PROTOCOL_VERSION: int = 1
HUD_HOST: str = "127.0.0.1"
HUD_UDP_PORT: int = 17341
ENGINE_HTTP_HOST: str = "127.0.0.1"
ENGINE_HTTP_PORT: int = 17342
HUD_MUTEX_NAME: str = r"Local\CuaHudSingletonV2"

CONTROL_FILE_PATH: str = os.path.join(tempfile.gettempdir(), "cua_hud_control.json")

ControlState = Literal["running", "paused", "stopped"]
HudStatusState = Literal["running", "thinking", "paused", "waiting", "done", "stopped", "error"]
OverlayMode = Literal["full", "highlights_only", "off"]
SpeedMode = Literal["turbo", "smooth"]
OverlayKind = Literal["highlight", "ripple", "trail", "badge"]


def now_ms() -> int:
    """Return current Unix epoch timestamp in milliseconds."""
    return int(time.time() * 1000)


def make_session_start(
    session_id: str,
    task: str,
    total_steps: int | None = None,
    overlay_mode: OverlayMode = "full",
    speed_mode: SpeedMode = "turbo",
    control_port: int | None = None,
) -> dict[str, Any]:
    msg: dict[str, Any] = {
        "v": PROTOCOL_VERSION,
        "type": "session_start",
        "session_id": session_id,
        "task": task,
        "overlay_mode": overlay_mode,
        "speed_mode": speed_mode,
        "ts": now_ms(),
    }
    if total_steps is not None:
        msg["total_steps"] = total_steps
    if control_port is not None:
        msg["control_port"] = control_port
    return msg


def make_step_start(
    session_id: str,
    step_id: str,
    index: int,
    action: str,
    label: str,
    total: int | None = None,
    target: dict[str, Any] | None = None,
    sensitive: bool = False,
) -> dict[str, Any]:
    msg: dict[str, Any] = {
        "v": PROTOCOL_VERSION,
        "type": "step_start",
        "session_id": session_id,
        "step_id": step_id,
        "index": index,
        "action": action,
        "label": label,
        "sensitive": sensitive,
        "ts": now_ms(),
    }
    if total is not None:
        msg["total"] = total
    if target is not None:
        msg["target"] = target
    return msg


def make_step_end(
    session_id: str,
    step_id: str,
    status: Literal["ok", "error", "skipped"] = "ok",
    latency_ms: float = 0.0,
    detail: str | None = None,
) -> dict[str, Any]:
    msg: dict[str, Any] = {
        "v": PROTOCOL_VERSION,
        "type": "step_end",
        "session_id": session_id,
        "step_id": step_id,
        "status": status,
        "latency_ms": round(float(latency_ms), 2),
        "ts": now_ms(),
    }
    if detail is not None:
        msg["detail"] = detail
    return msg


def make_overlay(
    kind: OverlayKind,
    x: int = 0,
    y: int = 0,
    bbox: list[int] | tuple[int, int, int, int] | None = None,
    x2: int | None = None,
    y2: int | None = None,
    text: str | None = None,
    button: Literal["left", "right", "double"] = "left",
    duration_ms: int | None = None,
) -> dict[str, Any]:
    msg: dict[str, Any] = {
        "v": PROTOCOL_VERSION,
        "type": "overlay",
        "kind": kind,
        "x": int(x),
        "y": int(y),
        "button": button,
        "ts": now_ms(),
    }
    if bbox is not None:
        msg["bbox"] = [int(v) for v in bbox]
    if x2 is not None:
        msg["x2"] = int(x2)
    if y2 is not None:
        msg["y2"] = int(y2)
    if text is not None:
        msg["text"] = text
    if duration_ms is not None:
        msg["duration_ms"] = int(duration_ms)
    return msg


def make_status(
    session_id: str,
    state: HudStatusState,
    message: str | None = None,
) -> dict[str, Any]:
    msg: dict[str, Any] = {
        "v": PROTOCOL_VERSION,
        "type": "status",
        "session_id": session_id,
        "state": state,
        "ts": now_ms(),
    }
    if message is not None:
        msg["message"] = message
    return msg


def make_session_end(
    session_id: str,
    state: Literal["done", "stopped", "error"] = "done",
    summary: str | None = None,
    total_ms: float | None = None,
) -> dict[str, Any]:
    msg: dict[str, Any] = {
        "v": PROTOCOL_VERSION,
        "type": "session_end",
        "session_id": session_id,
        "state": state,
        "ts": now_ms(),
    }
    if summary is not None:
        msg["summary"] = summary
    if total_ms is not None:
        msg["total_ms"] = round(float(total_ms), 2)
    return msg


def make_heartbeat(session_id: str) -> dict[str, Any]:
    return {
        "v": PROTOCOL_VERSION,
        "type": "heartbeat",
        "session_id": session_id,
        "ts": now_ms(),
    }


def make_ping(reply_port: int | None = None) -> dict[str, Any]:
    msg: dict[str, Any] = {
        "v": PROTOCOL_VERSION,
        "type": "ping",
        "ts": now_ms(),
    }
    if reply_port is not None:
        msg["reply_port"] = int(reply_port)
    return msg


def make_shutdown() -> dict[str, Any]:
    return {
        "v": PROTOCOL_VERSION,
        "type": "shutdown",
        "ts": now_ms(),
    }


def make_control_payload(state: ControlState, seq: int) -> dict[str, Any]:
    return {
        "v": PROTOCOL_VERSION,
        "state": state,
        "seq": int(seq),
        "ts": now_ms(),
    }
