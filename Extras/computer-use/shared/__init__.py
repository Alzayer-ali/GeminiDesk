"""Shared IPC schema and zero-dependency HUD client for computer-use v3."""

from .hud_client import HudClient
from .ipc_schema import (
    CONTROL_FILE_PATH,
    ENGINE_HTTP_HOST,
    ENGINE_HTTP_PORT,
    HUD_HOST,
    HUD_MUTEX_NAME,
    HUD_UDP_PORT,
    PROTOCOL_VERSION,
    ControlState,
    HudStatusState,
    OverlayMode,
    SpeedMode,
)

__all__ = [
    "CONTROL_FILE_PATH",
    "ENGINE_HTTP_HOST",
    "ENGINE_HTTP_PORT",
    "HUD_HOST",
    "HUD_MUTEX_NAME",
    "HUD_UDP_PORT",
    "PROTOCOL_VERSION",
    "ControlState",
    "HudClient",
    "HudStatusState",
    "OverlayMode",
    "SpeedMode",
]
