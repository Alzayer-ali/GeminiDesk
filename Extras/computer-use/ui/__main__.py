"""Singleton entry point for the persistent native ARM64 PyQt6 HUD + Engine daemon.

Run via: `pythonw.exe -m ui` (or `python.exe -m ui`).
"""

from __future__ import annotations

import signal
import sys
from typing import Any

from PyQt6.QtCore import QObject, QPointF, Qt, pyqtSignal
from PyQt6.QtGui import QAction, QBrush, QColor, QConicalGradient, QIcon, QPainter, QPixmap
from PyQt6.QtWidgets import QApplication, QMenu, QSystemTrayIcon

from shared.ipc_schema import (
    ENGINE_HTTP_HOST,
    ENGINE_HTTP_PORT,
    HUD_MUTEX_NAME,
    OverlayMode,
)
from ui.hud_window import HudWindow
from ui.ipc_server import HudIpcServer
from ui.overlay_window import OverlayWindow
from ui.win32_utils import (
    GlobalHotkeyFilter,
    acquire_singleton_mutex,
    enable_per_monitor_dpi_awareness,
    release_singleton_mutex,
)


def _create_tray_icon() -> QIcon:
    pix = QPixmap(64, 64)
    pix.fill(Qt.GlobalColor.transparent)
    p = QPainter(pix)
    p.setRenderHint(QPainter.RenderHint.Antialiasing, True)
    p.setBrush(QColor(17, 21, 32))
    p.setPen(QColor(129, 140, 248, 180))
    p.drawRoundedRect(4, 4, 56, 56, 16, 16)

    grad = QConicalGradient(QPointF(32, 32), 45)
    grad.setColorAt(0.0, QColor("#38BDF8"))
    grad.setColorAt(0.4, QColor("#818CF8"))
    grad.setColorAt(0.75, QColor("#C084FC"))
    grad.setColorAt(1.0, QColor("#38BDF8"))
    p.setBrush(QBrush(grad))
    p.setPen(Qt.PenStyle.NoPen)
    p.drawEllipse(18, 18, 28, 28)
    p.end()
    return QIcon(pix)


class HudController(QObject):
    """Coordinates IPC server, Frosted Glass HUD, Aurora Overlay, Hotkeys, Tray, and optional HTTP Engine."""

    _external_event = pyqtSignal(dict)
    _click_through_signal = pyqtSignal(int)

    def __init__(self, app: QApplication) -> None:
        super().__init__()
        self.app = app
        self.ipc = HudIpcServer()
        self.hud = HudWindow()
        self.overlay = OverlayWindow()
        self._http_server: Any = None

        self.ipc.message_received.connect(self._on_ipc_message)
        self.ipc.shutdown_requested.connect(self.quit)
        self._external_event.connect(self._on_ipc_message)
        self._click_through_signal.connect(self.hud.enter_click_through)

        self.hud.pause_toggled.connect(self._on_pause_toggled)
        self.hud.stop_clicked.connect(self._on_stop_triggered)
        self.hud.overlay_mode_changed.connect(self._on_overlay_mode_changed)
        self.hud.watchdog_expired.connect(self._on_watchdog_expired)

        self.hotkeys = GlobalHotkeyFilter(self._on_hotkey_stop)
        self.hotkeys.add_noactivate_hwnd(int(self.hud.winId()))
        self.app.installNativeEventFilter(self.hotkeys)
        self.hotkeys.register()

        self._setup_tray()

    def _setup_tray(self) -> None:
        self.tray = QSystemTrayIcon(_create_tray_icon(), self.app)
        self.tray.setToolTip("Computer Use v3 (ARM64)")
        menu = QMenu()

        show_act = QAction("Show / Hide HUD", menu)
        show_act.triggered.connect(self._toggle_hud_visibility)
        menu.addAction(show_act)

        stop_act = QAction("Stop (Shift+Esc)", menu)
        stop_act.triggered.connect(self._on_stop_triggered)
        menu.addAction(stop_act)

        menu.addSeparator()
        quit_act = QAction("Quit Daemon", menu)
        quit_act.triggered.connect(self.quit)
        menu.addAction(quit_act)

        self.tray.setContextMenu(menu)
        self.tray.activated.connect(self._on_tray_activated)
        self.tray.show()

    def emit_event(self, msg: dict[str, Any]) -> None:
        """Thread-safe direct event dispatch into the Qt main thread (for engine.http_server)."""
        self._external_event.emit(msg)

    def start(self) -> bool:
        if not self.ipc.start():
            return False
        self._start_http_server()
        return True

    def _start_http_server(self) -> None:
        """Optionally host `engine.http_server` in a background thread inside this single daemon."""
        try:
            from engine import http_server  # type: ignore[import-not-found]
        except Exception:
            return
        start_fn = getattr(http_server, "start_in_thread", None)
        if callable(start_fn):
            try:
                self._http_server = start_fn(
                    hud_controller=self,
                    host=ENGINE_HTTP_HOST,
                    port=ENGINE_HTTP_PORT,
                )
            except Exception:
                self._http_server = None

    def quit(self) -> None:
        if self._http_server is not None:
            stop_fn = getattr(self._http_server, "stop", None)
            if callable(stop_fn):
                try:
                    stop_fn()
                except Exception:
                    pass
            self._http_server = None
        self.hotkeys.unregister()
        self.ipc.stop()
        self.overlay.hide()
        self.hud.hide()
        self.tray.hide()
        self.app.quit()

    def _toggle_hud_visibility(self) -> None:
        if self.hud.isVisible():
            self.hud.hide()
        else:
            self.hud.show_no_activate()

    def _on_tray_activated(self, reason: QSystemTrayIcon.ActivationReason) -> None:
        if reason == QSystemTrayIcon.ActivationReason.Trigger:
            self._toggle_hud_visibility()

    def _on_pause_toggled(self, paused: bool) -> None:
        if paused:
            self.ipc.write_control_state("paused")
            self.overlay.set_session_state("paused")
        else:
            self.ipc.write_control_state("running")
            resumed = self.hud._state if self.hud._state in ("running", "thinking") else "running"
            self.overlay.set_session_state(resumed)

    def _on_stop_triggered(self) -> None:
        self.ipc.write_control_state("stopped")
        self.overlay.set_session_state("stopped")

    def _on_hotkey_stop(self, combo: str) -> None:
        self.ipc.write_control_state("stopped")
        self.hud.set_state("stopped", f"Stopped ({combo})")
        self.hud.show_no_activate()
        self.overlay.set_session_state("stopped")

    def _on_overlay_mode_changed(self, mode: str) -> None:
        self.overlay.set_overlay_mode(mode)  # type: ignore[arg-type]

    def _on_watchdog_expired(self) -> None:
        self.overlay.set_session_state("done")

    def request_click_through(self, duration_ms: int = 550) -> None:
        """Thread-safe trigger so HTTP/engine threads can ghost the HUD before clicking."""
        self._click_through_signal.emit(int(duration_ms))

    def _on_ipc_message(self, msg: dict[str, Any]) -> None:
        mtype = msg.get("type")
        if mtype == "session_start":
            mode: OverlayMode = msg.get("overlay_mode", "full")
            self.hud.set_overlay_mode(mode)
            self.overlay.set_overlay_mode(mode)
            self.hud.handle_session_start(msg)
            self.overlay.set_session_state("running")
        elif mtype == "step_start":
            # Explicit `overlay` events are the single source of truth — do NOT duplicate highlights here.
            self.hud.handle_step_start(msg)
            if self.hud._state != "paused":
                self.overlay.set_session_state("running")
        elif mtype == "step_end":
            self.hud.handle_step_end(msg)
        elif mtype == "overlay":
            self.hud.touch_watchdog()
            if msg.get("kind") in ("ripple", "highlight", "trail"):
                self.hud.enter_click_through(500)
            self.overlay.add_effect(msg)
        elif mtype == "heartbeat":
            self.hud.touch_watchdog()
        elif mtype == "status":
            state = str(msg.get("state", "running"))
            # Don't clobber user pause with a background "thinking" transition
            if self.hud._state == "paused" and state == "thinking":
                self.hud.touch_watchdog()
                return
            self.hud.set_state(state, msg.get("message"))
            self.hud.show_no_activate()
            self.overlay.set_session_state(state)
        elif mtype == "session_end":
            state = str(msg.get("state", "done"))
            self.hud.handle_session_end(msg)
            self.overlay.set_session_state(state)


def main() -> int:
    enable_per_monitor_dpi_awareness()

    mutex_handle = acquire_singleton_mutex(HUD_MUTEX_NAME)
    if mutex_handle is None:
        return 0  # Already running

    try:
        app = QApplication(sys.argv)
        app.setQuitOnLastWindowClosed(False)

        signal.signal(signal.SIGINT, lambda *_: app.quit())

        controller = HudController(app)
        if not controller.start():
            return 1

        return app.exec()
    finally:
        release_singleton_mutex(mutex_handle)


if __name__ == "__main__":
    raise SystemExit(main())
