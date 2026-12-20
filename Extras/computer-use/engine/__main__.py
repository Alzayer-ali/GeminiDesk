"""CLI entry point for native Windows ARM64 desktop automation engine (`python -m engine`).

Automatically routes commands to the persistent job-escaped daemon at
`http://127.0.0.1:17342` (auto-starting it via `HudClient.ensure_running()` if
not already running) so multi-turn sessions stay alive with zero HUD flicker.
"""

from __future__ import annotations

import argparse
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from typing import Any

from engine import ensure_dpi_awareness, runner, screen_capture, window_ops
from engine.http_server import ENGINE_HTTP_HOST, ENGINE_HTTP_PORT
from shared.hud_client import HudClient
from shared.ipc_schema import PROTOCOL_VERSION, now_ms

ensure_dpi_awareness()

# Ensure clean UTF-8 stdin/stdout on Windows (critical for Arabic & Unicode JSON)
if hasattr(sys.stdin, "reconfigure"):
    try:
        sys.stdin.reconfigure(encoding="utf-8")
    except Exception:
        pass
if hasattr(sys.stdout, "reconfigure"):
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except Exception:
        pass

DAEMON_BASE_URL = f"http://{ENGINE_HTTP_HOST}:{ENGINE_HTTP_PORT}"


def _print_json(data: Any) -> None:
    sys.stdout.write(json.dumps(data, ensure_ascii=False, separators=(",", ":")) + "\n")
    sys.stdout.flush()


def _http_json(
    method: str,
    path: str,
    payload: dict[str, Any] | None = None,
    timeout: float = 120.0,
) -> tuple[int, Any]:
    url = f"{DAEMON_BASE_URL}{path}"
    data = (
        json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        if payload is not None
        else (b"{}" if method == "POST" else None)
    )
    headers = {"Accept": "application/json"}
    if data is not None:
        headers["Content-Type"] = "application/json; charset=utf-8"
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read().decode("utf-8")
            return resp.status, json.loads(raw) if raw.strip() else {}
    except urllib.error.HTTPError as exc:
        raw = exc.read().decode("utf-8", errors="replace")
        try:
            return exc.code, json.loads(raw)
        except Exception:
            return exc.code, {"ok": False, "error": raw or str(exc)}


def _daemon_alive(timeout: float = 0.15) -> bool:
    try:
        code, data = _http_json("GET", "/health", timeout=timeout)
        return code == 200 and bool(isinstance(data, dict) and data.get("ok"))
    except Exception:
        return False


def _ensure_daemon(timeout_s: float = 4.0) -> bool:
    if _daemon_alive(timeout=0.15):
        return True
    with HudClient(enabled=True) as hud:
        hud.ensure_running(timeout_s=timeout_s)
    deadline = time.monotonic() + timeout_s
    while time.monotonic() < deadline:
        if _daemon_alive(timeout=0.15):
            return True
        time.sleep(0.06)
    return False


def _cmd_health(_args: argparse.Namespace) -> int:
    try:
        code, data = _http_json("GET", "/health", timeout=0.5)
        _print_json(data)
        return 0 if code == 200 else 1
    except Exception:
        _print_json({"ok": False, "running": False})
        return 1


def _cmd_session(args: argparse.Namespace) -> int:
    sub = args.session_cmd
    if not _ensure_daemon(timeout_s=4.0):
        _print_json({"ok": False, "error": "Failed to connect to or start persistent engine daemon on 127.0.0.1:17342"})
        return 1

    if sub == "start":
        payload: dict[str, Any] = {
            "task": args.task,
            "overlay_mode": args.overlay_mode,
            "speed": args.speed,
        }
        if args.session_id:
            payload["session_id"] = args.session_id
        code, data = _http_json("POST", "/session/start", payload, timeout=5.0)
        _print_json(data)
        return 0 if code == 200 else 1

    if sub == "thinking":
        payload = {"message": args.message}
        code, data = _http_json("POST", "/session/thinking", payload, timeout=5.0)
        _print_json(data)
        return 0 if code == 200 else 1

    if sub == "end":
        payload = {"state": args.state}
        if args.summary is not None:
            payload["summary"] = args.summary
        code, data = _http_json("POST", "/session/end", payload, timeout=5.0)
        _print_json(data)
        return 0 if code == 200 else 1

    return 2


def _cmd_run(args: argparse.Namespace) -> int:
    raw: str | None = None
    if args.json is not None:
        raw = args.json
    elif args.file is not None:
        with open(args.file, "r", encoding="utf-8") as f:
            raw = f.read()
    elif args.stdin or not sys.stdin.isatty():
        raw = sys.stdin.read()

    if not raw or not raw.strip():
        _print_json({"status": "error", "error": "No JSON input provided (use --json, --file, or --stdin)"})
        return 2

    try:
        spec = json.loads(raw)
    except json.JSONDecodeError as exc:
        _print_json({"status": "error", "error": f"Invalid JSON: {exc}"})
        return 2

    if not isinstance(spec, dict):
        _print_json({"status": "error", "error": "Input JSON must be an object"})
        return 2

    if args.speed:
        spec["speed"] = args.speed
    if args.no_hud:
        spec["hud"] = False
    if args.overlay_mode:
        spec["overlay_mode"] = args.overlay_mode
    if args.end_session:
        spec["end_session"] = True

    if not args.local and _ensure_daemon(timeout_s=4.0):
        code, result = _http_json("POST", "/run", spec, timeout=300.0)
        _print_json(result)
        return 0 if code == 200 and isinstance(result, dict) and result.get("status") in ("done", "stopped") else 1

    # Local fallback (e.g. --local or daemon unavailable)
    result = runner.run_batch(spec)
    _print_json(result)
    return 0 if result.get("status") in ("done", "stopped") else 1


def _cmd_hud(args: argparse.Namespace) -> int:
    sub = args.hud_cmd
    with HudClient(enabled=True) as hud:
        if sub == "start":
            ok = _ensure_daemon(timeout_s=args.timeout)
            _print_json({"ok": ok, "running": ok, "http_url": DAEMON_BASE_URL if ok else None})
            return 0 if ok else 1

        if sub == "stop":
            hud.shutdown_hud()
            _print_json({"ok": True, "stopped": True})
            return 0

        if sub == "status":
            running = hud.ping(timeout_s=0.2)
            http_ok = _daemon_alive(timeout=0.15)
            ctrl = hud.get_control_state()
            _print_json({"running": running, "http_ok": http_ok, "control": ctrl})
            return 0

        if sub == "demo":
            running = _ensure_daemon(timeout_s=3.0)
            hud.reset_control()
            hud.session_start(task="Engine HUD Demo", total_steps=3, overlay_mode="full", speed_mode="smooth")
            demo_steps = [
                ("s1", 1, "highlight", "Highlight center", {"x": 520, "y": 360, "bbox": [460, 330, 120, 60]}),
                ("s2", 2, "click", "Simulated click ripple", {"x": 520, "y": 360}),
                ("s3", 3, "badge", "Type badge preview", {"x": 520, "y": 400}),
            ]
            t0 = time.perf_counter()
            stopped = False
            for sid, idx, act, lbl, tgt in demo_steps:
                if not hud.wait_if_paused():
                    stopped = True
                    break
                hud.step_start(sid, idx, act, lbl, total=3, target=tgt)
                if act == "highlight":
                    hud.overlay("highlight", x=460, y=330, bbox=[460, 330, 120, 60], text="Target Button")
                elif act == "click":
                    hud.overlay("ripple", x=520, y=360, button="left")
                elif act == "badge":
                    hud.overlay("badge", x=520, y=400, text="Hello ARM64!")
                time.sleep(0.35)
                hud.step_end(sid, "ok", latency_ms=12.5)
            total_ms = round((time.perf_counter() - t0) * 1000.0, 2)
            hud.session_end("stopped" if stopped else "done", summary="Demo complete", total_ms=total_ms)
            _print_json({"ok": True, "hud_running": running, "stopped": stopped, "total_ms": total_ms})
            return 0

        if sub == "emit":
            payload: dict[str, Any]
            if args.json is not None:
                payload = json.loads(args.json)
            elif args.stdin or (args.type is None and not sys.stdin.isatty()):
                payload = json.loads(sys.stdin.read())
            elif args.type is not None:
                payload = {
                    "v": PROTOCOL_VERSION,
                    "type": args.type,
                    "ts": now_ms(),
                }
                if args.session_id:
                    payload["session_id"] = args.session_id
                if args.task:
                    payload["task"] = args.task
                if args.state:
                    payload["state"] = args.state
                if args.summary:
                    payload["summary"] = args.summary
                if args.overlay_mode:
                    payload["overlay_mode"] = args.overlay_mode
                if args.message:
                    payload["message"] = args.message
            else:
                _print_json({"ok": False, "error": "Provide --json, --stdin, or --type"})
                return 2

            if "v" not in payload:
                payload["v"] = PROTOCOL_VERSION
            if "ts" not in payload:
                payload["ts"] = now_ms()
            if args.ensure:
                _ensure_daemon(timeout_s=3.0)
            sent = hud.send_raw(payload)
            _print_json({"ok": sent, "type": payload.get("type")})
            return 0

    return 2


def _cmd_snapshot(args: argparse.Namespace) -> int:
    region = None
    if args.region:
        parts = [int(p.strip()) for p in args.region.split(",")]
        if len(parts) != 4:
            _print_json({"status": "error", "error": "--region must be x,y,w,h"})
            return 2
        region = parts

    payload: dict[str, Any] = {
        "path": args.path,
        "region": region,
        "hwnd": args.hwnd,
        "virtual": args.virtual,
        "max_width": args.max_width,
        "format": args.format,
        "quality": args.quality,
        "windows": args.windows,
    }
    if not args.local and _ensure_daemon(timeout_s=3.0):
        code, data = _http_json("POST", "/snapshot", payload, timeout=15.0)
        _print_json(data)
        return 0 if code == 200 else 1

    cap = screen_capture.capture_screen(
        path=args.path,
        region=region,
        hwnd=args.hwnd,
        virtual=args.virtual,
        max_width=args.max_width,
        fmt=args.format,
        quality=args.quality,
    )
    if args.windows:
        cap["active_window"] = window_ops.active_window()
        cap["windows"] = window_ops.list_windows()
    _print_json(cap)
    return 0


def _cmd_windows(args: argparse.Namespace) -> int:
    if not args.local and _ensure_daemon(timeout_s=3.0):
        qs = urllib.parse.urlencode({
            "active": "1" if args.active else "0",
            "no_minimized": "1" if args.no_minimized else "0",
        })
        code, data = _http_json("GET", f"/windows?{qs}", timeout=5.0)
        _print_json(data)
        return 0 if code == 200 else 1

    if args.active:
        _print_json(window_ops.active_window())
    else:
        _print_json(window_ops.list_windows(include_minimized=not args.no_minimized))
    return 0


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog="python -m engine", description="Native ARM64 Desktop Automation Engine v3")
    sub = p.add_subparsers(dest="cmd", required=True)

    # health
    p_health = sub.add_parser("health", help="Query persistent daemon health without starting it")
    p_health.set_defaults(func=_cmd_health)

    # session
    p_sess = sub.add_parser("session", help="Manage persistent multi-turn HUD sessions")
    sess_sub = p_sess.add_subparsers(dest="session_cmd", required=True)

    p_sstart = sess_sub.add_parser("start", help="Start a persistent session (resets control once)")
    p_sstart.add_argument("--task", default="Desktop Automation")
    p_sstart.add_argument("--overlay-mode", choices=["full", "highlights_only", "off"], default="full")
    p_sstart.add_argument("--speed", choices=["turbo", "smooth"], default="smooth")
    p_sstart.add_argument("--session-id", default=None)

    p_sthink = sess_sub.add_parser("thinking", help="Transition HUD smoothly to Thinking state")
    p_sthink.add_argument("--message", default="Thinking…")

    p_send = sess_sub.add_parser("end", help="End the persistent session cleanly")
    p_send.add_argument("--state", choices=["done", "stopped", "error"], default="done")
    p_send.add_argument("--summary", default=None)
    p_sess.set_defaults(func=_cmd_session)

    # run
    p_run = sub.add_parser("run", help="Execute a JSON action batch via persistent daemon")
    p_run.add_argument("--json", dest="json", default=None, help="Inline JSON batch payload")
    p_run.add_argument("--file", dest="file", default=None, help="Path to JSON batch file")
    p_run.add_argument("--stdin", action="store_true", help="Read JSON batch from stdin (UTF-8)")
    p_run.add_argument("--speed", choices=["turbo", "smooth"], default=None, help="Override speed mode")
    p_run.add_argument("--no-hud", action="store_true", help="Disable HUD telemetry")
    p_run.add_argument("--overlay-mode", choices=["full", "highlights_only", "off"], default=None)
    p_run.add_argument("--end-session", action="store_true", help="End HUD session after this batch")
    p_run.add_argument("--local", action="store_true", help="Run in-process instead of via HTTP daemon")
    p_run.set_defaults(func=_cmd_run)

    # hud
    p_hud = sub.add_parser("hud", help="Control or emit events to the persistent HUD")
    hud_sub = p_hud.add_subparsers(dest="hud_cmd", required=True)

    p_hstart = hud_sub.add_parser("start", help="Ensure persistent HUD + HTTP daemon is running")
    p_hstart.add_argument("--timeout", type=float, default=4.0)

    hud_sub.add_parser("stop", help="Stop the persistent HUD daemon")
    hud_sub.add_parser("status", help="Check HUD + HTTP daemon status and control state")
    hud_sub.add_parser("demo", help="Run a non-destructive HUD visual demo")

    p_hemit = hud_sub.add_parser("emit", help="Emit a single telemetry/overlay event to HUD")
    p_hemit.add_argument("--json", default=None, help="JSON event payload")
    p_hemit.add_argument("--stdin", action="store_true", help="Read JSON event from stdin")
    p_hemit.add_argument("--ensure", action="store_true", help="Ensure HUD is running before emitting")
    p_hemit.add_argument("--type", default=None, help="Event type (session_start, step_start, overlay, session_end, ...)")
    p_hemit.add_argument("--session-id", default=None)
    p_hemit.add_argument("--task", default=None)
    p_hemit.add_argument("--state", default=None)
    p_hemit.add_argument("--summary", default=None)
    p_hemit.add_argument("--overlay-mode", default=None)
    p_hemit.add_argument("--message", default=None)
    p_hud.set_defaults(func=_cmd_hud)

    # snapshot
    p_snap = sub.add_parser("snapshot", help="Fast GDI BitBlt screenshot")
    p_snap.add_argument("--path", default=None)
    p_snap.add_argument("--region", default=None, help="x,y,w,h")
    p_snap.add_argument("--hwnd", type=int, default=None)
    p_snap.add_argument("--virtual", action="store_true")
    p_snap.add_argument("--max-width", type=int, default=None)
    p_snap.add_argument("--format", choices=["jpeg", "png"], default="jpeg")
    p_snap.add_argument("--quality", type=int, default=85)
    p_snap.add_argument("--windows", action="store_true", help="Include active & visible windows")
    p_snap.add_argument("--local", action="store_true", help="Capture in-process instead of via HTTP daemon")
    p_snap.set_defaults(func=_cmd_snapshot)

    # windows
    p_win = sub.add_parser("windows", help="List visible top-level windows (cloaked filtered)")
    p_win.add_argument("--active", action="store_true", help="Return only the active foreground window")
    p_win.add_argument("--no-minimized", action="store_true")
    p_win.add_argument("--local", action="store_true", help="Query in-process instead of via HTTP daemon")
    p_win.set_defaults(func=_cmd_windows)

    return p


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main())
