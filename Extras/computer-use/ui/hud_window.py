"""2026 Frosted-Glass Dynamic Island Pill HUD & Modern Activity Card Drawer."""

from __future__ import annotations

import math
import time
from typing import Any

from PyQt6.QtCore import QPoint, QPointF, QRectF, Qt, QTimer, pyqtSignal
from PyQt6.QtGui import (
    QBrush,
    QColor,
    QConicalGradient,
    QLinearGradient,
    QMouseEvent,
    QPainter,
    QPainterPath,
    QPen,
    QPolygonF,
    QRadialGradient,
)
from PyQt6.QtWidgets import (
    QApplication,
    QFrame,
    QHBoxLayout,
    QLabel,
    QPushButton,
    QScrollArea,
    QVBoxLayout,
    QWidget,
)

from shared.ipc_schema import OverlayMode
from ui.win32_utils import (
    apply_hud_window_styles,
    apply_rounded_window_region,
    enable_acrylic_blur,
    set_window_click_through,
)

OVERLAY_MODES: list[OverlayMode] = ["full", "highlights_only", "off"]
OVERLAY_LABELS: dict[OverlayMode, str] = {
    "full": "Glow: Full",
    "highlights_only": "Glow: Highlights",
    "off": "Glow: Off",
}

STATE_ACCENT: dict[str, QColor] = {
    "idle": QColor("#94A3B8"),
    "running": QColor("#38BDF8"),
    "thinking": QColor("#818CF8"),
    "waiting": QColor("#818CF8"),
    "paused": QColor("#F59E0B"),
    "done": QColor("#10B981"),
    "stopped": QColor("#F43F5E"),
    "error": QColor("#F43F5E"),
}


class AuroraOrb(QWidget):
    """Custom-painted animated glowing AI Aurora sphere."""

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setFixedSize(24, 24)
        self._state: str = "idle"
        self._t0: float = time.monotonic()

    def set_state(self, state: str) -> None:
        self._state = state
        self.update()

    def paintEvent(self, event: Any) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        now = time.monotonic() - self._t0
        cx, cy = self.width() * 0.5, self.height() * 0.5

        if self._state == "running":
            speed, breath = 95.0, 0.5 + 0.5 * math.sin(now * 3.6)
            colors = [QColor("#38BDF8"), QColor("#818CF8"), QColor("#C084FC"), QColor("#38BDF8")]
            halo_col = QColor(129, 140, 248, int(52 + 58 * breath))
        elif self._state in ("thinking", "waiting"):
            speed, breath = 48.0, 0.5 + 0.5 * math.sin(now * 2.2)
            colors = [QColor("#818CF8"), QColor("#C084FC"), QColor("#38BDF8"), QColor("#818CF8")]
            halo_col = QColor(129, 140, 248, int(42 + 64 * breath))
        elif self._state == "paused":
            speed, breath = 28.0, 0.5 + 0.5 * math.sin(now * 2.0)
            colors = [QColor("#FCD34D"), QColor("#F59E0B"), QColor("#FB923C"), QColor("#FCD34D")]
            halo_col = QColor(245, 158, 11, int(45 + 60 * breath))
        elif self._state == "done":
            speed, breath = 20.0, 0.65
            colors = [QColor("#34D399"), QColor("#10B981"), QColor("#2DD4BF"), QColor("#34D399")]
            halo_col = QColor(16, 185, 129, 78)
        elif self._state in ("stopped", "error"):
            speed, breath = 20.0, 0.65
            colors = [QColor("#FB7185"), QColor("#F43F5E"), QColor("#FDA4AF"), QColor("#FB7185")]
            halo_col = QColor(244, 63, 94, 82)
        else:
            speed, breath = 0.0, 0.25
            colors = [QColor("#94A3B8"), QColor("#64748B"), QColor("#CBD5E1"), QColor("#94A3B8")]
            halo_col = QColor(148, 163, 184, 38)

        # Soft breathing outer glow
        halo_r = 8.4 + 2.4 * breath
        halo_grad = QRadialGradient(QPointF(cx, cy), halo_r)
        halo_grad.setColorAt(0.25, halo_col)
        halo_grad.setColorAt(1.0, QColor(halo_col.red(), halo_col.green(), halo_col.blue(), 0))
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QBrush(halo_grad))
        painter.drawEllipse(QPointF(cx, cy), halo_r, halo_r)

        # Rotating gradient sphere core
        core_r = 6.2 + 0.45 * breath
        con = QConicalGradient(QPointF(cx, cy), (now * speed) % 360.0)
        for idx, col in enumerate(colors):
            con.setColorAt(idx / (len(colors) - 1), col)
        painter.setBrush(QBrush(con))
        painter.drawEllipse(QPointF(cx, cy), core_r, core_r)

        # Subtle glossy glass specular highlight inside the orb
        spec_grad = QRadialGradient(QPointF(cx - 2.1, cy - 2.3), core_r * 0.75)
        spec_grad.setColorAt(0.0, QColor(255, 255, 255, 175))
        spec_grad.setColorAt(0.55, QColor(255, 255, 255, 35))
        spec_grad.setColorAt(1.0, QColor(255, 255, 255, 0))
        painter.setBrush(QBrush(spec_grad))
        painter.drawEllipse(QPointF(cx, cy), core_r, core_r)
        painter.end()


class IconCircleButton(QPushButton):
    """Minimal circular frosted button with crisp custom-painted vector icons."""

    def __init__(self, icon_kind: str, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self._icon_kind = icon_kind  # pause | play | stop | chevron_down | chevron_up
        self._hovered = False
        self._pressed = False
        self._variant = "neutral"  # neutral | amber | rose
        self.setFixedSize(26, 26)
        self.setFocusPolicy(Qt.FocusPolicy.NoFocus)
        self.setCursor(Qt.CursorShape.PointingHandCursor)

    def set_icon(self, icon_kind: str, variant: str = "neutral") -> None:
        self._icon_kind = icon_kind
        self._variant = variant
        self.update()

    def enterEvent(self, event: Any) -> None:
        self._hovered = True
        self.update()
        super().enterEvent(event)

    def leaveEvent(self, event: Any) -> None:
        self._hovered = False
        self._pressed = False
        self.update()
        super().leaveEvent(event)

    def mousePressEvent(self, event: QMouseEvent) -> None:
        self._pressed = True
        self.update()
        super().mousePressEvent(event)

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        self._pressed = False
        self.update()
        super().mouseReleaseEvent(event)

    def paintEvent(self, event: Any) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        r = QRectF(1.0, 1.0, self.width() - 2.0, self.height() - 2.0)

        if self._variant == "rose":
            bg = QColor(244, 63, 94, 155 if self._pressed else (95 if self._hovered else 42))
            border = QColor(251, 113, 133, 185 if self._hovered else 95)
            fg = QColor("#FFFFFF" if self._hovered else "#FDA4AF")
        elif self._variant == "amber":
            bg = QColor(245, 158, 11, 140 if self._pressed else (88 if self._hovered else 48))
            border = QColor(251, 191, 36, 175 if self._hovered else 105)
            fg = QColor("#FEF3C7" if self._hovered else "#FCD34D")
        else:
            bg = QColor(255, 255, 255, 48 if self._pressed else (30 if self._hovered else 15))
            border = QColor(255, 255, 255, 58 if self._hovered else 28)
            fg = QColor("#FFFFFF" if self._hovered else "#CBD5E1")

        painter.setBrush(bg)
        painter.setPen(QPen(border, 1.0))
        painter.drawEllipse(r)

        cx, cy = self.width() * 0.5, self.height() * 0.5

        if self._icon_kind == "pause":
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(fg)
            painter.drawRoundedRect(QRectF(cx - 3.6, cy - 4.3, 2.4, 8.6), 1.0, 1.0)
            painter.drawRoundedRect(QRectF(cx + 1.2, cy - 4.3, 2.4, 8.6), 1.0, 1.0)
        elif self._icon_kind == "play":
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(fg)
            tri = QPolygonF([
                QPointF(cx - 2.6, cy - 4.5),
                QPointF(cx - 2.6, cy + 4.5),
                QPointF(cx + 4.6, cy),
            ])
            painter.drawPolygon(tri)
        elif self._icon_kind == "stop":
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(fg)
            painter.drawRoundedRect(QRectF(cx - 4.0, cy - 4.0, 8.0, 8.0), 2.2, 2.2)
        elif self._icon_kind in ("chevron_down", "chevron_up"):
            pen = QPen(fg, 1.65, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap, Qt.PenJoinStyle.RoundJoin)
            painter.setPen(pen)
            painter.setBrush(Qt.BrushStyle.NoBrush)
            dy = 1.8 if self._icon_kind == "chevron_down" else -1.8
            path = QPainterPath()
            path.moveTo(cx - 4.0, cy - dy)
            path.lineTo(cx, cy + dy)
            path.lineTo(cx + 4.0, cy - dy)
            painter.drawPath(path)

        painter.end()


class StepStatusDot(QWidget):
    """Minimal vector status icon inside an activity drawer card."""

    def __init__(self, status: str = "active", parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setFixedSize(18, 18)
        self._status = status  # active | ok | error | skipped

    def set_status(self, status: str) -> None:
        self._status = status
        self.update()

    def paintEvent(self, event: Any) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        cx, cy = self.width() * 0.5, self.height() * 0.5

        if self._status == "ok":
            painter.setBrush(QColor(16, 185, 129, 34))
            painter.setPen(QPen(QColor(52, 211, 153, 95), 1.0))
            painter.drawEllipse(QPointF(cx, cy), 7.5, 7.5)
            pen = QPen(QColor("#34D399"), 1.6, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap, Qt.PenJoinStyle.RoundJoin)
            painter.setPen(pen)
            path = QPainterPath()
            path.moveTo(cx - 3.2, cy + 0.1)
            path.lineTo(cx - 0.8, cy + 2.6)
            path.lineTo(cx + 3.6, cy - 2.5)
            painter.drawPath(path)
        elif self._status == "error":
            painter.setBrush(QColor(244, 63, 94, 38))
            painter.setPen(QPen(QColor(251, 113, 133, 105), 1.0))
            painter.drawEllipse(QPointF(cx, cy), 7.5, 7.5)
            pen = QPen(QColor("#FB7185"), 1.6, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap)
            painter.setPen(pen)
            painter.drawLine(QPointF(cx - 2.8, cy - 2.8), QPointF(cx + 2.8, cy + 2.8))
            painter.drawLine(QPointF(cx + 2.8, cy - 2.8), QPointF(cx - 2.8, cy + 2.8))
        elif self._status == "skipped":
            painter.setBrush(QColor(148, 163, 184, 24))
            painter.setPen(QPen(QColor(148, 163, 184, 70), 1.0))
            painter.drawEllipse(QPointF(cx, cy), 7.5, 7.5)
            painter.setPen(QPen(QColor("#94A3B8"), 1.6, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap))
            painter.drawLine(QPointF(cx - 3.0, cy), QPointF(cx + 3.0, cy))
        else:  # active
            painter.setBrush(QColor(129, 140, 248, 40))
            painter.setPen(QPen(QColor(129, 140, 248, 125), 1.0))
            painter.drawEllipse(QPointF(cx, cy), 7.5, 7.5)
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(QColor("#818CF8"))
            painter.drawEllipse(QPointF(cx, cy), 3.0, 3.0)

        painter.end()


class ActivityCard(QFrame):
    """Clean translucent activity card for one automation step."""

    def __init__(self, label: str, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setStyleSheet(
            "ActivityCard { background: rgba(255, 255, 255, 11); "
            "border: 1px solid rgba(255, 255, 255, 18); border-radius: 10px; }"
        )
        layout = QHBoxLayout(self)
        layout.setContentsMargins(9, 6, 10, 6)
        layout.setSpacing(8)

        self._icon = StepStatusDot("active", self)
        layout.addWidget(self._icon)

        self._label = QLabel(label, self)
        self._label.setStyleSheet(
            "color: #F1F5F9; background: transparent; border: none; "
            "font-family: 'Segoe UI Variable Text', 'Segoe UI'; font-size: 11.5px; font-weight: 500;"
        )
        self._label.setWordWrap(False)
        layout.addWidget(self._label, 1)

        self._dur = QLabel("…", self)
        self._dur.setStyleSheet(
            "color: #64748B; background: transparent; border: none; "
            "font-family: 'Segoe UI Variable Text', 'Segoe UI'; font-size: 10px; font-weight: 500;"
        )
        layout.addWidget(self._dur)

    def mark_finished(self, status: str, latency_ms: float) -> None:
        self._icon.set_status(status)
        if latency_ms >= 1000.0:
            self._dur.setText(f"{latency_ms / 1000.0:.1f}s")
        else:
            self._dur.setText(f"{latency_ms:.0f}ms")
        if status == "error":
            self._label.setStyleSheet(
                "color: #FDA4AF; background: transparent; border: none; "
                "font-family: 'Segoe UI Variable Text', 'Segoe UI'; font-size: 11.5px; font-weight: 500;"
            )


class HudWindow(QWidget):
    """Sleek 2026 frosted-glass Dynamic Island Pill HUD with expandable Activity Cards."""

    pause_toggled = pyqtSignal(bool)  # True -> paused, False -> resumed
    stop_clicked = pyqtSignal()
    overlay_mode_changed = pyqtSignal(str)
    watchdog_expired = pyqtSignal()

    PILL_WIDTH = 344
    PILL_HEIGHT = 42
    DRAWER_HEIGHT = 254

    WATCHDOG_MS = 60_000  # 60s inactivity safety auto-hide
    FADE_HOLD_S = 0.65
    FADE_OUT_S = 1.35     # Total ~2.0s smooth fade-out on done / stopped

    def __init__(self) -> None:
        super().__init__(
            None,
            Qt.WindowType.FramelessWindowHint
            | Qt.WindowType.WindowStaysOnTopHint
            | Qt.WindowType.Tool
            | Qt.WindowType.WindowDoesNotAcceptFocus,
        )
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating, True)
        self.setFocusPolicy(Qt.FocusPolicy.NoFocus)

        self._state: str = "idle"
        self._pre_pause_state: str = "running"
        self._task: str = "Computer Use"
        self._overlay_mode: OverlayMode = "full"
        self._expanded: bool = False
        self._step_count: int = 0
        self._step_cards: dict[str, ActivityCard] = {}
        self._card_widgets: list[ActivityCard] = []
        self._drag_offset: QPoint | None = None
        self._fade_start: float | None = None
        self._click_through: bool = False

        self._build_ui()

        # 30fps lightweight animation timer for orb + fade-out
        self._anim_timer = QTimer(self)
        self._anim_timer.setInterval(33)
        self._anim_timer.timeout.connect(self._on_anim_tick)

        # 60s inactivity safety watchdog
        self._watchdog_timer = QTimer(self)
        self._watchdog_timer.setSingleShot(True)
        self._watchdog_timer.setInterval(self.WATCHDOG_MS)
        self._watchdog_timer.timeout.connect(self._on_watchdog_timeout)

        # Temporary OS-level click-through timer so agent clicks never hit the capsule
        self._click_through_timer = QTimer(self)
        self._click_through_timer.setSingleShot(True)
        self._click_through_timer.timeout.connect(lambda: self.set_click_through(False))

        self._resize_window()
        self._dock_top_center()

    def _build_ui(self) -> None:
        root = QVBoxLayout(self)
        root.setContentsMargins(10, 0, 8, 0)
        root.setSpacing(0)

        # --- Compact Dynamic Island Pill (344 x 42) ---
        pill_bar = QWidget(self)
        pill_bar.setFixedHeight(self.PILL_HEIGHT)
        pill_layout = QHBoxLayout(pill_bar)
        pill_layout.setContentsMargins(0, 0, 0, 0)
        pill_layout.setSpacing(8)

        self._orb = AuroraOrb(pill_bar)
        pill_layout.addWidget(self._orb, 0, Qt.AlignmentFlag.AlignVCenter)

        self._status_label = QLabel("Ready", pill_bar)
        self._status_label.setStyleSheet(
            "color: #F8FAFC; background: transparent; "
            "font-family: 'Segoe UI Variable Text', 'Segoe UI'; "
            "font-size: 12.5px; font-weight: 600;"
        )
        self._status_label.setMinimumWidth(140)
        pill_layout.addWidget(self._status_label, 1, Qt.AlignmentFlag.AlignVCenter)

        btn_row = QHBoxLayout()
        btn_row.setContentsMargins(0, 0, 0, 0)
        btn_row.setSpacing(5)

        self._pause_btn = IconCircleButton("pause", pill_bar)
        self._pause_btn.setToolTip("Pause")
        self._pause_btn.clicked.connect(self._on_pause_clicked)
        btn_row.addWidget(self._pause_btn)

        self._stop_btn = IconCircleButton("stop", pill_bar)
        self._stop_btn.set_icon("stop", variant="rose")
        self._stop_btn.setToolTip("Stop · Shift+Esc")
        self._stop_btn.clicked.connect(self._on_stop_clicked)
        btn_row.addWidget(self._stop_btn)

        self._expand_btn = IconCircleButton("chevron_down", pill_bar)
        self._expand_btn.setToolTip("Activity")
        self._expand_btn.clicked.connect(lambda: self.toggle_expanded())
        btn_row.addWidget(self._expand_btn)

        pill_layout.addLayout(btn_row)
        root.addWidget(pill_bar)

        # --- Modern Expandable Activity Card Drawer ---
        self._drawer = QFrame(self)
        self._drawer.setVisible(False)
        self._drawer.setStyleSheet("QFrame { background: transparent; border: none; }")
        drawer_layout = QVBoxLayout(self._drawer)
        drawer_layout.setContentsMargins(2, 0, 4, 10)
        drawer_layout.setSpacing(8)

        sep = QFrame(self._drawer)
        sep.setFixedHeight(1)
        sep.setStyleSheet("background: rgba(255, 255, 255, 20);")
        drawer_layout.addWidget(sep)

        header_row = QHBoxLayout()
        header_row.setContentsMargins(2, 2, 2, 0)
        self._task_header = QLabel("Activity", self._drawer)
        self._task_header.setStyleSheet(
            "color: #E2E8F0; background: transparent; "
            "font-family: 'Segoe UI Variable Display', 'Segoe UI'; "
            "font-size: 11px; font-weight: 600;"
        )
        header_row.addWidget(self._task_header, 1)

        self._count_label = QLabel("0 steps", self._drawer)
        self._count_label.setStyleSheet(
            "color: #94A3B8; background: transparent; "
            "font-family: 'Segoe UI Variable Text', 'Segoe UI'; font-size: 10.5px;"
        )
        header_row.addWidget(self._count_label)
        drawer_layout.addLayout(header_row)

        self._scroll = QScrollArea(self._drawer)
        self._scroll.setWidgetResizable(True)
        self._scroll.setFrameShape(QFrame.Shape.NoFrame)
        self._scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        self._scroll.setFocusPolicy(Qt.FocusPolicy.NoFocus)
        self._scroll.setStyleSheet(
            "QScrollArea { background: transparent; border: none; }"
            "QScrollBar:vertical { width: 4px; background: transparent; margin: 2px 0; }"
            "QScrollBar::handle:vertical { background: rgba(255, 255, 255, 48); border-radius: 2px; min-height: 24px; }"
            "QScrollBar::handle:vertical:hover { background: rgba(255, 255, 255, 85); }"
            "QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical { height: 0px; }"
            "QScrollBar::add-page:vertical, QScrollBar::sub-page:vertical { background: transparent; }"
        )

        self._cards_host = QWidget()
        self._cards_host.setStyleSheet("background: transparent;")
        self._cards_layout = QVBoxLayout(self._cards_host)
        self._cards_layout.setContentsMargins(0, 0, 4, 0)
        self._cards_layout.setSpacing(5)
        self._cards_layout.addStretch(1)
        self._scroll.setWidget(self._cards_host)
        drawer_layout.addWidget(self._scroll, 1)

        footer = QHBoxLayout()
        footer.setContentsMargins(2, 0, 2, 0)
        self._overlay_btn = QPushButton(OVERLAY_LABELS[self._overlay_mode], self._drawer)
        self._overlay_btn.setFocusPolicy(Qt.FocusPolicy.NoFocus)
        self._overlay_btn.setCursor(Qt.CursorShape.PointingHandCursor)
        self._overlay_btn.clicked.connect(self._cycle_overlay_mode)
        self._overlay_btn.setStyleSheet(
            "QPushButton { color: #CBD5E1; background: rgba(255, 255, 255, 13); "
            "border: 1px solid rgba(255, 255, 255, 22); border-radius: 9px; "
            "padding: 3px 10px; font-family: 'Segoe UI Variable Text', 'Segoe UI'; "
            "font-size: 10px; font-weight: 600; }"
            "QPushButton:hover { background: rgba(255, 255, 255, 26); color: #FFFFFF; }"
        )
        footer.addWidget(self._overlay_btn)
        footer.addStretch(1)

        hint = QLabel("Shift+Esc to stop", self._drawer)
        hint.setStyleSheet(
            "color: #64748B; background: transparent; "
            "font-family: 'Segoe UI Variable Text', 'Segoe UI'; font-size: 10px;"
        )
        footer.addWidget(hint)
        drawer_layout.addLayout(footer)

        root.addWidget(self._drawer, 1)

    def _apply_native_glass(self) -> None:
        hwnd = int(self.winId())
        apply_hud_window_styles(hwnd, exclude_from_capture=True)
        dpr = max(float(self.devicePixelRatioF()), 1.0)
        radius = 16.0 if self._expanded else (self.PILL_HEIGHT * 0.5)
        apply_rounded_window_region(
            hwnd,
            int(round(self.width() * dpr)),
            int(round(self.height() * dpr)),
            int(round(radius * dpr)),
        )
        enable_acrylic_blur(hwnd, tint_abgr=0xAE111520)

    def showEvent(self, event: Any) -> None:
        super().showEvent(event)
        self._apply_native_glass()

    def mousePressEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
            event.accept()

    def mouseMoveEvent(self, event: QMouseEvent) -> None:
        if self._drag_offset is not None and (event.buttons() & Qt.MouseButton.LeftButton):
            self.move(event.globalPosition().toPoint() - self._drag_offset)
            event.accept()

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        if self._drag_offset is not None:
            self._drag_offset = None
            self._snap_position()
            event.accept()

    def _dock_top_center(self) -> None:
        screen = QApplication.primaryScreen()
        if screen is None:
            return
        avail = screen.availableGeometry()
        x = avail.x() + (avail.width() - self.width()) // 2
        y = avail.y() + 12
        self.move(x, y)

    def _snap_position(self) -> None:
        screen = QApplication.primaryScreen()
        if screen is None:
            return
        avail = screen.availableGeometry()
        cx = self.x() + self.width() // 2
        center_x = avail.x() + avail.width() // 2
        new_x = center_x - self.width() // 2 if abs(cx - center_x) < 70 else self.x()
        new_x = max(avail.left() + 8, min(avail.right() - self.width() - 8, new_x))
        new_y = max(avail.top() + 8, min(avail.bottom() - self.height() - 8, self.y()))
        self.move(new_x, new_y)

    def _resize_window(self) -> None:
        h = self.PILL_HEIGHT + (self.DRAWER_HEIGHT if self._expanded else 0)
        self.setFixedSize(self.PILL_WIDTH, h)
        self._snap_position()
        if self.isVisible():
            self._apply_native_glass()

    def toggle_expanded(self, force: bool | None = None) -> None:
        self._expanded = (not self._expanded) if force is None else bool(force)
        self._drawer.setVisible(self._expanded)
        self._expand_btn.set_icon("chevron_up" if self._expanded else "chevron_down", "neutral")
        self._resize_window()
        self.update()

    def set_overlay_mode(self, mode: OverlayMode) -> None:
        if mode in OVERLAY_LABELS:
            self._overlay_mode = mode
            self._overlay_btn.setText(OVERLAY_LABELS[mode])

    def _cycle_overlay_mode(self) -> None:
        idx = (OVERLAY_MODES.index(self._overlay_mode) + 1) % len(OVERLAY_MODES)
        self._overlay_mode = OVERLAY_MODES[idx]
        self._overlay_btn.setText(OVERLAY_LABELS[self._overlay_mode])
        self.overlay_mode_changed.emit(self._overlay_mode)

    def touch_watchdog(self) -> None:
        """Reset the 60s inactivity safety auto-hide watchdog."""
        if self._state in ("running", "thinking", "waiting", "paused"):
            self._watchdog_timer.start(self.WATCHDOG_MS)

    def _on_watchdog_timeout(self) -> None:
        if self._state in ("running", "thinking", "waiting", "paused"):
            self.set_state("done", "Session idle")
            self.watchdog_expired.emit()

    def _on_pause_clicked(self) -> None:
        if self._state == "paused":
            resume_state = self._pre_pause_state if self._pre_pause_state in ("running", "thinking") else "running"
            resume_msg = "Thinking…" if resume_state == "thinking" else "Resuming…"
            self.set_state(resume_state, resume_msg)
            self.pause_toggled.emit(False)
        elif self._state in ("running", "thinking", "waiting"):
            self._pre_pause_state = self._state
            self.set_state("paused", "Paused")
            self.pause_toggled.emit(True)

    def _on_stop_clicked(self) -> None:
        self.set_state("stopped", "Stopped")
        self.stop_clicked.emit()

    def set_state(self, state: str, message: str | None = None) -> None:
        self._state = state
        self._orb.set_state(state)

        if state == "paused":
            self._pause_btn.set_icon("play", variant="amber")
            self._pause_btn.setToolTip("Resume")
        else:
            self._pause_btn.set_icon("pause", variant="neutral")
            self._pause_btn.setToolTip("Pause")

        if message is not None:
            self._set_elided_text(message)
        elif state == "thinking":
            self._set_elided_text("Thinking…")
        elif state == "paused":
            self._set_elided_text("Paused")
        elif state == "done":
            self._set_elided_text("Done")
        elif state == "stopped":
            self._set_elided_text("Stopped")

        if state in ("running", "thinking", "waiting", "paused"):
            self._fade_start = None
            if not self._click_through:
                self.setWindowOpacity(1.0)
            self._watchdog_timer.start(self.WATCHDOG_MS)
            if not self._anim_timer.isActive():
                self._anim_timer.start()
        elif state in ("done", "stopped", "error"):
            self._watchdog_timer.stop()
            self._fade_start = time.monotonic()
            self.setWindowOpacity(1.0)
            if not self._anim_timer.isActive():
                self._anim_timer.start()
        else:
            self._watchdog_timer.stop()
            self._fade_start = None
            self._anim_timer.stop()

        self.update()

    def _clear_cards(self) -> None:
        for card in self._card_widgets:
            self._cards_layout.removeWidget(card)
            card.deleteLater()
        self._card_widgets.clear()
        self._step_cards.clear()
        self._step_count = 0
        self._count_label.setText("0 steps")

    def handle_session_start(self, msg: dict[str, Any]) -> None:
        self._task = str(msg.get("task") or "Desktop Task")
        self._clear_cards()
        self._task_header.setText(self._elide_for_label(self._task_header, self._task, 210))
        self.set_state("running", self._task)
        self.show_no_activate()

    def handle_step_start(self, msg: dict[str, Any]) -> None:
        step_id = str(msg.get("step_id", f"step-{self._step_count + 1}"))
        action = str(msg.get("action", "act"))
        label = str(msg.get("label") or action)
        if msg.get("sensitive"):
            label = "Typing sensitive input…"

        self._step_count += 1
        self._count_label.setText(f"{self._step_count} {'step' if self._step_count == 1 else 'steps'}")

        card = ActivityCard(label, self._cards_host)
        # Insert right above the trailing stretch
        self._cards_layout.insertWidget(self._cards_layout.count() - 1, card)
        self._card_widgets.append(card)
        self._step_cards[step_id] = card

        # Cap card history to 50 recent items to stay featherweight
        if len(self._card_widgets) > 50:
            old = self._card_widgets.pop(0)
            self._cards_layout.removeWidget(old)
            old.deleteLater()

        # Auto-scroll to latest step
        QTimer.singleShot(0, self._scroll_to_bottom)

        if action in ("click", "double_click", "right_click", "move", "drag", "scroll"):
            self.enter_click_through(550)

        if self._state != "paused":
            self.set_state("running", label)
        else:
            self.touch_watchdog()
        self.show_no_activate()

    def handle_step_end(self, msg: dict[str, Any]) -> None:
        self.touch_watchdog()
        step_id = str(msg.get("step_id", ""))
        status = str(msg.get("status", "ok"))
        latency_ms = float(msg.get("latency_ms", 0.0))
        card = self._step_cards.get(step_id)
        if card is not None:
            card.mark_finished(status, latency_ms)

    def handle_session_end(self, msg: dict[str, Any]) -> None:
        state = str(msg.get("state", "done"))
        summary = msg.get("summary")
        default_text = "Done" if state == "done" else ("Stopped" if state == "stopped" else "Error")
        text = str(summary) if summary else default_text
        self.set_state(state, text)
        self.show_no_activate()

    def set_click_through(self, enabled: bool) -> None:
        """Make the HUD temporarily click-through so agent clicks never hit it."""
        if enabled == self._click_through:
            return
        self._click_through = enabled
        if self.isVisible():
            set_window_click_through(int(self.winId()), enabled)
            if self._fade_start is None:
                self.setWindowOpacity(0.38 if enabled else 1.0)

    def enter_click_through(self, duration_ms: int = 550) -> None:
        """Enable click-through for `duration_ms` and auto-restore afterward."""
        self.set_click_through(True)
        self._click_through_timer.start(max(100, int(duration_ms)))

    def show_no_activate(self) -> None:
        if not self.isVisible():
            self.setWindowOpacity(1.0)
            self.show()
            self._apply_native_glass()

    def _scroll_to_bottom(self) -> None:
        bar = self._scroll.verticalScrollBar()
        if bar is not None:
            bar.setValue(bar.maximum())

    def _on_anim_tick(self) -> None:
        self._orb.update()

        if self._fade_start is not None:
            elapsed = time.monotonic() - self._fade_start
            if elapsed >= self.FADE_HOLD_S:
                t = min(1.0, (elapsed - self.FADE_HOLD_S) / self.FADE_OUT_S)
                # Smooth cubic ease-out fade
                opacity = max(0.0, 1.0 - (t * t * (3.0 - 2.0 * t)))
                self.setWindowOpacity(opacity)
                if t >= 1.0:
                    self._fade_start = None
                    self._anim_timer.stop()
                    self.hide()
                    self.setWindowOpacity(1.0)
                    self._state = "idle"

    @staticmethod
    def _elide_for_label(label: QLabel, text: str, max_w: int) -> str:
        return label.fontMetrics().elidedText(text, Qt.TextElideMode.ElideRight, max_w)

    def _set_elided_text(self, text: str) -> None:
        max_w = max(160, self._status_label.width())
        self._status_label.setText(self._elide_for_label(self._status_label, text, max_w))

    def paintEvent(self, event: Any) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)

        rect = QRectF(0.75, 0.75, self.width() - 1.5, self.height() - 1.5)
        radius = 16.0 if self._expanded else (self.PILL_HEIGHT * 0.5)

        path = QPainterPath()
        path.addRoundedRect(rect, radius, radius)

        # Rich translucent dark frosted-glass surface (layers smoothly over Win11 Acrylic)
        grad = QLinearGradient(0, rect.top(), 0, rect.bottom())
        grad.setColorAt(0.0, QColor(24, 29, 43, 224))
        grad.setColorAt(1.0, QColor(14, 17, 27, 234))
        painter.fillPath(path, QBrush(grad))

        # Subtle glass edge rim with gentle state tint
        accent = STATE_ACCENT.get(self._state, QColor("#818CF8"))
        rim_grad = QLinearGradient(0, rect.top(), rect.width(), rect.bottom())
        rim_grad.setColorAt(0.0, QColor(255, 255, 255, 62))
        rim_grad.setColorAt(0.5, QColor(accent.red(), accent.green(), accent.blue(), 88))
        rim_grad.setColorAt(1.0, QColor(255, 255, 255, 28))
        painter.setPen(QPen(QBrush(rim_grad), 1.15))
        painter.drawPath(path)

        # Crisp 1px top specular highlight
        sheen_x = radius
        sheen_w = max(10.0, rect.width() - 2.0 * radius)
        sheen_grad = QLinearGradient(sheen_x, 0, sheen_x + sheen_w, 0)
        sheen_grad.setColorAt(0.0, QColor(255, 255, 255, 0))
        sheen_grad.setColorAt(0.5, QColor(255, 255, 255, 58))
        sheen_grad.setColorAt(1.0, QColor(255, 255, 255, 0))
        painter.fillRect(QRectF(sheen_x, rect.top() + 0.8, sheen_w, 1.0), QBrush(sheen_grad))

        painter.end()
