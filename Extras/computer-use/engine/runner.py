"""Single-invocation JSON batch runner with live HUD telemetry & Pause/Stop safety."""

from __future__ import annotations

import time
from typing import Any

from engine import ensure_dpi_awareness, screen_capture, win32_input, window_ops
from engine.win32_input import StoppedError
from shared.hud_client import HudClient
from shared.ipc_schema import OverlayMode, SpeedMode

ensure_dpi_awareness()


def _step_label(step: dict[str, Any]) -> str:
    if step.get("label"):
        return str(step["label"])
    act = str(step.get("action", "")).lower()
    if act in ("click", "double_click", "right_click", "move"):
        return f"{act} ({step.get('x')}, {step.get('y')})"
    if act == "drag":
        return f"drag ({step.get('x1')},{step.get('y1')})→({step.get('x2')},{step.get('y2')})"
    if act == "scroll":
        return f"scroll dy={step.get('dy', 0)} dx={step.get('dx', 0)}"
    if act in ("type", "paste"):
        if step.get("sensitive"):
            return f"{act} ••••••"
        txt = str(step.get("text", ""))
        preview = (txt[:28] + "…") if len(txt) > 28 else txt
        preview = preview.replace("\n", "↵")
        return f'{act} "{preview}"'
    if act == "hotkey":
        return f"hotkey {step.get('keys')}"
    if act == "key":
        return f"key {step.get('name') or step.get('key')}"
    if act == "wait":
        ms = step.get("ms", step.get("duration_ms", 0))
        return f"wait {ms}ms"
    if act in ("focus_window", "wait_window", "window_action"):
        target = step.get("title") or step.get("process") or step.get("target") or step.get("hwnd")
        return f"{act} {target}"
    if act == "launch":
        return f"launch {step.get('command')}"
    return act or "step"


def _step_target(step: dict[str, Any]) -> dict[str, Any] | None:
    target: dict[str, Any] = {}
    if "x" in step and "y" in step:
        target["x"] = int(step["x"])
        target["y"] = int(step["y"])
    if "x2" in step and "y2" in step:
        target["x2"] = int(step["x2"])
        target["y2"] = int(step["y2"])
    if "bbox" in step and step["bbox"] is not None:
        target["bbox"] = [int(v) for v in step["bbox"]]
    return target or None


def _sleep_interruptible(
    ms: float,
    hud: HudClient,
) -> None:
    end = time.perf_counter() + max(0.0, ms / 1000.0)
    while True:
        if hud.enabled:
            if not hud.wait_if_paused():
                raise StoppedError("Stopped by user")
        rem = end - time.perf_counter()
        if rem <= 0:
            break
        time.sleep(min(0.03, rem))


def run_batch(
    spec: dict[str, Any],
    *,
    hud: HudClient | None = None,
    manage_session: bool = True,
    reset_control: bool = False,
    end_session: bool | None = None,
    transition_to_thinking: bool = False,
    step_offset: int = 0,
) -> dict[str, Any]:
    """Execute a multi-step action batch with live HUD telemetry & Pause/Stop safety.

    In persistent multi-turn mode (`manage_session=False`, used by `http_server.py`),
    this NEVER resets the control file and NEVER ends the HUD session unless
    `end_session=True` or the user triggered Stop. Instead, it checks `is_stopped()`
    before running and transitions the HUD smoothly to `"thinking"` after the batch.
    """
    task = str(spec.get("task", "Desktop Automation"))
    default_speed: SpeedMode = "turbo" if str(spec.get("speed", "smooth")).lower() == "turbo" else "smooth"
    hud_enabled = bool(spec.get("hud", True))
    ensure_hud = bool(spec.get("ensure_hud", manage_session))
    overlay_mode_raw = str(spec.get("overlay_mode", "full")).lower()
    overlay_mode: OverlayMode = (
        overlay_mode_raw if overlay_mode_raw in ("full", "highlights_only", "off") else "full"  # type: ignore[assignment]
    )
    stop_on_error = bool(spec.get("stop_on_error", True))
    steps: list[dict[str, Any]] = list(spec.get("steps", []))

    should_reset = bool(spec.get("reset_control", reset_control))
    if end_session is None:
        should_end = bool(spec.get("end_session", manage_session))
    else:
        should_end = bool(end_session)

    owns_hud = hud is None
    if hud is None:
        hud = HudClient(
            session_id=spec.get("session_id"),
            task=task,
            total_steps=len(steps),
            overlay_mode=overlay_mode,
            speed_mode=default_speed,
            enabled=hud_enabled,
        )
    else:
        hud_enabled = bool(spec.get("hud", hud.enabled))

    hud_startup_ms = 0.0
    if hud_enabled and owns_hud and ensure_hud:
        t_hud0 = time.perf_counter()
        hud.ensure_running(timeout_s=2.0)
        hud_startup_ms = round((time.perf_counter() - t_hud0) * 1000.0, 2)

    if hud_enabled and should_reset:
        hud.reset_control()

    # Check Stop BEFORE starting anything (catches Stop/Shift+Esc pressed while LLM was thinking)
    if hud_enabled and hud.is_stopped():
        if owns_hud:
            hud.close()
        return {
            "status": "stopped",
            "task": task,
            "total_ms": 0.0,
            "steps_completed": 0,
            "steps_total": len(steps),
            "results": [],
        }

    t_batch0 = time.perf_counter()
    if hud_enabled and manage_session:
        hud.session_start(
            task=task,
            total_steps=len(steps),
            overlay_mode=overlay_mode,
            speed_mode=default_speed,
        )

    stop_check = hud.is_stopped if hud_enabled else (lambda: False)

    results: list[dict[str, Any]] = []
    status = "done"
    error_message: str | None = None
    steps_completed = 0

    try:
        for idx, step in enumerate(steps, start=1):
            if hud_enabled and not hud.wait_if_paused():
                status = "stopped"
                break

            global_idx = step_offset + idx
            step_id = str(step.get("id") or f"step-{global_idx}")
            action = str(step.get("action", "")).strip().lower()
            label = _step_label(step)
            sensitive = bool(step.get("sensitive", False))
            step_speed = str(step.get("speed", default_speed)).lower()

            if hud_enabled:
                hud.step_start(
                    step_id=step_id,
                    index=global_idx,
                    action=action,
                    label=label,
                    total=(step_offset + len(steps)) if step_offset else len(steps),
                    target=_step_target(step),
                    sensitive=sensitive,
                )
                if action in ("click", "double_click", "right_click", "move", "drag", "scroll"):
                    ty_val = step.get("y", step.get("y1"))
                    if ty_val is not None and int(ty_val) < 140:
                        time.sleep(0.015)

            t_step0 = time.perf_counter()
            step_data: Any = None
            step_err: str | None = None

            try:
                step_data = _execute_step(step, action, step_speed, hud, stop_check, hud_enabled=hud_enabled)
            except StoppedError:
                latency_ms = round((time.perf_counter() - t_step0) * 1000.0, 2)
                if hud_enabled:
                    hud.step_end(step_id=step_id, status="skipped", latency_ms=latency_ms, detail="stopped")
                status = "stopped"
                results.append({
                    "step": idx,
                    "action": action,
                    "status": "stopped",
                    "latency_ms": latency_ms,
                })
                break
            except Exception as exc:
                step_err = f"{type(exc).__name__}: {exc}"

            latency_ms = round((time.perf_counter() - t_step0) * 1000.0, 2)

            if step_err is not None:
                if hud_enabled:
                    hud.step_end(step_id=step_id, status="error", latency_ms=latency_ms, detail=step_err)
                results.append({
                    "step": idx,
                    "action": action,
                    "status": "error",
                    "latency_ms": latency_ms,
                    "error": step_err,
                })
                error_message = step_err
                if stop_on_error:
                    status = "error"
                    break
            else:
                steps_completed += 1
                if hud_enabled:
                    hud.step_end(step_id=step_id, status="ok", latency_ms=latency_ms)
                entry: dict[str, Any] = {
                    "step": idx,
                    "action": action,
                    "status": "ok",
                    "latency_ms": latency_ms,
                }
                if step_data is not None:
                    entry["data"] = step_data
                results.append(entry)
    finally:
        total_ms = round((time.perf_counter() - t_batch0) * 1000.0, 2)
        if hud_enabled:
            if should_end or status == "stopped":
                summary = (
                    f"{steps_completed}/{len(steps)} steps in {total_ms:.0f}ms"
                    if status == "done"
                    else (error_message or f"Stopped at {steps_completed}/{len(steps)}")
                )
                hud.session_end(
                    state=status,  # type: ignore[arg-type]
                    summary=summary,
                    total_ms=total_ms,
                )
            elif transition_to_thinking:
                think_msg = str(spec.get("thinking_message") or "Thinking…")
                hud.status("thinking", message=think_msg)  # type: ignore[arg-type]
        if owns_hud:
            hud.close()

    output: dict[str, Any] = {
        "status": status,
        "task": task,
        "total_ms": total_ms,
        "steps_completed": steps_completed,
        "steps_total": len(steps),
        "results": results,
    }
    if hud_startup_ms > 20.0:
        output["hud_startup_ms"] = hud_startup_ms
    if error_message:
        output["error"] = error_message
    return output


def _execute_step(
    step: dict[str, Any],
    action: str,
    speed: str,
    hud: HudClient,
    stop_check: Any,
    hud_enabled: bool = True,
) -> Any:
    bbox = step.get("bbox")
    if hud_enabled and bbox is not None:
        hud.overlay(
            kind="highlight",
            x=int(bbox[0]),
            y=int(bbox[1]),
            bbox=bbox,
            text=step.get("label"),
        )

    if action in ("click", "double_click", "right_click"):
        x = step.get("x")
        y = step.get("y")
        button = str(step.get("button", "right" if action == "right_click" else "left"))
        clicks = int(step.get("clicks", 2 if action == "double_click" else 1))

        if x is not None and y is not None and hud_enabled:
            sx, sy = win32_input.get_cursor_pos()
            if speed == "smooth":
                hud.overlay(kind="trail", x=sx, y=sy, x2=int(x), y2=int(y))

        tx, ty = win32_input.click(
            x=x,
            y=y,
            button=button,
            clicks=clicks,
            speed=speed,
            stop_check=stop_check,
        )
        if hud_enabled:
            ripple_btn = "double" if clicks >= 2 else ("right" if button == "right" else "left")
            hud.overlay(kind="ripple", x=tx, y=ty, button=ripple_btn)  # type: ignore[arg-type]
        return {"x": tx, "y": ty, "button": button, "clicks": clicks}

    if action == "move":
        x = int(step["x"])
        y = int(step["y"])
        dur = step.get("duration_ms")
        sx, sy = win32_input.get_cursor_pos()
        if hud_enabled:
            hud.overlay(kind="trail", x=sx, y=sy, x2=x, y2=y)
        tx, ty = win32_input.move(x, y, speed=speed, duration_ms=dur, stop_check=stop_check)
        return {"x": tx, "y": ty}

    if action == "drag":
        x1, y1 = int(step["x1"]), int(step["y1"])
        x2, y2 = int(step["x2"]), int(step["y2"])
        dur = float(step.get("duration_ms", 120.0))
        btn = str(step.get("button", "left"))
        if hud_enabled:
            hud.overlay(kind="trail", x=x1, y=y1, x2=x2, y2=y2, duration_ms=int(dur + 350))
        win32_input.drag(x1, y1, x2, y2, button=btn, duration_ms=dur, speed=speed, stop_check=stop_check)
        return {"x1": x1, "y1": y1, "x2": x2, "y2": y2}

    if action == "scroll":
        x = step.get("x")
        y = step.get("y")
        dy = int(step.get("dy", 0))
        dx = int(step.get("dx", 0))
        win32_input.scroll(x=x, y=y, dy=dy, dx=dx, speed=speed, stop_check=stop_check)
        return {"dy": dy, "dx": dx}

    if action in ("type", "paste"):
        text = str(step.get("text", ""))
        sensitive = bool(step.get("sensitive", False))
        preserve = bool(step.get("preserve_clipboard", True))
        if "x" in step and "y" in step:
            win32_input.click(step["x"], step["y"], speed=speed, stop_check=stop_check)
        method = "paste" if action == "paste" else str(step.get("method", "auto"))
        if hud_enabled:
            cx, cy = win32_input.get_cursor_pos()
            badge_txt = "••••••" if sensitive else (text[:24] + ("…" if len(text) > 24 else ""))
            hud.overlay(kind="badge", x=cx, y=cy, text=badge_txt)
        used = win32_input.type_text(text, method=method, preserve_clipboard=preserve, stop_check=stop_check)
        return {"method": used, "chars": len(text)}

    if action == "hotkey":
        keys = step["keys"]
        if hud_enabled:
            cx, cy = win32_input.get_cursor_pos()
            txt = keys if isinstance(keys, str) else "+".join(str(k) for k in keys)
            hud.overlay(kind="badge", x=cx, y=cy, text=txt.upper())
        win32_input.hotkey(keys)
        return {"keys": keys}

    if action == "key":
        name = str(step.get("name") or step.get("key") or "")
        if not name:
            raise ValueError("key action requires 'name' or 'key'")
        if hud_enabled:
            cx, cy = win32_input.get_cursor_pos()
            hud.overlay(kind="badge", x=cx, y=cy, text=name.upper())
        win32_input.key(name)
        return {"key": name}

    if action == "wait":
        ms = step.get("ms")
        if ms is None:
            ms = step.get("duration_ms")
        if ms is None and "seconds" in step:
            ms = float(step["seconds"]) * 1000.0
        _sleep_interruptible(float(ms or 0), hud)
        return {"ms": float(ms or 0)}

    if action == "focus_window":
        return window_ops.focus_window(
            title_or_process=step.get("target"),
            hwnd=step.get("hwnd"),
            title=step.get("title"),
            process=step.get("process"),
        )

    if action == "launch":
        return window_ops.launch(
            command=step["command"],
            args=step.get("args"),
            cwd=step.get("cwd"),
            wait_title=step.get("wait_title"),
            wait_process=step.get("wait_process"),
            timeout_ms=int(step.get("timeout_ms", 8000)),
            settle_ms=int(step.get("settle_ms", 250)),
            stop_check=stop_check,
        )

    if action == "wait_window":
        return window_ops.wait_window(
            title_substr=step.get("title") or step.get("target"),
            process=step.get("process"),
            timeout_ms=int(step.get("timeout_ms", 8000)),
            focus=bool(step.get("focus", False)),
            min_width=int(step.get("min_width", 200)),
            min_height=int(step.get("min_height", 150)),
            settle_ms=int(step.get("settle_ms", 250)),
            stop_check=stop_check,
        )

    if action == "window_action":
        op = str(step.get("op") or step.get("mode") or step.get("state") or "restore")
        return window_ops.window_action(
            title_or_process=step.get("target"),
            action=op,
            hwnd=step.get("hwnd"),
            title=step.get("title"),
            process=step.get("process"),
        )

    if action == "screenshot":
        region = step.get("region")
        hwnd = step.get("hwnd")
        max_w = step["max_width"] if "max_width" in step else (None if (region or hwnd) else 960)
        return screen_capture.capture_screen(
            path=step.get("path"),
            region=region,
            hwnd=hwnd,
            virtual=bool(step.get("virtual", False)),
            max_width=max_w,
            fmt=str(step.get("format") or step.get("fmt") or "jpeg"),
            quality=int(step.get("quality", 85)),
        )

    if action == "list_windows":
        return window_ops.list_windows(
            include_minimized=bool(step.get("include_minimized", True)),
        )

    if action == "active_window":
        return window_ops.active_window()

    raise ValueError(f"Unknown action: {action!r}")
