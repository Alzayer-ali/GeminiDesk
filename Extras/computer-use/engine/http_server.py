"""Persistent local HTTP JSON server for the native ARM64 automation engine.

Hosted on `http://127.0.0.1:17342` (either inside the persistent job-escaped
`pythonw.exe -m ui` daemon via `start_in_thread()`, or standalone via
`python -m engine.http_server`).

Eliminates Python/PowerShell cold-start (~150ms) and PowerShell 5.1 ASCII pipe
corruption while maintaining a single persistent multi-turn HUD session.
"""

from __future__ import annotations

import json
import os
import platform
import threading
import time
import urllib.parse
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Any

from engine import __version__, ensure_dpi_awareness, runner, screen_capture, window_ops
from shared.hud_client import HudClient
from shared.ipc_schema import OverlayMode, PROTOCOL_VERSION, SpeedMode, now_ms

ensure_dpi_awareness()

ENGINE_HTTP_HOST: str = "127.0.0.1"
ENGINE_HTTP_PORT: int = 17342


class EngineSessionState:
    """Thread-safe persistent multi-turn session & batch executor."""

    def __init__(self, hud_controller: Any = None) -> None:
        self.hud_controller = hud_controller
        self.hud = HudClient(enabled=True)
        self._state_lock = threading.Lock()
        self._run_lock = threading.Lock()

        self.session_active: bool = False
        self.session_id: str | None = None
        self.task: str = "Desktop Automation"
        self.overlay_mode: OverlayMode = "full"
        self.speed: SpeedMode = "smooth"
        self.session_t0: float = 0.0
        self.step_counter: int = 0

    def close(self) -> None:
        self.hud.close()

    def health(self) -> dict[str, Any]:
        ctrl = self.hud.get_control_state()
        with self._state_lock:
            return {
                "ok": True,
                "pid": os.getpid(),
                "arch": platform.machine(),
                "version": __version__,
                "session_active": self.session_active,
                "session_id": self.session_id,
                "task": self.task if self.session_active else None,
                "control_state": ctrl.get("state", "running"),
                "control": ctrl,
            }

    def session_start(self, payload: dict[str, Any]) -> dict[str, Any]:
        task = str(payload.get("task") or "Desktop Automation")
        ov_raw = str(payload.get("overlay_mode") or "full").lower()
        overlay_mode: OverlayMode = (
            ov_raw if ov_raw in ("full", "highlights_only", "off") else "full"  # type: ignore[assignment]
        )
        sp_raw = str(payload.get("speed") or "smooth").lower()
        speed: SpeedMode = "turbo" if sp_raw == "turbo" else "smooth"
        sid = str(payload.get("session_id") or f"s-{uuid.uuid4().hex[:8]}")

        # Reset control file ONCE at explicit session start
        self.hud.reset_control()

        with self._state_lock:
            self.session_active = True
            self.session_id = sid
            self.task = task
            self.overlay_mode = overlay_mode
            self.speed = speed
            self.session_t0 = time.perf_counter()
            self.step_counter = 0
            self.hud.session_id = sid

        self.hud.session_start(
            task=task,
            overlay_mode=overlay_mode,
            speed_mode=speed,
        )
        return {
            "ok": True,
            "session_id": sid,
            "task": task,
            "overlay_mode": overlay_mode,
            "speed": speed,
            "control_state": self.hud.get_control_state().get("state", "running"),
        }

    def session_thinking(self, payload: dict[str, Any]) -> dict[str, Any]:
        message = str(payload.get("message") or "Thinking…")
        ctrl = self.hud.get_control_state()
        if ctrl.get("state") != "stopped":
            self.hud.status("thinking", message=message)  # type: ignore[arg-type]
        return {
            "ok": True,
            "state": "thinking",
            "message": message,
            "session_active": self.session_active,
            "control_state": ctrl.get("state", "running"),
        }

    def session_end(self, payload: dict[str, Any]) -> dict[str, Any]:
        raw_state = str(payload.get("state") or "done").lower()
        state = raw_state if raw_state in ("done", "stopped", "error") else "done"
        summary = payload.get("summary")

        with self._state_lock:
            total_ms = round((time.perf_counter() - self.session_t0) * 1000.0, 2) if self.session_t0 else 0.0
            self.session_active = False
            self.session_t0 = 0.0

        self.hud.session_end(
            state=state,  # type: ignore[arg-type]
            summary=str(summary) if summary is not None else None,
            total_ms=total_ms,
        )
        return {
            "ok": True,
            "state": state,
            "summary": summary,
            "total_ms": total_ms,
        }

    def run(self, payload: dict[str, Any]) -> dict[str, Any]:
        with self._run_lock:
            hud_enabled = bool(payload.get("hud", True))
            steps = list(payload.get("steps", []))

            # Check Stop BEFORE starting anything (catches Stop / Shift+Esc during LLM thinking)
            if hud_enabled and self.hud.is_stopped():
                with self._state_lock:
                    self.session_active = False
                    task = str(payload.get("task") or self.task)
                return {
                    "status": "stopped",
                    "task": task,
                    "total_ms": 0.0,
                    "steps_completed": 0,
                    "steps_total": len(steps),
                    "results": [],
                }

            spec = dict(payload)
            with self._state_lock:
                if not self.session_active and hud_enabled:
                    # Auto-start session WITHOUT resetting control so prior Stop is never wiped
                    self.session_active = True
                    self.session_id = str(spec.get("session_id") or f"s-{uuid.uuid4().hex[:8]}")
                    self.task = str(spec.get("task") or "Desktop Automation")
                    ov_raw = str(spec.get("overlay_mode") or "full").lower()
                    self.overlay_mode = (
                        ov_raw if ov_raw in ("full", "highlights_only", "off") else "full"  # type: ignore[assignment]
                    )
                    sp_raw = str(spec.get("speed") or "smooth").lower()
                    self.speed = "turbo" if sp_raw == "turbo" else "smooth"
                    if self.hud_controller is not None and any(
                        str(s.get("action", "")).lower()
                        in ("click", "double_click", "right_click", "move", "drag", "scroll")
                        for s in spec.get("steps", [])
                    ):
                        try:
                            self.hud_controller.request_click_through(600)
                        except Exception:
                            pass
                    self.session_t0 = time.perf_counter()
                    self.step_counter = 0
                    self.hud.session_id = self.session_id
                    self.hud.session_start(
                        task=self.task,
                        overlay_mode=self.overlay_mode,
                        speed_mode=self.speed,
                    )

                spec.setdefault("task", self.task)
                spec.setdefault("speed", self.speed)
                spec.setdefault("overlay_mode", self.overlay_mode)
                step_offset = self.step_counter

            end_session = bool(spec.get("end_session", False))
            res = runner.run_batch(
                spec,
                hud=self.hud,
                manage_session=False,
                reset_control=False,
                end_session=end_session,
                transition_to_thinking=(not end_session),
                step_offset=step_offset,
            )

            with self._state_lock:
                self.step_counter += int(res.get("steps_completed", 0))
                if end_session or res.get("status") == "stopped":
                    self.session_active = False
                    self.session_t0 = 0.0

            return res

    def snapshot(self, payload: dict[str, Any]) -> dict[str, Any]:
        region = payload.get("region")
        hwnd = payload.get("hwnd")
        max_w = payload["max_width"] if "max_width" in payload else (None if (region or hwnd) else 960)
        cap = screen_capture.capture_screen(
            path=payload.get("path"),
            region=region,
            hwnd=hwnd,
            virtual=bool(payload.get("virtual", False)),
            max_width=max_w,
            fmt=str(payload.get("format") or payload.get("fmt") or "jpeg"),
            quality=int(payload.get("quality", 85)),
        )
        if payload.get("windows"):
            cap["active_window"] = window_ops.active_window()
            cap["windows"] = window_ops.list_windows()
        return cap

    def windows(self, active: bool = False, include_minimized: bool = True) -> Any:
        if active:
            return window_ops.active_window()
        return window_ops.list_windows(include_minimized=include_minimized)

    def hud_emit(self, payload: dict[str, Any]) -> dict[str, Any]:
        msg = dict(payload)
        msg.setdefault("v", PROTOCOL_VERSION)
        msg.setdefault("ts", now_ms())
        sent = self.hud.send_raw(msg)
        return {"ok": sent, "type": msg.get("type")}


class _ReusableThreadingHTTPServer(ThreadingHTTPServer):
    allow_reuse_address = True
    daemon_threads = True


def _make_handler(state: EngineSessionState, on_shutdown: Any = None) -> type[BaseHTTPRequestHandler]:
    class _Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, format: str, *args: Any) -> None:
            # Silence stderr logging (critical under pythonw.exe where stderr is None)
            return

        def _send_json(self, code: int, data: Any) -> None:
            body = json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Connection", "close")
            self.end_headers()
            self.wfile.write(body)

        def _read_json_body(self) -> dict[str, Any]:
            length_str = self.headers.get("Content-Length")
            if not length_str:
                return {}
            length = int(length_str)
            if length <= 0:
                return {}
            raw = self.rfile.read(length).decode("utf-8")
            if not raw.strip():
                return {}
            parsed = json.loads(raw)
            if not isinstance(parsed, dict):
                raise ValueError("JSON body must be an object")
            return parsed

        def do_GET(self) -> None:
            parsed = urllib.parse.urlsplit(self.path)
            path = parsed.path.rstrip("/") or "/"
            qs = urllib.parse.parse_qs(parsed.query)

            try:
                if path == "/health":
                    self._send_json(200, state.health())
                elif path == "/windows":
                    active = qs.get("active", ["0"])[0].lower() in ("1", "true", "yes")
                    no_min = qs.get("no_minimized", ["0"])[0].lower() in ("1", "true", "yes")
                    self._send_json(200, state.windows(active=active, include_minimized=not no_min))
                else:
                    self._send_json(404, {"ok": False, "error": f"Unknown GET endpoint: {path}"})
            except Exception as exc:
                self._send_json(500, {"ok": False, "error": f"{type(exc).__name__}: {exc}"})

        def do_POST(self) -> None:
            parsed = urllib.parse.urlsplit(self.path)
            path = parsed.path.rstrip("/") or "/"

            try:
                payload = self._read_json_body()
            except Exception as exc:
                self._send_json(400, {"ok": False, "error": f"Invalid UTF-8 JSON body: {exc}"})
                return

            try:
                if path == "/session/start":
                    self._send_json(200, state.session_start(payload))
                elif path == "/session/thinking":
                    self._send_json(200, state.session_thinking(payload))
                elif path == "/session/end":
                    self._send_json(200, state.session_end(payload))
                elif path == "/run":
                    res = state.run(payload)
                    self._send_json(200, res)
                elif path == "/snapshot":
                    self._send_json(200, state.snapshot(payload))
                elif path == "/hud/emit":
                    self._send_json(200, state.hud_emit(payload))
                elif path == "/shutdown":
                    self._send_json(200, {"ok": True, "shutting_down": True})
                    if on_shutdown is not None:
                        threading.Thread(target=on_shutdown, daemon=True).start()
                else:
                    self._send_json(404, {"ok": False, "error": f"Unknown POST endpoint: {path}"})
            except Exception as exc:
                self._send_json(500, {"ok": False, "error": f"{type(exc).__name__}: {exc}"})

    return _Handler


class EngineHttpServer:
    """Lifecycle handle for the threaded local HTTP engine server."""

    def __init__(
        self,
        hud_controller: Any = None,
        host: str = ENGINE_HTTP_HOST,
        port: int = ENGINE_HTTP_PORT,
    ) -> None:
        self.host = host
        self.port = port
        self.state = EngineSessionState(hud_controller=hud_controller)
        self._server: _ReusableThreadingHTTPServer | None = None
        self._thread: threading.Thread | None = None

    def start(self) -> None:
        handler_cls = _make_handler(self.state, on_shutdown=self.stop)
        self._server = _ReusableThreadingHTTPServer((self.host, self.port), handler_cls)
        self._thread = threading.Thread(
            target=self._server.serve_forever,
            kwargs={"poll_interval": 0.2},
            name="EngineHttpServer",
            daemon=True,
        )
        self._thread.start()

    def stop(self) -> None:
        srv = self._server
        self._server = None
        if srv is not None:
            try:
                srv.shutdown()
            except Exception:
                pass
            try:
                srv.server_close()
            except Exception:
                pass
        self.state.close()


def start_in_thread(
    hud_controller: Any = None,
    host: str = ENGINE_HTTP_HOST,
    port: int = ENGINE_HTTP_PORT,
) -> EngineHttpServer | None:
    """Start the HTTP engine server in a background daemon thread.

    Designed to be called by `ui/__main__.py` inside `HudController.start()`.
    Returns an `EngineHttpServer` handle (with `.stop()`), or `None` if the
    port is already occupied.
    """
    srv = EngineHttpServer(hud_controller=hud_controller, host=host, port=port)
    try:
        srv.start()
        return srv
    except OSError:
        srv.state.close()
        return None


def main() -> int:
    srv = EngineHttpServer()
    srv.start()
    try:
        while srv._thread is not None and srv._thread.is_alive():
            srv._thread.join(timeout=0.5)
    except KeyboardInterrupt:
        pass
    finally:
        srv.stop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
