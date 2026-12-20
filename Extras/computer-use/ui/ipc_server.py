"""Non-blocking Qt UDP IPC server and atomic control-file manager."""

from __future__ import annotations

import json
import os
import socket
from typing import Any

from PyQt6.QtCore import QObject, pyqtSignal
from PyQt6.QtNetwork import QHostAddress, QUdpSocket

from shared.hud_client import atomic_write_json
from shared.ipc_schema import (
    CONTROL_FILE_PATH,
    HUD_HOST,
    HUD_UDP_PORT,
    PROTOCOL_VERSION,
    ControlState,
    make_control_payload,
    now_ms,
)


class HudIpcServer(QObject):
    """Listens on localhost UDP 17341 and manages bidirectional control state."""

    message_received = pyqtSignal(dict)
    shutdown_requested = pyqtSignal()

    def __init__(
        self,
        host: str = HUD_HOST,
        port: int = HUD_UDP_PORT,
        control_file: str = CONTROL_FILE_PATH,
        parent: QObject | None = None,
    ) -> None:
        super().__init__(parent)
        self.host = host
        self.port = port
        self.control_file = control_file
        self._seq = 0
        self._control_port: int | None = None
        self._push_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self._push_sock.setblocking(False)

        self._udp = QUdpSocket(self)
        self._udp.readyRead.connect(self._on_ready_read)

    def start(self) -> bool:
        ok = self._udp.bind(
            QHostAddress(self.host),
            self.port,
            QUdpSocket.BindFlag.ShareAddress | QUdpSocket.BindFlag.ReuseAddressHint,
        )
        return bool(ok)

    def stop(self) -> None:
        try:
            self._udp.close()
        except Exception:
            pass
        try:
            self._push_sock.close()
        except OSError:
            pass

    def set_engine_control_port(self, port: int | None) -> None:
        self._control_port = int(port) if port else None

    def write_control_state(self, state: ControlState) -> None:
        """Atomically update control file and optionally push UDP command to engine."""
        self._seq += 1
        payload = make_control_payload(state, seq=self._seq)
        atomic_write_json(self.control_file, payload)

        if self._control_port:
            cmd = "resume" if state == "running" else ("pause" if state == "paused" else "stop")
            msg = json.dumps(
                {"v": PROTOCOL_VERSION, "cmd": cmd, "state": state, "seq": self._seq, "ts": now_ms()},
                separators=(",", ":"),
            ).encode("utf-8")
            try:
                self._push_sock.sendto(msg, (self.host, self._control_port))
            except OSError:
                pass

    def _on_ready_read(self) -> None:
        while self._udp.hasPendingDatagrams():
            size = self._udp.pendingDatagramSize()
            if size <= 0:
                self._udp.readDatagram(1)
                continue
            data, sender_host, _sender_port = self._udp.readDatagram(size)
            try:
                msg: dict[str, Any] = json.loads(data.decode("utf-8"))
            except (UnicodeDecodeError, ValueError):
                continue
            if not isinstance(msg, dict):
                continue

            msg_type = msg.get("type")
            if msg_type == "ping":
                reply_port = msg.get("reply_port")
                if isinstance(reply_port, int) and reply_port > 0:
                    pong = json.dumps(
                        {"v": PROTOCOL_VERSION, "type": "pong", "pid": os.getpid(), "ts": now_ms()},
                        separators=(",", ":"),
                    ).encode("utf-8")
                    self._udp.writeDatagram(pong, sender_host, reply_port)
                continue

            if msg_type == "shutdown":
                self.shutdown_requested.emit()
                continue

            if msg_type == "session_start":
                self.set_engine_control_port(msg.get("control_port"))

            self.message_received.emit(msg)
