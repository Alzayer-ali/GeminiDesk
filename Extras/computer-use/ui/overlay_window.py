"""Click-through 60fps Apple Intelligence-style Aurora border & visual feedback overlay."""

from __future__ import annotations

from dataclasses import dataclass, field
import math
import time
from typing import Any

from PyQt6.QtCore import QPointF, QRectF, Qt, QTimer
from PyQt6.QtGui import (
    QBrush,
    QColor,
    QConicalGradient,
    QFont,
    QLinearGradient,
    QPainter,
    QPainterPath,
    QPen,
)
from PyQt6.QtWidgets import QApplication, QWidget

from shared.ipc_schema import OverlayMode
from ui.win32_utils import apply_overlay_window_styles


@dataclass
class OverlayEffect:
    kind: str  # highlight | ripple | trail | badge
    created_at: float
    duration_s: float
    x: float = 0.0
    y: float = 0.0
    x2: float | None = None
    y2: float | None = None
    bbox: tuple[float, float, float, float] | None = None
    text: str | None = None
    button: str = "left"
    extra: dict[str, Any] = field(default_factory=dict)


# Flowing multi-stop palettes per session state (loops cleanly at 0.0 -> 1.0)
STATE_PALETTES: dict[str, list[tuple[float, QColor]]] = {
    "running": [
        (0.00, QColor(56, 189, 248)),   # Sky Cyan #38BDF8
        (0.28, QColor(129, 140, 248)),  # Indigo #818CF8
        (0.56, QColor(192, 132, 252)),  # Violet #C084FC
        (0.80, QColor(244, 114, 182)),  # Soft Orchid #F472B6
        (1.00, QColor(56, 189, 248)),   # Loop back
    ],
    "thinking": [
        (0.00, QColor(129, 140, 248)),  # Indigo #818CF8
        (0.35, QColor(192, 132, 252)),  # Violet #C084FC
        (0.70, QColor(56, 189, 248)),   # Sky Cyan #38BDF8
        (1.00, QColor(129, 140, 248)),
    ],
    "waiting": [
        (0.00, QColor(129, 140, 248)),
        (0.50, QColor(192, 132, 252)),
        (1.00, QColor(129, 140, 248)),
    ],
    "paused": [
        (0.00, QColor(251, 191, 36)),   # Warm Amber #FBBF24
        (0.35, QColor(245, 158, 11)),   # Amber #F59E0B
        (0.70, QColor(251, 146, 60)),   # Soft Orange #FB923C
        (1.00, QColor(251, 191, 36)),
    ],
    "done": [
        (0.00, QColor(52, 211, 153)),   # Emerald #34D399
        (0.50, QColor(16, 185, 129)),   # Green #10B981
        (0.80, QColor(45, 212, 191)),   # Teal #2DD4BF
        (1.00, QColor(52, 211, 153)),
    ],
    "stopped": [
        (0.00, QColor(251, 113, 133)),  # Rose #FB7185
        (0.50, QColor(244, 63, 94)),    # Coral Rose #F43F5E
        (0.80, QColor(253, 164, 175)),  # Soft Pink #FDA4AF
        (1.00, QColor(251, 113, 133)),
    ],
    "error": [
        (0.00, QColor(251, 113, 133)),
        (0.50, QColor(244, 63, 94)),
        (1.00, QColor(251, 113, 133)),
    ],
}


def _cubic_ease_out(t: float) -> float:
    u = 1.0 - max(0.0, min(1.0, t))
    return 1.0 - (u * u * u)


def _cubic_ease_in_out(t: float) -> float:
    x = max(0.0, min(1.0, t))
    if x < 0.5:
        return 4.0 * x * x * x
    u = -2.0 * x + 2.0
    return 1.0 - (u * u * u) / 2.0


class OverlayWindow(QWidget):
    """Full-screen transparent, click-through, capture-excluded visual overlay.

    Renders:
    1. Flowing Siri / Apple Intelligence-style Aurora screen-edge glow with soft
       feathered inner bloom (~10px) and cubic ease-in/out transitions.
    2. Refined target highlights, click ripples, drag trails, and glass key badges.
    """

    def __init__(self) -> None:
        super().__init__(
            None,
            Qt.WindowType.FramelessWindowHint
            | Qt.WindowType.WindowStaysOnTopHint
            | Qt.WindowType.Tool
            | Qt.WindowType.WindowTransparentForInput
            | Qt.WindowType.WindowDoesNotAcceptFocus,
        )
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setAttribute(Qt.WidgetAttribute.WA_TransparentForMouseEvents, True)
        self.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating, True)
        self.setFocusPolicy(Qt.FocusPolicy.NoFocus)

        self._overlay_mode: OverlayMode = "full"
        self._border_state: str = "idle"
        self._border_fade_in_start: float | None = None
        self._border_fade_in_duration: float = 0.45
        self._border_fade_out_start: float | None = None
        self._border_fade_out_duration: float = 1.6
        self._anim_phase_t0: float = time.monotonic()

        self._effects: list[OverlayEffect] = []

        self._timer = QTimer(self)
        self._timer.setInterval(16)  # ~60 FPS
        self._timer.timeout.connect(self._on_tick)

        self._badge_font = QFont("Segoe UI Variable Text", 9, QFont.Weight.DemiBold)
        self._label_font = QFont("Segoe UI Variable Text", 8, QFont.Weight.DemiBold)

        self._sync_geometry()

    def _sync_geometry(self) -> None:
        screen = QApplication.primaryScreen()
        if screen is not None:
            self.setGeometry(screen.geometry())

    def showEvent(self, event: Any) -> None:
        super().showEvent(event)
        self._sync_geometry()
        apply_overlay_window_styles(int(self.winId()), exclude_from_capture=True)

    def set_overlay_mode(self, mode: OverlayMode) -> None:
        self._overlay_mode = mode
        if mode == "off":
            self._effects.clear()
        self._ensure_running_or_idle()

    def set_session_state(self, state: str) -> None:
        """Update the flowing Aurora screen-edge glow state."""
        now = time.monotonic()
        was_idle = self._border_state == "idle" or self._border_fade_out_start is not None

        if state in ("running", "thinking", "paused", "waiting"):
            self._border_state = state
            self._border_fade_out_start = None
            if was_idle:
                self._border_fade_in_start = now
            self._ensure_active()
        elif state in ("done", "stopped", "error"):
            self._border_state = state
            self._border_fade_in_start = None
            self._border_fade_out_start = now
            self._border_fade_out_duration = 1.65
            self._ensure_active()
        else:
            self._border_state = "idle"
            self._border_fade_in_start = None
            self._border_fade_out_start = None
            self._ensure_running_or_idle()

    def _phys_to_logical(self, px: float, py: float) -> tuple[float, float]:
        dpr = max(float(self.devicePixelRatioF()), 1.0)
        geo = self.geometry()
        return (px / dpr) - geo.x(), (py / dpr) - geo.y()

    def add_effect(self, msg: dict[str, Any]) -> None:
        if self._overlay_mode == "off":
            return
        kind = str(msg.get("kind", "ripple"))
        if self._overlay_mode == "highlights_only" and kind in ("ripple", "trail"):
            return

        now = time.monotonic()
        default_ms = {
            "highlight": 620,
            "ripple": 440,
            "trail": 480,
            "badge": 820,
        }.get(kind, 460)
        duration_s = max(0.15, float(msg.get("duration_ms") or default_ms) / 1000.0)

        lx, ly = self._phys_to_logical(float(msg.get("x", 0)), float(msg.get("y", 0)))

        x2: float | None = None
        y2: float | None = None
        if msg.get("x2") is not None and msg.get("y2") is not None:
            x2, y2 = self._phys_to_logical(float(msg["x2"]), float(msg["y2"]))

        bbox: tuple[float, float, float, float] | None = None
        raw_bbox = msg.get("bbox")
        if isinstance(raw_bbox, (list, tuple)) and len(raw_bbox) == 4:
            dpr = max(float(self.devicePixelRatioF()), 1.0)
            geo = self.geometry()
            bx = (float(raw_bbox[0]) / dpr) - geo.x()
            by = (float(raw_bbox[1]) / dpr) - geo.y()
            bw = float(raw_bbox[2]) / dpr
            bh = float(raw_bbox[3]) / dpr
            bbox = (bx, by, bw, bh)

        self._effects.append(
            OverlayEffect(
                kind=kind,
                created_at=now,
                duration_s=duration_s,
                x=lx,
                y=ly,
                x2=x2,
                y2=y2,
                bbox=bbox,
                text=msg.get("text"),
                button=str(msg.get("button", "left")),
            )
        )
        if len(self._effects) > 24:
            self._effects = self._effects[-24:]
        self._ensure_active()

    def _ensure_active(self) -> None:
        self._sync_geometry()
        if not self.isVisible():
            self.show()
            apply_overlay_window_styles(int(self.winId()), exclude_from_capture=True)
        if not self._timer.isActive():
            self._timer.start()
        self.update()

    def _ensure_running_or_idle(self) -> None:
        has_border = self._border_state != "idle" and self._overlay_mode != "off"
        has_effects = len(self._effects) > 0
        if has_border or has_effects:
            self._ensure_active()
        else:
            if self._timer.isActive():
                self._timer.stop()
            if self.isVisible():
                self.hide()

    def _on_tick(self) -> None:
        now = time.monotonic()
        self._effects = [e for e in self._effects if (now - e.created_at) < e.duration_s]

        if self._border_fade_out_start is not None:
            if (now - self._border_fade_out_start) >= self._border_fade_out_duration:
                self._border_state = "idle"
                self._border_fade_out_start = None

        has_border = self._border_state != "idle" and self._overlay_mode != "off"
        if not has_border and not self._effects:
            self._timer.stop()
            self.hide()
            return

        self.update()

    def paintEvent(self, event: Any) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        now = time.monotonic()

        if self._border_state != "idle" and self._overlay_mode != "off":
            self._paint_aurora_border(painter, now)

        for eff in self._effects:
            progress = min(1.0, max(0.0, (now - eff.created_at) / eff.duration_s))
            if eff.kind == "highlight":
                self._paint_highlight(painter, eff, progress)
            elif eff.kind == "ripple":
                self._paint_ripple(painter, eff, progress)
            elif eff.kind == "trail":
                self._paint_trail(painter, eff, progress)
            elif eff.kind == "badge":
                self._paint_badge(painter, eff, progress)

        painter.end()

    def _build_conical_gradient(
        self,
        cx: float,
        cy: float,
        angle_deg: float,
        palette: list[tuple[float, QColor]],
        alpha: int,
    ) -> QConicalGradient:
        grad = QConicalGradient(QPointF(cx, cy), angle_deg)
        clamped = max(0, min(255, alpha))
        for stop, col in palette:
            c = QColor(col.red(), col.green(), col.blue(), clamped)
            grad.setColorAt(stop, c)
        return grad

    def _paint_aurora_border(self, painter: QPainter, now: float) -> None:
        w = float(self.width())
        h = float(self.height())
        if w <= 4 or h <= 4:
            return

        elapsed = now - self._anim_phase_t0
        palette = STATE_PALETTES.get(self._border_state, STATE_PALETTES["running"])

        # Rotation speed & breathing curve tuned per state
        if self._border_state == "thinking":
            rot_speed = 24.0
            breath = 0.5 + 0.5 * math.sin(elapsed * 2.1)
            base_intensity = 0.50 + 0.28 * breath
        elif self._border_state == "paused":
            rot_speed = 14.0
            breath = 0.5 + 0.5 * math.sin(elapsed * 1.9)
            base_intensity = 0.55 + 0.30 * breath
        else:
            rot_speed = 46.0
            breath = 0.5 + 0.5 * math.sin(elapsed * 2.6)
            base_intensity = 0.70 + 0.30 * breath

        # Smooth cubic ease-in on start
        if self._border_fade_in_start is not None:
            t_in = (now - self._border_fade_in_start) / self._border_fade_in_duration
            if t_in >= 1.0:
                self._border_fade_in_start = None
            else:
                base_intensity *= _cubic_ease_out(t_in)

        # Smooth cubic ease-in-out fade-out on session end
        if self._border_fade_out_start is not None:
            t_out = (now - self._border_fade_out_start) / self._border_fade_out_duration
            base_intensity *= max(0.0, 1.0 - _cubic_ease_in_out(t_out))

        if base_intensity <= 0.01:
            return

        angle_deg = (elapsed * rot_speed) % 360.0
        cx, cy = w * 0.5, h * 0.5

        # Soft feathered inner bloom (~10px falloff: 6 silky concentric strokes)
        feather_layers = [
            (18.0, 14),
            (14.0, 22),
            (10.0, 38),
            (6.5, 68),
            (3.6, 125),
            (1.6, 205),
        ]
        painter.setBrush(Qt.BrushStyle.NoBrush)
        for stroke_w, max_alpha in feather_layers:
            layer_alpha = int(max_alpha * base_intensity)
            if layer_alpha <= 1:
                continue
            grad = self._build_conical_gradient(cx, cy, angle_deg, palette, layer_alpha)
            pen = QPen(QBrush(grad), stroke_w)
            pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
            painter.setPen(pen)
            inset = stroke_w * 0.5
            painter.drawRoundedRect(
                QRectF(inset, inset, w - stroke_w, h - stroke_w),
                12.0,
                12.0,
            )

    def _paint_highlight(self, painter: QPainter, eff: OverlayEffect, p: float) -> None:
        fade = 1.0 - (p ** 2.2)
        if eff.bbox is not None:
            bx, by, bw, bh = eff.bbox
        else:
            bx, by, bw, bh = eff.x - 28, eff.y - 18, 56, 36

        rect = QRectF(bx, by, max(bw, 12.0), max(bh, 12.0))
        grad = QLinearGradient(rect.topLeft(), rect.bottomRight())
        grad.setColorAt(0.0, QColor(56, 189, 248, int(220 * fade)))
        grad.setColorAt(0.5, QColor(129, 140, 248, int(220 * fade)))
        grad.setColorAt(1.0, QColor(192, 132, 252, int(220 * fade)))

        fill = QColor(129, 140, 248, int(26 * fade))
        painter.setBrush(fill)
        painter.setPen(QPen(QBrush(grad), 1.8))
        painter.drawRoundedRect(rect, 7.0, 7.0)

        if eff.text:
            painter.setFont(self._label_font)
            fm = painter.fontMetrics()
            tw = fm.horizontalAdvance(eff.text) + 16
            th = fm.height() + 8
            ly = max(8.0, rect.top() - th - 6.0)
            lx = max(8.0, min(self.width() - tw - 8.0, rect.left()))
            chip = QRectF(lx, ly, tw, th)
            painter.setBrush(QColor(17, 21, 32, int(218 * fade)))
            painter.setPen(QPen(QColor(255, 255, 255, int(48 * fade)), 1.0))
            painter.drawRoundedRect(chip, th * 0.5, th * 0.5)
            painter.setPen(QColor(248, 250, 252, int(245 * fade)))
            painter.drawText(chip, Qt.AlignmentFlag.AlignCenter, eff.text)

    def _paint_ripple(self, painter: QPainter, eff: OverlayEffect, p: float) -> None:
        eased = _cubic_ease_out(p)
        fade = max(0.0, 1.0 - p)
        if eff.button == "right":
            base = QColor(192, 132, 252)  # Violet
        else:
            base = QColor(129, 140, 248)  # Aurora Indigo

        center = QPointF(eff.x, eff.y)
        r1 = 5.0 + 30.0 * eased
        painter.setBrush(QColor(base.red(), base.green(), base.blue(), int(38 * fade)))
        painter.setPen(QPen(QColor(base.red(), base.green(), base.blue(), int(220 * fade)), 2.0))
        painter.drawEllipse(center, r1, r1)

        if eff.button == "double":
            p2 = max(0.0, min(1.0, (p - 0.18) / 0.82))
            if p2 > 0.0:
                e2 = _cubic_ease_out(p2)
                f2 = 1.0 - p2
                r2 = 5.0 + 40.0 * e2
                painter.setBrush(Qt.BrushStyle.NoBrush)
                painter.setPen(QPen(QColor(56, 189, 248, int(185 * f2)), 1.6))
                painter.drawEllipse(center, r2, r2)

        dot_fade = max(0.0, 1.0 - p * 1.9)
        if dot_fade > 0:
            painter.setBrush(QColor(255, 255, 255, int(235 * dot_fade)))
            painter.setPen(Qt.PenStyle.NoPen)
            painter.drawEllipse(center, 3.2, 3.2)

    def _paint_trail(self, painter: QPainter, eff: OverlayEffect, p: float) -> None:
        if eff.x2 is None or eff.y2 is None:
            return
        fade = max(0.0, 1.0 - p)
        p1 = QPointF(eff.x, eff.y)
        p2 = QPointF(eff.x2, eff.y2)

        grad = QLinearGradient(p1, p2)
        grad.setColorAt(0.0, QColor(56, 189, 248, int(25 * fade)))
        grad.setColorAt(0.5, QColor(129, 140, 248, int(165 * fade)))
        grad.setColorAt(1.0, QColor(192, 132, 252, int(235 * fade)))

        painter.setPen(
            QPen(QColor(129, 140, 248, int(52 * fade)), 6.0, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap)
        )
        painter.drawLine(p1, p2)
        painter.setPen(QPen(QBrush(grad), 2.2, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap))
        painter.drawLine(p1, p2)
        painter.setBrush(QColor(192, 132, 252, int(230 * fade)))
        painter.setPen(Qt.PenStyle.NoPen)
        painter.drawEllipse(p2, 4.0, 4.0)

    def _paint_badge(self, painter: QPainter, eff: OverlayEffect, p: float) -> None:
        text = eff.text or ""
        if not text:
            return
        fade = 1.0 if p < 0.65 else max(0.0, (1.0 - p) / 0.35)
        painter.setFont(self._badge_font)
        fm = painter.fontMetrics()
        tw = fm.horizontalAdvance(text) + 24
        th = fm.height() + 10

        if eff.x <= 1 and eff.y <= 1:
            bx = (self.width() - tw) / 2.0
            by = 68.0
        else:
            bx = max(12.0, min(self.width() - tw - 12.0, eff.x - tw / 2.0))
            by = max(12.0, eff.y - th - 14.0)

        rect = QRectF(bx, by, tw, th)
        path = QPainterPath()
        path.addRoundedRect(rect, th / 2.0, th / 2.0)
        painter.fillPath(path, QColor(17, 21, 32, int(222 * fade)))
        painter.setPen(QPen(QColor(255, 255, 255, int(48 * fade)), 1.0))
        painter.drawPath(path)
        painter.setPen(QColor(248, 250, 252, int(248 * fade)))
        painter.drawText(rect, Qt.AlignmentFlag.AlignCenter, text)
