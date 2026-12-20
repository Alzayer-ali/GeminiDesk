"""Zero-dependency, sub-millisecond UDP HUD client and control poller.

Used by the automation engine and CLI to stream telemetry & overlay events to
the persistent PyQt6 HUD without ever blocking or raising on UI unavailability.
"""

from __future__ import annotations

import json
import os
import socket
import subprocess
import sys
import time
import uuid
from pathlib import Path
from typing import Any, Literal

from .ipc_schema import (
    CONTROL_FILE_PATH,
    HUD_HOST,
    HUD_UDP_PORT,
    HudStatusState,
    OverlayKind,
    OverlayMode,
    SpeedMode,
    make_control_payload,
    make_heartbeat,
    make_overlay,
    make_ping,
    make_session_end,
    make_session_start,
    make_shutdown,
    make_status,
    make_step_end,
    make_step_start,
)

PROJECT_ROOT = Path(__file__).resolve().parent.parent


def _resolve_pythonw() -> str:
    """Return native ARM64 pythonw.exe alongside current interpreter if available."""
    exe = Path(sys.executable)
    pythonw = exe.with_name("pythonw.exe")
    if pythonw.exists():
        return str(pythonw)
    return str(exe)


def atomic_write_json(path: str, payload: dict[str, Any]) -> None:
    """Atomically write JSON to `path` so readers never see partial content."""
    tmp_path = f"{path}.{os.getpid()}.{time.time_ns()}.tmp"
    data = json.dumps(payload, separators=(",", ":"))
    try:
        with open(tmp_path, "w", encoding="utf-8") as f:
            f.write(data)
        os.replace(tmp_path, path)
    except OSError:
        try:
            with open(path, "w", encoding="utf-8") as f:
                f.write(data)
        except OSError:
            pass
    finally:
        if os.path.exists(tmp_path):
            try:
                os.remove(tmp_path)
            except OSError:
                pass


class HudClient:
    """Non-blocking UDP emitter + atomic control state reader for the CUA HUD."""

    def __init__(
        self,
        session_id: str | None = None,
        task: str = "Desktop Task",
        total_steps: int | None = None,
        overlay_mode: OverlayMode = "full",
        speed_mode: SpeedMode = "turbo",
        control_port: int | None = None,
        host: str = HUD_HOST,
        port: int = HUD_UDP_PORT,
        control_file: str = CONTROL_FILE_PATH,
        enabled: bool = True,
    ) -> None:
        self.session_id = session_id or f"s-{uuid.uuid4().hex[:8]}"
        self.task = task
        self.total_steps = total_steps
        self.overlay_mode: OverlayMode = overlay_mode
        self.speed_mode: SpeedMode = speed_mode
        self.control_port = control_port
        self.host = host
        self.port = port
        self.control_file = control_file
        self.enabled = enabled

        self._sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self._sock.setblocking(False)

    def close(self) -> None:
        try:
            self._sock.close()
        except OSError:
            pass

    def __enter__(self) -> HudClient:
        return self

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        self.close()

    def send_raw(self, payload: dict[str, Any]) -> bool:
        """Fire-and-forget UDP send (<0.15ms). Never raises."""
        if not self.enabled:
            return False
        try:
            data = json.dumps(payload, separators=(",", ":")).encode("utf-8")
            self._sock.sendto(data, (self.host, self.port))
            return True
        except OSError:
            return False

    def ping(self, timeout_s: float = 0.25) -> bool:
        """Check whether the HUD daemon is alive and responding on UDP."""
        if not self.enabled:
            return False
        reply_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            reply_sock.bind((self.host, 0))
            reply_port = reply_sock.getsockname()[1]
            reply_sock.settimeout(timeout_s)
            self.send_raw(make_ping(reply_port=reply_port))
            data, _ = reply_sock.recvfrom(1024)
            parsed = json.loads(data.decode("utf-8"))
            return parsed.get("type") == "pong"
        except (OSError, ValueError):
            return False
        finally:
            try:
                reply_sock.close()
            except OSError:
                pass

    def _spawn_job_escaped_windows(self, pythonw: str, root_str: str) -> bool:
        """Spawn `pythonw -m ui` outside the caller's Windows Job Object via WMI.

        WMI (`WmiPrvSE.exe`) creates the process in Session 1 (`WinSta0\\Default`)
        detached from any parent `KILL_ON_JOB_CLOSE` job object, so the persistent
        HUD + HTTP daemon survives when the calling shell exits.
        """
        ps_pyw = pythonw.replace("'", "''")
        ps_cwd = root_str.replace("'", "''")
        ps_script = (
            f"$cmd = '\"{ps_pyw}\" -m ui'; "
            f"$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create "
            f"-Arguments @{{ CommandLine = $cmd; CurrentDirectory = '{ps_cwd}' }}; "
            f"exit ([int]$r.ReturnValue)"
        )
        try:
            proc = subprocess.run(
                [
                    "powershell.exe",
                    "-NoProfile",
                    "-NonInteractive",
                    "-WindowStyle",
                    "Hidden",
                    "-Command",
                    ps_script,
                ],
                cwd=root_str,
                stdin=subprocess.DEVNULL,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
                creationflags=subprocess.CREATE_NO_WINDOW,
                timeout=4.0,
                check=False,
            )
            if proc.returncode == 0:
                return True
        except (OSError, subprocess.SubprocessError):
            pass
        return False

    def ensure_running(self, timeout_s: float = 4.0) -> bool:
        """Launch the persistent job-escaped HUD daemon silently if not already listening."""
        if not self.enabled:
            return False
        if self.ping(timeout_s=0.12):
            return True

        pythonw = _resolve_pythonw()
        root_str = str(PROJECT_ROOT)
        launched = False

        if os.name == "nt":
            launched = self._spawn_job_escaped_windows(pythonw, root_str)

        if not launched:
            env = os.environ.copy()
            existing_pp = env.get("PYTHONPATH", "")
            if root_str not in existing_pp.split(os.pathsep):
                env["PYTHONPATH"] = (
                    f"{root_str}{os.pathsep}{existing_pp}" if existing_pp else root_str
                )

            base_flags = 0
            if os.name == "nt":
                base_flags = (
                    subprocess.DETACHED_PROCESS
                    | subprocess.CREATE_NEW_PROCESS_GROUP
                    | subprocess.CREATE_NO_WINDOW
                )

            # Try CREATE_BREAKAWAY_FROM_JOB first, then plain detached fallback
            flag_candidates = (
                [base_flags | 0x01000000, base_flags] if os.name == "nt" else [0]
            )
            for flags in flag_candidates:
                try:
                    subprocess.Popen(
                        [pythonw, "-m", "ui"],
                        cwd=root_str,
                        env=env,
                        stdin=subprocess.DEVNULL,
                        stdout=subprocess.DEVNULL,
                        stderr=subprocess.DEVNULL,
                        creationflags=flags,
                        close_fds=True,
                    )
                    launched = True
                    break
                except OSError:
                    continue

        if not launched:
            return False

        deadline = time.monotonic() + timeout_s
        while time.monotonic() < deadline:
            if self.ping(timeout_s=0.12):
                return True
            time.sleep(0.08)
        return False

    def shutdown_hud(self) -> bool:
        """Ask the background HUD daemon to exit cleanly."""
        return self.send_raw(make_shutdown())

    def reset_control(self) -> None:
        """Reset shared control state to `running` before starting a new task."""
        atomic_write_json(self.control_file, make_control_payload("running", seq=0))

    def get_control_state(self) -> dict[str, Any]:
        """Read current control state in <0.05ms."""
        try:
            with open(self.control_file, "r", encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict) and "state" in data:
                return data
        except (OSError, ValueError):
            pass
        return {"state": "running", "seq": 0, "ts": 0}

    def is_paused(self) -> bool:
        return self.get_control_state().get("state") == "paused"

    def is_stopped(self) -> bool:
        return self.get_control_state().get("state") == "stopped"

    def wait_if_paused(self, poll_interval_s: float = 0.05) -> bool:
        """Block while paused. Returns True when running, False if stopped."""
        while True:
            state = self.get_control_state().get("state", "running")
            if state == "stopped":
                return False
            if state != "paused":
                return True
            time.sleep(poll_interval_s)

    def session_start(
        self,
        task: str | None = None,
        total_steps: int | None = None,
        overlay_mode: OverlayMode | None = None,
        speed_mode: SpeedMode | None = None,
    ) -> bool:
        if task is not None:
            self.task = task
        if total_steps is not None:
            self.total_steps = total_steps
        if overlay_mode is not None:
            self.overlay_mode = overlay_mode
        if speed_mode is not None:
            self.speed_mode = speed_mode
        return self.send_raw(
            make_session_start(
                session_id=self.session_id,
                task=self.task,
                total_steps=self.total_steps,
                overlay_mode=self.overlay_mode,
                speed_mode=self.speed_mode,
                control_port=self.control_port,
            )
        )

    def step_start(
        self,
        step_id: str,
        index: int,
        action: str,
        label: str,
        total: int | None = None,
        target: dict[str, Any] | None = None,
        sensitive: bool = False,
    ) -> bool:
        return self.send_raw(
            make_step_start(
                session_id=self.session_id,
                step_id=step_id,
                index=index,
                action=action,
                label=label,
                total=total if total is not None else self.total_steps,
                target=target,
                sensitive=sensitive,
            )
        )

    def step_end(
        self,
        step_id: str,
        status: Literal["ok", "error", "skipped"] = "ok",
        latency_ms: float = 0.0,
        detail: str | None = None,
    ) -> bool:
        return self.send_raw(
            make_step_end(
                session_id=self.session_id,
                step_id=step_id,
                status=status,
                latency_ms=latency_ms,
                detail=detail,
            )
        )

    def overlay(
        self,
        kind: OverlayKind,
        x: int = 0,
        y: int = 0,
        bbox: list[int] | tuple[int, int, int, int] | None = None,
        x2: int | None = None,
        y2: int | None = None,
        text: str | None = None,
        button: Literal["left", "right", "double"] = "left",
        duration_ms: int | None = None,
    ) -> bool:
        return self.send_raw(
            make_overlay(
                kind=kind,
                x=x,
                y=y,
                bbox=bbox,
                x2=x2,
                y2=y2,
                text=text,
                button=button,
                duration_ms=duration_ms,
            )
        )

    def status(
        self,
        state: HudStatusState,
        message: str | None = None,
    ) -> bool:
        return self.send_raw(
            make_status(session_id=self.session_id, state=state, message=message)
        )

    def thinking(self, message: str = "Thinking…") -> bool:
        """Transition HUD to smooth between-turn thinking state (keeps border & pill alive)."""
        return self.status("thinking", message)

    def heartbeat(self) -> bool:
        """Reset the HUD's 60s inactivity safety watchdog."""
        return self.send_raw(make_heartbeat(session_id=self.session_id))

    def session_end(
        self,
        state: Literal["done", "stopped", "error"] = "done",
        summary: str | None = None,
        total_ms: float | None = None,
    ) -> bool:
        return self.send_raw(
            make_session_end(
                session_id=self.session_id,
                state=state,
                summary=summary,
                total_ms=total_ms,
            )
        )
